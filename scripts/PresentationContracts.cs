using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.World;
using Wol.Engine.Audio;
using Wol.Engine.Flow;
using GDictionary = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

namespace Wol.Engine.Contracts;

public partial class PresentationContracts : Node
{
    public override async void _Ready()
    {
        try
        {
            ScreenGlyphAtlasContracts.Run();
            ScreenPolygonCanvasContracts.Run();
            if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--screen-polygon-canvas-only") >= 0) { GetTree().Quit(); return; }
            if (DisplayServer.GetName() != "headless") await VertexLightContracts.Run(this);
            var field = new FieldScene(); AddChild(field); field.SetPhysicsProcess(false);
            var doc = Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"position":[0,0,0],"sprite":true},{"id":1,"position":[3,0,0],"sprite":true}],"walkmeshes":[]}""").AsGodotDictionary();
            if (field.LoadField(doc, new()) != Error.Ok) throw new InvalidOperationException("Fixture failed to load.");
            // The contract a game presents its scene through: the scene answers it from its own state and nothing else.
            IFieldPresentation presented = field;
            if (presented.Node != field || presented.Camera != field.Camera) throw new InvalidOperationException("The scene's contract does not carry the scene's own node and camera.");
            if (presented.LoadedModels != field.ModelMeshes.Count || presented.WalkmeshLayers.Length != field.WalkmeshLayers.Length) throw new InvalidOperationException("The scene's contract does not carry the scene's own models and walkmeshes.");
            presented.PlayerId = "1"; presented.ControlEnabled = true;
            if (field.PlayerId != "1" || !field.ControlEnabled) throw new InvalidOperationException("The scene's contract does not set the player's actor or the player's control.");
            if (field.AddActor("contract", -1, Vector3.Zero) != Error.Ok || !presented.Actors.ContainsKey("contract")) throw new InvalidOperationException("An actor placed in the scene is not in the scene's contract.");
            if (presented.Actors["contract"].Position != Vector3.Zero) throw new InvalidOperationException("The scene's contract does not carry the scene's own actors.");
            GD.Print("SCENE_PRESENTATION_CONTRACT_OK node=field actors=1 camera=field");
            // A surface cut by its texture's alpha fades by blending, not by its cut, which would drop it whole once its
            // alpha fell under the threshold; it writes no depth while it fades, and is cut again when it is whole.
            var cut = new MeshInstance3D { Mesh = new QuadMesh() };
            cut.Mesh.SurfaceSetMaterial(0, new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor });
            presented.Actors["contract"].AddChild(cut);
            if (field.SetActorColour("contract", new Color(1, 1, 1, 0.3f)) != Error.Ok
                || cut.GetSurfaceOverrideMaterial(0) is not StandardMaterial3D faded
                || faded.Transparency != BaseMaterial3D.TransparencyEnum.Alpha || faded.DepthDrawMode != BaseMaterial3D.DepthDrawModeEnum.Disabled
                || !Mathf.IsEqualApprox(faded.AlbedoColor.A, 0.3f))
                throw new InvalidOperationException("A cut surface fading is not blended by its alpha.");
            if (field.SetActorColour("contract", Colors.White) != Error.Ok || faded.Transparency != BaseMaterial3D.TransparencyEnum.AlphaScissor)
                throw new InvalidOperationException("A cut surface made whole again is not cut.");
            GD.Print("FADING_CUT_SURFACE_CONTRACT_OK blended=1 depth=0 restored=1");
            var pictureClock = new FieldScene(); AddChild(pictureClock); pictureClock.SetPhysicsProcess(false);
            if (pictureClock.LoadField(doc, new()) != Error.Ok) throw new InvalidOperationException("Picture clock fixture failed to load.");
            bool pictureDone = false;
            if (pictureClock.EaseScreenPicture(0, Vector2.Zero, 2, 0, new(), 2) != Error.Ok
                || pictureClock.Present(new PresentationReceipt(2300, 0, 1), new PictureWait { Awaited = true }, _ => pictureDone = true) != Error.Ok)
                throw new InvalidOperationException("An unloaded picture could not start easing and waiting.");
            pictureClock.AdvancePresentation();
            if (pictureDone || pictureClock.ScreenPicturesIdle) throw new InvalidOperationException("The unloaded picture completed its two-tick ease early.");
            pictureClock.AdvancePresentation();
            if (!pictureDone || !pictureClock.ScreenPicturesIdle) throw new InvalidOperationException("An unloaded picture's ease or wait never completed.");
            GD.Print("UNLOADED_PICTURE_CLOCK_CONTRACT_OK ticks=2 receipt=1");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(pictureClock);
            var quiet = new FieldScene(); AddChild(quiet); quiet.SetPhysicsProcess(false);
            if (quiet.LoadField(doc, new()) != Error.Ok) throw new InvalidOperationException("Quiet presentation fixture failed to load.");
            using var quietPixels = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); quietPixels.Fill(Colors.White);
            var quietTexture = ImageTexture.CreateFromImage(quietPixels);
            using var quietDefinition = Json.ParseString("""{"schema":1,"frames":{"1":{"size":[2,2],"offset":[0,1]}},"animations":{"idle.4":[{"frame":1,"ticks":65535}]}}""").AsGodotDictionary();
            foreach (string actor in new[] { "0", "1" }) if (quiet.SetCharacter(actor, quietDefinition, new() { ["1"] = quietTexture }) != Error.Ok) throw new InvalidOperationException("Quiet sprite failed to load.");
            for (int tick = 0; tick < 32; tick++) quiet.AdvancePresentation();
            long quietAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 256; tick++) quiet.AdvancePresentation();
            long quietBytesPerTick = (GC.GetAllocatedBytesForCurrentThread() - quietAllocated) / 256;
            if (quietBytesPerTick > 256) throw new InvalidOperationException($"An unchanged presentation allocates {quietBytesPerTick} bytes per tick.");
            GD.Print($"QUIET_PRESENTATION_ALLOCATION_CONTRACT_OK sprites=2 ticks=256 bytes_per_tick={quietBytesPerTick}");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(quiet);
            var styled = new FieldScene(); AddChild(styled); styled.SetPhysicsProcess(false);
            if(styled.LoadField(doc,new())!=Error.Ok)throw new InvalidOperationException("Style fixture failed to load.");
            using var stylePixels=Image.CreateEmpty(2,2,false,Image.Format.Rgba8);stylePixels.Fill(Colors.White);var firstTexture=ImageTexture.CreateFromImage(stylePixels);stylePixels.Fill(Colors.Red);var secondTexture=ImageTexture.CreateFromImage(stylePixels);
            var quadDrawings = new List<FieldScene.ScreenQuad> { new(firstTexture, new Vector2(3, 4), new Vector2(8, 12), new Color(.25f, .5f, .75f, .8f), true), new(null, new Vector2(2, 1), new Vector2(20, 10), Colors.Blue) };
            if (field.ShowScreenQuads("typed-check", quadDrawings, Vector2.Zero) != Error.Ok) throw new InvalidOperationException("Typed quad batch failed.");
            var quadDisplay = field.ScreenQuads["typed-check"]; var quadControl = (Control)quadDisplay.Control; var picture = quadDisplay.Drawings[0];
            if (quadDisplay.Drawings.Count != 2 || quadControl.GetChildCount() != 4 || picture.Texture != firstTexture || picture.Position != new Vector2(3, 4) || picture.Size != new Vector2(8, 12) || !picture.FlipH || !picture.Modulate.IsEqualApprox(quadDrawings[0].Tint) || quadDisplay.Drawings[1].Modulate != Colors.Blue) throw new InvalidOperationException("Typed quad drawing changed ordering, placement or style.");
            quadDrawings[1] = quadDrawings[1] with { Size = new Vector2(-1, 10) };
            if (field.ShowScreenQuads("typed-check", quadDrawings, Vector2.Zero) != Error.InvalidData || quadControl.GetChildCount() != 4 || quadDisplay.Drawings[1].Size != new Vector2(20, 10)) throw new InvalidOperationException("Invalid typed batch changed visible drawing state.");
            quadDrawings[1] = quadDrawings[1] with { Size = new Vector2(20, 10) };
            for (int draw = 0; draw < 16; draw++) if (field.ShowScreenQuads("typed-check", quadDrawings, Vector2.Zero) != Error.Ok) throw new InvalidOperationException("Typed quad reuse failed.");
            long quadAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int draw = 0; draw < 128; draw++) field.ShowScreenQuads("typed-check", quadDrawings, Vector2.Zero);
            long quadBytesPerDraw = (GC.GetAllocatedBytesForCurrentThread() - quadAllocated) / 128;
            if (quadBytesPerDraw != 0) throw new InvalidOperationException($"Typed quad submission allocated {quadBytesPerDraw} bytes per draw.");
            GD.Print($"TYPED_SCREEN_QUAD_CONTRACT_OK ordering=1 tint=1 flipping=1 invalid_preservation=1 reuse=1 bytes_per_draw={quadBytesPerDraw}");
            var fewerQuads=new[] { new FieldScene.ScreenQuad(null,Vector2.Zero,new(4,4),Colors.Red) };
            var swappedQuads=new[] { new FieldScene.ScreenQuad(null,Vector2.Zero,new(4,4),Colors.Blue),new FieldScene.ScreenQuad(firstTexture,new(4,4),new(8,8),Colors.White) };
            var firstControl=quadDisplay.Drawings[0];var secondControl=quadDisplay.Drawings[1];
            field.ShowScreenQuads("typed-check",fewerQuads,Vector2.Zero);field.ShowScreenQuads("typed-check",swappedQuads,Vector2.Zero);
            long changingBefore=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<1024;repeat++) { field.ShowScreenQuads("typed-check",fewerQuads,Vector2.Zero);field.ShowScreenQuads("typed-check",swappedQuads,Vector2.Zero); }
            long changingBytes=GC.GetAllocatedBytesForCurrentThread()-changingBefore;
            if (changingBytes!=0 || quadControl.GetChildCount()!=4 || firstControl!=quadDisplay.Drawings[0] || secondControl!=quadDisplay.Drawings[1] || firstControl.Modulate!=Colors.Blue || secondControl.Texture!=firstTexture || !secondControl.Visible) throw new InvalidOperationException("Changing menu drawing count or primitive kind rebuilds its canvas: "+changingBytes);
            field.HideScreenQuads("typed-check");field._Process(0);
            if (quadControl.Visible || !field.ScreenQuads.ContainsKey("typed-check")) throw new InvalidOperationException("Hiding a prepared menu destroyed its retained drawing owner.");
            field.ShowScreenQuads("typed-check",fewerQuads,Vector2.Zero);
            if (!quadControl.Visible || secondControl.Visible) throw new InvalidOperationException("Reopening a prepared menu retained an obsolete drawing.");
            GD.Print("TYPED_SCREEN_QUAD_POOL_CONTRACT_OK runtime_bytes=",changingBytes," repeat=1024 variable_count=1 texture_color_switch=1 retained_controls=2 hidden_unused=1 reopen=1");

            for (int draw = 0; draw < 128; draw++) if (field.ShowScreenQuads("typed-check", quadDrawings, Vector2.Zero) != Error.Ok) throw new InvalidOperationException("Typed screen drawing failed.");
            long directQuadAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int draw = 0; draw < 256; draw++) field.ShowScreenQuads("typed-check", quadDrawings, Vector2.Zero);
            long directQuadBytes = GC.GetAllocatedBytesForCurrentThread() - directQuadAllocated;
            if (directQuadBytes != 0) throw new InvalidOperationException($"Typed screen drawing allocated {directQuadBytes} bytes in 256 redraws.");
            GD.Print($"TYPED_SCREEN_DRAW_ALLOCATION_CONTRACT_OK draws=256 bytes={directQuadBytes} retained_anchor=1 retained_controls=1");
            field.CloseScreenQuads("typed-check");
            var styleDefinition=Json.ParseString("""{"schema":1,"frames":{"1":{"size":[2,2],"offset":[0,1]},"2":{"size":[2,2],"offset":[1,0]}},"animations":{"idle.4":[{"frame":1,"ticks":10},{"frame":2,"ticks":10}]}}""").AsGodotDictionary();
            if(styled.SetCharacter("0",styleDefinition,new(){["1"]=firstTexture,["2"]=secondTexture})!=Error.Ok)throw new InvalidOperationException("Style fixture character failed.");
            var scaleSamples=styled.CharacterDefinitions["0"].Animations["idle.4"];scaleSamples[0] = scaleSamples[0] with { Scale = 1 };scaleSamples[1] = scaleSamples[1] with { Scale = 2 };
            var scaleSprite=styled.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");scaleSprite.Frame=1;
            if(!Mathf.IsEqualApprox(scaleSprite.PixelSize,.0625f))throw new InvalidOperationException("Authored drawing scale was discarded.");
            scaleSamples[0] = scaleSamples[0] with { Scale = null };scaleSprite.Frame=0;
            if(!Mathf.IsEqualApprox(scaleSprite.PixelSize,.0625f))throw new InvalidOperationException("A sample without scale reset the drawing transform.");
            scaleSamples[0] = scaleSamples[0] with { Scale = 1 };styled.CharacterFrameChanged("0");
            if(!Mathf.IsEqualApprox(scaleSprite.PixelSize,.03125f))throw new InvalidOperationException("Absolute scale reset accumulated or changed timing.");
            var styleCommand=new SpriteStyle { Blend="add",Color=new(.25,.5,.75,.8),Angle=1.2f,Scale=2 };
            if(styled.ApplySpriteStyle("0",styleCommand)!=Error.Ok)throw new InvalidOperationException("Initial sprite style failed.");
            var styledSprite=styled.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");var tint=new Color(.25f,.5f,.75f,.8f);
            if(RenderingServer.MaterialGetParam(styledSprite.MaterialOverride.GetRid(), "picture").AsRid()!=firstTexture.GetRid())throw new InvalidOperationException("New material lost the current frame.");
            styledSprite.Frame=1;var frameOffset=styledSprite.Offset;
            if(styled.ApplySpriteStyle("0",new SpriteStyle { Blend = "mix" })!=Error.Ok)throw new InvalidOperationException("Blend switch failed.");
            var styleMaterial=(ShaderMaterial)styledSprite.MaterialOverride;
            if(RenderingServer.MaterialGetParam(styleMaterial.GetRid(), "picture").AsRid()!=secondTexture.GetRid() || !styleMaterial.GetShaderParameter("tint").AsColor().IsEqualApprox(tint))throw new InvalidOperationException("Blend switch lost its frame or retained tint.");
            if(styled.ApplySpriteStyle("0",new SpriteStyle { Angle = 0.3f })!=Error.Ok || styledSprite.Frame!=1 || !styledSprite.Offset.IsEqualApprox(frameOffset) || !styledSprite.Scale.IsEqualApprox(Vector3.One*2) || styledSprite.MaterialOverride!=styleMaterial)throw new InvalidOperationException("Uniform-only update changed frame, placement or material.");
            var sourcePosition = styled.Actors["0"].Position; bool sourceVisible = styled.Actors["0"].Visible; int sourceTick = styled.PresentationTick;
            if (await styled.PrepareSpriteMaterials(new[] { "0" }) != Error.Ok || styled.PresentationTick != sourceTick || styled.Actors["0"].Position != sourcePosition || styled.Actors["0"].Visible != sourceVisible || styledSprite.MaterialOverride != styleMaterial || !styleMaterial.GetShaderParameter("tint").AsColor().IsEqualApprox(tint)) throw new InvalidOperationException("Sprite preparation changed source timing, placement, material or tint.");
            styled.ApplySpriteStyle("0",new SpriteStyle { Blend = "add", Color = new SpriteColor(0.75,0.25,0.5,0.9) });
            styled.ApplySpriteStyle("0",new SpriteStyle { Blend = "mix" });
            if (styledSprite.MaterialOverride != styleMaterial || !styleMaterial.GetShaderParameter("tint").AsColor().IsEqualApprox(new Color(.75f,.25f,.5f,.9f)) || RenderingServer.MaterialGetParam(styleMaterial.GetRid(), "picture").AsRid() != secondTexture.GetRid() || !Mathf.IsEqualApprox(styleMaterial.GetShaderParameter("angle").AsSingle(), .3f)) throw new InvalidOperationException("Reused blend material retained an obsolete drawing, tint or angle.");
            GD.Print("SPRITE_MATERIAL_PREPARATION_CONTRACT_OK source_clock=1 restored_pose=1 restored_style=1 blend_reuse=1 live_uniforms=1");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(styled);
            var profile=new FieldScene();AddChild(profile);profile.SetPhysicsProcess(false);profile.LoadField(doc,new());var profileDefinition=styleDefinition.Duplicate(true);profileDefinition["view_axis"]="x";profileDefinition["mirror_positive"]=false;profileDefinition["animations"].AsGodotDictionary()["idle.2"]=profileDefinition["animations"].AsGodotDictionary()["idle.4"];
            if(profile.SetCharacter("0",profileDefinition,new(){["1"]=firstTexture,["2"]=secondTexture})!=Error.Ok)throw new InvalidOperationException("World-axis profile fixture failed.");
            foreach(var target in new[]{new Vector3(3,0,0),new Vector3(-3,0,0),new Vector3(0,0,-3)})
            {
                profile.Actors["1"].Position=target;profile.Camera.RotateY(Mathf.Pi/2);profile.AimActor("0", new(ActorAimKind.Actor, Target: "1"));var sprite=profile.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
                if(sprite.Animation.ToString()!="idle.2"||sprite.FlipH!=(target.X<0))throw new InvalidOperationException("Profile facing changed with the camera or selected the wrong view.");
            }
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(profile);
            var backdrop=new FieldScene();AddChild(backdrop);backdrop.SetPhysicsProcess(false);var backdropDocument=doc.Duplicate(true);
            backdropDocument["background_layers"]=Json.ParseString("""[{"mode":"gradient","colors":[[0.1,0.2,0.3],[1,1,1],[0,0,0]],"reference_size":[320,224],"height":2,"distance":100},{"mode":"plane","texture":"cloud","height":10,"world_period":8,"uv_velocity":[0.125,-0.25],"pitch_tilt_curve":[[-1.5,-0.3],[0,0],[1.5,0.3]]}]""");
            if(backdrop.LoadField(backdropDocument,new(){["cloud"]=firstTexture})!=Error.Ok)throw new InvalidOperationException("Native layered backdrop failed.");
            backdrop.CameraEye=Vector3.Zero;backdrop.CameraTarget=Vector3.Forward;backdrop.CameraScriptMode=true;
            for(int tick=0;tick<60;tick++)backdrop.AdvancePresentation();var plane=backdrop.BackgroundLayers[1].Material;
            if(!plane.GetShaderParameter("phase").AsVector2().IsEqualApprox(new(.125f,-.25f))||!Mathf.IsEqualApprox(plane.GetShaderParameter("tilt").AsSingle(),0))throw new InvalidOperationException("Backdrop clock depends on render cadence or curve sampling changed.");
            backdrop.CameraTarget=new(0,.5f,-1);backdrop.AdvancePresentation();if(plane.GetShaderParameter("tilt").AsSingle()<=0)throw new InvalidOperationException("Backdrop pitch curve ignored its camera.");
            long beforeBackdrop=GC.GetAllocatedBytesForCurrentThread();
            for (int tick=0;tick<1024;tick++) backdrop.AdvancePresentation();
            long backdropBytes=GC.GetAllocatedBytesForCurrentThread()-beforeBackdrop;
            if (backdropBytes!=0) throw new InvalidOperationException("Layered backgrounds recreate shader argument names on source ticks: "+backdropBytes);
            GD.Print("BACKDROP_SOURCE_ALLOCATION_CONTRACT_OK runtime_bytes=",backdropBytes," source_ticks=1024 gradient=1 plane=1 pitch_curve=1");
            var panorama=new BackgroundLayer { Material=plane,Mode=BackgroundMode.Panorama,View=new MeshInstance3D(),BaseTurns=2,Turns=2 };
            backdrop.AddChild(panorama.View); backdrop.BackgroundLayers.Add(panorama);
            var gradient=backdrop.BackgroundLayers[0];
            if (backdrop.SetBackgroundPanorama(panorama,2)!=Error.Ok || backdrop.SetBackgroundAnchor(-3,2)!=Error.Ok || backdrop.SetBackgroundColors(gradient,Colors.Red,Colors.Green,Colors.Blue)!=Error.Ok || panorama.Distance!=3 || panorama.Height!=2 || panorama.Turns!=-2 || !panorama.View.Visible || !gradient.View!.Visible || !ReferenceEquals(backdrop.ActivePanorama,panorama) || !ReferenceEquals(backdrop.ActiveGradient,gradient)) throw new InvalidOperationException("Prepared source backgrounds do not refer to their actual layers.");
            if (backdrop.SetBackgroundAnchor(float.NaN,5)!=Error.InvalidParameter || panorama.Distance!=3 || panorama.Height!=2) throw new InvalidOperationException("Invalid background geometry partially changed a live layer.");
            var runtimePicture=ImageTexture.CreateFromImage(Image.CreateEmpty(48,16,false,Image.Format.Rgba8));
            if (backdrop.SetBackgroundPanoramaPicture(panorama,runtimePicture,new(48,16))!=Error.Ok || panorama.Material.GetShaderParameter("panorama").AsGodotObject()!=runtimePicture || panorama.Material.GetShaderParameter("pixel_size").AsVector2()!=new Vector2(48,16) || panorama.Width!=48 || panorama.PixelHeight!=16 || panorama.Distance!=3 || panorama.Turns!=-2)
                throw new InvalidOperationException("A runtime panorama picture did not replace the layer's picture and size alone.");
            if (backdrop.SetBackgroundPanoramaPicture(gradient,runtimePicture,new(48,16))!=Error.InvalidParameter || backdrop.SetBackgroundPanoramaPicture(panorama,runtimePicture,new(0,16))!=Error.InvalidParameter || panorama.Width!=48)
                throw new InvalidOperationException("An invalid runtime panorama picture changed a layer.");
            GD.Print("BACKGROUND_PANORAMA_PICTURE_CONTRACT_OK size=48x16");
            for (int warm=0;warm<64;warm++) { backdrop.SetBackgroundPanorama(panorama,2); backdrop.SetBackgroundAnchor(-3,2); backdrop.SetBackgroundColors(gradient,Colors.Red,Colors.Green,Colors.Blue); }
            long backgroundBefore=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<1024;repeat++) { backdrop.SetBackgroundPanorama(panorama,2); backdrop.SetBackgroundAnchor(-3,2); backdrop.SetBackgroundColors(gradient,Colors.Red,Colors.Green,Colors.Blue); }
            long backgroundConfigurationBytes=GC.GetAllocatedBytesForCurrentThread()-backgroundBefore;
            if (backgroundConfigurationBytes!=0 || gradient.Material.GetShaderParameter("top_color").AsColor()!=Colors.Red || gradient.Material.GetShaderParameter("bottom_color").AsColor()!=Colors.Blue) throw new InvalidOperationException("Background configuration allocates or misses the actual shader colors: "+backgroundConfigurationBytes);
            GD.Print("BACKDROP_CONFIGURATION_CONTRACT_OK runtime_bytes=",backgroundConfigurationBytes," repeat=1024 actual_layers=1 signed_distance=1 inverse_turns=1 native_colors=1 rejected_nan=1");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(backdrop);
            var invalidBackdrop=new FieldScene();AddChild(invalidBackdrop);var invalidDocument=backdropDocument.Duplicate(true);invalidDocument["background_layers"].AsGodotArray()[1].AsGodotDictionary()["world_period"]=0;
            if(invalidBackdrop.LoadField(invalidDocument,new(){["cloud"]=firstTexture})!=Error.InvalidData)throw new InvalidOperationException("Zero-period backdrop admitted.");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(invalidBackdrop);
            var modelField = new FieldScene(); AddChild(modelField); modelField.SetPhysicsProcess(false);
            var modelDocument = Json.ParseString("""{"schema":1,"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[0,0,0],[1,0,0],[0,1,0]],"uv":[[0,0],[1,0],[0,1]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]]},{"texture":"","vertices":[[0,0,0],[2,0,0],[0,2,0]],"uv":[[0,0],[1,0],[0,1]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}],"objects":[{"id":0,"model":0,"position":[2,3,4],"rotation_radians":[0.2,0.4,0.6]}],"walkmeshes":[]}""").AsGodotDictionary();
            if (modelField.LoadField(modelDocument, new()) != Error.Ok) throw new InvalidOperationException("Model fixture failed to load.");
            var modelActor = modelField.Actors["0"]; var authored = modelActor.Transform; var modelView = (Node3D)modelActor.GetChild(0);
            var modelInstance = (ModelInstance)modelView;
            IFieldPresentation presentedModel = modelField;
            if (presentedModel.SetActorSurfaceVisible("0", 0, false) != Error.Ok) throw new InvalidOperationException("A surface of a model's was not hidden.");
            if (modelInstance.GetSurfaceOverrideMaterial(0) == null || modelInstance.GetSurfaceOverrideMaterial(1) != null) throw new InvalidOperationException("Hiding a surface changed the material of another surface.");
            if (presentedModel.SetActorSurfaceVisible("0", 5, false) != Error.DoesNotExist || presentedModel.SetActorSurfaceVisible("0", -1, false) != Error.DoesNotExist) throw new InvalidOperationException("A surface that is not there was hidden.");
            if (presentedModel.SetActorSurfaceVisible("0", 0, true) != Error.Ok || modelInstance.GetSurfaceOverrideMaterial(0) != null) throw new InvalidOperationException("Showing a surface again did not put its material back.");
            if (presentedModel.SetActorSurfaceVisible("missing", 0, false) != Error.DoesNotExist) throw new InvalidOperationException("A surface of an actor that is not there was hidden.");
            GD.Print("ACTOR_SURFACE_CONTRACT_OK surfaces=2 hidden=1 restored=1");
            if (modelField.SetActorModelRotation("0", Vector3.Axis.Z, Mathf.Pi / 2) != Error.Ok || modelField.SetActorModelRotation("0", Vector3.Axis.Z, Mathf.Pi / 2) != Error.Ok || !modelActor.Transform.IsEqualApprox(authored) || !modelView.Basis.IsEqualApprox(new Basis(Vector3.Back, Mathf.Pi / 2))) throw new InvalidOperationException("Model swivel accumulated, replaced authored rotation or moved collision state.");
            if (modelField.SetActorModelRotation("0", Vector3.Axis.Z, 0) != Error.Ok || !modelView.Basis.IsEqualApprox(Basis.Identity)) throw new InvalidOperationException("Zero swivel did not restore the model bind transform.");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(modelField);
            var ground = new FieldScene(); AddChild(ground); ground.SetPhysicsProcess(false);
            var slope = Json.ParseString("""{"schema":1,"presentation_hz":30,"models":[],"objects":[{"id":0,"position":[0.2,0.1,0.1],"sprite":true},{"id":1,"position":[0.2,0.1,0.1],"sprite":true}],"walkmeshes":[{"vertices":[[0,0,0],[4,2,0],[0,0,4]],"triangles":[{"vertices":[0,1,2]}]}]}""").AsGodotDictionary();
            if (ground.LoadField(slope, new()) != Error.Ok || ground.AttachPlayer("0", ground.WalkmeshLayers[0]) != Error.Ok) throw new InvalidOperationException("Slope fixture failed to load.");
            if (ground.SetCameraLimits(Vector2.Zero, Vector2.One) != Error.Ok) throw new InvalidOperationException("Structured camera limits rejected.");
            ground._PhysicsProcess(1d / 60); if (!Mathf.IsEqualApprox(ground.CameraTarget.X, .2f) || !Mathf.IsEqualApprox(ground.CameraTarget.Z, .1f)) throw new InvalidOperationException("Structured limits clamped follow to zero.");
            ground.Actors["0"].Position = new(2, 1, .1f); ground._PhysicsProcess(1d / 60); if (!Mathf.IsEqualApprox(ground.CameraTarget.X, 1)) throw new InvalidOperationException("Camera escaped its maximum bound.");
            ground.SetActorPhysics("1", elevation: true);
            ground.TravelActor("1", new(new Vector3(2, 0, .1f), HasHeight: false));
            for (int tick = 0; tick < 35; tick++) { ground.AdvancePresentation(); var point = ground.Actors["1"].Position; if (Math.Abs(point.Y - point.X / 2) > .001) throw new InvalidOperationException("Scripted movement did not follow the slope."); }
            if (ground.Actors["1"].Position.X < 1.99f) throw new InvalidOperationException("Grounded movement failed to arrive.");
            ground.Actors["1"].Position = new(.2f, .1f, .1f); ground.FollowActor("1", "0", 60);
            for (int tick = 0; tick < 35; tick++) { ground.AdvancePresentation(); var point = ground.Actors["1"].Position; if (Math.Abs(point.Y - point.X / 2) > .001) throw new InvalidOperationException("Following actor left the slope."); }
            ground.TravelActor("1", new(new Vector3(2, 3, .1f), Ticks: 10));
            for (int tick = 0; tick < 10; tick++) ground.AdvancePresentation(); if (!Mathf.IsEqualApprox(ground.Actors["1"].Position.Y, 3)) throw new InvalidOperationException("Explicit vertical motion was projected onto the floor.");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(ground);
            var particles = new FieldScene(); AddChild(particles); particles.SetPhysicsProcess(false);
            if (particles.LoadField(doc, new()) != Error.Ok) throw new InvalidOperationException("Particle fixture failed to load.");
            using var pixels = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); pixels.Fill(Colors.White);
            particles.ParticleShapes["0"] = new(ImageTexture.CreateFromImage(pixels), Vector2.One, Vector2.Zero, false);
            if (particles.PrepareParticles(new int[] { 4,0,0,0,0,0,0,0 },groups:1)!=Error.Ok || particles.ResetParticles("0")!=Error.Ok || particles.SelectParticleBank(0,4,0,32767)!=Error.Ok) throw new InvalidOperationException("Particle setup rejected.");
            var particleBank=particles.CurrentParticleBank; particleBank.Shape="0"; particleBank.Prewarm=true; particleBank.EndDelay=8; particleBank.FadeIn=4; particleBank.FadeOut=4; particleBank.SizeDelta=new(.25f,0); particleBank.Start=particleBank.End=Vector3.Right;
            if (particles.StartParticles("0")!=Error.Ok) throw new InvalidOperationException("Prepared particle start rejected.");
            particles.AdvancePresentation(); var puffs = particles.FindChildren("*", "Sprite3D", true, false);
            if (puffs.Count != 4) throw new InvalidOperationException("Prewarmed particle count changed.");
            float[] scales = { 1.25f, 1.75f, 2.25f, 2.75f }, alphas = { .25f, .75f, .75f, .25f };
            for (int index = 0; index < puffs.Count; index++)
            {
                var puff = (Sprite3D)puffs[index];
                if (!Mathf.IsEqualApprox(puff.Scale.X, scales[index]) || !Mathf.IsEqualApprox(puff.Modulate.A, alphas[index]) || !puff.Position.IsEqualApprox(Vector3.Right)) throw new InvalidOperationException("Particle prewarm, scale, fade or motion changed.");
            }
            long particleAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 64; tick++) particles.AdvancePresentation();
            if (GC.GetAllocatedBytesForCurrentThread() - particleAllocated > 64 * 4096) throw new InvalidOperationException("Steady particle simulation exceeds its allocation budget.");
            particles.StopParticles("0");
            for (int tick = 0; tick < 16; tick++) particles.AdvancePresentation(); await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (particles.ActiveParticleBanks != 0 || particles.ActiveParticleGroups != 0) throw new InvalidOperationException("Stopped particle emission did not drain its existing lifetimes.");
            particles.SetActorPosition("0",new(5,0,0)); particles.SetActorFacing("0",Mathf.Pi/2);
            particles.ResetParticles("0"); particles.SelectParticleBank(0,1,0,1);
            particleBank=particles.CurrentParticleBank; particleBank.Shape="0"; particleBank.StartDelay=0; particleBank.EndDelay=3;
            particleBank.Start=particleBank.End=Vector3.Right;
            particles.StartParticles("0"); particles.SetActorPosition("0",new(7,0,0)); particles.AdvancePresentation();
            var emitted=(Sprite3D)puffs[0];
            if (!emitted.GlobalPosition.IsEqualApprox(new(7,0,-1))) throw new InvalidOperationException("A particle used its effect-start transform instead of its birth-time actor heading.");
            var birthPosition=emitted.GlobalPosition;
            particles.SetActorPosition("0",new(9,0,0)); particles.AdvancePresentation();
            if (emitted.GlobalPosition!=birthPosition) throw new InvalidOperationException("Moving an emitter moved particles that had already been born.");
            particles.StopParticles("0",true);
            particles.Actors["0"].Rotation=new(0,Mathf.Pi/2,0);
            particles.SetActorPosition("0",new(5,0,0)); particles.ResetParticles("0",ParticleSpace.Model,startOrigin:true); particles.SelectParticleBank(0,1,0,1);
            particleBank=particles.CurrentParticleBank; particleBank.Shape="0"; particleBank.StartDelay=0; particleBank.Start=particleBank.End=Vector3.Right;
            particles.StartParticles("0"); particles.AdvancePresentation();
            if (!emitted.GlobalPosition.IsEqualApprox(new(5,0,-2))) throw new InvalidOperationException("A model-relative emission lost its actual transform or configured start origin.");
            particles.StopParticles("0",true); particles.Actors["0"].Rotation=Vector3.Zero; particles.SetActorFacing("0",0);
            var emissionRigA=new Node3D(); var emissionBoneA=new Node3D { Name="Bone",Position=Vector3.Up }; emissionRigA.AddChild(emissionBoneA); emissionRigA.AddChild(new AnimationPlayer());
            var emissionRigB=new Node3D(); var emissionBoneB=new Node3D { Name="Bone",Position=Vector3.Up*3 }; emissionRigB.AddChild(emissionBoneB); emissionRigB.AddChild(new AnimationPlayer());
            if (particles.PrepareRigBank("0","a",emissionRigA)!=Error.Ok || particles.PrepareRigBank("0","b",emissionRigB)!=Error.Ok || particles.BindAttachmentAnchor("0","Bone",out _)!=Error.Ok) throw new InvalidOperationException("Native particle anchors did not bind at import.");
            particles.ActivateRig(particles.RigBanks[("0","a")]);
            if (particles.ResetParticles("0",ParticleSpace.Anchor,"Bone",startOrigin:true)!=Error.Ok || particles.SelectParticleBank(0,1,0,1)!=Error.Ok) throw new InvalidOperationException("Prepared anchor emission was rejected.");
            particleBank=particles.CurrentParticleBank; particleBank.Shape="0"; particleBank.StartDelay=0; particleBank.Start=particleBank.End=Vector3.Right;
            particles.StartParticles("0"); particles.ActivateRig(particles.RigBanks[("0","b")]); particles.AdvancePresentation();
            if (!emitted.GlobalPosition.IsEqualApprox(new(7,3,0))) throw new InvalidOperationException("A particle retained an outgoing rig bank instead of its birth-time anchor.");
            int emissionChildren=particles.GetChildCount();
            if (particles.PrepareParticles(new int[] { 1,0,0,0,0,0,0,0 },groups:1)!=Error.Ok || particles.ActiveParticleGroups!=1 ||
                particles.GetChildCount()!=emissionChildren || particles.PrepareParticles(new int[] { 5,0,0,0,0,0,0,0 },groups:1)!=Error.Unconfigured || particles.ActiveParticleGroups!=1)
                throw new InvalidOperationException("Resource preflight reset a running effect or accepted an unprepared capacity increase.");
            particles.StopParticles("0",true);
            long emissionBytes=0;
            for (int stage=0;stage<2;stage++)
            {
                long before=GC.GetAllocatedBytesForCurrentThread();
                for (int cycle=0;cycle<1024;cycle++)
                {
                    particles.ActivateRig(particles.RigBanks[("0",cycle%2==0?"a":"b")]);
                    particles.ResetParticles("0",ParticleSpace.Anchor,"Bone",startOrigin:true); particles.SelectParticleBank(0,1,0,1);
                    particles.CurrentParticleBank.Shape="0"; particles.CurrentParticleBank.StartDelay=0;
                    particles.StartParticles("0"); particles.AdvancePresentation(); particles.StopParticles("0",true);
                }
                emissionBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            }
            if (emissionBytes!=0 || particles.GetChildCount()!=emissionChildren) throw new InvalidOperationException("Bound particle emission creates temporary state or native resources: "+emissionBytes);
            GD.Print("PARTICLE_EMISSION_FRAME_CONTRACT_OK runtime_bytes=",emissionBytes," repeat=1024 birth_time_pose=1 released_particles_independent=1 model_origin=1 actual_selected_bone=1 resource_preflight_preserves_running_effect=1");
            field.Visible=false;
            particles.SetActorPosition("0",new(0,1,0)); particles.SetCameraScriptMode(true); particles.SnapCamera(CameraPart.Eye,new(0,1,4)); particles.SnapCamera(CameraPart.Target,new(0,1,0));
            using var occluderMesh=new QuadMesh { Size=Vector2.One*2 };
            using var occluderMaterial=new StandardMaterial3D { ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,AlbedoColor=Colors.Green,CullMode=BaseMaterial3D.CullModeEnum.Disabled };
            var occluder=new MeshInstance3D { Mesh=occluderMesh,MaterialOverride=occluderMaterial,Position=new(0,1,1) }; particles.AddChild(occluder);
            foreach (var depth in new[] { ParticleDepth.Overlay,ParticleDepth.Normal,ParticleDepth.Forward,ParticleDepth.Backward })
            {
                occluder.Position=new(0,1,depth==ParticleDepth.Backward?-.5f:.5f);
                particles.ResetParticles("0"); particles.SelectParticleBank(0,1,0,1);
                particleBank=particles.CurrentParticleBank; particleBank.Shape="0"; particleBank.Blend="mix"; particleBank.StartDelay=0; particleBank.Color=Vector3.Right; particleBank.Depth=depth;
                particles.StartParticles("0"); particles.AdvancePresentation();
                await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                using var frameImage=GetViewport().GetTexture().GetImage(); var centerPixel=frameImage.GetPixel(frameImage.GetWidth()/2,frameImage.GetHeight()/2);
                bool red=centerPixel.R>centerPixel.G+.25f;
                bool expectedRed=depth is ParticleDepth.Overlay or ParticleDepth.Forward;
                if (red!=expectedRed || !expectedRed && centerPixel.G<centerPixel.R+.25f)
                    throw new InvalidOperationException("Particle depth pipelines lost opaque-scene occlusion: "+depth+" "+centerPixel);
                particles.StopParticles("0",true);
            }
            GD.Print("PARTICLE_DEPTH_RENDER_CONTRACT_OK overlay_over_geometry=1 normal_scene_depth=1 forward_bias=1 backward_bias=1 pipelines=4");
            field.Visible=true;
            particles.QueueFree();
            var lazy = new FieldScene(); AddChild(lazy); lazy.SetPhysicsProcess(false);
            if (lazy.LoadField(doc, new()) != Error.Ok) throw new InvalidOperationException("On-demand particle fixture failed to load.");
            lazy.ParticleShapes["0"] = new(ImageTexture.CreateFromImage(pixels), Vector2.One, Vector2.Zero, false);
            if (lazy.PrepareParticles(new int[] { 100,100,0,0,0,0,0,0 },groups:2,onDemand:true)!=Error.Ok || lazy.PreparedParticleCount!=0) throw new InvalidOperationException("On-demand particle preparation created sprites up front.");
            lazy.ResetParticles("0"); lazy.SelectParticleBank(0,3,0,1); lazy.CurrentParticleBank.Shape="0"; lazy.CurrentParticleBank.StartDelay=0;
            if (lazy.StartParticles("0")!=Error.Ok || lazy.PreparedParticleCount!=3) throw new InvalidOperationException("An on-demand start did not create exactly its group's sprites.");
            lazy.StopParticles("0",true); lazy.ResetParticles("0"); lazy.SelectParticleBank(0,5,0,1); lazy.CurrentParticleBank.Shape="0"; lazy.CurrentParticleBank.StartDelay=0;
            if (lazy.StartParticles("0")!=Error.Ok || lazy.PreparedParticleCount!=5) throw new InvalidOperationException("A larger on-demand start did not grow the reused group by the difference.");
            lazy.AdvancePresentation(); if (lazy.ActiveParticleBanks!=1) throw new InvalidOperationException("The grown group did not run.");
            if (lazy.SelectParticleBank(1,101,0,1)!=Error.InvalidParameter) throw new InvalidOperationException("An on-demand bank accepted a count above its bound.");
            lazy.SelectParticleBank(1,2,0,1); lazy.CurrentParticleBank.Shape="0";
            if (lazy.StartParticles("0")!=Error.Ok || lazy.ActiveParticleGroups!=2 || lazy.StartParticles("0")!=Error.OutOfMemory) throw new InvalidOperationException("On-demand groups lost their group limit.");
            GD.Print("PARTICLE_ON_DEMAND_CONTRACT_OK up_front=0 created=3 grown=5 bound=1 group_limit=2");
            var viewed = new FieldScene(); AddChild(viewed); viewed.SetPhysicsProcess(false);
            if (viewed.LoadField(doc, new()) != Error.Ok) throw new InvalidOperationException("Camera view fixture failed to load.");
            viewed.SetCameraScriptMode(true); viewed.EventControlledInput = true;
            if (viewed.SetCameraView(new(1, 2, 3), new(4, 5, 6)) != Error.Ok || viewed.SetCameraView(new(float.NaN, 0, 0), Vector3.Zero) != Error.InvalidParameter) throw new InvalidOperationException("SetCameraView rejected a finite view or took a non-finite one.");
            viewed.AdvancePresentation(); viewed.CommitPresentationFrame();
            if (viewed.CameraEye != new Vector3(1, 2, 3) || viewed.CameraTarget != new Vector3(4, 5, 6) || viewed.CameraEyeGoal != viewed.CameraEye || !viewed.Camera.Position.IsEqualApprox(new(1, 2, 3)))
                throw new InvalidOperationException("A presentation step moved the view SetCameraView placed: " + viewed.CameraEye + " " + viewed.CameraTarget + " " + viewed.Camera.Position);
            viewed.QueueFree();
            GD.Print("CAMERA_VIEW_CONTRACT_OK placed=1 kept_over_step=1 goals_follow=1 rejects_nonfinite=1");
            lazy.QueueFree();
            var rig = new Node3D(); var joint = new Node3D { Name = "Joint" }; rig.AddChild(joint); var player = new AnimationPlayer(); var library = new AnimationLibrary(); library.AddAnimation("idle", new Animation { Length = 1 });
            foreach (string name in new[] { "moving", "pose" })
            {
                var clip = new Animation { Length = 1, LoopMode = Animation.LoopModeEnum.Linear }; int track = clip.AddTrack(Animation.TrackType.Rotation3D); clip.TrackSetPath(track, "Joint");
                clip.RotationTrackInsertKey(track, 0, new Quaternion(Vector3.Back, name == "pose" ? Mathf.Pi / 2 : 0)); clip.RotationTrackInsertKey(track, 1, new Quaternion(Vector3.Back, Mathf.Pi / 2)); library.AddAnimation(name, clip);
            }
            player.AddAnimationLibrary("", library); rig.AddChild(player);
            var rigShown = new MeshInstance3D { Name = "Shown", Mesh = new BoxMesh() }; joint.AddChild(rigShown);
            if (field.PrepareRigBank("0","default",rig) != Error.Ok || field.ActivateRig(field.Rigs["0"]) != Error.Ok) throw new InvalidOperationException("Native rig binding failed.");
            // A rig's own light (SetRigLight): the instance uniforms of the vertex-lit shader on each drawn instance of the rig.
            if (field.SetRigLight("0", new Color(1.5f, 1.25f, 1), new Vector3(.5f, .25f, .125f)) != Error.Ok || rigShown.GetInstanceShaderParameter("wol_tint").AsVector3() != new Vector3(1.5f, 1.25f, 1)
                || rigShown.GetInstanceShaderParameter("wol_light_back").AsVector4() != new Vector4(.5f, .25f, .125f, 1)) throw new InvalidOperationException("A rig's own light did not reach its instances.");
            if (field.SetRigLight("0", Colors.White, null) != Error.Ok || rigShown.GetInstanceShaderParameter("wol_tint").AsVector3() != Vector3.One || rigShown.GetInstanceShaderParameter("wol_light_back").AsVector4() != Vector4.Zero)
                throw new InvalidOperationException("A rig's own light was not restored.");
            if (field.SetRigLight("none", Colors.White, null) != Error.DoesNotExist || field.SetRigLight("0", new Color(float.NaN, 1, 1), null) != Error.InvalidParameter) throw new InvalidOperationException("A rig light without a rig or with a colour that is not finite was accepted.");
            GD.Print("RIG_LIGHT_CONTRACT_OK instance_tint=1 instance_back=1 restored=1 refusals=2");
            var movingRequest = new RigAnimation { Clips = ["moving"], Loop = true };
            var poseCommand = new RigAnimation { Clips = ["pose"], Loop = true, BlendTicks = 10, PoseTransition = true, RotationOrder = EulerOrder.Xyz };
            if (field.PrepareRigAnimation("0",movingRequest) != Error.Ok || field.PrepareRigAnimation("0",poseCommand) != Error.Ok) throw new InvalidOperationException("Native clip resources did not prepare.");
            field.PlayRigAnimation("0",movingRequest); player.Advance(0);
            if (field.PlayRigAnimation("0",poseCommand) != Error.Ok || !joint.Quaternion.IsEqualApprox(Quaternion.Identity)) throw new InvalidOperationException("Pose transition skipped its initial anchor.");
            for (int tick = 1; tick <= 10; tick++) { field.AdvancePresentation(); if (Math.Abs(joint.Quaternion.Dot(new Quaternion(Vector3.Back, Mathf.DegToRad(tick * 9)))) < .99999f) throw new InvalidOperationException("A pose transition advanced the outgoing clip instead of the frozen source pose."); }
            field.PlayRigAnimation("0",movingRequest); player.Advance(0); field.PlayRigAnimation("0",poseCommand); for (int tick = 0; tick < 3; tick++) field.AdvancePresentation();
            var stopped = joint.Transform; field.PlayRigAnimation("0",new RigAnimation { Stop = true }); for (int tick = 0; tick < 5; tick++) field.AdvancePresentation(); if (!joint.Transform.IsEqualApprox(stopped)) throw new InvalidOperationException("Stopped pose transition continued changing the rig.");
            field.SetActorFacing("0", Mathf.Pi / 2);
            var command = new RigAnimation { Clips = ["idle"], Loop = true, RootDeltas = [new(0,0,2),new(2,0,0)], RootPeriod = 2 };
            if (field.PrepareRigAnimation("0",command) != Error.Ok || field.PlayRigAnimation("0",command) != Error.Ok) throw new InvalidOperationException("Root motion rejected.");
            field.AdvancePresentation(); if (!field.Actors["0"].Position.IsEqualApprox(new(1, 0, 0))) throw new InvalidOperationException("Root motion skipped its fractional sample.");
            for (int tick = 0; tick < 4; tick++) field.AdvancePresentation();
            if (!field.Actors["0"].Position.IsEqualApprox(new(2, 0, -2)) || field.RigRootMotion.ContainsKey("0")) throw new InvalidOperationException("Root motion basis or termination changed.");
            command.RootLoop = true; command.RootHeading = Mathf.Pi; field.PlayRigAnimation("0",command); field.ActorTimeScales["0"] = 2.5f; field.AdvancePresentation();
            if (!field.Actors["0"].Position.IsEqualApprox(new(0, 0, -1.5f))) throw new InvalidOperationException("Root motion loop speed changed.");
            field.PlayRigAnimation("0",new RigAnimation { Stop = true });
            field.Actors["0"].Position = Vector3.Zero;
            field.PrepareActorConditions(2); int distanceReceipts = 0; float sampledDistance = -1;
            field.WaitForActorDistance("0", new(new(2, ThresholdComparison.LessOrEqual), Target: "1", Period: 2), new PresentationReceipt(2200, 0, 1), (in PresentationReceipt _, in ActorConditionResult result) => { distanceReceipts++; sampledDistance = result.Value; });
            field.SetActorMotion("0", new(Destination: new Vector3(2, 0, 0), Ticks: 4));
            field.AdvancePresentation(); if (distanceReceipts > 0) throw new InvalidOperationException("Proximity completed before its sample."); field.AdvancePresentation();
            if (distanceReceipts != 1 || !Mathf.IsEqualApprox(sampledDistance, 2)) throw new InvalidOperationException("Proximity sample changed.");
            var authoredLine = new DialogueMessage("An authored line that exceeds the narrow box without a source newline.");
            var narrowStyle = new DialogueStyle(new(16,136), new(80,56), new(8,8));
            field.OpenDialogue("0", authoredLine, narrowStyle with { Wrap = false, Alignment = HorizontalAlignment.Center });
            var unwrapped = field.Dialogues["0"];
            if (unwrapped.Pages.Length != 1 || unwrapped.Current.Text != authoredLine.Text || unwrapped.Label.AutowrapMode != TextServer.AutowrapMode.Off || unwrapped.Label.HorizontalAlignment != HorizontalAlignment.Center)
                throw new InvalidOperationException("Typed dialogue lost source-authored line layout or alignment.");
            field.CloseDialogue("0"); field.OpenDialogue("0", authoredLine, narrowStyle);
            if (field.Dialogues["0"].Pages.Length <= 1 || field.Dialogues["0"].Label.AutowrapMode != TextServer.AutowrapMode.WordSmart || field.Dialogues["0"].Label.HorizontalAlignment != HorizontalAlignment.Left)
                throw new InvalidOperationException("Wrapped dialogue reused an incompatible prepared layout or retained centered alignment.");
            field.CloseDialogue("0");
            GD.Print("DIALOGUE_AUTHORED_LAYOUT_CONTRACT_OK source_line=1 centered=1 wrap_cache_isolated=1 style_reset=1");
            field.OpenDialogue("0", new DialogueMessage(" "), new DialogueStyle(new(16,136), new(120,56), new(8,8), DismissOnConfirm: false, Wrap: false));
            if (field.SetDialogueText("0", "Given\nlines") != Error.Ok || field.Dialogues["0"].Label.Text != "Given\nlines" || field.Dialogues["0"].Label.VisibleCharacters != 11 || field.Dialogues["0"].HasRevealWork || field.SetDialogueText("absent", "x") != Error.DoesNotExist)
                throw new InvalidOperationException("Given dialogue text was not shown whole.");
            field.CloseDialogue("0");
            GD.Print("DIALOGUE_GIVEN_TEXT_CONTRACT_OK");
            if (field.SetScreenDistortionPhase(new(Mathf.Tau + 1, -1)) != Error.Ok || !Mathf.IsEqualApprox(field.WarpPhase.X, 1) || !Mathf.IsEqualApprox(field.WarpPhase.Y, Mathf.Tau - 1) || field.SetScreenDistortionPhase(new(float.NaN, 0)) != Error.InvalidParameter)
                throw new InvalidOperationException("The screen distortion phase was not set.");
            GD.Print("SCREEN_DISTORTION_PHASE_CONTRACT_OK");
            if (field.SetScreenDistortionQuantum(new(1 / 320f, 1 / 224f), true) != Error.Ok || field.ScreenDistortionQuantum != (new Vector2(1 / 320f, 1 / 224f), true)
                || field.SetScreenDistortionQuantum(new(-1, 0), false) != Error.InvalidParameter || field.SetScreenDistortionQuantum(new(float.NaN, 0), false) != Error.InvalidParameter || field.ScreenDistortionQuantum != (new Vector2(1 / 320f, 1 / 224f), true)
                || field.SetScreenDistortionQuantum(Vector2.Zero, false) != Error.Ok || field.ScreenDistortionQuantum != (Vector2.Zero, false))
                throw new InvalidOperationException("The screen distortion's whole-pixel waves were not kept, or a bad quantum was taken.");
            GD.Print("SCREEN_DISTORTION_QUANTUM_CONTRACT_OK kept=1 refused=1 cleared=1");
            if (field.SetScreenDistortionWave(new(7, 5), Vector2.One, Vector2.One, Vector2.Zero) != Error.Unconfigured || field.PrepareScreenDistortion(new(4, 2)) != Error.Ok
                || field.SetScreenDistortionWave(new(4, 2), new(.01f, .02f), new(3, 4), new(Mathf.Tau + 1, 2)) != Error.Ok || field.WarpAmplitude != new Vector2(.01f, .02f) || field.WarpFrequency != new Vector2(3, 4)
                || !Mathf.IsEqualApprox(field.WarpPhase.X, 1) || field.WarpSpeed != Vector2.Zero || !field.ScreenWarp.Visible || field.SetScreenDistortionWave(new(4, 2), new(float.NaN, 0), Vector2.One, Vector2.Zero) != Error.InvalidParameter)
                throw new InvalidOperationException("The screen distortion's given wave was not taken at once, or a bad one was taken.");
            field.StopScreenDistortion(0);
            GD.Print("SCREEN_DISTORTION_WAVE_CONTRACT_OK taken=1 speed_zero=1 refused=1");
            field.OpenDialogue("0", new DialogueMessage(" "), new DialogueStyle(new(16,136), new(120,56), new(8,8), DismissOnConfirm: false, Wrap: false));
            var view = new DialogueView("Yes\nNo", new Rect2(20, 100, 60, 40), new Color(1, .5f, 1), 1, Colors.White, new Vector2(30, 20));
            if (field.SetDialogueView("0", view) != Error.Ok) throw new InvalidOperationException("A given dialogue view was refused.");
            var shownView = field.Dialogues["0"];
            if (shownView.Panel.Position != new Vector2(20, 100) || shownView.Panel.Size != new Vector2(60, 40) || shownView.Label.Modulate != new Color(1, .5f, 1) || shownView.ChoiceLine != 1
                || shownView.ContinueMarker is not { Visible: true } marker || marker.Position != new Vector2(30, 20) || shownView.Label.Text != "Yes\nNo")
                throw new InvalidOperationException("A given dialogue view did not show its box, tint, highlighted line and marker.");
            if (field.SetDialogueView("0", view with { HighlightLine = -1, Marker = null }) != Error.Ok || shownView.ChoiceLine != -1 || shownView.ContinueMarker!.Visible || shownView.ChoiceMarker.Visible)
                throw new InvalidOperationException("A given dialogue view kept a highlight or marker it no longer has.");
            field.CloseDialogue("0");
            GD.Print("DIALOGUE_GIVEN_VIEW_CONTRACT_OK");
            field.OpenDialogue("0", new DialogueMessage("A😀 long message with enough text to wrap onto many lines and require more than one bounded page. More text to verify paging and dismissal."), new DialogueStyle(new(16,136), new(120,56), new(8,8)));
            if (field.Dialogues["0"].Pages.Length < 2) throw new InvalidOperationException("Bounded dialogue did not paginate.");
            field.AdvanceDialogue();
            var dialogue = field.Dialogues["0"]; var label = (Label)dialogue.Label; var panel = label.GetParent<Panel>();
            if (!panel.ClipContents || label.Position.X + label.Size.X > panel.Size.X || label.Position.Y + label.Size.Y > panel.Size.Y) throw new InvalidOperationException("Dialogue can escape its panel.");
            int guard = 0; while (field.Dialogues.Count > 0 && guard++ < 30) field.AdvanceDialogue(); if (field.Dialogues.Count != 0) throw new InvalidOperationException("Confirm could not dismiss completed dialogue.");
            var removed = field.Actors["0"];
            if (field.FollowCamera("0") != Error.Ok) throw new InvalidOperationException("Native follow camera rejected.");
            field.AttachActor("1", "0");
            int removedConditions = 0;
            field.WaitForActorDistance("0", new(new(0, ThresholdComparison.Less), Target: "1"), new PresentationReceipt(2201, 0, 1), (in PresentationReceipt _, in ActorConditionResult result) => { if (result.End == ActorConditionEnd.Removed) removedConditions++; });
            if (field.RemoveActor("0") != Error.Ok) throw new InvalidOperationException("Actor removal rejected.");
            if (removedConditions != 1 || field.ActorConditionCount != 0) throw new InvalidOperationException("A wait on a removed actor did not complete.");
            if (field.Actors.ContainsKey("0") || field.Rigs.ContainsKey("0") || field.ActorAttachments.ContainsKey("1") || field.CameraFollowId != "") throw new InvalidOperationException("Actor removal kept state for the actor.");
            for (int tick = 0; tick < 4; tick++) field.AdvancePresentation();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (IsInstanceValid(removed) || field.RemoveActor("0") != Error.DoesNotExist) throw new InvalidOperationException("A removed actor's node survived, or removal repeated.");
            GD.Print("PRESENTATION_CONTRACT_OK rig_fractional_motion=1 proximity=1 unicode_pages=1 clipping=1 confirm=1 actor_removal=1");
            int buses = AudioServer.BusCount; var audio = new AudioDirector(); AddChild(audio);
            var receipts = new List<(PresentationReceipt Id, bool Interrupted)>(256); audio.CommandCompleted += (id, interrupted) => receipts.Add((id, interrupted));
            using var stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 6000, Data = new byte[400] };
            using var longStream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 6000, Data = new byte[12000] };
            if (audio.PlaySound(stream, 3, pan: .5f) != Error.Ok) throw new InvalidOperationException("Native audio rejected.");
            int channelBus = AudioServer.GetBusIndex("wol_audio_" + audio.GetInstanceId() + "_3"); using var panner = (AudioEffectPanner)AudioServer.GetBusEffect(channelBus, 0);
            if (audio.PanSound(3, -2) != Error.Ok || panner.Pan != -1) throw new InvalidOperationException("Active-channel pan did not clamp/update its existing panner.");
            if (audio.PanSound(99, 0) != Error.InvalidParameter || audio.PanSound(3, float.NaN) != Error.InvalidParameter || panner.Pan != -1) throw new InvalidOperationException("Invalid pan altered an active sound.");
            var finite = new PresentationReceipt(1, 0, 1); var finite30 = new PresentationReceipt(1, 0, 2);
            audio.WaitForSounds(finite, 1 << 3); audio.AdvancePresentation(); if (receipts.Count != 0) throw new InvalidOperationException("Audio ended early."); audio.AdvancePresentation();
            if (receipts.Count != 1 || receipts[0] != (finite, false)) throw new InvalidOperationException("Audio wait failed.");
            audio.PresentationHz = 30; audio.PlaySound(stream, 1); audio.WaitForSounds(finite30, 1 << 1); audio.AdvancePresentation();
            if (receipts.Count != 2 || receipts[1] != (finite30, false)) throw new InvalidOperationException("Audio duration depends on display cadence.");
            receipts.Clear(); audio.PlaySound(stream, 0); audio.PlaySound(longStream, 1);
            var joined = new PresentationReceipt(1, 1, 1); audio.WaitForSounds(joined, 3); audio.AdvancePresentation();
            if (receipts.Count != 0) throw new InvalidOperationException("A multi-channel wait completed after only one channel ended.");
            audio.StopSound(1); if (receipts.Count != 1 || receipts[0] != (joined, false)) throw new InvalidOperationException("Stop did not release the remaining channel dependency.");
            receipts.Clear(); audio.PlaySound(longStream, 3, loop: true);
            var firstWait = new PresentationReceipt(1, 2, 1); var middleWait = new PresentationReceipt(1, 3, 1); var lastWait = new PresentationReceipt(1, 4, 1);
            audio.WaitForSounds(firstWait, 8); audio.WaitForSounds(middleWait, 8); audio.WaitForSounds(lastWait, 8);
            if (!audio.Cancel(middleWait) || audio.Cancel(middleWait) || receipts.Count != 1 || receipts[0] != (middleWait, true)) throw new InvalidOperationException("Sound wait cancellation was not exact.");
            audio.StopSound(3); if (receipts.Count != 3 || receipts[1] != (firstWait, false) || receipts[2] != (lastWait, false)) throw new InvalidOperationException("Cancelling a middle channel waiter damaged sibling links.");
            receipts.Clear(); audio.PlaySound(stream, 7); audio.PlaySound(stream, 0);
            var olderChannelSeven = new PresentationReceipt(1, 7, 1); var newerChannelZero = new PresentationReceipt(1, 8, 1);
            audio.WaitForSounds(olderChannelSeven, 128); audio.WaitForSounds(newerChannelZero, 1); audio.AdvancePresentation();
            if (receipts.Count != 2 || receipts[0] != (olderChannelSeven, false) || receipts[1] != (newerChannelZero, false)) throw new InvalidOperationException("Channel numbering changed simultaneous completion order.");
            receipts.Clear();
            var immediate = new PresentationReceipt(1, 5, 1); audio.WaitForSounds(immediate, 0);
            if (receipts.Count != 1 || receipts[0] != (immediate, false)) throw new InvalidOperationException("An idle channel wait did not complete synchronously.");
            receipts.Clear(); audio.PlaySound(longStream, 3, loop: true);
            var repeated = new PresentationReceipt(1, 6, 1);
            for (int tick = 0; tick < 256; tick++) { audio.WaitForSounds(repeated, 8); audio.Cancel(repeated); receipts.Clear(); audio.AdvancePresentation(); }
            long audioStart = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 256; tick++) { audio.WaitForSounds(repeated, 8); audio.Cancel(repeated); receipts.Clear(); audio.AdvancePresentation(); }
            long audioBytes = GC.GetAllocatedBytesForCurrentThread() - audioStart;
            if (audioBytes != 0) throw new InvalidOperationException("Typed channel waits allocated managed objects: " + audioBytes);
            audio.StopSound(3); audio.Free(); if (AudioServer.BusCount != buses) throw new InvalidOperationException("Audio leaked native buses.");
            GD.Print("TYPED_AUDIO_CONTRACT_OK runtime_bytes=", audioBytes, " linked_waits=1 exact_cancel=1 multi_channel=1 synchronous=1 original_order=1 no_pending_scan=1");
            field.QueueFree(); await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            stream.Dispose(); longStream.Dispose();
            GD.Print("AUDIO_CONTRACT_OK source_clock=1 finite_receipts=2 bus_retirement=1"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
