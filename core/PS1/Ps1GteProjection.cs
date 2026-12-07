// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;

namespace Wol.Engine.PS1;

/// <summary>
/// PlayStation 1 GTE perspective projection clamping and GPU triangle-span culling rules.
/// </summary>
public static class Ps1GteProjection
{
    /// <summary>
    /// Projects a camera-local point in PS1 retail units as the GTE does: divides the projection distance
    /// <paramref name="projection"/> by depth clamped below at <paramref name="least"/>, applies 9/8 horizontal
    /// aspect scaling, clamps screen coordinates to [-1024 - 160, 1023 - 160] x [-1024 - 112, 1023 - 112], and
    /// returns both the screen position and the camera-space point to draw at depth at least <paramref name="nearest"/>.
    /// </summary>
    public static (Vector2 Screen, Vector3 Drawn) Project(Vector3 local, float projection, float least, float nearest)
    {
        float depth = -local.Z;
        float divisor = MathF.Max(depth, least);
        var screen = new Vector2(
            Math.Clamp(projection * local.X * 9f / 8f / divisor, -1024f - 160f, 1023f - 160f),
            Math.Clamp(projection * -local.Y / divisor, -1024f - 112f, 1023f - 112f));
        float shown = MathF.Max(depth, nearest);
        return (screen, new Vector3(screen.X * 8f / 9f / projection * shown, -screen.Y / projection * shown, -shown));
    }

    /// <summary>
    /// Whether the PlayStation 1 GPU drops a triangle with these screen corners: more than 1023 pixels across
    /// or more than 511 pixels down.
    /// </summary>
    public static bool GpuDrops(Vector2 a, Vector2 b, Vector2 c) =>
        MathF.Max(a.X, MathF.Max(b.X, c.X)) - MathF.Min(a.X, MathF.Min(b.X, c.X)) > 1023f
        || MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > 511f;
}
