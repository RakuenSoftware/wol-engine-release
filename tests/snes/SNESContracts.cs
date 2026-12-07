// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Wol.Engine.SNES;

internal static class SNESContracts
{
    public static void CheckAssemblyIsolation()
    {
        var snes = typeof(SuperNintendoCartridge).Assembly;
        if (snes == typeof(Wol.Engine.Imaging.RasterImage).Assembly) throw new InvalidOperationException("WolEngine.SNES must be a separate assembly from WolEngine.Core.");
        foreach (var dependency in snes.GetReferencedAssemblies())
            if (dependency.Name is not { } name || (!name.StartsWith("System", StringComparison.Ordinal) && name != "WolEngine.Core"))
                throw new InvalidOperationException("WolEngine.SNES depends on an unexpected assembly: " + dependency.Name);
        if (typeof(ISNESCartridge).Assembly != snes) throw new InvalidOperationException("SNES types must live in WolEngine.SNES.");
    }

    /// <summary>Synthetic 3-bank HiROM and 3-bank LoROM images, each with its internal title and a marker per bank.</summary>
    public static void CheckCartridge()
    {
        string scratch = Directory.CreateTempSubdirectory("wol-snes-").FullName;
        try
        {
            foreach (var map in new[] { SuperNintendoCartridge.Mapping.HiRom, SuperNintendoCartridge.Mapping.LoRom })
            {
                int bankSize = SuperNintendoCartridge.BankSize(map);
                var rom = new byte[bankSize * 3];
                for (int bank = 0; bank < 3; bank++) rom[bank * bankSize + 1] = (byte)(0xA0 + bank);
                Encoding.ASCII.GetBytes("TEST CART            ").CopyTo(rom, map == SuperNintendoCartridge.Mapping.HiRom ? 0xFFC0 : 0x7FC0);
                var catalog = new SuperNintendoCartridge.Catalog("Test Cart", "TEST CART", map, rom.Length, Convert.ToHexStringLower(SHA256.HashData(rom)));

                string plain = Path.Combine(scratch, $"{map}.sfc");
                File.WriteAllBytes(plain, rom);
                CheckBanks(SuperNintendoCartridge.Open(plain, catalog), map, rom);

                string headered = Path.Combine(scratch, $"{map}.smc");
                var withHeader = new byte[SuperNintendoCartridge.CopierHeaderSize + rom.Length];
                Array.Fill(withHeader, (byte)0xEE, 0, SuperNintendoCartridge.CopierHeaderSize);
                rom.CopyTo(withHeader, SuperNintendoCartridge.CopierHeaderSize);
                File.WriteAllBytes(headered, withHeader);
                CheckBanks(SuperNintendoCartridge.Open(headered, catalog), map, rom);

                string zipped = Path.Combine(scratch, $"{map}.zip");
                using (var archive = ZipFile.Open(zipped, ZipArchiveMode.Create))
                {
                    archive.CreateEntry("readme.txt");
                    using var entry = archive.CreateEntry("Test Cart.smc").Open();
                    entry.Write(withHeader);
                }
                CheckBanks(SuperNintendoCartridge.Open(zipped, catalog), map, rom);

                var patched = (byte[])rom.Clone();
                patched[5] ^= 1;
                File.WriteAllBytes(plain, patched);
                Reject(plain, catalog, "differs from the retail cartridge");
                File.WriteAllBytes(plain, rom[..^1]);
                Reject(plain, catalog, "the cartridge holds");
                File.WriteAllBytes(plain, rom);
                Reject(plain, catalog with { InternalTitle = "OTHER CART" }, "the cartridge reports \"TEST CART\"");
            }
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
    }

    /// <summary>A 2bpp and a 4bpp character drawn through a tilemap with palette selection, flips and transparency.</summary>
    public static void CheckVideo()
    {
        if (SnesColor.ToRgba32(0x7FFF) != new Wol.Engine.Imaging.Rgba32(255, 255, 255) || SnesColor.ToRgba32(0x001F) != new Wol.Engine.Imaging.Rgba32(255, 0, 0)
            || SnesColor.ToRgba32(0x7C00) != new Wol.Engine.Imaging.Rgba32(0, 0, 255) || SnesColor.ToRgba32(0x0200).Green != 132)
            throw new InvalidOperationException("BGR555 colour expanded wrongly.");
        var video = new SnesVideo();
        void Colour(int index, ushort word) { video.Cgram[index * 2] = (byte)word; video.Cgram[index * 2 + 1] = (byte)(word >> 8); }
        void Word(int address, int word) { video.Vram[address] = (byte)word; video.Vram[address + 1] = (byte)(word >> 8); }
        var C = SnesColor.ToRgba32;
        Colour(0, 0x0421); Colour(1, 0x001F); Colour(2, 0x03E0); Colour(3, 0x7C00); Colour(5, 0x7FFF);

        // Mode 1, background 3 (2bpp): characters at $0000, tilemap at $4000 (32×32). Character 1's row 0 is
        // colours 1,2,3 (plane 0 = 1010 0000, plane 1 = 0110 0000). Tilemap row 0: character 1; character 1 with
        // palette 1 and both flips; nothing.
        video.BackgroundMode = 1;
        video.MainScreen = 0x04;
        video.ScreenBase[2] = 0x4000 >> 9;
        video.Vram[16] = 0b1010_0000;
        video.Vram[17] = 0b0110_0000;
        Word(0x4000, 0x0001);
        Word(0x4002, 0x0001 | 0x0400 | 0x4000 | 0x8000);
        // The first visible line shows layer line 1: with vertical scroll −1 (1023) it shows row 0.
        video.VerticalScroll[2] = 0x3FF;
        var screen = video.Render();
        if (screen.Width != 256 || screen.Height != 224) throw new InvalidOperationException("The screen has the wrong size.");
        if (screen.Pixel(0, 0) != C(0x001F) || screen.Pixel(1, 0) != C(0x03E0) || screen.Pixel(2, 0) != C(0x7C00) || screen.Pixel(3, 0) != C(0x0421))
            throw new InvalidOperationException("2bpp planes or the backdrop drawn wrongly.");
        if (screen.Pixel(8 + 7, 7) != C(0x7FFF) || screen.Pixel(8 + 7, 0) != C(0x0421) || screen.Pixel(16, 0) != C(0x0421))
            throw new InvalidOperationException("Palette selection, flips or transparency drawn wrongly.");
        video.VerticalScroll[2] = 0;
        if (video.Render().Pixel(0, 0) != C(0x0421)) throw new InvalidOperationException("The first visible line is not the layer's line 1.");
        video.VerticalScroll[2] = 0x3FF;
        video.HorizontalScroll[2] = 1;
        if (video.Render().Pixel(255, 0) != C(0x001F)) throw new InvalidOperationException("Scrolling does not wrap at the tilemap's width.");
        video.HorizontalScroll[2] = 0;

        // Mode 3, background 1 (8bpp): colour 9 at the top-left pixel (planes 0 and 3), characters at $8000.
        video.BackgroundMode = 3;
        video.MainScreen = 0x01;
        video.CharacterBase[0] = 4;
        video.ScreenBase[0] = 0x5000 >> 9;
        video.VerticalScroll[0] = 0x3FF;
        video.Vram[0x8000 + 64] = 0x80;
        video.Vram[0x8000 + 64 + 17] = 0x80;
        Word(0x5000, 0x0001);
        Colour(9, 0x7FFF);
        if (video.Render().Pixel(0, 0) != C(0x7FFF)) throw new InvalidOperationException("8bpp planes drawn wrongly.");

        // A 16×16 sprite (OBSEL size 0, large) at (−4, 10) from characters at $C000 (OBSEL base 3), palette 2,
        // priority 2, flipped across: its character 0's pixel (0,0) is colour 1 and character 1's pixel (0,0) colour 2.
        video.ObjectSelect = 3;
        video.MainScreen = 0x11;
        video.Vram[0xC000] = 0x80;
        video.Vram[0xC000 + 32 + 1] = 0x80;
        Colour(128 + 32 + 1, 0x001F);
        Colour(128 + 32 + 2, 0x03E0);
        video.Oam[0] = 0xFC;
        video.Oam[1] = 10;
        video.Oam[2] = 0x00;
        video.Oam[3] = 0x04 | 0x20 | 0x40;
        video.Oam[0x200] = 0b11;
        screen = video.Render();
        // Flipped: character 1 is on the left (screen x −4..3), its pixel (0,0) at x 3; character 0's at x 11.
        if (screen.Pixel(3, 10) != C(0x03E0) || screen.Pixel(11, 10) != C(0x001F) || screen.Pixel(3, 9) == C(0x03E0))
            throw new InvalidOperationException("A sprite's size, position, flip or palette was drawn wrongly.");
        // Mode 3: a priority-2 sprite is behind background 1's high tiles, a priority-3 sprite in front. Tile (1,0)
        // is character 0, high priority, colour 5 across its row 0 (planes 0 and 2).
        video.Vram[0x8000] = 0xFF;
        video.Vram[0x8000 + 16] = 0xFF;
        Word(0x5002, 0x0000 | 0x2000);
        video.Oam[0] = 8; video.Oam[1] = 0; video.Oam[3] = 0x04 | 0x20;
        video.Oam[0x200] = 0;
        if (video.Render().Pixel(8, 0) != C(0x7FFF)) throw new InvalidOperationException("A priority-2 sprite was drawn over a high background tile.");
        video.Oam[3] = 0x04 | 0x30;
        if (video.Render().Pixel(8, 0) != C(0x001F)) throw new InvalidOperationException("A priority-3 sprite was drawn behind a background.");
        // Sprite 1 at the same place in another palette: the lower-numbered sprite covers the higher.
        video.Oam[4] = 8; video.Oam[5] = 0; video.Oam[6] = 0x00; video.Oam[7] = 0x02 | 0x30;
        Colour(128 + 16 + 1, 0x7C00);
        if (video.Render().Pixel(8, 0) != C(0x001F)) throw new InvalidOperationException("A higher-numbered sprite covered a lower one.");
        video.Oam[0] = 0xF0; video.Oam[1] = 0xF0;
        if (video.Render().Pixel(8, 0) != C(0x7C00)) throw new InvalidOperationException("A sprite was not drawn.");
        // Range: only the first 32 sprites on a line are drawn.
        var range = new SnesVideo { ObjectSelect = 3, MainScreen = 0x10, BackgroundMode = 1 };
        range.Vram[0xC000] = 0x80;
        range.Cgram[(128 + 1) * 2] = 0x1F;
        for (int sprite = 0; sprite < 128; sprite++) { range.Oam[sprite * 4] = (byte)(sprite < 33 ? sprite * 7 : 0); range.Oam[sprite * 4 + 1] = (byte)(sprite < 33 ? 50 : 0xF0); }
        var ranged = range.Render();
        if (ranged.Pixel(31 * 7, 50) != C(0x001F) || ranged.Pixel(32 * 7, 50) == C(0x001F))
            throw new InvalidOperationException("The 32-sprite limit on a line is wrong.");
    }

    private static void CheckBanks(SuperNintendoCartridge cartridge, SuperNintendoCartridge.Mapping map, byte[] rom)
    {
        if (cartridge.InternalTitle != "TEST CART" || cartridge.Map != map) throw new InvalidOperationException("The cartridge reported the wrong identity.");
        var banks = cartridge.Banks;
        int bankSize = SuperNintendoCartridge.BankSize(map);
        if (banks.Count != 3) throw new InvalidOperationException($"{map}: expected 3 banks, got {banks.Count}.");
        for (int i = 0; i < 3; i++)
        {
            if (banks[i].Bank != SuperNintendoCartridge.FirstBank(map) + i || banks[i].Bytes.Length != bankSize || banks[i].Bytes[1] != 0xA0 + i)
                throw new InvalidOperationException($"{map}: bank {i} is not where the CPU addresses it.");
            if (!banks[i].Bytes.AsSpan().SequenceEqual(rom.AsSpan(i * bankSize, bankSize))) throw new InvalidOperationException($"{map}: bank {i} changed ROM bytes.");
        }
    }

    private static void Reject(string path, SuperNintendoCartridge.Catalog catalog, string reason)
    {
        try { SuperNintendoCartridge.Open(path, catalog); }
        catch (InvalidDataException rejected) when (rejected.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("A cartridge that should be rejected for \"" + reason + "\" was accepted.");
    }
}
