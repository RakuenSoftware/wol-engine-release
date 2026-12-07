using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>How a field triangle is blended with what is behind it: mixed by its alpha, added, or subtracted.</summary>
public enum FieldBlend : byte { Mix, Add, Subtract }

/// <summary>
/// One triangle the field draws: its texture (none for its colours alone) and blend, its corners with their texture
/// coordinates and colours; <see cref="Pull"/> brings its depth that far toward the eye (stopping short of the near
/// plane), and <see cref="Behind"/> puts it behind everything.
/// </summary>
public readonly record struct FieldTriangle(Texture2D? Texture, FieldBlend Blend, Vector3 A, Vector3 B, Vector3 C, Vector2 Ua, Vector2 Ub, Vector2 Uc, Color Ca, Color Cb, Color Cc, float Pull = 0, bool Behind = false);

public partial class FieldScene
{
    private readonly Dictionary<string, (MeshInstance3D View, ImmediateMesh Mesh)> _triangleSets = new();
    private readonly Dictionary<(Texture2D?, FieldBlend), ShaderMaterial> _triangleMaterials = new();
    private static readonly Dictionary<FieldBlend, Shader> TriangleShaders = new();
    private static readonly StringName TriangleNearParameter = "near", TriangleBoostParameter = "boost";

    /// <summary>
    /// Draws a set of triangles in the field, replacing what the set drew before (none clears it): unshaded, by their
    /// textures and colours, one surface for each texture and blend, on the render layers given. Added triangles are
    /// drawn at <paramref name="boost"/> times their colour (above 1 to bloom).
    /// </summary>
    public Error DrawTriangles(string key, ReadOnlySpan<FieldTriangle> triangles, uint layers = 1, float boost = 1)
    {
        if (key.Length == 0 || !float.IsFinite(boost)) return Error.InvalidParameter;
        if (!_triangleSets.TryGetValue(key, out var set))
        {
            var mesh = new ImmediateMesh();
            var view = new MeshInstance3D { Name = "Triangles_" + key, Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(view);
            _triangleSets[key] = set = (view, mesh);
        }
        set.View.Layers = layers;
        set.Mesh.ClearSurfaces();
        if (triangles.Length == 0) return Error.Ok;
        var keys = new List<(Texture2D?, FieldBlend)>();
        foreach (var t in triangles) if (!keys.Contains((t.Texture, t.Blend))) keys.Add((t.Texture, t.Blend));
        foreach (var (texture, blend) in keys)
        {
            var material = TriangleMaterial(texture, blend);
            material.SetShaderParameter(TriangleNearParameter, Camera.Near * 1.01f);
            material.SetShaderParameter(TriangleBoostParameter, blend == FieldBlend.Add ? boost : 1f);
            set.Mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, material);
            foreach (var t in triangles)
            {
                if (t.Texture != texture || t.Blend != blend) continue;
                var pull = new Vector2(t.Pull, t.Behind ? 1 : 0);
                set.Mesh.SurfaceSetColor(t.Ca); set.Mesh.SurfaceSetUV(t.Ua); set.Mesh.SurfaceSetUV2(pull); set.Mesh.SurfaceAddVertex(t.A);
                set.Mesh.SurfaceSetColor(t.Cb); set.Mesh.SurfaceSetUV(t.Ub); set.Mesh.SurfaceSetUV2(pull); set.Mesh.SurfaceAddVertex(t.B);
                set.Mesh.SurfaceSetColor(t.Cc); set.Mesh.SurfaceSetUV(t.Uc); set.Mesh.SurfaceSetUV2(pull); set.Mesh.SurfaceAddVertex(t.C);
            }
            set.Mesh.SurfaceEnd();
        }
        return Error.Ok;
    }

    /// <summary>Removes a set of triangles.</summary>
    public void RemoveTriangles(string key)
    {
        if (_triangleSets.Remove(key, out var set)) set.View.QueueFree();
    }

    private ShaderMaterial TriangleMaterial(Texture2D? texture, FieldBlend blend)
    {
        if (_triangleMaterials.TryGetValue((texture, blend), out var material)) return material;
        if (!TriangleShaders.TryGetValue(blend, out var shader))
        {
            string mode = blend switch { FieldBlend.Add => "blend_add", FieldBlend.Subtract => "blend_sub", _ => "blend_mix" };
            TriangleShaders[blend] = shader = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial; render_mode unshaded,cull_disabled,depth_draw_never," + mode + "; uniform sampler2D picture : source_color, filter_nearest, hint_default_white; uniform float near = 0.5; uniform float boost = 1.0; void vertex(){ vec4 view = MODELVIEW_MATRIX * vec4(VERTEX, 1.0); POSITION = PROJECTION_MATRIX * view; vec4 pulled = PROJECTION_MATRIX * vec4(view.xy, min(view.z + UV2.x, -near), 1.0); POSITION.z = pulled.z / pulled.w * POSITION.w; if (UV2.y > 0.5) { POSITION.z = (CLIP_SPACE_FAR > 0.5 ? CLIP_SPACE_FAR - 0.00001 : CLIP_SPACE_FAR + 0.00001) * POSITION.w; } } void fragment(){ vec4 c = texture(picture, UV) * COLOR; ALBEDO = wol_out(wol_encode(c.rgb * boost)); ALPHA = c.a; }") };
        }
        material = new ShaderMaterial { Shader = shader };
        if (texture != null) material.SetShaderParameter("picture", texture);
        _triangleMaterials[(texture, blend)] = material;
        return material;
    }
}
