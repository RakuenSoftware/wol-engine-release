using Godot;

namespace Wol.Engine.World;

public enum MotionIntegration : byte { SemiImplicit, Explicit }

/// <summary>An actor's actual integrator state, including an authored fixed destination when requested.</summary>
public sealed class ActorMotionState
{
    public Vector3 Velocity, Acceleration, AngularVelocity, AngularAcceleration;
    public Vector3? Destination;
    public float HeadingOffset;
    public bool Local;
    public MotionIntegration Integration;
    /// <summary>When set, the actor is placed around its destination each tick instead of integrating (see ActorPolarPlacement).</summary>
    public ActorPolarPlacement? Polar;

    public void Reset()
    {
        Velocity = Acceleration = AngularVelocity = AngularAcceleration = Vector3.Zero;
        Destination = null; HeadingOffset = 0; Local = false; Integration = MotionIntegration.SemiImplicit; Polar = null;
    }
}
