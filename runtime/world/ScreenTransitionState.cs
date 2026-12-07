using Godot;

namespace Wol.Engine.World;

public struct ColorTransition
{
    public bool Active, ActorClock;
    public Color Start, End;
    public int Tick, Ticks;
    public Color Advance(int tick)
    {
        float ratio = System.Math.Min(1, (float)(tick - Tick) / Ticks);
        if (ratio >= 1) Active = false;
        return Start.Lerp(End, ratio);
    }
}

public struct WarpTransition
{
    public bool Active, Stop;
    public Vector2 AmplitudeStart, AmplitudeEnd, FrequencyStart, FrequencyEnd, SpeedStart, SpeedEnd;
    public int Tick, Ticks;
}

public enum ActorRotationEnd : byte { Finished, Interrupted, Removed }
public delegate void ActorRotationCompletion(in Wol.Engine.Flow.PresentationReceipt receipt, ActorRotationEnd ending);
public readonly record struct ActorRotation(float Start, float End, int Tick, int Ticks,
    Wol.Engine.Flow.PresentationReceipt? Receipt, ActorRotationCompletion? Completed);
public enum PositionRounding : byte { Floor, Ceiling, Nearest }
public readonly record struct AttachmentRounding(PositionRounding X = PositionRounding.Floor, PositionRounding Y = PositionRounding.Floor, PositionRounding Z = PositionRounding.Floor);
public sealed class ActorAttachment
{
    public required string Actor;
    public string Target = "", AnchorName = "", PositionActor="";
    public Node3D Anchor = null!;
    public Vector3 Offset;
    public PositionAxes Axes;
    public int Depth;
    public int TargetDrawingAnchor=-1, SubjectDrawingAnchor=-1;
}

public sealed class RigRootMotionState
{
    public required Vector3[] Deltas;
    public float Period, Phase, HeadingOffset;
    public bool Loop;
}
