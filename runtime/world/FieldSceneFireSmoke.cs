using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>A fire and its smoke (see <see cref="FieldScene.SetFireSmoke"/>): the base in scene units, the flames'
/// width and the plume's height, the fire and smoke colours (display values), their strengths and a noise seed.</summary>
public readonly record struct FireSmoke(Vector3 Position, float Width, float Height, Color Fire, Color Smoke, float FireLevel, float SmokeLevel, int Seed);

/// <summary>
/// Shader fire and smoke, not drawn by any console: each effect is three quads under one node, with embers in the smoke. The smoke and the
/// flames stand upright and turn about the vertical to face the camera; the glow lies on the ground. Their look comes
/// from domain-warped noise animated by time, so nothing is precomputed and no texture is read. Where a quad meets the
/// scene it fades over a short depth (the depth texture), so the plume has no hard line on the ground or on a model.
/// </summary>
public partial class FieldScene
{
    private readonly Dictionary<string, Node3D> _fireSmoke = new();
    // Each effect as placed, which the atmosphere lights the scene from.
    private readonly Dictionary<string, FireSmoke> _fireSmokeEffects = new();
    private static Shader? _smokeShader, _flameShader, _glowShader;

    private const string FireSmokeNoise = @"
float wol_fs_hash(vec2 p) { p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
float wol_fs_noise(vec2 p)
{
    vec2 i = floor(p), f = fract(p); vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(wol_fs_hash(i), wol_fs_hash(i + vec2(1.0, 0.0)), u.x), mix(wol_fs_hash(i + vec2(0.0, 1.0)), wol_fs_hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
float wol_fs_fbm(vec2 p) { float v = 0.0, a = 0.5; for (int i = 0; i < 5; i++) { v += a * wol_fs_noise(p); p = p * 2.03 + vec2(17.0, 9.0); a *= 0.5; } return v; }
uniform sampler2D wol_fs_depth : hint_depth_texture, filter_nearest;
// How far in front of the scene behind it a fragment stands, over the span that fades it in.
float wol_fs_soft(vec2 screen, vec3 view, mat4 inverse_projection, float span)
{
    float depth = texture(wol_fs_depth, screen).r;
    vec4 scene = inverse_projection * vec4(screen * 2.0 - 1.0, depth, 1.0);
    return clamp((view.z - scene.z / scene.w) / span, 0.0, 1.0);
}
instance uniform vec2 wol_fs_size;
instance uniform vec4 wol_fs_fire;
instance uniform vec4 wol_fs_smoke;
instance uniform vec2 wol_fs_level;
instance uniform float wol_fs_seed;
// How far above white the hottest flames, the embers and the glow reach (the display's HDR headroom; 1 without HDR).
uniform float wol_fs_hdr = 1.0;
";

    // The quad (x -0.5..0.5, y 0..1) stood upright at the node and turned about the node's vertical to the camera.
    private const string FireSmokeUpright = @"
void vertex()
{
    vec3 centre = (MODELVIEW_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    vec3 up = (MODELVIEW_MATRIX * vec4(0.0, 1.0, 0.0, 0.0)).xyz;
    float scale = length(up); up /= scale;
    vec3 right = cross(up, vec3(0.0, 0.0, 1.0));
    right = length(right) < 0.001 ? vec3(1.0, 0.0, 0.0) : normalize(right);
    VERTEX = centre + right * VERTEX.x * wol_fs_size.x * scale + up * VERTEX.y * wol_fs_size.y * scale;
}
";

    private static Shader SmokeShader() => _smokeShader ??= new Shader { Code = Display.DisplaySpace.WithFunctions(
        "shader_type spatial; render_mode unshaded,blend_mix,depth_draw_never,cull_disabled,skip_vertex_transform,fog_disabled;" + FireSmokeNoise + FireSmokeUpright + @"
void fragment()
{
    vec2 uv = vec2(UV.x, 1.0 - UV.y);
    float t = TIME * 0.28;
    // The column widens and sways as it rises.
    float sway = (wol_fs_fbm(vec2(uv.y * 1.2 - t * 0.6, wol_fs_seed)) - 0.5) * 0.5 * uv.y;
    float width = mix(0.14, 0.48, pow(uv.y, 0.7));
    float x = (uv.x - 0.5 - sway) / width;
    // Puffs at the column's own scale, warped and carried up; they break its edge.
    vec2 q = vec2(x * 0.9 + wol_fs_seed, uv.y * 3.2 - t * 2.0);
    vec2 warp = vec2(wol_fs_fbm(q * 0.8 + vec2(0.0, t)), wol_fs_fbm(q * 0.8 + vec2(4.1, -t)));
    float n = wol_fs_fbm(q * 1.6 + warp * 1.8);
    float puffs = smoothstep(0.38, 0.72, n);
    float body = smoothstep(1.15, 0.35, abs(x) + (n - 0.5) * 0.8);
    float ends = smoothstep(0.0, 0.18, uv.y) * smoothstep(1.0, 0.45, uv.y);
    float density = clamp(body * ends * (0.45 + 0.9 * puffs), 0.0, 1.0) * wol_fs_level.y;
    // The smoke's own grey, shaded by the noise so the puffs have form, lit warm at its foot by the fire.
    float lit = 1.0 - smoothstep(0.0, 0.3, uv.y);
    vec3 colour = wol_fs_smoke.rgb * (0.55 + 0.7 * n) + wol_fs_fire.rgb * lit * 0.6;
    // Embers: a few bright points carried up through the lower smoke, each cell of a rising grid holding one or none.
    vec2 cells = vec2(uv.x * 7.0, uv.y * 12.0 - TIME * 1.6);
    float pick = wol_fs_hash(floor(cells) + wol_fs_seed);
    vec2 spot = fract(cells) - 0.5 - (vec2(pick, fract(pick * 7.3)) - 0.5) * 0.6;
    float ember = smoothstep(0.09, 0.0, length(spot * vec2(1.0, 0.6))) * step(0.86, fract(pick * 13.1)) * (1.0 - smoothstep(0.2, 0.6, uv.y)) * wol_fs_level.x;
    colour = mix(colour, vec3(1.0, 0.75, 0.35) * mix(1.0, wol_fs_hdr, 0.8), ember);
    density = max(density, ember);
    ALBEDO = wol_out(clamp(colour, 0.0, wol_fs_hdr));
    ALPHA = density * 0.92 * wol_fs_soft(SCREEN_UV, VERTEX, INV_PROJECTION_MATRIX, 0.6 * wol_fs_size.x);
}") };

    private static Shader FlameShader() => _flameShader ??= new Shader { Code = Display.DisplaySpace.WithFunctions(
        "shader_type spatial; render_mode unshaded,blend_add,depth_draw_never,cull_disabled,skip_vertex_transform,fog_disabled;" + FireSmokeNoise + FireSmokeUpright + @"
void fragment()
{
    vec2 uv = vec2(UV.x, 1.0 - UV.y);
    float x = (uv.x - 0.5) * 2.0;
    float t = TIME * 2.2;
    // Two scales of noise rising through the flame: the broad one moves its tongues, the fine one tears their edges.
    float n = wol_fs_fbm(vec2(x * 2.2 + wol_fs_seed, uv.y * 3.5 - t)) * 0.65 + wol_fs_fbm(vec2(x * 4.5 - wol_fs_seed, uv.y * 6.0 - t * 1.4)) * 0.35;
    float lick = (wol_fs_fbm(vec2(uv.y * 2.5 - t * 0.7, wol_fs_seed + 3.0)) - 0.5) * 0.6 * uv.y;
    // A tongue tapering to its tip, cooling as it rises.
    float body = 1.0 - abs(x - lick) / (0.85 * (1.0 - uv.y) + 0.05);
    float heat = clamp(body * 1.1 - uv.y * 1.25 + (n - 0.42) * 2.0, 0.0, 1.0) * smoothstep(0.0, 0.08, uv.y);
    heat *= heat;
    vec3 colour = mix(wol_fs_fire.rgb * vec3(0.55, 0.18, 0.05), wol_fs_fire.rgb, smoothstep(0.15, 0.55, heat));
    colour = mix(colour, vec3(1.0, 0.93, 0.7), smoothstep(0.65, 0.98, heat));
    colour *= mix(1.0, wol_fs_hdr, smoothstep(0.5, 1.0, heat));
    ALBEDO = wol_out(clamp(colour, 0.0, wol_fs_hdr));
    ALPHA = heat * 0.9 * wol_fs_level.x * wol_fs_soft(SCREEN_UV, VERTEX, INV_PROJECTION_MATRIX, 0.3 * wol_fs_size.x);
}") };

    // A square on the ground (x and z -0.5..0.5) three flame widths across, brightest at the middle, flickering.
    private static Shader GlowShader() => _glowShader ??= new Shader { Code = Display.DisplaySpace.WithFunctions(
        "shader_type spatial; render_mode unshaded,blend_add,depth_draw_never,cull_disabled,fog_disabled;" + FireSmokeNoise + @"
void vertex() { VERTEX.xz *= wol_fs_size.x * 3.0; }
void fragment()
{
    float r = length(UV - 0.5) * 2.0;
    float flicker = 0.75 + 0.5 * wol_fs_noise(vec2(TIME * 7.0, wol_fs_seed));
    float glow = pow(clamp(1.0 - r, 0.0, 1.0), 2.2) * flicker * wol_fs_level.x;
    ALBEDO = wol_out(clamp(wol_fs_fire.rgb * mix(1.0, wol_fs_hdr, 0.5), 0.0, wol_fs_hdr));
    ALPHA = glow * 0.55;
}") };

    /// <summary>
    /// Places (or replaces) fire and smoke <paramref name="id"/>; null removes it. The flames stand a quarter of the plume's
    /// height and twice its width across; the smoke rises from an eighth of the way up to the full height, three widths across.
    /// </summary>
    public Error SetFireSmoke(string id, FireSmoke? effect)
    {
        if (_fireSmoke.Remove(id, out var previous) && IsInstanceValid(previous)) previous.QueueFree();
        _fireSmokeEffects.Remove(id);
        if (effect is not { } e) { RefreshAtmosphereFires(); return Error.Ok; }
        if (!(float.IsFinite(e.Width) && float.IsFinite(e.Height) && e.Width > 0 && e.Height > 0 && float.IsFinite(e.Position.X) && float.IsFinite(e.Position.Y) && float.IsFinite(e.Position.Z)))
        { RefreshAtmosphereFires(); return Error.InvalidParameter; }
        var node = new Node3D { Name = "FireSmoke_" + id, Position = e.Position };
        float seed = (e.Seed & 0xffff) * 0.0131f;
        var reach = new Aabb(new Vector3(-e.Height, -1, -e.Height), new Vector3(e.Height * 2, e.Height * 2, e.Height * 2));
        MeshInstance3D Part(string name, Mesh mesh, Shader shader, Vector2 size, Vector3 offset, int priority)
        {
            var part = new MeshInstance3D { Name = name, Mesh = mesh, MaterialOverride = new ShaderMaterial { Shader = shader, RenderPriority = priority }, Position = offset, CustomAabb = reach, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            part.SetInstanceShaderParameter("wol_fs_size", size);
            part.SetInstanceShaderParameter("wol_fs_fire", e.Fire);
            part.SetInstanceShaderParameter("wol_fs_smoke", e.Smoke);
            part.SetInstanceShaderParameter("wol_fs_level", new Vector2(Math.Clamp(e.FireLevel, 0, 1), Math.Clamp(e.SmokeLevel, 0, 1)));
            part.SetInstanceShaderParameter("wol_fs_seed", seed);
            node.AddChild(part);
            return part;
        }
        var upright = new QuadMesh { Size = Vector2.One, CenterOffset = new Vector3(0, 0.5f, 0) };
        // The smoke draws first, then the flames over its foot and the glow on the ground.
        Part("Smoke", upright, SmokeShader(), new Vector2(e.Width * 3f, e.Height), new Vector3(0, e.Height * 0.12f, 0), 0);
        Part("Flames", upright, FlameShader(), new Vector2(e.Width * 2f, e.Height * 0.24f), Vector3.Zero, 1);
        Part("Glow", new PlaneMesh { Size = Vector2.One }, GlowShader(), new Vector2(e.Width, 0), new Vector3(0, 0.02f, 0), 1);
        AddChild(node);
        _fireSmoke[id] = node;
        _fireSmokeEffects[id] = e;
        RefreshAtmosphereFires();
        RefreshFireHighlight();
        return Error.Ok;
    }
}
