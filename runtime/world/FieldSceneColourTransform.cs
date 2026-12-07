using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>
/// A transform of a model's texture colours, in display values: each colour times <see cref="Scale"/>, plus its grey
/// ((2r + 3g + b) / 6) times <see cref="Grey"/>, plus <see cref="Offset"/>, clamped, then held at least at
/// <see cref="Floor"/>; drawn added to the screen with <see cref="Add"/>. The identity leaves the models as made.
/// </summary>
public readonly record struct ColourTransform(float Scale, float Grey, Vector3 Offset, Vector3 Floor, bool Add)
{
    public bool Identity => Scale == 1 && Grey == 0 && Offset == Vector3.Zero && Floor == Vector3.Zero && !Add;
}

public partial class FieldScene
{
    private readonly Dictionary<(StandardMaterial3D, bool), ShaderMaterial> _transformShaders = new();
    private static readonly StringName TransformAlbedoParameter = "albedo", TransformUv1OffsetParameter = "uv1_offset", TransformFadeParameter = "distance_fade_min", PaletteScaleParameter = "palette_scale",
        PaletteGreyParameter = "palette_grey", PaletteOffsetParameter = "palette_offset", PaletteFloorParameter = "palette_floor";

    /// <summary>
    /// Draws the actors' textured models with a colour transform (by standing a shader in for each material, which
    /// follows the material's colour, scroll and near cut), or as made again with the identity.
    /// </summary>
    public void SetColourTransform(IEnumerable<string> actorIds, ColourTransform transform)
    {
        foreach (string id in actorIds)
        {
            if (!Actors.TryGetValue(id, out var actor)) continue;
            foreach (var found in actor.FindChildren("*", "MeshInstance3D", true, false))
            {
                var mesh = (MeshInstance3D)found;
                if (mesh.Mesh == null) continue;
                for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
                {
                    if (mesh.Mesh.SurfaceGetMaterial(surface) is not StandardMaterial3D material) continue;
                    if (transform.Identity) { mesh.SetSurfaceOverrideMaterial(surface, null); continue; }
                    if (!_transformShaders.TryGetValue((material, transform.Add), out var shader))
                    {
                        if (TransformShader(material, transform.Add) is not { } made) continue;
                        _transformShaders[(material, transform.Add)] = shader = made;
                    }
                    shader.SetShaderParameter(TransformAlbedoParameter, material.AlbedoColor);
                    shader.SetShaderParameter(TransformUv1OffsetParameter, material.Uv1Offset);
                    shader.SetShaderParameter(TransformFadeParameter, material.DistanceFadeMinDistance);
                    shader.SetShaderParameter(PaletteScaleParameter, transform.Scale);
                    shader.SetShaderParameter(PaletteGreyParameter, transform.Grey);
                    shader.SetShaderParameter(PaletteOffsetParameter, transform.Offset);
                    shader.SetShaderParameter(PaletteFloorParameter, transform.Floor);
                    mesh.SetSurfaceOverrideMaterial(surface, shader);
                }
            }
        }
    }

    private static ShaderMaterial? TransformShader(StandardMaterial3D material, bool add)
    {
        // Untextured polygons take no palette; billboards keep their material.
        if (material.BillboardMode != BaseMaterial3D.BillboardModeEnum.Disabled || material.AlbedoTexture == null) return null;
        var modes = new List<string>
        {
            add ? "blend_add" : material.BlendMode switch { BaseMaterial3D.BlendModeEnum.Add => "blend_add", BaseMaterial3D.BlendModeEnum.Sub => "blend_sub", _ => "blend_mix" },
            material.CullMode switch { BaseMaterial3D.CullModeEnum.Back => "cull_back", BaseMaterial3D.CullModeEnum.Front => "cull_front", _ => "cull_disabled" },
            material.DepthDrawMode == BaseMaterial3D.DepthDrawModeEnum.Disabled ? "depth_draw_never" : "depth_draw_opaque",
        };
        if (material.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded) modes.Add("unshaded");
        if (material.DisableFog) modes.Add("fog_disabled");
        string filter = material.TextureFilter switch
        {
            BaseMaterial3D.TextureFilterEnum.Linear => "filter_linear",
            BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps => "filter_nearest_mipmap",
            BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps => "filter_linear_mipmap",
            _ => "filter_nearest",
        };
        string alpha = material.Transparency switch
        {
            BaseMaterial3D.TransparencyEnum.AlphaScissor => "\tALPHA = albedo.a * texel.a;\n\tALPHA_SCISSOR_THRESHOLD = 0.5;\n",
            BaseMaterial3D.TransparencyEnum.Alpha => "\tALPHA = albedo.a * texel.a;\n",
            _ => "",
        };
        string code = $$"""
            shader_type spatial;
            render_mode {{string.Join(", ", modes)}};
            uniform vec4 albedo : source_color = vec4(1.0);
            uniform sampler2D texture_albedo : source_color, {{filter}}, repeat_enable;
            uniform vec3 uv1_offset = vec3(0.0);
            uniform float distance_fade_min = 0.0;
            uniform float palette_scale = 1.0;
            uniform float palette_grey = 0.0;
            uniform vec3 palette_offset = vec3(0.0);
            uniform vec3 palette_floor = vec3(0.0);

            vec3 palette_apply(vec3 linear_colour) {
            	vec3 c = mix(1.055 * pow(linear_colour, vec3(1.0 / 2.4)) - 0.055, linear_colour * 12.92, lessThan(linear_colour, vec3(0.0031308)));
            	c = max(clamp(c * palette_scale + vec3(dot(c, vec3(2.0, 3.0, 1.0) / 6.0)) * palette_grey + palette_offset, 0.0, 1.0), palette_floor);
            	return mix(pow((c + 0.055) / 1.055, vec3(2.4)), c / 12.92, lessThan(c, vec3(0.04045)));
            }

            void vertex() {
            	UV = UV + uv1_offset.xy;
            // The GS spreads a vertex's colour across the polygon as the display value it is: it is decoded per pixel, after.
            }

            void fragment() {
            {{(material.DistanceFadeMode != BaseMaterial3D.DistanceFadeModeEnum.Disabled ? "\tif (-VERTEX.z < distance_fade_min) { discard; }\n" : "")}}	vec4 texel = texture(texture_albedo, UV);
            	texel.rgb = palette_apply(texel.rgb);
            	vec4 colour = COLOR;
            {{(material.VertexColorIsSrgb ? "\tif (!OUTPUT_IS_SRGB) { colour.rgb = mix(pow((colour.rgb + vec3(0.055)) * (1.0 / (1.0 + 0.055)), vec3(2.4)), colour.rgb * (1.0 / 12.92), lessThan(colour.rgb, vec3(0.04045))); }\n" : "")}}	texel *= colour;
            	ALBEDO = {{(material.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded ? "wol_out(min(wol_encode(albedo.rgb * texel.rgb), vec3(1.0)))" : "albedo.rgb * texel.rgb")}};
            	ROUGHNESS = 1.0;
            {{alpha}}}
            """;
        var shader = new ShaderMaterial { Shader = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions(code) } };
        shader.SetShaderParameter("texture_albedo", material.AlbedoTexture);
        return shader;
    }
}
