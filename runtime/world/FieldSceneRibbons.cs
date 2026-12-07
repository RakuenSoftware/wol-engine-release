using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

/// <summary>
/// A textured strip drawn through points derived from an owner drawing's anchors (whips, ropes, trails).
/// Control point j follows drawing anchor <see cref="Anchors"/>[j]; drawn sample k is the weighted sum
/// of the control points with row k of <see cref="Samples"/>. Consecutive samples form segments whose
/// width is constant on screen; segment s samples texture column s modulo <see cref="Columns"/>.
/// </summary>
public sealed class SpriteRibbonSpec
{
    public int[] Anchors = [];
    /// <summary>Row-major weights, Anchors.Length per drawn sample.</summary>
    public float[] Samples = [];
    /// <summary>Full width in reference pixels of a viewport <see cref="ReferenceHeight"/> pixels tall.</summary>
    public float Width, ReferenceHeight;
    public Image? Texture;
    /// <summary>Texture columns cycled by consecutive segments, and the drawn fraction of the texture height.</summary>
    public int Columns = 1;
    public float RowSpan = 1;
    public Color Color = Colors.White;
    public string Blend = "mix";
    /// <summary>Leading control points that take their anchor every tick; the others move by
    /// <see cref="Follow"/> of their remaining distance, truncated toward zero in <see cref="Quantum"/> steps.</summary>
    public int Snapped = 1;
    public float Follow = 1, Quantum;
    /// <summary>Consecutive segments sharing one front/back layer flag, and the view-depth distance of a layer from the owner.</summary>
    public int SegmentsPerLayer;
    public bool[] Behind = [];
    public float LayerDepth;

    public bool IsValid()
    {
        int count = Anchors.Length;
        if (count < 1 || Samples.Length < count * 2 || Samples.Length % count != 0 || Width <= 0 || ReferenceHeight <= 0 || Columns < 1 || RowSpan is <= 0 or > 1 || Snapped < 0 || Snapped > count) return false;
        if (Follow is <= 0 or > 1 || Quantum < 0 || !float.IsFinite(Quantum) || LayerDepth < 0 || !float.IsFinite(LayerDepth) || SegmentsPerLayer < 0 || SegmentsPerLayer > 0 && Behind.Length == 0) return false;
        if (Blend is not ("mix" or "add" or "subtract")) return false;
        foreach (int anchor in Anchors) if (anchor < 0) return false;
        foreach (float weight in Samples) if (!float.IsFinite(weight)) return false;
        return Texture != null && Texture.GetWidth() >= Columns && Texture.GetHeight() > 0;
    }
}

public partial class FieldScene
{
    private sealed class SpriteRibbon
    {
        public required string Owner;
        public required SpriteRibbonSpec Spec;
        public required Vector2[] Current;
        public required MeshInstance3D[] Drawings;
        public required ImmediateMesh[] Meshes;
        public required StandardMaterial3D Material;
        public bool Started;
        public Vector2[] Corners = new Vector2[2];
        public int FrontSegments, BehindSegments;
    }
    private readonly Dictionary<string, SpriteRibbon> _ribbons = new();
    private Vector3[] _ribbonSamples = [];

    /// <summary>Start (or replace) ribbon <paramref name="id"/> on the live drawing of <paramref name="owner"/>.</summary>
    public Error SetSpriteRibbon(string id, string owner, SpriteRibbonSpec spec)
    {
        if (string.IsNullOrEmpty(id) || !Actors.ContainsKey(owner) || !CharacterSprites.ContainsKey(owner) || !spec.IsValid()) return Error.InvalidParameter;
        ClearSpriteRibbon(id);
        var texture = ImageTexture.CreateFromImage(spec.Texture);
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest, AlbedoTexture = texture, AlbedoColor = spec.Color,
            BlendMode = spec.Blend == "add" ? BaseMaterial3D.BlendModeEnum.Add : spec.Blend == "subtract" ? BaseMaterial3D.BlendModeEnum.Sub : BaseMaterial3D.BlendModeEnum.Mix,
        };
        var meshes = new ImmediateMesh[2]; var drawings = new MeshInstance3D[2];
        for (int layer = 0; layer < 2; layer++)
        {
            meshes[layer] = new ImmediateMesh();
            drawings[layer] = new MeshInstance3D { Mesh = meshes[layer], MaterialOverride = material, Visible = false, TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            Geometry.AddChild(drawings[layer]); drawings[layer].GlobalTransform = Transform3D.Identity;
        }
        _ribbons[id] = new SpriteRibbon { Owner = owner, Spec = spec, Current = new Vector2[spec.Anchors.Length], Drawings = drawings, Meshes = meshes, Material = material };
        return Error.Ok;
    }

    /// <summary>Change one layer flag of a running ribbon: segments [layer*SegmentsPerLayer, ...) draw behind or in front of the owner.</summary>
    public Error SetSpriteRibbonLayer(string id, int layer, bool behind)
    {
        if (!_ribbons.TryGetValue(id, out var ribbon)) return Error.DoesNotExist;
        if ((uint)layer >= (uint)ribbon.Spec.Behind.Length) return Error.InvalidParameter;
        ribbon.Spec.Behind[layer] = behind; return Error.Ok;
    }

    public Error ClearSpriteRibbon(string id)
    {
        if (!_ribbons.Remove(id, out var ribbon)) return Error.Ok;
        foreach (var drawing in ribbon.Drawings) { drawing.GetParent()?.RemoveChild(drawing); drawing.QueueFree(); }
        return Error.Ok;
    }

    public bool HasSpriteRibbon(string id) => _ribbons.ContainsKey(id);

    /// <summary>The eased control points of a running ribbon in owner drawing units (contracts and diagnostics).</summary>
    public bool TryGetSpriteRibbonPoints(string id, out ReadOnlySpan<Vector2> points)
    {
        points = default; if (!_ribbons.TryGetValue(id, out var ribbon) || !ribbon.Started) return false;
        points = ribbon.Current; return true;
    }

    private static float RibbonStep(float from, float to, float follow, float quantum)
    {
        if (quantum <= 0) return from + (to - from) * follow;
        double units = Math.Round((to - from) / quantum);
        return from + (float)(Math.Truncate(units * follow) * quantum);
    }

    private void AdvanceSpriteRibbons(bool advanceActors)
    {
        foreach (var ribbon in _ribbons.Values)
        {
            var spec = ribbon.Spec; foreach (var drawing in ribbon.Drawings) drawing.Visible = false;
            ribbon.FrontSegments = ribbon.BehindSegments = 0;
            if (!Actors.TryGetValue(ribbon.Owner, out var body) || !body.IsInsideTree() || !CharacterSprites.TryGetValue(ribbon.Owner, out var sprite)) continue;
            bool complete = true;
            for (int index = 0; index < spec.Anchors.Length; index++)
            {
                if (!TryGetDrawingAnchor(ribbon.Owner, spec.Anchors[index], out var offset)) { complete = false; break; }
                var target = new Vector2(offset.X, offset.Y);
                if (!ribbon.Started || index < spec.Snapped) ribbon.Current[index] = target;
                else if (advanceActors) ribbon.Current[index] = new(RibbonStep(ribbon.Current[index].X, target.X, spec.Follow, spec.Quantum), RibbonStep(ribbon.Current[index].Y, target.Y, spec.Follow, spec.Quantum));
            }
            if (!complete) continue;
            ribbon.Started = true;
            if (!body.Visible || !sprite.IsVisibleInTree()) continue;
            DrawSpriteRibbon(ribbon, sprite.GlobalPosition);
        }
    }

    private void DrawSpriteRibbon(SpriteRibbon ribbon, Vector3 origin)
    {
        var spec = ribbon.Spec; int count = spec.Anchors.Length, samples = spec.Samples.Length / count;
        var basis = Camera.GlobalBasis; Vector3 right = basis.X, up = basis.Y;
        if (_ribbonSamples.Length < samples) _ribbonSamples = new Vector3[samples];
        for (int sample = 0; sample < samples; sample++)
        {
            Vector2 point = Vector2.Zero;
            for (int index = 0; index < count; index++) point += ribbon.Current[index] * spec.Samples[sample * count + index];
            _ribbonSamples[sample] = origin + right * point.X + up * point.Y;
        }
        float depth = -Camera.ToLocal(origin).Z; if (depth <= Camera.Near) return;
        float viewportHeight = Camera.GetViewport().GetVisibleRect().Size.Y, halfWidth = spec.Width * .5f * viewportHeight / spec.ReferenceHeight;
        float columnWidth = 1f / spec.Texture!.GetWidth();
        foreach (var mesh in ribbon.Meshes) mesh.ClearSurfaces();
        bool frontOpen = false, behindOpen = false; int drawn = 0; ribbon.FrontSegments = ribbon.BehindSegments = 0;
        for (int sample = 0; sample + 1 < samples; sample++)
        {
            Vector3 a = _ribbonSamples[sample], b = _ribbonSamples[sample + 1];
            if (a.IsEqualApprox(b) || Camera.IsPositionBehind(a) || Camera.IsPositionBehind(b)) continue;
            Vector2 start = Camera.UnprojectPosition(a), end = Camera.UnprojectPosition(b), edge = end - start;
            if (edge.LengthSquared() == 0) continue;
            var side = new Vector2(-edge.Y, edge.X).Normalized() * halfWidth;
            if (drawn == 0) { ribbon.Corners[0] = start - side; ribbon.Corners[1] = start + side; }
            Vector2 c0 = ribbon.Corners[0], c1 = ribbon.Corners[1], c2 = end - side, c3 = end + side;
            ribbon.Corners[0] = c2; ribbon.Corners[1] = c3;
            int layerIndex = spec.SegmentsPerLayer > 0 ? Math.Min(drawn / spec.SegmentsPerLayer, spec.Behind.Length - 1) : -1;
            int layer = layerIndex >= 0 && spec.Behind[layerIndex] ? 1 : 0;
            float layerDepth = depth + (layerIndex < 0 ? 0 : layer == 1 ? spec.LayerDepth : -spec.LayerDepth);
            var mesh = ribbon.Meshes[layer];
            if (layer == 0 ? !frontOpen : !behindOpen) { mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles); if (layer == 0) frontOpen = true; else behindOpen = true; }
            float u0 = (drawn % spec.Columns) * columnWidth, u1 = u0 + columnWidth, v1 = spec.RowSpan;
            Vector3 p0 = Camera.ProjectPosition(c0, layerDepth), p1 = Camera.ProjectPosition(c1, layerDepth), p2 = Camera.ProjectPosition(c2, layerDepth), p3 = Camera.ProjectPosition(c3, layerDepth);
            mesh.SurfaceSetUV(new(u0, 0)); mesh.SurfaceAddVertex(p0); mesh.SurfaceSetUV(new(u1, 0)); mesh.SurfaceAddVertex(p1); mesh.SurfaceSetUV(new(u0, v1)); mesh.SurfaceAddVertex(p2);
            mesh.SurfaceSetUV(new(u1, 0)); mesh.SurfaceAddVertex(p1); mesh.SurfaceSetUV(new(u1, v1)); mesh.SurfaceAddVertex(p3); mesh.SurfaceSetUV(new(u0, v1)); mesh.SurfaceAddVertex(p2);
            if (layer == 0) ribbon.FrontSegments++; else ribbon.BehindSegments++;
            drawn++;
        }
        for (int layer = 0; layer < 2; layer++)
        {
            if (layer == 0 ? !frontOpen : !behindOpen) continue;
            ribbon.Meshes[layer].SurfaceEnd(); ribbon.Drawings[layer].Visible = true;
            ribbon.Drawings[layer].SortingOffset = layer == 1 ? -spec.LayerDepth : spec.LayerDepth;
        }
    }

    /// <summary>Segments drawn by the last presentation tick in each layer (front, behind); contracts use this.</summary>
    public (int Front, int Behind) SpriteRibbonSegments(string id)
    {
        if (!_ribbons.TryGetValue(id, out var ribbon)) return (0, 0);
        return (ribbon.Drawings[0].Visible ? ribbon.FrontSegments : 0, ribbon.Drawings[1].Visible ? ribbon.BehindSegments : 0);
    }
}
