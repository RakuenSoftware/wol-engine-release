using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class FieldScene
{
    /// <summary>A screen-space drawing consumed synchronously by the field renderer.</summary>
    public readonly record struct ScreenQuad(Texture2D? Texture, Vector2 Offset, Vector2 Size, Color Tint, bool FlipX = false, bool FlipY = false, CanvasItemMaterial.BlendModeEnum? Blend = null, bool DisplayBlend = false, float Rotation = 0f, bool Smooth = false);
    public FieldCpuTimings? CpuTimings;
    public float CharacterCameraYaw = float.PositiveInfinity;
    public readonly Dictionary<string, CharacterDefinition> CharacterDefinitions = new();
    /// <summary>Borrowed metadata for each currently selected drawing. The field owns these references.</summary>
    public readonly Dictionary<string, CharacterDrawing> CurrentCharacterFrames = new();
    public readonly Dictionary<string, Shader> SpriteShaders = new();
    private readonly Dictionary<(string Actor, string Blend), ShaderMaterial> _spriteMaterials = new();
    public readonly Dictionary<string, SpriteTint> SpriteTints = new();
    public readonly Dictionary<string, SpritePresentationState> SpriteStates = new();
    public readonly Dictionary<string, RigInstance> Rigs = new();
    private readonly Dictionary<(string Actor,string Bank),RigInstance> _rigBanks = new();
    public IReadOnlyDictionary<(string Actor,string Bank),RigInstance> RigBanks => _rigBanks;
    public readonly Dictionary<string, RigSequence> RigSequences = new();
    public string PlayerId = "";
    public bool ControlEnabled, EventControlledInput;
    public BackgroundLayer? ActivePanorama, ActiveGradient;
    public bool BackdropEnabled;
    public Control? Compass;
    private readonly ActorTrailPoint[] _playerTrail = new ActorTrailPoint[32];
    private string _trailActor = "";
    private int _trailCursor, _trailCount;
    private Vector2 _controlAxis;
    private bool _controlPending, _controlJump;
    private float _controlSpeed=1;
    private string? _controlAnimation;
    public Vector3[] WalkVertices => WalkLayer?.Vertices ?? System.Array.Empty<Vector3>();
    public WalkTriangle[] WalkTriangles => WalkLayer?.Triangles ?? System.Array.Empty<WalkTriangle>();
    public WalkSurface? WalkLayer;
    public int[] MovementLayers { get; private set; } = Array.Empty<int>();
    public int PlayerTriangle = -1;
    public float MovementSpeed = 2.5f;
    public Vector3 CameraOffset = new(10, 12, 14);
    public int FacingDirection = 4, PresentationTick;
    public int ActorPresentationTick { get; private set; }
    private int _actorPauseTicks;
    public Vector3 CameraTarget, CameraEye, CameraShakeOffset, CameraShakeAmplitude;
    public Quaternion CameraViewRotation { get; private set; } = Quaternion.Identity;
    /// <summary>Draw the scene as the left-right mirror image of its coordinates, for content whose source
    /// coordinates have the opposite handedness. The mirror is the final factor of the camera basis, so the
    /// picture, camera-relative input, sprite directions and screen projections all follow it.</summary>
    public bool MirrorView { get => _mirrorView; set { _mirrorView = value; _cameraPoseDirty = true; SyncFixedYBillboardMirror(); } }
    private bool _mirrorView;
    private static readonly Basis ViewMirror = new(new Vector3(-1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1));
    public CameraTrack CameraShakeTrack;
    public CameraShakePattern CameraShakePattern;
    public CameraShakeSpace CameraShakeSpace;
    public int CameraShakePeriod = 2, CameraShakePhase;
    public WorldEnvironment FieldEnvironment = null!;
    public readonly Dictionary<string, DirectionalLight3D> DirectionalLights = new();
    public readonly CameraPoint[] CameraPoints = [new(new(0, 0, 16), new(0, 0, 16)), new(Vector3.Zero, Vector3.Zero)];
    public readonly CameraTrack[] CameraTracks = new CameraTrack[8];
    /// <summary>The camera's roll about its view (radians; <see cref="CameraPart.Roll"/>).</summary>
    public float CameraRoll;
    /// <summary>The actor whose place carries both camera points ("" none), and the target's own shake.</summary>
    public string CameraAnchor = "";
    public Vector3 CameraShakeTargetOffset;
    /// <summary>
    /// The nudge a game sets on top of the camera's pose (<see cref="NudgeCamera"/>): an offset of eye and target together
    /// in the view's own axes (across, up, toward the target) and a roll about the view (radians).
    /// </summary>
    public Vector3 CameraNudge { get; private set; }
    public float CameraNudgeRoll { get; private set; }
    /// <summary>A wave shake: its cycles, amplitude, envelope, each point's axes (-1, 0 or 1 each), and its ticks.</summary>
    internal (int Cycles, float Amplitude, CameraShakeEnvelope Envelope, Vector3 Eye, Vector3 Target, int Tick, int Ticks) CameraWave;
    /// <summary>Momentum of the eye and target: on, carrying a finished move's last step, from where, by how much a tick.</summary>
    internal readonly (bool On, bool Carrying, Vector3 From, Vector3 Step)[] CameraMomentum = new (bool, bool, Vector3, Vector3)[2];
    public readonly Dictionary<string, ActorTravelState> ActorJobs = new();
    private readonly Dictionary<string, ActorTravelState> _actorTravelStates = new();
    public readonly Dictionary<string, ActorBoundsState> ActorBounds = new();
    private readonly Dictionary<string, (Vector3[] Positions, Quaternion[] Rotations, float[] Scales, double Hz, int LoopFrom, bool Hide)> TransformTracks = new();
    private readonly Dictionary<string, ActorTransformPlayback> ActorTransformTracks = new();
    private readonly Dictionary<string, ActorTransformPlayback> _actorTransformStates = new();
    private readonly Dictionary<string, (double PixelsPerUnit, Vector2 ReferenceSize, double DepthQuantum, double FocalQuantum, double InverseQuantum, double ScaleQuantum, Transform3D Pose, Node3D View)> ModelScreenScales = new();
    public readonly Dictionary<string, float> ActorInteractionAngles = new();
    private readonly HashSet<string> _stoppedVisualActors = new();
    public readonly HashSet<string> ActorCollisionSurfaces = new();
    private readonly Dictionary<Mesh, Vector3[]> _projectedFaces = new();
    public readonly CameraFraming CameraFrame = new();
    public CameraFitting? CameraFit;
    public ref ActorJumpState PlayerJump
    {
        get
        {
            if (!ActorPhysics.TryGetValue(PlayerId,out var body)) throw new InvalidOperationException("The controlled actor has no native physics owner.");
            return ref body.Jump;
        }
    }
    private Vector3 CameraFitEyeGoal, CameraFitTargetGoal;
    public readonly Dictionary<string, float> ActorHeadings = new(), ActorSpeeds = new();
    private readonly Dictionary<string, float> _closedDoorHeadings = new();
    private readonly Dictionary<StandardMaterial3D, string> _materialTextures = new();
    public readonly Dictionary<string, bool> ActorSpriteMirrors = new();
    public float OrbitHeading, OrbitPitch = Mathf.DegToRad(30), CameraScale = 1, CameraFollowTicks, CameraDistance = 24;
    public bool CameraScriptMode;
    public string CameraFollowId = "";
    public CanvasLayer ScreenLayer = null!;
    public ColorRect ScreenFade = null!, ScreenEffect = null!;
    public MeshInstance2D ScreenWarp = null!;
    /// <summary>The screen twist's grid (see <see cref="FieldScene.SetScreenTwist"/>), drawn where the distortion is.</summary>
    public MeshInstance2D ScreenTwist = null!;
    /// <summary>The held picture (see <see cref="FieldScene.SetScreenHold"/>), drawn over the twist, the screen pictures and the dialogue.</summary>
    public ColorRect ScreenHold = null!;
    public Vector2 WarpAmplitude, WarpFrequency, WarpSpeed, WarpPhase;
    public WarpTransition WarpJob;
    public ColorTransition EffectJob;
    /// <summary>The screen fade: how far it has gone (0 none, 1 whole), its rate a tick (toward 1 above 0, toward 0 below), its mode, and whether the display is blanked.</summary>
    public float ScreenFadeLevel { get; private set; }
    public float ScreenFadeRate { get; private set; }
    public ScreenFadeMode ScreenFadeMode { get; private set; }
    public bool ScreenBlanked { get; private set; }
    private readonly Dictionary<string, RigPoseTransition> RigPoseTransitions = new();
    /// <summary>Prepared character banks owned and retired by this field, including banks awaiting their first assignment.</summary>
    public readonly HashSet<CharacterAsset> CharacterAssets = new();
    private readonly Dictionary<string, CharacterAsset> _assignedCharacterAssets = new();
    private readonly Dictionary<(CharacterAsset Base, CharacterAsset Overlay), CharacterAsset> _composedCharacterAssets = new();
    private readonly Dictionary<(CharacterAsset Base, string Prefix), CharacterAsset> _filteredCharacterAssets = new();
    private readonly HashSet<SpriteFrames> SharedCharacterFrames = new();
    public Font DialogueFont = null!;
    public Control DialogueLayer = null!;
    public readonly Dictionary<string, ScreenQuadDisplay> ScreenQuads = new();
    public Label InputPrompt = null!;
    public readonly Dictionary<string, DialogueState> Dialogues = new();
    /// <summary>
    /// An open dialogue holds the player: no walking from input and no interaction requests while any is shown. A game
    /// whose own scripts decide when the player is held (its control rule) turns this off.
    /// </summary>
    public bool DialoguesHoldPlayer = true;
    public readonly Dictionary<string, DialoguePortrait> DialoguePortraits = new();
    public int DialogueTransitionTicks = 8;
    public Vector2 CameraBoundsPadding;
    public readonly Dictionary<string, (string Clip, double Elapsed, bool Done)> AnimationStates = new();
    private readonly Dictionary<string, Dictionary<string, (int[] Ends, float[] Motion, AnimationCue[] Markers, int Views, StringName Name, bool Instant, int LoopFrom)>> CharacterClips = new();
    private readonly Dictionary<string, double> CharacterRates = new();
    private readonly Dictionary<string, float> CharacterDrawingScales = new();
    private readonly Dictionary<string, AnimatedSprite3D> CharacterSprites = new();
    public readonly Dictionary<string, string> ActorForcedAnimations = new();
    public readonly Dictionary<string, float> ActorTimeScales = new(), ActorTurnRates = new();
    /// <summary>Each actor's body: how its rig models are turned and scaled about their own origin, under its heading.</summary>
    public readonly Dictionary<string, Basis> ActorBodies = new();
    public readonly Dictionary<string, int> ActorWalkmeshes = new();
    public readonly Dictionary<string, ActorPhysicsState> ActorPhysics = new();
    public readonly Dictionary<string, ActorSteeringState> ActorSteering = new();
    public readonly Dictionary<string, CollisionLayerRules> ActorCollisionLayers = new();
    public readonly Dictionary<string, Vector3> ActorInteractionOffsets = new();
    public Texture2D ShadowTexture = null!;
    public Vector2 ShadowSize = Vector2.One;
    public readonly Dictionary<string, bool> ActorInteractions = new();
    public readonly Dictionary<string, DialogueChoice> DialogueChoices = new();
    public readonly Dictionary<string, int> DialogueAnswers = new();
    public readonly Dictionary<string, InteractionTarget> InteractionTargets = new();
    public readonly Dictionary<string, PolygonRegion> ActorZones = new();
    public readonly Dictionary<string, ActorRotation> ActorRotations = new();
    public readonly Dictionary<string, ActorHeadingState> ActorHeadingJobs = new();
    private readonly Dictionary<string, ActorHeadingState> _actorHeadingStates = new();
    public readonly Dictionary<string, ActorMotionState> ActorMotion = new();
    private readonly Dictionary<string, ActorMotionState> _actorMotionStates = new();
    public readonly Dictionary<string, RigRootMotionState> RigRootMotion = new();
    public readonly Dictionary<string, ActorAttachment> ActorAttachments = new();
    public Aabb? CameraLimits;
    private WalkSurface? CameraConfinement;
    private bool CameraConfinementInverted;
    public bool CameraHeightCheck = true;
    public WalkSurface[] WalkmeshLayers = [];
    public readonly Dictionary<string, ParticleShape> ParticleShapes = new();
    private sealed class Particle
    {
        public Sprite3D? Sprite;
        public int Age = -1, WaitTicks;
        public float DrawingScale=1;
        public bool Live, ResetPose;
        public Vector3 Velocity;
    }
    private sealed class ParticleEffect
    {
        public string Owner = "", Blend = "add", RangeMode = "random";
        public string Attachment = "", Anchor = "";
        public readonly Vector2[] ViewOffsets = new Vector2[8];
        public ParticleSpace Space;
        public float HeadingOffset;
        public bool StartOrigin;
        public Node3D Node = null!;
        public Texture2D Texture = null!;
        public Vector2 Offset, Size, SizeDelta;
        public Vector3 Start, End, Gravity, Color, ColorDelta;
        public float PixelSize, StartRange, EndRange, Speed, Rotation, RotationSpeed, Alpha, FadeIn, FadeOut;
        public bool Linear, Prewarm, RandomRotation;
        public int Age = -1, Delay, EmissionTicks, StartDelay, EndDelay, Count, Group;
        public Particle[] Particles = System.Array.Empty<Particle>();
    }
    private readonly List<ParticleEffect> ParticleEffects = new();
    public readonly RandomNumberGenerator ParticleRandom = new();
    /// <summary>The source of every particle emission draw, a value in [0, 1); unset, <see cref="ParticleRandom"/>. A
    /// particle born takes, in this order: its rotation (only with <c>RandomRotation</c>), its start range (except in the
    /// "circle" range mode), its emission angle and its end range, so a game whose emitter draws from a shared generator
    /// in that order keeps the generator's sequence.</summary>
    public Func<float>? ParticleRandomSource;
    /// <summary>While set the particle effects neither age, emit, move nor show (a game that stops its particle pass
    /// around loads and transitions); clearing it continues them where they stood.</summary>
    public bool ParticlesSuspended
    {
        get => _particlesSuspended;
        set { _particlesSuspended = value; foreach (var effect in ParticleEffects) if (GodotObject.IsInstanceValid(effect.Node)) effect.Node.Visible = !value; }
    }
    private bool _particlesSuspended;
    private float NextParticleRandom() => ParticleRandomSource != null ? ParticleRandomSource() : ParticleRandom.Randf();
}

/// <summary>A point on the player’s movement trail, without character or event state.</summary>
public readonly record struct ActorTrailPoint(Vector3 Position,float Heading,int Layer,string Animation,bool Jumping);
