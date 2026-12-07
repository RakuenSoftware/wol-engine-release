// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text;

namespace Wol.Engine.PS1;

/// <summary>
/// Standard PlayStation 1 <c>PS-X EXE</c> executable header parser and virtual-address reader.
/// </summary>
public sealed class Ps1Exe
{
    public const int HeaderSize = 0x800;

    private readonly byte[] _data;

    public uint InitialPc { get; }
    public uint InitialGp { get; }
    public uint LoadAddress { get; }
    public uint TextSize { get; }
    public uint StackBase { get; }
    public uint StackOffset { get; }

    private Ps1Exe(byte[] data, uint pc, uint gp, uint loadAddress, uint textSize, uint stackBase, uint stackOffset)
    {
        _data = data;
        InitialPc = pc;
        InitialGp = gp;
        LoadAddress = loadAddress;
        TextSize = textSize;
        StackBase = stackBase;
        StackOffset = stackOffset;
    }

    public static Ps1Exe Parse(byte[] data)
    {
        if (data.Length < HeaderSize || Encoding.ASCII.GetString(data, 0, 8) != "PS-X EXE")
            throw new InvalidDataException("Not a PlayStation 1 PS-X EXE executable.");
        uint pc = BitConverter.ToUInt32(data, 0x10);
        uint gp = BitConverter.ToUInt32(data, 0x14);
        uint loadAddress = BitConverter.ToUInt32(data, 0x18);
        uint textSize = BitConverter.ToUInt32(data, 0x1C);
        uint stackBase = BitConverter.ToUInt32(data, 0x30);
        uint stackOffset = BitConverter.ToUInt32(data, 0x34);
        if ((long)HeaderSize + textSize > data.Length)
            throw new InvalidDataException("PS-X EXE text section extends past end of file.");
        return new Ps1Exe(data, pc, gp, loadAddress, textSize, stackBase, stackOffset);
    }

    /// <summary>Maps a PlayStation 1 RAM address (e.g. <c>0x80010000</c>) to a byte offset in the executable file.</summary>
    public int AddressToOffset(uint ramAddress)
    {
        uint masked = ramAddress & 0x1FFFFFFFu;
        uint baseAddr = LoadAddress & 0x1FFFFFFFu;
        if (masked < baseAddr || masked - baseAddr >= TextSize)
            throw new ArgumentOutOfRangeException(nameof(ramAddress), $"Address 0x{ramAddress:X8} is outside executable range.");
        return HeaderSize + (int)(masked - baseAddr);
    }

    public ReadOnlySpan<byte> Slice(uint ramAddress, int length) =>
        _data.AsSpan(AddressToOffset(ramAddress), length);
}
