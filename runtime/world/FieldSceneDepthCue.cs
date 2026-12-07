using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>
/// A multiplicative depth cue for model surfaces that opt in (a model group's "depth_cue": true). Each texel is
/// multiplied by a colour between <see cref="Near"/> and <see cref="Far"/>: p = clamp(<see cref="Bias"/> +
/// <see cref="Scale"/> / depth, 0, 1), depth being the fragment's view-space distance in front of the camera (scene
/// units), and the texel (display values) times lerp(Near, Far, p) as a 15-bit GPU modulates: the 5-bit texel times the
/// colour in 1/128 steps, at most 31, displayed as the 5-bit value * 8. Colours are display-space modulation: 1 keeps the
/// texel, 2 doubles it. The cue replaces the surface's vertex colours (it is the whole colour); its albedo
/// colour (tint, opacity), blend, cull and alpha cut still apply as on its standard material. Unlike depth fog, which mixes a colour in, a black texel stays black; environment fog does
/// not reach a cued surface.
/// </summary>
public readonly record struct ModelDepthCue(Color Near, Color Far, float Bias, float Scale)
{
    public bool IsValid => float.IsFinite(Near.R) && float.IsFinite(Near.G) && float.IsFinite(Near.B) && float.IsFinite(Far.R) && float.IsFinite(Far.G) && float.IsFinite(Far.B)
        && Near.R >= 0 && Near.G >= 0 && Near.B >= 0 && Far.R >= 0 && Far.G >= 0 && Far.B >= 0 && float.IsFinite(Bias) && float.IsFinite(Scale);
}

public partial class FieldScene
{
    private readonly HashSet<StandardMaterial3D> _depthCueMaterials = new();
    private readonly Dictionary<(MeshInstance3D View, int Surface), DepthCueBinding> _depthCueBindings = new();
    private readonly Dictionary<DepthCueVariant, Shader> _depthCueShaders = new();
    private sealed class DepthCueBinding
    {
        public required StandardMaterial3D Source;
        public required ShaderMaterial Cue;
        public required Material? Override;
        public required Mesh Mesh;
        public DepthCueVariant? Variant;
        public DepthCueValues? Applied;
    }

    /// <summary>The render state a cue shader is made for, its enums kept to the values the shader tells apart (a blend mode
    /// only while alpha blended, Mix for any other; Disabled cull and OpaqueOnly depth draw for any other; the cut
    /// AlphaScissor, Alpha or Disabled).</summary>
    private readonly record struct DepthCueVariant(BaseMaterial3D.BlendModeEnum Blend, BaseMaterial3D.CullModeEnum Cull, BaseMaterial3D.DepthDrawModeEnum Depth, bool Linear, BaseMaterial3D.TransparencyEnum Cut);

    /// <summary>The standard material's values and the cue a cue material was last given.</summary>
    private readonly record struct DepthCueValues(Texture2D? Texture, Color Albedo, Vector3 Uv1Offset, Vector3 Uv1Scale, float Scissor, Vector3 Near, Vector3 Far, float Bias, float Scale);
    private static readonly StringName CueTextureParameter = "albedo_texture", CueAlbedoParameter = "albedo", CueUv1OffsetParameter = "uv1_offset", CueUv1ScaleParameter = "uv1_scale",
        CueScissorParameter = "alpha_scissor_threshold", CueNearParameter = "cue_near", CueFarParameter = "cue_far", CueBiasParameter = "cue_bias", CueScaleParameter = "cue_scale";
    /// <summary>The model depth cue in force, or null.</summary>
    public ModelDepthCue? DepthCue { get; private set; }
    /// <summary>Surfaces currently drawn with the depth cue.</summary>
    public int DepthCuedSurfaces => _depthCueBindings.Count;

    /// <summary>Draw every opted-in model surface with <paramref name="cue"/> (null: back to its standard material).</summary>
    public Error SetModelDepthCue(ModelDepthCue? cue)
    {
        if (cue is { IsValid: false }) return Error.InvalidParameter;
        DepthCue = cue;
        if (cue == null) ReleaseDepthCue(null); else PresentDepthCue();
        return Error.Ok;
    }

    /// <summary>Record a loaded material (and its next passes) as opted in.</summary>
    private void MarkDepthCued(StandardMaterial3D material)
    {
        for (StandardMaterial3D? pass = material; pass != null; pass = pass.NextPass as StandardMaterial3D) _depthCueMaterials.Add(pass);
    }

    /// <summary>A model's own material copies take the opt-in of the materials they copy.</summary>
    private void InheritDepthCue(Material?[] sources, StandardMaterial3D[] copies)
    {
        for (int index = 0; index < copies.Length && index < sources.Length; index++)
            if (sources[index] is StandardMaterial3D source && _depthCueMaterials.Contains(source)) _depthCueMaterials.Add(copies[index]);
    }

    /// <summary>Put a model view's surfaces back on their standard materials (all views when null).</summary>
    private void ReleaseDepthCue(MeshInstance3D? view)
    {
        List<(MeshInstance3D, int)>? released = null;
        foreach (var (key, binding) in _depthCueBindings)
        {
            if (view != null && key.View != view) continue;
            if (IsInstanceValid(key.View) && key.View.Mesh == binding.Mesh && key.Surface < key.View.GetSurfaceOverrideMaterialCount() && key.View.GetSurfaceOverrideMaterial(key.Surface) == binding.Cue)
                key.View.SetSurfaceOverrideMaterial(key.Surface, binding.Override);
            (released ??= new()).Add(key);
        }
        if (released != null) foreach (var key in released) _depthCueBindings.Remove(key);
    }

    private static DepthCueVariant VariantOf(StandardMaterial3D material)
    {
        var transparency = material.Transparency;
        bool blended = transparency == BaseMaterial3D.TransparencyEnum.Alpha;
        return new(
            !blended ? BaseMaterial3D.BlendModeEnum.Mix : material.BlendMode is BaseMaterial3D.BlendModeEnum.Add or BaseMaterial3D.BlendModeEnum.Sub or BaseMaterial3D.BlendModeEnum.Mul ? material.BlendMode : BaseMaterial3D.BlendModeEnum.Mix,
            material.CullMode is BaseMaterial3D.CullModeEnum.Back or BaseMaterial3D.CullModeEnum.Front ? material.CullMode : BaseMaterial3D.CullModeEnum.Disabled,
            material.DepthDrawMode is BaseMaterial3D.DepthDrawModeEnum.Disabled or BaseMaterial3D.DepthDrawModeEnum.Always ? material.DepthDrawMode : BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly,
            material.TextureFilter is BaseMaterial3D.TextureFilterEnum.Linear or BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps or BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            transparency is BaseMaterial3D.TransparencyEnum.AlphaScissor or BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass ? transparency : blended ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled);
    }

    private Shader DepthCueShader(DepthCueVariant variant)
    {
        if (_depthCueShaders.TryGetValue(variant, out var shader)) return shader;
        string[] parts =
        [
            variant.Blend switch { BaseMaterial3D.BlendModeEnum.Add => "add", BaseMaterial3D.BlendModeEnum.Sub => "sub", BaseMaterial3D.BlendModeEnum.Mul => "mul", _ => "mix" },
            variant.Cull switch { BaseMaterial3D.CullModeEnum.Back => "back", BaseMaterial3D.CullModeEnum.Front => "front", _ => "disabled" },
            variant.Depth switch { BaseMaterial3D.DepthDrawModeEnum.Disabled => "never", BaseMaterial3D.DepthDrawModeEnum.Always => "always", _ => "opaque" },
            variant.Linear ? "linear" : "nearest",
        ];
        // A soft edge (FieldScene's soft_edge): solid where the texel reaches the reference, which the depth pass keeps (it
        // keeps an alpha of 1 alone), blended below it.
        string scissor = variant.Cut == BaseMaterial3D.TransparencyEnum.AlphaScissor ? "ALPHA_SCISSOR_THRESHOLD=alpha_scissor_threshold;"
            : variant.Cut == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass ? "ALPHA=ALPHA>=alpha_scissor_threshold?1.0:ALPHA;" : "";
        string prepass = variant.Cut == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass ? ",depth_prepass_alpha" : "";
        string alpha = variant.Cut == BaseMaterial3D.TransparencyEnum.Disabled ? "" : "ALPHA=texel.a*albedo.a;";
        string code = $$"""
            shader_type spatial;
            render_mode unshaded,fog_disabled,blend_{{parts[0]}},cull_{{parts[1]}},depth_draw_{{parts[2]}}{{prepass}};
            uniform sampler2D albedo_texture:filter_{{parts[3]}},repeat_disable;
            uniform vec4 albedo:source_color=vec4(1.0);
            uniform vec3 uv1_offset=vec3(0.0);
            uniform vec3 uv1_scale=vec3(1.0);
            uniform float alpha_scissor_threshold=0.5;
            uniform vec3 cue_near=vec3(1.0);
            uniform vec3 cue_far=vec3(1.0);
            uniform float cue_bias=0.0;
            uniform float cue_scale=0.0;
            varying float view_depth;
            void vertex(){UV=UV*uv1_scale.xy+uv1_offset.xy;view_depth=-(MODELVIEW_MATRIX*vec4(VERTEX,1.0)).z;}
            // The texel as stored (display values: the sampler has no colour hint, so neither renderer converts it), modulated as
            // a 15-bit GPU does (5-bit texel times the 8-bit colour over 128, at most 31, shown as the value shifted left 3);
            // decoded to linear only where the output is linear (OUTPUT_IS_SRGB false: Forward+ and Mobile).
            void fragment(){
                vec4 texel=texture(albedo_texture,UV);
                vec3 shown=clamp(texel.rgb,0.0,1.0);
                float p=clamp(cue_bias+cue_scale/max(view_depth,1e-6),0.0,1.0);
                vec3 texel5=floor(shown*31.0+0.5),colour=floor(mix(cue_near,cue_far,p)*128.0+0.5);
                vec3 cued=min(floor(texel5*colour/128.0),31.0)*8.0/255.0;
                vec3 decoded=OUTPUT_IS_SRGB?cued:mix(cued/12.92,pow((cued+0.055)/1.055,vec3(2.4)),step(vec3(0.04045),cued));
                // Display space: the cued value times the albedo colour as stored (display values throughout).
                ALBEDO=OUTPUT_IS_SRGB?wol_shown(decoded*albedo.rgb):wol_display_space?cued*wol_in(albedo.rgb):decoded*albedo.rgb;{{alpha}}{{scissor}}
            }
            """;
        shader = new Shader { Code = WithOrdering(code) }; _depthCueShaders[variant] = shader; return shader;
    }

    /// <summary>Bind every opted-in surface of the scene's model views to the cue and copy the standard material's current
    /// state (texture, albedo colour, UV offset, alpha cut) and the cue into it. Runs every rendered frame while a cue is set.</summary>
    private void PresentDepthCue()
    {
        if (DepthCue is not { } cue) { if (_depthCueBindings.Count != 0) ReleaseDepthCue(null); return; }
        if (_depthCueMaterials.Count == 0) return;
        List<(MeshInstance3D, int)>? gone = null;
        foreach (var key in _depthCueBindings.Keys) if (!IsInstanceValid(key.View)) (gone ??= new()).Add(key);
        if (gone != null) foreach (var key in gone) _depthCueBindings.Remove(key);
        var near = new Vector3(cue.Near.R, cue.Near.G, cue.Near.B); var far = new Vector3(cue.Far.R, cue.Far.G, cue.Far.B);
        foreach (var entry in _modelViews)
        {
            if (!entry.Model || entry.View is not MeshInstance3D view || view.Mesh is not { } mesh || !IsInstanceValid(view)) continue;
            int count = mesh.GetSurfaceCount();
            for (int surface = 0; surface < count; surface++)
            {
                var key = (view, surface);
                if (_depthCueBindings.TryGetValue(key, out var binding) && (binding.Mesh != mesh || view.GetSurfaceOverrideMaterial(surface) != binding.Cue))
                {
                    // The view's mesh or override changed under the cue (a rounded mesh, a prepared appearance): bind again.
                    if (binding.Mesh == mesh && view.GetSurfaceOverrideMaterial(surface) == binding.Cue) view.SetSurfaceOverrideMaterial(surface, binding.Override);
                    _depthCueBindings.Remove(key); binding = null;
                }
                if (binding == null)
                {
                    // An ordered surface (FieldSceneOrderingTable) is cued from the standard material its override was made of.
                    var current = view.GetSurfaceOverrideMaterial(surface); Material? replaced = current;
                    if (OrderedSource(view, surface, current, out var ordered, out var before)) { current = ordered; replaced = before; }
                    var active = current ?? mesh.SurfaceGetMaterial(surface);
                    if (active is not StandardMaterial3D source || !_depthCueMaterials.Contains(source)) continue;
                    binding = new() { Source = source, Override = replaced, Mesh = mesh, Cue = new ShaderMaterial() };
                    // The cue shader carries the ordering code: a view the ordering table does not place says so explicitly.
                    if (!_orderedViews.Contains(view))
                    {
                        if (!_orderedInstances.TryGetValue(view, out var instance)) _orderedInstances[view] = instance = new();
                        if (instance.Rule != 0f) { view.SetInstanceShaderParameter(OrderRuleParameter, 0f); instance.Rule = 0f; }
                    }
                    _depthCueBindings[key] = binding; view.SetSurfaceOverrideMaterial(surface, binding.Cue);
                }
                var standard = binding.Source; var variant = VariantOf(standard);
                // A new shader is given every value again; otherwise only the values that changed since they were last given.
                if (variant != binding.Variant) { binding.Cue.Shader = DepthCueShader(variant); binding.Variant = variant; binding.Cue.RenderPriority = standard.RenderPriority; binding.Applied = null; }
                var material = binding.Cue;
                var values = new DepthCueValues(standard.AlbedoTexture, standard.AlbedoColor, standard.Uv1Offset, standard.Uv1Scale, standard.AlphaScissorThreshold, near, far, cue.Bias, cue.Scale);
                if (binding.Applied is { } given && given == values) continue;
                bool all = binding.Applied == null; var was = binding.Applied.GetValueOrDefault();
                if (all || was.Texture != values.Texture) material.SetShaderParameter(CueTextureParameter, values.Texture == null ? default(Variant) : values.Texture);
                if (all || was.Albedo != values.Albedo) material.SetShaderParameter(CueAlbedoParameter, values.Albedo);
                if (all || was.Uv1Offset != values.Uv1Offset) material.SetShaderParameter(CueUv1OffsetParameter, values.Uv1Offset);
                if (all || was.Uv1Scale != values.Uv1Scale) material.SetShaderParameter(CueUv1ScaleParameter, values.Uv1Scale);
                if (all || was.Scissor != values.Scissor) material.SetShaderParameter(CueScissorParameter, values.Scissor);
                if (all || was.Near != values.Near) material.SetShaderParameter(CueNearParameter, values.Near);
                if (all || was.Far != values.Far) material.SetShaderParameter(CueFarParameter, values.Far);
                if (all || was.Bias != values.Bias) material.SetShaderParameter(CueBiasParameter, values.Bias);
                if (all || was.Scale != values.Scale) material.SetShaderParameter(CueScaleParameter, values.Scale);
                binding.Applied = values;
            }
        }
    }
}
