using Godot;

namespace Wol.Engine.World;

public enum BackgroundMode : byte { Panorama, Gradient, Plane }
public sealed class BackgroundLayer
{
    public required ShaderMaterial Material;
    public MeshInstance3D? View;
    public string Resource = "";
    public float BaseTurns;
    public BackgroundMode Mode;
    public Curve? PitchTilt;
    public Vector2 UvVelocity, ReferenceSize;
    public float Distance, Height, Width, PixelHeight, Turns;
    public float DistanceScaleOffset,DistanceScaleStep,DistanceScaleLevels,DistanceScaleQuantum;
    public float? LowerAnchorScale;
    public float GradientBandWidth=64;
    /// <summary>
    /// Placed by the view's angles rather than an anchor: pixels the strip moves for a whole turn of heading and of
    /// pitch, and an offset, both in reference pixels; hidden, or null to place it by its anchor.
    /// </summary>
    public Vector2? AngularPixels;
    public Vector2 AngularOffset;
    /// <summary>Where its heading counts from (turns) and which way (1 with the engine's headings, -1 against), taken modulo a turn.</summary>
    public float AngularOrigin; public int AngularSense = 1;
    public bool AngularHidden;
}
