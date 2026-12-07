using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;
using Wol.Engine.Display;
using Wol.Engine.Ui;

namespace Wol.Engine.Contracts;

/// <summary>Asset-free checks of 2D art/text enlargement, scaled bitmap fonts and their preferences.</summary>
public partial class ScalingContracts : Node
{
    public override void _Ready()
    {
        byte[]? previous = FileAccess.FileExists(DisplaySettings.Preferences) ? FileAccess.GetFileAsBytes(DisplaySettings.Preferences) : null;
        try
        {
            // Portable planes preserve every byte value at the native-image and PNG boundaries.
            foreach (var format in new[] { Imaging.RasterFormat.Rgba8, Imaging.RasterFormat.Luminance8 })
            {
                var portable = new Imaging.RasterImage(256, 2, format);
                using var original = Image.CreateEmpty(256, 2, false, format == Imaging.RasterFormat.Rgba8 ? Image.Format.Rgba8 : Image.Format.L8);
                for (int i = 0; i < 256; i++)
                {
                    var color = new Imaging.Rgba32((byte)i, (byte)(255 - i), (byte)(i / 2), (byte)i);
                    portable.SetPixel(i, 0, color);
                    original.SetPixel(i, 0, DisplaySpace.FromRgba32(color));
                    // Red-only palette indices exercise the L8 path used by indexed interfaces.
                    portable.SetPixel(i, 1, new((byte)i, 0, 0));
                    original.SetPixel(i, 1, new Color(i / 255f, 0, 0));
                }
                using var uploaded = PixelArtScaler.FromRaster(portable);
                var decoded = PixelArtScaler.DecodePng(PixelArtScaler.EncodePng(portable));
                if (!portable.Pixels.AsSpan().SequenceEqual(original.GetData()) || !portable.Pixels.AsSpan().SequenceEqual(uploaded.GetData())
                    || decoded.Width != 256 || decoded.Height != 2 || decoded.Format != format || !portable.Pixels.AsSpan().SequenceEqual(decoded.Pixels))
                    throw new InvalidOperationException("The raster, native image and PNG codec disagree.");
            }

            // A one-pixel diagonal on transparency: Scale2x fills the inner corners.
            using var diagonal = Image.CreateEmpty(3, 3, false, Image.Format.Rgba8); diagonal.Fill(Colors.Transparent);
            diagonal.SetPixel(1, 0, Colors.Red); diagonal.SetPixel(0, 1, Colors.Red);
            foreach (int factor in PixelArtScaler.Factors)
            {
                using var crisp = PixelArtScaler.Scale(diagonal, factor);
                if (crisp.GetSize() != new Vector2I(3 * factor, 3 * factor)) throw new InvalidOperationException($"{factor}x changed the wrong dimensions.");
                var colours = new HashSet<Color>();
                for (int y = 0; y < crisp.GetHeight(); y++) for (int x = 0; x < crisp.GetWidth(); x++) colours.Add(crisp.GetPixel(x, y));
                if (colours.Count != 2 || !colours.Contains(Colors.Red) || !colours.Contains(Colors.Transparent)) throw new InvalidOperationException($"{factor}x crisp scaling introduced colours.");
            }
            using (var doubled = PixelArtScaler.Scale(diagonal, 2))
                if (!doubled.GetPixel(1, 1).IsEqualApprox(Colors.Red) || doubled.GetPixel(0, 0).A != 0 || doubled.GetPixel(3, 3).A != 0 || !doubled.GetPixel(2, 0).IsEqualApprox(Colors.Red)) throw new InvalidOperationException("Scale2x did not reconstruct the diagonal.");
            if (diagonal.GetSize() != new Vector2I(3, 3) || !diagonal.GetPixel(1, 0).IsEqualApprox(Colors.Red)) throw new InvalidOperationException("Scaling modified its source image.");
            // The texel path (worker-thread decoding) gives exactly the image path's texels at every factor, crisp and smooth.
            foreach (int factor in PixelArtScaler.Factors) foreach (bool smoothly in new[] { false, true })
            {
                using var image = smoothly ? PixelArtScaler.ScaleSmooth(diagonal, factor) : PixelArtScaler.Scale(diagonal, factor);
                byte[] texels = PixelArtScaler.ScaleRgba(diagonal.GetData(), 3, 3, factor, smoothly, out int w, out int h);
                if (w != image.GetWidth() || h != image.GetHeight() || !texels.AsSpan().SequenceEqual(image.GetData())) throw new InvalidOperationException($"{factor}x {(smoothly ? "smooth" : "crisp")} texel scaling differs from the image path.");
            }

            // Smooth text scaling anti-aliases diagonals without darkening edges or softening straight strokes.
            using var stroke = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); stroke.Fill(Colors.Transparent);
            for (int i = 0; i < 4; i++) stroke.SetPixel(i, i, Colors.White);
            for (int y = 0; y < 4; y++) stroke.SetPixel(3, y, Colors.White);
            using (var smooth = PixelArtScaler.ScaleSmooth(stroke, 4))
            {
                if (smooth.GetSize() != new Vector2I(16, 16)) throw new InvalidOperationException("Smooth scaling changed the wrong dimensions.");
                bool partial = false;
                for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++)
                {
                    var pixel = smooth.GetPixel(x, y);
                    if (pixel.A > 0 && pixel.A < 1) partial = true;
                    if (pixel.A > 0 && (pixel.R < .99f || pixel.G < .99f || pixel.B < .99f)) throw new InvalidOperationException("Smooth scaling darkened a transparent edge.");
                }
                if (!partial) throw new InvalidOperationException("Smooth scaling did not anti-alias the diagonal.");
                for (int y = 1; y < 15; y++) if (smooth.GetPixel(14, y).A < .99f) throw new InvalidOperationException("Smooth scaling softened a vertical stroke.");
            }
            using (var same = PixelArtScaler.ScaleSmooth(stroke, 1)) if (same.GetSize() != stroke.GetSize() || !same.GetPixel(0, 0).IsEqualApprox(Colors.White)) throw new InvalidOperationException("1x smooth scaling changed pixels.");
            foreach (int invalid in new[] { 0, 3, 16 })
            {
                try { using var _ = PixelArtScaler.Scale(diagonal, invalid); throw new InvalidOperationException("An invalid factor was accepted."); }
                catch (ArgumentOutOfRangeException) { }
            }

            // A scaled bitmap font keeps layout in original pixels and samples the enlarged atlas.
            using var atlas = Image.CreateEmpty(16, 12, false, Image.Format.Rgba8); atlas.Fill(Colors.Transparent);
            for (int y = 0; y < 11; y++) atlas.SetPixel(2, y, Colors.White);
            using var definition = JsonDocument.Parse("""{"schema":1,"size":11,"ascent":11,"descent":1,"glyphs":{"65":{"rect":[0,0,16,11],"advance":8}}}""");
            foreach (int factor in PixelArtScaler.Factors)
            {
                var font = BitmapFontAsset.Load(definition.RootElement, atlas, factor); var cache = new Vector2I(11, 0);
                if (font.AtlasScale != factor || font.GetGlyphSize(0, cache, 65) != new Vector2(16, 11) || font.GetGlyphUVRect(0, cache, 65) != new Rect2(0, 0, 16 * factor, 11 * factor) || font.GetGlyphAdvance(0, 11, 65) != new Vector2(8, 0)) throw new InvalidOperationException($"{factor}x font changed layout metrics or sampled the wrong region.");
                // At 1x this is the caller's atlas wrapper itself; inspect without disposing it.
                var texture = font.GetTextureImage(0, cache, 0);
                if (texture.GetSize() != new Vector2I(16 * factor, 12 * factor)) throw new InvalidOperationException($"{factor}x font atlas has the wrong resolution.");
                if (font.GetStringSize("AA", HorizontalAlignment.Left, -1, 11).X != 16) throw new InvalidOperationException($"{factor}x font changed text width.");
            }

            // Preferences: independent switches with 2x/4x/8x factors; defaults are 2x art and 4x text.
            using (var stored = new ConfigFile())
            {
                stored.SetValue("graphics", "enhance_sprites", false); stored.SetValue("graphics", "sprite_scale", 3);
                stored.SetValue("graphics", "enhance_text", true); stored.SetValue("graphics", "font_scale", 8); stored.Save(DisplaySettings.Preferences);
            }
            var settings = new DisplaySettings(); AddChild(settings);
            if (settings.EnhanceSprites || settings.SpriteScale != DisplaySettings.DefaultSpriteScale || settings.SpriteScaling != TextureScaling.Original || settings.FontScaling != new TextureScaling(8, true)) throw new InvalidOperationException("Stored scaling preferences were not validated independently.");
            int changes = 0; settings.AssetScalingChanged += () => changes++;
            settings.SetAssetScaling(true, 4, false, 8);
            if (changes != 1 || settings.SpriteScaling != new TextureScaling(4, false) || settings.FontScaling != TextureScaling.Original) throw new InvalidOperationException("Independent scaling change was not applied once.");
            settings.SetAssetScaling(true, 4, false, 8);
            if (changes != 1) throw new InvalidOperationException("An unchanged scaling request notified owners.");
            try { settings.SetAssetScaling(true, 1, true, 4); throw new InvalidOperationException("A 1x enhanced factor was accepted."); } catch (ArgumentOutOfRangeException) { }
            settings.SavePreferences();
            using (var saved = new ConfigFile())
            {
                saved.Load(DisplaySettings.Preferences);
                if (!saved.GetValue("graphics", "enhance_sprites").AsBool() || saved.GetValue("graphics", "sprite_scale").AsInt32() != 4 || saved.GetValue("graphics", "enhance_text").AsBool() || saved.GetValue("graphics", "font_scale").AsInt32() != 8) throw new InvalidOperationException("Scaling preferences did not persist.");
            }
            settings.QueueFree();
            var fresh = new DisplaySettings();
            if (fresh.SpriteScaling != new TextureScaling(2, false) || fresh.FontScaling != new TextureScaling(4, true)) throw new InvalidOperationException("Defaults are not 2x art and 4x text.");
            fresh.Free();
            GD.Print("WOL_SCALING_CONTRACTS_PASS factors=1,2,4,8 crisp_palette=1 diagonal=1 smooth_aa=1 straight_strokes=1 font_layout=1 preferences=1 independent=1 defaults=2x,4x");
            Restore(previous); GetTree().Quit();
        }
        catch (Exception error) { Restore(previous); GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private static void Restore(byte[]? previous)
    {
        if (previous == null) { if (FileAccess.FileExists(DisplaySettings.Preferences)) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(DisplaySettings.Preferences)); return; }
        using var file = FileAccess.Open(DisplaySettings.Preferences, FileAccess.ModeFlags.Write); file?.StoreBuffer(previous);
    }
}
