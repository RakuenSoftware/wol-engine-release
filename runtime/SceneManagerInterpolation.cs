using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine;

public partial class SceneManager
{
    private sealed class PresentationPose
    {
        public Node3D View = null!;
        public bool OriginalTopLevel, Applied, HasFrame, FirstRender, EverRendered, Cut, ApplyVisual;
        public Node.PhysicsInterpolationModeEnum OriginalInterpolation;
        public Transform3D Local, Previous, Current;
        public double Duration, Elapsed;
        public ulong Frame;
        public int PendingFrames;
        public string Clock = "";
        public float Fraction => PendingFrames > 1 ? 1 : FirstRender ? 0 : Cut || Elapsed + 1e-9 >= Duration ? 1 : (float)Math.Clamp(Elapsed / Duration, 0, 1);
        public Transform3D Sample => Fraction == 0 ? Previous : Fraction == 1 ? Current : Blend(Previous, Current, Fraction);
        /// <summary>
        /// The pose a share of the way from one to the other: turned through the rotation between them, unless either
        /// basis has no volume (a view or bone scaled to nothing, as a hidden part is), which has no rotation to turn
        /// through; its columns and origin then move straight there.
        /// </summary>
        public static Transform3D Blend(in Transform3D from, in Transform3D to, float weight)
        {
            if (Math.Abs(from.Basis.Determinant()) > 1e-12f && Math.Abs(to.Basis.Determinant()) > 1e-12f) return from.InterpolateWith(to, weight);
            return new Transform3D(new Basis(from.Basis.Column0.Lerp(to.Basis.Column0, weight), from.Basis.Column1.Lerp(to.Basis.Column1, weight),
                from.Basis.Column2.Lerp(to.Basis.Column2, weight)), from.Origin.Lerp(to.Origin, weight));
        }
        public Skeleton3D[] Skeletons = Array.Empty<Skeleton3D>();
        public Transform3D[][] PreviousBones = Array.Empty<Transform3D[]>(), CurrentBones = Array.Empty<Transform3D[]>();
    }
    private readonly Dictionary<ulong, PresentationPose> _presentationPoses = new();
    private readonly List<ulong> _retiredPresentationPoses = new();
    private bool _presentationInterpolation = true, _presentationApplied;
    public bool PresentationInterpolation
    {
        get => _presentationInterpolation;
        set
        {
            RestorePresentationPoses(); _presentationInterpolation = value;
            foreach (var pose in _presentationPoses.Values)
            {
                pose.Previous = pose.Current; pose.Elapsed = pose.Duration;
                for (int index = 0; index < pose.CurrentBones.Length; index++) pose.CurrentBones[index].CopyTo(pose.PreviousBones[index], 0);
            }
        }
    }
    public int PresentationPoseCount => _presentationPoses.Count;

    /// <summary>Return visual nodes to their authoritative poses before simulation reads or writes them.</summary>
    public void RestorePresentationPoses()
    {
        if (!_presentationApplied) return;
        foreach (var pose in _presentationPoses.Values)
        {
            if (!pose.Applied || !GodotObject.IsInstanceValid(pose.View)) continue;
            pose.View.TopLevel = pose.OriginalTopLevel; pose.View.Transform = pose.Local;
            for (int index = 0; index < pose.Skeletons.Length; index++)
            {
                var skeleton = pose.Skeletons[index]; if (!GodotObject.IsInstanceValid(skeleton)) continue;
                for (int bone = 0; bone < Math.Min(skeleton.GetBoneCount(), pose.CurrentBones[index].Length); bone++) skeleton.SetBonePose(bone, pose.CurrentBones[index][bone]);
            }
            pose.Applied = false;
        }
        _presentationApplied = false;
    }

    /// <summary>Install native pose storage while constructing the visual, without publishing a source keyframe.</summary>
    public void PreparePresentationPose(Node3D view,bool applyVisual=true)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (applyVisual && view is CollisionObject3D) throw new ArgumentException("A collision body cannot own an interpolated visual pose.",nameof(view));
        ulong id=view.GetInstanceId();
        if (_presentationPoses.TryGetValue(id,out var installed))
        {
            if (installed.ApplyVisual!=applyVisual) throw new ArgumentException("A prepared visual has a different pose policy.",nameof(applyVisual));
            return;
        }
        var pose = new PresentationPose { View = view, OriginalTopLevel = view.TopLevel, OriginalInterpolation = view.PhysicsInterpolationMode, ApplyVisual = applyVisual };
        if (applyVisual)
        {
            var descendants=view.FindChildren("*","Skeleton3D",true,false);
            using var nativeDescendants=(Godot.Collections.Array)descendants;
            int count=descendants.Count+(view is Skeleton3D?1:0);
            if (count!=0)
            {
                pose.Skeletons=new Skeleton3D[count]; pose.PreviousBones=new Transform3D[count][]; pose.CurrentBones=new Transform3D[count][];
                int index=0; if (view is Skeleton3D root) pose.Skeletons[index++]=root;
                foreach (var node in descendants) pose.Skeletons[index++]=(Skeleton3D)node;
                for (index=0;index<count;index++) { int bones=pose.Skeletons[index].GetBoneCount(); pose.PreviousBones[index]=new Transform3D[bones]; pose.CurrentBones[index]=new Transform3D[bones]; }
            }
        }
        if (applyVisual) view.PhysicsInterpolationMode = Node.PhysicsInterpolationModeEnum.Off; _presentationPoses[id] = pose;
    }

    /// <summary>Publish a source sample. Repeated writes within one source frame update its endpoint.</summary>
    public void CapturePresentationPose(Node3D view, double sourceSeconds, ulong frame, string clock = "source", bool snap = false, bool applyVisual = true)
    {
        if (!double.IsFinite(sourceSeconds) || sourceSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(sourceSeconds));
        if (applyVisual && view is CollisionObject3D) throw new ArgumentException("Capture a visual child of a collision object, or request a read-only sample.", nameof(view));
        ulong id=view.GetInstanceId();
        if (!_presentationPoses.TryGetValue(id,out var pose)) { PreparePresentationPose(view,applyVisual); pose=_presentationPoses[id]; }
        if (pose.ApplyVisual!=applyVisual) throw new ArgumentException("A captured visual has a different pose policy.",nameof(applyVisual));
        if (pose.Applied) throw new InvalidOperationException("Restore presentation poses before changing authoritative source state.");
        bool reset = !pose.HasFrame || snap && !pose.EverRendered;
        bool next = reset || pose.Clock != clock || pose.Frame != frame;
        if (next) { pose.Previous = pose.Current; pose.Elapsed = 0; pose.FirstRender = true; pose.Cut = false; pose.PendingFrames = reset ? 0 : Math.Min(2, pose.PendingFrames + 1); }
        if (snap && pose.EverRendered) pose.Cut = true;
        pose.Local = view.Transform; pose.Current = view.GlobalTransform; pose.Duration = sourceSeconds;
        if (reset) pose.Previous = pose.Current;
        for (int index = 0; index < pose.Skeletons.Length; index++)
        {
            var skeleton = pose.Skeletons[index]; if (!GodotObject.IsInstanceValid(skeleton)) continue;
            int count = skeleton.GetBoneCount(); bool resized = pose.CurrentBones[index].Length != count;
            if (resized) { pose.PreviousBones[index] = new Transform3D[count]; pose.CurrentBones[index] = new Transform3D[count]; }
            for (int bone = 0; bone < count; bone++)
            {
                if (next && !resized) pose.PreviousBones[index][bone] = pose.CurrentBones[index][bone];
                pose.CurrentBones[index][bone] = skeleton.GetBonePose(bone);
                if (reset || resized) pose.PreviousBones[index][bone] = pose.CurrentBones[index][bone];
            }
        }
        pose.Frame = frame; pose.Clock = clock; pose.HasFrame = true;
    }

    /// <summary>Sample visual poses at render cadence; source clocks and original sprite drawings are unchanged.</summary>
    public void AdvanceRenderFrame(double delta)
    {
        if (!double.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
        _retiredPresentationPoses.Clear();
        foreach (var pair in _presentationPoses)
        {
            var pose = pair.Value; if (!GodotObject.IsInstanceValid(pose.View)) { _retiredPresentationPoses.Add(pair.Key); continue; }
            if (!pose.View.IsInsideTree()) continue;
            if (!_presentationInterpolation || !pose.HasFrame) { pose.PendingFrames = 0; continue; }
            if (pose.ApplyVisual && pose.Skeletons.Length == 0 && pose.Previous.IsEqualApprox(pose.Current)) { pose.PendingFrames = 0; pose.EverRendered = true; continue; }
            // The first rendered sample of a segment is its exact source anchor.
            // Sampling precedes time advancement, preserving the endpoint at 1x,
            // 2x, 4x and 8x output rates instead of stepping over it.
            float alpha = pose.Fraction;
            if (pose.ApplyVisual) { pose.View.TopLevel = true; pose.View.GlobalTransform = pose.Sample; }
            pose.FirstRender = false;
            for (int index = 0; index < pose.Skeletons.Length; index++)
            {
                var skeleton = pose.Skeletons[index]; if (!GodotObject.IsInstanceValid(skeleton)) continue;
                for (int bone = 0; bone < Math.Min(skeleton.GetBoneCount(), pose.CurrentBones[index].Length); bone++) skeleton.SetBonePose(bone, alpha == 0 ? pose.PreviousBones[index][bone] : alpha == 1 ? pose.CurrentBones[index][bone] : PresentationPose.Blend(pose.PreviousBones[index][bone], pose.CurrentBones[index][bone], alpha));
            }
            pose.Applied = pose.ApplyVisual; _presentationApplied |= pose.ApplyVisual; pose.EverRendered = true; pose.PendingFrames = 0; pose.Elapsed += Math.Max(0, delta);
        }
        foreach (ulong id in _retiredPresentationPoses) _presentationPoses.Remove(id);
    }
    /// <summary>Read the same sample for renderers that compose their own planes and sockets.</summary>
    public (Transform3D Transform, float Fraction) SamplePresentationPose(Node3D source)
    {
        if (!_presentationInterpolation || !_presentationPoses.TryGetValue(source.GetInstanceId(), out var pose) || !pose.HasFrame) return (source.GlobalTransform, 1);
        return (pose.Sample, pose.Fraction);
    }
    /// <summary>Compose a renderer's visual transform without changing its captured source pose.</summary>
    public Error ApplyPresentationPose(Node3D source, Transform3D visual)
    {
        if (!_presentationPoses.TryGetValue(source.GetInstanceId(), out var pose) || !pose.HasFrame || !pose.ApplyVisual || !visual.IsFinite()) return Error.InvalidData;
        source.TopLevel = true; source.GlobalTransform = visual; pose.Applied = true; _presentationApplied = true;
        return Error.Ok;
    }
    public override void _Process(double delta) => AdvanceRenderFrame(delta);
    public override void _ExitTree()
    {
        GetTree().PhysicsFrame -= RestorePresentationPoses; GetTree().ProcessFrame -= RestorePresentationPoses;
        RestorePresentationPoses();
        foreach (var pose in _presentationPoses.Values) if (pose.ApplyVisual && GodotObject.IsInstanceValid(pose.View)) { pose.View.PhysicsInterpolationMode = pose.OriginalInterpolation; pose.View.ResetPhysicsInterpolation(); }
        _presentationPoses.Clear();
        // The scene manager leaves the tree only when the tree is finalized (quit). Managed wrappers of reference-counted
        // engine objects that became unreachable (temporary images, textures, materials) hold their native reference until
        // the .NET finalizer runs them; a collection that found them shortly before shutdown left the finalizer thread
        // releasing them while the engine tore down (exit-time "Leaked unsafe reference" errors, leaked instances, and the
        // fatal reference-count / script-binding conditions). Collect and run those finalizers here, while every engine
        // server is alive; wrappers still reachable are disposed by the runtime's shutdown tracker.
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
    }
}
