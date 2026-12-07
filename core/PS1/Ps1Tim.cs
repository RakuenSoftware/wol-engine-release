// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Wol.Engine.Imaging;

namespace Wol.Engine.PS1;

/// <summary>
/// Standard PlayStation 1 TIM image parser (magic <c>0x10</c>): 4-bit indexed, 8-bit indexed,
/// 16-bit direct (ABGR1555) and 24-bit direct images with optional CLUT block.
/// </summary>
public sealed class Ps1Tim
{
    public int BitsPerPixel { get; }
    public bool HasClut { get; }
    public ushort ClutX { get; }
    public ushort ClutY { get; }
    public ushort ClutWidth { get; }
    public ushort ClutHeight { get; }
    public ushort[] Clut { get; }

    public ushort ImageX { get; }
    public ushort ImageY { get; }
    /// <summary>Image width in 16-bit VRAM halfwords.</summary>
    public ushort VramWidth { get; }
    /// <summary>Image height in pixels.</summary>
    public ushort Height { get; }
    /// <summary>Image width in pixels.</summary>
    public int PixelWidth => BitsPerPixel switch { 4 => VramWidth * 4, 8 => VramWidth * 2, 16 => VramWidth, 24 => VramWidth * 2 / 3, _ => VramWidth };
    public int PixelDataOffset { get; }
    public int PixelDataLength { get; }

    private readonly byte[] _data;

    private Ps1Tim(
        byte[] data, int bpp, bool hasClut,
        ushort clutX, ushort clutY, ushort clutW, ushort clutH, ushort[] clut,
        ushort imageX, ushort imageY, ushort vramWidth, ushort height,
        int pixelOffset, int pixelLength)
    {
        _data = data;
        BitsPerPixel = bpp;
        HasClut = hasClut;
        ClutX = clutX; ClutY = clutY; ClutWidth = clutW; ClutHeight = clutH; Clut = clut;
        ImageX = imageX; ImageY = imageY; VramWidth = vramWidth; Height = height;
        PixelDataOffset = pixelOffset;
        PixelDataLength = pixelLength;
    }

    public static Ps1Tim Parse(byte[] data, int offset = 0)
    {
        if (offset < 0 || offset + 20 > data.Length)
            throw new InvalidDataException("TIM data is truncated.");
        if ((BitConverter.ToUInt32(data, offset) & 0xFF) != 0x10)
            throw new InvalidDataException("Not a PlayStation 1 TIM image (expected magic 0x10).");
        uint flags = BitConverter.ToUInt32(data, offset + 4);
        int bpp = (flags & 3) switch { 0 => 4, 1 => 8, 2 => 16, 3 => 24, _ => throw new InvalidDataException("Unsupported TIM pixel mode.") };
        bool hasClut = (flags & 8) != 0;
        int cursor = offset + 8;

        ushort clutX = 0, clutY = 0, clutW = 0, clutH = 0;
        ushort[] clut = Array.Empty<ushort>();
        if (hasClut)
        {
            if (cursor + 12 > data.Length) throw new InvalidDataException("TIM CLUT header is truncated.");
            int clutSize = BitConverter.ToInt32(data, cursor);
            if (clutSize < 12 || cursor + clutSize > data.Length) throw new InvalidDataException("TIM CLUT block is truncated.");
            clutX = BitConverter.ToUInt16(data, cursor + 4);
            clutY = BitConverter.ToUInt16(data, cursor + 6);
            clutW = BitConverter.ToUInt16(data, cursor + 8);
            clutH = BitConverter.ToUInt16(data, cursor + 10);
            int entries = (clutSize - 12) / 2;
            clut = new ushort[entries];
            for (int i = 0; i < entries; i++)
                clut[i] = BitConverter.ToUInt16(data, cursor + 12 + i * 2);
            cursor += clutSize;
        }

        if (cursor + 12 > data.Length) throw new InvalidDataException("TIM pixel header is truncated.");
        int pixelBlockSize = BitConverter.ToInt32(data, cursor);
        if (pixelBlockSize < 12 || cursor + pixelBlockSize > data.Length) throw new InvalidDataException("TIM pixel block is truncated.");
        ushort imageX = BitConverter.ToUInt16(data, cursor + 4);
        ushort imageY = BitConverter.ToUInt16(data, cursor + 6);
        ushort vramW = BitConverter.ToUInt16(data, cursor + 8);
        ushort height = BitConverter.ToUInt16(data, cursor + 10);
        return new Ps1Tim(data, bpp, hasClut, clutX, clutY, clutW, clutH, clut, imageX, imageY, vramW, height, cursor + 12, pixelBlockSize - 12);
    }

    /// <summary>Decodes the TIM into an RGBA8 <see cref="RasterImage"/> using palette row <paramref name="paletteRow"/> for indexed modes.</summary>
    public RasterImage Decode(int paletteRow = 0)
    {
        int width = PixelWidth;
        var image = new RasterImage(width, Height, RasterFormat.Rgba8);
        int rowStride = VramWidth * 2;
        int paletteBase = paletteRow * ClutWidth;
        for (int y = 0; y < Height; y++)
        {
            int rowStart = PixelDataOffset + y * rowStride;
            for (int x = 0; x < width; x++)
            {
                Rgba32 colour;
                if (BitsPerPixel == 4)
                {
                    byte b = _data[rowStart + (x >> 1)];
                    int index = (x & 1) == 0 ? (b & 0xF) : (b >> 4);
                    colour = paletteBase + index < Clut.Length ? Ps1Color.ToRgba32(Clut[paletteBase + index]) : default;
                }
                else if (BitsPerPixel == 8)
                {
                    int index = _data[rowStart + x];
                    colour = paletteBase + index < Clut.Length ? Ps1Color.ToRgba32(Clut[paletteBase + index]) : default;
                }
                else if (BitsPerPixel == 16)
                {
                    colour = Ps1Color.ToRgba32(BitConverter.ToUInt16(_data, rowStart + x * 2));
                }
                else
                {
                    int p = rowStart + x * 3;
                    colour = new Rgba32(_data[p], _data[p + 1], _data[p + 2], 255);
                }
                image.SetPixel(x, y, colour);
            }
        }
        return image;
    }
}
