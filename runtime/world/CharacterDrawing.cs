using Godot;
using System.Collections.Generic;

namespace Wol.Engine.World;

public sealed record CharacterDrawing(string Id, Vector2 Offset, Vector2? Size, int? SourceExtent, int? SourceHeight, string Asset, Vector2[]? Anchors = null, float AnchorQuantum = 0, SpriteDrawingLayer[]? Layers = null);
/// <summary>One picture of a layered drawing. It shares its frame's canvas and is drawn in the sprite's primary or
/// secondary tint, at the view depth of a point offset from the sprite origin (sprite-local units) plus a bias toward
/// the camera (scene units).</summary>
public sealed record SpriteDrawingLayer(Texture2D Picture, bool SecondaryTint, Vector3 DepthAnchor, float DepthBias);
/// <summary>A sample of a layered animation draws its drawing's layers instead of its frame picture.</summary>
public readonly record struct CharacterSample(CharacterDrawing Drawing, bool FlipX, bool FlipY, float? Scale, bool Layered = false);
public readonly record struct CharacterAnimationPhysics(double GravityPerTick, double? Hz);
public sealed record CharacterJump(string Animation, double TakeoffTicks, double VelocityPerTick, double GravityPerTick, double? Hz);

public sealed class CharacterDefinition
{
    public string ViewAxis = "camera";
    public bool MirrorPositive = true, GroundOrigin, CameraFacing;
    public float PixelSize = .03125f;
    public double AnimationHz;
    public CharacterJump? Jump;
    public Dictionary<string, CharacterDrawing> Frames = new();
    public Dictionary<string, CharacterSample[]> Animations = new();
    public Dictionary<string, CharacterAnimationPhysics> Physics = new();
    public Dictionary<string, bool> HoldCompletion = new();
}
