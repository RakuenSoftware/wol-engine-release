// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;

namespace Wol.Engine.Display;

/// <summary>
/// Shared field lighting preference: Original (as authored) or Enhanced (HDR bloom, additive effect boost,
/// and dynamic point light casting from additive effects).
/// </summary>
public partial class FieldLighting : Node
{
    public static bool Enhanced { get; private set; }

    public static float EffectBoost(Node node) =>
        Enhanced && node.GetNodeOrNull<DisplaySettings>("/root/DisplaySettings") is { } display ? (float)Math.Clamp(display.HdrHeadroom, 1, 3) : 1;

    public override void _Ready()
    {
        Enhanced = DisplaySettings.Preference("lighting", "enhanced", false);
    }

    public static void Choose(bool enhanced, bool save = true)
    {
        Enhanced = enhanced;
        if (!save) return;
        DisplaySettings.SetPreference("lighting", "enhanced", enhanced);
    }

    public static void Apply(Godot.Environment environment, bool echoing)
    {
        bool glow = Enhanced && !echoing;
        if (environment.GlowEnabled == glow) return;
        environment.GlowEnabled = glow;
        if (!glow) return;
        environment.GlowHdrThreshold = 0.9f;
        environment.GlowHdrScale = 2;
        environment.GlowIntensity = 2;
        environment.GlowNormalized = true;
        environment.GlowStrength = 1.2f;
        environment.GlowBloom = 0.02f;
        environment.GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Additive;
        for (int level = 0; level < 7; level++) environment.SetGlowLevel(level, level is 2 or 3 or 4 or 5 ? 1 : 0);
    }

    public static void Cast(OmniLight3D light, Vector3 middle, Color sum, int sprites)
    {
        light.Visible = Enhanced && sprites > 0;
        if (!light.Visible) return;
        float total = sum.R + sum.G + sum.B;
        if (total <= 0) { light.Visible = false; return; }
        light.Position = middle;
        light.LightColor = new Color(sum.R / total * 3, sum.G / total * 3, sum.B / total * 3).Clamp(Colors.Black, Colors.White);
        light.LightEnergy = Math.Min(4f, total / sprites * MathF.Sqrt(sprites) * 0.6f);
    }
}
