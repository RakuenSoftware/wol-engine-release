using System;
using Godot;
using Wol.Engine.Flow;
using Wol.Engine.World;

/// <summary>Stepped rig node tracks, and the step period, groups and group wait of an authored camera shot.</summary>
public static class SteppedTrackContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        using (var geometry = Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[],"objects":[{"id":0,"position":[0,0,0],"sprite":true},{"id":1,"position":[2,0,0],"sprite":true}],"walkmeshes":[]}""").AsGodotDictionary())
        using (var textures = new Godot.Collections.Dictionary())
            if (field.LoadField(geometry, textures) != Error.Ok) throw new InvalidOperationException("Stepped track geometry did not load.");
        var root = new Node3D(); var joint = new Node3D { Name = "Joint" }; root.AddChild(joint); var player = new AnimationPlayer(); var library = new AnimationLibrary();
        var clip = new Animation { Length = 1 }; int clipTrack = clip.AddTrack(Animation.TrackType.Rotation3D); clip.TrackSetPath(clipTrack, "Joint");
        clip.RotationTrackInsertKey(clipTrack, 0, Quaternion.Identity); clip.RotationTrackInsertKey(clipTrack, 1, new Quaternion(Vector3.Back, 1)); library.AddAnimation("turn", clip);
        player.AddAnimationLibrary("", library); root.AddChild(player);
        if (field.PrepareRigBank("0", "default", root) != Error.Ok || field.ActivateRig(field.Rigs["0"]) != Error.Ok || field.BindAttachmentAnchor("0", "Joint", out _) != Error.Ok) throw new InvalidOperationException("The stepped track rig did not bind.");
        var turning = new RigAnimation { Clips = ["turn"], Loop = true }; var stop = new RigAnimation { Stop = true };
        if (field.PrepareRigAnimation("0", turning) != Error.Ok || field.PlayRigAnimation("0", turning) != Error.Ok) throw new InvalidOperationException("The stepped track clip did not play.");
        field.AdvancePresentation();
        // Invalid requests leave the rig alone.
        var spin = new RigNodeTrackRequest("Joint", RigNodeChannel.Rotation, RigNodeCurve.Accelerate, Vector3.Zero, new(.125f, 0, 0), 4, 2, Continue: true);
        if (field.StartRigNodeTrack("missing", spin) != Error.DoesNotExist || field.StartRigNodeTrack("0", spin with { Node = "Absent" }) != Error.DoesNotExist || field.StartRigNodeTrack("0", spin with { Steps = 0 }) != Error.InvalidData ||
            field.StartRigNodeTrack("0", spin with { Period = 0 }) != Error.InvalidData || field.StartRigNodeTrack("0", spin with { End = new(float.NaN, 0, 0) }) != Error.InvalidData || field.Rigs["0"].NodeTracks.Count != 0) throw new InvalidOperationException("An invalid node track changed the rig.");
        // Accelerate: the rate grows by the change for `steps` steps, then holds; the node is drawn between steps.
        if (field.StartRigNodeTrack("0", spin) != Error.Ok) throw new InvalidOperationException("A node track did not start.");
        float angle = 0, rate = 0;
        for (int step = 1; step <= 7; step++)
        {
            float previous = angle; if (step <= 4) rate += .125f; angle += rate;
            field.AdvancePresentation(); if (!Mathf.IsEqualApprox(joint.Basis.Orthonormalized().GetEuler(EulerOrder.Xyz).X, (previous + angle) / 2, .0005f)) throw new InvalidOperationException("A node track was not drawn between its steps.");
            field.AdvancePresentation(); if (!Mathf.IsEqualApprox(joint.Basis.Orthonormalized().GetEuler(EulerOrder.Xyz).X, angle, .0005f)) throw new InvalidOperationException("An accelerating node track left its sum at step " + step);
        }
        // A second track on the channel replaces the first; a stop releases it and the node holds.
        if (field.StartRigNodeTrack("0", new("Joint", RigNodeChannel.Rotation, RigNodeCurve.Linear, Vector3.Zero, new(1, 0, 0), 4, 1)) != Error.Ok || field.Rigs["0"].NodeTracks.Count != 1 || !Mathf.IsEqualApprox(joint.Basis.GetEuler(EulerOrder.Xyz).X, 0, .0005f)) throw new InvalidOperationException("A replacing linear track did not write its start.");
        for (int step = 1; step <= 6; step++) { field.AdvancePresentation(); if (!Mathf.IsEqualApprox(joint.Basis.GetEuler(EulerOrder.Xyz).X, Math.Min(step, 4) / 4f, .0005f)) throw new InvalidOperationException("A linear node track left its ramp."); }
        if (field.StartRigNodeTrack("0", new("Joint", RigNodeChannel.Position, RigNodeCurve.Approach, Vector3.Zero, new(10, 0, 0), 4, 1, Quantum: 1)) != Error.Ok || field.Rigs["0"].NodeTracks.Count != 2) throw new InvalidOperationException("A second channel did not get its own track.");
        int[] approach = { 2, 4, 5, 6, 7, 10, 10 };
        foreach (int expected in approach) { field.AdvancePresentation(); if (!Mathf.IsEqualApprox(joint.Position.X, expected, .0005f)) throw new InvalidOperationException($"An approaching node track reached {joint.Position.X} instead of {expected}."); }
        if (field.PlayRigAnimation("0", stop) != Error.Ok || field.Rigs["0"].NodeTracks.Count != 0 || field.ClearRigNodeTracks("missing") != Error.DoesNotExist) throw new InvalidOperationException("A stop kept the rig's node tracks.");
        var heldBasis = joint.Basis; field.AdvancePresentation(); if (!joint.Basis.IsEqualApprox(heldBasis)) throw new InvalidOperationException("A released node moved.");
        // A plan carries its node tracks: playing it clears the earlier tracks and starts its own with its clips.
        using (var planDocument = System.Text.Json.JsonDocument.Parse("""{"clips":["turn"],"loop":true,"node_tracks":[{"node":"Joint","channel":"position","curve":"accelerate","start":[0.5,0,0],"end":[0,0,0],"steps":1,"continue":true}]}"""))
        {
            var planned = RigAnimation.Load(planDocument.RootElement);
            if (planned.NodeTracks.Length != 1 || field.PrepareRigAnimation("0", planned) != Error.Ok) throw new InvalidOperationException("A plan's node track did not load.");
            var missingNode = new RigAnimation { Clips = ["turn"], NodeTracks = [planned.NodeTracks[0] with { Node = "Absent" }] };
            if (field.PrepareRigAnimation("0", missingNode) != Error.DoesNotExist) throw new InvalidOperationException("A plan's node track bound a missing node.");
            field.Rigs["0"].Anchors.Remove("Joint");
            var rebound = field.PrepareRigAnimation("0", RigAnimation.Load(planDocument.RootElement)); if (rebound != Error.Ok || !field.Rigs["0"].Anchors.ContainsKey("Joint")) throw new InvalidOperationException($"Preparing a plan did not bind its track node: {rebound}.");
            if (field.StartRigNodeTrack("0", new("Joint", RigNodeChannel.Scale, RigNodeCurve.Linear, Vector3.One, Vector3.One * 2, 4, 1)) != Error.Ok) throw new InvalidOperationException("A scale track did not start.");
            float origin = joint.Position.X;
            if (field.PlayRigAnimation("0", planned) != Error.Ok || field.Rigs["0"].NodeTracks.Count != 1 || field.Rigs["0"].NodeTracks[0].Channel != RigNodeChannel.Position) throw new InvalidOperationException("Playing a plan kept earlier tracks or lost its own.");
            for (int step = 1; step <= 5; step++) { field.AdvancePresentation(); if (!Mathf.IsEqualApprox(joint.Position.X, origin + .5f * step, .0005f)) throw new InvalidOperationException($"A plan's constant-rate track reached {joint.Position.X} at step {step}."); }
            try { using var bad = System.Text.Json.JsonDocument.Parse("""{"clips":["turn"],"node_tracks":[{"node":"Joint","channel":"spin","curve":"linear","start":[0,0,0],"end":[0,0,0],"steps":1}]}"""); RigAnimation.Load(bad.RootElement); throw new InvalidOperationException("An invalid plan track loaded."); }
            catch (ArgumentException) { }
            if (field.PlayRigAnimation("0", stop) != Error.Ok || field.Rigs["0"].NodeTracks.Count != 0) throw new InvalidOperationException("A stop kept a plan's node track.");
        }
        GD.Print("FIELD_RIG_NODE_TRACK_CONTRACT_OK accelerate=1 linear=1 approach=1 between_steps=1 replace=1 stop_releases=1 invalid_preservation=1 plan_tracks=1");

        // A shot channel with a step period of two ticks approaches by 1/steps per step, and a group wait returns one
        // period after the step that no longer moves.
        field.CameraScriptMode = true; field.CameraEye = new(0, 0, 8); field.CameraTarget = Vector3.Zero; field.BeginCameraFrame(); field.PrepareCameraWaits();
        if (field.SetCameraFrameChannel(CameraChannel.Distance, 0, 100, 8, CameraCurve.Approach, 1, period: 0) != Error.InvalidData || field.SetCameraFrameChannel(CameraChannel.Distance, 0, 100, 8, CameraCurve.Approach, 1, period: 2, group: 3) != Error.Ok) throw new InvalidOperationException("A stepped shot channel was not accepted.");
        int completions = 0; CameraCompletion done = (in PresentationReceipt _, bool _) => completions++;
        if (field.WaitForCamera([], new(7000, 0, 1), done, frameGroup: 3, period: 2) != Error.Ok || field.WaitForCamera([], new(7000, 0, 2), done, frameGroup: 4, period: 2) != Error.Ok || field.WaitForCamera([], new(7000, 0, 3), done, period: 0) != Error.InvalidData) throw new InvalidOperationException("A shot group wait was not accepted.");
        int value = 0, moving = 0, ticks = 0;
        while (field.CameraWaitCount != 0 && ticks < 200)
        {
            field.AdvancePresentation(); ticks++;
            if (ticks == 2 && (completions != 1 || !field.CameraFrame.Moving(3) || field.CameraFrame.Moving(4))) throw new InvalidOperationException("A wait for an idle group did not take one period.");
            if (ticks % 2 != 0) continue;
            int share = (100 - value) / 4; if (share != 0) { value += share; moving++; } else value = 100;
            if (!Mathf.IsEqualApprox(field.CameraFrame.Distance, value, .0005f)) throw new InvalidOperationException($"Shot step {ticks / 2}: {field.CameraFrame.Distance} instead of {value}.");
        }
        if (completions != 2 || ticks != 2 * (moving + 1)) throw new InvalidOperationException($"A shot group wait took {ticks} ticks for {moving} moving steps.");
        field.RestoreCameraFrame(); field.QueueFree();
        GD.Print("FIELD_STEPPED_SHOT_CONTRACT_OK step_period=2 group_wait=1 idle_group_period=1 moving_steps=" + moving);
    }
}
