using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// A player's own PlayStation 2 DVD as a 2048-byte sector image (an ISO). It reads the ISO 9660 file tree of each
/// layer and gives installers the files they consume only after verifying each against the game's catalog of retail
/// digests, so only a genuine, unmodified disc can be installed. Games own the catalog; the engine owns reading and
/// verification.
/// <para>
/// A dual-layer image holds a separate ISO 9660 volume on each layer. Layer 1 begins 16 sectors before the end of
/// layer 0's volume, so its descriptor sits where layer 0's volume ends, and its directory counts sectors from its own
/// start. Both layers' files form one tree; sectors given out are image sectors.
/// </para>
/// </summary>
public sealed class PS2Disc : IPS2Disc
{
    public const int SectorSize = 2048;

    int IPS2Disc.SectorSize => SectorSize;

    private readonly FileStream _image;
    private readonly long _sectorCount;
    private readonly PS2Catalog _catalog;
    private readonly Dictionary<string, (long Lba, long Size)> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _verified = new(StringComparer.Ordinal);

    public string ImagePath { get; }
    public string SystemIdentifier { get; private set; } = "";
    public string VolumeIdentifier { get; private set; } = "";
    /// <summary>The image sector layer 1 starts at, or -1 for a single-layer disc.</summary>
    public long SecondLayerStart { get; private set; } = -1;

    private PS2Disc(string imagePath, PS2Catalog catalog)
    {
        ImagePath = imagePath;
        _catalog = catalog;
        _image = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        if (_image.Length == 0 || _image.Length % SectorSize != 0)
        {
            // The rejected image is closed here: Open never receives this disc to dispose of it.
            _image.Dispose();
            throw new InvalidDataException($"This is not a 2048-byte DVD image. Choose the ISO of your {catalog.Title} disc.");
        }
        _sectorCount = _image.Length / SectorSize;
    }

    /// <summary>Opens an ISO and verifies it is the catalog's disc.</summary>
    public static PS2Disc Open(string path, PS2Catalog catalog)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The chosen disc image does not exist.", path);
        if (Path.GetExtension(path).Equals(".chd", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("CHD images are compressed. Convert it with `chdman extractcd -i disc.chd -o disc.cue` and choose the BIN it writes: this reader takes a DVD image of 2048 bytes per sector.");
        var disc = new PS2Disc(path, catalog);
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

    private void ReadSectors(long lba, byte[] buffer, int offset, int length)
    {
        if (lba < 0 || lba * SectorSize + length > _image.Length) throw new InvalidDataException("The disc image ends before a required sector.");
        _image.Position = lba * SectorSize;
        _image.ReadExactly(buffer, offset, length);
    }

    private byte[] ReadDescriptor(long lba)
    {
        var descriptor = new byte[SectorSize];
        ReadSectors(lba, descriptor, 0, SectorSize);
        if (descriptor[0] != 1 || Encoding.ASCII.GetString(descriptor, 1, 5) != "CD001")
            throw new InvalidDataException("This image has no ISO 9660 volume. It is not a PlayStation 2 data disc.");
        if (Encoding.ASCII.GetString(descriptor, 8, 32).Trim() != "PLAYSTATION")
            throw new InvalidDataException($"This is not {_catalog.Title}; it is not a PlayStation disc.");
        return descriptor;
    }

    private void VerifyIdentity()
    {
        byte[] descriptor = ReadDescriptor(16);
        SystemIdentifier = Encoding.ASCII.GetString(descriptor, 8, 32).Trim();
        VolumeIdentifier = Encoding.ASCII.GetString(descriptor, 40, 32).Trim();
        if (VolumeIdentifier != _catalog.VolumeIdentifier)
            throw new InvalidDataException($"This is not {_catalog.Title}; the disc reports \"{VolumeIdentifier}\".");
        ReadDirectory(0, BitConverter.ToUInt32(descriptor, 156 + 2), BitConverter.ToUInt32(descriptor, 156 + 10), "", 0);
        long volumeSectors = BitConverter.ToUInt32(descriptor, 80);
        if (_sectorCount < volumeSectors) throw new InvalidDataException("The disc image ends before its volume does.");
        if (_sectorCount > volumeSectors)
        {
            SecondLayerStart = volumeSectors - 16;
            byte[] second = ReadDescriptor(SecondLayerStart + 16);
            ReadDirectory(SecondLayerStart, BitConverter.ToUInt32(second, 156 + 2), BitConverter.ToUInt32(second, 156 + 10), "", 0);
        }
        string boot = Encoding.ASCII.GetString(ReadFile("SYSTEM.CNF"));
        if (!boot.StartsWith(_catalog.BootLine, StringComparison.Ordinal))
            throw new InvalidDataException($"The disc's boot configuration does not match {_catalog.Title}.");
    }

    private void ReadDirectory(long layer, long lba, long size, string prefix, int depth)
    {
        if (depth > 8 || size > 1 << 24) throw new InvalidDataException("The disc's directory tree is malformed.");
        var data = new byte[size];
        ReadSectors(layer + lba, data, 0, (int)size);
        for (int offset = 0; offset < data.Length;)
        {
            int length = data[offset];
            if (length == 0)
            {
                offset = (offset / SectorSize + 1) * SectorSize;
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
            if (directory) ReadDirectory(layer, entryLba, entrySize, prefix + name + "/", depth + 1);
            else if (!_files.TryAdd(prefix + name, (layer + entryLba, entrySize)))
                throw new InvalidDataException($"The disc lists {prefix + name} twice; its directory tree is malformed.");
        }
    }

    private (long Lba, long Size) Locate(string path) =>
        _files.TryGetValue(path, out var entry) ? entry : throw new InvalidDataException($"The disc is missing {path}; it is not a complete retail disc.");

    private string ExpectedDigest(string path) =>
        _catalog.FileDigests.TryGetValue(path, out string? expected) ? expected
            : throw new InvalidOperationException($"{path} has no recorded retail digest; the installer must not consume it unverified.");

    /// <summary>The image sector each file on the disc starts at, by path, so game tables that address files by sector can be resolved later.</summary>
    public IReadOnlyDictionary<string, long> Sectors
    {
        get
        {
            var sectors = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (path, entry) in _files) sectors[path] = entry.Lba;
            return sectors;
        }
    }

    /// <summary>The path of the file that starts at image sector <paramref name="lba"/>, for game tables that address files by sector.</summary>
    public string PathAt(long lba)
    {
        foreach (var (path, entry) in _files)
            if (entry.Lba == lba) return path;
        throw new InvalidDataException($"No file on the disc starts at sector {lba}.");
    }

    /// <summary>The size in bytes of a file on the disc.</summary>
    public long SizeOf(string path) => Locate(path).Size;

    /// <summary>Reads a whole file and rejects it unless it is byte-identical to the catalog's retail file.</summary>
    public byte[] ReadFile(string path)
    {
        string expected = ExpectedDigest(path);
        var (lba, size) = Locate(path);
        if (size > Array.MaxLength) throw new InvalidOperationException($"{path} is too large to read whole; read it in ranges.");
        var data = new byte[size];
        ReadSectors(lba, data, 0, (int)size);
        if (Convert.ToHexStringLower(SHA256.HashData(data)) != expected)
            throw new InvalidDataException($"{path} differs from the retail disc. Modified or patched discs cannot be installed.");
        _verified.Add(path);
        return data;
    }

    /// <summary>
    /// Reads <paramref name="length"/> bytes at <paramref name="offset"/> within a file. The first read of a file
    /// verifies the whole file against the catalog, so large archives are verified once and then read in parts.
    /// </summary>
    public byte[] Read(string path, long offset, int length)
    {
        var (lba, size) = Locate(path);
        if (offset < 0 || length < 0 || offset + length > size) throw new InvalidDataException($"A read past the end of {path} was requested.");
        if (!_verified.Contains(path)) Verify(path);
        var data = new byte[length];
        _image.Position = lba * SectorSize + offset;
        _image.ReadExactly(data);
        return data;
    }

    /// <summary>Verifies a whole file against the catalog without holding it in memory.</summary>
    public void Verify(string path)
    {
        string expected = ExpectedDigest(path);
        var (lba, size) = Locate(path);
        if (lba * SectorSize + size > _image.Length) throw new InvalidDataException("The disc image ends before a required sector.");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        _image.Position = lba * SectorSize;
        for (long remaining = size; remaining > 0;)
        {
            int count = (int)Math.Min(buffer.Length, remaining);
            _image.ReadExactly(buffer, 0, count);
            digest.AppendData(buffer, 0, count);
            remaining -= count;
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != expected)
            throw new InvalidDataException($"{path} differs from the retail disc. Modified or patched discs cannot be installed.");
        _verified.Add(path);
    }

    /// <summary>Catalog files that were read and verified so far.</summary>
    public IReadOnlyCollection<string> VerifiedFiles => _verified;

    public void Dispose() => _image.Dispose();
}
