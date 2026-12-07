using Godot;

namespace Wol.Engine.World;

public sealed class ScreenQuadDisplay
{
    public required Control Control;
    public required Node3D Anchor;
    public Vector2? ScreenPosition;
    public bool Active;
    public readonly System.Collections.Generic.List<TextureRect> Drawings=new();
    /// <summary>One screen copy before each drawing, taken when the drawing is display-blended and quads have been drawn
    /// since the last copy, so the blend mixes with them and not only with what lay under the first.</summary>
    public readonly System.Collections.Generic.List<BackBufferCopy> Copies=new();
}
