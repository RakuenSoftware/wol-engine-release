using Godot;

namespace Wol.Engine.World;

public readonly record struct ParticleShape(Texture2D Texture, Vector2 Size, Vector2 Offset, bool Linear);
public enum ParticleSpace : byte { Heading, Model, Anchor, Sprite }
public enum ParticleDepth : byte { Overlay, Forward, Normal, Backward }

public sealed class ParticleBank
{
    public int Count, Delay, EmissionTicks, StartDelay = 1, EndDelay = 60;
    public string Shape = "", Blend = "add", RangeMode = "random";
    public bool Prewarm, RandomRotation;
    public ParticleDepth Depth;
    public readonly Vector2[] ViewOffsets = new Vector2[8];
    public Vector3 Start, End, Gravity;
    public Vector2 Size = Vector2.One, SizeDelta;
    public Vector3 Color = Vector3.One, ColorDelta;
    public float StartRange, EndRange, Speed, SpeedScale = 1, Angle, RotationSpeed, Alpha = 1, FadeIn, FadeOut;
    public void Reset()
    {
        Count=Delay=EmissionTicks=0; StartDelay=1; EndDelay=60;
        Shape=""; Blend="add"; RangeMode="random"; Prewarm=RandomRotation=false;
        Depth=ParticleDepth.Overlay;
        System.Array.Clear(ViewOffsets);Start=End=Gravity=ColorDelta=Vector3.Zero; Color=Vector3.One;
        Size=Vector2.One; SizeDelta=Vector2.Zero;
        StartRange=EndRange=Speed=Angle=RotationSpeed=FadeIn=FadeOut=0; SpeedScale=Alpha=1;
    }
}
