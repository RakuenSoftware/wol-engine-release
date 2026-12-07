using Godot;
using System;

namespace Wol.Engine.World;

public readonly record struct InteractionTarget(bool Contact, bool Interact, Func<bool>? Eligible = null, Func<float?>? FacingTolerance = null)
{
    public bool Enabled => Eligible?.Invoke() ?? true;
}
public readonly record struct DialoguePortrait(Texture2D? Texture, Texture2D? Left, Texture2D? Right, bool MirrorLeft, bool MirrorRight)
{
    public Texture2D? Select(bool right) => (right ? Right : Left) ?? Texture;
}
