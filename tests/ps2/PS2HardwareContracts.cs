// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Text;
using Wol.Engine.Install.PS2;

namespace Wol.Engine.Tests;

internal static class PS2HardwareContracts
{
    public static void Check()
    {
        foreach (var dependency in typeof(PS2Gs).Assembly.GetReferencedAssemblies())
            if (dependency.Name is not { } name || (!name.StartsWith("System", StringComparison.Ordinal) && name != "WolEngine.Core"))
                throw new InvalidOperationException($"WolEngine.PS2 depends on unexpected assembly: {dependency.Name}");

        CheckGs();
        CheckElf();
        CheckVag();
    }

    private static void CheckGs()
    {
        if (PS2Gs.ExpandAlpha(0) != 0 || PS2Gs.ExpandAlpha(0x40) != 128 || PS2Gs.ExpandAlpha(0x80) != 255 || PS2Gs.ExpandAlpha(0xFF) != 255)
            throw new InvalidOperationException("PS2 GS 7-bit alpha expansion mismatch.");

        // CSM1 swaps blocks [8..15] and [16..23] in each 32-entry band.
        if (PS2Gs.UnswizzleClutCsm1Index(0) != 0 || PS2Gs.UnswizzleClutCsm1Index(8) != 16 || PS2Gs.UnswizzleClutCsm1Index(16) != 8)
            throw new InvalidOperationException("PS2 GS CSM1 index mapping mismatch.");

        byte[] clut = new byte[256 * 4];
        for (int i = 0; i < 256; i++)
        {
            int dst = PS2Gs.UnswizzleClutCsm1Index(i) * 4;
            clut[dst] = (byte)i;
            clut[dst + 1] = (byte)(255 - i);
            clut[dst + 2] = 0x55;
            clut[dst + 3] = 0x80;
        }
        var img8 = PS2Gs.DecodePsmt8(new byte[] { 0, 8, 16, 255 }, clut, 2, 2);
        if (img8.Pixel(1, 0) != new Imaging.Rgba32(8, 247, 0x55, 255) || img8.Pixel(0, 1) != new Imaging.Rgba32(16, 239, 0x55, 255))
            throw new InvalidOperationException("PS2 GS PSMT8 decode mismatch.");

        byte[] clut4 = new byte[16 * 4];
        clut4[3 * 4] = 10; clut4[3 * 4 + 1] = 20; clut4[3 * 4 + 2] = 30; clut4[3 * 4 + 3] = 0x40;
        clut4[12 * 4] = 40; clut4[12 * 4 + 1] = 50; clut4[12 * 4 + 2] = 60; clut4[12 * 4 + 3] = 0x80;
        var img4 = PS2Gs.DecodePsmt4(new byte[] { 0xC3 }, clut4, 2, 1);
        if (img4.Pixel(0, 0) != new Imaging.Rgba32(10, 20, 30, 128) || img4.Pixel(1, 0) != new Imaging.Rgba32(40, 50, 60, 255))
            throw new InvalidOperationException("PS2 GS PSMT4 decode mismatch.");
    }

    private static void CheckElf()
    {
        byte[] elf = new byte[128];
        elf[0] = 0x7F; elf[1] = (byte)'E'; elf[2] = (byte)'L'; elf[3] = (byte)'F';
        elf[4] = 1; elf[5] = 1; elf[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(18, 2), PS2Elf.MachineMips);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(24, 4), 0x00100000);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(28, 4), 52);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(42, 2), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(44, 2), 1);

        // PT_LOAD at file offset 96, vaddr 0x00100000, size 32
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(52, 4), PS2Elf.SegmentTypeLoad);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(56, 4), 96);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(60, 4), 0x00100000);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(68, 4), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(72, 4), 32);
        Encoding.ASCII.GetBytes("SLUS_204.69\0").CopyTo(elf, 96);

        var parsed = PS2Elf.Parse(elf);
        if (parsed.EntryPoint != 0x00100000 || parsed.Machine != PS2Elf.MachineMips || parsed.Segments.Count != 1)
            throw new InvalidOperationException("PS2Elf header/segment parse mismatch.");
        if (!parsed.TryVirtualToFileOffset(0x00100004, out int off) || off != 100)
            throw new InvalidOperationException("PS2Elf VA-to-file-offset mismatch.");
        if (parsed.ReadNullTerminatedAscii(0x00100000) != "SLUS_204.69")
            throw new InvalidOperationException("PS2Elf virtual string read mismatch.");
    }

    private static void CheckVag()
    {
        byte[] vag = new byte[PS2Vag.HeaderSize + PS2Vag.BlockBytes * 2];
        Encoding.ASCII.GetBytes("VAGp").CopyTo(vag, 0);
        BinaryPrimitives.WriteUInt32BigEndian(vag.AsSpan(4, 4), 0x20);
        BinaryPrimitives.WriteUInt32BigEndian(vag.AsSpan(12, 4), PS2Vag.BlockBytes * 2);
        BinaryPrimitives.WriteUInt32BigEndian(vag.AsSpan(16, 4), 48000);
        Encoding.ASCII.GetBytes("TEST_SFX").CopyTo(vag, 32);

        // Block 0: loop start (0x04), filter 0, shift 0, non-zero nibbles
        vag[PS2Vag.HeaderSize] = 0x00;
        vag[PS2Vag.HeaderSize + 1] = 0x04;
        vag[PS2Vag.HeaderSize + 2] = 0x21;
        // Block 1: loop end + repeat (0x03)
        vag[PS2Vag.HeaderSize + PS2Vag.BlockBytes] = 0x00;
        vag[PS2Vag.HeaderSize + PS2Vag.BlockBytes + 1] = 0x03;

        var decoded = PS2Vag.Decode(vag);
        if (decoded.SampleRate != 48000 || decoded.Name != "TEST_SFX" || decoded.Samples.Length != 56)
            throw new InvalidOperationException("PS2Vag header/length mismatch.");
        if (decoded.LoopStartSample != 0 || decoded.LoopEndSample != 56)
            throw new InvalidOperationException($"PS2Vag loop points mismatch: {decoded.LoopStartSample}..{decoded.LoopEndSample}.");
        if (decoded.Samples[0] == 0 || decoded.Samples[1] == 0)
            throw new InvalidOperationException("PS2Vag ADPCM decode produced silence for non-zero nibbles.");
    }
}
