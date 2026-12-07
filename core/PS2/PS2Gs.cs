// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Imaging;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// PlayStation 2 Graphics Synthesizer (GS) colour, CLUT, and texture pixel decoders.
/// </summary>
public static class PS2Gs
{
    /// <summary>
    /// Expands a PS2 GS 7-bit alpha value (<c>0x00..0x80</c>) to standard 8-bit alpha (<c>0..255</c>).
    /// </summary>
    public static byte ExpandAlpha(byte ps2Alpha) => ps2Alpha >= 0x80 ? (byte)255 : (byte)(ps2Alpha * 2);

    /// <summary>
    /// Maps a logical 8-bit palette index (<c>0..255</c>) to its GS CSM1 storage index,
    /// where the two middle 8-entry blocks of every 32-entry band are swapped.
    /// </summary>
    public static int UnswizzleClutCsm1Index(int index)
    {
        int block = index & 0x18;
        if (block == 0x08) return index + 8;
        if (block == 0x10) return index - 8;
        return index;
    }

    /// <summary>
    /// Unswizzles a 256-entry RGBA32 CSM1 CLUT (1024 bytes) into linear RGBA32 order.
    /// </summary>
    public static byte[] UnswizzleClutCsm1(ReadOnlySpan<byte> rawRgba, bool expandAlpha = true)
    {
        if (rawRgba.Length < 256 * 4)
            throw new ArgumentException("A 256-entry RGBA32 CLUT requires at least 1024 bytes.", nameof(rawRgba));
        byte[] linear = new byte[256 * 4];
        for (int i = 0; i < 256; i++)
        {
            int src = UnswizzleClutCsm1Index(i) * 4;
            int dst = i * 4;
            linear[dst] = rawRgba[src];
            linear[dst + 1] = rawRgba[src + 1];
            linear[dst + 2] = rawRgba[src + 2];
            linear[dst + 3] = expandAlpha ? ExpandAlpha(rawRgba[src + 3]) : rawRgba[src + 3];
        }
        return linear;
    }

    /// <summary>
    /// Decodes an 8-bit paletted GS texture (PSMT8) into a portable RGBA8 <see cref="RasterImage"/>.
    /// </summary>
    public static RasterImage DecodePsmt8(
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> clutRgba,
        int width,
        int height,
        bool csm1Clut = true,
        bool expandAlpha = true)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int count = checked(width * height);
        if (indices.Length < count) throw new ArgumentException("Index buffer is smaller than width * height.", nameof(indices));
        if (clutRgba.Length < 256 * 4) throw new ArgumentException("CLUT buffer requires at least 1024 bytes.", nameof(clutRgba));

        ReadOnlySpan<byte> palette = csm1Clut ? UnswizzleClutCsm1(clutRgba, expandAlpha) : clutRgba;
        byte[] pixels = new byte[checked(count * 4)];
        for (int i = 0; i < count; i++)
        {
            int p = indices[i] * 4;
            int d = i * 4;
            pixels[d] = palette[p];
            pixels[d + 1] = palette[p + 1];
            pixels[d + 2] = palette[p + 2];
            pixels[d + 3] = !csm1Clut && expandAlpha ? ExpandAlpha(palette[p + 3]) : palette[p + 3];
        }
        return new RasterImage(width, height, RasterFormat.Rgba8, pixels);
    }

    /// <summary>
    /// Decodes a 4-bit paletted GS texture (PSMT4, low nibble first) into a portable RGBA8 <see cref="RasterImage"/>.
    /// </summary>
    public static RasterImage DecodePsmt4(
        ReadOnlySpan<byte> nibbles,
        ReadOnlySpan<byte> clutRgba,
        int width,
        int height,
        bool expandAlpha = true)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int count = checked(width * height);
        int needed = (count + 1) / 2;
        if (nibbles.Length < needed) throw new ArgumentException("Nibble buffer is smaller than ceil(width * height / 2).", nameof(nibbles));
        if (clutRgba.Length < 16 * 4) throw new ArgumentException("PSMT4 CLUT buffer requires at least 64 bytes.", nameof(clutRgba));

        byte[] pixels = new byte[checked(count * 4)];
        for (int i = 0; i < count; i++)
        {
            byte packed = nibbles[i >> 1];
            int entry = (i & 1) == 0 ? (packed & 0x0F) : (packed >> 4);
            int p = entry * 4;
            int d = i * 4;
            pixels[d] = clutRgba[p];
            pixels[d + 1] = clutRgba[p + 1];
            pixels[d + 2] = clutRgba[p + 2];
            pixels[d + 3] = expandAlpha ? ExpandAlpha(clutRgba[p + 3]) : clutRgba[p + 3];
        }
        return new RasterImage(width, height, RasterFormat.Rgba8, pixels);
    }

    /// <summary>
    /// Unswizzles a GS PSMT8 texture transferred as PSMCT32 back into linear row-major 8-bit indices.
    /// </summary>
    public static byte[] UnswizzlePsmt8(ReadOnlySpan<byte> swizzled, int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int count = checked(width * height);
        if (swizzled.Length < count) throw new ArgumentException("Swizzled buffer is smaller than width * height.", nameof(swizzled));

        byte[] linear = new byte[count];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int blockLocation = (y & ~0x0F) * width + (x & ~0x0F) * 2;
                int swapSelector = (((y + 2) >> 2) & 0x01) * 4;
                int posY = (((y & ~3) >> 1) + (y & 1)) & 0x07;
                int columnLocation = posY * width * 2 + ((x + swapSelector) & 0x07) * 4;
                int byteNum = ((y >> 1) & 1) + ((x >> 2) & 2);
                int src = blockLocation + columnLocation + byteNum;
                linear[y * width + x] = (uint)src < (uint)swizzled.Length ? swizzled[src] : (byte)0;
            }
        }
        return linear;
    }
}
