using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Linq;
using System.Text.RegularExpressions;

namespace Wol.Engine.Install;

/// <summary>What a pack asset is: a picture (PNG), a movie (Ogg Theora), audio (Ogg Vorbis), a replacement document
/// (<see cref="ContentReplacements"/>), or a game file (any bytes, read by the game in place of its own file of the
/// asset's name; the installed file is never changed).</summary>
public enum ContentFormat : byte { Picture, Video, Audio, Replacements, File }

/// <summary>
/// A replacement document: numbered entries that each replace one piece of a game's original data (a message, a name)
/// with other bytes. Every entry names the SHA-256 of the original bytes it was made for, and its data is handed out
/// only for an original with that digest, so a pack made for one release never rewrites the data of another.
/// JSON: <c>{"schema":1,"language":"en","replacements":{"12":{"source_sha256":"hex","data":"base64"}}}</c>.
/// What the bytes mean (a text encoding, a table row) is the game's; the engine checks identity and integrity.
/// </summary>
public sealed class ContentReplacements
{
    private readonly Dictionary<int, (string Digest, byte[] Data)> _entries = new();

    /// <summary>The document's language tag (free text; empty when the document names none).</summary>
    public string Language { get; }
    public int Count => _entries.Count;
    public IReadOnlyCollection<int> Indices => _entries.Keys;

    public ContentReplacements(ReadOnlySpan<byte> json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json.ToArray()); }
        catch (JsonException error) { throw new InvalidDataException("A replacement document is not JSON: " + error.Message); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1) throw new InvalidDataException("A replacement document needs schema 1.");
            Language = root.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String ? language.GetString()! : "";
            if (!root.TryGetProperty("replacements", out var entries) || entries.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A replacement document needs its replacements.");
            foreach (var entry in entries.EnumerateObject())
            {
                if (!int.TryParse(entry.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index)) throw new InvalidDataException($"Replacement '{entry.Name}' is not numbered.");
                if (entry.Value.ValueKind != JsonValueKind.Object || !entry.Value.TryGetProperty("source_sha256", out var digest) || digest.ValueKind != JsonValueKind.String || !entry.Value.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String) throw new InvalidDataException($"Replacement {index} needs source_sha256 and data.");
                string source = digest.GetString()!;
                if (source.Length != 64 || source.AsSpan().IndexOfAnyExcept("0123456789abcdef") >= 0) throw new InvalidDataException($"Replacement {index}'s source_sha256 is not a lower-case SHA-256.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(data.GetString()!); }
                catch (FormatException) { throw new InvalidDataException($"Replacement {index}'s data is not base64."); }
                if (bytes.Length == 0) throw new InvalidDataException($"Replacement {index} is empty.");
                _entries.Add(index, (source, bytes));
            }
        }
        if (_entries.Count == 0) throw new InvalidDataException("A replacement document replaces nothing.");
    }

    /// <summary>Entry <paramref name="index"/>'s bytes when the document has that entry and <paramref name="original"/> is the
    /// data it was made for; otherwise null, and the original stands.</summary>
    public byte[]? For(int index, ReadOnlySpan<byte> original)
    {
        if (!_entries.TryGetValue(index, out var entry)) return null;
        return Convert.ToHexStringLower(SHA256.HashData(original)) == entry.Digest ? entry.Data : null;
    }
}

/// <summary>
/// Installs a content pack (a ZIP holding pack.json and the files it names) in its own folder under a packs root.
/// A pack is data only. The game says which asset keys a pack may replace and in which <see cref="ContentFormat"/>;
/// every other key is refused, every path stays inside the pack, every file is the format its key needs, and each
/// record's SHA-256 is filled in (and must match when supplied). An installed pack ID is never overwritten.
/// pack.json: <c>{"schema":1,"id":"my-pack","name":"My pack","assets":{"key":{"file":"path","sha256":"hex"}}}</c>.
/// </summary>
public static partial class ContentPackInstaller
{
    [GeneratedRegex("^[a-z0-9][a-z0-9_.-]{0,63}$")]
    private static partial Regex Identity();

    /// <summary>The file extension an asset of <paramref name="format"/> has; empty for a game file, which keeps its own.</summary>
    public static string Extension(ContentFormat format) => format switch
    {
        ContentFormat.Picture => "png", ContentFormat.Video => "ogv", ContentFormat.Audio => "ogg", ContentFormat.Replacements => "json", ContentFormat.File => "",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown content format."),
    };

    /// <summary>An Ogg container whose first 8 KiB name the codec its format needs (Theora for a movie, Vorbis for audio).</summary>
    public static bool OggStream(ReadOnlySpan<byte> header, ContentFormat format)
    {
        if (header.Length < 4 || !header[..4].SequenceEqual("OggS"u8)) return false;
        var head = header[..Math.Min(header.Length, 8192)];
        return head.IndexOf(format == ContentFormat.Video ? "theora"u8 : "vorbis"u8) >= 0;
    }

    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a];

    /// <summary>A manifest's record for asset <paramref name="key"/> checked against the game's rule: the format the key
    /// needs, the record, and its file's path, which stays inside the pack and has the format's extension.</summary>
    internal static (ContentFormat Kind, JsonObject Record, string Path) Record(string key, JsonNode? value, Func<string, ContentFormat?> format)
    {
        ContentFormat kind = format(key) ?? throw new InvalidDataException("This game does not let a pack replace: " + key);
        string extension = Extension(kind);
        if (value is not JsonObject record || record["file"]?.GetValueKind() != JsonValueKind.String) throw new InvalidDataException("Invalid pack asset record.");
        string path = (string)record["file"]!;
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\\') || Array.IndexOf(path.Split('/'), "..") >= 0 || Array.IndexOf(path.Split('/'), "") >= 0) throw new InvalidDataException("Unsafe content-pack asset path.");
        if (extension.Length > 0 && !path.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{key} requires .{extension} content.");
        return (kind, record, path);
    }

    /// <summary>Throws unless <paramref name="data"/> is the format <paramref name="kind"/> needs (a picture the game's
    /// decoder reads, a valid replacement document, an Ogg stream of the right codec).</summary>
    internal static void Verify(string key, ContentFormat kind, byte[] data, Func<byte[], bool> verifyPicture)
    {
        switch (kind)
        {
            case ContentFormat.Picture:
                if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(PngSignature) || !verifyPicture(data)) throw new InvalidDataException("A pack asset is not the format its key needs: " + key);
                break;
            case ContentFormat.Replacements:
                try { _ = new ContentReplacements(data); }
                catch (InvalidDataException error) { throw new InvalidDataException(key + ": " + error.Message); }
                break;
            case ContentFormat.File:
                if (data.Length == 0) throw new InvalidDataException("A pack's game file is empty: " + key);
                break;
            default:
                if (!OggStream(data, kind)) throw new InvalidDataException("A pack asset is not the format its key needs: " + key);
                break;
        }
    }

    /// <summary>Installs <paramref name="zip"/> under <paramref name="packsRoot"/>; returns the pack's folder.
    /// <paramref name="format"/> is the game's rule: the format of a key packs may replace, null for any other key.
    /// <paramref name="verifyPicture"/> decodes a PNG (a game passes its picture decoder).</summary>
    public static string Install(string zip, string packsRoot, Func<string, ContentFormat?> format, Func<byte[], bool> verifyPicture)
    {
        Directory.CreateDirectory(packsRoot);
        using var archive = ZipFile.OpenRead(zip);
        var manifestEntry = archive.GetEntry("pack.json") ?? throw new InvalidDataException("The pack has no pack.json.");
        JsonObject manifest;
        using (var reader = manifestEntry.Open()) manifest = JsonNode.Parse(reader) as JsonObject ?? throw new InvalidDataException("Invalid content-pack manifest.");
        string id = manifest["id"]?.GetValueKind() == JsonValueKind.String ? (string)manifest["id"]! : "";
        if (manifest["schema"]?.GetValueKind() != JsonValueKind.Number || (int)manifest["schema"]! != 1 || !Identity().IsMatch(id)) throw new InvalidDataException("Invalid content-pack identity/schema.");
        if (manifest["name"]?.GetValueKind() != JsonValueKind.String || manifest["assets"] is not JsonObject assets || assets.Count == 0) throw new InvalidDataException("A content pack needs a name and assets.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (key, value) in assets)
        {
            var (kind, record, path) = Record(key, value, format);
            if (kind == ContentFormat.Audio && record["loop_start"] is { } start)
            {
                double rate = record["sample_rate"] is { } supplied ? (double)supplied : 44100;
                if (start.GetValueKind() != JsonValueKind.Number || !double.IsFinite((double)start) || (double)start < 0 || !double.IsFinite(rate) || rate <= 0) throw new InvalidDataException("Invalid audio loop metadata.");
            }
            var entry = archive.GetEntry(path) ?? throw new InvalidDataException("The pack lacks " + path);
            byte[] data;
            using (var stream = entry.Open()) using (var buffer = new MemoryStream()) { stream.CopyTo(buffer); data = buffer.ToArray(); }
            Verify(key, kind, data, verifyPicture);
            string digest = Convert.ToHexStringLower(SHA256.HashData(data));
            if (record["sha256"] is { } given && (string?)given is { Length: > 0 } expected && expected != digest) throw new InvalidDataException("Content-pack checksum mismatch: " + key);
            record["sha256"] = digest; files[path] = data;
        }
        string destination = Path.Combine(packsRoot, id);
        if (Directory.Exists(destination)) throw new InvalidDataException("A pack with this ID is already installed; remove it before replacing it.");
        string stage = Path.Combine(packsRoot, ".install-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (path, data) in files) { string target = Path.Combine(stage, path); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.WriteAllBytes(target, data); }
            File.WriteAllText(Path.Combine(stage, "pack.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
            Directory.Move(stage, destination);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        return destination;
    }
}

/// <summary>
/// The packs installed under a packs root (<see cref="ContentPackInstaller.Install"/> puts each in its own folder) and the
/// ones the player has enabled, in order. A pack only ever replaces data as the game reads it; the game's own files are
/// never changed, so disabling or deleting a pack restores the original at once. Every installed pack is checked again
/// when scanned (its manifest, the game's key rule, safe paths, each file's SHA-256 and format); a pack that fails is
/// left out with its reason in <see cref="Errors"/>, and the original stands for everything it named.
/// </summary>
public sealed class ContentPackSet
{
    /// <summary>One installed pack: its ID (its folder), display name and the files it gives, by asset key.</summary>
    public sealed record Pack(string Id, string Name, IReadOnlyDictionary<string, Asset> Assets);

    /// <summary>A pack file for one asset key: its path, format, SHA-256 and the manifest's record (for game metadata
    /// such as a music piece's loop start).</summary>
    public sealed record Asset(string Path, ContentFormat Format, string Sha256, JsonObject Record);

    private readonly List<Pack> _packs = new();
    private readonly List<string> _enabled = new(), _errors = new();
    private readonly Dictionary<string, ContentReplacements> _documents = new(StringComparer.Ordinal);

    public string Root { get; }
    public IReadOnlyList<Pack> Packs => _packs;
    /// <summary>The enabled pack IDs, lowest priority first (a later pack wins a key both give).</summary>
    public IReadOnlyList<string> Enabled => _enabled;
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>Scans <paramref name="root"/> under the game's key rule (<paramref name="format"/>, as for
    /// <see cref="ContentPackInstaller.Install"/>) and enables <paramref name="enabled"/> (IDs not installed are ignored).</summary>
    public ContentPackSet(string root, Func<string, ContentFormat?> format, Func<byte[], bool> verifyPicture, IEnumerable<string> enabled)
    {
        Root = root;
        if (Directory.Exists(root))
            foreach (string folder in Directory.GetDirectories(root).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
            {
                if (folder.StartsWith('.') || !File.Exists(Path.Combine(root, folder, "pack.json"))) continue;
                try { _packs.Add(Scan(Path.Combine(root, folder), folder, format, verifyPicture)); }
                catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
                { _errors.Add(folder + ": " + error.Message + "; using the original content"); }
            }
        foreach (string id in enabled) if (!_enabled.Contains(id) && _packs.Any(pack => pack.Id == id)) _enabled.Add(id);
    }

    private static Pack Scan(string folder, string id, Func<string, ContentFormat?> format, Func<byte[], bool> verifyPicture)
    {
        var manifest = JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, "pack.json"))) as JsonObject ?? throw new InvalidDataException("Invalid content-pack manifest.");
        if (manifest["schema"]?.GetValueKind() != JsonValueKind.Number || (int)manifest["schema"]! != 1 || (string?)manifest["id"] != id) throw new InvalidDataException("Invalid content-pack identity/schema.");
        if (manifest["name"]?.GetValueKind() != JsonValueKind.String || manifest["assets"] is not JsonObject assets || assets.Count == 0) throw new InvalidDataException("A content pack needs a name and assets.");
        var files = new Dictionary<string, Asset>(StringComparer.Ordinal);
        foreach (var (key, value) in assets)
        {
            var (kind, record, path) = ContentPackInstaller.Record(key, value, format);
            string file = Path.Combine(folder, path);
            byte[] data = File.ReadAllBytes(file);
            string digest = Convert.ToHexStringLower(SHA256.HashData(data));
            if (record["sha256"]?.GetValueKind() != JsonValueKind.String || digest != (string)record["sha256"]!) throw new InvalidDataException("Content-pack checksum mismatch: " + key);
            ContentPackInstaller.Verify(key, kind, data, verifyPicture);
            files.Add(key, new Asset(file, kind, digest, record));
        }
        return new Pack(id, (string)manifest["name"]!, files);
    }

    /// <summary>The enabled packs' file for <paramref name="key"/> (a later enabled pack wins), or null to keep the original.</summary>
    public Asset? Replacement(string key)
    {
        Asset? found = null;
        foreach (string id in _enabled) if (_packs.First(pack => pack.Id == id).Assets.TryGetValue(key, out var asset)) found = asset;
        return found;
    }

    /// <summary>The enabled packs' replacement document for <paramref name="key"/> (a later enabled pack wins), or null. Read once.</summary>
    public ContentReplacements? Replacements(string key)
    {
        if (Replacement(key) is not { Format: ContentFormat.Replacements } asset) return null;
        lock (_documents)
        {
            if (!_documents.TryGetValue(asset.Path, out var document)) _documents[asset.Path] = document = new ContentReplacements(File.ReadAllBytes(asset.Path));
            return document;
        }
    }

    /// <summary>
    /// Names what the enabled packs change: empty with none enabled, otherwise a digest of each enabled pack's ID and its
    /// files' SHA-256s in priority order. A game keeps what it derives from replaced data (a decoded room, say) apart per
    /// fingerprint, so enabling, disabling or updating a pack never serves a stale result.
    /// </summary>
    public string Fingerprint
    {
        get
        {
            if (_enabled.Count == 0) return "";
            var text = new StringBuilder();
            foreach (string id in _enabled)
            {
                text.Append(id).Append('\n');
                foreach (var (key, asset) in _packs.First(pack => pack.Id == id).Assets.OrderBy(entry => entry.Key, StringComparer.Ordinal)) text.Append(key).Append(' ').Append(asset.Sha256).Append('\n');
            }
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
        }
    }
}
