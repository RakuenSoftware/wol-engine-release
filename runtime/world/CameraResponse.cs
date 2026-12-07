using System;
using Godot;

namespace Wol.Engine.World;

/// <summary>One position channel's source-tick response, including authored 32-bit coordinate precision.</summary>
public readonly struct CameraResponse
{
    public readonly int Rate;
    public readonly double Quantum;
    public readonly int FractionBits;
    public readonly bool InvertY;
    public bool Enabled => Rate != 0;
    public CameraResponse(int rate, double quantum, int fractionBits = 16, bool invertY = false)
    {
        if (rate == 0 || rate < -32768 || rate > 65535 || !double.IsFinite(quantum) || quantum <= 0 || fractionBits is < 0 or > 24)
            throw new ArgumentOutOfRangeException(nameof(rate));
        Rate = rate; Quantum = quantum; FractionBits = fractionBits; InvertY = invertY;
    }
    public void Advance(ref Vector3 position, Vector3 goal)
    {
        if (!Enabled) { position = goal; return; }
        double precision = 1L << FractionBits;
        for (int axis = 0; axis < 3; axis++)
        {
            double sign = axis == 1 && InvertY ? -1 : 1;
            int current = unchecked((int)(long)Math.Round(position[axis] * sign / Quantum * precision, MidpointRounding.AwayFromZero));
            int target = unchecked((int)(long)Math.Round(goal[axis] * sign / Quantum * precision, MidpointRounding.AwayFromZero));
            int delta = unchecked(target - current), difference = delta >> FractionBits;
            // Preserve the source dead zone. It deliberately does not snap to the goal.
            if ((current >> FractionBits) == (target >> FractionBits) || unchecked(difference * difference) < unchecked(Rate * Rate)) continue;
            current = unchecked(current + (int)((long)delta / Rate));
            position[axis] = (float)(current / precision * Quantum * sign);
        }
    }
}
