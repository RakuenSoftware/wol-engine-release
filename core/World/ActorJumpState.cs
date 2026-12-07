using System;

namespace Wol.Engine.World;

public struct ActorJumpState
{
    public bool Active;
    public string? Animation;
    public double? Hz;
    public double Elapsed, Origin, TakeoffTicks, VelocityPerTick, GravityPerTick;

    public float Advance(double seconds, double defaultHz)
    {
        Elapsed += seconds * (Hz ?? defaultHz);
        double time = Math.Max(0, Elapsed - TakeoffTicks);
        return (float)(Origin + time * VelocityPerTick - .5 * GravityPerTick * time * (time - 1));
    }
}
