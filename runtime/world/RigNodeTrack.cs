using System;
using Godot;

namespace Wol.Engine.World;

public enum RigNodeChannel : byte { Rotation, Position, Scale }
/// <summary>Linear: start to end in equal steps. Approach: each step closes 1/steps of the remaining distance and ends
/// when that share rounds to nothing. Accelerate: start is a velocity per step and end its change per step; after
/// <c>steps</c> steps the velocity stops changing.</summary>
public enum RigNodeCurve : byte { Linear, Approach, Accelerate }

/// <summary>A stepped transform track on one node of an installed rig. It owns that node's channel, over the playing
/// clip, until the rig's next animation request, stop or explicit clear.</summary>
/// <param name="Steps">Length of a linear ramp or of the acceleration, and the divisor of an approach.</param>
/// <param name="Period">Presentation ticks per step, scaled by the actor's time scale; the node is drawn between steps.</param>
/// <param name="RelativeStart">Add the node's value when the track starts to <c>Start</c>.</param>
/// <param name="RelativeEnd">Add the node's value when the track starts to <c>End</c>.</param>
/// <param name="Continue">Linear: restart from the start one step after the end. Accelerate: keep the final velocity.
/// Otherwise the track holds its last value.</param>
/// <param name="Quantum">Steps are truncated toward zero to this unit (0: none).</param>
public readonly record struct RigNodeTrackRequest(string Node, RigNodeChannel Channel, RigNodeCurve Curve, Vector3 Start, Vector3 End, int Steps, int Period = 1,
    bool RelativeStart = false, bool RelativeEnd = false, bool Continue = false, EulerOrder Order = EulerOrder.Xyz, float Quantum = 0);

internal struct RigNodeTrackState
{
    public Vector3 Value, Rate, Change;
    public int Step;
    public bool Held, Restarted;
}

internal sealed class RigNodeTrack
{
    public Node3D Node = null!;
    public RigNodeChannel Channel;
    public RigNodeCurve Curve;
    public EulerOrder Order;
    public Vector3 Start, End;
    public int Steps;
    public float Period, Phase, Quantum;
    public bool Continue;
    public RigNodeTrackState Current, Next;

    // The bias keeps a whole number of units whole after single-precision division.
    private float Truncate(float value) => Quantum > 0 ? (float)Math.Truncate(value / Quantum + Math.Sign(value) * .001) * Quantum : value;
    private Vector3 Truncate(Vector3 value) => new(Truncate(value.X), Truncate(value.Y), Truncate(value.Z));

    public RigNodeTrackState Advance(RigNodeTrackState state)
    {
        state.Restarted = false; if (state.Held) return state;
        switch (Curve)
        {
            case RigNodeCurve.Linear:
                if (state.Step == Steps) { if (!Continue) { state.Held = true; return state; } state.Step = 0; state.Value = Start; state.Restarted = true; return state; }
                state.Step++; state.Value = Start + Truncate((End - Start) * state.Step / Steps); return state;
            case RigNodeCurve.Approach:
                var share = Truncate((End - state.Value) / Steps);
                if (share == Vector3.Zero) { state.Value = End; state.Held = true; } else state.Value += share;
                return state;
            default:
                if (state.Step == Steps) { if (!Continue) { state.Held = true; return state; } state.Change = Vector3.Zero; }
                else state.Step++;
                state.Rate += state.Change; state.Value += state.Rate; return state;
        }
    }

    public void Apply()
    {
        var value = Next.Restarted || Current.Held ? Current.Value : Current.Value.Lerp(Next.Value, Math.Clamp(Phase / Period, 0, 1));
        switch (Channel)
        {
            case RigNodeChannel.Position: Node.Position = value; break;
            case RigNodeChannel.Scale: Node.Scale = value; break;
            default:
                var scale = Node.Basis.Scale; var basis = Basis.FromEuler(value, Order); basis.X *= scale.X; basis.Y *= scale.Y; basis.Z *= scale.Z; Node.Basis = basis; break;
        }
    }
}
