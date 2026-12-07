using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private sealed class Rim
    {
        public readonly List<(MeshInstance3D Source, MeshInstance3D Copy)> Copies = new();
        public readonly List<ShaderMaterial> Materials = new();
    }

    private readonly Dictionary<string, Rim> _rims = new();
    private static readonly StringName RimTintParameter = "tint", RimOffsetParameter = "offset", RimPushParameter = "push";
    private static Shader? _rimShader;

    private const string RimShaderCode = @"shader_type spatial;
render_mode unshaded, cull_disabled, shadows_disabled;
uniform sampler2D albedo_texture : source_color, filter_nearest;
uniform bool textured;
uniform vec4 tint : source_color = vec4(1.0);
uniform float alpha_scissor;
uniform vec3 offset;
uniform float push;
void vertex() {
    vec4 world = MODEL_MATRIX * vec4(VERTEX, 1.0);
    world.xyz += offset;
    vec4 view = VIEW_MATRIX * world;
    float depth = max(-view.z, 0.0001);
    view.xyz *= (depth + push) / depth;
    POSITION = PROJECTION_MATRIX * view;
}
void fragment() {
    vec4 texel = textured ? texture(albedo_texture, UV) : vec4(1.0);
    if (texel.a < alpha_scissor) discard;
    ALBEDO = wol_out(wol_encode(texel.rgb * tint.rgb));
}";

    /// <summary>
    /// Draws a tinted copy of an actor behind it: each of its meshes again, unlit, its texture times
    /// <paramref name="tint"/> (white shows it as made), moved by <paramref name="offset"/> (field units) and pushed
    /// <paramref name="push"/> units further from the eye along its line of sight, so the actor covers the copy wherever
    /// they overlap and it shows as a coloured rim about the actor. A null tint takes the rim away.
    /// </summary>
    public Error SetActorRim(string actorId, Vector3 offset, float push, Color? tint)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (!offset.IsFinite() || !float.IsFinite(push)) return Error.InvalidParameter;
        _rims.TryGetValue(actorId, out var rim);
        // A rim whose model has been swapped since is made again.
        if (rim != null && (tint == null || rim.Copies.Exists(c => !GodotObject.IsInstanceValid(c.Source) || c.Source.Mesh != c.Copy.Mesh)))
        {
            foreach (var (_, copy) in rim.Copies) if (GodotObject.IsInstanceValid(copy)) copy.QueueFree();
            _rims.Remove(actorId);
            rim = null;
        }
        if (tint is not { } colour) return Error.Ok;
        if (rim == null)
        {
            _rimShader ??= new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions(RimShaderCode) };
            rim = new Rim();
            foreach (var node in actor.FindChildren("*", "MeshInstance3D", true, false))
            {
                var source = (MeshInstance3D)node;
                if (source.Mesh == null || source.Name == "Shadow" || source.HasMeta("rim")) continue;
                var copy = new MeshInstance3D { Name = "Rim", Mesh = source.Mesh, Skin = source.Skin, Skeleton = source.Skeleton, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Layers = source.Layers };
                copy.SetMeta("rim", true);
                for (int surface = 0; surface < source.Mesh.GetSurfaceCount(); surface++)
                {
                    var material = new ShaderMaterial { Shader = _rimShader };
                    if (source.GetActiveMaterial(surface) is BaseMaterial3D made)
                    {
                        material.SetShaderParameter("textured", made.AlbedoTexture != null);
                        material.SetShaderParameter("albedo_texture", made.AlbedoTexture == null ? default : Variant.From(made.AlbedoTexture));
                        material.SetShaderParameter("alpha_scissor", made.Transparency switch
                        {
                            BaseMaterial3D.TransparencyEnum.AlphaScissor or BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass => made.AlphaScissorThreshold,
                            BaseMaterial3D.TransparencyEnum.Disabled => 0f,
                            _ => 0.5f,
                        });
                    }
                    copy.SetSurfaceOverrideMaterial(surface, material);
                    rim.Materials.Add(material);
                }
                source.AddSibling(copy);
                rim.Copies.Add((source, copy));
            }
            _rims[actorId] = rim;
        }
        var shift = actor.GetParentNode3D() is { } parent && parent.IsInsideTree() ? parent.GlobalBasis * offset : offset;
        foreach (var material in rim.Materials)
        {
            material.SetShaderParameter(RimTintParameter, colour);
            material.SetShaderParameter(RimOffsetParameter, shift);
            material.SetShaderParameter(RimPushParameter, push);
        }
        return Error.Ok;
    }
}
