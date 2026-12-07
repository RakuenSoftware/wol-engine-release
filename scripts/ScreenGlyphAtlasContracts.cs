using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Ui;
using ScreenQuad = Wol.Engine.World.FieldScene.ScreenQuad;

/// <summary>Glyph atlases prepared by the caller: the atlas owns the textures it is handed, appends glyph quads at a
/// position with their own offsets, keeps empty identities empty and refuses a quad over a texture it does not own.</summary>
public static class ScreenGlyphAtlasContracts
{
    public static void Run()
    {
        using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        var owned = ImageTexture.CreateFromImage(image); var stranger = ImageTexture.CreateFromImage(image);
        var atlas = new ScreenGlyphAtlas([null, [new ScreenQuad(owned, new(2, 3), new(4, 4), Colors.White), new ScreenQuad(null, Vector2.Zero, new(1, 1), Colors.White)]], new Dictionary<string, Texture2D> { ["a"] = owned });
        var drawn = new List<ScreenQuad>();
        if (atlas.AppendGlyph(drawn, 0, Vector2.Zero, Colors.White) != Error.FileMissingDependencies) throw new InvalidOperationException("An empty glyph identity drew.");
        if (atlas.AppendGlyph(drawn, 1, new(10, 20), Colors.Red) != Error.Ok || drawn.Count != 2 || drawn[0].Offset != new Vector2(12, 23) || drawn[0].Tint != Colors.Red) throw new InvalidOperationException("A prepared glyph was not appended at its position.");
        bool refused = false;
        try { _ = new ScreenGlyphAtlas([[new ScreenQuad(stranger, Vector2.Zero, Vector2.One, Colors.White)]], new Dictionary<string, Texture2D>()); } catch (ArgumentException) { refused = true; }
        if (!refused) throw new InvalidOperationException("A glyph over a foreign texture was accepted.");
        atlas.Dispose(); stranger.Dispose();
        GD.Print("WOL_SCREEN_GLYPH_ATLAS_CONTRACTS_PASS prepared=1 empty_identity=1 foreign_texture_refused=1");
    }
}
