using Godot;

namespace Wol.Engine.World;

public sealed class ScreenQuadDisplay
{
    public required Control Control;
    public required Node3D Anchor;
    public Vector2? ScreenPosition;
    public bool Active;
    public readonly System.Collections.Generic.List<TextureRect> Drawings=new();
    /// <summary>One screen copy before each drawing, taken when the drawing is display-blended and a plain drawing has
    /// come since the last copy, or a display-blended one it overlaps, so the blend mixes with what lies under it as
    /// drawn and not only with what lay under the first.</summary>
    public readonly System.Collections.Generic.List<BackBufferCopy> Copies=new();
    /// <summary>Where the display-blended drawings since the last copy stand (scratch for the copies' choice).</summary>
    public readonly System.Collections.Generic.List<Rect2> BlendedSinceCopy=new();
}
