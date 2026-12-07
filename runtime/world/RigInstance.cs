using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>One installed native model bank owns its player, bound clips and playback storage.</summary>
public partial class RigInstance : Node3D
{
    public string Actor { get; internal set; } = "";
    public string Bank { get; internal set; } = "";
    public float DrawingHeight { get; set; }
    public Node3D? DrawingScale { get; set; }
    public float CurrentDrawingHeight => DrawingHeight * (DrawingScale?.Scale.Y ?? 1);
    public bool FollowTerrain { get; internal set; }
    internal Node3D? HeadingNode;
    internal float HeadingOffset;
    internal bool AnimationOwnsHeading;
    public AnimationPlayer Player { get; internal set; } = null!;
    /// <summary>The bank's model and the transform it was installed with, which the actor's body is applied to.</summary>
    internal Node3D Model = null!;
    internal Transform3D ModelRest;
    /// <summary>A request that starts when the running clip reaches its end (<see cref="FieldScene.QueueRigAnimation"/>).</summary>
    internal RigAnimation? Queued;
    public IReadOnlyDictionary<string,RigAnimation> Programs { get; internal set; } = new Dictionary<string,RigAnimation>();
    internal readonly Dictionary<string,Node3D> Anchors = new();
    internal readonly List<StandardMaterial3D> Materials = new();
    internal readonly HashSet<RigAnimation> Animations = new();
    internal readonly Dictionary<StringName,Animation> Clips = new();
    internal readonly Dictionary<string,Node3D[]> PoseNodes = new();
    internal RigRibbon?[] Ribbons = [];
    internal readonly RigSequence Sequence = new() { Clips=[] };
    internal readonly RigRootMotionState Motion = new() { Deltas=[] };
    internal readonly RigPoseTransition Pose = new();
    internal readonly List<RigNodeTrack> NodeTracks = new();
}

internal sealed class RigPoseTransition
{
    public Node3D[] Nodes = [];
    public Transform3D[] Start = [], Target = [];
    public Vector3[] Angles = [], Destination = [];
    public EulerOrder Order;
    public float Elapsed, Duration,Limit;
    public bool Relative,ResumeClip;
}
