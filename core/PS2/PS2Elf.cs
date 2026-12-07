// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// Reader for PlayStation 2 32-bit little-endian MIPS ELF executables (EE main ELF and IOP IRX modules).
/// </summary>
public sealed class PS2Elf
{
    public const ushort MachineMips = 8;
    public const uint SegmentTypeLoad = 1;

    /// <summary>A loadable program segment (<c>PT_LOAD</c>) mapping a virtual address range to file bytes.</summary>
    public readonly record struct LoadSegment(uint VirtualAddress, int FileOffset, int FileSize, uint MemorySize, uint Flags);

    private readonly byte[] _data;
    private readonly LoadSegment[] _segments;

    public uint EntryPoint { get; }
    public ushort Machine { get; }
    public IReadOnlyList<LoadSegment> Segments => _segments;

    private PS2Elf(byte[] data, uint entryPoint, ushort machine, LoadSegment[] segments)
    {
        _data = data;
        EntryPoint = entryPoint;
        Machine = machine;
        _segments = segments;
    }

    /// <summary>Parses a 32-bit little-endian ELF image.</summary>
    public static PS2Elf Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 52 || data[0] != 0x7F || data[1] != (byte)'E' || data[2] != (byte)'L' || data[3] != (byte)'F')
            throw new InvalidDataException("Not an ELF binary.");
        if (data[4] != 1 || data[5] != 1)
            throw new InvalidDataException("Expected a 32-bit little-endian PS2 ELF binary.");

        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18, 2));
        uint entry = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24, 4));
        uint phoff = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28, 4));
        ushort phentsize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(42, 2));
        ushort phnum = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(44, 2));

        var segments = new List<LoadSegment>(phnum);
        if (phoff > 0 && phentsize >= 32)
        {
            for (int i = 0; i < phnum; i++)
            {
                long offset = (long)phoff + (long)i * phentsize;
                if (offset + 32 > data.Length) throw new InvalidDataException("Truncated ELF program header table.");
                var header = data.AsSpan((int)offset, 32);
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(header[0..4]);
                if (type != SegmentTypeLoad) continue;
                uint fileOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
                uint vaddr = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
                uint filesz = BinaryPrimitives.ReadUInt32LittleEndian(header[16..20]);
                uint memsz = BinaryPrimitives.ReadUInt32LittleEndian(header[20..24]);
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header[24..28]);
                if ((long)fileOffset + filesz > data.Length)
                    throw new InvalidDataException("ELF PT_LOAD segment extends past end of file.");
                segments.Add(new LoadSegment(vaddr, (int)fileOffset, (int)filesz, memsz, flags));
            }
        }
        return new PS2Elf(data, entry, machine, segments.ToArray());
    }

    /// <summary>Translates an EE/IOP virtual address into a file offset within a <c>PT_LOAD</c> segment.</summary>
    public bool TryVirtualToFileOffset(uint virtualAddress, out int fileOffset)
    {
        foreach (var seg in _segments)
        {
            if (virtualAddress >= seg.VirtualAddress && virtualAddress - seg.VirtualAddress < (uint)seg.FileSize)
            {
                fileOffset = seg.FileOffset + (int)(virtualAddress - seg.VirtualAddress);
                return true;
            }
        }
        fileOffset = -1;
        return false;
    }

    /// <summary>Reads <paramref name="length"/> bytes from virtual memory.</summary>
    public ReadOnlySpan<byte> ReadVirtual(uint virtualAddress, int length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        foreach (var seg in _segments)
        {
            if (virtualAddress >= seg.VirtualAddress)
            {
                long delta = virtualAddress - seg.VirtualAddress;
                if (delta + length <= seg.FileSize)
                    return _data.AsSpan(seg.FileOffset + (int)delta, length);
            }
        }
        throw new InvalidDataException($"Virtual address 0x{virtualAddress:X8} (+{length}) is not mapped in any PT_LOAD segment.");
    }

    /// <summary>Reads a null-terminated ASCII string from virtual memory.</summary>
    public string ReadNullTerminatedAscii(uint virtualAddress, int maxLength = 256)
    {
        if (!TryVirtualToFileOffset(virtualAddress, out int start))
            throw new InvalidDataException($"Virtual address 0x{virtualAddress:X8} is not mapped.");
        int end = start;
        int limit = Math.Min(_data.Length, start + maxLength);
        while (end < limit && _data[end] != 0) end++;
        return Encoding.ASCII.GetString(_data, start, end - start);
    }
}
