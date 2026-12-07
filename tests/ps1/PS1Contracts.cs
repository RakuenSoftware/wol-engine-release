// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.PS1;

internal static class PS1Contracts
{
    public static void CheckAssemblyIsolation()
    {
        var ps1Asm = typeof(PlayStationDisc).Assembly;
        var coreAsm = typeof(RasterImage).Assembly;
        if (ps1Asm == coreAsm) throw new InvalidOperationException("WolEngine.PS1 must be a separate assembly from WolEngine.Core.");
        foreach (var dependency in ps1Asm.GetReferencedAssemblies())
        {
            if (dependency.Name is not { } name || (!name.StartsWith("System", StringComparison.Ordinal) && name != "WolEngine.Core"))
                throw new InvalidOperationException("WolEngine.PS1 depends on an unexpected assembly: " + dependency.Name);
        }
        if (typeof(IPS1Disc).Assembly != ps1Asm
            || typeof(Ps1GpuCanvas).Assembly != ps1Asm
            || typeof(Ps1GteProjection).Assembly != ps1Asm
            || typeof(Ps1Color).Assembly != ps1Asm)
            throw new InvalidOperationException("PS1 types must live in WolEngine.PS1.");
    }

    /// <summary>A synthetic MODE2/2352 image: volume descriptor, root directory, SYSTEM.CNF and one data file.</summary>
    public static void CheckPlayStationDisc()
    {
        const int Sectors = 22;
        var image = new byte[Sectors * PlayStationDisc.RawSectorSize];
        void Put(int sector, byte[] data)
        {
            int at = sector * PlayStationDisc.RawSectorSize;
            image[at + 15] = 2;     // mode 2
            image[at + 18] = 0x08;  // Form 1 data
            Array.Copy(data, 0, image, at + 24, Math.Min(data.Length, PlayStationDisc.UserDataSize));
        }
        byte[] Ascii(string text, int length) { var bytes = new byte[length]; Array.Fill(bytes, (byte)' '); System.Text.Encoding.ASCII.GetBytes(text).CopyTo(bytes, 0); return bytes; }
        byte[] Record(int sector, int size, string name, bool directory)
        {
            var record = new byte[33 + name.Length + (name.Length % 2 == 0 ? 1 : 0)];
            record[0] = (byte)record.Length;
            BitConverter.GetBytes(sector).CopyTo(record, 2);
            BitConverter.GetBytes(size).CopyTo(record, 10);
            record[25] = (byte)(directory ? 2 : 0);
            record[32] = (byte)name.Length;
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(record, 33);
            return record;
        }
        byte[] boot = System.Text.Encoding.ASCII.GetBytes("BOOT = cdrom:\\TEST_000.00;1\r\n"), data = System.Text.Encoding.ASCII.GetBytes("engine disc contract");
        var descriptor = new byte[PlayStationDisc.UserDataSize];
        descriptor[0] = 1;
        System.Text.Encoding.ASCII.GetBytes("CD001").CopyTo(descriptor, 1);
        Ascii("PLAYSTATION", 32).CopyTo(descriptor, 8);
        Ascii("TEST-00000", 32).CopyTo(descriptor, 40);
        Record(18, PlayStationDisc.UserDataSize, "\0", true).CopyTo(descriptor, 156);
        Put(16, descriptor);
        var root = new List<byte>();
        root.AddRange(Record(18, PlayStationDisc.UserDataSize, "\0", true));
        root.AddRange(Record(18, PlayStationDisc.UserDataSize, "\u0001", true));
        root.AddRange(Record(19, boot.Length, "SYSTEM.CNF;1", false));
        root.AddRange(Record(20, data.Length, "DATA.BIN;1", false));
        Put(18, root.ToArray());
        Put(19, boot);
        Put(20, data);
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "engine-ps1-disc-" + Guid.NewGuid().ToString("N")), path = System.IO.Path.Combine(folder, "disc.bin");
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            System.IO.File.WriteAllBytes(path, image);
            string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var files = new Dictionary<string, string> { ["SYSTEM.CNF"] = Digest(boot), ["DATA.BIN"] = Digest(data) };
            var catalog = new PlayStationDisc.Catalog("Test", "TEST-00000", "BOOT = cdrom:\\TEST_000.00;1", files, new Dictionary<string, string>());
            using (IPS1Disc disc = PlayStationDisc.Open(path, catalog))
            {
                if (System.Text.Encoding.ASCII.GetString(disc.ReadFile("DATA.BIN")) != "engine disc contract" || disc.PathAt(20) != "DATA.BIN")
                    throw new InvalidOperationException("A PlayStation disc reads verified files and locates them by sector.");
                bool refused = false;
                try { disc.ReadFile("OTHER.BIN"); } catch (InvalidOperationException) { refused = true; }
                if (!refused) throw new InvalidOperationException("A PlayStation disc refuses files outside its catalog.");
            }
            void Rejects(PlayStationDisc.Catalog other, string disk, string message)
            {
                try { using var opened = PlayStationDisc.Open(disk, other); }
                catch (System.IO.InvalidDataException)
                {
                    try { using var exclusive = new System.IO.FileStream(disk, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
                    catch (System.IO.IOException) { throw new InvalidOperationException("A rejected PlayStation disc image is closed: " + message); }
                    return;
                }
                throw new InvalidOperationException(message);
            }
            Rejects(catalog with { FileDigests = new Dictionary<string, string> { ["SYSTEM.CNF"] = Digest(data) } }, path, "A modified file is rejected.");
            Rejects(catalog with { VolumeIdentifier = "TEST-00001" }, path, "Another disc is rejected.");
            string truncated = System.IO.Path.Combine(folder, "truncated.bin");
            System.IO.File.WriteAllBytes(truncated, image[..(image.Length - 1)]);
            Rejects(catalog, truncated, "An image that is not whole 2352-byte sectors is rejected.");
            string compressed = System.IO.Path.Combine(folder, "disc.chd");
            System.IO.File.WriteAllBytes(compressed, new byte[16]);
            Rejects(catalog, compressed, "Compressed images are rejected.");
        }
        finally { System.IO.Directory.Delete(folder, true); }
    }

    public static void CheckPs1Color()
    {
        if (Ps1Color.ToRgba32(0) != default) throw new InvalidOperationException("0x0000 must decode to transparent.");
        ushort white = Ps1Color.FromRgb8(255, 255, 255, stp: true);
        if (white != 0xFFFF) throw new InvalidOperationException("White with STP must pack to 0xFFFF.");
        var decoded = Ps1Color.ToRgba32(white);
        if (decoded != new Rgba32(255, 255, 255, 255)) throw new InvalidOperationException("0xFFFF must decode to opaque white.");
    }

    public static void CheckPs1Tim()
    {
        // Build a minimal 4bpp TIM (4x1 pixels, 16-entry CLUT) with index 1 = red, index 2 = blue.
        var tim = new byte[8 + (12 + 32) + (12 + 2)];
        BitConverter.GetBytes(0x10u).CopyTo(tim, 0);
        BitConverter.GetBytes(0x08u).CopyTo(tim, 4); // 4bpp + CLUT
        int c = 8;
        BitConverter.GetBytes(12 + 32).CopyTo(tim, c);
        BitConverter.GetBytes((ushort)16).CopyTo(tim, c + 8);
        BitConverter.GetBytes((ushort)1).CopyTo(tim, c + 10);
        BitConverter.GetBytes(Ps1Color.FromRgb8(255, 0, 0)).CopyTo(tim, c + 12 + 2);
        BitConverter.GetBytes(Ps1Color.FromRgb8(0, 0, 255)).CopyTo(tim, c + 12 + 4);
        int p = c + 44;
        BitConverter.GetBytes(12 + 2).CopyTo(tim, p);
        BitConverter.GetBytes((ushort)1).CopyTo(tim, p + 8); // 1 halfword = 4 pixels in 4bpp
        BitConverter.GetBytes((ushort)1).CopyTo(tim, p + 10);
        tim[p + 12] = 0x21; // pixel 0 = index 1 (red), pixel 1 = index 2 (blue)
        tim[p + 13] = 0x00; // pixels 2,3 = index 0 (transparent)

        var parsed = Ps1Tim.Parse(tim);
        if (parsed.BitsPerPixel != 4 || parsed.PixelWidth != 4 || parsed.Height != 1)
            throw new InvalidOperationException("Ps1Tim header mismatch.");
        var raster = parsed.Decode();
        if (raster.Pixel(0, 0) != new Rgba32(255, 0, 0, 255) || raster.Pixel(1, 0) != new Rgba32(0, 0, 255, 255) || raster.Pixel(2, 0) != default)
            throw new InvalidOperationException("Ps1Tim 4bpp CLUT decode mismatch.");
    }

    public static void CheckPs1Exe()
    {
        var exe = new byte[Ps1Exe.HeaderSize + 16];
        System.Text.Encoding.ASCII.GetBytes("PS-X EXE").CopyTo(exe, 0);
        BitConverter.GetBytes(0x80010000u).CopyTo(exe, 0x10);
        BitConverter.GetBytes(0x80010000u).CopyTo(exe, 0x18);
        BitConverter.GetBytes(16u).CopyTo(exe, 0x1C);
        BitConverter.GetBytes(0x12345678u).CopyTo(exe, Ps1Exe.HeaderSize + 4);

        var parsed = Ps1Exe.Parse(exe);
        if (parsed.LoadAddress != 0x80010000u || BitConverter.ToUInt32(parsed.Slice(0x80010004u, 4)) != 0x12345678u)
            throw new InvalidOperationException("Ps1Exe address mapping failed.");
    }

    public static void CheckPs1GpuCanvas()
    {
        var canvas = new Ps1GpuCanvas();
        canvas.BeginFrame(4, black: true, page: 0, dither: false);
        canvas.Order(1, () => canvas.Tile(4, 4, 8, 8, 255, 0, 0, semi: false));
        canvas.EndFrame();
        if (canvas.Levels != 1 || canvas.ImageHeight != Ps1GpuCanvas.FrameHeight)
            throw new InvalidOperationException("Opaque PS1 canvas frame must produce 1 transfer level.");
        int offset = (4 * Ps1GpuCanvas.FrameWidth + 4) * 4;
        if (canvas.Pixels[offset] != 31 || canvas.Pixels[offset + 1] != 0 || canvas.Pixels[offset + 2] != 0)
            throw new InvalidOperationException("Opaque red tile did not rasterize to 5-bit red.");
    }

    public static void CheckPs1GteProjection()
    {
        var (screen, _) = Ps1GteProjection.Project(new Vector3(0f, 0f, -100f), 256f, 16f, 1f);
        if (MathF.Abs(screen.X) > 1e-4f || MathF.Abs(screen.Y) > 1e-4f)
            throw new InvalidOperationException("Center point must project to origin.");
        if (!Ps1GteProjection.GpuDrops(new Vector2(-600, 0), new Vector2(600, 0), new Vector2(0, 10)))
            throw new InvalidOperationException("Triangle wider than 1023 pixels must be dropped by PS1 GPU.");
    }
}
