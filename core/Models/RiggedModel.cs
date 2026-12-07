// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;

namespace Wol.Engine.Models;

/// <summary>
/// Decoded model data in model-local units. Bones are addressed by index, parents precede children,
/// rest rotations are identity, and each vertex is rigidly weighted to one bone.
/// No device resources or game-format knowledge. The game retains ownership of these buffers;
/// presentation reads them synchronously, without mutating them or retaining a runtime state copy.
/// </summary>
public sealed class RiggedModel
{
    public Quaternion Rotation { get; init; } = Quaternion.Identity;
    public float Scale { get; init; } = 1;
    public List<RigBone> Bones { get; } = new();
    public List<RigSurface> Surfaces { get; } = new();
    public List<(string Name, RigClip Animation)> Animations { get; } = new();
}

public readonly record struct RigBone(int Parent, Vector3 RestPosition);
public readonly record struct RigVertex(Vector3 Position, Vector2 UV, Vector4 Colour, int Bone);
public enum RigBlend { Opaque, Mix, Add, Subtract }

/// <summary>Triangle vertices in global rest space, each rigidly weighted to one bone.</summary>
public sealed class RigSurface
{
    public RigBlend Blend { get; init; }
    public bool TwoSided { get; init; }
    public bool VertexColours { get; init; }
    /// <summary>Material multiplier applied to the texture and optional display-space vertex colours.</summary>
    public Vector4 ColourMultiplier { get; init; } = Vector4.One;
    public RasterImage? Texture { get; init; }
    public List<RigVertex> Vertices { get; } = new();
}

public readonly record struct RigVectorKey(double Time, Vector3 Value);
public readonly record struct RigRotationKey(double Time, Quaternion Value);

/// <summary>Local bone tracks in seconds, ordered by time; absent tracks retain the bone's rest pose.</summary>
public sealed class RigBoneTrack
{
    public int Bone { get; init; }
    public List<RigVectorKey> Positions { get; } = new();
    public List<RigRotationKey> Rotations { get; } = new();
    public List<RigVectorKey> Scales { get; } = new();
}

public sealed class RigClip
{
    public double Length { get; init; }
    public bool Loop { get; set; }
    public List<RigBoneTrack> Tracks { get; } = new();
    /// <summary>Optional game-space cumulative movement per simulation frame; the host applies it to the actor.</summary>
    public List<Vector3>? Movement { get; set; }
}
