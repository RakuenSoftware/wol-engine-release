using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

/// <summary>An actor owns one travel record. The active-job index refers to it without copying it.</summary>
public enum ActorTravelEnd : byte { Arrived, Interrupted, Removed, Blocked }
public delegate void ActorTravelCompletion(in PresentationReceipt receipt, ActorTravelEnd ending);
public readonly record struct ActorTravelOptions(Vector3 Destination, bool HasHeight = true, float? Speed = null,
    int? Ticks = null, int? GroundLayer = null, int? MaxTicks = null, bool? FollowSurface = null,
    bool Jump = false, double? GravityPerTick = null, float? ArrivalFacing = null, bool ShowOnStart = false, bool HideOnArrival = false, bool KeepFacing = false);

public sealed class ActorTravelState(string actor)
{
    public string Actor { get; } = actor;
    public string? Follow;
    public PresentationReceipt? Receipt;
    public ActorTravelCompletion? Completion;
    public Vector3 Start, End;
    public int Tick, Ticks, Triangle = -1;
    public bool FollowSurface;
    public bool HideOnArrival;
    public float Arc;
    public float? ArrivalFacing;
    public bool Approach;
    public float Speed, StopRadius, PositionQuantum;
    public int BlockedTicks, BlockedLimit;
    public Vector3 PreviousPosition;

    public void Move(Vector3 start, Vector3 end, int tick, int ticks)
    {
        Start = start; End = end; Tick = tick; Ticks = ticks;
        Follow = null; FollowSurface = false; Triangle = -1; Arc = 0; ArrivalFacing = null; Approach = false; HideOnArrival = false;
    }
    public void FollowActor(string target, int tick, int ticks)
    {
        Follow = target; Tick = tick; Ticks = ticks;
        FollowSurface = false; Triangle = -1; Arc = 0; ArrivalFacing = null; Approach = false; HideOnArrival = false;
    }
}
