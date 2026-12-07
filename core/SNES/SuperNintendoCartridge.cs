// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Wol.Engine.SNES;

/// <summary>
/// A player's own Super NES cartridge as a ROM image. A 512-byte copier header, when present, is not part of the
/// cartridge and is dropped. The remaining image must match the catalog's retail SHA-256 and report the catalog's
/// internal title; installers then take its banks as the CPU addresses them. Games own the catalog; the engine owns
/// reading, verification and the address map.
/// </summary>
public sealed class SuperNintendoCartridge : ISNESCartridge
{
    /// <summary>How ROM bytes appear to the CPU: LoROM puts 32 KiB at $8000 of banks $80 on; HiROM puts 64 KiB in banks $C0 on.</summary>
    public enum Mapping { LoRom, HiRom }

    /// <summary>
    /// What a game accepts: its title (for messages), the 21-character internal title its header reports (trailing
    /// spaces ignored), its mapping, the image size in bytes without a copier header, and the image's SHA-256.
    /// </summary>
    public sealed record Catalog(string Title, string InternalTitle, Mapping Map, int Size, string Sha256);

    public const int CopierHeaderSize = 512;

    private readonly byte[] _rom;

    public string ImagePath { get; }
    public string InternalTitle { get; }
    public Mapping Map { get; }

    private SuperNintendoCartridge(string imagePath, byte[] rom, Catalog catalog)
    {
        ImagePath = imagePath;
        _rom = rom;
        Map = catalog.Map;
        InternalTitle = Encoding.ASCII.GetString(rom, HeaderOffset(catalog.Map), 21).TrimEnd(' ');
    }

    /// <summary>Opens an SFC/SMC image, or a ZIP holding exactly one, and verifies it is the catalog's cartridge.</summary>
    public static SuperNintendoCartridge Open(string path, Catalog catalog)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The chosen cartridge image does not exist.", path);
        byte[] image;
        if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(path);
            ZipArchiveEntry? chosen = null;
            foreach (var entry in archive.Entries)
            {
                string extension = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (extension is not (".sfc" or ".smc")) continue;
                if (chosen != null) throw new InvalidDataException($"This archive holds several cartridge images. Choose the {catalog.Title} image itself.");
                chosen = entry;
            }
            if (chosen == null) throw new InvalidDataException($"This archive holds no SFC or SMC image of {catalog.Title}.");
            if (chosen.Length > catalog.Size + CopierHeaderSize) throw new InvalidDataException($"This is not {catalog.Title}: the image is too large.");
            image = new byte[chosen.Length];
            using var stream = chosen.Open();
            stream.ReadExactly(image);
        }
        else
        {
            if (new FileInfo(path).Length > catalog.Size + CopierHeaderSize) throw new InvalidDataException($"This is not {catalog.Title}: the image is too large.");
            image = File.ReadAllBytes(path);
        }

        if (image.Length == catalog.Size + CopierHeaderSize) image = image[CopierHeaderSize..];
        if (image.Length != catalog.Size)
            throw new InvalidDataException($"This is not {catalog.Title}: the image is {image.Length} bytes, the cartridge holds {catalog.Size}.");
        var cartridge = new SuperNintendoCartridge(Path.GetFullPath(path), image, catalog);
        if (cartridge.InternalTitle != catalog.InternalTitle)
            throw new InvalidDataException($"This is not {catalog.Title}; the cartridge reports \"{cartridge.InternalTitle}\".");
        if (Convert.ToHexStringLower(SHA256.HashData(image)) != catalog.Sha256)
            throw new InvalidDataException($"This {catalog.Title} image differs from the retail cartridge. Modified, patched or other-region cartridges cannot be installed.");
        return cartridge;
    }

    private static int HeaderOffset(Mapping map) => map == Mapping.HiRom ? 0xFFC0 : 0x7FC0;

    /// <summary>The bytes one ROM bank holds as the CPU addresses them.</summary>
    public static int BankSize(Mapping map) => map == Mapping.HiRom ? 0x10000 : 0x8000;

    /// <summary>The first bank of the ROM's canonical (FastROM) range.</summary>
    public static int FirstBank(Mapping map) => map == Mapping.HiRom ? 0xC0 : 0x80;

    /// <summary>The CPU address of a ROM bank's first byte.</summary>
    public static int BankBase(Mapping map) => map == Mapping.HiRom ? 0 : 0x8000;

    public IReadOnlyList<(int Bank, byte[] Bytes)> Banks
    {
        get
        {
            int size = BankSize(Map);
            var banks = new List<(int, byte[])>(_rom.Length / size);
            for (int offset = 0, bank = FirstBank(Map); offset < _rom.Length; offset += size, bank++)
                banks.Add((bank, _rom[offset..Math.Min(_rom.Length, offset + size)]));
            return banks;
        }
    }
}
