// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;

namespace Wol.Engine.Display;

/// <summary>One screen-space defocus/colour-wash quad in virtual console coordinates (e.g. 512 x 448).</summary>
public readonly record struct OverlayQuad(float X, float Y, float Width, float Height, Vector4 UvWindow, Rgba32 Tint);

/// <summary>One positioned bitmap glyph drawn from a proportional font atlas in virtual console coordinates.</summary>
/// <summary>One filled 2D circle drawn in screen pixels (e.g. minimap/radar markers).</summary>
public readonly record struct OverlayCircle(float X, float Y, float Radius, Rgba32 Colour);

public readonly record struct OverlayGlyph(int SrcX, int SrcY, int SrcWidth, int SrcHeight, float DestX, float DestY, Rgba32 Tint);

/// <summary>
/// Backend-free 2D screen overlay contract for retail defocus/colour-wash quads and proportional bitmap text.
/// </summary>
public interface IScreenOverlay
{
    void SetDefocusQuads(float virtualWidth, float virtualHeight, IReadOnlyList<OverlayQuad> quads);
    void ClearDefocusQuads();

    void SetBitmapGlyphs(
        string atlasId,
        RasterImage? atlas,
        float virtualWidth,
        float virtualHeight,
        IReadOnlyList<OverlayGlyph> glyphs,
        Rgba32? outlineColour = null);

    void ClearBitmapGlyphs();

    void SetFade(Rgba32 color, float alpha);
    void ClearFade();

    void SetCircles(IReadOnlyList<OverlayCircle> circles);
    void ClearCircles();

    void RegisterAtlas(string atlasId, RasterImage image) { }
    void UnregisterAtlas(string atlasId) { }
    void SetLayer(string layerId, OverlayLayer layer) { }
    void ClearLayer(string layerId) { }
}
