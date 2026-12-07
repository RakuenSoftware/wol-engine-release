using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Wol.Engine.PS1;

/// <summary>
/// A player's own PlayStation disc as a raw 2352-byte MODE2 image (a BIN, or the single data track a CUE sheet
/// names). It reads the ISO 9660 file tree and gives installers the files they consume only after verifying each
/// against the game's catalog of retail digests, so only a genuine, unmodified disc can be installed. Games own the
/// catalog; the engine owns reading and verification.
/// </summary>
public sealed class PlayStationDisc : IPS1Disc
{
    public const int RawSectorSize = 2352, UserDataSize = 2048;

    /// <summary>
    /// What a game accepts: its title (for messages), the ISO 9660 volume identifier, the start of the
    /// SYSTEM.CNF boot line, and SHA-256 digests of every file it consumes. File digests cover Form 1 file
    /// bytes; stream digests cover bytes 16..2352 of every raw sector (subheader, payload and error correction),
    /// excluding the header, which only encodes the disc address.
    /// </summary>
    public sealed record Catalog(string Title, string VolumeIdentifier, string BootLine, IReadOnlyDictionary<string, string> FileDigests, IReadOnlyDictionary<string, string> StreamDigests);

    private readonly FileStream _image;
    private readonly long _sectorCount;
    private readonly Catalog _catalog;
    private readonly Dictionary<string, (long Lba, long Size)> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _verified = new(StringComparer.Ordinal);

    public string ImagePath { get; }
    public string SystemIdentifier { get; private set; } = "";
    public string VolumeIdentifier { get; private set; } = "";

    private PlayStationDisc(string imagePath, Catalog catalog)
    {
        ImagePath = imagePath;
        _catalog = catalog;
        _image = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        if (_image.Length == 0 || _image.Length % RawSectorSize != 0)
        {
            // The rejected image is closed here: Open never receives this disc to dispose of it.
            _image.Dispose();
            throw new InvalidDataException($"This is not a raw 2352-byte disc image. Choose the BIN (or CUE) of your {catalog.Title} disc.");
        }
        _sectorCount = _image.Length / RawSectorSize;
    }

    /// <summary>Opens a BIN, or the single MODE2/2352 data track named by a CUE sheet, and verifies it is the catalog's disc.</summary>
    public static PlayStationDisc Open(string path, Catalog catalog)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The chosen disc image does not exist.", path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".chd")
            throw new InvalidDataException("CHD images are compressed. Convert it with `chdman extractcd -i disc.chd -o disc.cue` and choose the CUE.");
        string imagePath = path;
        if (extension == ".cue")
        {
            string? binary = null;
            int tracks = 0;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase))
                {
                    int open = line.IndexOf('"'), close = line.LastIndexOf('"');
                    if (open < 0 || close <= open) throw new InvalidDataException("The CUE sheet's FILE line is not quoted.");
                    if (binary != null) throw new InvalidDataException($"{catalog.Title} is a single-file disc; this CUE sheet names several files.");
                    binary = line[(open + 1)..close];
                }
                else if (line.StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase))
                {
                    tracks++;
                    if (!line.EndsWith("MODE2/2352", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"{catalog.Title}'s data track must be MODE2/2352.");
                }
            }
            if (binary == null || tracks != 1) throw new InvalidDataException($"The CUE sheet must describe {catalog.Title}'s single MODE2/2352 data track.");
            imagePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".", binary);
            if (!File.Exists(imagePath)) throw new FileNotFoundException("The CUE sheet's BIN file is missing.", imagePath);
        }
        var disc = new PlayStationDisc(imagePath, catalog);
        try
        {
            disc.VerifyIdentity();
            return disc;
        }
        catch
        {
            disc.Dispose();
            throw;
        }
    }

    /// <summary>One raw 2352-byte sector.</summary>
    public byte[] ReadSector(long lba)
    {
        if (lba < 0 || lba >= _sectorCount) throw new InvalidDataException("The disc image ends before a required sector.");
        var raw = new byte[RawSectorSize];
        _image.Position = lba * RawSectorSize;
        _image.ReadExactly(raw);
        return raw;
    }

    private byte[] ReadUserData(long lba, long size)
    {
        var data = new byte[size];
        for (long offset = 0, sector = lba; offset < size; offset += UserDataSize, sector++)
        {
            byte[] raw = ReadSector(sector);
            if ((raw[18] & 0x20) != 0) throw new InvalidDataException("A Form 1 file unexpectedly contains a Form 2 sector.");
            Array.Copy(raw, 24, data, offset, (int)Math.Min(UserDataSize, size - offset));
        }
        return data;
    }

    private void VerifyIdentity()
    {
        byte[] descriptor = ReadUserData(16, UserDataSize);
        if (descriptor[0] != 1 || Encoding.ASCII.GetString(descriptor, 1, 5) != "CD001")
            throw new InvalidDataException("This image has no ISO 9660 volume. It is not a PlayStation data disc.");
        SystemIdentifier = Encoding.ASCII.GetString(descriptor, 8, 32).Trim();
        VolumeIdentifier = Encoding.ASCII.GetString(descriptor, 40, 32).Trim();
        if (SystemIdentifier != "PLAYSTATION" || VolumeIdentifier != _catalog.VolumeIdentifier)
            throw new InvalidDataException($"This is not {_catalog.Title} ({_catalog.VolumeIdentifier}); the disc reports \"{VolumeIdentifier}\".");
        ReadDirectory(BitConverter.ToUInt32(descriptor, 156 + 2), BitConverter.ToUInt32(descriptor, 156 + 10), "", 0);
        string boot = Encoding.ASCII.GetString(ReadFile("SYSTEM.CNF"));
        if (!boot.StartsWith(_catalog.BootLine, StringComparison.Ordinal))
            throw new InvalidDataException($"The disc's boot configuration does not match {_catalog.Title}.");
    }

    private void ReadDirectory(long lba, long size, string prefix, int depth)
    {
        if (depth > 8) throw new InvalidDataException("The disc's directory tree is malformed.");
        byte[] data = ReadUserData(lba, size);
        for (int offset = 0; offset < data.Length;)
        {
            int length = data[offset];
            if (length == 0)
            {
                offset = (offset / UserDataSize + 1) * UserDataSize;
                continue;
            }
            if (length < 34 || offset + length > data.Length) throw new InvalidDataException("The disc's directory records are malformed.");
            long entryLba = BitConverter.ToUInt32(data, offset + 2);
            long entrySize = BitConverter.ToUInt32(data, offset + 10);
            bool directory = (data[offset + 25] & 2) != 0;
            int nameLength = data[offset + 32];
            string name = Encoding.ASCII.GetString(data, offset + 33, nameLength);
            offset += length;
            if (nameLength == 1 && (name[0] == '\0' || name[0] == '\u0001')) continue;
            int version = name.IndexOf(';');
            if (version >= 0) name = name[..version];
            if (directory) ReadDirectory(entryLba, entrySize, prefix + name + "/", depth + 1);
            else _files[prefix + name] = (entryLba, entrySize);
        }
    }

    private (long Lba, long Size) Locate(string path) =>
        _files.TryGetValue(path, out var entry) ? entry : throw new InvalidDataException($"The disc is missing {path}; it is not a complete retail disc.");

    /// <summary>The sector each file on the disc starts at, by path, so game tables that address files by sector can be resolved later.</summary>
    public IReadOnlyDictionary<string, long> Sectors
    {
        get
        {
            var sectors = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (path, entry) in _files) sectors[path] = entry.Lba;
            return sectors;
        }
    }

    /// <summary>The path of the file that starts at <paramref name="lba"/>, for game tables that address files by sector.</summary>
    public string PathAt(long lba)
    {
        foreach (var (path, entry) in _files)
            if (entry.Lba == lba) return path;
        throw new InvalidDataException($"No file on the disc starts at sector {lba}.");
    }

    /// <summary>Reads a Form 1 file and rejects it unless it is byte-identical to the catalog's retail file.</summary>
    public byte[] ReadFile(string path)
    {
        if (!_catalog.FileDigests.TryGetValue(path, out string? expected))
            throw new InvalidOperationException($"{path} has no recorded retail digest; the installer must not consume it unverified.");
        var (lba, size) = Locate(path);
        byte[] data = ReadUserData(lba, size);
        if (Convert.ToHexStringLower(SHA256.HashData(data)) != expected)
            throw new InvalidDataException($"{path} differs from the retail disc. Modified or patched discs cannot be installed.");
        _verified.Add(path);
        return data;
    }

    /// <summary>Copies a streamed (XA/MDEC) file's raw sectors after verifying them against the catalog.</summary>
    public void CopyStream(string path, Stream destination)
    {
        if (!_catalog.StreamDigests.TryGetValue(path, out string? expected))
            throw new InvalidOperationException($"{path} has no recorded retail digest; the installer must not consume it unverified.");
        var (lba, size) = Locate(path);
        long sectors = (size + UserDataSize - 1) / UserDataSize;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long start = destination.Position;
        for (long sector = 0; sector < sectors; sector++)
        {
            byte[] raw = ReadSector(lba + sector);
            digest.AppendData(raw, 16, RawSectorSize - 16);
            destination.Write(raw);
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != expected)
        {
            destination.SetLength(start);
            throw new InvalidDataException($"{path} differs from the retail disc. Modified or patched discs cannot be installed.");
        }
        _verified.Add(path);
    }

    /// <summary>Catalog files that were read and verified so far.</summary>
    public IReadOnlyCollection<string> VerifiedFiles => _verified;

    public void Dispose() => _image.Dispose();
}
