using Godot;
using System;
using Wol.Engine.World;
using Wol.Engine.Flow;

namespace Wol.Engine.Validation;

public partial class ValidateFieldSurfaces : Node
{
    public override async void _Ready()
    {
        try
        {
            var field=new FieldScene();AddChild(field);field.SetProcess(false);field.SetPhysicsProcess(false);
            using var image=Image.CreateEmpty(2,2,false,Image.Format.Rgba8);image.Fill(Colors.White);using var texture=ImageTexture.CreateFromImage(image);
            using var source=Json.ParseString("""{"schema":1,"models":[],"background_layers":[{"resource":"gradient","mode":"gradient","enabled":false,"reference_size":[320,224],"distance":64,"height":0,"colors":[[0,0,0],[0,0,0],[0,0,0]]},{"resource":"panorama","mode":"panorama","texture":"background","enabled":false,"reference_size":[320,224],"pixel_size":[2,2],"distance":64,"height":0,"distance_scale":{"offset":2,"step":0.25,"levels":256,"quantum":0.015625}}],"objects":[{"id":1,"position":[0.25,0,0.25],"sprite":true},{"id":2,"position":[0,0,3],"sprite":true},{"id":3,"position":[5,0,2],"model":-1}],"walkmeshes":[{"vertices":[[0,0,0],[2,0,0],[0,0,2],[4,0,0],[4,0,2]],"triangles":[{"vertices":[0,1,2],"material_index":7},{"vertices":[1,3,4],"material_index":8}]},{"vertices":[[0,1,0],[2,1,0],[0,1,2]],"triangles":[{"vertices":[0,1,2],"material_index":7}]}]}""").AsGodotDictionary();
            using var textures=new Godot.Collections.Dictionary { ["background"]=texture };
            source["screen_drawings"]=Json.ParseString("""[{"id":"overlay","drawings":[{"texture":"background","offset":[3,4],"size":[8,6],"flip_x":true,"blend":"subtract"}]}]""").AsGodotArray();
            if(field.LoadField(source,textures)!=Error.Ok)throw new Exception("Cannot load the surface fixture.");
            var interactionField=new FieldScene();AddChild(interactionField);interactionField.SetProcess(false);interactionField.SetPhysicsProcess(false);
            using var interactionSource=Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"position":[0,0,0]},{"id":1,"model":-1,"position":[0,0,0.8]},{"id":2,"model":-1,"position":[0,0,-0.1]}],"walkmeshes":[]}""").AsGodotDictionary();
            if(interactionField.LoadField(interactionSource,new())!=Error.Ok)throw new Exception("Cannot load facing interaction fixture.");
            interactionField.PlayerId="0";interactionField.ControlEnabled=true;float? tolerance=1;string selected="";
            interactionField.InteractionTargets.Add("1",new(false,true,()=>true,()=>tolerance));interactionField.InteractionTargets.Add("2",new(false,true,()=>true,()=>tolerance));
            interactionField.InteractionRequested+=(id,_)=>selected=id;
            interactionField.ActorHeadings["0"]=0;interactionField.RequestInteraction();
            if(selected!="1")throw new Exception("A closer actor behind the player stole the facing interaction.");
            interactionField.ActorHeadings["0"]=Mathf.Pi;interactionField.RequestInteraction();
            if(selected!="2")throw new Exception("Turning did not select the actor now in front.");
            tolerance=null;interactionField.ActorHeadings["0"]=0;interactionField.RequestInteraction();
            if(selected!="2")throw new Exception("An authored unrestricted interaction retained a stale facing cone.");
            interactionField.Free();GD.Print("FIELD_INTERACTION_FACING_PASS closer_behind_rejected=1 facing_change=1 dynamic_tolerance=1");
            var confinement=new WalkSurface([new(0,0,0),new(10,0,0),new(0,0,10),new(10,0,10)], [new([0,1,2],[-1,1,-1],false,0,false,0,[]),new([1,3,2],[-1,-1,0],true,0,false,0,[])]);
            var clipped=confinement.Constrain(new(2,0,2),new(9,3,9),true);
            if(!clipped.Ok || clipped.Position.DistanceTo(new(5,3,5))>.0001f)throw new Exception("The camera region did not clip at its first polygon edge.");
            var limitsField=new FieldScene();AddChild(limitsField);limitsField.SetProcess(false);limitsField.SetPhysicsProcess(false);
            using var limitsSource=Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"position":[8,0,1]}],"walkmeshes":[]}""").AsGodotDictionary();
            if(limitsField.LoadField(limitsSource,new())!=Error.Ok)throw new Exception("Cannot load camera confinement fixture.");
            limitsField.EventControlledInput=true;limitsField.PlayerId="0";limitsField.FollowCamera("0");limitsField.SetCameraGeometry(10,60,0,30);limitsField.SetCameraLimits(Vector2.Zero,new(2,2),confinement,true);limitsField.AdvancePresentation();
            if(limitsField.CameraTarget.DistanceTo(new(8,.5f,1))>.0001f)throw new Exception("A camera search rectangle was treated as a hard limit.");
            limitsField.SetActorPosition("0",new(9,0,9));limitsField.AdvancePresentation();
            if(limitsField.CameraTarget.DistanceTo(new(5,.5f,5))>.0001f)throw new Exception("A followed camera escaped its authored polygon region.");
            limitsField.Free();GD.Print("FIELD_CAMERA_REGION_PASS seed_rectangle=1 polygon_boundary=1 actor_outside_rectangle=1 preserved_height=1");
            var focusField=new FieldScene();AddChild(focusField);focusField.SetProcess(false);focusField.SetPhysicsProcess(false);
            using var focusSource=Json.ParseString("""{"schema":1,"models":[{"blocks":[{"groups":[{"texture":"background","vertices":[0,0,0,1,0,0,0,1,0],"uv":[0,0,1,0,0,1],"colors":[1,1,1,1,1,1,1,1,1,1,1,1]},{"texture":"background","mipmaps":false,"vertices":[0,0,0,1,0,0,0,1,0],"uv":[0,0,1,0,0,1],"colors":[1,1,1,1,1,1,1,1,1,1,1,1]}]}]}],"objects":[{"id":0,"model":-1,"position":[8,0,1]}],"walkmeshes":[]}""").AsGodotDictionary();
            if(focusField.LoadField(focusSource,textures)!=Error.Ok)throw new Exception("Cannot load camera focus fixture.");
            focusField.EventControlledInput=true;focusField.PlayerId="0";focusField.FollowCamera("0");focusField.SetCameraGeometry(10,60,0,30);focusField.AdvancePresentation();
            if(focusField.CameraTarget.DistanceTo(new(8,.5f,1))>.0001f || focusField.CameraEye.DistanceTo(new Vector3(8,0,1)+focusField.CameraOffset)>.0001f)throw new Exception("The default follow aim changed.");
            focusField.CameraFocusHeight=1.4f;focusField.AdvancePresentation();
            if(focusField.CameraTarget.DistanceTo(new(8,1.4f,1))>.0001f || (focusField.CameraEye-focusField.CameraTarget).DistanceTo(focusField.CameraOffset)>.0001f)throw new Exception("A focus height did not lift the watched point and the eye together.");
            focusField.CameraFocusHeight=null;focusField.AdvancePresentation();
            if(focusField.CameraTarget.DistanceTo(new(8,.5f,1))>.0001f)throw new Exception("Clearing the focus height did not restore the default aim.");
            if(focusField.SetDepthOfField(20,5,0,0,.1f)!=Error.Ok || focusField.Camera.Attributes is not CameraAttributesPractical focus || !focus.DofBlurFarEnabled || focus.DofBlurNearEnabled || focus.DofBlurFarDistance!=20 || focus.DofBlurFarTransition!=5 || focus.DofBlurAmount!=.1f)throw new Exception("Depth of field was not given to the camera.");
            if(focusField.SetDepthOfField(-1,0,0,0,0)!=Error.Ok || focusField.Camera.Attributes!=null || focusField.SetDepthOfField(20,-1,0,0,.1f)!=Error.InvalidParameter)throw new Exception("Depth of field was not removed, or a negative transition was taken.");
            var mipmapped=(StandardMaterial3D)focusField.ModelMeshes[0].SurfaceGetMaterial(0);var levelOnly=(StandardMaterial3D)focusField.ModelMeshes[0].SurfaceGetMaterial(1);
            focusField.TextureFilter=BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic;
            if(mipmapped.TextureFilter!=BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic || levelOnly.TextureFilter!=BaseMaterial3D.TextureFilterEnum.Nearest)throw new Exception("A level-only surface was drawn through mipmaps.");
            focusField.TextureFilter=BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
            if(mipmapped.TextureFilter!=BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic || levelOnly.TextureFilter!=BaseMaterial3D.TextureFilterEnum.Linear)throw new Exception("A level-only surface lost the scene's smoothing.");
            if(focusField.OpenDialogue("talk",new DialogueMessage(" "),DialogueStyle.Default)!=Error.Ok)throw new Exception("Cannot open the fill fixture's dialogue.");
            var talk=focusField.Dialogues["talk"];var box=new Rect2(new(16,150),new(288,60));
            focusField.SetDialogueView("talk",new DialogueView("A",box,Colors.White,Fill:new Color(.13f,.21f,.34f,.8f)));
            if(talk.Panel.GetThemeStylebox("panel") is not StyleBoxFlat filled || filled.BgColor!=new Color(.13f,.21f,.34f,.8f) || filled.BorderWidthTop!=0)throw new Exception("A dialogue fill was not drawn unedged in its colour.");
            focusField.SetDialogueView("talk",new DialogueView("A",box,Colors.White,Fill:Colors.Black,Edge:Colors.White));
            if(talk.Panel.GetThemeStylebox("panel") is not StyleBoxFlat edged || edged.BorderColor!=Colors.White || edged.BorderWidthTop!=1)throw new Exception("A dialogue edge was not drawn.");
            focusField.SetDialogueView("talk",new DialogueView("A",box,Colors.White));
            if(talk.Panel.GetThemeStylebox("panel") is not StyleBoxFlat sharedFrame || sharedFrame==edged || talk.Frame!=null)throw new Exception("A view without a fill kept the previous fill.");
            focusField.Free();GD.Print("FIELD_FOCUS_DEPTH_FILL_PASS default_aim=1 focus_height=1 focus_reset=1 depth_of_field=1 depth_of_field_off=1 level_only_filter=1 dialogue_fill=1 dialogue_edge=1 dialogue_default=1");
            var trailField=new FieldScene();AddChild(trailField);trailField.SetProcess(false);trailField.SetPhysicsProcess(false);
            using var trailSource=Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"position":[0,0,0]},{"id":1,"model":-1,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary();
            if(trailField.LoadField(trailSource,new())!=Error.Ok)throw new Exception("Cannot load movement-trail fixture.");
            trailField.PlayerId="0";trailField.SetControlEnabled(true);trailField.PrepareActorMovement("1");trailField.ActorPhysics["1"].FollowPlayer=true;trailField.AdvancePresentation();
            for(int step=1;step<=12;step++){trailField.SetActorPosition("0",new(step,0,0));trailField.AdvancePresentation();}
            if(trailField.Actors["1"].Position!=new Vector3(2,0,0))throw new Exception("The follower lost its movement spacing.");
            for(int tick=0;tick<3;tick++)trailField.AdvancePresentation();
            if(trailField.Actors["1"].Position!=new Vector3(2,0,0))throw new Exception("An idle leader consumed the follower's spacing.");
            for(int step=1;step<=24;step++){trailField.SetActorPosition("0",new(12,0,step));trailField.AdvancePresentation();}
            if(trailField.Actors["1"].Position!=new Vector3(12,0,14))throw new Exception("A follower cut a corner or lost its wrapped trail.");
            trailField.SetControlEnabled(false);trailField.SetPartyFollowMode(true);trailField.SetActorPosition("0",new(15,2,25));trailField.AdvancePresentation();
            if(trailField.Actors["1"].Position!=new Vector3(15,2,25))throw new Exception("Immediate followers did not track their scripted leader.");
            trailField.SetPartyFollowMode(false);trailField.AdvancePresentation();trailField.SetControlEnabled(true);
            for(int step=1;step<=12;step++){trailField.SetActorPosition("0",new(15+step,2,25));trailField.AdvancePresentation();}
            if(trailField.Actors["1"].Position!=new Vector3(17,2,25))throw new Exception("Returning from immediate follow retained the old trail or lost normal spacing.");
            GD.Print("FIELD_SCRIPTED_FOLLOWER_PASS immediate_scripted_position=1 reset_spacing=1");
            trailField.ActorPhysics["1"].FollowPlayer=false;trailField.SetActorPosition("1",new(99,0,99));trailField.AdvancePresentation();
            if(trailField.Actors["1"].Position!=new Vector3(99,0,99))throw new Exception("A disabled trail overrode authored actor placement.");
            trailField.Free();GD.Print("FIELD_FOLLOWER_TRAIL_PASS movement_spacing=1 idle_spacing=1 corner=1 wrapped_trail=1 authored_placement=1");
            var overlay=field.ScreenQuads["overlay"];
            if(overlay.Active || overlay.Drawings.Count!=1 || overlay.Drawings[0].Texture!=texture || !overlay.Drawings[0].FlipH || overlay.Drawings[0].Position!=new Vector2(3,4) || overlay.Drawings[0].Size!=new Vector2(8,6) || (overlay.Drawings[0].Material as CanvasItemMaterial)?.BlendMode!=CanvasItemMaterial.BlendModeEnum.Sub)throw new Exception("An imported overlay changed its tiles, blend or initial visibility.");
            if(field.ShowScreenQuads("overlay")!=Error.Ok || !overlay.Active)throw new Exception("The prepared overlay did not become visible.");
            field.HideScreenQuads("overlay");if(overlay.Active || overlay.Control.Visible)throw new Exception("The prepared overlay did not hide.");
            field.PrepareEnvironment();
            var coloredScene=new FieldScene();var nextScene=new FieldScene();
            if(coloredScene.SetScreenBackground(Colors.Magenta)!=Error.Ok || coloredScene.FieldEnvironment?.Environment.BackgroundMode!=Godot.Environment.BGMode.Color || coloredScene.FieldEnvironment.Environment.BackgroundColor!=Colors.Magenta)throw new Exception("The screen background did not use its owning scene environment.");
            nextScene.PrepareEnvironment();var defaultBackground=ProjectSettings.GetSetting("rendering/environment/defaults/default_clear_color",Colors.Black).AsColor();
            if(nextScene.FieldEnvironment!.Environment.BackgroundColor!=defaultBackground || field.FieldEnvironment!.Environment.BackgroundColor!=defaultBackground)throw new Exception("A scene inherited another scene's screen background.");
            if(coloredScene.SetScreenBackground(new(float.NaN,0,0))!=Error.InvalidParameter || coloredScene.FieldEnvironment.Environment.BackgroundColor!=Colors.Magenta)throw new Exception("An invalid screen background mutated the scene environment.");
            coloredScene.Free();nextScene.Free();GD.Print("FIELD_BACKGROUND_OWNERSHIP_PASS independent_scenes=1 project_default=1 invalid_preserves_color=1");

            foreach(var sample in new[]{(2f,2f),(2.2499f,2f),(2.25f,512f/257),(34f,4f/3),(66f,1f),(100f,1f)})
            {
                field.CameraTarget=Vector3.Zero;field.CameraEye=new(0,0,sample.Item1);field.Camera.Position=field.CameraEye;field.Camera.LookAt(field.CameraTarget);field.AdvancePresentation();
                var pixels=field.BackgroundLayers[1].Material.GetShaderParameter("pixel_size").AsVector2();
                if(pixels.DistanceTo(new(sample.Item2,sample.Item2))>.00001f)throw new Exception("Panorama distance scaling lost its quantized camera range or clamped extent.");
            }
            GD.Print("FIELD_PANORAMA_DISTANCE_PASS quantized_distance=1 retained_aspect=1 lower_limit=1 upper_limit=1");
            if(field.SetDepthFog(Colors.Gray,10,20,100/64f)!=Error.Ok)throw new Exception("Cannot prepare retained depth fog.");
            if(field.SetDepthFog(Colors.Gray,10,20,100/64f,affectBackground:false)!=Error.Ok || field.FieldEnvironment!.Environment.FogSkyAffect!=0)throw new Exception("Geometry-only depth fog tinted the background.");
            if(field.SetDepthFog(Colors.Gray,10,20,100/64f)!=Error.Ok || field.FieldEnvironment.Environment.FogSkyAffect!=1)throw new Exception("Background fog could not be restored.");
            GD.Print("FIELD_DEPTH_FOG_BACKGROUND_PASS geometry_only=1 background_enabled=1");
            foreach(var range in new[]{new Vector2(10,10),new Vector2(20,-500),new Vector2(10,11.5f)})
                if(field.SetDepthFog(Colors.Red,range.X,range.Y,100/64f)!=Error.Ok || field.FieldEnvironment!.Environment.FogDepthBegin!=10 || field.FieldEnvironment.Environment.FogDepthEnd!=20 || field.FieldEnvironment.Environment.FogLightColor!=Colors.Red)throw new Exception("A short native fog span changed its retained range or lost its new color.");
            if(field.SetDepthFog(Colors.Blue,10,11.5625f,100/64f)!=Error.Ok || field.FieldEnvironment!.Environment.FogDepthEnd!=11.5625f)throw new Exception("The native fog minimum span became exclusive.");
            var uvField=new FieldScene();AddChild(uvField);uvField.SetPhysicsProcess(false);
            using var uvSource=Json.ParseString("""{"schema":1,"models":[{"blocks":[{"groups":[{"texture":"background","vertices":[0,0,0,1,0,0,0,1,0],"normals":[0,0,1,0,0,1,0,0,1],"uv":[0.25,0.25,0.375,0.25,0.25,0.375],"colors":[1,1,1,1,1,1,1,1,1,1,1,1]}]}]}],"objects":[{"id":0,"model":0,"position":[0,0,0],"texture_uv_period":[1,1]}],"walkmeshes":[]}""").AsGodotDictionary();
            if(uvField.LoadField(uvSource,textures)!=Error.Ok || uvField.PrepareModelStyle("0",out var uvModel)!=Error.Ok)throw new Exception("Cannot prepare source texture coordinates.");
            if(uvModel!.TranslateTextureCoordinates(new(-.25f,0))!=Error.Ok || uvModel.AppearanceMaterials[0].Uv1Offset!=new Vector3(-.25f,0,0) || ((StandardMaterial3D)uvField.ModelMeshes[0].SurfaceGetMaterial(0)).Uv1Offset!=Vector3.Zero)throw new Exception("Texture translation changed another instance or lost signed coordinates.");
            uvModel.TranslateTextureCoordinates(Vector2.Right);long uvBefore=GC.GetAllocatedBytesForCurrentThread();
            for(int tick=0;tick<60;tick++)if(uvModel.TranslateTextureCoordinates(Vector2.Right)!=Error.Ok)throw new Exception("Whole-page texture translation failed.");
            if(GC.GetAllocatedBytesForCurrentThread()!=uvBefore || uvModel.TextureOffset!=new Vector2(.75f,0))throw new Exception("Texture translation allocated or lost its retained phase.");
            // A seam through the primitive: each vertex wraps into the page on its own (the console's u/v bytes), in this view's mesh only.
            if(uvModel.TranslateTextureCoordinates(new(-.0625f,0))!=Error.Ok || uvModel.TextureOffset!=new Vector2(.6875f,0) || uvModel.AppearanceMaterials[0].Uv1Offset!=Vector3.Zero)throw new Exception("A texture seam through a primitive was not wrapped per vertex.");
            var wrapped=uvModel.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].AsVector2Array();var shared=uvField.ModelMeshes[0].SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            if(wrapped.Length!=3 || wrapped[0]!=new Vector2(.9375f,.25f) || wrapped[1]!=new Vector2(.0625f,.25f) || wrapped[2]!=new Vector2(.9375f,.375f) || shared[1]!=new Vector2(.375f,.25f))throw new Exception("Per-vertex texture wrapping wrote the wrong coordinates or changed the shared model.");
            if(uvModel.TranslateTextureCoordinates(new(.0625f,0))!=Error.Ok || uvModel.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].AsVector2Array()[1]!=new Vector2(.125f,.25f) || uvModel.AppearanceMaterials[0].Uv1Offset!=Vector3.Zero)throw new Exception("A rewritten surface lost its per-vertex phase.");
            GD.Print("FIELD_TEXTURE_VERTEX_WRAP_PASS seam=1 shared_unchanged=1 phase=1");
            using var loopCharacter=Json.ParseString("""{"schema":1,"animation_hz":30,"frames":{"1":{"offset":[0,0],"size":[4,4]}},"animations":{"idle.4":[{"frame":1,"ticks":1},{"frame":1,"ticks":1},{"frame":1,"ticks":1}]},"loops":{"idle.4":true},"loop_starts":{"idle.4":1},"events":{"idle.4":[{"tick":0,"name":"intro"},{"tick":1,"name":"repeat"},{"tick":3,"name":"end"}]}}""").AsGodotDictionary();
            using var loopPictures=new Godot.Collections.Dictionary{["1"]=texture};int introductions=0,repeats=0,ends=0;
            uvField.AnimationMarker+=(actor,marker)=>{if(marker=="intro")introductions++;else if(marker=="repeat")repeats++;else if(marker=="end")ends++;};
            if(uvField.SetSpriteClip("0",1,-1)!=Error.Ok || uvField.SetCharacter("0",loopCharacter,loopPictures)!=Error.Ok)throw new Exception("Cannot retain a clip before its character bank exists.");
            for(int tick=0;tick<7;tick++)if(uvField.AdvanceCharacterAnimation("0",1d/30)!=Error.Ok)throw new Exception("Cannot advance the authored repeated drawing.");
            var loopSprite=uvField.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
            if(introductions!=1 || repeats!=4 || ends!=3 || loopSprite.Frame!=1)throw new Exception($"A repeated drawing replayed its introduction: {introductions}/{repeats}/{ends}/{loopSprite.Frame}.");
            if(uvField.SpriteStates["0"].LastMarker!="repeat")throw new Exception("The animation did not retain its last emitted marker.");
            if(uvField.SetActorAnimation("0","idle")!=Error.Ok || uvField.SpriteStates["0"].LastMarker!="intro")throw new Exception("Restarting an animation retained an earlier marker.");
            int restarted=introductions;uvField.AdvanceCharacterAnimation("0",0);
            if(introductions!=restarted)throw new Exception("Reading an animation frame emitted its marker twice.");
            foreach(string blend in new[]{"mix","add","subtract"})
            {
                if(uvField.ApplySpriteStyle("0",new(){Blend=blend})!=Error.Ok || loopSprite.MaterialOverride is not ShaderMaterial clipMaterial || clipMaterial.GetShaderParameter("clip_side").AsInt32()!=1 || clipMaterial.GetShaderParameter("clip_height").AsSingle()!=-1 || clipMaterial.GetShaderParameter("clip_frame").AsVector2()!=new Vector2(-2,4))throw new Exception("A drawing lost its preselected clip when its blend changed.");
            }
            GD.Print("FIELD_CHARACTER_LOOP_PASS intro_once=1 repeated_markers=1 retained_phase=1 clip_before_bank=1 clip_blend_preserved=1");
            foreach(bool scaleFirst in new[]{false,true})
            {
                var modelAngles=new Vector3(.2f,.6f,-.3f);var drawingScale=new Vector3(2,3,4);
                if(uvField.ApplyModelStyle(uvModel,new(){Scale=1,ScaleXDelta=1,ScaleYDelta=2,ScaleZDelta=3,AngleX=modelAngles.X,AngleY=modelAngles.Y,Angle=modelAngles.Z,ScaleBeforeRotation=scaleFirst})!=Error.Ok)throw new Exception("Cannot select model matrix order.");
                var expectedBasis=Basis.FromEuler(modelAngles,EulerOrder.Xyz);expectedBasis=scaleFirst?expectedBasis.ScaledLocal(drawingScale):expectedBasis.Scaled(drawingScale);
                if(!uvModel.Basis.IsEqualApprox(expectedBasis) || uvModel.DrawingScale!=drawingScale)throw new Exception("A model lost nonuniform source scale or matrix order.");
                uvField.ApplyModelStyle(uvModel,new(){AngleDelta=.1f});modelAngles.Z+=.1f;
                expectedBasis=Basis.FromEuler(modelAngles,EulerOrder.Xyz);expectedBasis=scaleFirst?expectedBasis.ScaledLocal(drawingScale):expectedBasis.Scaled(drawingScale);
                if(!uvModel.Basis.IsEqualApprox(expectedBasis) || uvModel.DrawingScale!=drawingScale)throw new Exception("A model derived its next drawing scale from a composed matrix.");
            }
            GD.Print("FIELD_MODEL_MATRIX_PASS rotation_then_scale=1 scale_then_rotation=1 retained_source_axes=1");
            uvField.Free();GD.Print("FIELD_MODEL_UV_PASS signed_offsets=1 vertex_wrap=1 independent_material=1 zero_tick_allocations=1 unsupported_seam_atomic=1");
            var particleField=new FieldScene();AddChild(particleField);particleField.SetProcess(false);particleField.SetPhysicsProcess(false);
            using var particleDocument=Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"position":[3,5,7]}],"walkmeshes":[]}""").AsGodotDictionary();
            if(particleField.LoadField(particleDocument,new())!=Error.Ok)throw new Exception("Cannot load the particle drawing fixture.");
            particleField.ParticleShapes.Add("dust",new(texture,Vector2.One,Vector2.Zero,false));
            if(particleField.PrepareParticles([1,0,0,0,0,0,0,0],1)!=Error.Ok || particleField.SetActorScale("0",2)!=Error.Ok)throw new Exception("Cannot prepare the sprite particle bank.");
            particleField.SetCameraScriptMode(true);particleField.SnapCamera(CameraPart.Eye,new(0,10,10));particleField.SnapCamera(CameraPart.Target,Vector3.Zero);particleField.AdvancePresentation();
            if(particleField.ResetParticles("0",ParticleSpace.Sprite)!=Error.Ok || particleField.SelectParticleBank(0,1,0,1)!=Error.Ok)throw new Exception("Cannot select sprite particle space.");
            var particleBank=particleField.CurrentParticleBank;particleBank.StartDelay=0;particleBank.EndDelay=5;particleBank.Start=new(1,2,3);particleBank.End=particleBank.Start;particleBank.Size=new(2,3);particleBank.Shape="dust";particleBank.ViewOffsets[4]=new(2,-1);
            var expectedSpawn=new Vector3(3,5,7)+(new Vector3(3,0,2)+particleField.Camera.GlobalBasis.Y*2)*2;
            if(particleField.StartParticles("0")!=Error.Ok)throw new Exception("Cannot start the prepared sprite dust.");
            particleField.AdvancePresentation();Sprite3D? dust=null;
            foreach(var child in particleField.GetChildren())if(child is Node3D group)foreach(var particleChild in group.GetChildren())if(particleChild is Sprite3D candidate && candidate.Visible)dust=candidate;
            if(dust==null)throw new Exception("The prepared sprite particle did not emit.");
            if(dust.Position.DistanceTo(expectedSpawn)>.0001f || dust.Scale.DistanceTo(new(8,12,1))>.0001f)throw new Exception($"Sprite particles lost camera-relative height, view offsets or source scale: {dust.Position}/{expectedSpawn}, {dust.Scale}.");
            particleField.SelectParticleBank(0,1,0,1);
            foreach(var offset in particleBank.ViewOffsets)if(offset!=Vector2.Zero)throw new Exception("Selecting a particle bank retained earlier view offsets.");
            particleField.Free();GD.Print("FIELD_SPRITE_PARTICLES_PASS camera_relative_height=1 live_source_scale=1 view_offsets=1 bank_reset=1");
            if(DisplayServer.GetName()!="headless")
            {
                var clipViewport=new SubViewport{Size=new(64,64),OwnWorld3D=true,TransparentBg=true,RenderTargetUpdateMode=SubViewport.UpdateMode.Always};AddChild(clipViewport);
                var clipField=new FieldScene();clipViewport.AddChild(clipField);clipField.SetPhysicsProcess(false);
                using var clipDocument=Json.ParseString("""{"schema":1,"models":[],"objects":[{"id":0,"model":-1,"sprite":true,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary();
                using var clipCharacter=Json.ParseString("""{"schema":1,"pixel_size":0.5,"frames":{"1":{"offset":[0,0],"size":[4,4]}},"animations":{"idle.4":[{"frame":1,"ticks":1}],"flip.4":[{"frame":1,"ticks":1,"flip_y":true}]},"loops":{"idle.4":true,"flip.4":true}}""").AsGodotDictionary();
                using var clipImage=Image.CreateEmpty(4,4,false,Image.Format.Rgba8);clipImage.Fill(Colors.White);using var clipTexture=ImageTexture.CreateFromImage(clipImage);using var clipPictures=new Godot.Collections.Dictionary{["1"]=clipTexture};
                if(clipField.LoadField(clipDocument,new())!=Error.Ok || clipField.SetCharacter("0",clipCharacter,clipPictures)!=Error.Ok)throw new Exception("Cannot prepare the isolated sprite cut drawing.");
                clipField.Camera.Projection=Camera3D.ProjectionType.Orthogonal;clipField.Camera.Size=4;clipField.Camera.Position=new(0,0,10);clipField.Camera.LookAt(Vector3.Zero);clipField.Camera.Current=true;
                foreach(bool flipped in new[]{false,true})foreach(int side in new[]{0,1,2})
                {
                    if(clipField.SetActorAnimation("0",flipped?"flip":"idle")!=Error.Ok || clipField.SetSpriteClip("0",side,0)!=Error.Ok)throw new Exception("Cannot select the horizontal drawing cut.");
                    await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                    using var drawing=clipViewport.GetTexture().GetImage();float upper=drawing.GetPixel(32,24).A,lower=drawing.GetPixel(32,40).A;
                    if((upper>.5f)!=(side!=2) || (lower>.5f)!=(side!=1))throw new Exception($"The sprite cut lost pixels or reversed with its drawing: flipped={flipped}, side={side}, upper={upper}, lower={lower}.");
                }
                clipViewport.Free();GD.Print("FIELD_SPRITE_CLIP_PASS actual_pixels=12 vertical_flip=1 retained_origin=1");
                await SpriteLayerContracts.Run(this);
                var strips=new FieldScene();AddChild(strips);strips.SetProcess(false);strips.SetPhysicsProcess(false);
                using var stripImage=Image.CreateEmpty(4,4,false,Image.Format.Rgba8);using var canvas=Image.CreateEmpty(6,6,false,Image.Format.Rgba8);canvas.Fill(Colors.White);
                for(int y=0;y<4;y++)for(int x=0;x<4;x++)stripImage.SetPixel(x,y,new((x+1)/8f,(y+1)/8f,0,1));
                stripImage.GenerateMipmaps();canvas.GenerateMipmaps();
                using var stripTexture=ImageTexture.CreateFromImage(stripImage);using var targetTexture=ImageTexture.CreateFromImage(canvas);
                using var stripDocument=Json.ParseString("""{"schema":1,"models":[{"blocks":[{"groups":[{"texture":"target","vertices":[[0,0,0],[1,0,0],[0,0,1]],"uv":[[0,0],[1,0],[0,1]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}],"objects":[],"walkmeshes":[],"texture_strips":{"0":{"width_words":4,"strips":2,"shift":4,"velocity":16,"drawings":[{"texture":"target","source":"source","spans":[[0,0,1,1,0,0,1,true],[0,1,1,4,0,0,1,false],[0,5,1,1,3,0,1,true],[1,1,3,4,0,2,1,false]]}]}}}""").AsGodotDictionary();
                using var stripTextures=new Godot.Collections.Dictionary { ["target"]=targetTexture,["source"]=stripTexture };
                if(strips.LoadField(stripDocument,stripTextures)!=Error.Ok)throw new Exception("Cannot load typed texture strip drawings.");
                foreach(int speed in new[]{-128,-26,-1,0,16,127})
                {
                    if(strips.StartTextureStripAnimation("0")!=Error.Ok || strips.SetTextureStripVelocity("0",0,speed)!=Error.Ok || strips.SetTextureStripVelocity("0",1,speed==-128?127:-speed)!=Error.Ok)throw new Exception("Texture strip velocity validation failed.");
                    short phase=0,other=0;
                    for(int tick=0;tick<600;tick++){strips.AdvancePresentation();phase=unchecked((short)(phase+speed));other=unchecked((short)(other+(speed==-128?127:-speed)));}
                    using var result=strips.Materials[0].AlbedoTexture.GetImage();int offset=(ushort)(phase>>4)%4,second=(ushort)(other>>4)%4;
                    for(int x=0;x<4;x++)if(result.GetPixel(x+1,1)!=stripImage.GetPixel((x+offset)%4,0) || result.GetPixel(x+1,3)!=stripImage.GetPixel((x+second)%4,2))throw new Exception("Signed texture strip accumulation changed source pixels.");
                    if(result.GetPixel(0,1)!=stripImage.GetPixel(offset,0) || result.GetPixel(5,1)!=stripImage.GetPixel((3+offset)%4,0) || result.GetPixel(0,0)!=Colors.White)throw new Exception("Texture strip atlas padding or untouched pixels changed.");
                }
                if(strips.SetTextureStripVelocity("0",0,128)!=Error.InvalidParameter || strips.SetTextureStripVelocity("0",2,1)!=Error.InvalidParameter || strips.StartTextureStripAnimation("missing")!=Error.FileMissingDependencies)throw new Exception("Invalid texture strip selectors were accepted.");
                GD.Print("FIELD_TEXTURE_STRIPS_PASS signed_velocity=6 accumulator_wrap=1 independent_strips=1 atlas_padding=1 untouched_pixels=1 actual_texture=1");strips.Free();
            }
            var rotated=field.Actors["3"];rotated.Rotation=new(.2f,.3f,.4f);
            if(field.RotateActor("3",Vector3.Axis.Y,.7f,relative:false)!=Error.Ok || rotated.Rotation.DistanceTo(new(.2f,.7f,.4f))>.001f || field.RotateActor("3",Vector3.Axis.Y,.1f)!=Error.Ok || rotated.Rotation.DistanceTo(new(.2f,.8f,.4f))>.001f)throw new Exception("Absolute and relative actor rotations lost another axis.");
            var retainedRotation=rotated.Rotation;
            if(field.RotateActor("3",Vector3.Axis.X,float.NaN,relative:false)!=Error.InvalidParameter || rotated.Rotation!=retainedRotation)throw new Exception("An invalid absolute rotation changed the actor.");
            rotated.Rotation=Vector3.Zero;
            if(field.ParentActor("3","2")!=Error.Ok || rotated.Position!=new Vector3(5,0,2))throw new Exception("Parenting changed the actor's source coordinates.");
            field.Actors["2"].Rotation=new(0,Mathf.Pi/2,0);
            if(rotated.GlobalPosition.DistanceTo(new(2,0,-2))>.001f || field.ParentActor("2","3")!=Error.CyclicLink)throw new Exception("Actor parenting lost rotation composition or admitted a cycle.");
            if(field.ParentActor("3","")!=Error.Ok || rotated.Position!=new Vector3(5,0,2))throw new Exception("Detaching a local transform changed its source coordinates.");
            field.Actors["2"].Rotation=Vector3.Zero;
            if(field.AttachPlayer("3",field.WalkmeshLayers[0],0,requireSurface:false)!=Error.Ok || field.SetActorWalkmesh("3",1)!=Error.InvalidData || field.SetActorWalkmesh("3",1,requireSurface:false)!=Error.Ok || field.PlayerTriangle!=-1 || field.WalkLayer!=field.WalkmeshLayers[1] || rotated.Position!=new Vector3(5,0,2))throw new Exception("An authored layer change could not precede player placement.");
            if(field.SetActorPosition("3",new(.25f,0,.25f))!=Error.Ok || field.GroundActor("3")!=Error.Ok || rotated.Position.Y!=1)throw new Exception("The later authored placement used the previous walkmesh.");
            field.SetActorPosition("3",new(5,0,2));field.SetActorWalkmesh("3",0,requireSurface:false);field.PlayerId="";
            var gradient=field.BackgroundLayers[0];var panorama=field.BackgroundLayers[1];
            if(field.SetBackgroundAnchor(80,32)!=Error.Ok || field.SetBackgroundColors(gradient,Colors.Blue,Colors.Blue,Colors.Orange)!=Error.Ok || field.ActivePanorama!=null || !gradient.View!.Visible || gradient.Distance!=80 || gradient.Height!=32)throw new Exception("A standalone gradient lost its authored anchor or required a panorama.");
            if(field.SetBackgroundPanorama(panorama,2)!=Error.Ok || field.SetBackgroundAnchor(-40,12)!=Error.Ok || field.SetBackgroundColors(gradient,Colors.Blue,Colors.Blue,Colors.Orange)!=Error.Ok || panorama.Distance!=40 || panorama.Turns!=-2 || gradient.Distance!=40 || gradient.Height!=12 || !panorama.View!.Visible)throw new Exception("Combined panorama/gradient geometry changed.");
            field.CameraTarget=Vector3.Zero;field.CameraEye=new(0,10,20);field.Camera.Position=field.CameraEye;field.Camera.LookAt(field.CameraTarget);
            foreach(float scale in new[]{0f,40f/256})
            {
                if(field.SetBackgroundColors(gradient,Colors.Blue,Colors.Blue,Colors.Orange,scale)!=Error.Ok)throw new Exception("Cannot bind projected gradient anchors.");
                field.AdvancePresentation();var forward=(field.CameraTarget-field.CameraEye);forward.Y=0;forward=forward.Normalized();
                var upper=field.CameraTarget+forward*gradient.Distance;upper.Y=gradient.Height;
                var lower=field.CameraTarget+forward*(gradient.Distance*scale);lower.Y=gradient.Height*scale;
                float expected=Math.Clamp((field.Camera.UnprojectPosition(lower).Y-field.Camera.UnprojectPosition(upper).Y)*224/GetViewport().GetVisibleRect().Size.Y,.0001f,240);
                if(Math.Abs(gradient.Material.GetShaderParameter("band_width").AsSingle()-expected)>.001f || gradient.Material.GetShaderParameter("upper_band_width").AsSingle()!=0)throw new Exception("The gradient lost its independently projected lower anchor.");
            }
            if(field.SetBackgroundColors(gradient,Colors.Blue,Colors.Blue,Colors.Orange,float.NaN)!=Error.InvalidParameter || gradient.LowerAnchorScale!=40f/256)throw new Exception("An invalid gradient scale changed its presentation.");
            if(field.SetBackgroundColors(gradient,Colors.Blue,Colors.Blue,Colors.Orange)!=Error.Ok || gradient.LowerAnchorScale!=null || gradient.Material.GetShaderParameter("band_width").AsSingle()!=64)throw new Exception("The authored gradient band was not restored.");
            if(field.SetSurfaceMaterial(7,blockedClasses:4,jumpBlockedClasses:2)!=Error.Ok)throw new Exception("Cannot change a shared surface material.");
            foreach(var layer in field.WalkmeshLayers)
            {
                if(layer.Triangles[0].BlockedClasses!=4 || layer.Triangles[0].JumpBlockedClasses!=2)throw new Exception("A material edit missed a layer.");
                if(layer.Project(new(.25f,0,.25f),movement:new(Class:4)).Ok)throw new Exception("Changed material still allows the blocked movement class.");
            }
            if(field.WalkmeshLayers[0].Triangles[1].BlockedClasses!=0)throw new Exception("Material editing changed an unrelated surface.");
            if(field.SetSurfaceMaterial(7,blockedClasses:0)!=Error.Ok || !field.WalkmeshLayers[0].Project(new(.25f,0,.25f),movement:new(Class:4)).Ok)throw new Exception("Reopening the surface did not restore traversal.");
            using var character=Json.ParseString("""{"schema":1,"pixel_size":0.5,"frames":{"1":{"offset":[0,0],"anchors":[[0.25,-0.5],[-0.25,0.25]],"anchor_quantum":0.015625}},"animations":{"idle.4":[{"frame":1,"ticks":1}],"pose.4":[{"frame":1,"ticks":2}]},"loops":{"idle.4":true,"pose.4":true}}""").AsGodotDictionary();
            using var pictures=new Godot.Collections.Dictionary { ["1"]=texture };
            if(field.SetCharacter("1",character,pictures)!=Error.Ok || field.ApplySpriteStyle("1",new(){Color=new(.2,.4,.6,.5),TintBypass=true})!=Error.Ok)throw new Exception("Cannot prepare untinted sprite drawing.");
            var sprite=field.Actors["1"].GetNode<AnimatedSprite3D>("Sprite");
            foreach(float nearClip in new[]{0f,.01f})
            {
                field.SpriteNearClip=nearClip;
                if(field.SetCharacterVisibility("1",false)!=Error.Ok)throw new Exception("Cannot hide one character drawing.");
                field.CommitPresentationFrame();
                if(sprite.Visible)throw new Exception("Frame commit restored a hidden on-foot drawing.");
            }
            field.SpriteNearClip=0;
            if(field.SetCharacterVisibility("1",true)!=Error.Ok)throw new Exception("Cannot restore the character drawing.");
            field.CommitPresentationFrame();if(!sprite.Visible)throw new Exception("A restored character drawing remained hidden.");
            field.SetCharacterVisibility("1",false);
            if(field.SetCharacter("1",character,pictures)!=Error.Ok)throw new Exception("Cannot replace the hidden drawing bank.");
            field.CommitPresentationFrame();if(!sprite.Visible)throw new Exception("A replacement drawing retained the old visibility policy.");
            if(!((ShaderMaterial)sprite.MaterialOverride).GetShaderParameter("tint_bypass").AsBool())throw new Exception("Texture tint bypass was not enabled.");
            if(field.ApplySpriteStyle("1",new(){Blend="add",Red=.7})!=Error.Ok || !((ShaderMaterial)sprite.MaterialOverride).GetShaderParameter("tint_bypass").AsBool())throw new Exception("Changing blend lost the tint bypass.");
            if(field.ApplySpriteStyle("1",new(){TintBypass=false})!=Error.Ok)throw new Exception("Cannot restore texture modulation.");
            var restored=((ShaderMaterial)sprite.MaterialOverride).GetShaderParameter("tint").AsColor();
            if(Math.Abs(restored.R-.7)>.001 || Math.Abs(restored.G-.4)>.001 || Math.Abs(restored.A-.5)>.001)throw new Exception("Tint bypass destroyed the stored colour or opacity.");
            if(field.SetCharacter("2",character,pictures)!=Error.Ok || field.PrepareActorPresentation("2")!=Error.Ok || field.SetSpriteVisualScale("1",2)!=Error.Ok)throw new Exception("Cannot bind drawing anchors.");
            if(field.AttachActor("2","1",axes:PositionAxes.X|PositionAxes.Y,targetDrawingAnchor:0,subjectDrawingAnchor:1)!=Error.Ok)throw new Exception("Cannot join the live drawing anchors.");
            if(field.Actors["2"].Position.DistanceTo(new(1,-1.25f,3))>.001f)throw new Exception("Anchor joining missed the selected drawing points or changed Z.");
            if(field.SetSpriteVisualScale("1",1)!=Error.Ok || field.ApplySpriteStyle("1",new(){TransformMirror=true})!=Error.Ok)throw new Exception("Cannot update drawing appearance.");
            field.AdvancePresentation();
            if(field.Actors["2"].Position.DistanceTo(new(.25f,-.75f,3))>.001f)throw new Exception("The attachment did not follow live mirrored/scaled drawing anchors.");
            if(field.ApplySpriteStyle("1",new(){PivotFromDrawingAnchor=0})!=Error.Ok)throw new Exception("Cannot capture the visible drawing pivot.");
            var pivot=((ShaderMaterial)sprite.MaterialOverride).GetShaderParameter("pivot").AsVector2();
            if(pivot.DistanceTo(new(-.25f,-.5f))>.001f)throw new Exception("Pivot capture missed the mirrored drawing anchor.");
            if(field.ApplySpriteStyle("1",new(){Blend="subtract"})!=Error.Ok || ((ShaderMaterial)sprite.MaterialOverride).GetShaderParameter("pivot").AsVector2()!=pivot)throw new Exception("Changing blend lost the captured pivot.");
            if(field.ApplySpriteStyle("1",new(){Pivot=Vector2.Zero})!=Error.Ok || ((ShaderMaterial)sprite.MaterialOverride).GetShaderParameter("pivot").AsVector2()!=Vector2.Zero)throw new Exception("Cannot reset the drawing pivot.");
            string beforeDefault=field.SpriteStates["1"].Clip;
            if(field.SetActorAnimation("1","pose",defaultForIdle:true)!=Error.Ok || field.SpriteStates["1"].Clip!=beforeDefault)throw new Exception("Changing the default animation interrupted the current clip.");
            if(field.SetActorAnimation("1","idle")!=Error.Ok || field.SpriteStates["1"].Clip!="pose.4")throw new Exception("Idle did not select its authored default animation.");
            if(field.SetActorAnimation("1","",defaultForIdle:true)!=Error.Ok || field.SetActorAnimation("1","idle")!=Error.Ok || field.SpriteStates["1"].Clip!="pose.4")throw new Exception("Disabled idle replaced the retained pose.");
            if(field.SetActorAnimation("1","missing",defaultForIdle:true)!=Error.Unavailable || field.SpriteStates["1"].IdleAnimation!="")throw new Exception("An unavailable default animation changed the drawing policy.");
            if(field.SetCharacter("1",character,pictures)!=Error.Ok || field.SpriteStates["1"].IdleAnimation!=null || field.SetActorAnimation("1","idle")!=Error.Ok || field.SpriteStates["1"].Clip!="idle.4")throw new Exception("Replacing a character bank retained its old default animation.");
            field.DetachActor("2");field.SetActorPosition("1",Vector3.Zero);
            field.Actors["1"].Scale=new(2,2,2);
            if(field.AttachActor("2","1",new(1,0,0),positionActor:"3")!=Error.Ok || field.Actors["2"].Position.DistanceTo(new(7,0,2))>.001f)throw new Exception("Attachment lost its independent basis and translation origin.");
            field.SetActorPosition("3",new(-5,0,2));field.AdvancePresentation();
            if(field.Actors["2"].Position.DistanceTo(new(-3,0,2))>.001f)throw new Exception("Attachment did not follow its independent translation origin.");
            if(field.AttachActor("3","2")!=Error.CyclicLink)throw new Exception("An independent translation origin admitted a cycle.");
            if(field.AttachActor("3","1",new(-2.5f,0,1))!=Error.Ok)throw new Exception("Cannot attach the translation origin.");
            field.SetActorPosition("1",new(1,0,0));field.AdvancePresentation();
            if(field.Actors["2"].Position.DistanceTo(new(-2,0,2))>.001f)throw new Exception("Attachment traversal ignored the translation dependency.");
            field.DetachActor("2");field.DetachActor("3");field.SetActorPosition("1",Vector3.Zero);field.Actors["1"].Scale=Vector3.One;field.PrepareActorMotion("1");
            if(field.SetActorMotion("1",new(Destination:new(3,4,0),CaptureDestination:true))!=Error.Ok || field.SetActorMotion("1",new(SpeedTowardDestination:5))!=Error.Ok || field.ActorMotion["1"].Velocity.DistanceTo(new(3,4,0))>.001f)throw new Exception("Captured 3D destination did not select the requested speed.");
            if(field.SetActorMotion("1",new(VelocityScale:.5f))!=Error.Ok || field.ActorMotion["1"].Velocity.DistanceTo(new(1.5f,2,0))>.001f)throw new Exception("Velocity scaling lost a motion component.");
            if(field.SetActorMotion("1",new(Acceleration:new(1,2,3)))!=Error.Ok || field.SetActorMotion("1",new(AccelerationDelta:new(2,null,-1)))!=Error.Ok || field.ActorMotion["1"].Acceleration.DistanceTo(new(3,2,2))>.001f)throw new Exception("An acceleration delta replaced an omitted component.");
            if(field.SetActorMotion("1",new(AccelerationDelta:new(float.NaN,0,0)))!=Error.InvalidParameter || field.ActorMotion["1"].Acceleration!=new Vector3(3,2,2))throw new Exception("An invalid acceleration delta partially changed motion.");
            if(field.SetActorMotion("1",new(Destination:new(1.2345f,-2.3456f,3.4567f),CaptureDestination:true,PositionQuantum:1/64f))!=Error.Ok || field.ActorMotion["1"].Destination!.Value.DistanceTo(new(79/64f,-150/64f,221/64f))>.00001f)throw new Exception("A captured destination ignored its position quantum or inverted vertical rounding.");
            field.SetActorMotion("1",new(Acceleration:new(0,0,0)));
            if(field.SetActorMotion("1",new(Destination:new(.001f,0,0),CaptureDestination:true,PositionQuantum:.1f,SpeedTowardDestination:1))!=Error.Ok || field.Actors["1"].Position!=Vector3.Zero)throw new Exception("Direction quantization moved the actor.");
            field.PrepareActorConditions(2);field.SetActorPosition("2",new(8,10,8));int contacts=0;
            ActorConditionCompletion contact=(in PresentationReceipt _,in ActorConditionResult result)=>{if(result.Value!=0)throw new Exception("Outside contact returned a nonzero clearance.");contacts++;};
            var heldReceipt=new PresentationReceipt(1,0,1);var outsideReceipt=new PresentationReceipt(1,1,1);
            if(field.WaitForActorMotion("2",MotionMeasure.GroundClearance,new(0,ThresholdComparison.LessOrEqual),heldReceipt,contact)!=Error.Ok || field.WaitForActorMotion("2",MotionMeasure.GroundClearance,new(0,ThresholdComparison.LessOrEqual),outsideReceipt,contact,outsideSurfaceContact:true)!=Error.Ok)throw new Exception("Cannot prepare the missing-surface policies.");
            field.AdvancePresentation();
            if(contacts!=1 || field.ActorConditionCount!=1)throw new Exception("Missing surface contact did not preserve the explicit wait policy.");
            field.CancelActorCondition(heldReceipt);field.SetActorPosition("2",new(.25f,1,.25f));
            if(field.WaitForActorMotion("2",MotionMeasure.GroundClearance,new(0,ThresholdComparison.LessOrEqual),new(1,2,1),contact,layer:1,outsideSurfaceContact:true)!=Error.Ok)throw new Exception("Cannot prepare the elevated landing.");
            field.AdvancePresentation();if(contacts!=2 || field.ActorConditionCount!=0)throw new Exception("Terrain contact ignored an elevated surface.");
            field.Camera.Fov=60;float initial=1/Mathf.Tan(Mathf.DegToRad(60)/2);
            if(field.SetCameraScalar(CameraPart.Projection,6,4)!=Error.Ok)throw new Exception("Cannot start focal-space interpolation.");
            field.AdvancePresentation();field.AdvancePresentation();
            float midpoint=1/Mathf.Tan(Mathf.DegToRad(field.Camera.Fov)/2);
            if(Math.Abs(midpoint-(initial+6)/2)>.001)throw new Exception("The camera interpolated in field-of-view space instead of projection space.");
            field.AdvancePresentation();field.AdvancePresentation();
            if(Math.Abs(1/Mathf.Tan(Mathf.DegToRad(field.Camera.Fov)/2)-6)>.001)throw new Exception("Projection interpolation missed its final focal scale.");
            if(field.SetCameraScalar(CameraPart.Projection,4,10)!=Error.Ok || field.SetCameraScalar(CameraPart.Focal,60,1)!=Error.Ok || field.CameraTracks[(int)CameraPart.Projection].Active)throw new Exception("Two camera tracks still own the same projection.");
            field.SetActorMotion("1",new(Velocity:new(0,0,0),Acceleration:new(0,0,0)));field.PrepareDirectionalLight("distance");
            if(field.SetDirectionalLightDistance("distance",start:new(.8f,.4f,.2f),end:Colors.Black,range:4,origin:Vector3.Zero,actor:"1",enabled:true,quantum:1,linearColor:true)!=Error.Ok)throw new Exception("Cannot prepare the actor distance light.");
            foreach(var sample in new[]{(0f,.8f),(2.9f,.4f),(8f,0f)})
            {
                field.SetActorPosition("1",new(sample.Item1,0,0));field.AdvancePresentation();
                if(Math.Abs(field.DirectionalLights["distance"].LightColor.SrgbToLinear().R-sample.Item2)>.001f)throw new Exception("The distance light lost its actor, quantization or linear colour.");
            }
            if(field.SetDirectionalLightDistance("distance",range:0)!=Error.InvalidParameter || field.SetDirectionalLightDistance("distance",actor:"missing")!=Error.DoesNotExist)throw new Exception("Invalid distance lighting configuration was accepted.");
            field.SetDirectionalLightDistance("distance",enabled:false);field.SetDirectionalLight("distance",new(.25f,.25f,.25f));field.AdvancePresentation();
            if(Math.Abs(field.DirectionalLights["distance"].LightColor.R-.25f)>.001f)throw new Exception("A disabled distance track overwrote the current light.");
            var model=new Node3D{Name="HeadingRoot",Rotation=new(0,Mathf.Pi,0)};model.AddChild(new AnimationPlayer{Name="AnimationPlayer"});
            if(field.PrepareRigBank("2","heading",model)!=Error.Ok || field.BindAttachmentAnchor("2","HeadingRoot",out _)!=Error.Ok || field.SetActorFacing("2",.75f)!=Error.Ok || field.SetRigHeadingFromAnimation("2","HeadingRoot",Mathf.Pi,true)!=Error.Ok)throw new Exception("Cannot bind animation heading ownership.");
            model.Rotation=new(0,Mathf.Pi-.5f,0);field.AdvancePresentation();
            if(Math.Abs(field.ActorHeadings["2"]-.25f)>.001f)throw new Exception("The animated root did not publish the actor's live heading.");
            field.UpdateCharacterDirection("2",false);
            if(Math.Abs(field.Rigs["2"].Rotation.Y-.75f)>.001f)throw new Exception("Actor refresh applied the animated heading twice.");
            if(field.SetRigHeadingFromAnimation("2","HeadingRoot",Mathf.Pi,false)!=Error.Ok || Math.Abs(field.Rigs["2"].Rotation.Y-.25f)>.001f || Math.Abs(model.Rotation.Y-Mathf.Pi)>.001f)throw new Exception("Heading ownership handoff changed the visible facing.");
            model.Rotation=new(0,Mathf.Pi-1,0);field.AdvancePresentation();
            if(Math.Abs(model.Rotation.Y-Mathf.Pi)>.001f || Math.Abs(field.ActorHeadings["2"]-.25f)>.001f)throw new Exception("An actor-owned heading retained an animation root turn.");
            var modelAnchor=new Node3D{Name="Attachment",Position=new(1,2,3),Rotation=new(.2f,.3f,.4f),Scale=new(.5f,.75f,1)};model.AddChild(modelAnchor);
            if(field.BindAttachmentAnchor("2","Attachment",out _)!=Error.Ok)throw new Exception("Cannot prepare the full model parent anchor.");
            var localTransform=field.Actors["3"].Transform;
            if(field.ParentActor("3","2","Attachment")!=Error.Ok || field.Actors["3"].GetParent()!=modelAnchor || field.Actors["3"].Transform!=localTransform)throw new Exception("Bone parenting changed the authored local model transform.");
            modelAnchor.Position+=new Vector3(2,-1,3);modelAnchor.RotateY(.6f);model.Scale=new(2,3,4);
            if(!field.Actors["3"].GlobalTransform.IsEqualApprox(modelAnchor.GlobalTransform*localTransform) || field.ParentActor("2","3")!=Error.CyclicLink || field.ParentActor("3","2","missing")!=Error.DoesNotExist || field.Actors["3"].GetParent()!=modelAnchor)throw new Exception("Bone parenting lost live rotation/scale, admitted a cycle or changed a rejected attachment.");
            if(field.ParentActor("3","")!=Error.Ok || field.Actors["3"].Transform!=localTransform)throw new Exception("Bone unparenting changed the authored local transform.");
            model.Scale=Vector3.One;GD.Print("FIELD_RIG_PARENT_PASS live_matrix=1 local_transform=1 scale=1 rejected_cycle=1 rejected_missing_anchor=1");
            var poseModel=new Node3D{Name="PoseModel"};var bone=new Node3D{Name="Bone",Rotation=new(0,.7f,0)};poseModel.AddChild(bone);var posePlayer=new AnimationPlayer{Name="AnimationPlayer"};poseModel.AddChild(posePlayer);var library=new AnimationLibrary();
            foreach(var sample in new[]{("zero",0f),("minus",-.2f),("relative",.15f)})
            {
                var clip=new Animation{Length=1};int track=clip.AddTrack(Animation.TrackType.Rotation3D);clip.TrackSetPath(track,new NodePath("Bone"));clip.RotationTrackInsertKey(track,0,new Quaternion(Vector3.Up,sample.Item2));clip.RotationTrackInsertKey(track,1,new Quaternion(Vector3.Up,sample.Item2));library.AddAnimation(sample.Item1,clip);
            }
            posePlayer.AddAnimationLibrary("",library);
            if(field.PrepareRigBank("3","poses",poseModel)!=Error.Ok)throw new Exception("Cannot prepare the live pose fixture.");
            var poseProgram=new RigAnimation{Clips=["zero","minus"],PoseSteps=[new("zero",100,31,false,EulerOrder.Xyz),new("minus",5,5,false,EulerOrder.Xyz)]};
            if(field.PrepareRigAnimation("3",poseProgram)!=Error.Ok || field.PlayRigAnimation("3",poseProgram)!=Error.Ok)throw new Exception("Cannot play source pose stages.");
            for(int tick=0;tick<31;tick++)field.AdvancePresentation();
            if(Math.Abs(bone.Rotation.Y-.483f)>.001f || !field.RigSequences.ContainsKey("3"))throw new Exception("An interrupted pose blend snapped to its target or completed the sequence.");
            for(int tick=0;tick<5;tick++)field.AdvancePresentation();
            if(Math.Abs(bone.Rotation.Y+.2f)>.001f || field.RigSequences.ContainsKey("3"))throw new Exception("A later pose stage lost its own clock or target.");
            var relativePose=new RigAnimation{Clips=["relative"],PoseTransition=true,PoseRelative=true,BlendTicks=4,RotationOrder=EulerOrder.Xyz};
            if(field.PrepareRigAnimation("3",relativePose)!=Error.Ok || field.PlayRigAnimation("3",relativePose)!=Error.Ok)throw new Exception("Cannot play a relative live pose.");
            for(int tick=0;tick<4;tick++)field.AdvancePresentation();
            if(Math.Abs(bone.Rotation.Y+.05f)>.001f || field.RigSequences.ContainsKey("3"))throw new Exception("A relative pose lost its live starting angle or completion.");
            for(int tick=0;tick<10;tick++)field.AdvancePresentation();
            if(Math.Abs(bone.Rotation.Y+.05f)>.001f)throw new Exception("A completed relative pose resumed its delta clip and lost the retained result.");
            GD.Print("FIELD_RIG_POSE_STEPS_PASS live_origin=1 interrupted_blend=1 sequential_clocks=1 relative_target=1 retained_final_pose=1");
            var inactiveEye=field.CameraEye;var inactiveTarget=field.CameraTarget;
            if(field.BindCameraFrame(CameraPart.Target,new(50,60,70),ticks:4)!=Error.Ok || field.SetCameraFrameChannel(CameraChannel.Distance,0,20,4)!=Error.Ok)throw new Exception("Inactive camera channels rejected their authored values.");
            for(int tick=0;tick<4;tick++)field.AdvancePresentation();
            if(field.CameraFrame.Active || field.CameraEye!=inactiveEye || field.CameraTarget!=inactiveTarget || field.CameraFrame.Distance!=0)throw new Exception("Inactive camera commands changed the live camera or advanced their clock.");
            field.BeginCameraFrame();
            if(field.CameraFrame.Bindings[0].Active || field.CameraFrame.Tracks[(int)CameraChannel.Distance].Active)throw new Exception("Beginning a camera frame retained inactive commands.");
            if(field.SetCameraFrameChannel(CameraChannel.Distance,0,20,4)!=Error.Ok)throw new Exception("Cannot prepare an authored camera channel.");
            field.AdvancePresentation();float channelFirst=field.CameraFrame.Distance;
            field.CameraFrame.HoldChannelsOnce=true;field.AdvancePresentation();
            if(field.CameraFrame.Distance!=channelFirst)throw new Exception("A one-tick camera hold advanced the channel.");
            field.AdvancePresentation();if(Math.Abs(field.CameraFrame.Distance-10)>.001f)throw new Exception("A held camera channel lost its source clock.");
            field.RestoreCameraFrame();
            if(field.ApplyCharacterCue(new(){Kind=CharacterCueKind.Face,Actor="1",Radians=0})!=Error.Ok || field.ActorHeadings["1"]!=0)throw new Exception("An absolute heading cue retained an old direction.");
            field.Camera.SetFrustum(224f*.05f/512,Vector2.Zero,.05f,2000);
            if(field.SetCameraFrustumOffset(new(0,52f/224))!=Error.Ok)throw new Exception("Cannot select a shifted projection origin.");
            var screen=field.Camera.UnprojectPosition(field.Camera.GlobalPosition-field.Camera.GlobalBasis.Z);var viewport=GetViewport().GetVisibleRect().Size;
            if(screen.DistanceTo(new(viewport.X/2,viewport.Y*(.5f+52f/224)))>.1f)throw new Exception($"Projection origin lost its reference-height units: {screen}, viewport={viewport}.");
            var portable=new GodotPortableFieldPresentation(field);var lensTarget=field.Camera.GlobalPosition-field.Camera.GlobalBasis.Z*4;
            portable.SetCameraPerspective(40,.2f,100);
            // The portable tint reaches the scene's: prepared once, ramped toward a target, offsets set; capture reads the frame back.
            if(!portable.PrepareGeometryTint(0,untextured:false)||portable.PrepareGeometryTint(0)||field.GeometryTint==null)throw new Exception("The portable geometry tint does not prepare once.");
            if(!portable.SetGeometryTint(16,0,PortableGeometryTintTarget.Grey,32,packedBorrow:true)||portable.SetGeometryTint(16,0,PortableGeometryTintTarget.Grey,3,packedBorrow:true)
                ||!portable.SetGeometryTintOffset(new PortableGeometryTintOffset(1,8,0,0))||!portable.SetGeometryTint(0,0,PortableGeometryTintTarget.Own,32))throw new Exception("The portable geometry tint does not reach the scene's.");
            if(portable.CaptureScreen(0,224)!=null||DisplayServer.GetName()!="headless"&&portable.CaptureScreen(320,224) is not {Width:320,Height:224})throw new Exception("The portable screen capture does not return the screen frame.");
            if(!portable.SetCameraLensShift(new(.25f,1f/14))||field.Camera.Projection!=Camera3D.ProjectionType.Frustum)throw new Exception("Cannot move the portable camera's projection centre.");
            screen=field.Camera.UnprojectPosition(lensTarget);
            if(screen.DistanceTo(new(viewport.X/2*1.25f,viewport.Y/2*(1+1f/14)))>.5f)throw new Exception($"A lens shift did not centre the projection where asked: {screen}, viewport={viewport}.");
            var lensAbove=field.Camera.GlobalPosition+(-field.Camera.GlobalBasis.Z+field.Camera.GlobalBasis.Y*Mathf.Tan(Mathf.DegToRad(20)))*4;
            if(Math.Abs(field.Camera.UnprojectPosition(lensAbove).Y-(viewport.Y/2*(1+1f/14)-viewport.Y/2))>.5f)throw new Exception("A lens shift changed the field of view.");
            if(portable.SetCameraLensShift(new(float.NaN,0))||!portable.SetCameraLensShift(System.Numerics.Vector2.Zero)||field.Camera.Projection!=Camera3D.ProjectionType.Perspective
                ||field.Camera.UnprojectPosition(lensTarget).DistanceTo(viewport/2)>.5f)throw new Exception("A cleared lens shift did not centre the projection again.");
            if(!portable.SetScreenTwist(new(512,448),.5f,1.5f,false)||!field.ScreenTwistShown||portable.SetScreenTwist(new(512,448),float.NaN,1,false)||portable.SetScreenTwist(new(0,448),0,1,false)
                ||portable.SetScreenTwist(new(512,448),0,1,true)!=(RenderingServer.GetRenderingDevice()!=null)
                ||portable.SetScreenTwist(new(512,448),.5f,1,false,64)!=(RenderingServer.GetRenderingDevice()!=null)||portable.SetScreenTwist(new(512,448),0,1,false,-1))
                throw new Exception("The screen twist did not show, held or trailed only with a rendering device, or took a bad frame, turn or trail.");
            portable.StopScreenTwist();if(field.ScreenTwistShown)throw new Exception("A stopped screen twist still shows.");
            bool device=RenderingServer.GetRenderingDevice()!=null;
            if(portable.SetScreenHold(.5f)!=device||field.ScreenHoldShown!=device||portable.SetScreenHold(1.5f)||portable.SetScreenHold(float.NaN)||portable.SetScreenHold(0)!=device)
                throw new Exception("The held picture did not show only with a rendering device, or took a bad opacity.");
            portable.StopScreenHold();if(field.ScreenHoldShown)throw new Exception("A stopped held picture still shows.");
            // The held picture covers the screen pictures and the dialogue (a radar, a window) as the last place left them;
            // only the screen fade lies over it.
            if(field.ScreenHold.GetIndex()<=field.DialogueLayer.GetIndex()||field.ScreenHold.GetIndex()>=field.ScreenFade.GetIndex())
                throw new Exception("The held picture does not lie over the dialogue layer and under the screen fade.");
            if(!portable.ShowScreenQuads("display_blend",new[]{new PortableScreenQuad("",new(0,0),new(16,16),Tint:new(0.1f,0.2f,0.3f,0.9f),Blend:"display"),new PortableScreenQuad("",new(0,16),new(16,16))},screenPosition:new(0,0))
                ||field.ScreenQuads["display_blend"].Drawings[0].Material is not ShaderMaterial||field.ScreenQuads["display_blend"].Drawings[1].Material is ShaderMaterial)
                throw new Exception("A display-blended screen quad did not take the display blend, or a mixed one did.");
            field.CloseScreenQuads("display_blend");
            field.Camera.SetFrustum(224f*.05f/512,Vector2.Zero,.05f,2000);field.SetCameraFrustumOffset(new(0,52f/224));
            var retainedOffset=field.Camera.FrustumOffset;
            if(field.SetCameraFrustumOffset(new(float.NaN,0))!=Error.InvalidParameter || field.Camera.FrustumOffset!=retainedOffset)throw new Exception("An invalid projection origin changed the camera.");
            field.SetCameraScriptMode(false);
            field.SnapCamera(CameraPart.Eye,new(3,5,7));field.SnapCamera(CameraPart.Target,new(1,0,-3));field.CommitPresentationFrame();
            if((-field.Camera.Basis.Z).Dot((field.CameraTarget-field.CameraEye).Normalized())<.99999f)throw new Exception("A followed camera's committed cut retained the old orientation.");
            field.ActorHeadings["1"]=0;field.SpriteStates["1"].PresentedHeading=0;field.SetActorTurnRate("1",Mathf.Pi/4);
            field.ActorHeadings["1"]=Mathf.Pi/2;field.UpdateCharacterDirection("1",false);
            if(field.SpriteStates["1"].PresentedHeading!=0)throw new Exception("A direction refresh advanced the presentation clock.");
            field.AdvancePresentation();
            if(Math.Abs(field.SpriteStates["1"].PresentedHeading-Mathf.Pi/4)>.001f || field.ActorHeadings["1"]!=Mathf.Pi/2)throw new Exception("Sprite turn interpolation changed the authoritative heading or skipped its source step.");
            field.AdvancePresentation();if(Math.Abs(field.SpriteStates["1"].PresentedHeading-Mathf.Pi/2)>.001f)throw new Exception("Sprite turn interpolation did not reach its target.");
            var member=field.Actors["3"];
            if(field.TravelActor("3",new(member.Position,Ticks:1,FollowSurface:false,HideOnArrival:true))!=Error.Ok)throw new Exception("Cannot gather an actor already at the destination.");
            field.AdvancePresentation();if(member.Visible)throw new Exception("Arrival did not hide the gathered actor.");
            if(field.TravelActor("3",new(member.Position,Ticks:1,FollowSurface:false,ShowOnStart:true))!=Error.Ok || !member.Visible)throw new Exception("Formation travel did not reveal its actor.");
            field.AdvancePresentation();if(!member.Visible)throw new Exception("An earlier gather policy leaked into another movement.");
            field.TravelActor("3",new(member.Position,Ticks:2,FollowSurface:false,HideOnArrival:true));
            field.TravelActor("3",new(member.Position,Ticks:1,FollowSurface:false));
            field.AdvancePresentation();if(!member.Visible)throw new Exception("Interrupting a gather hid the replacement movement.");
            var fittedRig=field.RigBanks[("2","heading")];fittedRig.DrawingHeight=40;fittedRig.DrawingScale=model;model.Scale=new(1,2,1);fittedRig.Visible=false;
            if(field.GetRigDrawingHeight("2")!=0)throw new Exception("A hidden model contributes drawing bounds.");
            fittedRig.Visible=true;if(field.GetRigDrawingHeight("2")!=80)throw new Exception("The model drawing bounds lost their live scale.");
            field.Actors["2"].Visible=true;
            var fitting=new CameraFitting{Actors=["2"],ReferenceSize=new(320,224),ReferenceDistance=128,MinimumDistance=1,Radius=120,Elevation=.3f,Response=1,Snap=true};
            fittedRig.DrawingHeight=0;if(field.FitCamera(fitting)!=Error.Ok)throw new Exception("Cannot frame the model bounds fixture.");field.AdvancePresentation();float rootDistance=field.CameraEye.DistanceTo(field.CameraTarget);
            fittedRig.DrawingHeight=40;fitting.Snap=true;field.AdvancePresentation();
            if(field.CameraEye.DistanceTo(field.CameraTarget)<=rootDistance+1 || field.CameraTarget.DistanceTo(field.ToLocal(field.Actors["2"].GlobalPosition))>.001f)throw new Exception("Camera fitting cropped the model top or changed the authored root center.");
            if(DisplayServer.GetName()!="headless") {await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);}
            field.Free();GD.Print("WOL_FIELD_SURFACES_PASS material_layers=2 class_collision=1 reopen=1 unrelated_material=1 tint_bypass=1 retained_colour=1 projection_interpolation=1 single_projection_owner=1 drawing_anchors=1 live_scale_and_mirror=1 axis_preservation=1 captured_destination=1 velocity_scale=1 captured_pivot=1 retained_pivot=1 pivot_reset=1 outside_surface_policy=1 elevated_contact=1 authored_idle=1 deferred_idle_selection=1 disabled_idle=1 bank_idle_reset=1 distance_light=1 distance_light_quantum=1 distance_light_disable=1 standalone_gradient=1 shared_background_anchor=1 animation_heading=1 heading_handoff=1 sprite_visibility=1 bank_visibility_reset=1 projection_origin=1 portable_lens_shift=1 screen_twist=1 display_blend=1 acceleration_delta=1 independent_attachment_origin=1 inactive_camera_commands=1 camera_channel_hold=1 absolute_heading_cue=1 absolute_rotation=1 actor_parenting=1 party_travel_visibility=1 sprite_turn_rate=1 followed_camera_cut=1 projected_gradient=1 prepared_overlay=1 model_bounds_fit=1");GetTree().Quit();
        }
        catch(Exception error) {GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
