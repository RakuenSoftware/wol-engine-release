using System.Numerics;

namespace Wol.Engine.World;

public enum ScreenEchoBlend : byte { Half, Add, Subtract, QuarterAdd }
public enum ScreenFadeMode : byte { Mix, Subtract, Add }
public enum ScreenPictureBlend : byte { Over, AddUntilFull, QuarterAdd, Wipe }

/// <summary>A fade toward whole (out) or back at a rate a frame, awaited until whole.</summary>
public sealed record ScreenFade(ScreenFadeMode Mode, bool Out, float Rate) : FieldCommand;

/// <summary>Blanks the screen or shows it again.</summary>
public sealed record ScreenBlank(bool Blank) : FieldCommand;

/// <summary>Waits until the fade has stopped.</summary>
public sealed record ScreenFadeWait : FieldCommand;

/// <summary>
/// The screen echo: reset first, or set to the preset (this frame over itself with the tint
/// and offset given, no trail); turned on or off (stopping after the frames given); and any of its blend, scale, tint,
/// offset (a fraction of the screen), source, depth and turn, eased over the frames.
/// </summary>
public sealed record ScreenEchoCommand : FieldCommand
{
    public bool Reset { get; init; }
    public bool Preset { get; init; }
    public bool? Enabled { get; init; }
    public float StopFrames { get; init; }
    public ScreenEchoBlend? Blend { get; init; }
    public Vector2? Scale { get; init; }
    public Vector3? Tint { get; init; }
    public Vector2? Offset { get; init; }
    public bool? Trail { get; init; }
    public float? Depth { get; init; }
    public float? Turn { get; init; }
    public int Ease { get; init; }
    public float Frames { get; init; }
}

/// <summary>Eases the lens warp; unless busy, one asked for while one eases is passed over.</summary>
public sealed record ScreenWarp(float Scale, float Falloff, int Ease, float Frames, bool UnlessBusy) : FieldCommand;

/// <summary>Scanlines darkened by the amount, swapping every period of frames.</summary>
public sealed record ScreenScanlines(float Amount, float PeriodFrames) : FieldCommand;

/// <summary>The glow on near things; depth 0 ends it.</summary>
public sealed record ScreenGlowTo(float Depth) : FieldCommand;

/// <summary>Takes the screen filters and the glow away.</summary>
public sealed record ScreenFiltersOff : FieldCommand;

/// <summary>Sets a screen picture layer.</summary>
public sealed record PictureSet(int Layer, ScreenPictureBlend Blend, Vector2 Position, float Scale, float Brightness, bool Behind, int[] Rows) : FieldCommand;

/// <summary>Eases a screen picture layer over the frames.</summary>
public sealed record PictureEase(int Layer, Vector2 Position, float Scale, float Brightness, int Ease, float Frames) : FieldCommand;

/// <summary>Waits until the screen pictures are still.</summary>
public sealed record PictureWait : FieldCommand;

/// <summary>Takes the screen pictures away.</summary>
public sealed record PictureClear : FieldCommand;
