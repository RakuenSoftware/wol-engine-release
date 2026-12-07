using System;
using System.Numerics;

namespace Wol.Engine.World;

/// <summary>The activities an actor can wait for. A walk is Walking until arrival, then Arriving while turning.</summary>
[Flags]
public enum ActorActivity : byte
{
    None = 0, Travelling = 1, Turning = 2, Animating = 4, Walking = 8,
    Arriving = 16, Routing = 32, Scaling = 64, Shaping = 128,
}

public abstract record ActorCommand(string Actor) : FieldCommand;

/// <summary>Puts an actor at a place at once.</summary>
public sealed record ActorPlace(string Actor, Vector3 Position) : ActorCommand(Actor);

/// <summary>Turns an actor to a heading at once.</summary>
public sealed record ActorFace(string Actor, float Heading) : ActorCommand(Actor);

/// <summary>Turns an actor to a heading (direction -1, 1, or 0 the shorter way) over <paramref name="Frames"/>, or else at a rate in frames a turn.</summary>
public sealed record ActorTurn(string Actor, float Heading, int Direction, float? Frames, float FramesPerTurn) : ActorCommand(Actor);

/// <summary>A straight move that keeps the facing, at a rate in frames a unit; a relative destination is from where the actor stands.</summary>
public sealed record ActorGlide(string Actor, Vector3 Destination, bool Relative, float FramesPerUnit) : ActorCommand(Actor);

/// <summary>
/// A turn toward the destination, a glide there and a turn to the heading (none for none); with both rates 0 a step
/// there at once, facing the heading or the way it went.
/// </summary>
public sealed record ActorWalkTo(string Actor, Vector3 Destination, bool Relative, float? Heading, float FramesPerUnit, float FramesPerTurn) : ActorCommand(Actor);

/// <summary>A rig clip now, or once the running clip ends (<paramref name="Queue"/>); without a loop given, the clip loops as it was made to.</summary>
public sealed record ActorClip(string Actor, string Clip, bool Queue, bool? Loop, float BlendSeconds, float StartSeconds) : ActorCommand(Actor);

/// <summary>Along the points in turn at a steady pace (units a frame), facing each; an empty route ends at once.</summary>
public sealed record ActorRouteTo(string Actor, Vector3[] Points, float Speed) : ActorCommand(Actor);

/// <summary>
/// Eases its body: evenly to new angles (x, y, z radians, turned x first; or by
/// them) at a rate in frames a turn (0 at once), and to a new scale over the frames.
/// </summary>
public sealed record ActorReshape(string Actor, Vector3? Angles, bool Relative, float FramesPerTurn, Vector3? Scale, float Frames) : ActorCommand(Actor);

/// <summary>The body turns about its up by half a count that climbs to the period (frames; 0 stops) and falls back, a step a frame, a 4096th of a turn a step.</summary>
public sealed record ActorSway(string Actor, int Period) : ActorCommand(Actor);

/// <summary>A tinted copy drawn behind the actor; no tint takes it away.</summary>
public sealed record ActorRimCommand(string Actor, Vector3 Offset, float Push, Vector4? Tint) : ActorCommand(Actor);

/// <summary>Waits until the actor does none of the activities.</summary>
public sealed record ActorWait(string Actor, ActorActivity Activity) : ActorCommand(Actor);
