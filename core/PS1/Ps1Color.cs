// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Imaging;

namespace Wol.Engine.PS1;

/// <summary>
/// PlayStation 1 15-bit RGB555A1 (ABGR1555, bit 15 = semi-transparency STP) pixel and CLUT conversion.
/// </summary>
public static class Ps1Color
{
    /// <summary>Expands a 5-bit PlayStation channel (0..31) to 8-bit (0..255) by bit replication.</summary>
    public static byte Expand5To8(int channel5)
    {
        int c = channel5 & 31;
        return (byte)((c << 3) | (c >> 2));
    }

    /// <summary>
    /// Converts a PlayStation 15-bit texel/CLUT word (<c>0x0000</c> = transparent, bit 15 = STP) to RGBA8.
    /// When <paramref name="alpha"/> is specified, non-zero pixels receive that alpha; otherwise 255.
    /// </summary>
    public static Rgba32 ToRgba32(ushort word, byte alpha = 255)
    {
        if (word == 0) return default;
        return new Rgba32(
            Expand5To8(word & 31),
            Expand5To8((word >> 5) & 31),
            Expand5To8((word >> 10) & 31),
            alpha);
    }

    /// <summary>Packs 8-bit RGB channels and an optional STP bit into a PlayStation 15-bit word.</summary>
    public static ushort FromRgb8(byte red, byte green, byte blue, bool stp = false) =>
        (ushort)((red >> 3) | ((green >> 3) << 5) | ((blue >> 3) << 10) | (stp ? 0x8000 : 0));
}
