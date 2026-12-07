using System;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;
using GDictionary = Godot.Collections.Dictionary;

/// <summary>A sprite drawn as a line to another actor: while bound, the sprite's picture is replaced by a line in its
/// tint from its position to the other actor's, following that actor; unbinding restores the picture. Rendered;
/// skipped headless by its caller.</summary>
public static class SpriteLineContracts
{
    public static async Task Run(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            using var white = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); white.Fill(Colors.White);
            using var frame = ImageTexture.CreateFromImage(white);
            using var pictures = new GDictionary { ["1"] = frame };
            using var character = Json.ParseString("""{"schema":1,"pixel_size":0.5,"frames":{"1":{"offset":[0,0],"size":[2,2]}},"animations":{"idle.4":[{"frame":1,"ticks":1}]},"loops":{"idle.4":true}}""").AsGodotDictionary();
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using var document = Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"sprite":true,"position":[-1.5,-0.53,0]},{"id":1,"model":-1,"sprite":true,"position":[1.5,-0.53,0]}],"walkmeshes":[]}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok || field.SetCharacter("0", character, pictures) != Error.Ok || field.SetCharacter("1", character, pictures) != Error.Ok) throw new InvalidOperationException("Cannot load the line fixture.");
            void Frame() { field.Camera.Projection = Camera3D.ProjectionType.Orthogonal; field.Camera.Size = 4; field.Camera.Position = new(0, 0, 10); field.Camera.LookAt(Vector3.Zero); field.Camera.Current = true; }
            Frame();
            if (field.ApplySpriteStyle("0", new() { Red = 1, Green = 0, Blue = 0 }) != Error.Ok || field.ApplySpriteStyle("1", new() { Opacity = 0 }) != Error.Ok) throw new InvalidOperationException("Cannot tint the line fixture.");
            async Task<Image> Draw()
            {
                field.AdvancePresentation(); Frame();
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                return viewport.GetTexture().GetImage();
            }
            bool Red(Color color) => color.R > .9f && color.G < .1f && color.B < .1f && color.A > .5f;
            using (var drawn = await Draw()) if (!Red(drawn.GetPixel(8, 46)) || Red(drawn.GetPixel(32, 40))) throw new InvalidOperationException("The fixture sprite did not draw alone.");
            if (field.ApplySpriteStyle("0", new() { MotionLineToActor = "1", MotionLineReferenceHeight = 64 }) != Error.Ok) throw new InvalidOperationException("Cannot bind the line.");
            using (var drawn = await Draw()) if (!Red(drawn.GetPixel(32, 40)) || Red(drawn.GetPixel(32, 30)) || !Red(drawn.GetPixel(20, 40)) || Red(drawn.GetPixel(8, 46))) throw new InvalidOperationException("The line did not replace the picture between the two actors.");
            field.Actors["1"].Position = new(1.5f, 1f, 0);
            using (var drawn = await Draw()) if (Red(drawn.GetPixel(32, 40)) || !(Red(drawn.GetPixel(32, 27)) || Red(drawn.GetPixel(32, 28)) || Red(drawn.GetPixel(32, 29)))) throw new InvalidOperationException("The line did not follow its target.");
            if (field.ApplySpriteStyle("0", new() { MotionLineToActor = "9" }) != Error.DoesNotExist || field.ApplySpriteStyle("0", new() { MotionLineToActor = "0" }) != Error.DoesNotExist) throw new InvalidOperationException("A missing or self line target was accepted.");
            if (field.ApplySpriteStyle("0", new() { MotionLineToActor = "" }) != Error.Ok) throw new InvalidOperationException("Cannot release the line.");
            using (var drawn = await Draw()) if (!Red(drawn.GetPixel(8, 46)) || Red(drawn.GetPixel(32, 28))) throw new InvalidOperationException("A released line kept drawing or hid the picture.");
            GD.Print("WOL_SPRITE_LINE_TARGET_CONTRACTS_PASS line=1 follows_target=1 rejected=1 released=1");
        }
        finally { viewport.QueueFree(); }
    }
}
