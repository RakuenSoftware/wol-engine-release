using Godot;

namespace Wol.Engine.World;

public sealed class MaterialAnimation
{
    public required StandardMaterial3D Material;
    public StandardMaterial3D? Next;
    public required Vector2[] Offsets;
    public int Period, Phase;
    public float Opacity;
}
