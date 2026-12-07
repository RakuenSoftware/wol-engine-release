using System;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;
using GDictionary = Godot.Collections.Dictionary;

/// <summary>A drawing with an origin depth bias ("anchor_depth_bias") is drawn as one picture at its origin's view depth
/// moved toward the camera by the bias, also once a sprite style has given it its blend material: a surface in front of
/// the origin by less than the bias does not cut it, one in front by more does; without the bias the nearer surface
/// cuts it. Rendered; skipped headless by its caller.</summary>
public static class SpriteAnchorDepthContracts
{
    public static async Task Run(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            using var white = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); white.Fill(Colors.White);
            using var frame = ImageTexture.CreateFromImage(white);
            using var pictures = new GDictionary { ["1"] = frame };
            string Character(string bias) => "{\"schema\":1,\"pixel_size\":0.5," + bias + "\"frames\":{\"1\":{\"offset\":[0,0],\"size\":[4,4]}},\"animations\":{\"idle.4\":[{\"frame\":1,\"ticks\":1}]},\"loops\":{\"idle.4\":true}}";
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using var document = Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"sprite":true,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok) throw new InvalidOperationException("Cannot load the anchor-depth field.");
            var cover = new MeshInstance3D { Mesh = new QuadMesh { Size = new(8, 8) }, MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Black } };
            field.AddChild(cover);
            field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.Fov = 40; field.Camera.Position = new(0, 0, 10); field.Camera.LookAt(Vector3.Zero); field.Camera.Current = true;
            async Task<Color> Draw()
            {
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var drawing = viewport.GetTexture().GetImage(); return drawing.GetPixel(32, 32);
            }
            bool Red(Color color) => color.R > .9f && color.G < .1f && color.B < .1f;
            async Task<Color> Case(string bias, float coverZ)
            {
                using var character = Json.ParseString(Character(bias)).AsGodotDictionary();
                if (field.SetCharacter("0", character, pictures) != Error.Ok || field.ApplySpriteStyle("0", new() { Red = 1, Green = 0, Blue = 0 }) != Error.Ok) throw new InvalidOperationException("Cannot prepare the sprite.");
                cover.Position = new(0, 0, coverZ); return await Draw();
            }
            var plainCut = await Case("", .1f); if (Red(plainCut)) throw new InvalidOperationException($"A drawing without an origin bias was not cut by a surface in front of it: {plainCut}.");
            var biasedShown = await Case("\"anchor_depth_bias\":0.25,", .1f); if (!Red(biasedShown)) throw new InvalidOperationException($"A styled drawing with an origin bias 0.25 was cut by a surface 0.1 in front of its origin: {biasedShown}.");
            var biasedCut = await Case("\"anchor_depth_bias\":0.25,", .5f); if (Red(biasedCut)) throw new InvalidOperationException($"A drawing with an origin bias 0.25 drew over a surface 0.5 in front of its origin: {biasedCut}.");
            GD.Print("WOL_SPRITE_ANCHOR_DEPTH_CONTRACTS_PASS plain_cut=1 styled_bias_kept=1 beyond_bias_cut=1");
        }
        finally { viewport.QueueFree(); }
    }
}
