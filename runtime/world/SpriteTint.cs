using Godot;

namespace Wol.Engine.World;

public readonly record struct SpriteColor(double Red, double Green, double Blue, double Alpha)
{
    public static readonly SpriteColor White = new(1, 1, 1, 1);
    public Color Drawing => new((float)Red, (float)Green, (float)Blue, (float)Alpha);
}
public sealed class SpriteTint
{
    public SpriteColor Value = SpriteColor.White;
    /// <summary>The secondary tint (alpha unused; the primary opacity applies).</summary>
    public SpriteColor Second = SpriteColor.White;
}
