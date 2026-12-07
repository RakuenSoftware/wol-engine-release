using System.Numerics;

namespace Wol.Engine.World;

public enum CameraPart : byte { Eye, Target, Scale, Orbit, Pitch, Focal, Projection, Roll }

/// <summary>An easing curve's base shape: even, easing out (a quarter sine), in and out (a half cosine), or easing in.</summary>
public enum CameraEaseShape : byte { Linear, Out, InOut, In }

/// <summary>
/// The way a camera point travels: straight to its end; straight, its distance from the other point easing on its own
/// (Radius); round the other point to its end, its heading, distance and height each easing (Orbit); round the other
/// point by a turn, a distance scale and to a height (Turn); keeping its offset from the other point as that moves
/// (Follow); or with an actor, or a node on it such as a bone's (Actor), offset by <c>Offset</c>.
/// </summary>
public enum CameraPathKind : byte { Line, Radius, Orbit, Turn, Follow, Actor }

/// <summary>A wave shake's strength over its time: steady, falling (a quarter cosine), rising and falling (a half sine), or rising.</summary>
public enum CameraShakeEnvelope : byte { Steady, Fall, Swell, Rise }

/// <summary>A camera part's next point.</summary>
public sealed record CameraStage(CameraPart Part, Vector3 Position) : FieldCommand;

/// <summary>A cut of the camera part to its staged point.</summary>
public sealed record CameraSnap(CameraPart Part) : FieldCommand;

/// <summary>
/// A move of the part to its staged point, which a new stage retargets, over the frames with an ease: along a line,
/// a radius, an orbit or turn (with their heading, distance and height eases, direction, and for a turn its turn,
/// distance scale and end height), following, or with an actor (an optional bone and an offset).
/// </summary>
public sealed record CameraGuide(CameraPart Part, CameraPathKind Path, int Ease, float Frames) : FieldCommand
{
    public int HeadingEase { get; init; }
    public int DistanceEase { get; init; }
    public int HeightEase { get; init; }
    public int Direction { get; init; }
    public float Turn { get; init; }
    public float DistanceScale { get; init; } = 1;
    public float EndHeight { get; init; }
    public string Actor { get; init; } = "";
    public int? Bone { get; init; }
    public Vector3 Offset { get; init; }
}

/// <summary>Waits until each part named is still: 1 target, 2 eye, 4 roll, 8 projection, 0x80 shake.</summary>
public sealed record CameraStillWait(int Mask) : FieldCommand;

/// <summary>Rolls the view to an angle (direction -1, 1, or 0 the shorter way) over the frames.</summary>
public sealed record CameraRollTo(float Angle, int Direction, int Ease, float Frames) : FieldCommand;

/// <summary>Eases the projection (1 over the tangent of half the view's height) over the frames.</summary>
public sealed record CameraProjectionTo(float Value, int Ease, float Frames) : FieldCommand;

/// <summary>A wave shake of the eye and target along their axes.</summary>
public sealed record CameraShake(int Cycles, float Amplitude, Vector3 EyeAxes, Vector3 TargetAxes, CameraShakeEnvelope Envelope, float Frames) : FieldCommand;

/// <summary>Has an actor's place carry both camera points; "" lets go.</summary>
public sealed record CameraAnchorTo(string Actor) : FieldCommand;

/// <summary>Gives the eye and target momentum, or takes it off.</summary>
public sealed record CameraMomentumOf(bool Eye, bool Target) : FieldCommand;

/// <summary>Stops the eye and target where they stand.</summary>
public sealed record CameraStop : FieldCommand;

/// <summary>Sets one of the script curves (slot 0 to 3) that eases 4 to 7 name.</summary>
public sealed record CameraCurveSet(int Slot, CameraEaseShape Shape, int Power) : FieldCommand;
