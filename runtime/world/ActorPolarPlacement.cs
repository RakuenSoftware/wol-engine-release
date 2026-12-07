using Godot;
using System;

namespace Wol.Engine.World;

/// <summary>Polar placement around the actor's motion destination, in place of integrating its motion. The offset is
/// Ry(yaw) * Rz(roll) applied to (radius, 0, 0) in a source frame: (cos yaw cos roll, sin roll, -sin yaw cos roll) *
/// radius; each source axis then maps to the scene by AxisScale. Angles are in steps of a full turn of Steps. With
/// FixedPointOne > 0 the arithmetic is integer: sin and cos are round(One * sin), the matrix entries
/// floor(a * b / One) and the offset floor(entry * radius / One) (radius in source units); otherwise it is exact.</summary>
public readonly record struct ActorPolarPlacement(double Radius, double Yaw, double Roll, int Steps, int FixedPointOne, Vector3 AxisScale)
{
    public bool IsValid => double.IsFinite(Radius) && double.IsFinite(Yaw) && double.IsFinite(Roll) && Steps > 0 && FixedPointOne >= 0 && AxisScale.IsFinite()
        && (FixedPointOne == 0 || Radius == Math.Floor(Radius) && Yaw == Math.Floor(Yaw) && Roll == Math.Floor(Roll) && Math.Abs(Radius) < 1 << 30);

    /// <summary>The offset in source units, before AxisScale.</summary>
    public (double X, double Y, double Z) SourceOffset()
    {
        if (FixedPointOne == 0)
        {
            double yaw = Yaw * Math.Tau / Steps, roll = Roll * Math.Tau / Steps;
            return (Math.Cos(yaw) * Math.Cos(roll) * Radius, Math.Sin(roll) * Radius, -Math.Sin(yaw) * Math.Cos(roll) * Radius);
        }
        long one = FixedPointOne, radius = (long)Radius;
        long sinYaw = Trig(one, Yaw, Steps, false), cosYaw = Trig(one, Yaw, Steps, true), sinRoll = Trig(one, Roll, Steps, false), cosRoll = Trig(one, Roll, Steps, true);
        long x = FloorDiv(cosYaw * cosRoll, one), z = FloorDiv(-sinYaw * cosRoll, one);
        return (FloorDiv(x * radius, one), FloorDiv(sinRoll * radius, one), FloorDiv(z * radius, one));
    }

    private static long Trig(long one, double step, int steps, bool cosine)
    {
        double angle = Math.Tau * (((step % steps) + steps) % steps) / steps;
        return (long)Math.Round(one * (cosine ? Math.Cos(angle) : Math.Sin(angle)), MidpointRounding.AwayFromZero);
    }

    private static long FloorDiv(long value, long divisor) => value / divisor - (value % divisor != 0 && (value < 0) != (divisor < 0) ? 1 : 0);
}
