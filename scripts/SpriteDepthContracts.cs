using System;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;
using GDictionary = Godot.Collections.Dictionary;

/// <summary>Sprite drawing order taken from another actor: three overlapping transparent sprites, red farthest, green
/// in the middle and blue nearest. Blue draws on top until it takes its order from red; it then draws under green, and
/// follows red every rendered frame when red moves. Rendered; skipped headless by its caller.</summary>
public static class SpriteDepthContracts
{
    public static async Task Run(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            using var white = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); white.Fill(Colors.White);
            using var frame = ImageTexture.CreateFromImage(white);
            using var pictures = new GDictionary { ["1"] = frame };
            using var character = Json.ParseString("""{"schema":1,"pixel_size":0.5,"frames":{"1":{"offset":[0,0],"size":[4,4]}},"animations":{"idle.4":[{"frame":1,"ticks":1}]},"loops":{"idle.4":true}}""").AsGodotDictionary();
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using var document = Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"sprite":true,"position":[0,0,-2]},{"id":1,"model":-1,"sprite":true,"position":[0,0,0]},{"id":2,"model":-1,"sprite":true,"position":[0,0,2]}],"walkmeshes":[]}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok) throw new InvalidOperationException("Cannot load the depth-source field.");
            (string Id, Color Tint)[] sprites = [("0", Colors.Red), ("1", Colors.Lime), ("2", Colors.Blue)];
            foreach (var (id, tint) in sprites)
                if (field.SetCharacter(id, character, pictures) != Error.Ok || field.ApplySpriteStyle(id, new() { Red = tint.R, Green = tint.G, Blue = tint.B }) != Error.Ok) throw new InvalidOperationException("Cannot prepare sprite " + id + ".");
            async Task<Color> Draw()
            {
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var drawing = viewport.GetTexture().GetImage(); return drawing.GetPixel(32, 32);
            }
            bool Is(Color color, Color expected) => Math.Abs(color.R - expected.R) < .1f && Math.Abs(color.G - expected.G) < .1f && Math.Abs(color.B - expected.B) < .1f && color.A > .5f;
            int projections = 0;
            foreach (var projection in new[] { Camera3D.ProjectionType.Orthogonal, Camera3D.ProjectionType.Perspective })
            {
                field.Camera.Projection = projection; field.Camera.Size = 4; field.Camera.Fov = 40; field.Camera.Position = new(0, 0, 10); field.Camera.LookAt(Vector3.Zero); field.Camera.Current = true;
                field.Actors["0"].Position = new(0, 0, -2);
                var drawn = await Draw(); if (!Is(drawn, Colors.Blue)) throw new InvalidOperationException($"The nearest sprite did not draw on top ({projection}): {drawn}.");
                if (field.ApplySpriteStyle("2", new() { DepthFromActor = "0" }) != Error.Ok || !field.TryGetSpriteDepthSource("2", out var bound) || bound != "0") throw new InvalidOperationException("Cannot bind the drawing order.");
                drawn = await Draw(); if (!Is(drawn, Colors.Lime)) throw new InvalidOperationException($"A sprite ordered by a farther actor still drew over the middle one ({projection}): {drawn}.");
                // The order follows the source each rendered frame: red moved nearest carries blue back on top of green.
                field.Actors["0"].Position = new(0, 0, 4);
                drawn = await Draw(); if (!Is(drawn, Colors.Blue) && !Is(drawn, Colors.Red)) throw new InvalidOperationException($"The bound order did not follow its moved source ({projection}): {drawn}.");
                field.Actors["0"].Position = new(0, 0, -2);
                drawn = await Draw(); if (!Is(drawn, Colors.Lime)) throw new InvalidOperationException($"The bound order did not follow its source back ({projection}): {drawn}.");
                if (field.ApplySpriteStyle("2", new() { DepthFromActor = "" }) != Error.Ok || field.TryGetSpriteDepthSource("2", out _)) throw new InvalidOperationException("Cannot release the drawing order.");
                drawn = await Draw(); if (!Is(drawn, Colors.Blue)) throw new InvalidOperationException($"A released sprite kept the borrowed order ({projection}): {drawn}.");
                projections++;
            }
            // Missing sources, self references and cycles are rejected; a chained binding follows the end of the chain.
            if (field.SetSpriteDepthSource("2", "9") != Error.DoesNotExist || field.SetSpriteDepthSource("2", "2") != Error.DoesNotExist) throw new InvalidOperationException("A missing or self source was accepted.");
            if (field.SetSpriteDepthSource("1", "2") != Error.Ok || field.SetSpriteDepthSource("2", "1") != Error.InvalidParameter) throw new InvalidOperationException("A cyclic drawing order was accepted.");
            if (field.SetSpriteDepthSource("1", "") != Error.Ok || field.SetSpriteDepthSource("2", "1") != Error.Ok || field.SetSpriteDepthSource("1", "0") != Error.Ok) throw new InvalidOperationException("Cannot chain drawing orders.");
            await Draw(); float chainedOffset = Sprite(field, "2").SortingOffset;
            if (field.SetSpriteDepthSource("2", "0") != Error.Ok) throw new InvalidOperationException("Cannot bind directly.");
            await Draw(); if (Math.Abs(Sprite(field, "2").SortingOffset - chainedOffset) > 1e-4f) throw new InvalidOperationException($"A chained order differs from its end source: {chainedOffset} vs {Sprite(field, "2").SortingOffset}.");
            if (field.SetSpriteDepthSource("2", "") != Error.Ok || field.SetSpriteDepthSource("1", "") != Error.Ok) throw new InvalidOperationException("Cannot release chained orders.");
            GD.Print($"WOL_SPRITE_DEPTH_SOURCE_CONTRACTS_PASS projections={projections} follows_source=1 released=1 rejected_cycle=1 chained=1");
        }
        finally { viewport.QueueFree(); }
    }

    private static AnimatedSprite3D Sprite(FieldScene field, string id) => (AnimatedSprite3D)field.Actors[id].FindChildren("*", "AnimatedSprite3D", true, false)[0];
}
