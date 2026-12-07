using Godot;
using System;

namespace Wol.Engine.Contracts;

/// <summary>Independent expectations for exact camera anchors and render-only interpolation.</summary>
public partial class InterpolationContracts : Node
{
    public override void _Ready()
    {
        try
        {
            var scenes = GetNodeOrNull<SceneManager>("/root/SceneManager");
            if (scenes == null) { scenes = new SceneManager(); AddChild(scenes); }
            scenes.SetProcess(false); scenes.PresentationInterpolation = true;
            foreach (int renderHz in new[] { 30, 60, 120, 240 })
            {
                var anchor = new Node3D(); AddChild(anchor); var camera = new Camera3D(); anchor.AddChild(camera);
                scenes.CapturePresentationPose(camera, 1d / 30, 0);
                anchor.Position = new Vector3(4, 0, 0); scenes.CapturePresentationPose(camera, 1d / 30, 1);
                int perKey = renderHz / 30;
                for (int frame = 0; frame <= perKey; frame++)
                {
                    scenes.AdvanceRenderFrame(1d / renderHz); float expected = frame * 4f / perKey;
                    if (!Mathf.IsEqualApprox(camera.GlobalPosition.X, expected) || anchor.Position.X != 4) throw new InvalidOperationException($"{renderHz} Hz changed a camera anchor or authoritative actor position at frame {frame}.");
                }
                scenes.RestorePresentationPoses();
                if (camera.TopLevel || camera.Position != Vector3.Zero) throw new InvalidOperationException("Visual interpolation leaked into authoritative local coordinates.");
                anchor.Free(); scenes.AdvanceRenderFrame(0);
            }
            var path = new Camera3D(); AddChild(path); path.Position = Vector3.Right;
            scenes.CapturePresentationPose(path, 3d / 120, 0);
            path.Position = Vector3.Right * 2; scenes.CapturePresentationPose(path, 3d / 120, 1);
            float[] expectedPath = { 1, 4f / 3, 5f / 3, 2, 2.25f, 2.5f, 2.75f, 3 };
            for (int frame = 0; frame < expectedPath.Length; frame++)
            {
                if (frame == 3) { scenes.RestorePresentationPoses(); path.Position = Vector3.Right * 3; scenes.CapturePresentationPose(path, 4d / 120, 2); }
                scenes.AdvanceRenderFrame(1d / 120);
                if (!Mathf.IsEqualApprox(path.Position.X, expectedPath[frame])) throw new InvalidOperationException("The authored camera keys at render frames 1, 4 and 8 were skipped or moved.");
            }
            scenes.RestorePresentationPoses(); path.Free(); scenes.AdvanceRenderFrame(0);
            var painted = new Node3D(); AddChild(painted);
            scenes.CapturePresentationPose(painted, 1d / 30, 0, applyVisual: false);
            painted.Position = Vector3.Right * 4; scenes.CapturePresentationPose(painted, 1d / 30, 1, applyVisual: false);
            var sample = scenes.SamplePresentationPose(painted); if (sample.Transform.Origin.X != 0) throw new InvalidOperationException("Composed renderers skipped their first source anchor.");
            scenes.AdvanceRenderFrame(1d / 120); sample = scenes.SamplePresentationPose(painted);
            if (!Mathf.IsEqualApprox(sample.Transform.Origin.X, 1) || painted.Position.X != 4 || painted.TopLevel) throw new InvalidOperationException("Composed renderers use a different sampler or modify logical position.");
            painted.Free(); scenes.AdvanceRenderFrame(0);
            var hidden = new Node3D(); AddChild(hidden);
            scenes.CapturePresentationPose(hidden, 1d / 30, 0, applyVisual: false);
            hidden.Scale = Vector3.Zero; hidden.Position = Vector3.Right * 4; scenes.CapturePresentationPose(hidden, 1d / 30, 1, applyVisual: false);
            scenes.AdvanceRenderFrame(1d / 120); sample = scenes.SamplePresentationPose(hidden);
            if (!Mathf.IsEqualApprox(sample.Transform.Origin.X, 1) || !Mathf.IsEqualApprox(sample.Transform.Basis.Column0.X, .75f))
                throw new InvalidOperationException("A pose scaled to nothing did not move straight toward it.");
            hidden.Free(); scenes.AdvanceRenderFrame(0);
            var model = new Node3D(); AddChild(model); var skeleton = new Skeleton3D(); model.AddChild(skeleton); skeleton.AddBone("original");
            var first = new Quaternion(Vector3.Up, Mathf.DegToRad(170)); var last = new Quaternion(Vector3.Up, Mathf.DegToRad(-170));
            skeleton.SetBonePoseRotation(0, first); scenes.CapturePresentationPose(model, 1d / 30, 0);
            skeleton.SetBonePoseRotation(0, last); scenes.CapturePresentationPose(model, 1d / 30, 1);
            scenes.AdvanceRenderFrame(1d / 60); scenes.AdvanceRenderFrame(1d / 60);
            if (Math.Abs(skeleton.GetBonePoseRotation(0).Dot(new Quaternion(Vector3.Up, Mathf.Pi))) < .9999f) throw new InvalidOperationException("Skeletal interpolation took the long rotation arc.");
            scenes.RestorePresentationPoses();
            if (Math.Abs(skeleton.GetBonePoseRotation(0).Dot(last)) < .9999f || skeleton.GetBoneCount() != 1) throw new InvalidOperationException("Interpolation modified the authoritative pose or original rig.");
            // A command revision within one source tick updates its endpoint,
            // without creating another source tick or restarting interpolation.
            model.Position = Vector3.Zero; scenes.CapturePresentationPose(model, 1d / 30, 2, snap: true); scenes.AdvanceRenderFrame(1d / 120); scenes.RestorePresentationPoses();
            model.Position = Vector3.Right * 4; scenes.CapturePresentationPose(model, 1d / 30, 3); scenes.AdvanceRenderFrame(1d / 120); scenes.RestorePresentationPoses();
            model.Position = Vector3.Right * 8; scenes.CapturePresentationPose(model, 1d / 30, 3); scenes.AdvanceRenderFrame(1d / 120);
            if (!Mathf.IsEqualApprox(model.Position.X, 2)) throw new InvalidOperationException("An asynchronous endpoint revision restarted the render segment.");
            scenes.RestorePresentationPoses(); scenes.PresentationInterpolation = false;
            if (model.TopLevel || model.Position.X != 8) throw new InvalidOperationException("Disabling interpolation retained a sampled visual pose.");
            scenes.PresentationInterpolation = true;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 240; frame++) scenes.AdvanceRenderFrame(1d / 240);
            if (GC.GetAllocatedBytesForCurrentThread() - allocated > 4096) throw new InvalidOperationException("Render interpolation allocates per pose/frame.");
            scenes.RestorePresentationPoses(); model.Free(); scenes.AdvanceRenderFrame(0);
            foreach (bool interpolate in new[] { false, true })
            {
                scenes.PresentationInterpolation = interpolate;
                var composed = new Node3D { Position = Vector3.Right * 3 }; AddChild(composed);
                scenes.CapturePresentationPose(composed, 1d / 30, 0);
                var visual = new Transform3D(Basis.Identity.Scaled(Vector3.One * 2), Vector3.Right * 7);
                if (scenes.ApplyPresentationPose(composed, visual) != Error.Ok || composed.GlobalPosition.X != 7 || !composed.TopLevel) throw new InvalidOperationException("Composed visual pose was not applied.");
                scenes.RestorePresentationPoses();
                if (composed.Position.X != 3 || composed.Scale != Vector3.One || composed.TopLevel) throw new InvalidOperationException("Composed renderer changed its captured source pose.");
                var unknown = new Node3D(); AddChild(unknown);
                if (scenes.ApplyPresentationPose(unknown, visual) != Error.InvalidData || unknown.Transform != Transform3D.Identity) throw new InvalidOperationException("Uncaptured visual override changed a node.");
                unknown.Free(); composed.Free(); scenes.AdvanceRenderFrame(0);
            }
            scenes.PresentationInterpolation = true;
            GD.Print("INTERPOLATION_CONTRACT_OK source=30 output=30,60,120,240 exact_anchors=1,4,8 logical_ownership=1 shortest_rotation=1 original_rig=1 endpoint_revision=1 allocations_bounded=1"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
