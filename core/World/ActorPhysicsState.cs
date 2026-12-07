namespace Wol.Engine.World;

public readonly record struct MovementClassSet(int Player, int Actor);
public enum ActorBoundsShape : byte { Capsule, Box }

public class ActorPhysicsState
{
    public ActorJumpState Jump;
    public bool Ground;
    public bool Elevation = true, Walkmesh = true;
    public virtual bool? Collision { get; set; }
    public virtual bool FollowPlayer { get; set; }
    public int FollowSpacing = 10;
    public virtual float? FixedFacing { get; set; }
    public int? MovementClass;
    public float Restitution;
    /// <summary>Whether a pushing walk surface carries this body. Games narrow it to their own notion of an active body.</summary>
    public virtual bool SurfacePushed => true;
    /// <summary>Whether this actor's collision surface takes part in movement. It is independent of the body's own
    /// collision: a surface is its model. Games narrow it to their own notion of an active actor.</summary>
    public virtual bool SurfaceEnabled => true;
}

public sealed record ActorBoundsState
{
    public ActorBoundsShape Shape;
    public float Width = .25f, Depth = .25f, Height = 1.5f;
    public float? Radius;
}

public sealed class ActorSteeringState
{
    public int Calls, Triangle = -1;
    public bool Walking;
}
