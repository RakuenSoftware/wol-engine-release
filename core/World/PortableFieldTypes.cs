// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;

namespace Wol.Engine.World;

/// <summary>One typed mesh surface in a portable model document, with no engine-specific container types.</summary>
public sealed class PortableSurface
{
    public string TextureName { get; init; } = "";
    public string Blend { get; init; } = "mix";
    public float Opacity { get; init; } = 1f;
    public string? Cull { get; init; }
    public bool DoubleSided { get; init; }
    public bool Unlit { get; init; }
    public bool Unshaded { get; init; }
    public bool AlphaCutout { get; init; }
    /// <summary>
    /// A soft edge, drawn as a console draws it in two passes: the texels whose alpha reaches this reference are drawn
    /// solid and hide what lies behind them, and the rest are blended over what is drawn by their alpha. Null cuts the
    /// texture's alpha at a half instead.
    /// </summary>
    public float? SoftEdge { get; init; }
    public bool WrapU { get; init; }
    public bool WrapV { get; init; }
    /// <summary>Whether the surface's texture is drawn through mipmaps as it shrinks. A console that samples only the
    /// texture's own level (thin wires and fences stay drawn at a distance) sets this false.</summary>
    public bool Mipmapped { get; init; } = true;
    /// <summary>Whether the scene's depth fog covers the surface. A console that fogs its map but draws its actors with
    /// their own fog settings sets this false on the actors' surfaces.</summary>
    public bool Fogged { get; init; } = true;
    public string? LightSet { get; init; }
    public bool DepthCue { get; init; }
    public string? Billboard { get; init; }
    public Vector3[] Positions { get; init; } = System.Array.Empty<Vector3>();
    public Vector3[] Normals { get; init; } = System.Array.Empty<Vector3>();
    public Vector3[]? LightNormals { get; init; }
    /// <summary>
    /// The share of the directional lights a surface lit by its light normals takes, on each channel (a material's diffuse
    /// colour: a console's renderer scales the lit share by it, the ambient light not); null takes all of each light.
    /// </summary>
    public Vector3? LightDiffuse { get; init; }
    /// <summary>
    /// The specular colour of a surface lit by its light normals: each directional light adds its colour times
    /// max(0, L·R) to <see cref="LightSpecularPower"/>, R the view direction reflected about the normal, times this colour, capped at 1 and added to the
    /// lit colour before the texel multiplies it (a console's vertex renderer, Xenosaga's VU1). Null adds none.
    /// </summary>
    public Vector3? LightSpecular { get; init; }
    /// <summary>The power each light's max(0, L·R) is raised to for <see cref="LightSpecular"/> (2 by default; a console's lit program may square it more).</summary>
    public float LightSpecularPower { get; init; } = 2f;
    /// <summary>Whether <see cref="LightSpecular"/> keeps its own strength where its actor's share (SetActorSpecular) would fade it (Xenosaga's eyes and lenses).</summary>
    public bool LightSpecularOwn { get; init; }
    /// <summary>
    /// For a surface lit by its light normals, where the picture it reflects lies in its own picture, as fractions of
    /// it (x, width, y, height): the direction to the eye reflected about the normal, taken into the frame of the
    /// directional lights (x and y the first two lights' L·R, as the diffuse light takes the normal), picks the texel,
    /// from -1..1 across the window (a console's environment pass, Xenosaga's VU1), and the
    /// texel times <see cref="ReflectionStrength"/> is added to the drawn colour. Null reflects nothing.
    /// </summary>
    public Vector4? ReflectionWindow { get; init; }
    /// <summary>The share of the reflected texel added (<see cref="ReflectionWindow"/>).</summary>
    public float ReflectionStrength { get; init; }
    public float[]? OrderCorners { get; init; }
    public Vector2[] Uvs { get; init; } = System.Array.Empty<Vector2>();
    public Rgba32[] Colours { get; init; } = System.Array.Empty<Rgba32>();
    public Vector4[]? FloatColours { get; init; }
    /// <summary>
    /// Whether the colours are display values rather than linear light: they are spread across a polygon as they are and
    /// decoded at each pixel, as a console's rasteriser spreads them (Gouraud in the values the screen shows).
    /// </summary>
    public bool DisplayColours { get; init; }
    public int[] Bones { get; init; } = System.Array.Empty<int>();
    public float[] Weights { get; init; } = System.Array.Empty<float>();
    public int[] Indices { get; init; } = System.Array.Empty<int>();
    public IReadOnlyList<Vector3[]>? Morphs { get; init; }
    public PortableEnvironmentMap? Environment { get; init; }
}

/// <summary>Optional environment-mapped texture parameters for a portable surface.</summary>
public sealed record PortableEnvironmentMap(Vector3[] Normals, float[] Origin, float[] Size, int TexelWidth = 128, int TexelHeight = 128);

/// <summary>One block of surfaces within a portable model (e.g. PS1 TMD / field model block with flags).</summary>
public sealed class PortableModelBlock
{
    public int Flags { get; init; }
    public IReadOnlyList<PortableSurface> Surfaces { get; init; } = System.Array.Empty<PortableSurface>();
}

/// <summary>A portable model made of typed surfaces or blocks.</summary>
public sealed class PortableModel
{
    public string TexturePrefix { get; init; } = "";
    public IReadOnlyList<PortableSurface> Surfaces { get; init; } = System.Array.Empty<PortableSurface>();
    public IReadOnlyList<PortableModelBlock>? Blocks { get; init; }
}

/// <summary>One triangle in a portable walkmesh layer.</summary>
public readonly record struct PortableWalkTriangle(
    int A,
    int B,
    int C,
    int NeighbourA,
    int NeighbourB,
    int NeighbourC,
    bool Walkable = true,
    int MaterialIndex = 0,
    int MaterialFlags = 0,
    int BlockedClasses = 0,
    int JumpBlockedClasses = 0,
    bool JumpUphill = false,
    int Flags = 0);

/// <summary>One walkmesh layer in a portable field document.</summary>
public sealed class PortableWalkLayer
{
    public Vector3[] Vertices { get; init; } = System.Array.Empty<Vector3>();
    public PortableWalkTriangle[] Triangles { get; init; } = System.Array.Empty<PortableWalkTriangle>();
    public bool UnwalkableBlocks { get; init; }
}

/// <summary>One placed object in a portable field document.</summary>
public readonly record struct PortableSceneObject(
    string Id,
    int ModelIndex,
    Vector3 Position,
    Vector3 RotationRadians,
    Vector3 Scale,
    bool Visible = true,
    int Flags = 0,
    bool Sprite = false,
    bool Grounded = false,
    float SurfaceOffset = 0f,
    int? DepthMode = null);

/// <summary>One entrance point in a portable field document.</summary>
public readonly record struct PortableFieldEntrance(Vector3 Position, int Layer, int Camera, float Facing);

/// <summary>Initial lighting configuration in a portable field document.</summary>
public sealed record PortableFieldLighting(
    Vector3 Ambient,
    IReadOnlyList<PortableDirectionalLightSpec> Lights,
    string ColorSpace = "linear");

public readonly record struct PortableDirectionalLightSpec(string Id, Vector3 Direction, Vector3 Color, string ColorSpace = "linear");

/// <summary>Actor shadow disc configuration in a portable field document.</summary>
public readonly record struct PortableShadowSpec(string TextureName, Vector2 Size);

/// <summary>Optional field compass configuration in a portable field document.</summary>
public sealed record PortableCompassSpec(
    Vector2 Center,
    float Projection,
    float Distance,
    float DialRadius,
    float LetterRadius,
    Vector2 LetterSize,
    float PointerHalfWidth,
    float PointerLength,
    float ShadowRadius,
    float TurnStep,
    int StartupTicks,
    string DialTexture,
    string LettersTexture,
    string PointerTexture,
    string ShadowTexture);

/// <summary>Background layer specification (panorama, gradient, or cloud plane) in a portable field document.</summary>
public sealed class PortableBackgroundLayerSpec
{
    public string? Resource { get; init; }
    public string Mode { get; init; } = "panorama";
    public string? Texture { get; init; }
    public bool Enabled { get; init; } = true;
    public Vector2 ReferenceSize { get; init; } = new(320f, 224f);
    public Vector2 PixelSize { get; init; } = Vector2.One;
    public float Distance { get; init; } = 64f;
    public float Height { get; init; }
    public float Turns { get; init; }
    public int Priority { get; init; } = -127;
    public bool? FillBackground { get; init; }
    public IReadOnlyList<Vector3>? Colors { get; init; }
    public float? BandWidth { get; init; }
    public float? LowerAnchorScale { get; init; }
    public float? CameraHeightScale { get; init; }
    public float? WorldPeriod { get; init; }
    public Vector2? UvVelocity { get; init; }
    public IReadOnlyList<Vector2>? PitchTiltCurve { get; init; }
    public float? DistanceScaleOffset { get; init; }
    public float? DistanceScaleStep { get; init; }
    public int DistanceScaleLevels { get; init; } = 256;
    public float DistanceScaleQuantum { get; init; } = 1f / 64f;
}

/// <summary>Typed portable field scene document (models, placed objects, walkmeshes, lighting, background layers).</summary>
public sealed class PortableFieldDocument
{
    public int? FieldId { get; init; }
    public IReadOnlyList<PortableModel> Models { get; init; } = System.Array.Empty<PortableModel>();
    public IReadOnlyList<PortableSceneObject> Objects { get; init; } = System.Array.Empty<PortableSceneObject>();
    public IReadOnlyList<PortableFieldEntrance> Entrances { get; init; } = System.Array.Empty<PortableFieldEntrance>();
    public IReadOnlyList<PortableWalkLayer> Walkmeshes { get; init; } = System.Array.Empty<PortableWalkLayer>();
    public int? PresentationHz { get; init; }
    public IReadOnlyDictionary<string, int>? MovementClasses { get; init; }
    public IReadOnlyList<int>? MovementLayers { get; init; }
    public float? ActorSpeed { get; init; }
    public PortableFieldLighting? Lighting { get; init; }
    public PortableShadowSpec? Shadow { get; init; }
    public PortableCompassSpec? Compass { get; init; }
    public IReadOnlyList<PortableBackgroundLayerSpec>? BackgroundLayers { get; init; }
    public Vector3? InitialCameraEye { get; init; }
    public Vector3? InitialCameraTarget { get; init; }
    public int? EnvironmentModelCount { get; init; }
    public string? SourceArchiveSha256 { get; init; }
}

/// <summary>Result of projecting a point onto a walkmesh surface.</summary>
public readonly record struct PortableSurfaceHit(bool Ok, Vector3 Position, int Triangle)
{
    public static readonly PortableSurfaceHit Missing = new(false, default, -1);
}

/// <summary>One bone's rest pose and inverse bind matrix for a portable actor skeleton.</summary>
public readonly record struct PortableBoneRest(string Name, int Parent, Matrix4x4 LocalRest, Matrix4x4 InverseBind);

/// <summary>One bone's local pose (position, rotation, scale) for a frame of skeletal animation.</summary>
public readonly record struct PortableBonePose(Vector3 Position, Quaternion Rotation, Vector3 Scale);

/// <summary>
/// A procedural fire with a smoke plume rising from it, drawn by shaders: flames at the base, smoke that widens and
/// drifts as it rises, a glow on the ground, all animated from noise and turned about the vertical to face the camera.
/// <paramref name="Position"/> is the base in scene units; <paramref name="Width"/> is the flames' width and
/// <paramref name="Height"/> the plume's. <paramref name="Fire"/> and <paramref name="Smoke"/> are the two colours (display
/// values) and <paramref name="FireLevel"/> / <paramref name="SmokeLevel"/> their strengths (0 none, 1 full); 
/// <paramref name="Seed"/> sets each effect's noise apart.
/// </summary>
public readonly record struct PortableFireSmoke(
    Vector3 Position,
    float Width,
    float Height,
    Rgba32 Fire,
    Rgba32 Smoke,
    float FireLevel,
    float SmokeLevel,
    int Seed);

/// <summary>
/// A modern look laid over a field, drawn by shaders and not by any console: a night sky behind everything, and one pass
/// over the drawn scene that lights it from the field's shader fires (<see cref="PortableFireSmoke"/>), hazes it with
/// distance, shimmers the air above the fires and sharpens it. <paramref name="SkyHigh"/> is the sky overhead,
/// <paramref name="SkyLow"/> the sky at the horizon and <paramref name="SkySmoke"/> the smoke drifting across it (display
/// values). The haze mixes <paramref name="Haze"/> in from none at <paramref name="HazeNear"/> to
/// <paramref name="HazeLimit"/> (0 to 1) at <paramref name="HazeFar"/> (view distances in scene units); the sky takes none.
/// <paramref name="FireLight"/> scales the fires' light (0 none, 1 doubles a surface's colour at a fire's heart) and
/// <paramref name="FireReach"/> is how far it reaches, in flame widths. <paramref name="Shimmer"/> (0 none, 1 full) bends
/// what is seen through the hot air over each fire; <paramref name="Sharpen"/> (0 none, 1 strong) sharpens the scene.
/// <paramref name="SkyHorizon"/> is where the sky's horizon lies, in degrees from the scene's own (negative below it):
/// a camera that looks steeply down sees past the scene only below the scene's horizon, so its sky is lowered to meet it.
/// When <paramref name="SkyOuter"/> passes <paramref name="SkyInner"/>, the sky is painted over the scene itself away from
/// <paramref name="SkyCentre"/> (scene x and z): none within <paramref name="SkyInner"/> of it, wholly from
/// <paramref name="SkyOuter"/> on, so ground that rises toward the horizon around a scene becomes sky. With
/// <paramref name="SkyCeiling"/> above zero only what lies within that distance of the scene's ground plane (y = 0) is
/// painted, so what stands or moves out there (actors, effects) is drawn as itself.
/// <paramref name="Shadows"/> (0 none, 1 full) is how dark the shadows are that what stands in the scene casts from each
/// fire's light, and under itself onto the ground beneath. With <paramref name="BackdropRadius"/> and
/// <paramref name="BackdropHeight"/> above zero, the scene's panorama stands as a ring of that radius and height (scene
/// units) around <paramref name="SkyCentre"/> on the ground plane, its picture repeated around it as many times as the
/// panorama turns, instead of a band on the screen; it is seen past whatever stands within the ring, with soft edges
/// over the sky, and hides with the panorama.
/// </summary>
public readonly record struct PortableAtmosphere(
    Rgba32 SkyHigh,
    Rgba32 SkyLow,
    Rgba32 SkySmoke,
    Rgba32 Haze,
    float HazeNear,
    float HazeFar,
    float HazeLimit,
    float FireLight,
    float FireReach,
    float Shimmer,
    float Sharpen,
    float SkyHorizon = 0,
    Vector2 SkyCentre = default,
    float SkyInner = 0,
    float SkyOuter = 0,
    float SkyCeiling = 0,
    float Shadows = 0,
    float BackdropRadius = 0,
    float BackdropHeight = 0);

/// <summary>One camera-facing particle billboard to draw in a portable 3D field.</summary>
public readonly record struct PortableBillboard(
    string TextureName,
    string Blend,
    Vector3 WorldPosition,
    float PixelSize,
    Vector3 Scale,
    float TurnDegrees,
    Vector4 Colour);

/// <summary>Portable dialogue/menu box state for <see cref="IPortableFieldPresentation.SetDialogueBox"/>.</summary>
public readonly record struct PortableDialogueBox(
    string Text,
    Vector2? Position = null,
    Vector2? Size = null,
    int HighlightLine = -1,
    Vector2? Marker = null,
    bool ShowPortrait = true,
    bool Wrap = true,
    Rgba32? Fill = null,
    Rgba32? Edge = null,
    // The fill mixed with what lies under it in display values (sRGB), as a console's frame buffer blends.
    bool DisplayBlend = false,
    // With DisplayBlend: the colour every other line of a 224-line screen takes instead of the fill, from the second
    // line inside the window's top (an interlaced console window's lines).
    Rgba32? Lines = null,
    // The text's place inside the box (its top-left corner, and as far in from the right and the foot); none keeps
    // the box's first text area.
    Vector2? TextPadding = null,
    // The text's size and the distance from one line's top to the next; 0 keeps the dialogue's own.
    int FontSize = 0,
    float LineHeight = 0f,
    // The continue marker placed from the end of the text's last line (Marker its offset from that line's top-right),
    // drawn in its own colour and size (none: white, 6 by 4).
    bool MarkerAfterText = false,
    Rgba32? MarkerTint = null,
    Vector2? MarkerSize = null);

/// <summary>
/// Depth of field for <see cref="IPortableFieldPresentation.SetDepthOfField"/>: what lies beyond
/// <see cref="FarDistance"/> (or nearer than <see cref="NearDistance"/>) is blurred, reaching the full
/// <see cref="Amount"/> over the transition. A distance of zero or less leaves that side sharp.
/// </summary>
public readonly record struct PortableDepthOfField(
    float FarDistance,
    float FarTransition = 0f,
    float NearDistance = 0f,
    float NearTransition = 0f,
    float Amount = 0.1f);

/// <summary>Per-vertex display-space lighting parameters (e.g. PS1 GTE NCS/NCT). <see cref="ColourLimit"/> stops the light
/// times the vertex colour at 1 before any specular light, as a PS2 lit program does; an actor's own light is drawn under
/// its scene light's limit.</summary>
public sealed record PortableVertexLight(
    Vector3 Ambient,
    IReadOnlyList<Vector3> Directions,
    IReadOnlyList<Vector3> Colours,
    float NormalStep = 4096f,
    float ShadeStep = 128f,
    float Limit = 255f / 128f,
    bool ColourLimit = false);

/// <summary>PS1-style ordering table depth quantization parameters.</summary>
public readonly record struct PortableOrderingTable(
    float DepthPerUnit,
    float Weight3,
    float Weight4,
    float ExtremeWeight,
    float OrderPerEntry,
    float EntryDepth,
    Vector4 ScreenRect,
    float Lateral,
    bool CullBackFaces = false,
    float LastEntry = float.MaxValue,
    Vector4 TouchRect = default);

/// <summary>Per-model depth-cueing modulation parameters (display-space near/far colours, bias, scale).</summary>
public readonly record struct PortableModelDepthCue(Vector3 Near, Vector3 Far, float Bias, float Scale);

/// <summary>Screen-space textured/tinted quad submitted to a 3D field's screen layer. <see cref="UvRect"/>, when given, draws only
/// that part of the texture: its left, top, width and height, each a fraction of the texture's size. <see cref="Blend"/> is
/// "mix", "add", "subtract", or "display": mixed with what lies under it in display values (sRGB), as a console's frame
/// buffer blends, rather than in linear light. <see cref="RotationRadians"/> turns the quad about its centre, and
/// <see cref="Smooth"/> samples its texture bilinearly, as a console's effects do, where by default it is sampled as the
/// screen layer samples its pictures.</summary>
public readonly record struct PortableScreenQuad(
    string TextureName,
    Vector2 Position,
    Vector2 Size,
    Vector4? UvRect = null,
    Vector4? Tint = null,
    string Blend = "mix",
    float RotationRadians = 0f,
    bool FlipH = false,
    bool FlipV = false,
    bool Smooth = false);

/// <summary>Screen-space polygon submitted to a 3D field's screen layer at a view depth. <see cref="Smooth"/> samples its
/// picture bilinearly, as a console's effects do, where by default it is sampled nearest.</summary>
public sealed record PortableScreenPolygon(
    Vector2[] Points,
    Vector4[] Colours,
    Vector2[]? Uvs = null,
    string? TextureName = null,
    string Blend = "mix",
    int Order = 0,
    float Depth = 1f,
    bool Smooth = false);

/// <summary>Screen wave distortion parameters.</summary>
public readonly record struct PortableScreenDistortion(
    int GridX,
    int GridY,
    Vector2 Amplitude,
    Vector2 Frequency,
    Vector2 Speed,
    int Ticks);

/// <summary>Blend mode for screen colour effects.</summary>
public enum PortableScreenBlend { Mix, Add, Subtract }

/// <summary>Ordering-table rule for an actor's 3D model.</summary>
public enum PortableModelOrder { Depth, Average, Farthest, Nearest }

/// <summary>Screen-space visibility bound for an ordered actor model.</summary>
public readonly record struct PortableModelScreenBound(
    Vector3 Centre,
    float HalfSize,
    Vector2 Margin,
    float NearestDepth = 0f);

/// <summary>Physics flags for a field actor.</summary>
public readonly record struct PortableActorPhysics(
    bool? Ground = null,
    bool? Elevation = null,
    bool? Walkmesh = null,
    bool? Collision = null,
    int? MovementClass = null,
    float? Restitution = null);

/// <summary>Blend/tint/transform style for a billboard sprite actor.</summary>
public sealed record PortableSpriteStyle(
    Vector4? Tint = null,
    Vector4? SecondTint = null,
    string? Blend = null,
    bool? Visible = null,
    float? Scale = null,
    float? Angle = null,
    float? AngleX = null,
    float? AngleY = null,
    Vector2? Pivot = null,
    bool? TransformMirror = null,
    bool? TintBypass = null,
    bool? WorldSpace = null,
    bool? ScaleBeforeRotation = null,
    int? RepeatX = null,
    int? RenderPriority = null,
    bool? DrawLayers = null,
    bool FacingFromHeading = false,
    string? FacingFromActor = null,
    string? DepthFromActor = null,
    string? MotionLineToActor = null);

/// <summary>Summary of an actor's currently presented billboard sprite drawing.</summary>
public readonly record struct PortablePresentedDrawing(
    string FrameName,
    float Width,
    float Height,
    Vector2 Pivot,
    int Views);

/// <summary>One frame in a portable billboard character bank.</summary>
public sealed record PortableCharacterFrame(
    string Id,
    string ImageName,
    Vector2 Origin,
    Vector2 Size,
    Vector2? Pivot = null,
    bool FlipH = false,
    bool FlipV = false,
    string Blend = "mix",
    IReadOnlyList<Vector2>? Anchors = null);

/// <summary>One animation clip in a portable billboard character bank.</summary>
public sealed record PortableCharacterClip(
    string Name,
    IReadOnlyList<string> Frames,
    IReadOnlyList<int> Durations,
    bool Loop = true,
    int LoopFrom = 0,
    int Views = 1,
    bool Instant = false);

/// <summary>Typed billboard character sprite bank (frames + clips) for <see cref="IPortableFieldPresentation"/>.</summary>
public sealed record PortableCharacterBank(
    float PixelSize,
    float AnimationHz,
    bool GroundOrigin,
    bool CameraFacing,
    IReadOnlyList<PortableCharacterFrame> Frames,
    IReadOnlyList<PortableCharacterClip> Clips,
    string Prefix = "",
    float? AnchorDepthBias = null);

/// <summary>Dialogue window layout and style for <see cref="IPortableFieldPresentation.OpenDialogue"/>.</summary>
public readonly record struct PortableDialogueStyle(
    Vector2 Position,
    Vector2 Size,
    bool ShowPortrait = true,
    bool Wrap = true);

/// <summary>What a prepared geometry tint moves colours toward (<see cref="IPortableFieldPresentation.SetGeometryTint(int, int, PortableGeometryTintTarget, int, bool)"/>).</summary>
public enum PortableGeometryTintTarget : byte { Black, Grey, Own }

/// <summary>Per-channel target offset for geometry tinting: t = base(c) + offset, where <see cref="Base"/> is 0 the colour
/// itself, 1 its half, 2 its quarter, 3 the mean of its channels, 4 black; offsets are in integer colour units, where
/// <see cref="Unit"/> units are the colour 1.0.</summary>
public readonly record struct PortableGeometryTintOffset(
    int Base,
    int Red,
    int Green,
    int Blue,
    int Unit = 255,
    int Ceiling = 255)
{
    /// <summary>One channel of an integer colour <paramref name="red"/>/<paramref name="green"/>/<paramref name="blue"/>
    /// (selected by <paramref name="channel"/> 0..2) kept by <paramref name="keep"/> / 32: clamp(t + trunc((c - t) * keep /
    /// 32), 0, <see cref="Ceiling"/>).</summary>
    public int Apply(int red, int green, int blue, int channel, int keep)
    {
        int value = channel switch { 0 => red, 1 => green, _ => blue }, offset = channel switch { 0 => Red, 1 => Green, _ => Blue };
        int target = Base switch
        {
            0 => value + offset,
            1 => (value >> 1) + offset,
            2 => (value >> 2) + offset,
            3 => (red + green + blue) / 3 + offset,
            _ => 0,
        };
        return System.Math.Clamp(target + (value - target) * keep / 32, 0, Ceiling);
    }

    /// <summary>An 8-bit colour moved toward the offset's target, kept by <paramref name="keep"/> / 32 (alpha unchanged).</summary>
    public Rgba32 Apply(Rgba32 colour, int keep)
    {
        int unit = Unit;
        int red = (int)System.Math.Round(colour.Red * unit / 255.0), green = (int)System.Math.Round(colour.Green * unit / 255.0), blue = (int)System.Math.Round(colour.Blue * unit / 255.0);
        var channels = new byte[3];
        for (int channel = 0; channel < 3; channel++)
            channels[channel] = (byte)System.Math.Clamp((int)System.Math.Round(Apply(red, green, blue, channel, keep) * 255.0 / unit), 0, 255);
        return new Rgba32(channels[0], channels[1], channels[2], colour.Alpha);
    }
}

/// <summary>One coloured 3D line segment to draw in a portable 3D field (e.g. weather streaks).</summary>
public readonly record struct PortableLine(
    Vector3 Start,
    Vector3 End,
    Rgba32 StartColour,
    Rgba32 EndColour);

/// <summary>Blend mode for portable dynamic 3D triangles.</summary>
public enum PortableFieldBlend { Alpha, Add, Subtract }

/// <summary>One textured, vertex-coloured 3D triangle to draw in a portable 3D field.</summary>
public readonly record struct PortableTriangle(
    string? TextureId,
    PortableFieldBlend Blend,
    Vector3 A, Vector3 B, Vector3 C,
    Vector2 UvA, Vector2 UvB, Vector2 UvC,
    Vector4 ColourA, Vector4 ColourB, Vector4 ColourC,
    float Pull = 0f,
    bool DepthTest = false);

/// <summary>Snapshot of the active 3D camera's world basis, matrices, and frustum parameters.</summary>
public readonly record struct PortableCameraView(
    Vector3 Position,
    Vector3 Right,
    Vector3 Up,
    Vector3 Forward,
    Matrix4x4 ViewMatrix,
    Matrix4x4 WorldMatrix,
    float FovDegrees,
    float Near);
