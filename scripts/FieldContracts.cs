using Godot;
using System;
using Wol.Engine.Flow;
using System.Collections.Generic;
using Wol.Engine.World;
using GDictionary = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

namespace Wol.Engine.Contracts;

public partial class FieldContracts : Node, IFlowPresentation<FieldContracts.TravelCommand>
{
    private sealed class InactiveSurface : ActorPhysicsState { public override bool SurfaceEnabled => false; }
    private sealed class UnpushedBody : ActorPhysicsState { public override bool SurfacePushed => false; }
    public readonly record struct TravelCommand(string Actor, ActorTravelOptions Options);
    private FlowRuntime<FieldScene, TravelCommand> _travelBatch = null!;
    public void Present(in PresentationReceipt receipt, in TravelCommand command)
    {
        if (_travelBatch.World.TravelActor(command.Actor, command.Options, receipt, TravelCompleted) != Error.Ok) throw new InvalidOperationException("Typed travel batch rejected.");
    }
    private void TravelCompleted(in PresentationReceipt receipt, ActorTravelEnd ending) => _travelBatch.Complete(receipt);
    public void Cancel(in PresentationReceipt receipt) => _travelBatch.World.CancelActorTravel(receipt);
    public override async void _Ready()
    {
        try
        {
            var layer = Json.ParseString("""
            {"vertices":[[0,0,0],[1,0,0],[1,0,1],[2,0.5,0],[2,0.5,1],[3,0.5,0],[3,0.5,1]],"triangles":[
              {"vertices":[0,1,2],"neighbours":[-1,1,-1]},
              {"vertices":[1,3,2],"neighbours":[-1,2,0],"blocked_classes":1,"jump_uphill":true},
              {"vertices":[3,4,2],"neighbours":[3,-1,1],"blocked_classes":1,"jump_uphill":true},
              {"vertices":[3,5,4],"neighbours":[-1,4,2]},
              {"vertices":[5,6,4],"neighbours":[-1,-1,3]}]}
            """).AsGodotDictionary();
            var surfaceLayer = WalkSurface.Load(layer);
            // A surface that does not block unwalkable triangles lets bodies onto them; a query for unwalkable
            // triangles still finds them, and a blocking surface (the default) still stops bodies there.
            using (var crossing = Json.ParseString("""
                {"vertices":[[0,0,0],[1,0,0],[1,0,1],[2,0,0]],"unwalkable_blocks":false,"triangles":[
                  {"vertices":[0,1,2],"neighbours":[-1,1,-1]},{"vertices":[1,3,2],"neighbours":[-1,-1,0],"walkable":false}]}
                """).AsGodotDictionary())
            {
                var open = WalkSurface.Load(crossing); crossing["unwalkable_blocks"] = true; var closed = WalkSurface.Load(crossing);
                var inside = new Vector3(1.6f, 0, .2f);
                if (open.BlocksUnwalkable || !closed.BlocksUnwalkable || !open.Passable(1) || closed.Passable(1) || !open.Project(inside).Ok || closed.Project(inside).Ok
                    || !open.Project(inside, -1, new(InvertWalkable: true)).Ok || !closed.Project(inside, -1, new(InvertWalkable: true)).Ok)
                    throw new InvalidOperationException("Per-surface unwalkable blocking is not honoured.");
            }
            var ballistic = new FieldScene(); AddChild(ballistic); ballistic.SetPhysicsProcess(false);
            if (ballistic.LoadField(new() { ["schema"] = 1, ["presentation_hz"] = 60, ["models"] = new GArray(), ["walkmeshes"] = new GArray(), ["objects"] = Json.ParseString("""[{"id":0,"sprite":true,"position":[0.234,0,0.156]},{"id":1,"sprite":true,"position":[3,0,4]}]""").AsGodotArray() }, new()) != Error.Ok) throw new InvalidOperationException("Ballistic fixture did not load.");
            ballistic.SetCameraScriptMode(true); ballistic.SnapCamera(CameraPart.Eye,new(4,3,8)); ballistic.SnapCamera(CameraPart.Target,new(1,1,0));
            var unadvancedActor=ballistic.Actors["0"].Position; long unadvancedTick=ballistic.PresentationTick;
            for (int warm=0;warm<32;warm++) ballistic.CommitPresentationFrame();
            long beforePublication=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<1024;repeat++) ballistic.CommitPresentationFrame();
            long publicationBytes=GC.GetAllocatedBytesForCurrentThread()-beforePublication;
            if (publicationBytes!=0 || ballistic.PresentationTick!=unadvancedTick || ballistic.Actors["0"].Position!=unadvancedActor || ballistic.Camera.Position!=new Vector3(4,3,8) || (-ballistic.Camera.Basis.Z).Dot(new Vector3(-3,-2,-8).Normalized())<.99999f) throw new InvalidOperationException("Publishing the initial camera advanced simulation, delayed its cut, or allocated: "+publicationBytes);
            ballistic.SetCameraScriptMode(false);
            GD.Print("FIELD_INITIAL_PUBLICATION_CONTRACT_OK bytes=",publicationBytes," source_ticks=0 immediate_camera_cut=1 repeat=1024");
            ballistic.PrepareActorMotion("0");
            ballistic.SetActorMotion("0",new(Velocity:new(1,2,3),Acceleration:new(Y:-4)));
            if(ballistic.SetActorMotion("0",new(VelocityDelta:new(Y:5)))!=Error.Ok || ballistic.ActorMotion["0"].Velocity!=new Vector3(1,7,3) || ballistic.ActorMotion["0"].Acceleration!=new Vector3(0,-4,0))throw new InvalidOperationException("A motion impulse replaced unmodified components or acceleration.");
            var impulse=ballistic.ActorMotion["0"].Velocity;
            if(ballistic.SetActorMotion("0",new(VelocityDelta:new(X:float.NaN)))!=Error.InvalidParameter || ballistic.ActorMotion["0"].Velocity!=impulse)throw new InvalidOperationException("An invalid impulse changed live motion.");
            ballistic.ResetActorMotion("0");
            GD.Print("FIELD_MOTION_IMPULSE_CONTRACT_OK additive_velocity=1 acceleration_preserved=1 invalid_preservation=1");
            var heldSurface = ballistic.SurfacePosition(new(.25f, 0, .25f), layer: surfaceLayer);
            var otherSurface = ballistic.SurfacePosition(new(2.5f, .5f, .25f), layer: surfaceLayer);
                if (!heldSurface.Ok || !otherSurface.Ok || !heldSurface.Position.IsEqualApprox(new(.25f, 0, .25f)) || !otherSurface.Position.IsEqualApprox(new(2.5f, .5f, .25f))) throw new InvalidOperationException("Surface queries shared mutable result storage or stale traversal state.");
            for (int query = 0; query < 32; query++) { var warmSurface = ballistic.SurfacePosition(new(.25f, 0, .25f), layer: surfaceLayer); }
            long surfaceAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int query = 0; query < 512; query++)
            {
                var surfaceResult = ballistic.SurfacePosition(query % 2 == 0 ? new(.25f, 0, .25f) : new(2.5f, .5f, .25f), layer: surfaceLayer);
                if (!surfaceResult.Ok) throw new InvalidOperationException("Reused surface traversal lost a valid location.");
            }
            long surfaceBytes = (GC.GetAllocatedBytesForCurrentThread() - surfaceAllocated) / 512;
            if (surfaceBytes != 0 || !heldSurface.Position.IsEqualApprox(new(.25f, 0, .25f))) throw new InvalidOperationException($"Surface queries allocated search containers or overwrote an earlier result: {surfaceBytes} bytes/query.");
            GD.Print($"FIELD_SURFACE_QUERY_ALLOCATION_CONTRACT_OK queries=512 bytes_per_query={surfaceBytes} independent_results=1 alternating_locations=1");
            if (ballistic.SetActorMotion("0", new(Velocity: new(Y: 2), Acceleration: new(Y: -4), DestinationFromActor: "1", CaptureDestination: true)) != Error.Ok) throw new InvalidOperationException("Destination capture failed.");
            ballistic.Actors["1"].Position = new(30, 0, 40);
            if (ballistic.SetActorMotion("0", new(Ballistic: true, PositionQuantum: 1f / 64, InitialVerticalStep: true)) != Error.Ok) throw new InvalidOperationException("Captured ballistic launch failed.");
            var launched = ballistic.ActorMotion["0"]; var launchVelocity = launched.Velocity;
            if (!launched.Destination!.Value.IsEqualApprox(new(3, 0, 4)) || !launchVelocity.IsEqualApprox(new(3 - 14f / 64, 2 - 4f / 60, 4 - 9f / 64)) || !ballistic.Actors["0"].Position.IsEqualApprox(new(14f / 64, 2f / 60, 9f / 64)) || launched.Local) throw new InvalidOperationException("Ballistic launch lost its snapshot, source tick duration, quantized origin or initial vertical step.");
            ballistic.ActorMotion.Clear(); ballistic.Actors["0"].Position = new(0, 1, 0); ballistic.Actors["1"].Position = new(3, 0, 4);
            ballistic.SetActorMotion("0", new(Acceleration: new(Y: -4), DestinationFromActor: "1", CaptureDestination: true));
            if (ballistic.SetActorMotion("0", new(Ballistic: true, BallisticSpeed: 2.5f)) != Error.Ok) throw new InvalidOperationException("Fixed-speed ballistic launch failed.");
            // Horizontal distance 5 at 2.5 units/s: two seconds; vy = (0-1)/2 + 4*2/2 = 3.5.
            var fixedSpeed = ballistic.ActorMotion["0"].Velocity;
            if (!fixedSpeed.IsEqualApprox(new(1.5f, 3.5f, 2f)) || !ballistic.Actors["0"].Position.IsEqualApprox(new(0, 1, 0)) || ballistic.SetActorMotion("0", new(Ballistic: true, BallisticSpeed: 0)) != Error.InvalidParameter || ballistic.ActorMotion["0"].Velocity != fixedSpeed) throw new InvalidOperationException("Fixed-speed ballistic launch did not keep its speed, meet the destination height or reject a zero speed.");
            GD.Print("FIELD_FIXED_SPEED_BALLISTIC_CONTRACT_OK horizontal_speed=1 destination_height=1 no_initial_step=1 zero_speed_rejected=1");
            using (var wholeStyle = new GDictionary { ["pivot_from_drawing_anchor"] = 3.0, ["render_priority"] = -2.0, ["repeat_x"] = 2.0 })
            using (var fractionalStyle = new GDictionary { ["pivot_from_drawing_anchor"] = 3.5 })
                if (SpriteStyle.Load(wholeStyle, out var whole) != Error.Ok || whole.PivotFromDrawingAnchor != 3 || whole.RenderPriority != -2 || whole.RepeatX != 2 || SpriteStyle.Load(fractionalStyle, out _) != Error.InvalidData)
                    throw new InvalidOperationException("Character-bank style integers did not accept whole numbers or rejected fractions.");
            GD.Print("FIELD_STYLE_WHOLE_INTEGER_CONTRACT_OK container_floats=1 fractions_rejected=1");
            ballistic.ActorMotion.Clear(); ballistic.Actors["0"].Position = Vector3.Zero; ballistic.Actors["1"].Position = Vector3.Right;
            ballistic.SetActorMotion("0", new(DestinationFromActor: "1", CaptureDestination: true));
            int approachReceipts = 0; ballistic.PrepareActorConditions(4); ActorConditionCompletion approachCompleted = (in PresentationReceipt _, in ActorConditionResult _) => approachReceipts++;
            if (ballistic.WaitForActorDistance("0", new(new(.25f, ThresholdComparison.Less), MotionDestination: true, Quantum: 1f / 64, OrIncreasing: true), new PresentationReceipt(1100, 0, 1), approachCompleted) != Error.Ok) throw new InvalidOperationException("Captured approach barrier failed.");
            ballistic.Actors["1"].Position = new(10, 0, 10); ballistic.Actors["0"].Position = new(.5f, 0, 0); ballistic.AdvancePresentation();
            ballistic.Actors["0"].Position = new(.75f, 0, 0); ballistic.AdvancePresentation(); if (approachReceipts != 0) throw new InvalidOperationException("Strict approach threshold completed too early.");
            ballistic.Actors["0"].Position = new(.5f, 0, 0); ballistic.AdvancePresentation(); ballistic.AdvancePresentation();
            if (approachReceipts != 1 || ballistic.ActorConditionCount != 0) throw new InvalidOperationException("Approach overshoot did not complete exactly once.");
            GD.Print("FIELD_APPROACH_CONTRACT_OK fixed_destination=1 strict_threshold=1 increasing_distance=1 single_receipt=1");
            GD.Print("FIELD_BALLISTIC_CONTRACT_OK captured_target=1 discrete_flight=1 quantized_origin=1 vertical_step=1");
            ballistic.Actors["0"].Position = Vector3.Zero; ballistic.Actors["1"].Position = Vector3.Right;
            int planarReceipts = 0; ActorConditionCompletion planarCompleted = (in PresentationReceipt _, in ActorConditionResult _) => planarReceipts++;
            var planar = new ActorDistanceCondition(new(0, ThresholdComparison.Less), Target: "1", Axes: PositionAxes.X | PositionAxes.Z, Quantum: 1f / 64, OrIncreasing: true);
            if (ballistic.WaitForActorDistance("0", planar, new PresentationReceipt(1101, 0, 1), planarCompleted) != Error.Ok) throw new InvalidOperationException("Planar approach barrier failed.");
            ballistic.Actors["0"].Position = new(.5f, 20, 0); ballistic.AdvancePresentation();
            if (planarReceipts != 0) throw new InvalidOperationException("Vertical motion completed a horizontal approach.");
            var invalidPlanar = planar with { Axes = (PositionAxes)8 };
            if (ballistic.WaitForActorDistance("0", invalidPlanar, new PresentationReceipt(1102, 0, 1), planarCompleted) != Error.InvalidData || ballistic.ActorConditionCount != 1) throw new InvalidOperationException("Invalid projection replaced the pending approach.");
            ballistic.Actors["0"].Position = new(.25f, -20, 0); ballistic.AdvancePresentation(); ballistic.AdvancePresentation();
            if (planarReceipts != 1 || ballistic.ActorConditionCount != 0) throw new InvalidOperationException("Planar overshoot did not complete once.");
            ballistic.QueueFree(); GD.Print("FIELD_PLANAR_DISTANCE_CONTRACT_OK vertical_motion_excluded=1 quantized_overshoot=1 invalid_axes_preserve_pending=1");
            var field = new FieldScene(); AddChild(field); field.SetPhysicsProcess(false);
            var doc = new GDictionary { ["schema"] = 1, ["presentation_hz"] = 30, ["movement_classes"] = new GDictionary { ["player"] = 4, ["actor"] = 1 }, ["models"] = new GArray(), ["objects"] = Json.ParseString("""[{"id":0,"position":[0.2,-10,0.1],"sprite":true,"grounded":true},{"id":1,"position":[0.2,0,0.3],"sprite":true}]""").AsGodotArray(), ["walkmeshes"] = new GArray { layer } };
            if (field.LoadField(doc, new()) != Error.Ok || !field.Actors["0"].Position.IsEqualApprox(new(.2f, 0, .1f))) throw new InvalidOperationException("Initial foot grounding changed.");
            using var pixels = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); pixels.Fill(Colors.White); var texture = ImageTexture.CreateFromImage(pixels);
            var definition = Json.ParseString("""{"schema":1,"frames":{"1":{"size":[2,2],"offset":[0,1]}},"animations":{},"locomotion":{"jump":{"animation":"animation.3","takeoff_ticks":4,"velocity_per_tick":0.162109375,"gravity_per_tick":0.015625}}}""").AsGodotDictionary();
            for (int view = 0; view < 5; view++) foreach (string name in new[] { "idle", "walk", "animation.3" }) definition["animations"].AsGodotDictionary()[name + "." + view] = Json.ParseString("""[{"frame":1,"ticks":100}]""").AsGodotArray();
            var fixedViews = new FieldScene(); AddChild(fixedViews); fixedViews.SetPhysicsProcess(false);
            if (fixedViews.LoadField(new() { ["schema"] = 1, ["models"] = new GArray(), ["walkmeshes"] = new GArray(), ["objects"] = Json.ParseString("""[{"id":0,"sprite":true,"position":[0,0,0]}]""").AsGodotArray() }, new()) != Error.Ok) throw new InvalidOperationException("Fixed view scene failed.");
            var worldDefinition = definition.Duplicate(true); worldDefinition["view_axis"] = "world"; worldDefinition["mirror_positive"] = false;
            if (fixedViews.SetCharacter("0", worldDefinition, new() { ["1"] = texture }) != Error.Ok) throw new InvalidOperationException("World sprite views were rejected.");
            bool beforeInvalidCommand = fixedViews.Actors["0"].Visible;
            if (fixedViews.SetActorFacing("0", float.NaN) != Error.InvalidParameter || fixedViews.ApplyCharacterCue(new CharacterCue { Kind = CharacterCueKind.Visible, Actor = "missing", Flag = false }) != Error.DoesNotExist || fixedViews.Actors["0"].Visible != beforeInvalidCommand) throw new InvalidOperationException("Invalid typed presentation mutated the actor.");
            if (fixedViews.ApplyCharacterCue(new CharacterCue { Kind = CharacterCueKind.Visible, Actor = "0", Flag = beforeInvalidCommand }) != Error.Ok) throw new InvalidOperationException("Rejected commands damaged subsequent presentation.");
            GD.Print("FIELD_TYPED_COMMAND_OWNERSHIP_CONTRACT_OK nonfinite=1 missing_actor=1 no_mutation=1 valid_retry=1");
            fixedViews.Camera.RotateY(.81f);
            foreach (var sample in new[] { (Heading: 0f, View: 0, Mirror: false), (Heading: Mathf.Pi / 2, View: 2, Mirror: false), (Heading: Mathf.Pi, View: 4, Mirror: false), (Heading: -Mathf.Pi / 2, View: 2, Mirror: true) })
            {
                fixedViews.SetActorFacing("0", sample.Heading); var drawing = fixedViews.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
                if (drawing.Animation != "idle." + sample.View || drawing.FlipH != sample.Mirror) throw new InvalidOperationException("World view selection followed the camera or reversed its drawing.");
            }
            fixedViews.ApplySpriteStyle("0", new SpriteStyle { FacingFromActor = "0" });
            fixedViews.SetActorFacing("0", Mathf.Pi / 2);
            if (!fixedViews.Actors["0"].GetNode<AnimatedSprite3D>("Sprite").FlipH) throw new InvalidOperationException("Facing snapshot did not remain owned.");
            fixedViews.ApplySpriteStyle("0", new SpriteStyle { FacingFromHeading = true });
            if (fixedViews.Actors["0"].GetNode<AnimatedSprite3D>("Sprite").FlipH) throw new InvalidOperationException("Heading-based drawing did not release its facing snapshot.");
            worldDefinition["view_counts"] = Json.ParseString("""{"idle":4}""").AsGodotDictionary();
            if (fixedViews.SetCharacter("0", worldDefinition, new() { ["1"] = texture }) != Error.Ok) throw new InvalidOperationException("Four-direction view metadata was rejected.");
            foreach (var sample in new[] { (Heading: Mathf.Pi / 4, View: 2, Mirror: false), (Heading: 3 * Mathf.Pi / 4, View: 4, Mirror: false), (Heading: 5 * Mathf.Pi / 4, View: 2, Mirror: true), (Heading: 7 * Mathf.Pi / 4, View: 0, Mirror: false) })
            {
                fixedViews.SetActorFacing("0", sample.Heading); var drawing = fixedViews.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
                if (drawing.Animation != "idle." + sample.View || drawing.FlipH != sample.Mirror) throw new InvalidOperationException("Four-direction view boundaries disagree with their source sectors.");
            }
            worldDefinition["view_counts"] = Json.ParseString("""{"idle":2}""").AsGodotDictionary();
            if (fixedViews.SetCharacter("0", worldDefinition, new() { ["1"] = texture }) != Error.Ok) throw new InvalidOperationException("Two-direction view metadata was rejected.");
            foreach (var sample in new[] { (Heading: Mathf.Pi / 4, Mirror: false), (Heading: -Mathf.Pi / 4, Mirror: true), (Heading: Mathf.Pi, Mirror: false) })
            {
                fixedViews.SetActorFacing("0", sample.Heading); var drawing = fixedViews.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
                if (drawing.Animation != "idle.2" || drawing.FlipH != sample.Mirror) throw new InvalidOperationException("Two-direction artwork lost its side or fixed drawing.");
            }
            fixedViews.QueueFree(); GD.Print("FIELD_WORLD_VIEW_CONTRACT_OK views=4 camera_independent=1 source_mirror=1");
            if (field.SetCharacter("0", definition, new() { ["1"] = texture }) != Error.Ok || field.AttachPlayer("0", surfaceLayer) != Error.Ok) throw new InvalidOperationException("Managed character binding failed.");
            using var authoredTint = new GArray { .2000000001, .3, .4, .5 }; authoredTint.MakeReadOnly();
            field.ApplySpriteStyle("0", new SpriteStyle { Color = new SpriteColor(authoredTint[0].AsDouble(), authoredTint[1].AsDouble(), authoredTint[2].AsDouble(), authoredTint[3].AsDouble()) });
            var priorTint = field.SpriteTints["0"];
            if (field.ApplySpriteStyle("0", new SpriteStyle { Green = .8, Opacity = .25 }) != Error.Ok) throw new InvalidOperationException("Sprite color component update failed.");
            var tint = field.SpriteTints["0"];
            if (!Mathf.IsEqualApprox((float)tint.Value.Red, .2f) || !Mathf.IsEqualApprox((float)tint.Value.Green, .8f) || !Mathf.IsEqualApprox((float)tint.Value.Blue, .4f) || !Mathf.IsEqualApprox((float)tint.Value.Alpha, .25f)) throw new InvalidOperationException("A sprite color component overwrote unrelated tint values.");
            if (priorTint.Value.Green != .8 || priorTint.Value.Red != .2000000001 || authoredTint[1].AsDouble() != .3 || authoredTint[3].AsDouble() != .5) throw new InvalidOperationException("Component tint update copied live state, rounded an unchanged channel or edited authored data.");
            if (field.ApplySpriteStyle("0", new SpriteStyle { Green = 0, Opacity = double.NaN }) != Error.InvalidData || priorTint.Value.Green != .8 || priorTint.Value.Alpha != .25) throw new InvalidOperationException("A rejected tint component partially changed the live color.");
            GD.Print("FIELD_SPRITE_COLOR_COMPONENT_CONTRACT_OK preserve_channels=1 opacity=1 in_place=1 authored_readonly=1 precision=1 rejected_preservation=1");
            var inherited = new FieldScene(); AddChild(inherited); inherited.SetPhysicsProcess(false);
            if (CharacterAsset.Load(definition, new() { ["1"] = texture }, inherited.PresentationHz, out var inheritedAsset) != Error.Ok || inherited.LoadField(doc, new()) != Error.Ok || inherited.SetCharacter("0", inheritedAsset) != Error.Ok || inherited.SetCharacter("1", inheritedAsset) != Error.Ok) throw new InvalidOperationException("Sprite inheritance scene failed to load.");
            var parentSprite = inherited.Actors["0"].GetNode<AnimatedSprite3D>("Sprite"); inherited.SpriteStates["0"].DirectionMirror = true; inherited.ActorSpriteMirrors["0"] = true; inherited.ActorHeadings["0"] = .7f;
            inherited.ApplySpriteStyle("0", new SpriteStyle { Angle = .25f, AngleX = .3f, AngleY = -.4f, Scale = 2f, ScaleXDelta = .5f });
            inherited.SetActorMotion("0", new(Velocity: new(1, 2, 3), Acceleration: new(0, -2, 0), Local: true, Integration: MotionIntegration.Explicit));
            if (inherited.AttachActor("1", "0", follow: false, inheritHeading: true) != Error.Ok || inherited.SetActorMotion("1", new(VelocityFromActor: "0", Integration: MotionIntegration.Explicit)) != Error.Ok || inherited.ApplySpriteStyle("1", new SpriteStyle { FacingFromActor = "0", AngleFromActor = "0", ScaleFromActor = "0" }) != Error.Ok) throw new InvalidOperationException("Sprite inheritance commands failed.");
            var childSprite = inherited.Actors["1"].GetNode<AnimatedSprite3D>("Sprite"); var copiedMotion = inherited.ActorMotion["1"];
            if (!Mathf.IsEqualApprox(inherited.ActorHeadings["1"], .7f) || !childSprite.Scale.IsEqualApprox(new Vector3(2.5f, 2, 2)) || !copiedMotion.Velocity.IsEqualApprox(new Vector3(1, 2, 3)) || !copiedMotion.Acceleration.IsZeroApprox() || !copiedMotion.Local) throw new InvalidOperationException("Inheriting velocity copied gravity or lost heading/scale.");
            inherited.ApplySpriteStyle("1", new SpriteStyle { AngleDelta = .5f, AngleXDelta = .2f, AngleYDelta = -.1f, MirrorAngle = true });
            inherited.ApplySpriteStyle("1", new SpriteStyle { Blend = "add", Red = .7 });
            inherited.ApplySpriteStyle("0", new SpriteStyle { Angle = .8f, AngleX = 1.2f, AngleY = 1.3f });
            inherited.UpdateCharacterDirection("1", false);
            if (!inherited.SpriteStates["1"].DirectionMirror || !Mathf.IsEqualApprox(((ShaderMaterial)childSprite.MaterialOverride).GetShaderParameter("angle").AsSingle(), -.25f)) throw new InvalidOperationException("Mirrored rotation was lost on a style update or remained linked to the parent.");
            if (!((ShaderMaterial)childSprite.MaterialOverride).GetShaderParameter("tilt").AsVector2().IsEqualApprox(new Vector2(.1f, -.3f))) throw new InvalidOperationException("Sprite tilt inheritance, mirror delta or blend persistence diverged.");
            inherited.ApplySpriteStyle("0", new SpriteStyle { TransformMirror = false });
            inherited.ApplySpriteStyle("1", new SpriteStyle { FacingFromActor = "0", AngleDelta = .25f, MirrorAngle = true });
            if (!inherited.SpriteStates["1"].DirectionMirror || inherited.SpriteStates["1"].MirroredTransform || !Mathf.IsZeroApprox(((ShaderMaterial)childSprite.MaterialOverride).GetShaderParameter("angle").AsSingle())) throw new InvalidOperationException("Drawing facing leaked into explicit transform mirroring.");
            inherited.Actors["1"].Position = Vector3.Zero;
            inherited.ApplyCharacterCue(new() { Kind = CharacterCueKind.Offset, Actor = "1", Flag = true, Offset = new(.5f, .25f, -.75f) });
            inherited.ApplySpriteStyle("1", new SpriteStyle { TransformMirror = true });
            inherited.ApplyCharacterCue(new() { Kind = CharacterCueKind.Offset, Actor = "1", Flag = true, Offset = new(.5f, 0, 0) });
            if (!inherited.Actors["1"].Position.IsEqualApprox(new Vector3(0, .25f, -.75f))) throw new InvalidOperationException("Explicit mirrored X offset changed the other axes.");
            inherited.Actors["0"].Position = new Vector3(3.5f, 2.25f, 4.25f) / 64;
            foreach (int extent in new[] { 0, 1, 2, 3, 22, 44, 255, 510 })
            {
                var rounding = new AttachmentRounding(Y: PositionRounding.Ceiling);
                if (inherited.AttachActor("1", "0", new(0,extent/64f,0), follow: false, quantum: 1f/64, rounding: rounding) != Error.Ok || !inherited.Actors["1"].Position.IsEqualApprox(new Vector3(3, 3 + extent, 4) / 64)) throw new InvalidOperationException("Quantized attachment lost its axis rounding or full offset.");
                var previousPosition = inherited.Actors["1"].Position;
                if (inherited.AttachActor("1", "0", new(0,extent/64f,0), follow: false, quantum: float.NaN, rounding: rounding) != Error.InvalidData || inherited.Actors["1"].Position != previousPosition) throw new InvalidOperationException("Invalid attachment quantum mutated the actor.");
            }
            GD.Print("FIELD_QUANTIZED_ATTACHMENT_CONTRACT_OK cases=8 rounding_axes=3 full_offset=1 rejected_mutation=1");
            var firstBankSprite = inherited.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
            var secondBankSprite = inherited.Actors["1"].GetNode<AnimatedSprite3D>("Sprite");
            if (firstBankSprite.SpriteFrames != secondBankSprite.SpriteFrames) throw new InvalidOperationException("Identical drawing banks were rebuilt per actor.");
            if (inherited.RemoveActorAnimationBank("0", "walk") != Error.Ok || firstBankSprite.SpriteFrames == secondBankSprite.SpriteFrames || !secondBankSprite.SpriteFrames.HasAnimation("walk.4")) throw new InvalidOperationException("Actor bank removal changed another actor's shared drawings.");
            GD.Print("FIELD_SHARED_DRAWING_BANK_CONTRACT_OK shared_frames=1 playback_independent=1 remove_copy_on_write=1");
            var bankField = new FieldScene(); AddChild(bankField); bankField.SetPhysicsProcess(false);
            using var bankObjects = new GArray(); for (int index = 0; index < 64; index++) bankObjects.Add(new GDictionary { ["id"] = index, ["sprite"] = true, ["position"] = new GArray { 0, 0, 0 } });
            if (bankField.LoadField(new() { ["schema"] = 1, ["models"] = new GArray(), ["walkmeshes"] = new GArray(), ["objects"] = bankObjects }, new()) != Error.Ok) throw new InvalidOperationException("Large drawing-bank scene failed.");
            using var bankDefinition = definition.Duplicate(true); using var bankAnimations = bankDefinition["animations"].AsGodotDictionary();
            for (int index = 0; index < 256; index++) bankAnimations["bank." + index] = new GArray { new GDictionary { ["frame"] = 1, ["ticks"] = 2 } };
            using var bankFrameRecords = bankDefinition["frames"].AsGodotDictionary(); using var bankFrameOne = bankFrameRecords["1"].AsGodotDictionary(); bankFrameOne["sample_token"] = 1;
            using var bankFrameTwo = bankFrameOne.Duplicate(true); bankFrameTwo["sample_token"] = 2; bankFrameRecords["2"] = bankFrameTwo;
            bankAnimations["walk.4"] = Json.ParseString("""[{"frame":1,"ticks":100},{"frame":2,"ticks":100}]""").AsGodotArray();
            using var bankImages = new GDictionary { ["1"] = texture, ["2"] = texture };
            if (CharacterAsset.Load(bankDefinition, bankImages, bankField.PresentationHz, out var compiledBank) != Error.Ok || bankField.SetCharacter("0", compiledBank) != Error.Ok) throw new InvalidOperationException("Large drawing bank did not compile.");
            long bankAllocated = GC.GetAllocatedBytesForCurrentThread(), bankNative = (long)OS.GetStaticMemoryUsage();
            for (int index = 1; index < 64; index++) if (bankField.SetCharacter(index.ToString(), compiledBank) != Error.Ok) throw new InvalidOperationException("Large drawing bank did not bind.");
            long bankBytes = GC.GetAllocatedBytesForCurrentThread() - bankAllocated, bankNativeBytes = (long)OS.GetStaticMemoryUsage() - bankNative;
            GD.Print($"FIELD_DRAWING_BANK_ALLOCATION actors=63 clips=271 managed_bytes={bankBytes} native_bytes={bankNativeBytes}");
            if (bankBytes > 1_500_000 || bankNative > 0 && bankNativeBytes > 2_000_000) throw new InvalidOperationException("Shared drawing banks duplicate clip owners or native indexes per actor.");
            bankField.CharacterDefinitions["1"].ViewAxis = "x";
            if (bankField.CharacterDefinitions["2"].ViewAxis != "camera") throw new InvalidOperationException("Actor drawing headers share mutable settings.");
            bankField.Actors["3"].GetNode<AnimatedSprite3D>("Sprite").Play("walk.4");
            if (bankField.AdvanceCharacterAnimation("3", 0) != Error.Ok || bankField.RemoveActor("0") != Error.Ok || bankField.RemoveActor("1") != Error.Ok || bankField.AdvanceCharacterAnimation("3", 201d / bankField.PresentationHz) != Error.Ok || bankField.AnimationStates["3"].Done || Math.Abs(bankField.AnimationStates["3"].Elapsed - 1) > .000001) throw new InvalidOperationException("Removing a bank's first actors retired another actor's clip names or loop mode.");
            if (bankField.SetCharacter("2", definition, bankImages, "extra.") != Error.Ok || bankField.Actors["3"].GetNode<AnimatedSprite3D>("Sprite").SpriteFrames.HasAnimation("extra.walk.4")) throw new InvalidOperationException("Adding an actor's bank changed another actor's clips.");
            if (bankField.RemoveActorAnimationBank("2", "walk") != Error.Ok || !bankField.Actors["3"].GetNode<AnimatedSprite3D>("Sprite").SpriteFrames.HasAnimation("walk.4")) throw new InvalidOperationException("Removing a private actor bank changed the shared bank.");
            if (bankField.RemoveActor("2") != Error.Ok || bankField.AdvanceCharacterAnimation("3", 200d / bankField.PresentationHz) != Error.Ok || bankField.AnimationStates["3"].Done || Math.Abs(bankField.AnimationStates["3"].Elapsed - 1) > .000001) throw new InvalidOperationException("Private bank retirement invalidated shared clip names or loop mode.");
            if (bankField.CurrentCharacterFrames.ContainsKey("0") || bankField.CurrentCharacterFrames.ContainsKey("1") || bankField.CurrentCharacterFrames.ContainsKey("2") || bankField.CurrentCharacterFrames["3"].Id != "1" || bankField.AdvanceCharacterAnimation("3", 100d / bankField.PresentationHz) != Error.Ok || bankField.CurrentCharacterFrames["3"].Id != "2") throw new InvalidOperationException("Selected drawing metadata did not advance or retire with its actor.");
            GD.Print("FIELD_CURRENT_DRAWING_METADATA_CONTRACT_OK frame_changes=1 shared_bank=1 removed_actors=3");
            bankField.Free(); GD.Print("FIELD_DRAWING_BANK_OWNERSHIP_CONTRACT_OK actors=64 clips=271 private_headers=1 add_copy_on_write=1 remove_copy_on_write=1 original_owner_removed=1 private_owner_removed=1 survivor_playback=1");
            var retirement = new FieldScene(); AddChild(retirement); retirement.SetPhysicsProcess(false);
            using var retirementObjects = new GArray { new GDictionary { ["id"] = 0, ["sprite"] = true, ["position"] = new GArray { 0, 0, 0 } }, new GDictionary { ["id"] = 1, ["sprite"] = true, ["position"] = new GArray { 0, 0, 0 } } };
            if (retirement.LoadField(new() { ["schema"] = 1, ["models"] = new GArray(), ["walkmeshes"] = new GArray(), ["objects"] = retirementObjects }, new()) != Error.Ok ||
                CharacterAsset.Load(definition, bankImages, retirement.PresentationHz, out var retiring) != Error.Ok ||
                CharacterAsset.Load(definition, bankImages, retirement.PresentationHz, out var replacementBank) != Error.Ok) throw new InvalidOperationException("Retirement scene setup failed.");
            retirement.SetCharacter("0", retiring); retirement.SetCharacter("1", retiring); retirement.SetCharacterVisibility("1", false);
            if (retirement.RetireCharacterAsset(retiring) != Error.Busy) throw new InvalidOperationException("An assigned bank was retired.");
            retirement.SetActorAnimation("0", "walk.4"); retirement.AdvanceCharacterAnimation("0", 1d / retirement.PresentationHz);
            double retirementElapsed = retirement.AnimationStates["0"].Elapsed;
            retirement.SetCharacter("0", replacementBank, preservePresentation: true);
            if (retirement.RetireCharacterAsset(retiring) != Error.Busy || !retiring.Frames.HasAnimation("walk.4")) throw new InvalidOperationException("A hidden pooled drawing lost its bank.");
            retirement.SetCharacter("1", replacementBank, preservePresentation: true);
            if (retirement.SpriteStates["1"].Visible || retirement.AnimationStates["0"].Elapsed != retirementElapsed ||
                retirement.RetireCharacterAsset(retiring) != Error.Ok || retirement.RetireCharacterAsset(retiring) != Error.DoesNotExist ||
                retirement.CharacterAssets.Count != 1 || GodotObject.IsInstanceValid(retiring.Frames) || !replacementBank.Frames.HasAnimation("walk.4") || !texture.GetRid().IsValid)
                throw new InvalidOperationException("Unassigned bank retirement changed actor state or external pictures.");
            if (CharacterAsset.Load(definition, bankImages, retirement.PresentationHz, out var cachedBase) != Error.Ok ||
                CharacterAsset.Load(definition, bankImages, retirement.PresentationHz, out var cachedOverlay, "overlay.") != Error.Ok) throw new InvalidOperationException("Composed retirement setup failed.");
            retirement.SetCharacter("0", cachedBase); retirement.SetCharacter("0", cachedOverlay); retirement.SetCharacter("0", replacementBank);
            if (retirement.RetireCharacterAsset(cachedBase) != Error.Busy || retirement.RetireCharacterAsset(cachedOverlay) != Error.Busy) throw new InvalidOperationException("A cached composed dependency was retired.");
            if (CharacterAsset.Load(definition, bankImages, retirement.PresentationHz, out var filteredBase) != Error.Ok) throw new InvalidOperationException("Filtered retirement setup failed.");
            retirement.SetCharacter("0", filteredBase); retirement.RemoveActorAnimationBank("0", "walk"); retirement.SetCharacter("0", replacementBank);
            if (retirement.RetireCharacterAsset(filteredBase) != Error.Busy || retirement.AdvanceCharacterAnimation("0", 1d / retirement.PresentationHz) != Error.Ok) throw new InvalidOperationException("A cached filtered dependency was retired.");
            retirement.Free(); GD.Print("FIELD_BANK_RETIREMENT_CONTRACT_OK assigned=1 hidden_pool=1 composed_cache=1 filtered_cache=1 duplicate_rejected=1 rebind_preserves_state=1 external_texture_owner=1");
            inherited.Free(); GD.Print("FIELD_SPRITE_INHERITANCE_CONTRACT_OK facing=1 heading=1 velocity=1 independent_gravity=1 scale_axes=1 mirrored_roll=1 tilt_axes=2 transform_mirror=1 offset_mirror=1 snapshot=1");
            field.Actors["1"].Position = new(.2f, .005f, .1f);
            field.SetActorPhysics("1", ground: true, restitution: .5f);
            field.SetActorMotion("1", new(Velocity: new(0, -1.2f, 0), Acceleration: new(0, -9, 0), Integration: MotionIntegration.Explicit));
            field.AdvancePresentation();
            if (!Mathf.IsZeroApprox(field.Actors["1"].Position.Y) || !Mathf.IsEqualApprox(field.ActorMotion["1"].Velocity.Y, .6f)) throw new InvalidOperationException("Ground contact did not retain the explicit bounce velocity.");
            field.AdvancePresentation();
            if (!Mathf.IsEqualApprox(field.Actors["1"].Position.Y, .02f) || !Mathf.IsEqualApprox(field.ActorMotion["1"].Velocity.Y, .3f)) throw new InvalidOperationException("Bounce ascent applied gravity in the wrong order.");
            for (int tick = 0; tick < 60; tick++) field.AdvancePresentation();
            if (!Mathf.IsZeroApprox(field.Actors["1"].Position.Y) || !Mathf.IsZeroApprox(field.ActorMotion["1"].Velocity.Y)) throw new InvalidOperationException("Subgravity bounces did not settle on the ground.");
            field.ActorMotion.Remove("1"); field.ActorPhysics.Remove("1");
            GD.Print("FIELD_GROUND_RESTITUTION_CONTRACT_OK explicit_contact=1 bounce=1 settle=1");
            field.Actors["1"].Position=new(.2f,0,.1f);
            if(field.SetActorPosition("1",new(.1f,2,-.1f),relative:true)!=Error.Ok || !field.Actors["1"].Position.IsEqualApprox(new(.3f,2,0)))throw new InvalidOperationException("Relative actor placement lost its authoritative origin or world axes.");
            var terrainRig=new RigInstance { Actor="1",Player=new AnimationPlayer() };field.Actors["1"].AddChild(terrainRig);terrainRig.AddChild(terrainRig.Player);field.Rigs.Add("1",terrainRig);
            terrainRig.Motion.Deltas=[new(0,.05f,0)];terrainRig.Motion.Period=1;terrainRig.Motion.Loop=true;field.RigRootMotion.Add("1",terrainRig.Motion);
            field.Actors["1"].Position=new(.2f,.5f,.1f);field.AdvancePresentation();
            if(!Mathf.IsEqualApprox(field.Actors["1"].Position.Y,.55f))throw new InvalidOperationException("Animated rig altitude was clamped without a terrain-following request.");
            if(field.SetRigTerrainFollowing("1",true)!=Error.Ok)throw new InvalidOperationException("Rig terrain altitude was rejected.");
            for(int tick=0;tick<4;tick++)field.AdvancePresentation();
            if(!Mathf.IsZeroApprox(field.Actors["1"].Position.Y))throw new InvalidOperationException("Terrain altitude did not override root-motion height.");
            field.SetRigTerrainFollowing("1",false);field.AdvancePresentation();
            if(!Mathf.IsEqualApprox(field.Actors["1"].Position.Y,.05f))throw new InvalidOperationException("Releasing terrain altitude did not restore animated jump height.");
            field.RigRootMotion.Remove("1");
            // Camera-space actors keep their world placement, follow the camera, and receive field attachments in its frame.
            var cameraStart=field.Camera.Transform;field.Camera.Position=new(1,2,3);field.Camera.Rotation=new(0,.4f,0);
            var subject=field.Actors["1"];var restored=subject.Position;subject.Position=new(.5f,0,-.5f);var placed=subject.GlobalPosition;
            // A skin bound to the actor's own skeleton still finds it once the actor is moved under the camera.
            MeshInstance3D? skinned=null;foreach(var child in subject.GetChildren())if(child is MeshInstance3D meshChild){skinned=meshChild;break;}bool addedView=skinned==null;
            if(skinned==null){skinned=new MeshInstance3D();subject.AddChild(skinned);subject.MoveChild(skinned,0);}
            var heldSkin=skinned.Skin;var heldSkeleton=skinned.Skeleton;var bones=new Skeleton3D();subject.AddChild(bones);
            if(field.SetActorSkin("1",new Skin(),bones.GetPath())!=Error.Ok)throw new InvalidOperationException("The actor's skin was rejected.");
            if(field.SetActorCameraSpace("1",true)!=Error.Ok || subject.GetParent()!=field.Camera || !subject.GlobalPosition.IsEqualApprox(placed))throw new InvalidOperationException("Entering camera space moved the actor.");
            if(skinned.GetNodeOrNull(skinned.Skeleton)!=bones)throw new InvalidOperationException("A camera-space actor's skin lost its skeleton.");
            skinned.Skin=heldSkin;skinned.Skeleton=heldSkeleton;subject.RemoveChild(bones);bones.Free();if(addedView){subject.RemoveChild(skinned);skinned.Free();}
            field.Camera.Position+=Vector3.Up;
            if(!subject.GlobalPosition.IsEqualApprox(placed+Vector3.Up))throw new InvalidOperationException("A camera-space actor did not follow the camera.");
            if(field.AttachActor("1","0",new(0,.25f,0),follow:false)!=Error.Ok || !subject.GlobalPosition.IsEqualApprox(field.Actors["0"].GlobalPosition+new Vector3(0,.25f,0)) || field.AttachActor("1","0")!=Error.InvalidData)throw new InvalidOperationException("Camera-space attachment did not place the field point in the camera frame.");
            placed=subject.GlobalPosition;
            if(field.SetActorCameraSpace("1",false)!=Error.Ok || subject.GetParent()!=field.Geometry || !subject.GlobalPosition.IsEqualApprox(placed) || field.SetActorCameraSpace("missing",true)!=Error.DoesNotExist)throw new InvalidOperationException("Leaving camera space moved the actor or accepted a missing actor.");
            subject.Position=restored;field.Camera.Transform=cameraStart;
            GD.Print("FIELD_CAMERA_SPACE_CONTRACT_OK placement=1 follows_camera=1 skin=1 attachment_frame=1 return=1");
            // A second instance of the same model starts from the source's live node pose and root, not its own stance.
            var sourceBone=new Node3D{Name="Bone"};terrainRig.AddChild(sourceBone);sourceBone.Transform=new(new Basis(Vector3.Right,.3f),new(0,1,0));
            var copyRig=new RigInstance{Actor="0",Player=new AnimationPlayer()};field.Actors["0"].AddChild(copyRig);copyRig.AddChild(copyRig.Player);var copyBone=new Node3D{Name="Bone"};copyRig.AddChild(copyBone);field.Rigs.Add("0",copyRig);
            var sourceRoot=field.Actors["1"].Transform;var copyRoot=field.Actors["0"].Transform;bool hadSourceHeading=field.ActorHeadings.TryGetValue("1",out float sourceHeading),hadCopyHeading=field.ActorHeadings.TryGetValue("0",out float copyHeading);field.Actors["1"].Transform=new(new Basis(Vector3.Up,.7f),new(.4f,.1f,.2f));field.ActorHeadings["1"]=.7f;
            if(field.CopyRigPose("0","1")!=Error.Ok || copyBone.Transform!=sourceBone.Transform || field.Actors["0"].Transform!=field.Actors["1"].Transform || field.ActorHeadings["0"]!=.7f || field.CopyRigPose("0","0")!=Error.DoesNotExist)throw new InvalidOperationException("A copied rig lost the source pose, root or heading.");
            copyRig.Bank="other";if(field.CopyRigPose("0","1")!=Error.InvalidData)throw new InvalidOperationException("A different model accepted another rig's pose.");
            field.Rigs.Remove("0");copyRig.QueueFree();sourceBone.QueueFree();terrainRig.RemoveChild(sourceBone);field.Actors["1"].Transform=sourceRoot;field.Actors["0"].Transform=copyRoot;if(hadSourceHeading)field.ActorHeadings["1"]=sourceHeading;else field.ActorHeadings.Remove("1");if(hadCopyHeading)field.ActorHeadings["0"]=copyHeading;else field.ActorHeadings.Remove("0");
            GD.Print("FIELD_RIG_POSE_COPY_CONTRACT_OK nodes=1 root=1 heading=1 rejected_model=1");
            // Stepped node tracks over a playing clip, and the step period, groups and group wait of an authored shot.
            SteppedTrackContracts.Run(this);
            MirrorViewContracts.Run(this);
            SpriteRibbonContracts.Run(this);
            ShadowContracts.Run(this);
            PolarPlacementContracts.Run(this);
            ModelFragmentContracts.Run(this);
            GeometryTintContracts.RunOffsets(this);
            ScreenPolygonContracts.Run(this); OrderingTableContracts.Run(this); ScreenDrawnSpriteContracts.Run(this);
            if(DisplayServer.GetName()!="headless"){GeometryTintContracts.Run(this);await GeometryTintContracts.RunBackgrounds(this);await ScreenPolygonContracts.RunRendered(this);await OrderingTableContracts.RunRendered(this);}
            if(DisplayServer.GetName()!="headless"){await SpriteLayerContracts.Run(this);await SpriteDepthContracts.Run(this);await SpriteAnchorDepthContracts.Run(this);await SpriteLineContracts.Run(this);}
            var scaleStart=field.Actors["1"].Scale;
            if(field.SetActorScale("1",new Vector3(.5f,2,1.5f))!=Error.Ok || field.Actors["1"].Scale!=new Vector3(.5f,2,1.5f) || field.SetActorScale("1",new Vector3(float.NaN,1,1))!=Error.InvalidParameter || field.Actors["1"].Scale!=new Vector3(.5f,2,1.5f))throw new InvalidOperationException("Per-axis model scale was lost or accepted a non-finite axis.");
            field.Actors["1"].Scale=scaleStart;GD.Print("FIELD_AXIS_SCALE_CONTRACT_OK axes=1 invalid_preserves=1");
            // A sliding surface carries the grounded controlled body downhill, accelerating by half its own gravity to the surface's terminal speed.
            var slope=new FieldScene();AddChild(slope);slope.SetPhysicsProcess(false);
            var slopeLayer=Json.ParseString("""{"vertices":[[0,0,0],[4,0,0],[0,0,4],[4,0,4],[0,2,6],[4,2,6]],"triangles":[{"vertices":[0,1,2],"neighbours":[-1,1,-1]},{"vertices":[1,3,2],"neighbours":[-1,2,0]},{"vertices":[2,3,4],"neighbours":[1,3,-1],"slide_speed":1.5},{"vertices":[3,5,4],"neighbours":[-1,-1,2],"slide_speed":1.5}]}""").AsGodotDictionary();
            if(slope.LoadField(new(){["schema"]=1,["presentation_hz"]=30,["movement_classes"]=new GDictionary{["player"]=4,["actor"]=1},["models"]=new GArray(),["objects"]=Json.ParseString("""[{"id":0,"position":[2,0,5.5],"sprite":true,"grounded":true}]""").AsGodotArray(),["walkmeshes"]=new GArray{slopeLayer}},new())!=Error.Ok || slope.SetCharacter("0",definition,new(){["1"]=texture})!=Error.Ok || slope.AttachPlayer("0",slope.WalkmeshLayers[0])!=Error.Ok)throw new InvalidOperationException("Sliding surface fixture failed.");
            float slideStart=slope.Actors["0"].Position.Z,previousSlide=0,previousZ=slideStart;bool monotonic=true;
            for(int tick=0;tick<12 && slope.Actors["0"].Position.Z>4.05f;tick++)
            {
                slope.MoveActor(Vector3.Zero,1d/30);float z=slope.Actors["0"].Position.Z;
                monotonic&=z<=previousZ+.00001f && slope.PlayerSlideSpeed>=previousSlide && slope.PlayerSlideSpeed<=1.5f+.00001f;previousZ=z;previousSlide=slope.PlayerSlideSpeed;
            }
            if(!monotonic || previousZ>=slideStart-.05f || previousSlide<=0 || Math.Abs(slope.Actors["0"].Position.X-2)>.001f)throw new InvalidOperationException($"A sliding surface did not carry the body downhill: z={previousZ} speed={previousSlide}.");
            for(int tick=0;tick<90;tick++)slope.MoveActor(Vector3.Zero,1d/30);
            float restZ=slope.Actors["0"].Position.Z;slope.MoveActor(Vector3.Zero,1d/30);
            if(restZ>4.001f || slope.PlayerSlideSpeed!=0 || slope.Actors["0"].Position.Z!=restZ || !Mathf.IsZeroApprox(slope.Actors["0"].Position.Y))throw new InvalidOperationException($"The body kept sliding on level ground: z={restZ} speed={slope.PlayerSlideSpeed}.");
            slope.QueueFree();GD.Print("FIELD_SLIDING_SURFACE_CONTRACT_OK downhill=1 accelerates=1 terminal=1 rests_on_level=1");
            // The controlled body stands on a collision-surface actor's model, moves with it and turns with a carrying one.
            var deck=new FieldScene();AddChild(deck);deck.SetPhysicsProcess(false);
            var deckDocument=Json.ParseString("""{"schema":1,"presentation_hz":30,"objects":[{"id":0,"position":[37,0,-40],"sprite":true},{"id":1,"model":0,"position":[40,-0.3,-40]}],"walkmeshes":[{"vertices":[[-100,0,-100],[100,0,-100],[100,0,100],[-100,0,100]],"triangles":[{"vertices":[0,2,1]},{"vertices":[0,3,2]}]}],"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[-2,0.5,-2],[2,0.5,-2],[2,0.5,2],[-2,0.5,-2],[2,0.5,2],[-2,0.5,2]],"uv":[[0,0],[0,0],[0,0],[0,0],[0,0],[0,0]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}]}""").AsGodotDictionary();
            if(deck.LoadField(deckDocument,new())!=Error.Ok || deck.SetCharacter("0",definition,new(){["1"]=texture})!=Error.Ok || deck.AttachPlayer("0",deck.WalkmeshLayers[0],0)!=Error.Ok)throw new InvalidOperationException("Carrying surface fixture failed.");
            var rider=deck.Actors["0"];var plate=deck.Actors["1"];const double deckTick=1d/30;
            void PlaceRider(float x){deck.SetActorPosition("0",new(x,0,-40));deck.PlayerTriangle=0;deck.MoveActor(Vector3.Zero,deckTick);}
            void WalkRider(Vector3 direction,int ticks){for(int tick=0;tick<ticks;tick++)deck.MoveActor(direction,deckTick);}
            void LiftPlate(float top){var position=plate.Position;position.Y=top-.5f;deck.SetActorPosition("1",position);}
            WalkRider(Vector3.Right,60);
            if(Math.Abs(rider.Position.X-42)>.002f || rider.Position.Y!=0 || deck.PlayerSupport!="")throw new InvalidOperationException($"A model that is not a collision surface changed the walk: {rider.Position}.");
            if(deck.SetActorCollisionSurface("1",true,true)!=Error.Ok || deck.SetActorCollisionSurface("missing",true)!=Error.DoesNotExist || !deck.ActorCarrySurfaces.Contains("1"))throw new InvalidOperationException("Collision surface options were lost or accepted a missing actor.");
            LiftPlate(1);PlaceRider(37);WalkRider(Vector3.Right,60);
            if(rider.Position.X>=38 || rider.Position.X<37.9f || rider.Position.Y!=0)throw new InvalidOperationException($"A surface above the step did not stop the body at its edge: {rider.Position}.");
            LiftPlate(4.5f);WalkRider(Vector3.Right,60);
            if(rider.Position.X<42 || rider.Position.Y!=0 || deck.PlayerSupport!="")throw new InvalidOperationException($"The body did not pass under a surface above its head: {rider.Position}.");
            LiftPlate(.2f);PlaceRider(37);WalkRider(Vector3.Right,24);
            if(Math.Abs(rider.Position.X-39)>.002f || Math.Abs(rider.Position.Y-.2f)>.002f || deck.PlayerSupport!="1")throw new InvalidOperationException($"The body did not step onto the surface: {rider.Position}.");
            float riderHeading=deck.ActorHeadings.GetValueOrDefault("0");
            deck.RotateActor("1",Vector3.Axis.Y,Mathf.Pi/2,relative:false);deck.MoveActor(Vector3.Zero,deckTick);
            if(!rider.Position.IsEqualApprox(new(40,.2f,-39)) || deck.ActorHeadings.GetValueOrDefault("0")!=riderHeading)throw new InvalidOperationException($"A quarter turn did not carry the body about the surface origin: {rider.Position}.");
            float radiusError=0;
            for(int step=0;step<128;step++){deck.RotateActor("1",Vector3.Axis.Y,Mathf.Tau/128);deck.MoveActor(Vector3.Zero,deckTick);radiusError=Math.Max(radiusError,Math.Abs(new Vector2(rider.Position.X-40,rider.Position.Z+40).Length()-1));}
            if(radiusError>.002f || rider.Position.DistanceTo(new(40,.2f,-39))>.01f || deck.PlayerSupport!="1")throw new InvalidOperationException($"A full turn drifted the body: {rider.Position} radius error {radiusError}.");
            var riderRest=rider.Position;deck.SetActorPosition("1",plate.Position+new Vector3(.5f,.3f,-.25f));deck.MoveActor(Vector3.Zero,deckTick);
            if(!rider.Position.IsEqualApprox(riderRest+new Vector3(.5f,.3f,-.25f)))throw new InvalidOperationException($"A moving surface left the body behind: {rider.Position}.");
            deck.SetActorPosition("1",new(40,-.3f,-40));deck.MoveActor(Vector3.Zero,deckTick);
            deck.SetActorCollisionSurface("1",null,false);riderRest=rider.Position;deck.RotateActor("1",Vector3.Axis.Y,.7f);deck.MoveActor(Vector3.Zero,deckTick);
            if(!rider.Position.IsEqualApprox(riderRest) || deck.PlayerSupport!="1" || !deck.ActorCollisionSurfaces.Contains("1"))throw new InvalidOperationException($"A surface that does not carry turned its rider: {rider.Position}.");
            deck.SetActorCollisionSurface("1",null,true);
            LiftPlate(.1f);deck.MoveActor(Vector3.Zero,deckTick);deck.MoveActor(Vector3.Zero,deckTick);riderRest=rider.Position;deck.RotateActor("1",Vector3.Axis.Y,.7f);deck.MoveActor(Vector3.Zero,deckTick);
            if(Math.Abs(rider.Position.Y-.1f)>.002f || deck.PlayerSupport!="" || !rider.Position.IsEqualApprox(riderRest))throw new InvalidOperationException($"A surface level with the walk surface carried the body: {rider.Position}.");
            LiftPlate(.6f);PlaceRider(36.6f);WalkRider(Vector3.Right,30);
            if(rider.Position.X>=38 || rider.Position.Y!=0)throw new InvalidOperationException($"The body climbed a surface above its step: {rider.Position}.");
            PlaceRider(36.6f);deck.MoveActor(Vector3.Right,deckTick,jump:true);float riderPeak=0;
            for(int tick=0;tick<90 && deck.PlayerJump.Active;tick++){deck.MoveActor(Vector3.Right,deckTick);riderPeak=Math.Max(riderPeak,rider.Position.Y);}
            deck.MoveActor(Vector3.Zero,deckTick);
            if(deck.PlayerJump.Active || riderPeak<=.6f || Math.Abs(rider.Position.Y-.6f)>.002f || rider.Position.X<=38 || deck.PlayerSupport!="1")throw new InvalidOperationException($"A jump did not land on the surface: {rider.Position} peak {riderPeak}.");
            long deckBytes=0;
            for(int stage=0;stage<2;stage++)
            {
                long deckStart=GC.GetAllocatedBytesForCurrentThread();
                for(int repeat=0;repeat<4096;repeat++){deck.RotateActor("1",Vector3.Axis.Y,.001f);deck.MoveActor(Vector3.Zero,deckTick);}
                deckBytes=GC.GetAllocatedBytesForCurrentThread()-deckStart;
            }
            if(deckBytes!=0 || deck.PlayerSupport!="1")throw new InvalidOperationException($"Carrying the body allocates: {deckBytes}.");
            // The surface is the model: switching the body's own collision off keeps it, an inactive actor has none.
            deck.ActorPhysics["1"]=new ActorPhysicsState { Collision=false };deck.MoveActor(Vector3.Zero,deckTick);
            if(deck.PlayerSupport!="1" || Math.Abs(rider.Position.Y-.6f)>.002f)throw new InvalidOperationException($"A surface without body collision dropped the body: {rider.Position}.");
            deck.ActorPhysics["1"]=new InactiveSurface();deck.MoveActor(Vector3.Zero,deckTick);
            if(deck.PlayerSupport!="" || rider.Position.Y!=0)throw new InvalidOperationException($"An inactive actor's surface kept the body: {rider.Position}.");
            PlaceRider(36.6f);WalkRider(Vector3.Right,60);
            if(rider.Position.X<=38.5f || rider.Position.Y!=0)throw new InvalidOperationException($"An inactive actor's surface stopped the body: {rider.Position}.");
            deck.ActorPhysics.Remove("1");PlaceRider(36.6f);deck.MoveActor(Vector3.Right,deckTick,jump:true);
            for(int tick=0;tick<90 && deck.PlayerJump.Active;tick++)deck.MoveActor(Vector3.Right,deckTick);
            deck.MoveActor(Vector3.Zero,deckTick);
            if(deck.PlayerSupport!="1")throw new InvalidOperationException($"The restored surface did not take the body: {rider.Position}.");
            deck.SetActorCollisionSurface("1",false,false);deck.MoveActor(Vector3.Zero,deckTick);
            if(deck.PlayerSupport!="" || rider.Position.Y!=0 || deck.ActorCarrySurfaces.Contains("1"))throw new InvalidOperationException($"A cleared surface kept the body: {rider.Position}.");
            deck.QueueFree();GD.Print($"FIELD_SURFACE_CARRY_CONTRACT_OK runtime_bytes={deckBytes} blocked=1 pass_under=1 step_on=1 turn=1 radius=1 travel=1 plain_surface=1 flush=1 jump_landing=1 cleared=1 body_collision_independent=1 inactive_surface=1");
            // A pushing triangle carries every body on it: grounded bodies on triangle 0 (+X), jumping bodies over triangle 1 (+Z).
            var belt=new FieldScene();AddChild(belt);belt.SetPhysicsProcess(false);
            var beltDocument=Json.ParseString("""{"schema":1,"presentation_hz":30,"objects":[{"id":0,"position":[37,0,-40],"sprite":true},{"id":1,"model":0,"position":[40,-0.3,-40]},{"id":2,"position":[60,0,-20],"sprite":true},{"id":3,"position":[-40,0,40],"sprite":true},{"id":4,"position":[70,0,-20],"sprite":true},{"id":5,"position":[80,0,-20],"sprite":true}],"walkmeshes":[{"vertices":[[-100,0,-100],[100,0,-100],[100,0,100],[-100,0,100]],"triangles":[{"vertices":[0,2,1],"surface_push":{"speed":1.5,"heading":1.5707963267948966,"grounded":true,"airborne":false}},{"vertices":[0,3,2],"surface_push":{"speed":1.5,"heading":0,"grounded":false,"airborne":true}}]}],"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[-2,0.5,-2],[2,0.5,-2],[2,0.5,2],[-2,0.5,-2],[2,0.5,2],[-2,0.5,2]],"uv":[[0,0],[0,0],[0,0],[0,0],[0,0],[0,0]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}]}""").AsGodotDictionary();
            if(belt.LoadField(beltDocument,new())!=Error.Ok || belt.SetCharacter("0",definition,new(){["1"]=texture})!=Error.Ok || belt.AttachPlayer("0",belt.WalkmeshLayers[0],0)!=Error.Ok)throw new InvalidOperationException("Pushing surface fixture failed.");
            foreach(string bystander in new[]{"2","3","4"})if(belt.PrepareActorMovement(bystander)!=Error.Ok)throw new InvalidOperationException("Pushing surface bystander failed.");
            belt.ActorPhysics["4"]=new UnpushedBody();
            var walker=belt.Actors["0"];const double beltTick=1d/30;
            belt.EventControlledInput=true;belt.ControlEnabled=true;belt.SetCameraScriptMode(true);
            void BeltTicks(int count){for(int tick=0;tick<count;tick++)belt.AdvancePresentation();}
            void PlaceWalker(Vector3 position,int triangle){belt.SetActorPosition("0",position);belt.PlayerTriangle=triangle;}
            bool BeltNear(float left,float right)=>Math.Abs(left-right)<.002f;
            BeltTicks(30);
            if(!BeltNear(walker.Position.X,38.5f) || !BeltNear(walker.Position.Z,-40))throw new InvalidOperationException($"A pushing triangle did not carry the controlled body once per tick: {walker.Position}.");
            if(!BeltNear(belt.Actors["2"].Position.X,61.5f) || !BeltNear(belt.Actors["2"].Position.Z,-20))throw new InvalidOperationException($"A pushing triangle did not carry a standing bystander: {belt.Actors["2"].Position}.");
            if(!belt.Actors["3"].Position.IsEqualApprox(new(-40,0,40)))throw new InvalidOperationException($"A triangle that pushes jumping bodies carried a standing one: {belt.Actors["3"].Position}.");
            if(!belt.Actors["4"].Position.IsEqualApprox(new(70,0,-20)) || !belt.Actors["5"].Position.IsEqualApprox(new(80,0,-20)))throw new InvalidOperationException("A body that opted out, or one without a physics owner, was pushed.");
            // The scene still carries the controlled body while its input is locked.
            belt.ControlEnabled=false;PlaceWalker(new(37,0,-40),0);BeltTicks(30);belt.ControlEnabled=true;
            if(!BeltNear(walker.Position.X,38.5f))throw new InvalidOperationException($"A locked controlled body was not carried: {walker.Position}.");
            // A travelling body keeps its authored motion.
            belt.SetActorPosition("2",new(60,0,-20));
            if(belt.TravelActor("2",new(new Vector3(60,0,-10),Ticks:30))!=Error.Ok)throw new InvalidOperationException("Pushing surface travel failed.");
            BeltTicks(30);
            if(!BeltNear(belt.Actors["2"].Position.X,60) || !BeltNear(belt.Actors["2"].Position.Z,-10))throw new InvalidOperationException($"A pushing triangle bent an authored travel: {belt.Actors["2"].Position}.");
            // Scene scale and heading offset apply to every body.
            belt.SurfacePushScale=.5f;belt.SurfacePushHeading=Mathf.Pi/2;PlaceWalker(new(37,0,-40),0);belt.SetActorPosition("2",new(60,0,-20));BeltTicks(30);
            if(!BeltNear(walker.Position.Z,-40.75f) || !BeltNear(walker.Position.X,37) || !BeltNear(belt.Actors["2"].Position.Z,-20.75f))throw new InvalidOperationException($"The scene scale or heading offset missed a body: {walker.Position} {belt.Actors["2"].Position}.");
            belt.SurfacePushScale=1;belt.SurfacePushHeading=0;
            // An open dialogue holds the controlled body's input unless the game's own rule decides (DialoguesHoldPlayer off).
            belt.SurfacePushScale=0;PlaceWalker(new(37,0,-40),0);
            if(belt.OpenDialogue("9",new DialogueMessage("held"),DialogueStyle.Default)!=Error.Ok)throw new InvalidOperationException("Hold fixture dialogue failed.");
            belt.SetActorControlInput("0",new(1,0));BeltTicks(1);
            if(!BeltNear(walker.Position.X,37))throw new InvalidOperationException($"An open dialogue did not hold the controlled body: {walker.Position}.");
            belt.DialoguesHoldPlayer=false;belt.SetActorControlInput("0",new(1,0));BeltTicks(1);
            if(BeltNear(walker.Position.X,37))throw new InvalidOperationException("With DialoguesHoldPlayer off an open dialogue still held the controlled body.");
            belt.DialoguesHoldPlayer=true;belt.CloseDialogue("9");belt.SurfacePushScale=1;
            GD.Print("FIELD_DIALOGUE_HOLD_CONTRACT_OK held=1 released=1");
            // A jumping body is carried only by a triangle that pushes jumping bodies.
            PlaceWalker(new(37,0,-40),0);belt.MoveActor(Vector3.Zero,beltTick,jump:true);float jumpStart=walker.Position.X;int airTicks=0;
            while(belt.PlayerJump.Active && airTicks<120){belt.MoveActor(Vector3.Zero,beltTick);airTicks++;}
            if(airTicks<4 || belt.PlayerJump.Active || !BeltNear(walker.Position.X,37) || jumpStart!=37)throw new InvalidOperationException($"A grounded push carried a jumping body: {walker.Position} after {airTicks} ticks.");
            PlaceWalker(new(-40,0,40),1);for(int tick=0;tick<30;tick++)belt.MoveActor(Vector3.Zero,beltTick);
            if(!walker.Position.IsEqualApprox(new(-40,0,40)))throw new InvalidOperationException($"An airborne push carried a standing body: {walker.Position}.");
            belt.MoveActor(Vector3.Zero,beltTick,jump:true);int carriedTicks=1;
            while(belt.PlayerJump.Active && carriedTicks<120){belt.MoveActor(Vector3.Zero,beltTick);carriedTicks++;}
            float airborneCarry=walker.Position.Z-40;
            if(belt.PlayerJump.Active || airborneCarry<.05f*(carriedTicks-2) || airborneCarry>.05f*carriedTicks+.002f || !BeltNear(walker.Position.X,-40) || walker.Position.Y!=0)throw new InvalidOperationException($"An airborne push did not carry the jumping body: {walker.Position} after {carriedTicks} ticks.");
            // A body standing on another actor's collision surface is not on the walk surface.
            if(belt.SetActorCollisionSurface("1",true,false)!=Error.Ok)throw new InvalidOperationException("Pushing surface plate failed.");
            belt.SetActorPosition("1",new(40,-.3f,-40));PlaceWalker(new(37,0,-40),0);for(int tick=0;tick<24;tick++)belt.MoveActor(Vector3.Right,beltTick);
            if(belt.PlayerSupport!="1" || walker.Position.X<=38)throw new InvalidOperationException($"The body did not step onto the plate over the pushing triangle: {walker.Position}.");
            var onPlate=walker.Position;for(int tick=0;tick<30;tick++)belt.MoveActor(Vector3.Zero,beltTick);BeltTicks(30);
            if(!walker.Position.IsEqualApprox(onPlate) || belt.PlayerSupport!="1")throw new InvalidOperationException($"A pushing triangle carried a body standing on another actor: {walker.Position}.");
            belt.SetActorCollisionSurface("1",false,false);belt.MoveActor(Vector3.Zero,beltTick);var offPlate=walker.Position;for(int tick=0;tick<30;tick++)belt.MoveActor(Vector3.Zero,beltTick);
            if(belt.PlayerSupport!="" || !BeltNear(walker.Position.X-offPlate.X,1.5f))throw new InvalidOperationException($"The push did not resume once the body left the plate: {walker.Position}.");
            long beltBytes=0;
            for(int stage=0;stage<2;stage++)
            {
                PlaceWalker(new(37,0,-40),0);belt.SetActorPosition("2",new(60,0,-20));
                long beltStart=GC.GetAllocatedBytesForCurrentThread();
                for(int repeat=0;repeat<1024;repeat++)belt.AdvancePresentation();
                beltBytes=GC.GetAllocatedBytesForCurrentThread()-beltStart;
            }
            if(beltBytes!=0)throw new InvalidOperationException($"Pushing bodies allocates: {beltBytes}.");
            belt.QueueFree();GD.Print($"FIELD_SURFACE_PUSH_CONTRACT_OK runtime_bytes={beltBytes} controlled=1 bystander=1 locked_player=1 travel_kept=1 opt_out=1 scale_heading=1 grounded_only=1 airborne_only=1 standing_on_actor_exempt=1 resumes=1");
            if (field.PrepareRigRibbon("1", 0, 9, out var ribbon) != Error.Ok || ribbon == null) throw new InvalidOperationException("Native ribbon storage did not prepare.");
            if (ribbon.Start(terrainRig, Vector3.Zero, Vector3.Up, Colors.Red, Colors.Black, 1, 8, 2, 6) != Error.Ok) throw new InvalidOperationException("Native ribbon did not start.");
            for (int tick = 0; tick < 24; tick++) { terrainRig.Position += Vector3.Right * .01f; field.AdvancePresentation(); }
            if (ribbon.LiveSegments is < 1 or > 8) throw new InvalidOperationException("Ribbon did not retain its bounded sample history.");
            int trailBeforePause = ribbon.LiveSegments; field.PauseActorClock(2); field.AdvancePresentation(); field.AdvancePresentation();
            if (ribbon.LiveSegments != trailBeforePause) throw new InvalidOperationException("A paused actor clock advanced its ribbon.");
            ribbon.Stop(); for (int tick = 0; tick < 20; tick++) field.AdvancePresentation();
            if (ribbon.LiveSegments != 0) throw new InvalidOperationException("Stopped ribbon segments did not expire.");
            if (ribbon.Prepare(17) != Error.Ok || ribbon.Start(terrainRig, Vector3.Zero, Vector3.Up, Colors.Red, Colors.Black, 1, 8, 1, 6, 2) != Error.Ok) throw new InvalidOperationException("Independent ribbon sampling and fade clocks did not prepare.");
            for (int tick = 0; tick < 32; tick++) { terrainRig.Position += Vector3.Right * .01f; field.AdvancePresentation(); }
            if (ribbon.LiveSegments is < 9 or > 16) throw new InvalidOperationException("Ribbon emission accidentally inherited the slower fade clock.");
            long ribbonBytes = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 512; tick++) { terrainRig.Position += Vector3.Right * .01f; field.AdvancePresentation(); }
            ribbonBytes = GC.GetAllocatedBytesForCurrentThread() - ribbonBytes;
            if (ribbonBytes != 0) throw new InvalidOperationException("Native ribbon allocated during steady playback: " + ribbonBytes);
            ribbon.Clear(); if (ribbon.LiveSegments != 0 || ribbon.Emitting) throw new InvalidOperationException("Ribbon clearing retained playback.");
            if (ribbon.Start(terrainRig, Vector3.Zero, Vector3.Up, new Color(223/255f,32/255f,64/255f), new Color(255/255f,60/255f,11/255f), 1, 8, 1, 6) != Error.Ok) throw new InvalidOperationException("Quantized ribbon colour was rejected.");
            ribbon.Advance(0); ribbon.Advance(1); ribbon.Advance(2);
            Color fixedTint = ribbon.GetChild<MeshInstance3D>(0).GetInstanceShaderParameter("tint").AsColor();
            if (!Mathf.IsEqualApprox(fixedTint.R,227/255f) || !Mathf.IsEqualApprox(fixedTint.G,35/255f) || !Mathf.IsEqualApprox(fixedTint.B,57/255f)) throw new InvalidOperationException("Ribbon colour did not preserve signed fixed-point increments and integer channel truncation.");
            ribbon.Clear();
            // Screen-space strips keep each sample's screen position when the camera moves afterwards.
            if (ribbon.GetViewport().GetCamera3D() is not { } screenCamera) throw new InvalidOperationException("Screen ribbon fixture has no camera.");
            var savedCamera = screenCamera.GlobalTransform;
            if (ribbon.Start(terrainRig, Vector3.Zero, Vector3.Up, Colors.Red, Colors.Black, 1, 8, 1, -1, 0, true) != Error.Ok) throw new InvalidOperationException("Screen ribbon did not start.");
            ribbon.Advance(0); terrainRig.GlobalPosition += Vector3.Right * .5f; ribbon.Advance(1);
            Vector3 screenSample = screenCamera.GlobalTransform.AffineInverse() * terrainRig.ToGlobal(Vector3.Up);
            MeshInstance3D? screenSegment = null; foreach (var child in ribbon.GetChildren()) if (child is MeshInstance3D { Visible: true } mesh) screenSegment = mesh;
            var screenCorners = (Vector3[])screenSegment!.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex];
            ribbon.Stop(); screenCamera.GlobalTransform = savedCamera.Translated(new Vector3(2, 1, -1)).RotatedLocal(Vector3.Up, .3f); ribbon.Advance(2);
            Vector3 screenLater = screenCamera.GlobalTransform.AffineInverse() * (ribbon.GlobalTransform * screenCorners[3]); screenCamera.GlobalTransform = savedCamera;
            if (screenSample.DistanceTo(screenLater) > .001f) throw new InvalidOperationException($"Screen ribbon samples followed the world instead of the screen: {screenSample} vs {screenLater}.");
            if (ribbon.Start(terrainRig, Vector3.Zero, Vector3.Up, Colors.Red, Colors.Black, 1, 8, 1) != Error.Busy) throw new InvalidOperationException("A fading screen strip accepted a world restart.");
            ribbon.Clear(); ribbon.Advance(3);
            GD.Print("FIELD_RIG_RIBBON_CONTRACT_OK bounded_history=1 source_clock=1 independent_fade_clock=1 pause=1 fade_after_stop=1 reuse=1 fixed_point_color=1 screen_space=1 runtime_bytes=" + ribbonBytes);
            var ribbonViewport = new SubViewport { Size = new(256, 256), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(ribbonViewport);
            var ribbonCamera = new Camera3D { Position = new(0, .5f, 4), Projection = Camera3D.ProjectionType.Orthogonal, Size = 4,
                Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black } };
            ribbonViewport.AddChild(ribbonCamera); ribbonCamera.Current = true;
            var ribbonAnchor = new Node3D { Position = new(-.75f, 0, 0) }; ribbonViewport.AddChild(ribbonAnchor);
            var visibleRibbon = new RigRibbon(); ribbonAnchor.AddChild(visibleRibbon);
            if (visibleRibbon.Prepare(9) != Error.Ok || visibleRibbon.Start(ribbonAnchor, Vector3.Zero, Vector3.Up, Colors.Red, Colors.Black, 1, 8, 1) != Error.Ok) throw new InvalidOperationException("Rendered ribbon fixture did not prepare.");
            for (int tick = 0; tick < 7; tick++) { ribbonAnchor.Position += Vector3.Right * .2f; visibleRibbon.Advance(tick); }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using (var ribbonImage = ribbonViewport.GetTexture().GetImage())
            {
                int litPixels = 0;
                for (int y = 0; y < ribbonImage.GetHeight(); y++)
                    for (int x = 0; x < ribbonImage.GetWidth(); x++)
                    {
                        var pixel = ribbonImage.GetPixel(x, y); if (pixel.R > .05f && pixel.R > pixel.G * 2) litPixels++;
                    }
                if (litPixels < 100) throw new InvalidOperationException("Prepared ribbon vertex buffers did not produce visible GPU geometry: " + litPixels);
                GD.Print("FIELD_RIG_RIBBON_RENDER_CONTRACT_OK red_pixels=" + litPixels + " dynamic_vertex_upload=1");
            }
            ribbonViewport.Free();

            field.RigRootMotion.Remove("1");field.Rigs.Remove("1");terrainRig.Free();
            GD.Print("FIELD_RIG_ALTITUDE_CONTRACT_OK terrain_after_root_motion=1 animated_jump=1 same_actor_owner=1");

            var modeled = new FieldScene(); AddChild(modeled); modeled.SetPhysicsProcess(false);
            using (var modeledDocument = Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[0,0,0],[1,0,0],[0,1,0]],"normals":[[0,0,1],[0,0,1],[0,0,1]],"uv":[[0,0],[1,0],[0,1]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]],"unshaded":true}]}]}],"objects":[{"id":0,"model":0,"position":[0,0,0]},{"id":1,"model":0,"position":[0,0,0]},{"id":2,"model":-1,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary())
            using (var modeledTextures = new Godot.Collections.Dictionary())
                if (modeled.LoadField(modeledDocument,modeledTextures)!=Error.Ok) throw new InvalidOperationException("Native model appearance geometry did not load.");
            var replacement=new ArrayMesh(); replacement.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,modeled.ModelMeshes[0].SurfaceGetArrays(0)); replacement.SurfaceSetMaterial(0,(Material)modeled.ModelMeshes[0].SurfaceGetMaterial(0).Duplicate());
            if (modeled.ReplaceModelMesh("1",replacement)!=Error.Ok || modeled.ReplaceModelMesh("2",replacement)!=Error.DoesNotExist) throw new InvalidOperationException("A model mesh was not replaced before its appearance was prepared.");
            if (modeled.PrepareModelStyle("0",out var firstModel)!=Error.Ok || modeled.PrepareModelStyle("1",out var secondModel)!=Error.Ok || modeled.PrepareModelStyle("2",out var controllerModel)!=Error.Ok || firstModel==null || secondModel==null || controllerModel==null) throw new InvalidOperationException("Native model appearance owners did not prepare.");
            if (secondModel.Mesh!=replacement || modeled.ReplaceModelMesh("1",modeled.ModelMeshes[0])!=Error.Busy || secondModel.Mesh!=replacement) throw new InvalidOperationException("A prepared model's mesh was replaced, or its replacement was not drawn.");
            GD.Print("FIELD_MODEL_MESH_REPLACE_CONTRACT_OK before_appearance=1 prepared_refused=1");
            var redModel=new SpriteStyle { Color=new(1,.25,.5,1),Blend="add",Scale=2,AngleY=.3f };
            if(modeled.ApplyModelStyle(firstModel,redModel)!=Error.Ok || firstModel.AppearanceMaterials[0]==secondModel.AppearanceMaterials[0] || secondModel.AppearanceMaterials[0].AlbedoColor!=Colors.White || !Mathf.IsEqualApprox(firstModel.AppearanceMaterials[0].AlbedoColor.G,.25f)) throw new InvalidOperationException("Model appearance mutated another instance's material.");
            var zeroModel=new SpriteStyle { Scale=0 }; var rotateModel=new SpriteStyle { AngleDelta=.2f };var restoreModel=new SpriteStyle { Scale=-1 };
            modeled.ApplyModelStyle(firstModel,zeroModel);modeled.ApplyModelStyle(firstModel,rotateModel);modeled.ApplyModelStyle(firstModel,restoreModel);
            if(!Mathf.IsEqualApprox(firstModel.Angles.Z,.2f) || firstModel.Scale!=Vector3.One*-1)throw new InvalidOperationException("A signed or zero model scale lost its owned rotation.");
            modeled.ApplyModelStyle(firstModel,new SpriteStyle {TransformMirror=true});
            var inheritedModel=new SpriteStyle {FacingFromActor="0",ScaleFromActor="0",AngleFromActor="0",MirrorAngle=true,AngleDelta=.25f,ScaleXDelta=.5f };
            if(modeled.ApplyModelStyle(controllerModel,inheritedModel)!=Error.Ok || !Mathf.IsEqualApprox(controllerModel.Angles.Z,-.05f) || !Mathf.IsEqualApprox(controllerModel.Scale.X,-.5f))throw new InvalidOperationException("A non-drawing model controller lost inherited appearance or mirroring.");
            var invalidModel=new SpriteStyle { Scale=float.NaN };var beforeModel=firstModel.Transform;
            if(modeled.ApplyModelStyle(firstModel,invalidModel)!=Error.InvalidData || firstModel.Transform!=beforeModel)throw new InvalidOperationException("Invalid model appearance changed its actual pose.");
            for(int warm=0;warm<32;warm++)modeled.ApplyModelStyle(firstModel,redModel);
            long modelBytes=GC.GetAllocatedBytesForCurrentThread();
            for(int tick=0;tick<4096;tick++)
            {
                modeled.ApplyModelStyle(firstModel,redModel);modeled.ApplyModelStyle(secondModel,inheritedModel);
            }
            modelBytes=GC.GetAllocatedBytesForCurrentThread()-modelBytes;
            if(modelBytes!=0)throw new InvalidOperationException("Native model appearance allocated: "+modelBytes);
            GD.Print("FIELD_MODEL_APPEARANCE_CONTRACT_OK runtime_bytes="+modelBytes+" isolated_materials=1 signed_scale=1 zero_scale_rotation=1 inherited_pose=1 non_drawing_controller=1 invalid_preservation=1");
            if(modeled.PreparePointLight("2")!=Error.Ok || modeled.SetPointLight("2",true,Colors.Red,4)!=Error.Ok)throw new InvalidOperationException("An actor-owned point light did not prepare.");
            var pointLight=modeled.Actors["2"].GetNode<OmniLight3D>("PointLight");
            if(!pointLight.Visible || pointLight.LightColor!=Colors.Red || pointLight.OmniRange!=4 || modeled.SetPointLight("2",false,Colors.White,float.NaN)!=Error.InvalidParameter || !pointLight.Visible)throw new InvalidOperationException("Point-light validation changed the live light.");
            if(modeled.RemoveActor("2")!=Error.Ok || modeled.SetPointLight("2",true,Colors.White,2)!=Error.DoesNotExist)throw new InvalidOperationException("Point light outlived its actor.");
            GD.Print("FIELD_POINT_LIGHT_CONTRACT_OK owned_node=1 invalid_preservation=1 actor_retirement=1");
            var motionStep=new SpriteStyle { ScaleXDelta=-.25f,ScaleYDelta=-.25f,ScaleZDelta=-.25f,AngleDelta=.1f };
            modeled.ApplyModelStyle(firstModel,new SpriteStyle { Scale=1,Angle=0 });
            var motionColor=firstModel.AppearanceMaterials[0].AlbedoColor;
            if(firstModel.StartMotion(motionStep,4,2,modeled.ActorPresentationTick)!=Error.Ok || firstModel.DrawingScale!=Vector3.One)throw new InvalidOperationException("Model motion stepped before the source clock.");
            if(firstModel.StartMotion(motionStep,0,1,modeled.ActorPresentationTick)!=Error.InvalidData || firstModel.MotionRemaining!=4)throw new InvalidOperationException("An empty model motion replaced the running motion.");
            modeled.AdvancePresentation();
            if(firstModel.MotionRemaining!=3 || !Mathf.IsEqualApprox(firstModel.DrawingScale.X,.75f))throw new InvalidOperationException("Model motion lost its first source sample.");
            modeled.PauseActorClock(3);
            for(int tick=0;tick<3;tick++)modeled.AdvancePresentation();
            if(firstModel.MotionRemaining!=3)throw new InvalidOperationException("Model motion ignored an actor clock pause.");
            modeled.AdvancePresentation();
            if(firstModel.MotionRemaining!=3)throw new InvalidOperationException("Model motion ignored its sample period.");
            for(int tick=0;tick<5;tick++)modeled.AdvancePresentation();
            if(firstModel.MotionRemaining!=0 || !Mathf.IsZeroApprox(firstModel.DrawingScale.X) || !Mathf.IsEqualApprox(firstModel.Angles.Z,.4f))throw new InvalidOperationException("Model motion lost a signed-scale or rotation sample.");
            if(firstModel.AppearanceMaterials[0].AlbedoColor!=motionColor)throw new InvalidOperationException("Geometry-only model motion changed its material tint.");
            firstModel.StartMotion(motionStep,100,1,modeled.ActorPresentationTick);
            modeled.ApplyCharacterCue(new CharacterCue { Kind=CharacterCueKind.Retire,Actor="0" });modeled.AdvancePresentation();
            if(firstModel.MotionRemaining!=0 || !Mathf.IsZeroApprox(firstModel.DrawingScale.X))throw new InvalidOperationException("Retired model motion kept executing.");
            firstModel.StartMotion(motionStep,4096,1,modeled.ActorPresentationTick);
            for(int warm=0;warm<32;warm++)modeled.AdvancePresentation();
            long motionBytes=GC.GetAllocatedBytesForCurrentThread();
            for(int tick=0;tick<2048;tick++)modeled.AdvancePresentation();
            motionBytes=GC.GetAllocatedBytesForCurrentThread()-motionBytes;
            if(motionBytes!=0)throw new InvalidOperationException("Native model motion allocated: "+motionBytes);
            GD.Print("FIELD_MODEL_MOTION_CONTRACT_OK runtime_bytes="+motionBytes+" source_period=1 pause=1 retire=1 signed_scale=1 rotation=1 geometry_only=1");
            modeled.Free();
            field.ControlEnabled = true; field.Actors["1"].Visible = false;
            for (int tick = 0; tick < 90; tick++) field.MoveActor(Vector3.Right, 1.0 / 30);
            if (field.Actors["0"].Position.X > 1.00001f) throw new InvalidOperationException("Walking climbed a jump-only surface.");
            field.Actors["0"].Visible = false; field.Actors["1"].Visible = true;
            for (int tick = 0; tick < 90; tick++) field.MoveActor(Vector3.Right, 1.0 / 30, "1");
            if (field.Actors["1"].Position.X > 1.00001f) throw new InvalidOperationException("NPC steering bypassed its material mask.");
            field.Actors["0"].Visible = true; field.Actors["1"].Visible = false; Vector3? reference = null;
            foreach (int rate in new[] { 30, 60, 120, 240 })
            {
                field.Actors["0"].Position = new(.2f, 0, .1f); field.PlayerTriangle = 0;
                for (int tick = 0; tick < rate; tick++) field.MoveActor(Vector3.Right, 1.0 / rate, jump: tick == rate / 5);
                var position = field.Actors["0"].Position;
                if (position.X <= 2 || position.Y < .5f || field.PlayerJump.Active) throw new InvalidOperationException("Jump failed to clear and land at " + rate + " Hz: " + position);
                if (reference is { } original && position.DistanceTo(original) > field.MovementSpeed / 30 + .00001f) throw new InvalidOperationException("Display cadence changed jump travel."); reference ??= position;
            }
            GD.Print("FIELD_MOVEMENT_CONTRACT_OK rates=30,60,120,240 jump_only=1 npc_mask=1");
            var divided = Json.ParseString("""{"vertices":[[0,0,0],[2,0,0],[0,0,2]],"triangles":[{"vertices":[0,1,2],"regions":[{"normal":[1,0],"origin":[0.5,0],"positive_blocked":4,"negative_blocked":0}]}]}""").AsGodotDictionary();
            var dividedSurface = WalkSurface.Load(divided);
            if (!field.SurfacePosition(new(.25f, 0, .25f), -1, dividedSurface, new(Class: 4)).Ok || field.SurfacePosition(new(.75f, 0, .25f), -1, dividedSurface, new(Class: 4)).Ok || !field.SurfacePosition(new(.75f, 0, .25f), -1, dividedSurface, new(Class: 1)).Ok) throw new InvalidOperationException("Material regions lost their independent collision split.");
            field.Actors["0"].Position = Vector3.Zero; field.Actors["1"].Position = Vector3.Right;
            field.PrepareActorAim("0");
            if (field.AimActor("0", new(ActorAimKind.Actor, Target: "1"), new(Rate: Mathf.Pi)) != Error.Ok) throw new InvalidOperationException("Rate tracking was not accepted.");
            for (int tick = 0; tick < 30; tick++) field.AdvancePresentation();
            if (!Mathf.IsEqualApprox(field.ActorHeadings["0"], Mathf.Pi / 2)) throw new InvalidOperationException("Angular tracking did not reach its target.");
            field.Actors["1"].Position = Vector3.Back; for (int tick = 0; tick < 30; tick++) field.AdvancePresentation();
            if (!Mathf.IsEqualApprox(field.ActorHeadings["0"], 0)) throw new InvalidOperationException("A settled track stopped following its moving target.");
            field.AimActor("0", new(ActorAimKind.Actor, Target: "1"), new(Away: true));
            if (Math.Abs(Mathf.Wrap(field.ActorHeadings["0"] - Mathf.Pi, -Mathf.Pi, Mathf.Pi)) > .00001) throw new InvalidOperationException("Immediate facing away used the target bearing.");
            field.AimActor("0", new(ActorAimKind.Actor, Target: "1"), new(Rate: Mathf.Pi, Away: true));
            field.Actors["1"].Position = Vector3.Right;
            for (int tick = 0; tick < 30; tick++) field.AdvancePresentation();
            if (Math.Abs(Mathf.Wrap(field.ActorHeadings["0"] + Mathf.Pi / 2, -Mathf.Pi, Mathf.Pi)) > .00001) throw new InvalidOperationException("Facing away lost its offset while tracking.");
            var gathering = new FlowPresentationBatch<FieldScene, TravelCommand>(new FlowPresentationBinding<FieldScene, TravelCommand>[] {
                new(static _ => new("0", new(new(.4f, 0, .2f), HasHeight: false, Ticks: 2, FollowSurface: false)), true),
                new(static _ => new("1", new(new(.3f, 0, .1f), HasHeight: false, Ticks: 4, FollowSurface: false)), true) });
            var gatherProgram = new FlowProgram<FieldScene, TravelCommand>(new FlowInstruction<FieldScene, TravelCommand>[] {
                new(gathering), new(static state => { state.SetActorFacing("1", Mathf.Pi / 2); }), new(FlowOperation.End) });
            _travelBatch = new(field, new[] { gatherProgram }, this); _travelBatch.Start(0); _travelBatch.Drain();
            field.ActorHeadingJobs.Clear(); float preservedHeading = field.ActorHeadings["0"];
            for (int tick = 0; tick < 3; tick++) { field.AdvancePresentation(); _travelBatch.Drain(); }
            if (_travelBatch.Status(0) != FlowStatus.AwaitingPresentation) throw new InvalidOperationException("Grouped movement completed before its final member.");
            field.AdvancePresentation(); _travelBatch.Drain();
            if (_travelBatch.Status(0) != FlowStatus.Complete || !field.Actors["0"].Position.IsEqualApprox(new(.4f, 0, .2f)) || !field.Actors["1"].Position.IsEqualApprox(new(.3f, 0, .1f)) || !Mathf.IsEqualApprox(field.ActorHeadings["0"], preservedHeading) || !Mathf.IsEqualApprox(field.ActorHeadings["1"], Mathf.Pi / 2)) throw new InvalidOperationException("Group receipt, destinations or final headings changed.");
            GD.Print("FIELD_GROUP_CONTRACT_OK final_member_barrier=1 preserve_heading=1 face_away=1 shared_flow_batch=1 native_group_graph=0");
            field.SetActorInteraction("1", enabled: false);
            field.SetActorInteraction("1", facingRadians: 1);
            if (field.ActorInteractions["1"]) throw new InvalidOperationException("Changing interaction geometry re-enabled a disabled actor.");
            var cueDefinition = definition.Duplicate(true); cueDefinition["animation_hz"] = 60;
            cueDefinition["loops"] = new GDictionary(); cueDefinition["events"] = new GDictionary();
            foreach (var name in new GArray(cueDefinition["animations"].AsGodotDictionary().Keys))
            {
                cueDefinition["animations"].AsGodotDictionary()[name] = Json.ParseString("""[{"frame":1,"ticks":2}]""").AsGodotArray();
                cueDefinition["loops"].AsGodotDictionary()[name] = true;
                cueDefinition["events"].AsGodotDictionary()[name] = Json.ParseString("""[{"tick":0,"type":"command","command":{"type":"actor.visible","args":{"actor":"1","visible":true}}},{"tick":1,"type":"marker","name":"pulse"},{"tick":2,"type":"command","command":{"type":"actor.visible","args":{"actor":"1","visible":false}}}]""").AsGodotArray();
            }
            int pulses = 0; field.AnimationMarker += (actor, marker) => { if (actor == "0" && marker == "pulse") pulses++; };
            field.Actors["1"].Visible = false;
            if (field.SetCharacter("0", cueDefinition, new() { ["1"] = texture }) != Error.Ok || !field.Actors["1"].Visible) throw new InvalidOperationException("Cue zero did not execute at binding.");
            field.AdvancePresentation();
            if (pulses != 1 || !field.Actors["1"].Visible) throw new InvalidOperationException("A loop boundary lost its end or beginning cue.");
            field.ActorTimeScales["0"] = 2; field.AdvancePresentation();
            if (pulses != 3) throw new InvalidOperationException("A source step crossing two loops skipped presentation cues.");
            field.ApplyCharacterCue(new() { Kind = CharacterCueKind.Owner, Actor = "1", Target = "0" });
            field.ApplyCharacterCue(new() { Kind = CharacterCueKind.Protect, Actor = "1", Ticks = 2 });
            field.ApplyCharacterCue(new() { Kind = CharacterCueKind.ClearOwned, Actor = "0" });
            if (!field.Actors["1"].Visible) throw new InvalidOperationException("Clearing owned visuals removed a protected child.");
            field.AdvancePresentation(); field.AdvancePresentation();
            field.ApplyCharacterCue(new() { Kind = CharacterCueKind.ClearOwned, Actor = "0" });
            if (field.Actors["1"].Visible) throw new InvalidOperationException("Expired ownership protection prevented cleanup.");
            GD.Print("FIELD_ANIMATION_CUE_CONTRACT_OK initial_cue=1 loop_boundary=1 crossed_loops=1 protected_ownership=1");
            var sourceSprite = field.Actors["0"].GetNode<AnimatedSprite3D>("Sprite");
            sourceSprite.Play("walk.4"); field.Actors["1"].Visible = false;
            if (field.AdvanceCharacterAnimation("0", 0) != Error.Ok || field.AnimationStates["0"].Clip != "walk.4" || !field.Actors["1"].Visible) throw new InvalidOperationException("Direct sprite playback retained the previous compiled timeline.");
            field.Actors["1"].Visible = false;
            if (field.AdvanceCharacterAnimation("0", 0) != Error.Ok || field.Actors["1"].Visible) throw new InvalidOperationException("The initial animation cue replayed without a clip change.");
            if (field.AdvanceCharacterAnimation("0", 1d / 240) != Error.Ok) throw new InvalidOperationException("Could not establish a fractional facing phase.");
            double facingPhase = field.AnimationStates["0"].Elapsed; float facingHeading = field.ActorHeadings["0"]; string facingClip = field.AnimationStates["0"].Clip; bool viewChanged = false;
            for (int turn = 0; turn < 4; turn++)
            {
                field.ActorHeadings["0"] = turn * Mathf.Pi / 2; field.UpdateCharacterDirection("0", true);
                viewChanged |= field.AnimationStates["0"].Clip != facingClip;
                if (field.AnimationStates["0"].Elapsed != facingPhase || field.Actors["1"].Visible) throw new InvalidOperationException("Directional views reset the source phase or replayed the initial cue.");
            }
            if (!viewChanged) throw new InvalidOperationException("Facing check did not change directional sheets.");
            field.ActorHeadings["0"] = facingHeading;
            cueDefinition["instant_animations"] = new GArray { "walk.4" };
            if (field.SetCharacter("0", cueDefinition, new() { ["1"] = texture }) != Error.Ok) throw new InvalidOperationException("Could not replace compiled instant-animation metadata.");
            sourceSprite.Play("walk.4");
            if (field.AdvanceCharacterAnimation("0", 0) != Error.Ok || !field.AnimationStates["0"].Done) throw new InvalidOperationException("Compiled instant animation did not complete immediately.");
            if (field.SetCharacter("0", definition, new() { ["1"] = texture }) != Error.Ok) throw new InvalidOperationException("Could not restore the ordinary character timeline.");
            sourceSprite.Play("walk.4");
            for (int index = 0; index < 32; index++) if (field.AdvanceCharacterAnimation("0", 1d / 60) != Error.Ok) throw new InvalidOperationException("Warm character animation failed.");
            if (field.AnimationStates["0"].Done) throw new InvalidOperationException("Character replacement retained the previous instant flag.");
            long characterAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < 10000; index++) if (field.AdvanceCharacterAnimation("0", 1d / 60) != Error.Ok) throw new InvalidOperationException("Steady character animation failed.");
            long characterBytes = GC.GetAllocatedBytesForCurrentThread() - characterAllocated;
            if (characterBytes > 640000) throw new InvalidOperationException("Steady character animation exceeds 64 managed bytes per source tick.");
            sourceSprite.SpriteFrames.SetAnimationLoopMode("walk.4", SpriteFrames.LoopMode.None);
            if (field.AdvanceCharacterAnimation("0", 2) != Error.Ok || !field.AnimationStates["0"].Done) throw new InvalidOperationException("A live SpriteFrames loop change was hidden by compiled metadata.");
            sourceSprite.SpriteFrames.SetAnimationLoopMode("walk.4", SpriteFrames.LoopMode.Linear); sourceSprite.Play("idle.4");
            if (field.AdvanceCharacterAnimation("0", 0) != Error.Ok) throw new InvalidOperationException("Could not restore the ordinary character pose.");
            field.Actors["1"].Visible = false;
            GD.Print($"FIELD_CHARACTER_ALLOCATION_CONTRACT_OK bytes_per_tick={characterBytes / 10000d:F1} direct_clip_change=1 initial_cue_once=1 view_phase=1 instant=1 replacement=1 live_loop_change=1");
            var transformTrack = Json.ParseString("""{"hz":60,"loop_from":1,"positions":[[0,0,0],[0,1,0],[0,2,0],[0,1,0]],"rotations":[[0,0,0,1],[0,0,0,1],[0,1,0,0],[0,0,0,1]],"scales":[1,2,3,2]}""").AsGodotDictionary();
            if (field.SetTransformTrack("bob", transformTrack) != Error.Ok || field.ApplyCharacterCue(new() { Kind = CharacterCueKind.TransformTrack, Actor = "1", Target = "bob" }) != Error.Ok) throw new InvalidOperationException("A native transform track could not start.");
            field.AdvancePresentation();
            if (!field.Actors["1"].Position.IsEqualApprox(new(0, 2, 0)) || !field.Actors["1"].Scale.IsEqualApprox(Vector3.One * 3)) throw new InvalidOperationException("Track playback lost its source position or scale.");
            field.AdvancePresentation();
            if (!field.Actors["1"].Position.IsEqualApprox(new(0, 2, 0))) throw new InvalidOperationException("A track lost its nonzero loop origin.");
            field.ApplyCharacterCue(new() { Kind = CharacterCueKind.ClearOwned, Actor = "0" });
            var stoppedPosition = field.Actors["1"].Position; field.AdvancePresentation();
            if (!field.Actors["1"].Position.IsEqualApprox(stoppedPosition) || field.Actors["1"].Visible) throw new InvalidOperationException("Cleared ownership left a transform track active.");
            GD.Print("FIELD_TRANSFORM_TRACK_CONTRACT_OK source_clock=1 scale=1 nonzero_loop=1 owned_cleanup=1");
            field.ApplyCharacterCue(new CharacterCue { Kind = CharacterCueKind.Visible, Actor = "1", Flag = true }); field.Actors["1"].Position = Vector3.Zero;
            if (field.SetActorMotion("1", new(Velocity: new(0, 1, 0), Integration: MotionIntegration.Explicit)) != Error.Ok || field.SetActorMotion("1", new(Velocity: new(X: 3, Z: 2))) != Error.Ok) throw new InvalidOperationException("Component motion updates were rejected.");
            field.AdvancePresentation();
            if (!field.Actors["1"].Position.IsEqualApprox(new Vector3(3, 1, 2) / 30)) throw new InvalidOperationException("Updating horizontal motion lost the existing vertical velocity.");
            field.ApplyCharacterCue(new() { Kind = CharacterCueKind.ClearOwned, Actor = "0" }); stoppedPosition = field.Actors["1"].Position; field.AdvancePresentation();
            if (!field.Actors["1"].Position.IsEqualApprox(stoppedPosition)) throw new InvalidOperationException("Clearing owned visuals left linear motion running.");
            bool apexFinished = false, cancelledMotion = false; field.PrepareActorConditions(4); ActorConditionCompletion apexCompleted = (in PresentationReceipt _, in ActorConditionResult _) => apexFinished = true;
            field.SetActorMotion("1", new(Velocity: new(0, 1, 0), Acceleration: new(0, -15, 0), Integration: MotionIntegration.Explicit));
            if (field.WaitForActorMotion("1", MotionMeasure.VelocityY, new(0, ThresholdComparison.LessOrEqual), new PresentationReceipt(1200, 0, 1), apexCompleted) != Error.Ok) throw new InvalidOperationException("Native motion barrier was rejected.");
            field.AdvancePresentation(); if (apexFinished) throw new InvalidOperationException("Apex barrier released during ascent.");
            field.PauseActorClock(2); field.AdvancePresentation(); field.AdvancePresentation();
            if (apexFinished) throw new InvalidOperationException("Paused motion released the apex barrier.");
            field.AdvancePresentation(); if (!apexFinished) throw new InvalidOperationException("Apex barrier did not release at zero vertical velocity.");
            field.WaitForActorMotion("1", MotionMeasure.PositionY, new(100, ThresholdComparison.Greater), new PresentationReceipt(1201, 0, 1), apexCompleted);
            cancelledMotion = field.CancelActorCondition(new PresentationReceipt(1201, 0, 1));
            if (!cancelledMotion || field.ActorConditionCount != 0) throw new InvalidOperationException("Cancellation left a native motion barrier active.");
            field.ResetActorMotion("1");
            bool landed = false; ActorConditionCompletion landingCompleted = (in PresentationReceipt _, in ActorConditionResult _) => landed = true; field.Actors["1"].Position = Vector3.Zero;
            field.SetActorPhysics("1", ground: true);
            field.SetActorMotion("1", new(Velocity: new(0, .46875f, 0), Acceleration: new(0, -.87890625f, 0), Integration: MotionIntegration.Explicit));
            if (field.WaitForActorMotion("1", MotionMeasure.GroundClearance, new(0, ThresholdComparison.LessOrEqual), new PresentationReceipt(1202, 0, 1), landingCompleted) != Error.Ok) throw new InvalidOperationException("Ground-clearance barrier was rejected.");
            for (int tick = 0; tick < 32; tick++) { field.AdvancePresentation(); if (landed) throw new InvalidOperationException("Landing barrier released before surface contact."); }
            field.AdvancePresentation(); if (!landed || !Mathf.IsZeroApprox(field.Actors["1"].Position.Y)) throw new InvalidOperationException("Landing barrier did not release at the authored floor.");
            field.ResetActorMotion("1"); field.SetActorPhysics("1", ground: false);
            bool sampledMotion = false;
            ActorConditionCompletion sampledCompleted = (in PresentationReceipt _, in ActorConditionResult _) => sampledMotion = true;
            if ((field.ActorPresentationTick & 1) != 0) field.AdvancePresentation();
            if (field.WaitForActorMotion("1", MotionMeasure.PositionY, new(0, ThresholdComparison.GreaterOrEqual), new PresentationReceipt(1203, 0, 1), sampledCompleted, period: 0) != Error.InvalidData) throw new InvalidOperationException("Motion sampling accepted an invalid period.");
            if (field.WaitForActorMotion("1", MotionMeasure.PositionY, new(0, ThresholdComparison.GreaterOrEqual), new PresentationReceipt(1203, 0, 1), sampledCompleted, period: 2) != Error.Ok) throw new InvalidOperationException("Motion sampling period was rejected.");
            field.AdvancePresentation(); if (sampledMotion) throw new InvalidOperationException("Motion barrier released between source samples.");
            field.PauseActorClock(1); field.AdvancePresentation();
            if (sampledMotion) throw new InvalidOperationException("Paused source sampling released a motion barrier.");
            field.AdvancePresentation();
            if (!sampledMotion || field.ActorConditionCount != 0) throw new InvalidOperationException("Motion barrier missed its next source sample.");
            GD.Print("FIELD_MOTION_BARRIER_CONTRACT_OK apex=1 pause=1 cancellation=1 ground_clearance=1 source_sampling=1 invalid_period=1");
            GD.Print("FIELD_MOTION_COMPONENT_CONTRACT_OK horizontal_update=1 preserve_vertical=1 owned_cleanup=1");
            field.ApplyCharacterCue(new CharacterCue { Kind = CharacterCueKind.Visible, Actor = "1", Flag = true });
            field.Actors["0"].Position = field.Actors["1"].Position = Vector3.Zero;
            field.SetActorMotion("0", new(Velocity: new(3, 0, 0)));
            bool walkFinished = false;
            field.WalkActorHeading("1", 0, 2, new PresentationReceipt(999, 0, 1), (in PresentationReceipt _, ActorTravelEnd ending) => { walkFinished = ending == ActorTravelEnd.Arrived; });
            float orbitBefore = field.OrbitHeading; int actorClock = field.ActorPresentationTick, sceneClock = field.PresentationTick;
            field.SetCameraScalar(CameraPart.Orbit, .4f, 2, relative: true);
            field.SetScreenColorEffect(Colors.White, 2, actorClock: true);
            if (field.PauseActorClock(2) != Error.Ok) throw new InvalidOperationException("Actor presentation pause was rejected.");
            for (int tick = 0; tick < 2; tick++) field.AdvancePresentation();
            if (field.ActorPresentationTick != actorClock || field.PresentationTick != sceneClock + 2 || field.Actors["0"].Position != Vector3.Zero || field.Actors["1"].Position != Vector3.Zero || walkFinished || !Mathf.IsEqualApprox(field.OrbitHeading, orbitBefore + .4f) || field.ScreenEffect.Color.A != 0) throw new InvalidOperationException("Actor pause advanced actors/effects or stopped the camera clock.");
            field.AdvancePresentation();
            if (field.ActorPresentationTick != actorClock + 1 || !Mathf.IsEqualApprox(field.Actors["0"].Position.X, .1f) || walkFinished || !Mathf.IsEqualApprox(field.ScreenEffect.Color.A, .5f)) throw new InvalidOperationException("Actor pause resumed with an incorrect phase.");
            field.AdvancePresentation();
            if (!walkFinished || !Mathf.IsEqualApprox(field.ScreenEffect.Color.A, 1)) throw new InvalidOperationException("Actor pause lost completion timing.");
            field.ResetActorMotion("0");
            GD.Print("FIELD_ACTOR_CLOCK_CONTRACT_OK pause=1 camera_continues=1 motion=1 move_barrier=1 effect_clock=1 phase_resume=1");
            var floors = Json.ParseString("""
            [{"vertices":[[0,0,0],[0,0,1],[1,0,0],[1,0,1],[2,0,0],[2,0,1],[4,0,0],[4,0,1]],"triangles":[
              {"vertices":[0,2,1],"neighbours":[-1,1,-1]},{"vertices":[2,3,1],"neighbours":[2,-1,0]},
              {"vertices":[2,4,3],"neighbours":[-1,3,1],"walkable":false},{"vertices":[4,5,3],"neighbours":[4,-1,2],"walkable":false},
              {"vertices":[4,6,5],"neighbours":[-1,5,3]},{"vertices":[6,7,5],"neighbours":[-1,-1,4]}]},
             {"vertices":[[0.9,0.25,0],[0.9,0.25,1],[3,0.25,0],[3,0.25,1]],"triangles":[
              {"vertices":[0,2,1],"neighbours":[-1,1,-1]},{"vertices":[2,3,1],"neighbours":[-1,-1,0]}]},
             {"vertices":[[0,0.1,0],[0,0.1,1],[4,0.1,0],[4,0.1,1]],"triangles":[
              {"vertices":[0,2,1],"neighbours":[-1,1,-1]},{"vertices":[2,3,1],"neighbours":[-1,-1,0]}]}]
            """).AsGodotArray();
            var layered = new FieldScene(); AddChild(layered); layered.SetPhysicsProcess(false);
            var layeredDocument = new GDictionary { ["schema"] = 1, ["presentation_hz"] = 30, ["movement_layers"] = new GArray { 0, 1 }, ["models"] = new GArray(), ["objects"] = Json.ParseString("""[{"id":0,"sprite":true,"position":[0.5,0,0.5]}]"""), ["walkmeshes"] = floors };
            if (layered.LoadField(layeredDocument, new()) != Error.Ok || layered.SetCharacter("0", definition, new() { ["1"] = texture }) != Error.Ok || layered.AttachPlayer("0", layered.WalkmeshLayers[0], 0) != Error.Ok) throw new InvalidOperationException("Layered field setup failed.");
            layered.ControlEnabled = true; layered.MovementSpeed = 1;
            for (int tick = 0; tick < 30; tick++) layered.MoveActor(Vector3.Right, 1d / 30);
            if (layered.Actors["0"].Position.X > 1.00001f || layered.ActorWalkmeshes["0"] != 0) throw new InvalidOperationException("Walking mounted an elevated bridge.");
            for (int tick = 0; tick < 50; tick++) { layered.MoveActor(Vector3.Right, 1d / 30, jump: tick == 0); layered.AdvancePresentation(); }
            if (layered.ActorWalkmeshes["0"] != 1 || layered.PlayerJump.Active || !Mathf.IsEqualApprox(layered.Actors["0"].Position.Y, .25f)) throw new InvalidOperationException("Jumping did not land on the bridge layer.");
            for (int tick = 0; tick < 30; tick++) layered.MoveActor(Vector3.Right, 1d / 30);
            if (layered.ActorWalkmeshes["0"] != 0 || layered.Actors["0"].Position.X < 3.1f || !Mathf.IsZeroApprox(layered.Actors["0"].Position.Y)) throw new InvalidOperationException("Bridge exit failed to return to terrain or selected the camera mesh.");
            layered.Actors["0"].Position = new(.9f, 0, .5f); layered.AttachPlayer("0", layered.WalkmeshLayers[0], 0);
            if (layered.SetActorCollisionLayers("0", new(new[] { 1 }, ReadOnlySpan<int>.Empty)) != Error.Ok) throw new InvalidOperationException("Layer exclusion command failed.");
            for (int tick = 0; tick < 40; tick++) { layered.MoveActor(Vector3.Right, 1d / 30, jump: tick == 0); layered.AdvancePresentation(); }
            if (layered.ActorWalkmeshes["0"] != 0 || layered.Actors["0"].Position.X > 1.00001f) throw new InvalidOperationException("Jumping ignored an excluded layer.");
            layered.SetActorCollisionLayers("0", new(new[] { 1 }, new[] { 0 }));
            for (int tick = 0; tick < 30; tick++) layered.MoveActor(Vector3.Right, 1d / 30);
            if (layered.Actors["0"].Position.X < 1.5f || layered.ActorWalkmeshes["0"] != 0) throw new InvalidOperationException("Material exclusion was confused with disabling the whole layer.");
            layered.Actors["0"].Position = new(1.5f, 10, .5f);
            if (layered.SetActorWalkmesh("0", 1) != Error.Ok || layered.WalkLayer != layered.WalkmeshLayers[1] || layered.PlayerTriangle < 0 || layered.Actors["0"].Position.Y != .25f) throw new InvalidOperationException("A source walkmesh change did not update the player layer and foot height.");
            var retainedFoot = layered.Actors["0"].Position;
            if (layered.SetActorWalkmesh("0", 99) != Error.InvalidParameter || layered.ActorWalkmeshes["0"] != 1 || layered.Actors["0"].Position != retainedFoot) throw new InvalidOperationException("An invalid walkmesh change altered the live player.");
            var npc = new Node3D { Position = new(1.5f, 100, .5f) }; layered.AddChild(npc); layered.Actors.Add("1", npc);
            if (layered.SetActorWalkmesh("1", 1) != Error.Ok || npc.Position.Y != .25f || layered.PlayerId != "0" || layered.PlayerTriangle < 0) throw new InvalidOperationException("A source NPC walkmesh change lost its foot height or changed player ownership.");
            GD.Print("FIELD_TYPED_WALKMESH_CONTRACT_OK player_layer=1 npc_height=1 invalid_before_mutation=1");
            layered.InteractionTargets.Add("1", new(true, true, static () => true)); int contactEvents = 0;
            layered.InteractionRequested += (actor, contact) => { if (actor == "1" && contact) contactEvents++; };
            for (int warm = 0; warm < 128; warm++) layered._PhysicsProcess(1d / 60);
            int contactsBefore = contactEvents; long physicsBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 4096; tick++) layered._PhysicsProcess(1d / 60);
            long physicsBytes = GC.GetAllocatedBytesForCurrentThread() - physicsBefore;
            if (physicsBytes != 0 || contactEvents - contactsBefore != 4096) throw new InvalidOperationException("Player input, camera following or typed contact events allocate or lose contacts: " + physicsBytes);
            GD.Print("FIELD_TYPED_PLAYER_TICK_CONTRACT_OK ticks=4096 runtime_bytes=", physicsBytes, " native_input=1 camera_follow=1 typed_contacts=4096 variant_signal_args=0");
            layered.Free();
            var equalFloors = floors.Duplicate(true); foreach (var vertex in equalFloors[1].AsGodotDictionary()["vertices"].AsGodotArray()) vertex.AsGodotArray()[1] = 0;
            layeredDocument["walkmeshes"] = equalFloors;
            var equalLayers = new FieldScene(); AddChild(equalLayers); equalLayers.SetPhysicsProcess(false);
            if (equalLayers.LoadField(layeredDocument, new()) != Error.Ok) throw new InvalidOperationException("Coplanar layer setup failed.");
            equalLayers.Actors["0"].Position = new(2.5f, 0, .5f); equalLayers.AttachPlayer("0", equalLayers.WalkmeshLayers[1], 1); equalLayers.ControlEnabled = true;
            equalLayers.Actors["0"].Position = new(2.5f, .5f, .5f); equalLayers.PlayerJump = new() { Active = true, Origin = .5 };
            equalLayers.MoveActor(Vector3.Right, 1d / 30);
            if (equalLayers.ActorWalkmeshes["0"] != 0) throw new InvalidOperationException("Coplanar airborne layers did not preserve source layer priority.");
            equalLayers.Free(); GD.Print("FIELD_LAYERED_MOVEMENT_CONTRACT_OK jump_to_bridge=1 terrain_return=1 camera_excluded=1 layer_mask=1 material_mask=1 coplanar_priority=1");
            var views = new bool[4];
            field.Camera.Position = Vector3.Zero; field.Camera.Rotation = Vector3.Zero; field.Camera.SetPerspective(60, .05f, 100);
            var points = new[] { new Vector3(0, 0, -5), Vector3.Zero, new Vector3(0, 0, 5), new Vector3(100, 0, -5) };
            for (int index = 0; index < points.Length; index++)
            {
                field.Actors["0"].Position = points[index]; if (field.QueryActorVisibility("0", new(320, 224), new(33, 33, 255, 159), out var visibility) != Error.Ok) throw new InvalidOperationException("Visibility query failed."); views[index] = visibility.Visible;
            }
            if (!System.Linq.Enumerable.SequenceEqual(views, new[] { true, false, false, false })) throw new InvalidOperationException("Visibility did not use the logical camera or exclude the projection plane.");
            field.PrepareEnvironment(); field.SetAmbientLight(new(.125f, .125f, .125f), linearColor: true);
            if (!Mathf.IsEqualApprox(field.FieldEnvironment.Environment.AmbientLightColor.R, new Color(.125f, .125f, .125f).LinearToSrgb().R)) throw new InvalidOperationException("Source light coefficients were darkened twice.");
            var probeField = new FieldScene(); AddChild(probeField); probeField.SetPhysicsProcess(false);
            var probeDocument = Json.ParseString("""{"schema":1,"objects":[{"id":0,"model":0,"position":[5,0,7]},{"id":1,"sprite":true,"position":[5.25,-10,7.25]}],"walkmeshes":[],"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[0,1,0],[2,1,0],[0,3,2]],"uv":[[0,0],[0,0],[0,0]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}]}""").AsGodotDictionary();
            if (probeField.LoadField(probeDocument, new()) != Error.Ok) throw new InvalidOperationException("Surface-probe fixture failed to load.");
            if (probeField.PrepareSurfaceProbe("0") != Error.Ok) throw new InvalidOperationException("Could not prepare surface geometry.");
            probeField.SetActorCollisionSurface("0", true);
            if (probeField.ProbeActorSurface("0", "1", out var probe) != Error.Ok || !probe.Intersects || !Mathf.IsEqualApprox(probe.Height, 1.25f)) throw new InvalidOperationException("Projected surface contact incorrectly depended on target height or lost the model transform.");
            probeField.Actors["1"].Position = new(8, 100, 10);
            probeField.ProbeActorSurface("0", "1", out probe);
            if (probe.Intersects) throw new InvalidOperationException("Surface probe intersected outside the projected triangle.");
            probeField.Actors["1"].Position = new(5.25f, -10, 7.25f);
            for (int warm = 0; warm < 64; warm++) probeField.ProbeActorSurface("0", "1", out _);
            long probeBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int repeat = 0; repeat < 4096; repeat++)
                if (probeField.ProbeActorSurface("0", "1", out probe) != Error.Ok || !probe.Intersects || !Mathf.IsEqualApprox(probe.Height, 1.25f)) throw new InvalidOperationException("Prepared surface probe lost its native transformed geometry.");
            long probeBytes = GC.GetAllocatedBytesForCurrentThread() - probeBefore;
            if (probeBytes != 0) throw new InvalidOperationException("Prepared surface probes allocate: " + probeBytes);
            GD.Print("FIELD_SURFACE_PROBE_CONTRACT_OK runtime_bytes=0 repeat=4096 transformed_mesh=1 projected_contact=1 interpolated_height=1");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(probeField);
            var overlays = new FieldScene(); AddChild(overlays); overlays.SetPhysicsProcess(false);
            var overlayDocument = Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[],"objects":[{"id":0,"sprite":true,"position":[0,0,0]}],"walkmeshes":[],"camera":{"eye":[0,0,8],"target":[0,0,0]}}""").AsGodotDictionary();
            if (overlays.LoadField(overlayDocument, new()) != Error.Ok) throw new InvalidOperationException("Screen-quad fixture failed to load.");
            overlays.SetCameraScriptMode(true);
            overlays.SnapCamera(CameraPart.Eye, new(0, 0, 8)); overlays.AdvancePresentation();
            var scenes = GetNode<SceneManager>("/root/SceneManager"); bool interpolation = scenes.PresentationInterpolation; scenes.PresentationInterpolation = false;
            FieldScene.ScreenQuad[] quads=[new(texture,new(-1,-1),new(2,2),Colors.White)];
            if (overlays.ShowScreenQuads("number",quads,actorId:"0") != Error.Ok) throw new InvalidOperationException("Screen quad failed to bind its native actor.");
            overlays._Process(0); var quadControl = (Control)overlays.ScreenQuads["number"].Control; var centered = quadControl.Position;
            var center = overlays.DialogueLayer.GetGlobalTransform().AffineInverse() * (GetViewport().GetVisibleRect().Size / 2);
            if (!centered.IsEqualApprox(center)) throw new InvalidOperationException($"World-anchored screen quads lost their projection or UI fitting: {centered}, expected {center}.");
            overlays.Actors["0"].Position = Vector3.Right; overlays._Process(0); if (!quadControl.Position.IsEqualApprox(centered)) throw new InvalidOperationException("A captured screen anchor followed its actor.");
            overlays.MoveScreenQuads("number",new Vector3(.5f,0,0));overlays._Process(0);
            if (quadControl.Position.X <= centered.X || !Mathf.IsEqualApprox(quadControl.Position.Y, centered.Y)) throw new InvalidOperationException("Screen-quad world motion did not project horizontally.");
            overlays.TintScreenQuads("number",new(1,0,0,.5f));
            if (!quadControl.Modulate.IsEqualApprox(new Color(1, 0, 0, .5f))) throw new InvalidOperationException("Screen-quad tint/opacity was lost.");
            var changedTint=quadControl.Modulate;changedTint.A=.25f;overlays.TintScreenQuads("number",changedTint);
            if (!quadControl.Modulate.IsEqualApprox(new Color(1, 0, 0, .25f))) throw new InvalidOperationException("Partial quad style reset untouched color channels.");
            var priorAnchor = overlays.ScreenQuads["number"].Anchor; overlays.ShowScreenQuads("number",quads,actorId:"0");
            if (overlays.ScreenQuads["number"].Anchor != priorAnchor || !priorAnchor.GlobalPosition.IsEqualApprox(overlays.Actors["0"].GlobalPosition)) throw new InvalidOperationException("Updating a screen display replaced its anchor or retained an obsolete source position.");
            overlays.CloseScreenQuads("number");overlays.CloseScreenQuads("number");
            if (overlays.ScreenQuads.Count != 0) throw new InvalidOperationException("Screen display cleanup is not idempotent.");
            quads[0]=quads[0] with {Tint=new(.25f,.5f,.75f,1)};
            if (overlays.ShowScreenQuads("number",quads,new Vector2(128,72)) != Error.Ok) throw new InvalidOperationException("Fixed canvas quads unexpectedly required an actor.");
            var fixedPanel = (Control)overlays.ScreenQuads["number"].Control;
            if (!overlays.ScreenQuads["number"].Drawings[0].Modulate.IsEqualApprox(new Color(.25f, .5f, .75f, 1))) throw new InvalidOperationException("Per-quad tint was discarded.");
            overlays.Camera.Position += Vector3.Right * 10; overlays._Process(0);
            if (!fixedPanel.Visible || fixedPanel.Position != new Vector2(128, 72)) throw new InvalidOperationException("Fixed canvas quads followed the camera.");
            var retainedQuad = overlays.ScreenQuads["number"].Drawings[0]; int canvasNodes = overlays.GetTree().GetNodeCount();
            for (int update = 0; update < 120; update++)
            {
                quads[0]=quads[0] with {Offset=new(update,-1)};
                if (overlays.ShowScreenQuads("number",quads,new Vector2(128,72)) != Error.Ok || overlays.ScreenQuads["number"].Control != fixedPanel || overlays.ScreenQuads["number"].Drawings[0] != retainedQuad || overlays.GetTree().GetNodeCount() != canvasNodes) throw new InvalidOperationException("Repeated quad updates recreated canvas controls or leaked anchors.");
            }
            if (retainedQuad.Position != new Vector2(119, -1)) throw new InvalidOperationException("Reused quad ignored its updated geometry.");
            if (overlays.MoveScreenQuads("number",new Vector2(3,-2)) != Error.Ok || fixedPanel.Position != new Vector2(131, 70)) throw new InvalidOperationException("Fixed canvas quad motion lost its canvas units.");
            if (overlays.ShowScreenQuads("number",quads,new Vector2(1,float.NaN)) != Error.InvalidData || !IsInstanceValid(fixedPanel) || overlays.ScreenQuads["number"].Control != fixedPanel) throw new InvalidOperationException("Invalid canvas replacement destroyed the current display.");
            if (overlays.MoveScreenQuads("number",new Vector3(1,2,3)) != Error.InvalidData || fixedPanel.Position != new Vector2(131, 70)) throw new InvalidOperationException("Fixed canvas quads accepted a world-space delta.");
            overlays.CloseScreenQuads("number");
            quads[0]=new(null,new(2,3),new(144,160),new(.25f,.5f,.75f,1),Blend:CanvasItemMaterial.BlendModeEnum.Sub);
            if (overlays.ShowScreenQuads("number",quads,new Vector2(24,24)) != Error.Ok) throw new InvalidOperationException("Colored canvas rectangle required a texture.");
            var solidPanel = (Control)overlays.ScreenQuads["number"].Control; var solid = overlays.ScreenQuads["number"].Drawings[0];
            if (solid.Position != new Vector2(2, 3) || solid.Size != new Vector2(144, 160) || !solid.Modulate.IsEqualApprox(new Color(.25f, .5f, .75f, 1)) || ((CanvasItemMaterial)solid.Material).BlendMode != CanvasItemMaterial.BlendModeEnum.Sub) throw new InvalidOperationException("Colored rectangle lost geometry, color or blending.");
            quads[0]=quads[0] with {Blend=(CanvasItemMaterial.BlendModeEnum)999};
            if (overlays.ShowScreenQuads("number",quads,new Vector2(24,24)) != Error.InvalidData || overlays.ScreenQuads["number"].Control != solidPanel) throw new InvalidOperationException("Invalid rectangle blend replaced the live canvas.");
            overlays.CloseScreenQuads("number");
            var timedMessage = new DialogueMessage("A", [new(DialogueTokenKind.ConfirmWindow, 1, 65, 2, 255)], autoCloseTicks: 1);
            var timedSource = new GDictionary { ["text"] = "A", ["auto_close_ticks"] = 1, ["tokens"] = new GArray { new GDictionary { ["type"] = "confirm_window", ["offset"] = 1, ["ticks"] = 65, ["confirmed_ticks"] = 2, ["timeout_choice"] = 255 } } };
            var windowReceipts = new List<int>(); overlays.PrepareDialogueWaits("0");
            DialogueCompletion windowCompleted = (in Wol.Engine.Flow.PresentationReceipt _, in DialogueAnswer answer) => windowReceipts.Add(answer.Choice);
            foreach (int confirmedAfter in new[] { -1, 0, 64 })
            {
                if (overlays.OpenDialogue("0", timedMessage, DialogueStyle.Default) != Error.Ok) throw new InvalidOperationException("Timed choice could not open.");
                overlays.SetDialogueChoices("0", 1, 3); overlays.SelectDialogue(2);
                if (overlays.WaitForDialogue("0", new(1, confirmedAfter + 1, 1), windowCompleted) != Error.Ok) throw new InvalidOperationException("Typed timed dialogue wait failed.");
                overlays.AdvancePresentation(); overlays.AdvancePresentation();
                for (int frame = 0; frame < 240; frame++) overlays._Process(1d / 240);
                if (overlays.Dialogues["0"].ConfirmRemaining != 65) throw new InvalidOperationException("Render frames consumed the dialogue window.");
                for (int tick = 0; tick < (confirmedAfter < 0 ? 64 : confirmedAfter); tick++) overlays.AdvancePresentation();
                if (!overlays.Dialogues.ContainsKey("0")) throw new InvalidOperationException("Timed choice closed before its deadline.");
                int priorReceipts = windowReceipts.Count;
                if (confirmedAfter >= 0)
                {
                    overlays.AdvanceDialogue(); overlays.SelectDialogue(-2); overlays.AdvanceDialogue(); overlays.AdvancePresentation();
                    if (!overlays.Dialogues.ContainsKey("0") || windowReceipts.Count != priorReceipts) throw new InvalidOperationException("Confirm bypassed its authored close delay.");
                }
                overlays.AdvancePresentation();
                if (overlays.Dialogues.ContainsKey("0") || windowReceipts.Count != priorReceipts + 1 || windowReceipts[^1] != (confirmedAfter < 0 ? 255 : 3)) throw new InvalidOperationException("Timed choice lost its timeout/confirmed answer or receipt.");
                overlays.AdvancePresentation(); if (windowReceipts.Count != priorReceipts + 1) throw new InvalidOperationException("Timed choice completed twice.");
            }
            overlays.OpenDialogue("0", timedMessage, DialogueStyle.Default);
            overlays.SetDialogueChoices("0", 1, 3);
            overlays.AdvanceDialogue(); if (!overlays.Dialogues.ContainsKey("0") || ((Label)overlays.Dialogues["0"].Label).VisibleCharacters != 1) throw new InvalidOperationException("First confirm did not reveal the timed message.");
            overlays.AdvanceDialogue(); overlays.AdvancePresentation(); if (!overlays.Dialogues.ContainsKey("0")) throw new InvalidOperationException("Early confirm lost its close delay.");
            overlays.AdvancePresentation(); if (overlays.Dialogues.ContainsKey("0") || overlays.DialogueAnswers["0"] != 1) throw new InvalidOperationException("Second confirm waited for the timeout to begin.");
            overlays.OpenDialogue("0", timedMessage, DialogueStyle.Default); ulong retainedWindow = overlays.Dialogues["0"].Panel.GetInstanceId();
            foreach (string key in new[] { "ticks", "confirmed_ticks", "timeout_choice" }) foreach (var invalid in new GArray { "1", true, double.NaN, 1.5, (double)int.MaxValue + 1 })
            {
                using var malformed = timedSource.Duplicate(true); malformed["tokens"].AsGodotArray()[0].AsGodotDictionary()[key] = invalid;
                var invalidResult = DialogueMessage.Load(malformed, out _);
                if (invalidResult != Error.InvalidData || overlays.Dialogues["0"].Panel.GetInstanceId() != retainedWindow) throw new InvalidOperationException($"Malformed dialogue timing replaced its active window: {key}={invalid}, result={invalidResult}.");
            }
            foreach (string key in new[] { "ticks", "confirmed_ticks" }) foreach (int invalid in new[] { 0, -1 })
            {
                using var malformed = timedSource.Duplicate(true); malformed["tokens"].AsGodotArray()[0].AsGodotDictionary()[key] = invalid;
                if (DialogueMessage.Load(malformed, out _) != Error.InvalidData || overlays.Dialogues["0"].Panel.GetInstanceId() != retainedWindow) throw new InvalidOperationException("Nonpositive dialogue delay replaced its active window.");
            }
            overlays.CloseDialogue("0");
            GD.Print("FIELD_TIMED_DIALOGUE_CONTRACT_OK timeout_ticks=65 confirmed_ticks=2 timeout_choice=255 captured_answer=1 render_independent=1 receipt_once=1 invalid_preservation=1");
            scenes.PresentationInterpolation = interpolation; await scenes.RetireRenderedNode(overlays);
            GD.Print("FIELD_SCREEN_QUADS_CONTRACT_OK world_snapshot=1 projection=1 fitted_canvas=1 fixed_canvas=1 motion=1 style=1 replacement=1 cleanup=1 colored_rectangles=1 blending=1 retained_controls=120");
            var framingViewport = new SubViewport { Size = new Vector2I(320, 224) }; AddChild(framingViewport);
            var framing = new FieldScene(); framingViewport.AddChild(framing); framing.SetPhysicsProcess(false);
            if (framing.LoadField(Json.ParseString("""{"schema":1,"models":[],"walkmeshes":[],"objects":[{"id":0,"sprite":true,"position":[-8,0,0]},{"id":1,"sprite":true,"position":[8,0,0]},{"id":2,"sprite":true,"position":[0,0,200]}]}""").AsGodotDictionary(), new()) != Error.Ok) throw new InvalidOperationException("Camera-fit fixture did not load.");
            framing.Camera.SetPerspective(60, .05f, 1000);
            var framingArgs = new CameraFitting { Actors = ["0", "1"], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Elevation = .2f, Response = 1, Snap = true };
            if (framing.FitCamera(framingArgs) != Error.Ok) throw new InvalidOperationException("Selected-actor framing was rejected.");
            framing.AdvancePresentation();
            foreach (string framingActor in new[] { "0", "1" })
            {
                var framingPoint = framing.Camera.UnprojectPosition(framing.Actors[framingActor].GlobalPosition) * new Vector2(320, 224) / framingViewport.GetVisibleRect().Size;
                if (framing.Camera.IsPositionBehind(framing.Actors[framingActor].GlobalPosition) || framingPoint.DistanceTo(new(160, 112)) > 80.01f) throw new InvalidOperationException("Selected actor exceeded its requested camera radius.");
            }
            framing.Actors["1"].Position = new(8, 0, -20); framingArgs.Snap = true;
            framing.FitCamera(framingArgs); framing.AdvancePresentation();
            if (framing.CameraEye.DistanceTo(framing.CameraTarget) > 100) throw new InvalidOperationException("A deep group made the reference projection send the camera arbitrarily far away.");
            foreach (string framingActor in new[] { "0", "1" })
            {
                var framingPoint = framing.Camera.UnprojectPosition(framing.Actors[framingActor].GlobalPosition) * new Vector2(320, 224) / framingViewport.GetVisibleRect().Size;
                if (framing.Camera.IsPositionBehind(framing.Actors[framingActor].GlobalPosition) || framingPoint.DistanceTo(new(160, 112)) > 80.01f) throw new InvalidOperationException("Depth-aware camera fitting lost an actor.");
            }
            var framingBefore = framing.CameraFit; var framingInvalid = new CameraFitting { Actors = ["0", "1"], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Response = 0 };
            if (framing.FitCamera(framingInvalid) != Error.InvalidData || !ReferenceEquals(framing.CameraFit, framingBefore)) throw new InvalidOperationException("Invalid camera-fit replacement changed the current shot.");
            framingInvalid = new CameraFitting { Actors = ["missing"], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Response = 1 };
            if (framing.FitCamera(framingInvalid) != Error.DoesNotExist || !ReferenceEquals(framing.CameraFit, framingBefore)) throw new InvalidOperationException("A missing framing anchor destroyed the current shot.");
            framingArgs = new CameraFitting { Actors = ["0", "1"], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Elevation = .2f, Response = .125f, Quantum = 1f / 64 };
            framing.CameraEye += new Vector3(4, 3, 2); framing.CameraTarget += Vector3.One;
            framing.FitCamera(framingArgs); var framingEye = framing.CameraEye;
            for (int framingFrame = 0; framingFrame < 16; framingFrame++) framing._Process(1d / 240);
            if (framing.CameraEye != framingEye) throw new InvalidOperationException("Render frames advanced the camera-fit source clock.");
            framing.AdvancePresentation(); if (framing.CameraEye == framingEye || !Mathf.IsEqualApprox((framing.CameraEye.X - framingEye.X) * 64, Mathf.Round((framing.CameraEye.X - framingEye.X) * 64))) throw new InvalidOperationException("Camera-fit response lost its source-tick quantization.");
            framing.BeginCameraFrame(); if (framing.CameraFit != null) throw new InvalidOperationException("An explicit shot kept automatic fitting active.");
            framing.RestoreCameraFrame(); if (framing.CameraFit == null) throw new InvalidOperationException("Restoring a shot lost its automatic framing owner.");
            int framingInterrupted = 0;
            framing.MoveCamera(CameraPart.Eye, new(0, 10, -100), 1, 100, receipt: new PresentationReceipt(1001, 0, 1), completed: (in PresentationReceipt _, bool interrupted) => { if (interrupted) framingInterrupted++; });
            framing.FitCamera(framingInvalid); if (framingInterrupted != 0 || !framing.CameraTracks[(int)CameraPart.Eye].Active) throw new InvalidOperationException("Invalid framing interrupted an owned camera motion.");
            framing.FitCamera(framingArgs); if (framingInterrupted != 1 || System.Array.Exists(framing.CameraTracks, static track => track.Active)) throw new InvalidOperationException("Framing did not acknowledge its replaced camera motion exactly once.");
            framing.FollowCamera("0"); if (framing.CameraFit != null) throw new InvalidOperationException("Follow mode retained automatic fitting.");
            framing.Actors["0"].Position = Vector3.Zero; framingArgs = new CameraFitting { Actors = ["0"], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Response = .5f, Snap = true };
            framing.FitCamera(framingArgs); framing.AdvancePresentation();
            var fitEyeGoal = framing.CameraEye; var fitTargetGoal = framing.CameraTarget; framingArgs.Snap = false;
            int fitWaits = 0; framing.PrepareCameraWaits(); int fitReceipt = 1100; CameraPart[] fitComponents = [CameraPart.Eye, CameraPart.Target]; CameraCompletion fitCompleted = (in PresentationReceipt _, bool _) => fitWaits++;
            foreach (string component in new[] { "eye", "target", "diagonal" })
            {
                framing.CameraEye = fitEyeGoal; framing.CameraTarget = fitTargetGoal;
                if (component == "target") framing.CameraTarget += new Vector3(0, 8f / 64, 0);
                else framing.CameraEye += component == "diagonal" ? new Vector3(6f / 64, 6f / 64, 0) : new Vector3(8f / 64, 0, 0);
                framing.FitCamera(framingArgs);
                if (framing.WaitForCamera(fitComponents, new PresentationReceipt(++fitReceipt, 0, 1), fitCompleted, 4d / 64) != Error.Ok) throw new InvalidOperationException("Camera-fit convergence wait was rejected.");
                int completedBefore = fitWaits; var beforeWaitEye = framing.CameraEye;
                for (int renderFrame = 0; renderFrame < 16; renderFrame++) framing._Process(1d / 240);
                if (fitWaits != completedBefore || framing.CameraEye != beforeWaitEye) throw new InvalidOperationException("Render frames advanced a camera-fit wait.");
                framing.AdvancePresentation(); if (fitWaits != completedBefore) throw new InvalidOperationException("Camera-fit wait ignored its strict three-dimensional distance threshold.");
                framing.AdvancePresentation(); if (fitWaits != completedBefore + 1) throw new InvalidOperationException("Camera-fit wait did not complete after both components converged.");
                framing.AdvancePresentation(); if (fitWaits != completedBefore + 1) throw new InvalidOperationException("Camera-fit wait completed more than once.");
            }
            foreach (double invalidTolerance in new[] { 0d, -2d, double.NaN, double.PositiveInfinity })
                if (framing.WaitForCamera(fitComponents, new PresentationReceipt(++fitReceipt, 0, 1), fitCompleted, invalidTolerance) != Error.InvalidData || framing.CameraWaitCount != 0) throw new InvalidOperationException("Invalid convergence tolerance installed a camera wait.");
            framing.CameraEye = fitEyeGoal + Vector3.One * 10;
            framing.WaitForCamera(fitComponents, new PresentationReceipt(++fitReceipt, 0, 1), fitCompleted);
            framing.AdvancePresentation(); if (fitWaits != 4) throw new InvalidOperationException("Legacy camera wait acquired an implicit convergence requirement.");
            framingArgs.Snap = true; framing.FitCamera(framingArgs); framing.AdvancePresentation();
            foreach (string waitClock in new[] { "actors", "presentation" })
                framing.WaitForCamera(fitComponents, new PresentationReceipt(++fitReceipt, 0, 1), fitCompleted, 4d / 64, waitClock == "actors");
            if (framing.PauseActorClock(2) != Error.Ok) throw new InvalidOperationException("Could not pause the camera wait's actor clock.");
            int waitActorTick = framing.ActorPresentationTick;
            framing.AdvancePresentation(); if (fitWaits != 5 || framing.ActorPresentationTick != waitActorTick) throw new InvalidOperationException("Actor pause either completed its camera wait or blocked a presentation-clock wait.");
            framing.AdvancePresentation(); if (fitWaits != 5) throw new InvalidOperationException("Actor-clock camera wait ignored the remaining pause.");
            framing.AdvancePresentation(); if (fitWaits != 6 || framing.CameraWaitCount != 0) throw new InvalidOperationException("Camera wait did not finish on the first resumed actor tick.");
            int rangeWaits = 0; CameraCompletion rangeCompleted = (in PresentationReceipt _, bool _) => rangeWaits++;
            foreach (double tolerance in new[] { double.Epsilon, (double)float.MaxValue })
            {
                if (framing.WaitForCamera(fitComponents, new PresentationReceipt(++fitReceipt, 0, 1), rangeCompleted, tolerance) != Error.Ok) throw new InvalidOperationException("A finite positive camera tolerance was rejected.");
                int previousRangeWaits = rangeWaits; framing.AdvancePresentation();
                if (rangeWaits != previousRangeWaits + 1) throw new InvalidOperationException("A finite convergence tolerance underflowed or overflowed its distance check.");
            }
            var emptyFit = new CameraFitting { Actors = [], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Response = .5f };
            var beforeEmptyFit = framing.CameraFit;
            if (framing.FitCamera(emptyFit) != Error.InvalidData || !ReferenceEquals(framing.CameraFit, beforeEmptyFit)) throw new InvalidOperationException("An empty fit group changed the shot without explicit permission.");
            emptyFit = new CameraFitting { Actors = [], ReferenceDistance = 8, MinimumDistance = 2, Radius = 80, ReferenceSize = new(320, 224), Response = .5f, AllowEmpty = true }; framing.CameraEye = fitEyeGoal + Vector3.Right * 8; framing.CameraTarget = fitTargetGoal + Vector3.Up * 4;
            if (framing.FitCamera(emptyFit) != Error.Ok) throw new InvalidOperationException("Explicit empty-group framing was rejected.");
            framing.Actors["0"].Position += Vector3.One * 30; framing.AdvancePresentation();
            if (!framing.CameraEye.IsEqualApprox(fitEyeGoal + Vector3.Right * 4) || !framing.CameraTarget.IsEqualApprox(fitTargetGoal + Vector3.Up * 2)) throw new InvalidOperationException("Empty framing followed a stale anchor or abandoned its last computed goal.");
            framing.FollowCamera("0");
            framing.CameraEye = new(7, 8, 9); framing.CameraTarget = new(1, 2, 3);
            if (framing.FitCamera(emptyFit) != Error.Ok) throw new InvalidOperationException("Initial empty-group framing was rejected.");
            framing.AdvancePresentation();
            if (framing.CameraEye != new Vector3(7, 8, 9) || framing.CameraTarget != new Vector3(1, 2, 3)) throw new InvalidOperationException("Initial empty framing invented a camera goal.");
            await scenes.RetireRenderedNode(framing); framingViewport.Free();
            foreach (var aspectMode in new[] { Camera3D.KeepAspectEnum.Height, Camera3D.KeepAspectEnum.Width })
            {
                Vector3? referenceViewportEye = null;
                foreach (var viewportSize in new[] { new Vector2I(320, 224), new Vector2I(1280, 720), new Vector2I(1280, 800) })
                {
                    var fitViewport = new SubViewport { Size = viewportSize }; AddChild(fitViewport);
                    var aspectFraming = new FieldScene(); fitViewport.AddChild(aspectFraming); aspectFraming.SetPhysicsProcess(false);
                    if (aspectFraming.LoadField(new() { ["schema"] = 1, ["models"] = new GArray(), ["walkmeshes"] = new GArray(), ["objects"] = Json.ParseString("""[{"id":0,"sprite":true,"position":[-16,0,0]},{"id":1,"sprite":true,"position":[16,0,0]}]""") }, new()) != Error.Ok) throw new InvalidOperationException("Aspect framing scene did not load.");
                    aspectFraming.Camera.KeepAspect = aspectMode; aspectFraming.Camera.SetFrustum(224f * .05f / 512f, new(0, 52f * .05f / 512f), .05f, 2000);
                    if (aspectFraming.FitCamera(new CameraFitting { Actors = ["0", "1"], ReferenceDistance = 64, MinimumDistance = 16, Radius = 120, ReferenceSize = new(320, 224), Response = 1 }) != Error.Ok) throw new InvalidOperationException("Aspect framing command was rejected.");
                    if (viewportSize == new Vector2I(320, 224))
                    {
                        var nativeReference = aspectFraming.Camera.GetCameraProjection();
                        var authoredReference = Projection.CreateFrustumAspect(aspectFraming.Camera.Size, 320f / 224, aspectFraming.Camera.FrustumOffset, .05f, 2000, false);
                        if (!nativeReference.X.IsEqualApprox(authoredReference.X) || !nativeReference.Y.IsEqualApprox(authoredReference.Y) || !nativeReference.Z.IsEqualApprox(authoredReference.Z) || !nativeReference.W.IsEqualApprox(authoredReference.W)) throw new InvalidOperationException("Reference fit projection differs from Godot's actual source-aspect frustum.");
                    }
                    aspectFraming.AdvancePresentation();
                    if (referenceViewportEye.HasValue && !aspectFraming.CameraEye.IsEqualApprox(referenceViewportEye.Value)) throw new InvalidOperationException("Reference framing changed with the output window aspect.");
                    referenceViewportEye = aspectFraming.CameraEye; await scenes.RetireRenderedNode(aspectFraming); fitViewport.Free();
                }
            }
            GD.Print("FIELD_CAMERA_REFERENCE_ASPECT_CONTRACT_OK original=1 widescreen=1 sixteen_ten=1 aspect_modes=2");
            GD.Print("FIELD_CAMERA_FIT_CONTRACT_OK selected_anchors=1 projected_radius=1 depth=1 source_clock=1 quantized_response=1 invalid_preservation=1 shot_restore=1 convergence_wait=3 strict_distance=1 render_independent=1 legacy_wait=1 actor_pause=1 empty_group_preserves_goal=1");
            foreach (bool interpolate in new[] { false, true })
            {
                scenes.PresentationInterpolation = interpolate;
                var sized = new FieldScene(); AddChild(sized); sized.SetPhysicsProcess(false);
                var sizedDocument = Json.ParseString("""{"schema":1,"objects":[{"id":0,"model":0,"position":[0,0,0]},{"id":1,"sprite":true,"position":[0,0,0]}],"walkmeshes":[],"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[0,0,0],[1,0,0],[0,1,0]],"uv":[[0,0],[0,0],[0,0]],"colors":[[1,0,0,1],[0,1,0,1],[0,0,1,1]]}]}]}]}""").AsGodotDictionary();
                if (sized.LoadField(sizedDocument, new()) != Error.Ok) throw new InvalidOperationException("Screen-size fixture failed to load.");
                sized.Actors["0"].Scale = Vector3.One * 2;
                var sizeArgs = new ModelScreenScale(32,new(320,224));
                if (sized.SetModelScreenScale("0",sizeArgs) != Error.Ok) throw new InvalidOperationException("Model screen sizing was rejected.");
                foreach (float fov in new[] { 40f, 70f, 100f }) foreach (float depth in new[] { 5f, 10f, 20f })
                {
                    scenes.RestorePresentationPoses(); sized.Camera.SetPerspective(fov, .05f, 1000); sized.Camera.GlobalTransform = new(Basis.Identity, new Vector3(0, 0, depth)); sized.PresentationTick++;
                    sized.CommitPresentationFrame(); scenes.AdvanceRenderFrame(1d / 60); scenes.AdvanceRenderFrame(1d / 60); sized._Process(0);
                    var model = sized.Actors["0"].GetChild<MeshInstance3D>(0); float factor = depth * 32 / (sized.Camera.GetCameraProjection().Y.Y * 112);
                    if (!model.GlobalBasis.Scale.IsEqualApprox(Vector3.One * (factor * 2)) || sized.Actors["0"].Scale != Vector3.One * 2) throw new InvalidOperationException("Model sizing depends on depth/FOV or changed the actor scale.");
                    long allocated = GC.GetAllocatedBytesForCurrentThread(); for (int frame = 0; frame < 120; frame++) sized._Process(0);
                    if (GC.GetAllocatedBytesForCurrentThread() - allocated > 16384 || !model.GlobalBasis.Scale.IsEqualApprox(Vector3.One * (factor * 2))) throw new InvalidOperationException("Screen-size rendering compounds scale or allocates per frame.");
                    scenes.RestorePresentationPoses(); if (model.Transform != Transform3D.Identity || model.TopLevel) throw new InvalidOperationException("Visual screen sizing leaked into the source mesh pose.");
                }
                var invalidSize = sizeArgs with { InverseQuantum=-1 };
                if (sized.SetModelScreenScale("0",invalidSize) != Error.InvalidData) throw new InvalidOperationException("Invalid projection quantization was accepted.");
                var quantizedSize = sizeArgs with { DepthQuantum=1d/64,FocalQuantum=1,InverseQuantum=1d/2048,ScaleQuantum=1d/4096 };
                if (sized.SetModelScreenScale("0",quantizedSize) != Error.Ok) throw new InvalidOperationException("Quantized screen sizing was rejected.");
                foreach (int units in new[] { 320, 641, 1296 })
                {
                    scenes.RestorePresentationPoses(); sized.Camera.SetPerspective(70, .05f, 1000); sized.Camera.GlobalTransform = new(Basis.Identity, new Vector3(0, 0, units / 64f)); sized.PresentationTick++;
                    sized.CommitPresentationFrame(); scenes.AdvanceRenderFrame(1d / 60); scenes.AdvanceRenderFrame(1d / 60); sized._Process(0);
                    int focal = (int)Math.Round(sized.Camera.GetCameraProjection().Y.Y * 112); int inverse = focal * 4096 / units; float factor = (0x1000000 / inverse / 2) / 4096f;
                    if (!sized.Actors["0"].GetChild<MeshInstance3D>(0).GlobalBasis.Scale.IsEqualApprox(Vector3.One * (2 * factor))) throw new InvalidOperationException("Reciprocal projection quantization changed operation order.");
                }
                if (sized.SetModelScreenScale("0",sizeArgs) != Error.Ok) throw new InvalidOperationException("Continuous screen sizing did not resume.");
                foreach (float depth in new[] { 5f, 20f })
                {
                    scenes.RestorePresentationPoses(); sized.Camera.SetOrthogonal(8, .05f, 1000); sized.Camera.GlobalTransform = new(Basis.Identity, new Vector3(0, 0, depth)); sized.PresentationTick++;
                    sized.CommitPresentationFrame(); scenes.AdvanceRenderFrame(1d / 60); scenes.AdvanceRenderFrame(1d / 60); sized._Process(0);
                    float factor = 32 / (sized.Camera.GetCameraProjection().Y.Y * 112);
                    if (!sized.Actors["0"].GetChild<MeshInstance3D>(0).GlobalBasis.Scale.IsEqualApprox(Vector3.One * (factor * 2))) throw new InvalidOperationException("Orthographic screen sizing depends on depth.");
                }
                if (sized.SetActorModelRotation("0", Vector3.Axis.Y, .5f) != Error.Ok) throw new InvalidOperationException("Screen-sized model rotation was rejected.");
                sized._Process(0); scenes.RestorePresentationPoses();
                if (!sized.Actors["0"].GetChild<MeshInstance3D>(0).Basis.IsEqualApprox(new Basis(Vector3.Up, .5f))) throw new InvalidOperationException("Screen sizing lost an authored rotation.");
                if (sized.SetModel("0", 0) != Error.Ok) throw new InvalidOperationException("Screen-sized model replacement failed.");
                sized._Process(0); scenes.RestorePresentationPoses();
                if (sized.Actors["0"].GetChild<MeshInstance3D>(0).Transform != Transform3D.Identity) throw new InvalidOperationException("Replacement retained a retired model pose.");
                if (sized.ClearModelScreenScale("0") != Error.Ok) throw new InvalidOperationException("Screen-size mode did not disable.");
                sized._Process(0); if (sized.Actors["0"].GetChild<MeshInstance3D>(0).Scale != Vector3.One) throw new InvalidOperationException("Disabling screen sizing retained visual scale.");
                if (sized.SetModelScreenScale("0",sizeArgs) != Error.Ok ||
                    sized.SetTransformTrack("removal", Json.ParseString("""{"positions":[[0,0,0],[1,0,0]],"rotations":[[0,0,0,1],[0,0,0,1]],"hz":30}""").AsGodotDictionary()) != Error.Ok ||
                    sized.ApplyCharacterCue(new() { Kind = CharacterCueKind.TransformTrack, Actor = "0", Target = "removal" }) != Error.Ok)
                    throw new InvalidOperationException("Removal with active model scaling and track could not be prepared.");
                sized.ActorCollisionSurfaces.Add("0"); sized.ActorSpriteMirrors["0"] = true; sized.ActorInteractionAngles["0"] = 1;
                var childActor = new Node3D(); sized.Actors["0"].AddChild(childActor); sized.Actors["child"] = childActor;
                if (sized.SetModel("child", 0) != Error.Ok || sized.ApplyCharacterCue(new() { Kind = CharacterCueKind.TransformTrack, Actor = "child", Target = "removal" }) != Error.Ok)
                    throw new InvalidOperationException("Registered descendant removal could not be prepared.");
                int removedWait = 0; sized.PrepareActorConditions(1);
                sized.WaitForActorMotion("0", MotionMeasure.PositionX, new(1000, ThresholdComparison.Greater), new PresentationReceipt(1300, 0, 1), (in PresentationReceipt _, in ActorConditionResult result) => { if (result.End == ActorConditionEnd.Removed) removedWait++; });
                using var particleImage = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); particleImage.Fill(Colors.White);
                var particleTexture = ImageTexture.CreateFromImage(particleImage);
                if (sized.PrepareTexturePatch("replacement",new Dictionary<string,Texture2D> { [""]=particleTexture })!=Error.Ok || sized.ApplyTexturePatch("replacement")!=Error.Ok || sized.Materials.Count==0 || sized.Materials[0].AlbedoTexture!=particleTexture) throw new InvalidOperationException("Prepared texture resources did not bind their actual field materials.");
                long patchBefore=GC.GetAllocatedBytesForCurrentThread();
                for (int repeat=0;repeat<1024;repeat++) sized.ApplyTexturePatch("replacement");
                if (GC.GetAllocatedBytesForCurrentThread()!=patchBefore || sized.ApplyTexturePatch("missing")!=Error.FileMissingDependencies || sized.Materials[0].AlbedoTexture!=particleTexture) throw new InvalidOperationException("Texture patch dispatch allocates or invalid resource selection changes the actual materials.");
                sized.ParticleShapes["0"] = new(particleTexture, Vector2.One, Vector2.Zero, false);
                sized.PrepareParticles(new int[] { 1,0,0,0,0,0,0,0 },groups:1); sized.SelectParticleBank(0,1,0,100); sized.CurrentParticleBank.Shape="0";
                if (sized.StartParticles("0") != Error.Ok) throw new InvalidOperationException("Owned particles could not be prepared.");
                sized.AdvancePresentation(); sized._Process(0);
                if (sized.RemoveActor("0") != Error.Ok || removedWait != 1 || sized.Actors.ContainsKey("child") || sized.ActorConditionCount != 0 || sized.ActorCollisionSurfaces.Contains("0") || sized.ActorSpriteMirrors.ContainsKey("0") || sized.ActorInteractionAngles.ContainsKey("0"))
                    throw new InvalidOperationException("Actor removal retained visual/motion state or lost a pending receipt.");
                sized._Process(0);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (sized.ApplyCharacterCue(new CharacterCue { Kind = CharacterCueKind.Visible, Actor = "1", Flag = true }) != Error.Ok) throw new InvalidOperationException("Surviving actor presentation was rejected.");
                sized._Process(0); sized.AdvancePresentation();
                await scenes.RetireRenderedNode(sized);
            }
            scenes.PresentationInterpolation = interpolation;
            GD.Print("FIELD_MODEL_SCREEN_SCALE_CONTRACT_OK depth=3 fov=3 interpolation=2 quantized_reciprocal=3 orthographic=2 no_compounding=1 source_pose=1 model_replacement=1 invalid_preservation=1 allocations_bounded=1 removed_actor_tracks=1 removed_model_scale=1 removed_motion_wait=1 removed_registered_descendants=1 removed_particles_before_tick=1");
            var cueOwners = new FieldScene(); AddChild(cueOwners); cueOwners.SetPhysicsProcess(false);
            if (cueOwners.LoadField(Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[],"walkmeshes":[],"objects":[{"id":0,"sprite":true,"position":[0,0,0]},{"id":1,"sprite":true,"position":[0,0,0]}]}""").AsGodotDictionary(), new()) != Error.Ok) throw new InvalidOperationException("Relative cue scene did not load.");
            using var relativeCue = Json.ParseString("""{"schema":1,"animation_hz":60,"frames":{"0":{"size":[2,2],"offset":[0,0]}},"animations":{},"loops":{},"events":{}}""").AsGodotDictionary();
            for (int direction = 0; direction < 5; direction++)
            {
                string clip = "idle." + direction;
                relativeCue["loops"].AsGodotDictionary()[clip] = true;
                relativeCue["animations"].AsGodotDictionary()[clip] = Json.ParseString("""[{"frame":0,"ticks":3}]""");
                relativeCue["events"].AsGodotDictionary()[clip] = Json.ParseString("""[{"tick":0,"type":"command","command":{"type":"sprite.style","args":{"color":[0.5,0.5,0.5,1]}}},{"tick":1,"type":"command","command":{"type":"sprite.style","args":{"color_delta":[-0.25,0.25,0],"color_bounds":[0,1]}}},{"tick":1,"type":"command","command":{"type":"actor.offset","args":{"offset":{"x":0.25,"y":0,"z":0}}}},{"tick":1,"type":"command","command":{"type":"actor.turn","args":{"radians":1.5707963267948966}}},{"tick":2,"type":"command","command":{"type":"actor.visible","args":{"visible":false}}}]""");
            }
            if (CharacterAsset.Load(relativeCue, new() { ["0"] = texture }, cueOwners.PresentationHz, out var relativeAsset) != Error.Ok || cueOwners.SetCharacter("0", relativeAsset) != Error.Ok || cueOwners.SetCharacter("1", relativeAsset) != Error.Ok || cueOwners.Actors["0"].GetNode<AnimatedSprite3D>("Sprite").SpriteFrames.GetInstanceId() != cueOwners.Actors["1"].GetNode<AnimatedSprite3D>("Sprite").SpriteFrames.GetInstanceId()) throw new InvalidOperationException("Relative cue programs did not share their immutable bank.");
            cueOwners.AdvanceCharacterAnimation("0", 1d / 60);
            var firstTint = cueOwners.SpriteTints["0"]; var secondTint = cueOwners.SpriteTints["1"];
            if (!Mathf.IsEqualApprox((float)firstTint.Value.Red, .25f) || !Mathf.IsEqualApprox((float)firstTint.Value.Green, .75f) || !Mathf.IsEqualApprox((float)secondTint.Value.Red, .5f)) throw new InvalidOperationException("A shared relative tint cue changed another actor or lost its step.");
            if (!cueOwners.Actors["0"].Position.IsEqualApprox(new Vector3(.25f, 0, 0)) || !cueOwners.Actors["1"].Position.IsZeroApprox()) throw new InvalidOperationException("A shared offset cue targeted another actor.");
            using var cueView = cueOwners.Actors["0"].GetNode<AnimatedSprite3D>("Sprite").Animation;
            if (cueOwners.AnimationStates["0"].Clip != cueView.ToString() || cueOwners.AnimationStates["0"].Elapsed != 1) throw new InvalidOperationException("A turning cue lost its directional view or source phase.");
            cueOwners.AdvanceCharacterAnimation("0", 1d / 60);
            if (cueOwners.Actors["0"].Visible || !cueOwners.Actors["1"].Visible) throw new InvalidOperationException("Relative visibility cue targeted another actor.");
            if (cueOwners.ApplySpriteStyle("1",new SpriteStyle { ColorDelta = new SpriteColor(1,0,0,0), Minimum = 1, Maximum = 0 }) != Error.InvalidData || !Mathf.IsEqualApprox((float)secondTint.Value.Red, .5f)) throw new InvalidOperationException("Invalid tint bounds changed the authoritative tint.");
            for (int tick = 0; tick < 256; tick++) cueOwners.AdvanceCharacterAnimation("0", 1d / 60);
            long cueAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 256; tick++) cueOwners.AdvanceCharacterAnimation("0", 1d / 60);
            long cueBytes = GC.GetAllocatedBytesForCurrentThread() - cueAllocated;
            if (cueBytes != 0) throw new InvalidOperationException($"Typed animation cues allocated {cueBytes} bytes in 256 ticks.");
            GD.Print($"FIELD_TYPED_CUE_ALLOCATION ticks=256 bytes={cueBytes} turning=1 styling=1 visibility=1 offset=1");
            cueOwners.Free();
            GD.Print("FIELD_RELATIVE_CUE_CONTRACT_OK shared_bank=1 independent_clocks=1 relative_owner=1 tint_delta=1 invalid_bounds_preserved=1");
            GD.Print("FIELD_PRESENTATION_CONTRACT_OK collision_regions=1 moving_target=1 camera_visibility=4 linear_light=1");
            await GetNode<SceneManager>("/root/SceneManager").RetireRenderedNode(field); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
