using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>
/// A per-vertex light computed in the display's (gamma) space, as fixed-function hardware lights a vertex and then modulates
/// the texel by the interpolated colour: for each vertex, with n its light normal (the model's "light_normals", lengths kept:
/// a normal longer than 1 brightens), ir_i = max(0, Directions[i] . n) (stepped down to 1 / <see cref="NormalSteps"/> when
/// set), shade = Back + D sum_i Colours[i] ir_i, D the surface's diffuse share on each channel (a group's "light_diffuse", 1 when
/// it names none) (stepped down to 1 / <see cref="ShadeSteps"/> when set, clamped to 0 ..
/// <see cref="ShadeLimit"/>, and, with <see cref="ColourLimit"/>, to the shade at which it times the vertex colour is 1, as a
/// PS2 lit program stops the light times the vertex colour at 128 before the specular light); the drawn colour is
/// min(1, texel x vertex colour x albedo colour x shade) in display values,
/// interpolated per vertex shade. 1 leaves a texel unchanged. Directions point toward the light in world space; the normal
/// is turned by the instance's rotation (its uniform scale divided out). A skinned surface's light normal follows its
/// skinned normal (the light normal's length kept), since the skeleton bends the normal but not the light normal.
/// </summary>
public sealed record VertexLight(Vector3 Back, Vector3[] Directions, Vector3[] Colours, float NormalSteps = 0, float ShadeSteps = 0, float ShadeLimit = float.MaxValue, bool ColourLimit = false)
{
    public bool IsValid
    {
        get
        {
            if (Directions == null || Colours == null || Directions.Length > 3 || Colours.Length != Directions.Length || !Back.IsFinite()) return false;
            foreach (var direction in Directions) if (!direction.IsFinite()) return false;
            foreach (var colour in Colours) if (!colour.IsFinite()) return false;
            return float.IsFinite(NormalSteps) && NormalSteps >= 0 && float.IsFinite(ShadeSteps) && ShadeSteps >= 0 && !float.IsNaN(ShadeLimit) && ShadeLimit > 0;
        }
    }
}

public partial class FieldScene
{
    private VertexLight? _vertexLight;
    /// <summary>The lights of named light sets (a group's "light_set"); the unnamed set's is <see cref="_vertexLight"/>.</summary>
    private readonly Dictionary<string, VertexLight> _setLights = new();
    private readonly List<(ArrayMesh Mesh, int Surface, StandardMaterial3D Material, string Set)> _lightNormalSurfaces = new();
    private readonly Dictionary<StandardMaterial3D, VertexLitMaterial> _vertexLitMaterials = new();
    /// <summary>The share of the directional lights each lit surface's material takes on each channel (a group's "light_diffuse").</summary>
    private readonly Dictionary<StandardMaterial3D, Vector3> _lightDiffuse = new();
    /// <summary>The specular colour each lit surface's material reflects the directional lights with (a group's "light_specular").</summary>
    private readonly Dictionary<StandardMaterial3D, Vector3> _lightSpecular = new();

    /// <summary>The power each lit surface raises its lights' L·R to for its specular light (a group's "light_specular" fourth value).</summary>
    private readonly Dictionary<StandardMaterial3D, float> _lightSpecularPower = new();

    /// <summary>The lit surfaces whose highlights keep their own strength, apart from their actor's share (a group's "light_specular" fifth value).</summary>
    private readonly HashSet<StandardMaterial3D> _lightSpecularOwn = new();

    /// <summary>Where the picture each lit surface reflects lies in its own picture, and the share of it added (a group's "light_reflection").</summary>
    private readonly Dictionary<StandardMaterial3D, (Vector4 Window, float Strength)> _lightReflection = new();

    /// <summary>A lit surface's shader material, the texture and colour it was last given from its standard material, and how
    /// many times its parameters changed (the ordering override made from it copies them again only when that count moves).</summary>
    /// <summary>The standard material a vertex light's shader material was made from (null for any other material).</summary>
    private StandardMaterial3D? VertexLitSource(Material material)
    {
        foreach (var (source, lit) in _vertexLitMaterials) if (lit.Material == material) return source;
        return null;
    }

    private sealed class VertexLitMaterial
    {
        public required ShaderMaterial Material;
        /// <summary>The standard material it was made from.</summary>
        public required StandardMaterial3D Source;
        public Texture2D? Texture;
        public Color Albedo;
        public bool Synced;
        public int Changes;
    }
    private static readonly Dictionary<string, Shader> VertexLightShaders = new();
    private static readonly StringName VertexLightTexture = "albedo_texture", VertexLightTextured = "textured", VertexLightAlbedo = "albedo_color",
        VertexLightBack = "light_back", VertexLightDirections = "light_directions", VertexLightColours = "light_colours",
        VertexLightNormalSteps = "normal_steps", VertexLightShadeSteps = "shade_steps", VertexLightShadeLimit = "shade_limit", VertexLightColourLimit = "colour_limit", VertexLightSkinned = "skinned",
        VertexLightAlpha = "wol_alpha", VertexLightDiffuse = "light_diffuse", VertexLightSpecular = "light_specular",
        VertexLightSpecularPower = "light_specular_power", VertexLightSpecularOwn = "light_specular_own", VertexLightReflectionWindow = "reflection_window", VertexLightReflectionStrength = "reflection_strength";

    /// <summary>The per-vertex display-space light on, or null.</summary>
    public VertexLight? VertexLight => _vertexLight;
    /// <summary>The light of a named light set, or null.</summary>
    public VertexLight? SetLight(string set) => set == "" ? _vertexLight : _setLights.GetValueOrDefault(set);
    private VertexLight? LightOf(string set) => set == "" ? _vertexLight : _setLights.GetValueOrDefault(set);

    /// <summary>
    /// Light every shaded surface of the scene's models that carries light normals (a group's "light_normals": x, y, z per
    /// vertex) by <paramref name="light"/> (see <see cref="World.VertexLight"/>) instead of the scene's ambient and directional
    /// lights; models loaded later while it is on are lit the same way. Such a surface draws a shader material made from its
    /// standard material (texture, filter, colour, cull, blend, alpha scissor, fog), which follows that material's texture and
    /// colour each presentation tick. Null restores the standard materials. InvalidParameter for an invalid light.
    /// </summary>
    /// <param name="set">A light set: only surfaces whose group names it ("light_set") take this light; "" (the default) is
    /// the surfaces that name none. Each set has its own light, so two kinds of lit model can be lit differently in one scene.</param>
    public Error SetVertexLight(VertexLight? light, string set = "")
    {
        if (light is { IsValid: false } || set == null) return Error.InvalidParameter;
        if (set == "") _vertexLight = light;
        else if (light == null) _setLights.Remove(set); else _setLights[set] = light;
        foreach (var (mesh, surface, material, named) in _lightNormalSurfaces) if (named == set) ApplyVertexLight(mesh, surface, material, light);
        return Error.Ok;
    }

    /// <summary>LoadModels: a shaded surface with light normals is registered (and lit at once while a vertex light is on).</summary>
    private void RegisterLightNormals(ArrayMesh mesh, int surface, StandardMaterial3D material, string set = "")
    {
        if (material.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded || material.BillboardMode != BaseMaterial3D.BillboardModeEnum.Disabled || material.NextPass != null || MaterialAnimations.Exists(animation => animation.Material == material)) return;
        _lightNormalSurfaces.Add((mesh, surface, material, set));
        if (LightOf(set) is { } light) ApplyVertexLight(mesh, surface, material, light);
    }

    /// <summary>The standard material a surface's lit copy (SetVertexLight) was made from; null for any other material.</summary>
    private StandardMaterial3D? VertexLitSource(ShaderMaterial material)
    {
        foreach (var (source, lit) in _vertexLitMaterials) if (lit.Material == material) return source;
        return null;
    }

    private void ApplyVertexLight(ArrayMesh mesh, int surface, StandardMaterial3D material, VertexLight? light)
    {
        if (light == null) { mesh.SurfaceSetMaterial(surface, material); return; }
        if (!_vertexLitMaterials.TryGetValue(material, out var lit))
        {
            lit = new() { Material = new ShaderMaterial { Shader = VertexLightShader(material), RenderPriority = material.RenderPriority }, Source = material };
            _vertexLitMaterials.Add(material, lit);
        }
        var shader = lit.Material;
        var directions = new Vector3[3]; var colours = new Vector3[3];
        for (int index = 0; index < light.Directions.Length; index++) { directions[index] = light.Directions[index]; colours[index] = light.Colours[index]; }
        shader.SetShaderParameter(VertexLightBack, light.Back);
        shader.SetShaderParameter(VertexLightDirections, new Basis(directions[0], directions[1], directions[2]));
        shader.SetShaderParameter(VertexLightColours, new Basis(colours[0], colours[1], colours[2]));
        shader.SetShaderParameter(VertexLightNormalSteps, light.NormalSteps); shader.SetShaderParameter(VertexLightShadeSteps, light.ShadeSteps);
        shader.SetShaderParameter(VertexLightShadeLimit, Math.Min(light.ShadeLimit, 1e30f));
        shader.SetShaderParameter(VertexLightColourLimit, light.ColourLimit);
        shader.SetShaderParameter(VertexLightSkinned, (mesh.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FormatBones) != 0);
        shader.SetShaderParameter(VertexLightDiffuse, _lightDiffuse.GetValueOrDefault(material, Vector3.One));
        shader.SetShaderParameter(VertexLightSpecular, _lightSpecular.GetValueOrDefault(material, Vector3.Zero));
        shader.SetShaderParameter(VertexLightSpecularPower, _lightSpecularPower.GetValueOrDefault(material, 2f));
        shader.SetShaderParameter(VertexLightSpecularOwn, _lightSpecularOwn.Contains(material));
        var reflection = _lightReflection.GetValueOrDefault(material);
        shader.SetShaderParameter(VertexLightReflectionWindow, reflection.Window);
        shader.SetShaderParameter(VertexLightReflectionStrength, reflection.Strength);
        lit.Changes++;
        SyncVertexLitMaterial(material, lit);
        mesh.SurfaceSetMaterial(surface, shader);
    }

    /// <summary>The lit material takes its standard material's texture and colour where they changed since it last took them.</summary>
    private static void SyncVertexLitMaterial(StandardMaterial3D material, VertexLitMaterial lit)
    {
        var texture = material.AlbedoTexture; var albedo = material.AlbedoColor;
        if (lit.Synced && texture == lit.Texture && albedo == lit.Albedo) return;
        var shader = lit.Material;
        if (!lit.Synced || (texture != null) != (lit.Texture != null)) shader.SetShaderParameter(VertexLightTextured, texture != null);
        if (texture != null && (!lit.Synced || texture != lit.Texture)) shader.SetShaderParameter(VertexLightTexture, texture);
        if (!lit.Synced || albedo != lit.Albedo) shader.SetShaderParameter(VertexLightAlbedo, albedo);
        lit.Texture = texture; lit.Albedo = albedo; lit.Synced = true; lit.Changes++;
    }

    /// <summary>AdvancePresentation: the lit materials follow their standard materials' texture and colour.</summary>
    private void SyncVertexLitMaterials()
    {
        if (_vertexLight == null && _setLights.Count == 0) return;
        foreach (var (material, lit) in _vertexLitMaterials) SyncVertexLitMaterial(material, lit);
    }

    /// <summary>
    /// An actor's own light (SetActorVertexLight) in five instance uniforms, so an ordered surface's copy has room for it
    /// (Godot allows 16 per shader): the first direction's w marks it as set, the second's and third's w and the second
    /// colour's w carry the first colour.
    /// </summary>
    private const string OwnLightUniforms = """
        instance uniform vec4 wol_light_direction0 = vec4(0.0);
        instance uniform vec4 wol_light_direction1 = vec4(0.0);
        instance uniform vec4 wol_light_direction2 = vec4(0.0);
        instance uniform vec4 wol_light_colour1 = vec4(0.0);
        instance uniform vec3 wol_light_colour2 = vec3(0.0);
        """;

    private const string OwnLightChoice = """
        bool own = wol_light_direction0.w > 0.0;
                mat3 directions = own ? mat3(wol_light_direction0.xyz, wol_light_direction1.xyz, wol_light_direction2.xyz) : light_directions;
                mat3 colours = own ? mat3(vec3(wol_light_direction1.w, wol_light_direction2.w, wol_light_colour1.w), wol_light_colour1.xyz, wol_light_colour2) : light_colours;
        """;

    /// <param name="fading">For an actor fading by its alpha (SetActorColour): the surface is drawn blended, an opaque one by
    /// that alpha alone (its texels' and vertices' own alpha mean nothing to it), and writes its depth, so the model can hide
    /// its own far side as it fades.</param>
    /// <param name="ownLight">Whether an actor's own light (SetActorVertexLight) can replace the scene's.</param>
    /// <param name="actorSpecular">Whether the actor's share of its highlights (SetActorSpecular) is an instance uniform of
    /// its own; an ordered surface's copy, whose ordering takes the rest of the instance uniforms a shader may hold, reads
    /// it from the ordering's limits instead.</param>
    internal static Shader VertexLightShader(StandardMaterial3D material, bool fading = false, bool ownLight = true, bool actorSpecular = true)
    {
        string cull = material.CullMode switch { BaseMaterial3D.CullModeEnum.Back => "cull_back", BaseMaterial3D.CullModeEnum.Front => "cull_front", _ => "cull_disabled" };
        bool opaque = material.Transparency is not (BaseMaterial3D.TransparencyEnum.Alpha or BaseMaterial3D.TransparencyEnum.AlphaScissor or BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass);
        bool blended = material.Transparency == BaseMaterial3D.TransparencyEnum.Alpha || fading, scissor = !fading && material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor;
        // A soft edge (FieldScene's soft_edge): solid where the texel reaches the reference, which the depth pass keeps
        // (it keeps an alpha of 1 alone), blended below it.
        bool soft = !fading && material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
        string blend = soft ? ", depth_prepass_alpha, blend_mix" : !blended ? "" : material.BlendMode switch { BaseMaterial3D.BlendModeEnum.Add => ", blend_add", BaseMaterial3D.BlendModeEnum.Sub => ", blend_sub", _ => ", blend_mix" };
        string depth = fading ? ", depth_draw_always" : blended && material.DepthDrawMode == BaseMaterial3D.DepthDrawModeEnum.Disabled ? ", depth_draw_never" : "";
        string fog = material.DisableFog ? ", fog_disabled" : "";
        string filter = material.TextureFilter is BaseMaterial3D.TextureFilterEnum.Linear or BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps or BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic ? "filter_linear" : "filter_nearest";
        string key = $"{cull}{blend}{depth}{fog}|{filter}|{scissor}|{soft}|{material.AlphaScissorThreshold}|{fading}|{ownLight}|{actorSpecular}";
        if (VertexLightShaders.TryGetValue(key, out var shader)) return shader;
        string threshold = material.AlphaScissorThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture);
        shader = new Shader
        {
            Code = $$"""
            shader_type spatial;
            render_mode unshaded, {{cull}}{{blend}}{{depth}}{{fog}};
            uniform sampler2D albedo_texture : {{filter}}, repeat_disable;
            uniform bool textured = false;
            uniform vec4 albedo_color = vec4(1.0);
            uniform vec3 light_back = vec3(0.0);
            uniform mat3 light_directions = mat3(0.0);
            uniform mat3 light_colours = mat3(0.0);
            uniform float normal_steps = 0.0;
            uniform float shade_steps = 0.0;
            uniform float shade_limit = 1e30;
            uniform bool colour_limit = false;
            uniform bool skinned = false;
            uniform vec3 light_diffuse = vec3(1.0);
            uniform vec3 light_specular = vec3(0.0);
            uniform float light_specular_power = 2.0;
            uniform bool light_specular_own = false;
            uniform vec4 reflection_window = vec4(0.0);
            uniform float reflection_strength = 0.0;
            instance uniform vec4 wol_light_back = vec4(0.0);
            instance uniform vec3 wol_tint = vec3(1.0);
            {{(actorSpecular ? "instance uniform float wol_specular = 1.0;" : "#define wol_specular wol_order_limits.w")}}
            uniform float wol_alpha = 1.0;
            {{(ownLight ? OwnLightUniforms : "")}}
            varying vec3 shade;
            varying vec3 shine;
            varying vec2 reflection_uv;
            void vertex() {
                mat3 turn = mat3(MODEL_MATRIX);
                vec3 source = skinned && dot(NORMAL, NORMAL) > 0.0 ? normalize(NORMAL) * length(CUSTOM0.xyz) : CUSTOM0.xyz;
                vec3 n = turn * source / max(length(turn[0]), 1e-12);
                // An actor with a light of its own (SetActorVertexLight) is lit by it in place of the scene's.
                {{(ownLight ? OwnLightChoice : "mat3 directions = light_directions; mat3 colours = light_colours;")}}
                vec3 ir = max(n * directions, vec3(0.0));
                if (normal_steps > 0.0) ir = floor(ir * normal_steps) / normal_steps;
                vec3 c = (wol_light_back.w > 0.0 ? wol_light_back.xyz : light_back) + light_diffuse * (colours * ir);
                if (shade_steps > 0.0) c = floor(c * shade_steps) / shade_steps;
                shade = clamp(c, vec3(0.0), vec3(shade_limit));
                // With the colour limit, the light times the vertex colour stops at 1, the texel as it is, before the specular
                // light is added (a PS2 lit program: Xenosaga's VU1 0x1d18-0x1d20, MINI 255, then MINI 128): a light brighter
                // than that brightens nothing but the specular.
                if (colour_limit) shade = min(shade, vec3(1.0) / max(COLOR.rgb, vec3(1e-6)));
                // The specular light: each light's colour by max(0, L·R)^power, R the direction to the eye reflected about the
                // normal, to the material's power, times its specular colour, capped at 1; the texel takes it as it takes the light.
                shine = vec3(0.0);
                if (any(greaterThan(light_specular, vec3(0.0)))) {
                    vec3 eye = normalize(CAMERA_POSITION_WORLD - (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz);
                    vec3 r = 2.0 * n * dot(n, eye) - eye;
                    vec3 s = max(r * directions, vec3(0.0));
                    // max(0, L·R) to the material's power: squared, then squared again as many times as the material
                    // says (Xenosaga's VU1 0x1dd0 loop on 1008.x).
                    shine = min((colours * pow(s, vec3(light_specular_power))) * light_specular * (light_specular_own ? 1.0 : wol_specular), vec3(1.0));
                }
                // The reflection: the direction to the eye reflected about the normal, taken into the frame of the lights
                // as the diffuse and specular light take the normal (its x and y the first two lights' L·R), from -1..1
                // across the reflected picture's window (Xenosaga's VU1 0x1d58: the 973 matrix, then 1004, the unit).
                reflection_uv = vec2(0.0);
                if (reflection_strength > 0.0) {
                    vec3 eye = normalize(CAMERA_POSITION_WORLD - (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz);
                    vec3 nn = normalize(n);
                    vec3 r = (2.0 * nn * dot(nn, eye) - eye) * directions;
                    reflection_uv = (r.xy + 1.0) * 0.5;
                }
                // A console's lit vertex colour is clamped above (255) but not below: a light keyed negative (an effect
                // taking light away) leaves the channel it takes most from below zero, and the frame's packed colour
                // keeps only its low byte, so that channel wraps round (modulo 256) to bright: Lightning Blast's
                // darkening light (-100, -30, -60) turns Shion red, not dark (longplay 948.4 s). The vertex colour
                // counts 128 to the texel's own shade.
                vec3 tinted = c * COLOR.rgb * 128.0;
                vec3 wrapped = mod(trunc(tinted), 256.0) / 128.0 / max(COLOR.rgb, vec3(1e-6));
                shade = mix(shade, wrapped, vec3(lessThanEqual(tinted, vec3(-1.0))));
            }
            void fragment() {
                vec4 texel = textured ? texture(albedo_texture, UV) : vec4(1.0);
                vec4 c = texel * COLOR * albedo_color * vec4(wol_tint, 1.0);
                vec3 g = min(c.rgb * shade + texel.rgb * albedo_color.rgb * wol_tint * shine, vec3(1.0));
                // The pass's strength is FIX = 128 × layout+0x220 × +0x228, the share of its highlights the size fade
                // leaves the actor (nmlModelCalcSpecularClip), so a model drawn small loses its reflection with its highlights.
                if (reflection_strength > 0.0 && textured) {
                    vec2 at = reflection_window.xz + clamp(reflection_uv, vec2(0.0), vec2(1.0)) * reflection_window.yw;
                    g = min(g + texture(albedo_texture, at).rgb * reflection_strength * wol_specular * wol_tint, vec3(1.0));
                }
                // The output space: sRGB itself (Compatibility), display values (display space), else linear.
                ALBEDO = OUTPUT_IS_SRGB ? wol_shown(g) : wol_out(g);
                {{(fading && opaque ? "ALPHA = wol_alpha;" : blended ? "ALPHA = c.a * wol_alpha;" : scissor ? $"ALPHA = c.a; ALPHA_SCISSOR_THRESHOLD = {threshold};" : soft ? $"ALPHA = c.a >= {threshold} ? 1.0 : c.a;" : "")}}
            }
            """
        };
        shader.Code = shader.Code.Insert(shader.Code.IndexOf(';', shader.Code.IndexOf("render_mode", StringComparison.Ordinal)) + 1, "\n" + DisplayFunction);
        shader.Code = Wol.Engine.Display.DisplaySpace.WithFunctions(shader.Code);
        VertexLightShaders.Add(key, shader); return shader;
    }
}
