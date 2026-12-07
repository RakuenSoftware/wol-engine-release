using Godot;
using System;
using System.Globalization;
using System.Text.Json;

namespace Wol.Engine.Ui;

/// <summary>Imports a bitmap atlas and explicit glyph metrics into a native font. Definition data is released after loading.</summary>
/// <remarks>
/// Glyph rectangles, advances and metrics are in the atlas's original pixels. With a scale of
/// 2, 4 or 8 the atlas is enlarged by <see cref="Display.PixelArtScaler.ScaleSmooth"/> and glyphs
/// keep their original drawn size, so text layout is unchanged while the screen samples a
/// higher-resolution, anti-aliased glyph.
/// </remarks>
public partial class BitmapFontAsset : FontFile
{
    public int AtlasScale { get; private set; } = 1;

    public static BitmapFontAsset Load(JsonElement definition, Image atlas, int scale = 1)
    {
        if (!Display.PixelArtScaler.IsFactor(scale)) throw new ArgumentOutOfRangeException(nameof(scale), "Font scale factors are 1, 2, 4 or 8.");
        if (definition.GetProperty("schema").GetInt32() != 1 || atlas.IsEmpty()) throw new ArgumentException("Invalid bitmap font definition or atlas.");
        int size = definition.GetProperty("size").GetInt32(); float ascent = definition.GetProperty("ascent").GetSingle(), descent = definition.GetProperty("descent").GetSingle();
        if (size < 1 || !float.IsFinite(ascent) || !float.IsFinite(descent) || ascent < 0 || descent < 0) throw new ArgumentException("Invalid bitmap font metrics.");
        var font = new BitmapFontAsset { FixedSize = size, AtlasScale = scale }; var cache = new Vector2I(size, 0);
        try
        {
            if (scale == 1) font.SetTextureImage(0, cache, 0, atlas);
            else { using var scaled = Display.PixelArtScaler.ScaleSmooth(atlas, scale); font.SetTextureImage(0, cache, 0, scaled); } font.SetCacheAscent(0, size, ascent); font.SetCacheDescent(0, size, descent);
            foreach (var entry in definition.GetProperty("glyphs").EnumerateObject())
            {
                int character = int.Parse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture);
                if (character < 0 || character > 0x10ffff || character is >= 0xd800 and <= 0xdfff) throw new ArgumentException("Invalid bitmap font scalar.");
                var glyph = entry.Value; float advance = glyph.GetProperty("advance").GetSingle(); var source = glyph.GetProperty("rect");
                if (source.GetArrayLength() != 4 || !float.IsFinite(advance) || advance < 0) throw new ArgumentException("Invalid glyph metrics.");
                var rectangle = new Rect2(source[0].GetSingle(), source[1].GetSingle(), source[2].GetSingle(), source[3].GetSingle());
                if (!rectangle.Position.IsFinite() || !rectangle.Size.IsFinite() || rectangle.Position.X < 0 || rectangle.Position.Y < 0 || rectangle.Size.X < 0 || rectangle.Size.Y < 0 || rectangle.End.X > atlas.GetWidth() || rectangle.End.Y > atlas.GetHeight()) throw new ArgumentException("A bitmap glyph lies outside its atlas.");
                font.SetGlyphAdvance(0, size, character, new(advance, 0)); font.SetGlyphOffset(0, cache, character, new(0, -ascent)); font.SetGlyphSize(0, cache, character, rectangle.Size); font.SetGlyphUVRect(0, cache, character, new Rect2(rectangle.Position * scale, rectangle.Size * scale)); font.SetGlyphTextureIdx(0, cache, character, 0);
            }
            return font;
        }
        catch { font.Dispose(); throw; }
    }
}
