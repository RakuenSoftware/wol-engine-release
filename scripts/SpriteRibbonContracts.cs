using System;
using Godot;
using Wol.Engine.World;

/// <summary>A ribbon through a drawing's anchors: validation, snapped and trailing control points with quantized
/// halving, weighted samples, constant screen width, texture columns, front/back layers and release.</summary>
public static class SpriteRibbonContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        using (var geometry = Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[],"objects":[{"id":0,"position":[0,0,0],"sprite":true}],"walkmeshes":[]}""").AsGodotDictionary())
        using (var textures = new Godot.Collections.Dictionary())
            if (field.LoadField(geometry, textures) != Error.Ok) throw new InvalidOperationException("Ribbon geometry did not load.");
        using var pixels = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); pixels.Fill(Colors.White);
        var texture = ImageTexture.CreateFromImage(pixels);
        // Frame 1 places anchors 0..2 on the X axis; frame 2 moves anchor 1 by 3/64 and anchor 2 by one unit up.
        using var definition = Json.ParseString("""{"schema":1,"frames":{"1":{"size":[2,2],"offset":[0,1],"anchors":[[0,0],[1,0],[2,0]],"anchor_quantum":0.015625},"2":{"size":[2,2],"offset":[0,1],"anchors":[[0.5,0],[1.046875,0],[2,1]],"anchor_quantum":0.015625}},"animations":{"idle.4":[{"frame":1,"ticks":65535}],"swing.4":[{"frame":2,"ticks":65535}]}}""").AsGodotDictionary();
        if (field.SetCharacter("0", definition, new() { ["1"] = texture, ["2"] = texture }) != Error.Ok || field.SetActorAnimation("0", "idle") != Error.Ok) throw new InvalidOperationException("Ribbon owner did not load.");
        field.SetCameraScriptMode(true);
        if (field.SnapCamera(CameraPart.Eye, new(0, 1, 10)) != Error.Ok || field.SnapCamera(CameraPart.Target, new(0, 1, 0)) != Error.Ok) throw new InvalidOperationException("The ribbon camera rejected its pose.");
        field.AdvancePresentation();
        using var swatch = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8); swatch.Fill(Colors.White);
        SpriteRibbonSpec Spec() => new()
        {
            Anchors = [0, 1, 2], Samples = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, .5f], Width = 4, ReferenceHeight = 224, Texture = swatch, Columns = 8, RowSpan = .875f,
            Snapped = 1, Follow = .5f, Quantum = 1 / 64f, SegmentsPerLayer = 1, Behind = [false, true, true], LayerDepth = 1 / 32f,
        };
        // Invalid requests leave nothing behind.
        var bad = Spec(); bad.Samples = [1, 0, 0];
        var noOwner = field.SetSpriteRibbon("whip", "missing", Spec());
        if (field.SetSpriteRibbon("whip", "0", bad) != Error.InvalidParameter || noOwner != Error.InvalidParameter || field.HasSpriteRibbon("whip")) throw new InvalidOperationException("An invalid ribbon was installed.");
        bad = Spec(); bad.Follow = 0; if (field.SetSpriteRibbon("whip", "0", bad) != Error.InvalidParameter) throw new InvalidOperationException("A ribbon without follow rate was accepted.");
        bad = Spec(); bad.Texture = null; if (field.SetSpriteRibbon("whip", "0", bad) != Error.InvalidParameter) throw new InvalidOperationException("A ribbon without texture was accepted.");
        if (field.SetSpriteRibbon("whip", "0", Spec()) != Error.Ok) throw new InvalidOperationException("A valid ribbon was rejected.");
        // The first tick takes every anchor as it is.
        field.AdvancePresentation();
        var scale = field.SpriteStates["0"].Scale;
        if (!field.TryGetSpriteRibbonPoints("whip", out var points) || !points[1].IsEqualApprox(new(scale.X, 0)) || !points[2].IsEqualApprox(new(2 * scale.X, 0))) throw new InvalidOperationException("A ribbon did not start on its anchors.");
        var (front, behind) = field.SpriteRibbonSegments("whip");
        if (front != 1 || behind != 2) throw new InvalidOperationException($"Ribbon layers drew {front} front and {behind} behind segments.");
        // The head snaps; trailing points cover half of their remaining distance per tick, truncated toward zero in quanta.
        field.SetActorAnimation("0", "swing"); field.AdvancePresentation();
        float q = 1 / 64f;
        float Expected(float from, float to) => from + (float)Math.Truncate(Math.Round((to - from) / q) * .5) * q;
        float x1 = scale.X, y2 = 0, x2 = 2 * scale.X;
        for (int tick = 0; tick < 6; tick++)
        {
            if (tick > 0) field.AdvancePresentation();
            x1 = Expected(x1, 1.046875f * scale.X); y2 = Expected(y2, scale.Y);
            field.TryGetSpriteRibbonPoints("whip", out points);
            if (!points[0].IsEqualApprox(new(.5f * scale.X, 0)) || Math.Abs(points[1].X - x1) > 1e-4f || Math.Abs(points[2].Y - y2) > 1e-4f || Math.Abs(points[2].X - x2) > 1e-4f) throw new InvalidOperationException($"Ribbon easing tick {tick}: {points[0]} {points[1]} {points[2]} expected {x1} {y2}.");
        }
        if (Math.Abs(x1 - 1.046875f * scale.X) < 1e-4f) throw new InvalidOperationException("Quantized halving reached an odd remainder it must keep.");
        // Layers can be changed live; out of range layers are rejected.
        if (field.SetSpriteRibbonLayer("whip", 1, false) != Error.Ok || field.SetSpriteRibbonLayer("whip", 3, true) != Error.InvalidParameter) throw new InvalidOperationException("Ribbon layer flags were not checked.");
        field.AdvancePresentation(); (front, behind) = field.SpriteRibbonSegments("whip");
        if (front != 2 || behind != 1) throw new InvalidOperationException("A ribbon layer change did not move its segment.");
        field.ReleaseRibbon();
        // An installed drawing cue's numbers arrive as JSON floats; a whole render priority must still load.
        using (var cue = Json.ParseString("""{"type":"sprite.style","args":{"render_priority":-1}}""").AsGodotDictionary())
            if (CharacterCue.Load(cue, out var parsed) != Error.Ok || parsed.Style?.RenderPriority != -1) throw new InvalidOperationException("A drawing cue lost its render priority.");
        using (var cue = Json.ParseString("""{"type":"sprite.style","args":{"render_priority":-1.5}}""").AsGodotDictionary())
            if (CharacterCue.Load(cue, out _) != Error.InvalidData) throw new InvalidOperationException("A fractional render priority was accepted.");
        GD.Print("SPRITE_RIBBON_CONTRACT_OK invalid_preservation=1 anchors=1 snapped_head=1 quantized_halving=1 weighted_samples=1 layers=1 release=1 cue_priority=1");
    }

    private static void ReleaseRibbon(this FieldScene field)
    {
        if (field.ClearSpriteRibbon("whip") != Error.Ok || field.HasSpriteRibbon("whip") || field.ClearSpriteRibbon("whip") != Error.Ok) throw new InvalidOperationException("A ribbon was not released.");
        field.AdvancePresentation();
        if (field.SpriteRibbonSegments("whip") != (0, 0)) throw new InvalidOperationException("A released ribbon still draws.");
    }
}
