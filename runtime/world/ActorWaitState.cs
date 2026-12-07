using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public enum MotionMeasure : byte { PositionX, PositionY, PositionZ, VelocityX, VelocityY, VelocityZ, GroundClearance, TurnPending }
[System.Flags] public enum PositionAxes : byte { X = 1, Y = 2, Z = 4, Xyz = 7 }
public sealed class ActorHeadingState
{
    public bool Tracking, Settled;
    public string Target = "";
    public Vector3 Position;
    public double Rate, DistanceRate, Growth, Bias, InitialDistance, Elapsed;
    public float HeadingOffset, Start, End;
    public int Tick, Ticks;

    public void Track(string target, Vector3 position, double rate, double distanceRate, double growth, double bias, float offset, double initialDistance)
    {
        Tracking = true; Settled = false; Target = target; Position = position; Rate = rate; DistanceRate = distanceRate;
        Growth = growth; Bias = bias; HeadingOffset = offset; InitialDistance = initialDistance; Elapsed = 0;
    }
    public void Interpolate(float start, float end, int tick, int ticks)
    {
        Tracking = false; Settled = false; Target = ""; Start = start; End = end; Tick = tick; Ticks = ticks;
    }
}

public sealed class ActorTransformPlayback
{
    public string Track = "", HeadingActor = "";
    public double Elapsed;
    public float Rate;
}
