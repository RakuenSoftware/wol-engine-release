using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>One line the field draws: its ends and their colours (the line fades from one to the other).</summary>
public readonly record struct FieldLine(Vector3 From, Vector3 To, Color FromColor, Color ToColor);

public partial class FieldScene
{
    private readonly Dictionary<string, (MeshInstance3D View, ImmediateMesh Mesh)> _lineSets = new();

    /// <summary>
    /// Draws a set of lines in the field, replacing what the set drew before (none clears it): unshaded, by their
    /// vertex colours, added to what is behind them, or mixed by their alpha, on the render layers given.
    /// </summary>
    public Error DrawLines(string key, ReadOnlySpan<FieldLine> lines, bool add = true, uint layers = 1)
    {
        if (key.Length == 0) return Error.InvalidParameter;
        if (!_lineSets.TryGetValue(key, out var set))
        {
            var material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true, BlendMode = add ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            };
            var mesh = new ImmediateMesh();
            var view = new MeshInstance3D { Name = "Lines_" + key, Mesh = mesh, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Layers = layers };
            AddChild(view);
            _lineSets[key] = set = (view, mesh);
        }
        set.View.Layers = layers;
        set.Mesh.ClearSurfaces();
        if (lines.Length == 0) return Error.Ok;
        set.Mesh.SurfaceBegin(Mesh.PrimitiveType.Lines);
        foreach (var line in lines)
        {
            if (!line.From.IsFinite() || !line.To.IsFinite()) continue;
            set.Mesh.SurfaceSetColor(line.FromColor); set.Mesh.SurfaceAddVertex(line.From);
            set.Mesh.SurfaceSetColor(line.ToColor); set.Mesh.SurfaceAddVertex(line.To);
        }
        set.Mesh.SurfaceEnd();
        return Error.Ok;
    }
}
