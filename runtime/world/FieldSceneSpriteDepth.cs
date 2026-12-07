using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class FieldScene
{
    /// <summary>Sprites whose drawing order follows another actor: each rendered frame the sprite's sorting key is set
    /// to the source's own key, so it sorts among other transparent drawings exactly where the source sorts.</summary>
    private readonly Dictionary<string, string> _spriteDepthSources = new();

    /// <summary>Take this sprite's drawing order from another actor every rendered frame; an empty source restores
    /// the sprite's own order. A source with a sprite contributes that sprite's sorting key; any other source
    /// contributes its body origin. A source removed later leaves the sprite at its own order.</summary>
    public Error SetSpriteDepthSource(string actor, string source)
    {
        if (!CharacterSprites.TryGetValue(actor, out var sprite)) return Error.DoesNotExist;
        if (source.Length == 0)
        {
            if (_spriteDepthSources.Remove(actor)) { sprite.SortingOffset = 0; sprite.SortingUseAabbCenter = true; }
            return Error.Ok;
        }
        if (source == actor || !Actors.ContainsKey(source)) return Error.DoesNotExist;
        for (string next = source; _spriteDepthSources.TryGetValue(next, out var further); next = further)
            if (further == actor) return Error.InvalidParameter;
        _spriteDepthSources[actor] = source; sprite.SortingUseAabbCenter = false;
        UpdateSpriteDepthSources();
        return Error.Ok;
    }

    public bool TryGetSpriteDepthSource(string actor, out string source) => _spriteDepthSources.TryGetValue(actor, out source!);

    /// <summary>Godot sorts transparent instances by a depth key: the distance from the camera origin (perspective) or
    /// from the near plane (orthogonal) to the instance origin, or with an AABB centre to its centre (perspective) or
    /// its corner nearest the camera (orthogonal), minus the sorting offset. Poses are the samples rendered this frame.</summary>
    private void UpdateSpriteDepthSources()
    {
        if (_spriteDepthSources.Count == 0) return;
        var camera = _presentation?.SamplePresentationPose(Camera).Transform ?? Camera.GlobalTransform;
        bool orthogonal = Camera.Projection == Camera3D.ProjectionType.Orthogonal;
        Vector3 forward = -camera.Basis.Z.Normalized();
        float Key(Vector3 point) => orthogonal ? forward.Dot(point - camera.Origin) : camera.Origin.DistanceTo(point);
        Transform3D Pose(Node3D node) => _presentation?.SamplePresentationPose(node).Transform ?? node.GlobalTransform;
        float SourceKey(string id, int remaining)
        {
            if (!CharacterSprites.TryGetValue(id, out var sprite)) return Actors.TryGetValue(id, out var body) ? Key(Pose(body).Origin) : float.NaN;
            var pose = Pose(sprite);
            if (_spriteDepthSources.TryGetValue(id, out var further))
                return remaining > 0 && SourceKey(further, remaining - 1) is var followed && float.IsFinite(followed) ? followed : Key(pose.Origin);
            if (!sprite.SortingUseAabbCenter) return Key(pose.Origin) - sprite.SortingOffset;
            var box = sprite.CustomAabb.Size != Vector3.Zero ? sprite.CustomAabb : sprite.GetAabb();
            if (sprite.ExtraCullMargin > 0) box = box.Grow(sprite.ExtraCullMargin);
            box = pose * box;
            return Key(orthogonal ? box.GetSupport(-forward) : box.GetCenter()) - sprite.SortingOffset;
        }
        foreach (var (actor, source) in _spriteDepthSources)
        {
            if (!CharacterSprites.TryGetValue(actor, out var sprite)) continue;
            float target = SourceKey(source, _spriteDepthSources.Count);
            sprite.SortingOffset = float.IsFinite(target) ? Key(Pose(sprite).Origin) - target : 0;
        }
    }
}
