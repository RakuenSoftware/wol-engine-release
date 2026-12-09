// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Flow;
using Wol.Engine.Imaging;
using Wol.Engine.Models;

namespace Wol.Engine.World;

/// <summary>
/// Backend-free realtime 3D scene presentation contract. Games in portable .NET libraries drive fields,
/// actors, cameras, lights, and fog through this interface using <see cref="System.Numerics"/> and
/// <see cref="RasterImage"/>/<see cref="Rgba32"/> with zero Godot references.
/// </summary>
public interface IPortableFieldPresentation
{
    int LoadedModels { get; }
    int WalkmeshLayerCount { get; }
    string PlayerId { get; set; }
    int PlayerTriangle { get; }
    bool ControlEnabled { get; set; }
    bool CameraScriptMode { get; set; }
    bool MirrorView { get => false; set { } }
    Vector3 CameraEye { get; set; }
    Vector3 CameraTarget { get; set; }
    Vector3 CameraGlobalPosition { get; }

    bool HasActor(string actorId);
    Vector3 ActorPosition(string actorId);
    bool ActorVisible(string actorId);
    Matrix4x4 ActorWorldMatrix(string actorId);

    bool LoadField(PortableFieldDocument document, IReadOnlyDictionary<string, RasterImage> textures);
    bool LoadModels(IReadOnlyList<PortableModel> models, IReadOnlyDictionary<string, RasterImage> textures);
    void PrepareEnvironment();

    bool AddActor(string actorId, int model, Vector3 position, Matrix4x4? basis = null);
    bool SetActorTransform(string actorId, Vector3 position, Vector3 rotationDegrees, Vector3 scale);
    bool SetActorBasisTransform(string actorId, Vector3 position, Matrix4x4 basis);
    bool SetActorVisible(string actorId, bool visible);
    bool SetActorSurfaceVisible(string actorId, int surface, bool visible);
    bool AttachPlayer(string id, int layerIndex = -1, bool requireSurface = true);
    PortableSurfaceHit SurfacePosition(Vector3 point, int startTriangle = -1, int layerIndex = -1);

    bool FollowCamera(string actor, float ticks = 0);
    bool SetCameraGeometry(float distance, float verticalFov, float azimuth, float pitchDegrees, float spriteNear = 0);
    bool SetCameraLimits(Vector2 minimum, Vector2 maximum);
    /// <summary>Raises the point a following camera watches above the followed actor's feet, and the eye with it, so
    /// the camera keeps its pitch about that point. Null restores the default aim (half a unit up, eye from the feet).</summary>
    bool SetCameraFocusHeight(float? height) => false;
    /// <summary>Blurs the realtime scene by depth; null turns depth of field off.</summary>
    bool SetDepthOfField(PortableDepthOfField? field) => false;
    void SetCameraPerspective(float fovDegrees, float near, float far);
    /// <summary>Moves the projection's centre across the screen without turning the camera, as a console that centres
    /// its projection off the middle of the picture does: <paramref name="shift"/>.X of half the view's width to the
    /// right and .Y of half its height down. The field of view stays the one <see cref="SetCameraPerspective"/> set;
    /// zero centres the projection again.</summary>
    bool SetCameraLensShift(Vector2 shift) => false;
    void SetCameraTransform(Vector3 eye, Vector3 target, Vector3 up);
    bool SetAmbientLight(Rgba32 color, bool linearColor = false);
    void PrepareDirectionalLight(string id);
    bool SetDirectionalLight(string id, Rgba32? color = null, Vector3? direction = null, bool linearColor = false);
    bool SetDepthFog(Rgba32 color, float near, float far, float minimumSpan = 0, bool affectBackground = true, float strength = 1, float curve = 1);
    /// <summary>A fog mixed in the values the screen shows, as the PS2's GS mixes it, over the unshaded textured surfaces
    /// that take fog: each vertex keeps a + b/z of its colour (z its view depth), through <paramref name="nearDensity"/> of the
    /// fog at <paramref name="near"/> and <paramref name="farDensity"/> at <paramref name="far"/>. Densities of 0 clear it.</summary>
    bool SetDisplayFog(Rgba32 color, float near, float far, float nearDensity, float farDensity) => false;
    void SetDialogueBox(string channelId, PortableDialogueBox box);
    void CloseDialogue(string actorId, bool removed = false);

    bool BindActorRig(string actorId, IReadOnlyList<PortableBoneRest> bones);
    bool SetActorRigPose(string actorId, ReadOnlySpan<PortableBonePose> poses);
    void SetEffectBillboards(string groupId, IReadOnlyList<PortableBillboard> billboards, Func<string, RasterImage?> textureLoader);
    void ClearEffectBillboards(string groupId);
    /// <summary>Places (or replaces) the shader fire and smoke <paramref name="id"/>; null removes it. False when the
    /// presentation draws none or the values are not finite and positive.</summary>
    bool SetFireSmoke(string id, PortableFireSmoke? effect) => false;
    /// <summary>Lays (or replaces) the field's modern sky, firelight, haze, shimmer and sharpening; null removes them.
    /// False when the presentation draws none or the values are out of range.</summary>
    bool SetAtmosphere(PortableAtmosphere? atmosphere) => false;

    void SetPointLight(int index, Vector3 position, Vector3 color, float range = 40f, float attenuation = 1f);
    void ClearPointLights();
    void SetActorShadow(string actorId, Vector3 position, bool visible, float radius = 0.42f, float alpha = 0.35f);
    void ClearActorShadows();

    // Presentation clock & physics
    float PresentationHz { get => 60f; set { } }
    bool PhysicsProcessing { get => true; set { } }
    void AdvancePresentation() { }
    void CommitPresentationFrame() { }

    // Retro / PS1 3D presentation controls
    bool SetAffineTextures(int gridX, int gridY) => false;
    bool SetColourDepth(int bits) => false;
    bool SetOrderingTable(PortableOrderingTable? table) => false;
    bool SetModelDepthCue(PortableModelDepthCue? cue) => false;
    bool SetVertexLight(PortableVertexLight? light, string set = "") => false;
    bool SetModelVertexColours(string actorId, IReadOnlyList<Vector4[]?>? colours, bool unshaded = false) => false;
    bool SetGeometryTint(int weight, int ticks) => false;
    /// <summary>Prepares the geometry tint over the first <paramref name="modelCount"/> loaded models' materials and the
    /// background layers; with <paramref name="untextured"/> false, untextured materials keep their colour. Once per scene.</summary>
    bool PrepareGeometryTint(int modelCount, bool untextured = true) => false;
    /// <summary>Ramps the prepared geometry tint to <paramref name="weight"/> / 32 over <paramref name="ticks"/> toward
    /// <paramref name="target"/> (or the offset target set by <see cref="SetGeometryTintOffset"/>), textured palettes in
    /// <paramref name="levels"/> channel levels, <paramref name="packedBorrow"/> carrying a channel's step into the next as
    /// a packed 16-bit colour word does.</summary>
    bool SetGeometryTint(int weight, int ticks, PortableGeometryTintTarget target, int levels, bool packedBorrow = false) => false;
    void UpdateTexture(string textureName, RasterImage image) { }
    /// <summary>Samples the textures of models loaded from now on, and the model pictures registered from now on
    /// (<see cref="RegisterModelTexture"/>), as painted pixel art: a diagonal staircase of texels draws as a straight line
    /// and texel edges are smoothed at the display's resolution, at any size (the console's affine texture addressing does
    /// not apply to them). Sprite pictures are not. Returns false when the presentation cannot.</summary>
    bool SetPixelArtModels(bool enabled) => false;
    /// <summary>The actors that cast the atmosphere's shadows (<see cref="PortableAtmosphere.Shadows"/>) onto the ground,
    /// replacing any named before (an empty list: none). Each frame each shown actor among them darkens the ground under its
    /// model softly, less the higher it stands above the ground, leaning away from the fires that light it, so a body made
    /// of many actors (one per bone) casts its own shape. An actor that does not exist yet or is hidden casts nothing until
    /// it is shown. False where the presentation draws no such shadows.</summary>
    bool SetShadowCasters(IReadOnlyList<string> actorIds) => false;

    // Actor transforms, physics, animation & billboard sprites
    bool SetActorPosition(string actorId, Vector3 position, bool relative = false) => false;
    bool SetActorScale(string actorId, Vector3 scale) => false;
    bool SetActorModelRotation(string actorId, int axis, float radians) => false;
    bool SetActorAnimation(string actorId, string animation, bool defaultForIdle = false) => false;
    bool SetActorControlInput(string actorId, Vector2 axis, bool jump = false, float speedScale = 1f, string? locomotion = null) => false;
    bool SetActorPhysics(string actorId, PortableActorPhysics physics) => false;
    bool SetActorSpeed(string actorId, float speed) => false;
    bool SetActorLight(string actorId, Rgba32 light) => false;
    /// <summary>
    /// Multiplies every surface the actor draws by a colour of its own, alpha included: (1, 1, 1, 1) leaves it as its
    /// model draws it. Unlike <see cref="SetActorLight"/>, which changes the model's own materials, this changes the actor
    /// alone, so many actors of one model (a console's model particles) can each fade and tint by themselves. Below full
    /// alpha a surface drawn opaque is blended over what lies behind it.
    /// </summary>
    bool SetActorColour(string actorId, Vector4 colour) => false;
    bool SetFieldLight(Rgba32 light, IEnumerable<string>? keepLit = null) => false;
    bool ParentActor(string actorId, string parentId, string anchorName = "") => false;
    /// <summary>
    /// Expresses an actor in the camera's own frame (x right, y up, looking down −z), or returns it to the field, keeping
    /// where it stands; its later transforms are then the camera's, as for a model drawn with a view of its own.
    /// </summary>
    bool SetActorCameraSpace(string actorId, bool enabled) => false;
    bool SetCharacter(string actorId, PortableCharacterBank bank, IReadOnlyDictionary<string, RasterImage> images, bool preservePresentation = false) => false;
    bool SetCharacterVisibility(string actorId, bool visible) => false;
    bool SetCharacterScreenDrawn(string actorId, bool screenDrawn) => false;
    bool ApplySpriteStyle(string actorId, PortableSpriteStyle style) => false;
    bool SetSpriteClip(string actorId, int side, float height) => false;
    PortablePresentedDrawing? GetPresentedActorDrawing(string actorId) => null;
    bool TryGetDrawingAnchor(string actorId, int index, out Vector3 offset) { offset = default; return false; }
    void UpdateCharacterDirection(string actorId, bool walking, float? requestedHeading = null, string? locomotion = null) { }

    // Models, ordering, bounds & rigs
    bool SetModelOrder(string actorId, PortableModelOrder order, Vector2? layer = null) => false;
    bool SetModelScreenBound(string actorId, PortableModelScreenBound? bound) => false;
    bool SetRigLight(string actorId, Rgba32 tint, Vector3? back = null) => false;
    /// <summary>
    /// One actor's own vertex light (<see cref="SetVertexLight"/>): its ambient, directions and colours light the vertex-lit
    /// surfaces the actor draws in place of the scene's; null gives it the scene's light again. The scene's steps and limit
    /// still apply. Drawings the actor is given afterwards take it when it is set again.
    /// </summary>
    bool SetActorVertexLight(string actorId, PortableVertexLight? light) => false;

    /// <summary>
    /// How much of its specular light (<see cref="PortableSurface.LightSpecular"/>) each vertex-lit surface the actor
    /// draws shows: 1 all of it, 0 none. A console may fade a model's highlights as it shrinks on the screen.
    /// </summary>
    bool SetActorSpecular(string actorId, float strength) => false;
    float GetRigDrawingHeight(string actorId) => 0f;
    bool SetGeometryTintOffset(PortableGeometryTintOffset? offset) => false;
    /// <summary>The frame last shown in the scene's screen frame (the screen layer's 320 x 224 frame as the viewport shows
    /// it), scaled to <paramref name="width"/> x <paramref name="height"/>, RGBA8; null where nothing is shown (headless).</summary>
    RasterImage? CaptureScreen(int width, int height) => null;

    // Camera & background layers
    bool SetCameraView(Vector3 eye, Vector3 target) => false;
    bool SetCameraOrbitControl(bool enabled, float step = MathF.PI / 4f, int ticks = 8) => false;
    bool SnapCamera(CameraPart component, Vector3 destination) => false;
    bool SetBackgroundLayerEnabled(string resourceId, bool enabled) => false;
    bool SetBackgroundColors(string resourceId, Vector3 top, Vector3 middle, Vector3 bottom, float? lowerAnchorScale = null) => false;
    bool SetBackgroundPanorama(string resourceId, float turns) => false;
    bool SetBackgroundPanoramaPicture(string resourceId, RasterImage image, Vector2 pixelSize) => false;
    bool SetBackgroundAnchor(float distance, float height) => false;
    Vector2 ProjectToScreen(Vector3 worldPosition) => default;
    bool IsBehindCamera(Vector3 worldPosition) => false;

    // Screen effects, fades, distortion, prompts & dialogue
    bool SetScreenBackground(Rgba32 color) => false;
    void FadeScreen(bool fadeIn, int ticks) { }
    void SetScreenFade(ScreenFadeMode mode, float level, float ratePerTick) { }
    bool SetScreenColorEffect(Rgba32 color, int ticks, PortableScreenBlend blend = PortableScreenBlend.Mix, bool actorClock = false, float gain = 1f, bool releaseWhenZero = false) => false;
    bool SetScreenDistortion(PortableScreenDistortion distortion) => false;
    /// <summary>
    /// Shows the screen twist (an encounter swirl): the picture drawn through a 64 by 64 grid on a square as wide as
    /// <paramref name="frame"/> (the source frame's size in its pixels) and centred on it, pinched toward the centre, each
    /// ring of the grid turned clockwise about the centre by <paramref name="turn"/> radians times its ring (cells in from
    /// the nearest edge) over 8, its colour multiplied by <paramref name="gain"/>. Held, it twists a copy of the display
    /// taken when it was first held; otherwise the frame as it is drawn. With a <paramref name="trail"/>, a square that
    /// wide in the frame's pixels (cut to the frame) centred on it, it twists the display as last shown outside the
    /// square instead, so the twist trails its earlier frames there while the picture grows in from the middle; 0 for
    /// none. False where it cannot be shown.
    /// </summary>
    bool SetScreenTwist(Vector2 frame, float turn, float gain, bool held, float trail = 0f) => false;
    /// <summary>Takes the screen twist away.</summary>
    void StopScreenTwist() { }
    /// <summary>
    /// Shows the held picture: a copy of the display as last shown, taken when it was first held, drawn over the field
    /// (under the screen layer's other pictures) at <paramref name="opacity"/>, 0 to 1. Held as the field is replaced
    /// and lowered a tick at a time, it dissolves the last place into the next. False where it cannot be shown (it needs
    /// a rendering device) or the opacity is not 0 to 1.
    /// </summary>
    bool SetScreenHold(float opacity) => false;
    /// <summary>Takes the held picture away and lets its copy go.</summary>
    void StopScreenHold() { }
    bool StopScreenDistortion(int ticks = 0, bool release = false) => false;
    bool SetScreenPrompt(string text, bool visible = true) => false;
    void OpenDialogue(string actorId, string text, PortableDialogueStyle style) { }
    void AdvanceDialogue() { }
    bool ShowScreenQuads(string key, IReadOnlyList<PortableScreenQuad> quads, IReadOnlyDictionary<string, RasterImage>? textures = null, Vector2? screenPosition = null, string actorId = "") => false;
    bool ShowScreenPolygons(string key, IReadOnlyList<PortableScreenPolygon> polygons, IReadOnlyDictionary<string, RasterImage>? textures = null) => false;
    void HideScreenQuads(string key) { }
    void HideScreenPolygons(string key) { }
    /// <summary>
    /// Shows the actors <paramref name="actorIds"/> (and nothing else) through a camera of their own at
    /// <paramref name="eye"/>, looking at <paramref name="target"/> with <paramref name="up"/> up and a vertical field of
    /// <paramref name="fovDegrees"/>, as the screen texture <paramref name="name"/>: <paramref name="pixels"/> wide and
    /// high, clear where no actor is drawn. Screen quads draw it by that name, as a console draws a model's close-up in a
    /// window of its own. The actors are still drawn in the scene's own view. Calling it again moves the camera. Each
    /// view sees only its own actors; up to five views show at once, and a further one is refused (false).
    /// </summary>
    bool ShowCameraView(string name, IReadOnlyList<string> actorIds, Vector3 eye, Vector3 target, Vector3 up, float fovDegrees, float near, float far, Vector2 pixels) => false;
    /// <summary>Stops the camera view <paramref name="name"/> (<see cref="ShowCameraView"/>); its actors are drawn only in the scene again.</summary>
    void HideCameraView(string name) { }

    void DrawLines(string key, ReadOnlySpan<PortableLine> lines, bool additive = true, uint layerMask = 1) { }
    void RegisterTexture(string id, RasterImage image) { }
    /// <summary>Registers a model's picture (one its polygons are drawn with) as <see cref="RegisterTexture"/> does; while
    /// pixel-art models are on (<see cref="SetPixelArtModels"/>) the polygons drawn with it sample it as pixel art. A
    /// picture that must stay exact (a colour table, a swatch) is registered with <see cref="RegisterTexture"/>.</summary>
    void RegisterModelTexture(string id, RasterImage image) => RegisterTexture(id, image);
    void DrawTriangles(string key, ReadOnlySpan<PortableTriangle> triangles, uint layerMask = 1, float emissionBoost = 0f) { }
    void RemoveTriangles(string key) { }
    PortableCameraView? GetCameraView() => null;
    float EffectEmissionBoost => 0f;
    void SetEffectLight(string key, Vector3 position, Vector3 color, int sprites, float range) { }
    void RemoveEffectLight(string key) { }
    bool PresentCommand(PresentationReceipt receipt, FieldCommand command, Action<PresentationReceipt> onComplete) => false;
    void SetScreenBlank(bool blank) { }
    float ScreenFadeLevel => 0f;
    Vector2? UnprojectPosition(Vector3 worldPoint) => null;

    void SetActorPartHighlight(string actorId, int[]? boneLimbs, int part) { }
    void PulseActorPartHighlight(string actorId, float pulse, float flash) { }
    void ShowRangeEllipsoid(string key, Matrix4x4 space, Vector3 centre, float yawRadians, Vector3 radii, Rgba32 color, int meridians = 4, int steps = 32) { }
    void HideRangeEllipsoid(string key) { }
    void ShowFloatingText(string text, Vector3 worldPosition, Rgba32 color, int frames, float pixelSize = 0.008f, int fontSize = 36, float risePerFrame = 0.015f) { }
    void StepFloatingTexts() { }
    void ClearFloatingTexts() { }

    float ActorHeading(string actorId) => 0f;
    void SetActorHeading(string actorId, float radians) { }
    bool TryGetActorShape(string actorId, out Vector3 angles, out Vector3 scale, out int swayCount) { angles = default; scale = Vector3.One; swayCount = 0; return false; }
    void ApplyActorBody(string actorId) { }
    ActorActivity ActorActivity(string actorId) => World.ActorActivity.None;
    string ActorCurrentAnimation(string actorId) => "";
    double ActorAnimationPosition(string actorId) => 0.0;
    double ActorAnimationLength(string actorId, string? clip = null) => 0.0;
    bool HasActorAnimation(string actorId, string clip) => false;
    void SetActorAnimationSpeed(string actorId, float speedScale) { }
    Matrix4x4? ActorBoneGlobalTransform(string actorId, string boneName) => null;
    Matrix4x4? ActorWeaponBoneGlobalTransform(string actorId, string boneName) => null;
    bool AttachActorToBone(string actorId, string parentActorId, string boneName, Matrix4x4 localTransform) => false;
    void DetachActorFromBone(string actorId) { }
    float ActorWeaponReach(string actorId) => 0f;
    void SetActorWeaponGlow(string actorId, int grey) { }
    void ProjectActorNear(string actorId, float projection, float far, float unitsPerMetre, Func<Vector3, float, float, float, (Vector2 Screen, Vector3 Drawn)> project, Func<Vector2, Vector2, Vector2, bool> gpuDrops) { }

    bool SpawnGltfActor(string actorId, string gltfPath) => false;
    bool SpawnCompiledModel(string actorId, string cacheKey, byte[] artifact, int headBone = -1) => false;
    bool AddActorAnimationSet(string actorId, string gltfPath) => false;
    bool AddCompiledAnimationClips(string actorId, IReadOnlyList<(string Clip, RigClip Animation)> clips) => false;
    bool RemoveActor(string actorId) => false;
    bool AttachActorEquipment(string actorId, string boneName, string gltfPath, bool shield, Matrix4x4 localTransform) => false;
    bool AttachCompiledEquipment(string actorId, int boneIndex, string cacheKey, byte[] artifact, bool shield, Matrix4x4 localTransform, bool visible = true) => false;
    void SetActorEquipmentVisible(string actorId, bool weaponVisible, bool shieldVisible) { }
    void ClearActorEquipment(string actorId) { }
    void SetActorTint(string actorId, Vector3 color, bool tinted) { }
    void SetActorLight(string actorId, Vector3 color) { }
    void PlaceSlopedActorShadow(string actorId, Matrix4x4 worldTransform, float alpha, bool visible) { }
    void SetRoomDim(bool dim, IEnumerable<string>? excludeActors = null) { }
    void SetFieldNearCut(float pixelCut) { }
    void SetModelOrder(string actorId, bool depthOrder) { }
    void SetRoomNearFaces(IReadOnlyList<(string ActorId, int[][] Faces)> roomFaces) { }
    void UpdateRoomNearFaces(float projection, float far, float near, float unitsPerMetre, bool firstPerson, Func<Vector3, float, float, float, (Vector2 Screen, Vector3 Drawn)> project, Func<Vector2, Vector2, Vector2, bool> gpuDrops) { }
    void LoadScreenPictures(IReadOnlyList<(RasterImage Image, Rgba32? Fill)> layers) { }
    void SetScreenPicturesOverMask(uint mask) { }
    void CarryScreenPicturesFrom(IPortableFieldPresentation previous) { }
    void ClearScreenPictures() { }
    void StopCameraPoints() { }
    void SetCameraAnchor(string actorId) { }
    string CameraAnchor => "";
    void ResetPhysicsInterpolation() { }
    bool SetOrderingTable(float unitScale, float nearBias, float farBias, float actorBias, int subdivisions, float nearClip, float lastEntry) => false;
}
