using System;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;
using GDictionary = Godot.Collections.Dictionary;

/// <summary>Layered sprite drawings: while a layered animation plays, each frame's layer pictures replace its picture,
/// each in the primary or secondary tint and at its own depth point and bias; the secondary tint also draws the lower
/// part of a clipped drawing. Rendered; skipped headless by its caller.</summary>
public static class SpriteLayerContracts
{
    public static async Task Run(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            using var white = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); white.Fill(Colors.White);
            using var upper = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); using var lower = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) { if (y < 2) upper.SetPixel(x, y, Colors.White); else lower.SetPixel(x, y, Colors.White); }
            using var frame = ImageTexture.CreateFromImage(white); using var first = ImageTexture.CreateFromImage(upper); using var second = ImageTexture.CreateFromImage(lower);
            using var pictures = new GDictionary { ["1"] = frame, ["1.layer.0"] = first, ["1.layer.1"] = second };
            string Character(string anchor) => "{\"schema\":1,\"pixel_size\":0.5,\"drawing_layers\":[{\"tint\":\"primary\",\"depth_bias\":4},{\"tint\":\"secondary\",\"depth_anchor\":" + anchor + ",\"depth_bias\":-0.5}],\"frames\":{\"1\":{\"offset\":[0,0],\"size\":[4,4],\"layers\":[\"a\",\"b\"]}},\"animations\":{\"idle.4\":[{\"frame\":1,\"ticks\":1}],\"wade.4\":[{\"frame\":1,\"ticks\":1}]},\"loops\":{\"idle.4\":true,\"wade.4\":true},\"layered_animations\":[\"wade.4\"]}";
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using var document = Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"sprite":true,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary();
            using var character = Json.ParseString(Character("[0,0,0]")).AsGodotDictionary();
            // A layered animation needs a picture per layer on every frame, each on its frame's canvas.
            using (var missing = new GDictionary { ["1"] = frame, ["1.layer.0"] = first }) if (CharacterAsset.Load(character, missing, 30, out var incomplete) != Error.FileMissingDependencies) throw new InvalidOperationException("A layered drawing loaded without its second picture."); else incomplete.Dispose();
            using (var unlayered = Json.ParseString("""{"schema":1,"frames":{"1":{"offset":[0,0]}},"animations":{"wade.4":[{"frame":1,"ticks":1}]},"layered_animations":["wade.4"]}""").AsGodotDictionary())
                if (CharacterAsset.Load(unlayered, pictures, 30, out var bare) != Error.InvalidData) throw new InvalidOperationException("A layered animation accepted a frame without layers."); else bare.Dispose();
            if (field.LoadField(document, new()) != Error.Ok || field.SetCharacter("0", character, pictures) != Error.Ok) throw new InvalidOperationException("Cannot prepare the layered sprite drawing.");
            field.Camera.Projection = Camera3D.ProjectionType.Orthogonal; field.Camera.Size = 4; field.Camera.Position = new(0, 0, 10); field.Camera.LookAt(Vector3.Zero); field.Camera.Current = true;
            if (field.ApplySpriteStyle("0", new() { Red = 1, Green = 0, Blue = 0, SecondRed = 0, SecondGreen = 0, SecondBlue = 1 }) != Error.Ok) throw new InvalidOperationException("Cannot select the two tints.");
            async Task<(Color Upper, Color Lower)> Draw()
            {
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var drawing = viewport.GetTexture().GetImage(); return (drawing.GetPixel(32, 24), drawing.GetPixel(32, 40));
            }
            bool Is(Color color, Color expected) => Math.Abs(color.R - expected.R) < .1f && Math.Abs(color.G - expected.G) < .1f && Math.Abs(color.B - expected.B) < .1f && color.A > .5f;
            // An ordinary drawing uses the primary tint; its lower clip part the secondary tint.
            var drawn = await Draw(); if (!Is(drawn.Upper, Colors.Red) || !Is(drawn.Lower, Colors.Red)) throw new InvalidOperationException($"An ordinary drawing left its primary tint: {drawn}.");
            if (field.SetSpriteClip("0", 2, 0) != Error.Ok) throw new InvalidOperationException("Cannot clip the drawing.");
            drawn = await Draw(); if (drawn.Upper.A > .5f || !Is(drawn.Lower, Colors.Blue)) throw new InvalidOperationException($"A lower clip part did not draw in the secondary tint: {drawn}.");
            // A layered animation draws each layer picture in its own tint and ignores the clip.
            if (field.SetActorAnimation("0", "wade") != Error.Ok) throw new InvalidOperationException("Cannot play the layered animation.");
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Red) || !Is(drawn.Lower, Colors.Blue)) throw new InvalidOperationException($"Layers lost their pictures or tints: {drawn}.");
            if (field.ApplySpriteStyle("0", new() { SecondRed = 0, SecondGreen = 1, SecondBlue = 0 }) != Error.Ok) throw new InvalidOperationException("Cannot change the secondary tint.");
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Red) || !Is(drawn.Lower, Colors.Lime)) throw new InvalidOperationException($"A secondary tint change did not reach its layer: {drawn}.");
            // Depth: an opaque wall one unit in front of the sprite hides an ordinary drawing; the first layer is four
            // units nearer and stays in front, the second (half a unit farther) stays hidden until its depth point moves
            // two units toward the camera.
            using var wallMaterial = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Yellow };
            using var wallMesh = new QuadMesh { Size = new(8, 8) };
            var wall = new MeshInstance3D { Mesh = wallMesh, MaterialOverride = wallMaterial, Position = new(0, 0, 1) }; field.AddChild(wall);
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Red) || !Is(drawn.Lower, Colors.Yellow)) throw new InvalidOperationException($"Layer depths did not order against the wall: {drawn}.");
            if (field.SetActorAnimation("0", "idle") != Error.Ok) throw new InvalidOperationException("Cannot leave the layered animation.");
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Yellow) || !Is(drawn.Lower, Colors.Yellow)) throw new InvalidOperationException($"An ordinary drawing kept its layers: {drawn}.");
            // The draw_layers style draws the layers of any frame that has them, in an animation that is not layered.
            if (field.ApplySpriteStyle("0", new() { DrawLayers = true }) != Error.Ok) throw new InvalidOperationException("Cannot set layer drawing.");
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Red) || !Is(drawn.Lower, Colors.Yellow)) throw new InvalidOperationException($"draw_layers did not draw the frame's layers: {drawn}.");
            if (field.ApplySpriteStyle("0", new() { DrawLayers = false }) != Error.Ok) throw new InvalidOperationException("Cannot clear layer drawing.");
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Yellow) || !Is(drawn.Lower, Colors.Yellow)) throw new InvalidOperationException($"A cleared draw_layers kept the layers: {drawn}.");
            using var forward = Json.ParseString(Character("[0,0,2]")).AsGodotDictionary();
            if (field.SetCharacter("0", forward, pictures) != Error.Ok || field.SetSpriteClip("0", 0, 0) != Error.Ok || field.SetActorAnimation("0", "wade") != Error.Ok) throw new InvalidOperationException("Cannot prepare the moved depth point.");
            drawn = await Draw(); if (!Is(drawn.Upper, Colors.Red) || !Is(drawn.Lower, Colors.Lime)) throw new InvalidOperationException($"The second layer's depth point did not move it in front of the wall: {drawn}.");
            GD.Print("WOL_SPRITE_LAYER_CONTRACTS_PASS layers=2 tints=2 clip_secondary=1 depth_bias=1 depth_anchor=1 unlayered_restored=1 draw_layers=1");
        }
        finally { viewport.QueueFree(); }
    }
}
