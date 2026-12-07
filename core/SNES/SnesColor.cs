// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Imaging;

namespace Wol.Engine.SNES;

/// <summary>Super NES 15-bit BGR555 colour (bits 0–4 red, 5–9 green, 10–14 blue; bit 15 unused), as CGRAM holds it.</summary>
public static class SnesColor
{
    /// <summary>Expands a 5-bit channel (0..31) to 8-bit (0..255) by bit replication.</summary>
    public static byte Expand5To8(int channel5)
    {
        int c = channel5 & 31;
        return (byte)((c << 3) | (c >> 2));
    }

    /// <summary>An opaque RGBA8 colour from a BGR555 word.</summary>
    public static Rgba32 ToRgba32(ushort word) =>
        new(Expand5To8(word), Expand5To8(word >> 5), Expand5To8(word >> 10));

    /// <summary>The BGR555 word at <paramref name="index"/> of little-endian CGRAM bytes.</summary>
    public static ushort Word(ReadOnlySpan<byte> palette, int index) => (ushort)(palette[index * 2] | (palette[index * 2 + 1] << 8));
}
