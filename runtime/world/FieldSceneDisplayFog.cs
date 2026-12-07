using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<StandardMaterial3D, ShaderMaterial> _displayFogShaders = new();
    private static readonly StringName DisplayFogColourParameter = "fog_colour", DisplayFogLeftParameter = "fog_left", DisplayFogFallParameter = "fog_fall", DisplayFogBoundsParameter = "fog_bounds";

    /// <summary>
    /// A fog mixed as the PS2's GS mixes it: in the values the screen shows, by a share each vertex works out from its
    /// view depth z as a + b/z of the scene left (1 − density), spread across each polygon linearly on the screen, through <paramref name="nearDensity"/> at
    /// <paramref name="near"/> and <paramref name="farDensity"/> at <paramref name="far"/>, and held between the two
    /// densities: the VU clamps the vertex's fog value to them (MAX by the far one, MINI by the near one), so past
    /// <paramref name="far"/> the fog grows no thicker. It covers the scene's unshaded textured surfaces that take fog, each drawn through a shader standing in for
    /// its material, which keeps the material's colour, scroll and near cut and draws it out of the depth fog; lit
    /// surfaces keep the depth fog. Densities of 0 clear it.
    /// </summary>
    public Error SetDisplayFog(Color colour, float near, float far, float nearDensity, float farDensity)
    {
        if (!float.IsFinite(colour.R) || !float.IsFinite(colour.G) || !float.IsFinite(colour.B) || !float.IsFinite(near) || !float.IsFinite(far)
            || !(nearDensity >= 0 && nearDensity <= 1) || !(farDensity >= 0 && farDensity <= 1)) return Error.InvalidParameter;
        bool shown = near > 0 && far > near && (nearDensity > 0 || farDensity > 0);
        float fall = shown ? near * far * (farDensity - nearDensity) / (far - near) : 0f;
        float left = shown ? 1f - nearDensity - fall / near : 1f;
        var bounds = new Vector2(1f - Mathf.Max(nearDensity, farDensity), 1f - Mathf.Min(nearDensity, farDensity));
        foreach (var found in Geometry.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mesh = (MeshInstance3D)found;
            if (mesh.Mesh == null) continue;
            for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
            {
                if (mesh.Mesh.SurfaceGetMaterial(surface) is not StandardMaterial3D material) continue;
                if (material.ShadingMode != BaseMaterial3D.ShadingModeEnum.Unshaded || material.DisableFog || material.AlbedoTexture == null
                    || material.BillboardMode != BaseMaterial3D.BillboardModeEnum.Disabled) continue;
                if (!_displayFogShaders.TryGetValue(material, out var shader))
                {
                    if (!shown) continue;
                    _displayFogShaders[material] = shader = DisplayFogShader(material);
                }
                shader.SetShaderParameter(TransformAlbedoParameter, material.AlbedoColor);
                shader.SetShaderParameter(TransformUv1OffsetParameter, material.Uv1Offset);
                shader.SetShaderParameter(TransformFadeParameter, material.DistanceFadeMinDistance);
                shader.SetShaderParameter(DisplayFogColourParameter, new Vector3(colour.R, colour.G, colour.B));
                shader.SetShaderParameter(DisplayFogLeftParameter, left);
                shader.SetShaderParameter(DisplayFogFallParameter, fall);
                shader.SetShaderParameter(DisplayFogBoundsParameter, bounds);
                if (mesh.GetSurfaceOverrideMaterial(surface) == null || mesh.GetSurfaceOverrideMaterial(surface) == shader) mesh.SetSurfaceOverrideMaterial(surface, shown ? shader : null);
            }
        }
        return Error.Ok;
    }

    private static ShaderMaterial DisplayFogShader(StandardMaterial3D material)
    {
        var modes = new List<string>
        {
            material.BlendMode switch { BaseMaterial3D.BlendModeEnum.Add => "blend_add", BaseMaterial3D.BlendModeEnum.Sub => "blend_sub", _ => "blend_mix" },
            material.CullMode switch { BaseMaterial3D.CullModeEnum.Back => "cull_back", BaseMaterial3D.CullModeEnum.Front => "cull_front", _ => "cull_disabled" },
            material.DepthDrawMode == BaseMaterial3D.DepthDrawModeEnum.Disabled ? "depth_draw_never" : "depth_draw_opaque",
            "unshaded",
            "fog_disabled",
        };
        // A soft edge (FieldScene's soft_edge): solid where the texel reaches the reference, which the depth pass keeps
        // (it keeps an alpha of 1 alone), blended below it.
        if (material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass) modes.Add("depth_prepass_alpha");
        string threshold = material.AlphaScissorThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
            BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass => $"\tALPHA = albedo.a * texel.a >= {threshold} ? 1.0 : albedo.a * texel.a;\n",
            _ => "",
        };
        string code = $$"""
            shader_type spatial;
            render_mode {{string.Join(", ", modes)}};
            uniform vec4 albedo : source_color = vec4(1.0);
            uniform sampler2D texture_albedo : source_color, {{filter}}, repeat_enable;
            uniform vec3 uv1_offset = vec3(0.0);
            uniform float distance_fade_min = 0.0;
            uniform vec3 fog_colour = vec3(1.0);
            uniform float fog_left = 1.0;
            uniform float fog_fall = 0.0;
            // The least and the most of the scene the fog leaves: the shares at its far and near distances.
            uniform vec2 fog_bounds = vec2(0.0, 1.0);
            // The fog's share and the vertex's w, carried so their ratio spreads linearly across the screen, as the GS spreads it
            // (not corrected for perspective).
            varying vec2 scene_left;

            void vertex() {
            	UV = UV + uv1_offset.xy;
            // The GS spreads a vertex's colour across the polygon as the display value it is: it is decoded per pixel, after.
            	// The GS works the fog out at each vertex and spreads it across the polygon.
            	float depth = max(-(MODELVIEW_MATRIX * vec4(VERTEX, 1.0)).z, 0.001);
            	scene_left = vec2(clamp(fog_left + fog_fall / depth, fog_bounds.x, fog_bounds.y) * depth, depth);
            }

            void fragment() {
            {{(material.DistanceFadeMode != BaseMaterial3D.DistanceFadeModeEnum.Disabled ? "\tif (-VERTEX.z < distance_fade_min) { discard; }\n" : "")}}	vec4 colour = COLOR;
            {{(material.VertexColorIsSrgb ? "\tif (!OUTPUT_IS_SRGB) { colour.rgb = mix(pow((colour.rgb + vec3(0.055)) * (1.0 / (1.0 + 0.055)), vec3(2.4)), colour.rgb * (1.0 / 12.92), lessThan(colour.rgb, vec3(0.04045))); }\n" : "")}}	vec4 texel = texture(texture_albedo, UV) * colour;
            	// The GS stops a texel times its colour at the brightest the screen shows, before the fog.
            	vec3 lit = min(albedo.rgb * texel.rgb, vec3(1.0));
            	vec3 shown = mix(1.055 * pow(lit, vec3(1.0 / 2.4)) - 0.055, lit * 12.92, lessThan(lit, vec3(0.0031308)));
            	shown = mix(fog_colour, shown, scene_left.x / scene_left.y);
            	// The display value the fog leaves: the albedo display space writes as it is, a linear buffer decoded (wol_out).
            	ALBEDO = wol_out(shown);
            {{alpha}}}
            """;
        var shader = new ShaderMaterial { Shader = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions(code) } };
        shader.SetShaderParameter("texture_albedo", material.AlbedoTexture);
        return shader;
    }
}
