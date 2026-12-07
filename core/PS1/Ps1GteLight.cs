// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Engine.Imaging;

namespace Wol.Engine.PS1;

/// <summary>
/// The steps of the PlayStation 1 GTE normal-colour operations (NCS / NCT with sf = 12, lm on):
/// IR = LLM.n &gt;&gt; 12 in 1/1000h of the light row times the normal (4096 = 1 each), the colour
/// MAC &gt;&gt; 4 in 1/80h of an unchanged texel, saturated at FFh.
/// </summary>
public static class Ps1GteColourSteps
{
    public const float Normal = 4096f;
    public const float Shade = 128f;
    public const float Limit = 255f / 128f;
}

/// <summary>
/// Backend-free conversion of PlayStation 1 GTE back colour, light colour matrix, and light vector
/// into linear ambient/directional colours and per-vertex display-space lighting parameters.
/// </summary>
public static class Ps1GteLight
{
    public readonly record struct ConvertedLight(
        Vector3 LinearAmbient,
        Vector3 LinearDirectional,
        Vector3 DirectionNormalized,
        Vector3 VertexAmbient,
        Vector3 VertexDirectionScaled,
        Vector3 VertexColour);

    /// <param name="back">Back colour per channel (1 = 0x80 in GTE colour byte / 0x800 in BK).</param>
    /// <param name="colour">Light 0 colour per channel (1 = 0x800 in LCM).</param>
    /// <param name="direction">Light 0 row of LLM in retail axes (y down, 4096 = 1).</param>
    public static ConvertedLight Convert((double R, double G, double B) back, (double R, double G, double B) colour, Vector3 direction)
    {
        static float Linear(double value) => (float)Math.Pow(Math.Max(0.0, value), 2.2);
        var ambient = new Vector3(Linear(back.R), Linear(back.G), Linear(back.B));
        var lit = new Vector3(
            Linear(back.R + colour.R) - ambient.X,
            Linear(back.G + colour.G) - ambient.Y,
            Linear(back.B + colour.B) - ambient.Z);
        var toward = new Vector3(direction.X, -direction.Y, direction.Z);
        var norm = toward.LengthSquared() < 1e-10f ? new Vector3(0f, -1f, 0f) : Vector3.Normalize(toward);
        return new ConvertedLight(
            ambient,
            lit,
            norm,
            new Vector3((float)back.R, (float)back.G, (float)back.B),
            toward / 4096f,
            new Vector3((float)colour.R, (float)colour.G, (float)colour.B));
    }

    public static Rgba32 ToRgba32(Vector3 rgb) =>
        new(
            (byte)Math.Clamp((int)Math.Round(rgb.X * 255f), 0, 255),
            (byte)Math.Clamp((int)Math.Round(rgb.Y * 255f), 0, 255),
            (byte)Math.Clamp((int)Math.Round(rgb.Z * 255f), 0, 255),
            255);
}
