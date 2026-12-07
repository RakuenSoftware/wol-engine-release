namespace Wol.Engine.World;

public enum RigWaitMode : byte { Clip, Blend }

public sealed class RigSequence
{
    public required Godot.StringName[] Clips;
    public int Next;
    public bool Loop;
    public double BlendTicks;
    public float BlendRemaining;
    internal RigAnimation? Definition;
    public int ClipWait = -1, BlendWait = -1, ClipWaitTail = -1, BlendWaitTail = -1;
}
