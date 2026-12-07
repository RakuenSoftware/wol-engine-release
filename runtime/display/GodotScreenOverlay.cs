// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Imaging;

namespace Wol.Engine.Display;

/// <summary>
/// Godot <see cref="Control"/> implementation of <see cref="IScreenOverlay"/>: draws retail defocus/colour-wash quads
/// and outlined proportional bitmap glyphs over the viewport.
/// </summary>
public sealed partial class GodotScreenOverlay : Control, IScreenOverlay
{
    private static readonly Vector2[] OutlineOffsets =
    {
        new(-2, 0), new(2, 0), new(0, -2), new(0, 2),
        new(-2, -2), new(2, -2), new(-2, 2), new(2, 2),
        new(-1, 0), new(1, 0), new(0, -1), new(0, 1),
    };

    private readonly List<OverlayQuad> _quads = new();
    private readonly List<OverlayGlyph> _glyphs = new();
    private readonly List<OverlayCircle> _circles = new();
    private readonly Dictionary<string, Texture2D> _atlases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Font> _fonts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OverlayLayer> _layers = new(StringComparer.Ordinal);
    private float _quadVirtualW = 512f, _quadVirtualH = 448f;
    private float _glyphVirtualW = 512f, _glyphVirtualH = 448f;
    private Texture2D? _activeAtlas;
    private Color? _outlineColour;
    private Color _fadeColour;
    private float _fadeAlpha;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void SetDefocusQuads(float virtualWidth, float virtualHeight, IReadOnlyList<OverlayQuad> quads)
    {
        _quadVirtualW = virtualWidth > 0 ? virtualWidth : 512f;
        _quadVirtualH = virtualHeight > 0 ? virtualHeight : 448f;
        _quads.Clear();
        for (int i = 0; i < quads.Count; i++) _quads.Add(quads[i]);
        QueueRedraw();
    }

    public void ClearDefocusQuads()
    {
        if (_quads.Count == 0) return;
        _quads.Clear();
        QueueRedraw();
    }

    public void SetBitmapGlyphs(
        string atlasId,
        RasterImage? atlas,
        float virtualWidth,
        float virtualHeight,
        IReadOnlyList<OverlayGlyph> glyphs,
        Rgba32? outlineColour = null)
    {
        _glyphVirtualW = virtualWidth > 0 ? virtualWidth : 512f;
        _glyphVirtualH = virtualHeight > 0 ? virtualHeight : 448f;
        _outlineColour = outlineColour is { } c ? ToColor(c) : null;
        if (!_atlases.TryGetValue(atlasId, out var texture) && atlas != null)
        {
            using var img = Image.CreateFromData(atlas.Width, atlas.Height, false, Image.Format.Rgba8, atlas.Pixels);
            texture = ImageTexture.CreateFromImage(img);
            _atlases[atlasId] = texture;
        }
        _activeAtlas = texture;
        _glyphs.Clear();
        for (int i = 0; i < glyphs.Count; i++) _glyphs.Add(glyphs[i]);
        QueueRedraw();
    }

    public void ClearBitmapGlyphs()
    {
        if (_glyphs.Count == 0) return;
        _glyphs.Clear();
        QueueRedraw();
    }

    public void SetFade(Rgba32 color, float alpha)
    {
        _fadeColour = new Color(color.Red / 255f, color.Green / 255f, color.Blue / 255f, Mathf.Clamp(alpha, 0f, 1f));
        _fadeAlpha = Mathf.Clamp(alpha, 0f, 1f);
        QueueRedraw();
    }

    public void ClearFade()
    {
        if (_fadeAlpha <= 0f) return;
        _fadeAlpha = 0f;
        QueueRedraw();
    }

    public void SetCircles(IReadOnlyList<OverlayCircle> circles)
    {
        _circles.Clear();
        for (int i = 0; i < circles.Count; i++) _circles.Add(circles[i]);
        QueueRedraw();
    }

    public void ClearCircles()
    {
        if (_circles.Count == 0) return;
        _circles.Clear();
        QueueRedraw();
    }

    public void RegisterAtlas(string atlasId, RasterImage image)
    {
        using var img = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Pixels);
        _atlases[atlasId] = ImageTexture.CreateFromImage(img);
    }

    public void UnregisterAtlas(string atlasId)
    {
        if (_atlases.Remove(atlasId, out var tex) && tex is ImageTexture it) it.Dispose();
    }
    /// <summary>Registers an existing Godot <see cref="Texture2D"/> under <paramref name="atlasId"/> for layered overlay commands.</summary>
    public void RegisterTexture(string atlasId, Texture2D texture) => _atlases[atlasId] = texture;

    /// <summary>Registers a Godot <see cref="Font"/> under <paramref name="fontId"/> for <see cref="OverlayTextCommand"/>.</summary>
    public void RegisterFont(string fontId, Font font) => _fonts[fontId] = font;

    public void SetLayer(string layerId, OverlayLayer layer)
    {
        _layers[layerId] = layer;
        QueueRedraw();
    }

    public void ClearLayer(string layerId)
    {
        if (_layers.Remove(layerId)) QueueRedraw();
    }

    public override void _Draw()
    {
        var size = Size;
        if (size.X <= 0 || size.Y <= 0) return;

        if (_quads.Count > 0)
        {
            var qScale = new Vector2(size.X / _quadVirtualW, size.Y / _quadVirtualH);
            foreach (var q in _quads)
                DrawRect(new Rect2(q.X * qScale.X, q.Y * qScale.Y, q.Width * qScale.X, q.Height * qScale.Y), ToColor(q.Tint));
        }

        if (_activeAtlas != null && _glyphs.Count > 0)
        {
            var gScale = new Vector2(size.X / _glyphVirtualW, size.Y / _glyphVirtualH);
            if (_outlineColour is { } outline)
            {
                foreach (var g in _glyphs)
                {
                    var src = new Rect2(g.SrcX, g.SrcY, g.SrcWidth, g.SrcHeight);
                    var pos = new Vector2(g.DestX, g.DestY);
                    foreach (var offset in OutlineOffsets)
                        DrawTextureRectRegion(_activeAtlas, new Rect2((pos + offset) * gScale, src.Size * gScale), src, outline);
                }
            }
            foreach (var g in _glyphs)
            {
                var src = new Rect2(g.SrcX, g.SrcY, g.SrcWidth, g.SrcHeight);
                var pos = new Vector2(g.DestX, g.DestY);
                DrawTextureRectRegion(_activeAtlas, new Rect2(pos * gScale, src.Size * gScale), src, ToColor(g.Tint));
            }
        }

        foreach (var c in _circles)
            DrawCircle(new Vector2(c.X, c.Y), c.Radius, ToColor(c.Colour));

        if (_layers.Count > 0) DrawLayers(size);

        if (_fadeAlpha > 0.001f)
            DrawRect(new Rect2(Vector2.Zero, size), _fadeColour);
    }

    private void DrawLayers(Vector2 size)
    {
        var ordered = new List<OverlayLayer>(_layers.Values);
        ordered.Sort((a, b) => a.Order.CompareTo(b.Order));
        foreach (var layer in ordered)
        {
            if (layer.Commands.Count == 0) continue;
            float vw = layer.VirtualWidth > 0 ? layer.VirtualWidth : 320f;
            float vh = layer.VirtualHeight > 0 ? layer.VirtualHeight : 224f;
            float aspect = layer.PixelAspect > 0 ? layer.PixelAspect : 1f;
            float down = Mathf.Min(size.Y / vh, size.X / (vw * aspect));
            var unit = new Vector2(down * aspect, down);
            var spare = size - new Vector2(vw, vh) * unit;
            Vector2 PinOffset(OverlayPin pin) => pin switch
            {
                OverlayPin.Left => new Vector2(0, spare.Y * 0.5f),
                OverlayPin.Center => new Vector2(spare.X * 0.5f, spare.Y * 0.5f),
                OverlayPin.Right => new Vector2(spare.X, spare.Y * 0.5f),
                _ => Vector2.Zero,
            };
            Vector2 ScaleFor(OverlayPin pin) => pin == OverlayPin.Stretch ? new Vector2(size.X / vw, size.Y / vh) : unit;

            OverlayPin currentPin = OverlayPin.Center;
            var offset = PinOffset(currentPin);
            var scale = ScaleFor(currentPin);

            foreach (var command in layer.Commands)
            {
                switch (command)
                {
                    case OverlayPinCommand p:
                        currentPin = p.Pin;
                        offset = PinOffset(currentPin);
                        scale = ScaleFor(currentPin);
                        break;
                    case OverlayRectCommand r:
                        DrawRect(new Rect2(offset + new Vector2(r.X, r.Y) * scale, new Vector2(r.Width, r.Height) * scale), ToColor(r.Colour));
                        break;
                    case OverlayGradientCommand g:
                    {
                        var p0 = offset + new Vector2(g.X, g.Y) * scale;
                        var p1 = offset + new Vector2(g.X + g.Width, g.Y) * scale;
                        var p2 = offset + new Vector2(g.X + g.Width, g.Y + g.Height) * scale;
                        var p3 = offset + new Vector2(g.X, g.Y + g.Height) * scale;
                        Color c0 = ToColor(g.From), c1 = ToColor(g.To);
                        var colours = g.Vertical ? new[] { c0, c0, c1, c1 } : new[] { c0, c1, c1, c0 };
                        DrawPolygon(new[] { p0, p1, p2, p3 }, colours);
                        break;
                    }
                    case OverlaySpriteCommand s:
                        if (_atlases.TryGetValue(s.AtlasId, out var tex))
                            DrawTextureRectRegion(
                                tex,
                                new Rect2(offset + new Vector2(s.DestX, s.DestY) * scale, new Vector2(s.DestW, s.DestH) * scale),
                                new Rect2(s.SrcX, s.SrcY, s.SrcW, s.SrcH),
                                new Color(s.Tint.X, s.Tint.Y, s.Tint.Z, s.Tint.W));
                        break;
                    case OverlayPolylineCommand l:
                        if (l.Points.Length >= 2)
                        {
                            var pts = new Vector2[l.Points.Length];
                            var cols = new Color[l.Points.Length];
                            for (int i = 0; i < l.Points.Length; i++)
                            {
                                pts[i] = offset + new Vector2(l.Points[i].X, l.Points[i].Y) * scale;
                                cols[i] = i < l.Colours.Length ? ToColor(l.Colours[i]) : Colors.White;
                            }
                            DrawPolylineColors(pts, cols, l.Width * scale.Y);
                        }
                        break;
                    case OverlayPolygonCommand poly:
                        if (poly.Points.Length >= 3)
                        {
                            var pts = new Vector2[poly.Points.Length];
                            for (int i = 0; i < poly.Points.Length; i++)
                                pts[i] = offset + new Vector2(poly.Points[i].X, poly.Points[i].Y) * scale;
                            DrawColoredPolygon(pts, ToColor(poly.Colour));
                        }
                        break;
                    case OverlayQuadCommand q:
                        if (q.Points.Length >= 4 && q.Colours.Length >= 4)
                        {
                            // Order 0, 1, 3, 2 (PS1 quad strip order: TL, TR, BL, BR -> polygon TL, TR, BR, BL)
                            var pts = new[]
                            {
                                offset + new Vector2(q.Points[0].X, q.Points[0].Y) * scale,
                                offset + new Vector2(q.Points[1].X, q.Points[1].Y) * scale,
                                offset + new Vector2(q.Points[3].X, q.Points[3].Y) * scale,
                                offset + new Vector2(q.Points[2].X, q.Points[2].Y) * scale,
                            };
                            var cols = new[]
                            {
                                new Color(q.Colours[0].X, q.Colours[0].Y, q.Colours[0].Z, q.Colours[0].W),
                                new Color(q.Colours[1].X, q.Colours[1].Y, q.Colours[1].Z, q.Colours[1].W),
                                new Color(q.Colours[3].X, q.Colours[3].Y, q.Colours[3].Z, q.Colours[3].W),
                                new Color(q.Colours[2].X, q.Colours[2].Y, q.Colours[2].Z, q.Colours[2].W),
                            };
                            Texture2D? qTex = q.AtlasId != null && _atlases.TryGetValue(q.AtlasId, out var found) ? found : null;
                            if (qTex != null && q.Uvs.Length >= 4)
                            {
                                var uvs = new[]
                                {
                                    new Vector2(q.Uvs[0].X, q.Uvs[0].Y),
                                    new Vector2(q.Uvs[1].X, q.Uvs[1].Y),
                                    new Vector2(q.Uvs[3].X, q.Uvs[3].Y),
                                    new Vector2(q.Uvs[2].X, q.Uvs[2].Y),
                                };
                                DrawPolygon(pts, cols, uvs, qTex);
                            }
                            else
                            {
                                DrawPolygon(pts, cols);
                            }
                        }
                        break;
                    case OverlayTextCommand t:
                        var font = _fonts.TryGetValue(t.FontId, out var registered) ? registered : ThemeDB.FallbackFont;
                        if (font != null && t.Text.Length > 0)
                        {
                            DrawSetTransform(offset, 0, scale);
                            int fontSize = (int)MathF.Round(t.Size);
                            float x = t.X;
                            if (t.RightAlign || t.CenterAlign)
                            {
                                float w = font.GetStringSize(t.Text, HorizontalAlignment.Left, -1, fontSize).X;
                                x = t.RightAlign ? t.X - w : Mathf.Floor(t.X - w * 0.5f);
                            }
                            DrawString(font, new Vector2(x, t.Y), t.Text, HorizontalAlignment.Left, -1, fontSize, ToColor(t.Colour));
                            DrawSetTransform(Vector2.Zero, 0, Vector2.One);
                        }
                        break;
                }
            }
        }
    }

    private static Color ToColor(Rgba32 c) => new(c.Red / 255f, c.Green / 255f, c.Blue / 255f, c.Alpha / 255f);
}
