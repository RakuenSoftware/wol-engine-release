using Godot;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

/// <summary>
/// The realtime scene a game presents: the field it shows, the characters it holds, the camera it looks with and the
/// light it is lit by.
/// <para>
/// A game drives the scene through this contract and not through the engine's own type, so the game can be built on
/// another presentation engine that satisfies the same contract. The contract names only what a game needs of a
/// scene: the models it loads, the actors it places, the camera it moves and the light it sets. It says nothing of how
/// the scene is drawn.
/// </para>
/// </summary>
public interface IFieldPresentation
{
    /// <summary>The node the scene is drawn in: a scene is a node of the game's own tree.</summary>
    Node3D Node { get; }

    /// <summary>The camera the scene looks with.</summary>
    Camera3D Camera { get; }

    /// <summary>The actors the scene holds, by the name the game gives each.</summary>
    IReadOnlyDictionary<string, Node3D> Actors { get; }

    /// <summary>How many models the scene has loaded; the last of them is the one loaded last.</summary>
    int LoadedModels { get; }

    /// <summary>The walkmeshes of the loaded field, in the order the field lists them.</summary>
    WalkSurface[] WalkmeshLayers { get; }

    /// <summary>The actor under the player's control, by the name the game gives it.</summary>
    string PlayerId { get; set; }

    /// <summary>The triangle of the field's surface the player stands on, or -1 when it stands on none.</summary>
    int PlayerTriangle { get; }

    /// <summary>Whether the player controls the actor under their control.</summary>
    bool ControlEnabled { get; set; }

    /// <summary>Whether the game's script drives the camera, rather than the camera following the player.</summary>
    bool CameraScriptMode { get; set; }

    /// <summary>Whether the camera view is horizontally mirrored to restore right-handed screen orientation for y-reflected worlds.</summary>
    bool MirrorView { get; set; }

    /// <summary>Where the camera stands.</summary>
    Vector3 CameraEye { get; set; }

    /// <summary>What the camera looks at.</summary>
    Vector3 CameraTarget { get; set; }

    /// <summary>Shows a field: the models it holds, the objects that stand in it and the walkmeshes it is walked on.</summary>
    /// <param name="document">The field's own document, in the engine's field format.</param>
    /// <param name="textures">The pictures the field is drawn with, by the name the document gives them.</param>
    Error LoadField(GDictionary document, GDictionary textures);

    /// <summary>Loads models into the scene, after the field that holds them.</summary>
    /// <param name="models">The models' own documents, in the engine's model format.</param>
    /// <param name="textures">The pictures the models are drawn with, by the name the documents give them.</param>
    Error LoadModels(GArray models, GDictionary textures);

    /// <summary>Prepares the environment the scene is drawn in, so that the pictures of the display space are ready.</summary>
    void PrepareEnvironment();

    /// <summary>Places an actor in the scene, with the model it is drawn with.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="model">The model the actor is drawn with.</param>
    /// <param name="position">Where the actor stands.</param>
    /// <param name="body">The basis the actor's own matrix is built of; the identity when it is not given.</param>
    Error AddActor(string actorId, int model, Vector3 position, Basis? body = null);

    /// <summary>Shows an actor or hides it.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="visible">Whether the actor is shown.</param>
    Error SetActorVisible(string actorId, bool visible);

    /// <summary>Shows one surface of an actor's model, or hides it.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="surface">The surface of the actor's model, as the model document names it.</param>
    /// <param name="visible">Whether the surface is shown.</param>
    Error SetActorSurfaceVisible(string actorId, int surface, bool visible);

    /// <summary>Binds a rig to an actor, so that the actor is drawn through it.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="skin">The rig's skin.</param>
    /// <param name="skeleton">The path of the skeleton the skin is bound to.</param>
    Error SetActorSkin(string actorId, Skin skin, NodePath skeleton);

    /// <summary>Puts the player under the control of an actor, standing on a walkmesh.</summary>
    /// <param name="id">The name the actor is known by.</param>
    /// <param name="layer">The walkmesh the actor stands on.</param>
    /// <param name="layerIndex">The index of the walkmesh's layer; the first when it is not given.</param>
    /// <param name="requireSurface">Whether the actor must stand on the walkmesh's surface.</param>
    Error AttachPlayer(string id, WalkSurface layer, int layerIndex = -1, bool requireSurface = true);

    /// <summary>Where a point of the world stands on the field's surface.</summary>
    /// <param name="point">The point of the world.</param>
    /// <param name="startTriangle">The triangle the search starts at.</param>
    /// <param name="layer">The walkmesh the point is looked for on.</param>
    /// <param name="movement">The constraints the walk obeys.</param>
    SurfaceHit SurfacePosition(Vector3 point, int startTriangle = -1, WalkSurface? layer = null, SurfaceConstraints? movement = null);

    /// <summary>Follows an actor with the camera.</summary>
    /// <param name="actor">The name the actor is known by.</param>
    /// <param name="ticks">How long the camera takes to reach the actor; it arrives at once when it is not given.</param>
    Error FollowCamera(string actor, float ticks = 0);

    /// <summary>Places the camera around the actor it follows.</summary>
    /// <param name="distance">How far the camera stands from the actor.</param>
    /// <param name="verticalFov">How much the camera sees, in degrees.</param>
    /// <param name="azimuth">The direction the camera stands in, in radians.</param>
    /// <param name="pitchDegrees">How high the camera looks down, in degrees.</param>
    /// <param name="spriteNear">How near the camera's own pictures are cut.</param>
    Error SetCameraGeometry(float distance, float verticalFov, float azimuth, float pitchDegrees, float spriteNear = 0);
    /// <summary>The height above the followed body's feet a following camera watches, with its eye lifted alike; null keeps the default aim.</summary>
    float? CameraFocusHeight { get; set; }
    Error SetDepthOfField(float far, float farTransition, float near, float nearTransition, float amount);

    /// <summary>Keeps the camera within an area of the field.</summary>
    /// <param name="minimum">The area's lower corner.</param>
    /// <param name="maximum">The area's upper corner.</param>
    /// <param name="confinement">The walkmesh the camera is kept on.</param>
    /// <param name="invertWalkable">Whether the walkmesh's own walkable areas are the ones kept out.</param>
    Error SetCameraLimits(Vector2 minimum, Vector2 maximum, WalkSurface? confinement = null, bool invertWalkable = false);

    /// <summary>Sets the light the scene is lit by all round.</summary>
    /// <param name="color">The colour of the light.</param>
    /// <param name="linearColor">Whether the colour is given in the linear space of the display.</param>
    Error SetAmbientLight(Color color, bool linearColor = false);

    /// <summary>Prepares a light of the scene, so that it can be set afterwards.</summary>
    /// <param name="id">The name the light is known by.</param>
    void PrepareDirectionalLight(string id);

    /// <summary>Sets a light of the scene: its colour and the direction it shines from.</summary>
    /// <param name="id">The name the light is known by.</param>
    /// <param name="color">The colour of the light.</param>
    /// <param name="direction">The direction the light shines from.</param>
    /// <param name="linearColor">Whether the colour is given in the linear space of the display.</param>
    Error SetDirectionalLight(string id, Color? color = null, Vector3? direction = null, bool linearColor = false);

    /// <summary>Sets the fog of the scene's own depth.</summary>
    /// <param name="color">The colour of the fog.</param>
    /// <param name="near">How near the fog begins.</param>
    /// <param name="far">How far the fog ends.</param>
    /// <param name="minimumSpan">The least distance the fog covers.</param>
    /// <param name="affectBackground">Whether the fog reaches the background.</param>
    /// <param name="strength">How much of the fog's colour covers the scene at <paramref name="far"/> and beyond, from 0 to 1.</param>
    /// <param name="curve">The power the fog's eased rise from <paramref name="near"/> to <paramref name="far"/> is raised to: below 1 it thickens sooner.</param>
    /// <summary>Places (or replaces) the shader fire and smoke <paramref name="id"/> (see <see cref="FieldScene.SetFireSmoke"/>); null removes it.</summary>
    Error SetFireSmoke(string id, FireSmoke? effect);
    /// <summary>Lays (or replaces) the field's modern atmosphere (see <see cref="FieldScene.SetAtmosphere"/>); null removes it.</summary>
    Error SetAtmosphere(Atmosphere? atmosphere);
    /// <summary>Names the actors that cast the atmosphere's shadows (see <see cref="FieldScene.SetShadowCasters"/>).</summary>
    void SetShadowCasters(IReadOnlyList<string> actorIds);
    Error SetDepthFog(Color color, float near, float far, float minimumSpan = 0, bool affectBackground = true, float strength = 1, float curve = 1);
    /// <summary>A fog mixed in display values as the PS2's GS mixes it, over the unshaded textured surfaces that take fog (see <see cref="FieldScene.SetDisplayFog"/>).</summary>
    Error SetDisplayFog(Color colour, float near, float far, float nearDensity, float farDensity) => Error.Unavailable;

    /// <summary>Opens the window of an actor.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="message">The text the window holds.</param>
    /// <param name="style">The place and the size of the window.</param>
    Error OpenDialogue(string actorId, DialogueMessage message, DialogueStyle style);

    /// <summary>Shows a window of an actor, with the text it holds.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="view">The text and the place of the window.</param>
    Error SetDialogueView(string actorId, in DialogueView view);

    /// <summary>Closes the window of an actor.</summary>
    /// <param name="actorId">The name the actor is known by.</param>
    /// <param name="removed">Whether the actor is taken away with the window.</param>
    void CloseDialogue(string actorId, bool removed = false);

    /// <summary>
    /// The material a picture is drawn with: the picture's own texture and the blend of the engine's vocabulary
    /// ("mix", "add" or "subtract"). The scene's own particles draw their pictures with the same materials, so a
    /// picture drawn by the game and a picture drawn by a particle blend alike.
    /// </summary>
    /// <param name="texture">The picture to draw.</param>
    /// <param name="blend">The blend of the engine's vocabulary.</param>
    /// <param name="linear">Whether the picture is sampled smoothly.</param>
    Material? PictureMaterial(Texture2D texture, string blend, bool linear = false);
}
