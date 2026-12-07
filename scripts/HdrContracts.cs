using Godot;
using System;
using Wol.Engine.Display;
using Wol.Engine.World;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.Contracts;

/// <summary>Asset-free settings/fallback checks plus GPU checks of production effect shaders.</summary>
public partial class HdrContracts : Node
{
    public override async void _Ready()
    {
        byte[]? previous = FileAccess.FileExists(DisplaySettings.Preferences) ? FileAccess.GetFileAsBytes(DisplaySettings.Preferences) : null;
        try
        {
            using (var old = new ConfigFile())
            {
                old.SetValue("graphics", "hdr_enabled", true);
                old.SetValue("graphics", "hdr_paper_white", 500);
                old.SetValue("graphics", "hdr_peak", 10000);
                old.SetValue("game", "preserved", 42);
                old.Save(DisplaySettings.Preferences);
            }
            var settings = new DisplaySettings(); AddChild(settings); settings.SetProcess(false);
            bool modern = RenderingServer.GetCurrentRenderingMethod().ToString() is "forward_plus" or "mobile";
            bool display = DisplayServer.GetName() != "headless";
            // A display server without HDR output (X11) refuses the request: it is made only where it can be granted.
            bool offered = display && DisplayServer.HasFeature(DisplayServer.Feature.HdrOutput);
            if (GetWindow().HdrOutputRequested != (modern && offered) || GetWindow().UseHdr2D != (modern && !DisplaySpace.Enabled))
                throw new InvalidOperationException("Automatic request or HDR intermediate precision is incorrect.");
            settings.HdrEnabled = false; settings.UpdateHdrOutput();
            if (GetWindow().HdrOutputRequested || settings.HdrActive || settings.HdrHeadroom != 1)
                throw new InvalidOperationException("HDR off did not restore SDR output.");
            settings.HdrEnabled = true; settings.UpdateHdrOutput(); settings.SavePreferences();
            using (var saved = new ConfigFile())
            {
                saved.Load(DisplaySettings.Preferences);
                if (saved.HasSectionKey("graphics", "hdr_peak") || saved.HasSectionKey("graphics", "hdr_paper_white") ||
                    !saved.GetValue("graphics", "hdr_enabled").AsBool() || saved.GetValue("game", "preserved").AsInt32() != 42)
                    throw new InvalidOperationException("Legacy nits preferences survived or unrelated settings were lost.");
            }
            if (settings.HdrSupported && (DisplayServer.WindowGetHdrOutputReferenceLuminance() >= 0 || DisplayServer.WindowGetHdrOutputMaxLuminance() >= 0))
                throw new InvalidOperationException("Output does not follow system calibration.");
            var panel = GD.Load<PackedScene>("res://runtime/display/graphics_settings.tscn").Instantiate<GraphicsSettings>();
            panel.SettingsPath = settings.GetPath(); AddChild(panel);
            if (panel.HasNode("PaperWhite") || panel.HasNode("Peak") || panel.GetNode<CheckButton>("HDR").Text != "Automatic")
                throw new InvalidOperationException("Settings still require luminance knowledge.");
            GD.Print("HDR_SETTINGS_PASS legacy_migration=1 automatic_request=1 off=1 panel=1 actual_active=", settings.HdrActive);

            var viewport = new SubViewport { Size = new(64,64), OwnWorld3D = true, TransparentBg = true, UseHdr2D = modern,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(viewport);
            var field = new FieldScene { AdditiveHighlightLimit = 4 }; viewport.AddChild(field); field.SetPhysicsProcess(false); field.SetProcess(false);
            using var document = new GDictionary { ["schema"] = 1, ["models"] = new GArray(), ["walkmeshes"] = new GArray(),
                ["objects"] = Json.ParseString("""[{"id":0,"sprite":true,"position":[0,0,0]}]""").AsGodotArray() };
            if (field.LoadField(document, new()) != Error.Ok) throw new InvalidOperationException("Field did not load.");
            using var image = Image.CreateEmpty(2,2,false,Image.Format.Rgba8); image.Fill(Colors.White);
            using var texture = ImageTexture.CreateFromImage(image);
            using var definition = Json.ParseString("""{"schema":1,"pixel_size":1,"frames":{"1":{"size":[2,2],"offset":[0,0]}},"animations":{"idle.0":[{"frame":1,"ticks":100}]}}""").AsGodotDictionary();
            for (int view=1;view<5;view++) definition["animations"].AsGodotDictionary()["idle."+view] = Json.ParseString("""[{"frame":1,"ticks":100}]""").AsGodotArray();
            if (field.SetCharacter("0",definition,new() { ["1"] = texture }) != Error.Ok || field.ApplySpriteStyle("0",new() { Blend="add" }) != Error.Ok)
                throw new InvalidOperationException("Production sprite could not be prepared.");
            var sprite = field.Actors["0"].GetNode<AnimatedSprite3D>("Sprite"); sprite.PixelSize = 1;
            var spriteMaterial = (ShaderMaterial)sprite.MaterialOverride;
            field.ParticleShapes["spark"] = new(texture, new(2,2), Vector2.Zero, false);
            if (field.PrepareParticles(new int[] { 1,0,0,0,0,0,0,0 },1) != Error.Ok || field.SelectParticleBank(0,1,0,100) != Error.Ok)
                throw new InvalidOperationException("Production particles could not be prepared.");
            field.CurrentParticleBank.Shape = "spark";
            if (field.StartParticles("0") != Error.Ok) throw new InvalidOperationException("Particle did not start.");
            ShaderMaterial? particleMaterial = null;
            foreach (var node in field.GetChildren()) if (node is Node3D) foreach (var child in node.GetChildren())
                if (child is Sprite3D particle && particle.MaterialOverride is ShaderMaterial material) { particleMaterial=material; particle.Visible=false; }
            if (particleMaterial == null) throw new InvalidOperationException("No live particle material.");
            field._Process(0);
            float expected = modern ? Math.Clamp(GetWindow().GetOutputMaxLinearValue(),1,4) : 1;
            if (!Mathf.IsEqualApprox(spriteMaterial.GetShaderParameter("additive_highlight_gain").AsSingle(),expected) ||
                !Mathf.IsEqualApprox(particleMaterial.GetShaderParameter("additive_highlight_gain").AsSingle(),expected))
                throw new InvalidOperationException("Live effects did not follow window headroom.");
            if (!modern || !display) { GD.Print("HDR_FALLBACK_PASS gain=", expected); GetTree().Quit(); return; }
            field.Camera.Position = new(0,0,4); field.Camera.SetOrthogonal(4,.05f,100); field.Camera.Current=true;
            // Inject a synthetic display gain at the shader boundary. This verifies HDR
            // precision even on an SDR test compositor; it does not claim physical HDR.
            foreach (var material in new[] { spriteMaterial, particleMaterial })
            {
                sprite.MaterialOverride = material;
                foreach (float gain in new[] { 1f,4f,1f })
                {
                    material.SetShaderParameter("additive_highlight_gain",gain);
                    for (int frame=0;frame<4;frame++) { await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw); }
                    using var output = viewport.GetTexture().GetImage(); var value = output.GetPixel(32,32);
                    if (Math.Abs(value.R-gain)>.08f) throw new InvalidOperationException($"Production shader clipped/changed highlights: expected {gain}, got {value}, format {output.GetFormat()}.");
                }
                foreach (var source in new[] { new Color(.5f,.25f,.125f,.5f), new Color(1,.5f,.25f,.5f) })
                {
                    image.Fill(source); texture.Update(image); material.SetShaderParameter("additive_highlight_gain",4f);
                    for (int frame=0;frame<4;frame++) { await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw); }
                    using var output = viewport.GetTexture().GetImage(); var value = output.GetPixel(32,32);
                    var linear = source.SrgbToLinear(); float lift = source.R == 1 ? 4 : 1;
                    var expectedColor = new Vector3(linear.R,linear.G,linear.B)*source.A*lift;
                    if ((new Vector3(value.R,value.G,value.B)-expectedColor).Length()>.04f)
                        throw new InvalidOperationException($"Dim detail/hue/opacity changed: expected {expectedColor}, got {value}.");
                }
                image.Fill(Colors.White); image.SetPixel(1,0,Colors.Black); image.SetPixel(1,1,Colors.Black); texture.Update(image);
                material.SetShaderParameter("additive_highlight_gain",1f);
                for (int frame=0;frame<4;frame++) { await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw); }
                using (var output=viewport.GetTexture().GetImage())
                {
                    float edge=output.GetPixel(32,32).R;
                    if (edge<.35f || edge>.65f) throw new InvalidOperationException("Original luminous texels still use blocky nearest sampling: "+edge);
                }
                image.Fill(Colors.White); texture.Update(image);
            }
            // The screen echo reads the frame saturated at white, as the console's framebuffer holds it. An over-range
            // highlight (4) added back onto itself through the previous frame for many frames rises only by white;
            // unbounded, it would climb by 4 a frame. In range, the quarter echo at tint 2 is unchanged: x + x/2 + ... = 2x.
            var echo = field.Echo();
            float grey = new Color(.5f,.5f,.5f).SrgbToLinear().R;
            foreach (var (blend, tint, shade, gain, expectedEcho) in new[] { (ScreenEchoBlend.Add, 1f, 1f, 4f, 5f), (ScreenEchoBlend.QuarterAdd, 2f, .5f, 1f, grey * 2) })
            {
                image.Fill(new Color(shade,shade,shade)); texture.Update(image);
                ((ShaderMaterial)sprite.MaterialOverride).SetShaderParameter("additive_highlight_gain",gain);
                echo.Clear(); echo.Blend(blend); echo.Ease(null,new Vector3(tint,tint,tint),null,default,0); echo.Enable(true,trail:true); echo.Step();
                for (int frame=0;frame<60;frame++) { await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw); }
                using var output = viewport.GetTexture().GetImage(); float value = output.GetPixel(32,32).R;
                if (Math.Abs(value-expectedEcho)>.04f) throw new InvalidOperationException($"Screen echo ({blend}, tint {tint}) over {shade}x{gain} held {value} after 60 frames, expected {expectedEcho}.");
            }
            echo.Clear(); image.Fill(Colors.White); texture.Update(image); ((ShaderMaterial)sprite.MaterialOverride).SetShaderParameter("additive_highlight_gain",1f);
            GD.Print("HDR_ECHO_PASS over_range_bounded=1 in_range_unchanged=1");
            field.Visible=false;
            var panorama=new FieldScene(); viewport.AddChild(panorama);panorama.SetPhysicsProcess(false);panorama.SetProcess(false);
            using var backdrop=Json.ParseString("""{"schema":1,"models":[],"walkmeshes":[],"objects":[],"background_layers":[{"mode":"panorama","texture":"picture","pixel_size":[2,2],"reference_size":[320,224],"height":0,"distance":100,"fill_background":true}]}""").AsGodotDictionary();
            image.Fill(new Color(0,0,0,0));texture.Update(image);
            if(panorama.LoadField(backdrop,new() { ["picture"]=texture })!=Error.Ok) throw new InvalidOperationException("Opaque wrapping panorama did not load.");
            panorama.BackgroundLayers[0].Material.SetShaderParameter("horizon",112f);
            foreach(var dimensions in new[] { new Vector2I(64,64),new(128,72),new(160,64) })
            {
                viewport.Size=dimensions;
                for(int frame=0;frame<4;frame++) { await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw); }
                using var output=viewport.GetTexture().GetImage();
                foreach(var point in new[] { Vector2I.Zero,new Vector2I(dimensions.X/2,dimensions.Y/2),dimensions-Vector2I.One })
                    if(output.GetPixelv(point).A<.99f) throw new InvalidOperationException("Battle panorama exposes the clear color beyond its original band: "+point+" at "+dimensions);
            }
            GD.Print("HDR_PANORAMA_PASS opaque_source_black=1 vertical_coverage=1 aspects=3");
            GD.Print("HDR_GPU_PASS production_sprite=1 production_particle=1 float_highlights=4 sdr_return=1 dim_detail=1 hue=1 opacity=1 smooth_effects=1");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally
        {
            if (previous != null) { using var file = FileAccess.Open(DisplaySettings.Preferences,FileAccess.ModeFlags.Write); file.StoreBuffer(previous); }
            else DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(DisplaySettings.Preferences));
        }
    }
}
