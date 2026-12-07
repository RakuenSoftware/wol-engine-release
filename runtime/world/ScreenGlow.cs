using Godot;

namespace Wol.Engine.World;

/// <summary>
/// A soft glow on what stands near the eye: everything nearer than <see cref="Depth"/> (field units) is laid back over
/// the picture three times, as a copy at three quarters bright, then mixed half and half with itself moved by
/// <see cref="Shift"/> reference pixels, then a quarter of itself moved by the same amount down added on, so near things
/// bloom and spill past their edges while the far picture stays sharp. A quad over the whole view, drawn after the
/// field's other see-through things.
/// </summary>
public partial class ScreenGlow : MeshInstance3D
{
    private const string Code = @"
shader_type spatial;
render_mode unshaded, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, blend_mix;
uniform sampler2D screen : hint_screen_texture, filter_nearest;
uniform sampler2D depth_texture : hint_depth_texture, filter_nearest;
uniform float depth_limit = 0.0;
uniform vec2 shift = vec2(2.0, 0.0);
uniform vec2 frame = vec2(320.0, 224.0);
void vertex() {
    POSITION = vec4(VERTEX.xy, 0.0, 1.0);
}
bool near(vec2 uv, mat4 inverse_projection) {
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) return false;
    vec4 view = inverse_projection * vec4(uv * 2.0 - 1.0, texture(depth_texture, uv).r, 1.0);
    return -view.z / view.w < depth_limit;
}
void fragment() {
    vec2 step_across = shift / frame, step_down = vec2(shift.y, shift.x) / frame;
    bool here = near(SCREEN_UV, INV_PROJECTION_MATRIX);
    bool across = near(SCREEN_UV - step_across, INV_PROJECTION_MATRIX);
    bool down = near(SCREEN_UV - step_down, INV_PROJECTION_MATRIX);
    if (!here && !across && !down) discard;
    vec3 colour = texture(screen, SCREEN_UV).rgb;
    if (here) colour *= 0.75;
    if (across) colour = (colour + texture(screen, SCREEN_UV - step_across).rgb) * 0.5;
    if (down) colour += texture(screen, SCREEN_UV - step_down).rgb * 0.25;
    ALBEDO = clamp(colour, 0.0, 1.0);
}";

    private ShaderMaterial _material = null!;

    /// <summary>How far from the eye (field units) near things reach; 0 turns the glow off.</summary>
    public float Depth { get => _depth; set { _depth = Mathf.Max(0, value); Visible = _depth > 0; _material?.SetShaderParameter("depth_limit", _depth); } }
    private float _depth;

    /// <summary>How far the moved copies are moved, in reference pixels.</summary>
    public Vector2 Shift = new(2, 0);

    public override void _Ready()
    {
        Mesh = new QuadMesh { Size = new Vector2(2, 2) };
        CastShadow = ShadowCastingSetting.Off;
        ExtraCullMargin = 16384;
        IgnoreOcclusionCulling = true;
        _material = new ShaderMaterial { Shader = new Shader { Code = Code }, RenderPriority = (int)Material.RenderPriorityMax - 1 };
        _material.SetShaderParameter("shift", Shift);
        MaterialOverride = _material;
        Depth = _depth;
    }
}
