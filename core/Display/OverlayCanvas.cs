// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;

namespace Wol.Engine.Display;

/// <summary>Horizontal screen pinning for virtual console layouts (e.g. 320×224 on widescreen viewports).</summary>
public enum OverlayPin { Stretch, Left, Center, Right }

/// <summary>Blend mode for 2D overlay primitives.</summary>
public enum OverlayBlend { Normal, Add, Subtract }

/// <summary>Base record for ordered 2D overlay draw commands emitted by portable gameplay code.</summary>
public abstract record OverlayCommand;

public sealed record OverlayPinCommand(OverlayPin Pin) : OverlayCommand;
public sealed record OverlayRectCommand(float X, float Y, float Width, float Height, Rgba32 Colour, OverlayBlend Blend = OverlayBlend.Normal) : OverlayCommand;
public sealed record OverlayGradientCommand(float X, float Y, float Width, float Height, Rgba32 From, Rgba32 To, bool Vertical = false, OverlayBlend Blend = OverlayBlend.Normal) : OverlayCommand;
public sealed record OverlaySpriteCommand(string AtlasId, float SrcX, float SrcY, float SrcW, float SrcH, float DestX, float DestY, float DestW, float DestH, Vector4 Tint, OverlayBlend Blend = OverlayBlend.Normal) : OverlayCommand;
public sealed record OverlayPolylineCommand(Vector2[] Points, Rgba32[] Colours, float Width = 1f, OverlayBlend Blend = OverlayBlend.Normal) : OverlayCommand;
public sealed record OverlayPolygonCommand(Vector2[] Points, Rgba32 Colour, OverlayBlend Blend = OverlayBlend.Normal) : OverlayCommand;
public sealed record OverlayQuadCommand(string? AtlasId, Vector2[] Points, Vector2[] Uvs, Vector4[] Colours, OverlayBlend Blend = OverlayBlend.Normal) : OverlayCommand;
public sealed record OverlayTextCommand(string FontId, string Text, float X, float Y, float Size, Rgba32 Colour, bool RightAlign = false, bool CenterAlign = false) : OverlayCommand;

/// <summary>
/// One named, z-ordered 2D overlay layer in virtual console coordinates (e.g. 320×224 or 512×448).
/// Portable gameplay code populates <see cref="Commands"/> and submits the layer via <see cref="IScreenOverlay.SetLayer"/>.
/// </summary>
public sealed class OverlayLayer
{
    public float VirtualWidth { get; set; } = 320f;
    public float VirtualHeight { get; set; } = 224f;
    public float PixelAspect { get; set; } = 1f;
    public int Order { get; set; }
    public List<OverlayCommand> Commands { get; } = new();

    public void Clear() => Commands.Clear();
    public void Pin(OverlayPin pin) => Commands.Add(new OverlayPinCommand(pin));
    public void Rect(float x, float y, float w, float h, Rgba32 colour, OverlayBlend blend = OverlayBlend.Normal) =>
        Commands.Add(new OverlayRectCommand(x, y, w, h, colour, blend));
    public void Gradient(float x, float y, float w, float h, Rgba32 from, Rgba32 to, bool vertical = false, OverlayBlend blend = OverlayBlend.Normal) =>
        Commands.Add(new OverlayGradientCommand(x, y, w, h, from, to, vertical, blend));
    public void Sprite(string atlasId, float srcX, float srcY, float srcW, float srcH, float dstX, float dstY, float dstW, float dstH, Vector4? tint = null, OverlayBlend blend = OverlayBlend.Normal) =>
        Commands.Add(new OverlaySpriteCommand(atlasId, srcX, srcY, srcW, srcH, dstX, dstY, dstW, dstH, tint ?? Vector4.One, blend));
    public void TexturedQuad(string atlasId, Vector2[] points, Vector2[] uvs, Vector4? tint = null, OverlayBlend blend = OverlayBlend.Normal)
    {
        var t = tint ?? Vector4.One;
        Commands.Add(new OverlayQuadCommand(atlasId, points, uvs, new[] { t, t, t, t }, blend));
    }
    public void Polyline(Vector2[] points, Rgba32[] colours, float width = 1f, OverlayBlend blend = OverlayBlend.Normal) =>
        Commands.Add(new OverlayPolylineCommand(points, colours, width, blend));
    public void Polygon(Vector2[] points, Rgba32 colour, OverlayBlend blend = OverlayBlend.Normal) =>
        Commands.Add(new OverlayPolygonCommand(points, colour, blend));
    public void Quad(string? atlasId, Vector2[] points, Vector2[] uvs, Vector4[] colours, OverlayBlend blend = OverlayBlend.Normal) =>
        Commands.Add(new OverlayQuadCommand(atlasId, points, uvs, colours, blend));
    public void Text(string fontId, string text, float x, float y, float size, Rgba32 colour, bool rightAlign = false, bool centerAlign = false) =>
        Commands.Add(new OverlayTextCommand(fontId, text, x, y, size, colour, rightAlign, centerAlign));
}
