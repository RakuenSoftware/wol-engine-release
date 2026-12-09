using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>A field's modern atmosphere (see <see cref="FieldScene.SetAtmosphere"/>): the sky's colours overhead, at the
/// horizon and of its smoke, the haze's colour and its span, the fires' light and reach, the shimmer and the sharpening.
/// Colours are display values.</summary>
public readonly record struct Atmosphere(Color SkyHigh, Color SkyLow, Color SkySmoke, Color Haze, float HazeNear, float HazeFar, float HazeLimit,
    float FireLight, float FireReach, float Shimmer, float Sharpen, float SkyHorizon = 0,
    Vector2 SkyCentre = default, float SkyInner = 0, float SkyOuter = 0, float SkyCeiling = 0,
    float Shadows = 0, float BackdropRadius = 0, float BackdropHeight = 0);

/// <summary>
/// A modern look laid over a field, drawn by no console. The sky is a screen quad at the far plane, so it shows only where
/// nothing else is drawn: a gradient from the horizon up, smoke drifting across it and a few stars through the gaps. The
/// rest is one screen quad drawn first after the opaque scene, reading the drawn scene back (the screen and depth
/// textures): it bends what is seen through the hot air over each fire, sharpens the scene, lights each surface from the
/// field's shader fires (<see cref="SetFireSmoke"/>) by its distance from them, flickering, and hazes it with distance.
/// The fires, smoke and anything else drawn after it over the scene are drawn on top, untouched; a panorama is drawn
/// over the sky with soft edges (<see cref="FieldScene.PanoramaSoftEdges"/>). The sky can also be
/// painted over the scene away from a centre (fading in between two reaches) as a dome seen from within: its horizon
/// where the painting starts, its zenith further out, so ground that rises around a scene becomes the sky.
/// </summary>
public partial class FieldScene
{
    /// <summary>The most fires the atmosphere lights the scene from: the first this many placed.</summary>
    public const int AtmosphereFires = 32;

    private MeshInstance3D? _atmosphereSky, _atmospherePass;
    /// <summary>The most a shader fire, its light or the sky's glow rises above white: the display's headroom up to this.</summary>
    public const float FireHighlightLimit = 3;
    private float _fireHighlightGain = 1;
    private static Shader? _atmosphereSkyShader, _atmospherePassShader;

    private const string AtmosphereNoise = @"
float wol_at_hash(vec2 p) { p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
float wol_at_noise(vec2 p)
{
    vec2 i = floor(p), f = fract(p); vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(wol_at_hash(i), wol_at_hash(i + vec2(1.0, 0.0)), u.x), mix(wol_at_hash(i + vec2(0.0, 1.0)), wol_at_hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
// Half a step of an 8-bit display either way, from the pixel, so the sky's dark gradients and smoke show no bands.
vec3 wol_at_dither(vec2 pixel) { return vec3((wol_at_hash(pixel) + wol_at_hash(pixel + vec2(31.0, 17.0)) - 1.0) / 255.0); }
float wol_at_fbm(vec2 p) { float v = 0.0, a = 0.5; for (int i = 0; i < 5; i++) { v += a * wol_at_noise(p); p = p * 2.03 + vec2(17.0, 9.0); a *= 0.5; } return v; }
";

    // What lies in a direction past the scene. Above the horizon, a night sky: a gradient from the glowing horizon up,
    // smoke on a plane overhead drifting and lit from below by the glow, stars where it is thin. Below it, smoke-filled
    // depths over the burning land, lit from beneath by scattered distant fires that flicker. The glow and the distant
    // fires reach above white by the HDR gain.
    private const string AtmosphereSkyColour = @"
uniform vec3 sky_high;
uniform vec3 sky_low;
uniform vec3 sky_smoke;
uniform float wol_at_hdr = 1.0;
uniform float sky_horizon;
vec3 wol_at_sky(vec3 dir)
{
    // Elevation above the sky's horizon, which may lie below the scene's.
    float up = sin(asin(clamp(dir.y, -1.0, 1.0)) - sky_horizon);
    vec2 p = dir.xz / (abs(up) + 0.35);
    float t = TIME * 0.03;
    vec2 warp = vec2(wol_at_fbm(p * 0.7 + vec2(t, 0.0)), wol_at_fbm(p * 0.7 + vec2(3.7, t)));
    float n = wol_at_fbm(p * 1.1 + warp * 1.6 + vec2(t * 2.0, t));
    float glow = 1.0 - smoothstep(0.0, 0.3, abs(up));
    // Above.
    float cover = smoothstep(0.38, 0.78, n);
    vec3 above = mix(sky_high, sky_low * mix(1.0, wol_at_hdr, 0.35), glow * glow);
    above = mix(above, mix(sky_smoke, sky_low, glow) * (0.55 + 0.8 * n), cover * 0.9);
    vec2 cell = floor(p * 60.0);
    float star = step(0.9965, wol_at_hash(cell)) * smoothstep(0.6, 0.0, length(fract(p * 60.0) - 0.5) * 2.0);
    star *= smoothstep(0.12, 0.4, up) * (1.0 - cover) * (0.6 + 0.4 * wol_at_noise(vec2(TIME * 2.0, cell.x)));
    above += vec3(star * 0.8);
    // Below.
    float land = wol_at_fbm(p * 0.8 + warp * 0.6 + vec2(0.0, t * 0.4));
    float burning = smoothstep(0.52, 0.74, land) * (0.7 + 0.6 * wol_at_noise(vec2(TIME * 3.0, land * 40.0)));
    float billow = smoothstep(0.3, 0.8, n);
    vec3 below = sky_smoke * (0.3 + 1.1 * billow) + sky_low * (0.35 * glow + burning * (1.0 - 0.6 * billow) * mix(1.2, wol_at_hdr * 1.2, 0.6));
    return mix(below, above, smoothstep(-0.06, 0.04, up));
}
";

    private const string AtmosphereRing = @"
// The panorama as a ring: centre x, z, radius and height in the world (radius 0: none); its ground level and how many
// times its picture goes around; the picture and its size in pixels.
uniform vec4 ring;
uniform vec2 ring_floor_turns;
uniform sampler2D ring_picture : source_color, filter_linear, repeat_enable;
uniform vec2 ring_size = vec2(1.0);
// What is seen along a ray from the eye where it passes out through the ring, below its top, before limit (the distance
// to what is drawn there): the ring's picture with soft edges over colour, lightly hazed; below the ring's foot its
// lowest row, going into the haze.
vec3 wol_at_ring(vec3 eye, vec3 ray, float limit, vec3 colour, vec4 haze, vec2 haze_span)
{
    vec2 o = eye.xz - ring.xy;
    float a = dot(ray.xz, ray.xz), b = dot(o, ray.xz), c = dot(o, o) - ring.z * ring.z;
    float disc = b * b - a * c;
    if (a <= 0.000001 || disc <= 0.0) return colour;
    float t = (-b + sqrt(disc)) / a;
    if (t <= 0.0 || t >= limit) return colour;
    vec3 hit = eye + ray * t;
    float up = (hit.y - ring_floor_turns.x) / ring.w;
    if (up > 1.0) return colour;
    float around = atan(hit.z - ring.y, hit.x - ring.x) / 6.28318531;
    // Below its foot the land it stands on goes on, its lowest row, into the haze.
    vec4 p = wol_panorama_soft(ring_picture, vec2(around * ring_floor_turns.y, 1.0 - max(up, 0.0)), ring_size);
    p.rgb = mix(p.rgb, wol_decode(haze.rgb), smoothstep(0.0, -0.3, up) * 0.6);
    vec3 shown = wol_encode(p.rgb) * mix(1.0, wol_at_hdr, 0.3);
    float distant = clamp((t - haze_span.x) / max(haze_span.y - haze_span.x, 0.0001), 0.0, 1.0);
    shown = mix(shown, haze.rgb, distant * haze.a * 0.5);
    return mix(colour, shown, p.a);
}
";

    private static Shader AtmosphereSkyShader() => _atmosphereSkyShader ??= new Shader { Code = Display.DisplaySpace.WithFunctions(
        "shader_type spatial; render_mode unshaded,depth_draw_never,cull_disabled,fog_disabled;" + AtmosphereNoise + AtmosphereSkyColour + PanoramaSoftEdges + AtmosphereRing + @"
uniform vec4 haze;
uniform vec2 haze_span;
void vertex() { POSITION = vec4(VERTEX.xy, CLIP_SPACE_FAR, 1.0); }
void fragment()
{
    // The direction this pixel looks in, in the scene.
    vec4 v = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, 0.5, 1.0);
    vec3 dir = normalize((INV_VIEW_MATRIX * vec4(normalize(v.xyz / v.w), 0.0)).xyz);
    vec3 colour = wol_at_sky(dir);
    if (ring.z > 0.0) colour = wol_at_ring(INV_VIEW_MATRIX[3].xyz, dir, 1e30, colour, haze, haze_span);
    ALBEDO = wol_out(clamp(colour, 0.0, wol_at_hdr)) + wol_at_dither(FRAGCOORD.xy);
}") };

    private static Shader AtmospherePassShader() => _atmospherePassShader ??= new Shader { Code = Display.DisplaySpace.WithFunctions(
        "shader_type spatial; render_mode unshaded,blend_mix,depth_test_disabled,depth_draw_never,cull_disabled,fog_disabled;" + AtmosphereNoise + AtmosphereSkyColour + PanoramaSoftEdges + AtmosphereRing + @"
uniform sampler2D wol_at_screen : hint_screen_texture, filter_linear;
uniform sampler2D wol_at_depth : hint_depth_texture, filter_nearest;
uniform vec4 fires[" + AtmosphereFires + @"];
uniform vec4 fire_colours[" + AtmosphereFires + @"];
uniform int fire_count;
uniform vec4 haze;
uniform vec2 haze_span;
uniform float fire_light;
uniform float fire_reach;
uniform float shimmer;
uniform float sharpen;
// The sky painted over the scene away from a centre: x, z, the reach it starts at and the one it covers from.
uniform vec4 sky_over;
// The painted sky's ground level and ceiling in the world's y (equal: no ceiling).
uniform vec2 sky_floor;
// Shadows' darkness (0 none), and what casts them: each caster's x, z, radius and lowest point (y) in the world.
uniform float shadows;
uniform vec4 casters[" + AtmosphereCasters + @"];
uniform int caster_count;
void vertex() { POSITION = vec4(VERTEX.xy, 1.0, 1.0); }

// The screen texture holds what the renderer draws in: display values in display space, linear values otherwise.
vec3 wol_at_shown(vec3 drawn) { return wol_display_space ? drawn : wol_encode(drawn); }
vec2 wol_at_screen_of(mat4 projection, mat4 view, vec3 world, out float w)
{
    vec4 clip = projection * (view * vec4(world, 1.0));
    w = clip.w;
    return clip.xy / max(clip.w, 0.0001) * 0.5 + 0.5;
}
void fragment()
{
    vec2 uv = SCREEN_UV;
    float depth = texture(wol_at_depth, uv).r;
    vec4 v = INV_PROJECTION_MATRIX * vec4(uv * 2.0 - 1.0, depth, 1.0);
    vec3 view = v.xyz / v.w;
    // The far plane is depth 0: nothing drawn there but the sky.
    bool scene = depth > 0.000001;
    vec3 world = (INV_VIEW_MATRIX * vec4(view, 1.0)).xyz;
    // Whether the surface faces up (ground), from how its place changes across the screen: taken here, where every pixel
    // runs the same code, as a derivative must be.
    vec3 facing = normalize(cross(dFdx(world), dFdy(world)));
    float flat_ground = scene ? smoothstep(0.7, 0.95, abs(facing.y)) : 0.0;
    // Heat shimmer: the hot air above each fire, from its base up the flames and a little past, bends what lies behind it.
    vec2 bend = vec2(0.0);
    if (shimmer > 0.0)
    {
        for (int i = 0; i < fire_count; i++)
        {
            vec3 base = fires[i].xyz;
            float width = fires[i].w;
            float wb, wt;
            vec2 sb = wol_at_screen_of(PROJECTION_MATRIX, VIEW_MATRIX, base, wb);
            vec2 st = wol_at_screen_of(PROJECTION_MATRIX, VIEW_MATRIX, base + vec3(0.0, width * 4.0, 0.0), wt);
            if (wb <= 0.0 || wt <= 0.0) continue;
            vec2 axis = st - sb;
            float len2 = max(dot(axis, axis), 0.000001);
            float along = dot(uv - sb, axis) / len2;
            float across = length(uv - sb - axis * along) / (sqrt(len2) * 0.4);
            float weight = smoothstep(1.0, 0.0, across) * smoothstep(0.0, 0.2, along) * smoothstep(1.3, 0.5, along);
            // Only what stands behind the fire is seen through its air.
            float behind = scene ? smoothstep(-width, width, -view.z - wb) : 1.0;
            weight *= behind;
            if (weight <= 0.0) continue;
            vec2 q = (uv - sb) / sqrt(len2) * 6.0 + vec2(float(i) * 3.1, -TIME * 3.0);
            bend += weight * (vec2(wol_at_noise(q), wol_at_noise(q + 7.7)) - 0.5) * sqrt(len2) * 0.06;
        }
        bend *= shimmer;
    }
    vec2 suv = uv + bend;
    // The air bends what lies behind it within one surface, never across an edge between surfaces at different depths: a
    // model's picture pulled past its own edge would be cut off there by what is drawn after this pass (a backdrop layer
    // drawn behind the model by depth), leaving its outline standing. Where the bend stays, what is seen is what lies at
    // the bent place, its depth and position too, so the firelight, haze and sky follow the bent picture.
    if (bend != vec2(0.0))
    {
        float bent_depth = texture(wol_at_depth, suv).r;
        vec4 bv = INV_PROJECTION_MATRIX * vec4(suv * 2.0 - 1.0, bent_depth, 1.0);
        vec3 bent_view = bv.xyz / bv.w;
        bool bent_scene = bent_depth > 0.000001;
        if (bent_scene != scene || (scene && abs(length(bent_view) - length(view)) > 0.03 * length(view) + 0.05))
            suv = uv;
        else if (scene)
        {
            depth = bent_depth; view = bent_view;
            world = (INV_VIEW_MATRIX * vec4(view, 1.0)).xyz;
        }
    }
    vec3 colour = wol_at_shown(texture(wol_at_screen, suv).rgb);
    if (!scene) colour = wol_at_sky(normalize((INV_VIEW_MATRIX * vec4(normalize(view), 0.0)).xyz));
    if (scene)
    {
        if (sharpen > 0.0)
        {
            vec2 px = 1.0 / VIEWPORT_SIZE;
            vec3 around = wol_at_shown(texture(wol_at_screen, suv + vec2(px.x, 0.0)).rgb) + wol_at_shown(texture(wol_at_screen, suv - vec2(px.x, 0.0)).rgb)
                + wol_at_shown(texture(wol_at_screen, suv + vec2(0.0, px.y)).rgb) + wol_at_shown(texture(wol_at_screen, suv - vec2(0.0, px.y)).rgb);
            colour = clamp(colour + sharpen * (colour - around * 0.25) * 1.5, 0.0, 1.0);
        }
        // Firelight: each fire lights a surface by its distance from the heart of the flames, flickering; its pull across
        // the ground (from the fires toward here, by how much each lights it) leans the shadows away from them.
        vec3 light = vec3(0.0);
        vec2 lean = vec2(0.0);
        for (int i = 0; i < fire_count; i++)
        {
            vec3 heart = fires[i].xyz + vec3(0.0, fires[i].w * 0.6, 0.0);
            float d = distance(world, heart) / max(fires[i].w * fire_reach, 0.0001);
            float f = clamp(1.0 - d * d, 0.0, 1.0);
            float flicker = 0.7 + 0.6 * wol_at_noise(vec2(TIME * 6.0 + float(i) * 3.1, float(i) * 1.7));
            light += fire_colours[i].rgb * fire_colours[i].a * f * f * flicker;
            vec2 away = world.xz - fires[i].xz;
            lean += away / max(length(away), 0.0001) * f * f;
        }
        // Shadows on the ground (what faces up): under each caster a soft patch as wide as it is, fainter and wider the
        // higher it stands, carried away from the fires by half its height.
        float shade = 0.0;
        if (shadows > 0.0 && caster_count > 0)
        {
            if (flat_ground > 0.0)
            {
                vec2 pull = length(lean) > 0.0001 ? normalize(lean) * min(length(lean) * 4.0, 1.0) : vec2(0.0);
                float keep = 1.0;
                for (int c = 0; c < caster_count; c++)
                {
                    vec4 k = casters[c];
                    float above = max(k.w - world.y, 0.0);
                    float r = k.z * (1.0 + above * 0.08) + 0.15;
                    float d = distance(world.xz, k.xy + pull * above * 0.5) / r;
                    float s = (1.0 - smoothstep(0.35, 1.0, d)) * exp(-above / (k.z * 4.0 + 1.0));
                    keep *= 1.0 - s * 0.9;
                }
                shade = (1.0 - keep) * flat_ground;
            }
            // The fires light less where the shadow lies.
            light *= 1.0 - shade;
        }
        colour *= 1.0 - shadows * 0.85 * shade;
        // Many fires together light no more than a little past one; with HDR headroom the brightest lit texels rise
        // above white.
        light = min(light, vec3(1.25)) * fire_light;
        colour = colour * (1.0 + light * mix(1.0, wol_at_hdr, 0.5)) + light * 0.03;
        // Haze, thickening with distance.
        float distant = clamp((length(view) - haze_span.x) / max(haze_span.y - haze_span.x, 0.0001), 0.0, 1.0);
        colour = mix(colour, haze.rgb, distant * haze.a);
        // Night: the backdrop's unlit reaches open onto the sky, past a fifth of the haze's near distance (a shadow at
        // the camera's feet stays a shadow).
        float dark = 1.0 - smoothstep(0.02, 0.14, max(colour.r, max(colour.g, colour.b)));
        vec3 dir = normalize((INV_VIEW_MATRIX * vec4(normalize(view), 0.0)).xyz);
        colour = mix(colour, wol_at_sky(dir), dark * smoothstep(0.2 * haze_span.x, haze_span.x, length(view)));
        // Painted distance: the scene away from the centre becomes the land past it, seen low toward the horizon around
        // the centre (smoke over the burning land, lit from beneath), climbing to the horizon's glow over three times the
        // fade further out, where the backdrop beyond takes over.
        if (sky_over.w > sky_over.z)
        {
            vec2 off = world.xz - sky_over.xy;
            float reach = length(off);
            float rise = clamp((reach - sky_over.z) / (3.0 * (sky_over.w - sky_over.z)), 0.0, 1.0);
            vec2 round_dir = reach > 0.0001 ? off / reach : vec2(1.0, 0.0);
            float lifted = sky_horizon - 0.3 * (1.0 - rise);
            vec3 painted = vec3(round_dir.x * cos(lifted), sin(lifted), round_dir.y * cos(lifted));
            float painting = smoothstep(sky_over.z, sky_over.w, reach);
            // Only the ground is painted: what stands off it is drawn as itself.
            if (sky_floor.y != sky_floor.x)
                painting *= 1.0 - smoothstep(0.5, 1.0, abs(world.y - sky_floor.x) / abs(sky_floor.y - sky_floor.x));
            colour = mix(colour, wol_at_sky(normalize(painted)), painting);
        }
    }
    // The panorama as a ring around the scene, seen before what is drawn past it.
    if (ring.z > 0.0)
    {
        // The direction through this pixel (from a point between the planes: the far plane's depth gives none).
        vec4 through = INV_PROJECTION_MATRIX * vec4(suv * 2.0 - 1.0, 0.5, 1.0);
        vec3 ray = normalize((INV_VIEW_MATRIX * vec4(normalize(through.xyz / through.w), 0.0)).xyz);
        colour = wol_at_ring(INV_VIEW_MATRIX[3].xyz, ray, scene ? length(view) : 1e30, colour, haze, haze_span);
    }
    ALBEDO = wol_out(clamp(colour, 0.0, wol_at_hdr)) + wol_at_dither(FRAGCOORD.xy);
}") };

    /// <summary>The most actors casting the atmosphere's shadows at once.</summary>
    public const int AtmosphereCasters = 128;
    private readonly List<string> _shadowCasters = new();

    /// <summary>Names the actors that cast the atmosphere's shadows (see <see cref="Wol.Engine.World.IPortableFieldPresentation.SetShadowCasters"/>).</summary>
    public void SetShadowCasters(IReadOnlyList<string> actorIds)
    {
        _shadowCasters.Clear();
        _shadowCasters.AddRange(actorIds);
    }

    /// <summary>Each frame: each shown caster's place, radius and lowest point, from its model's bounds as drawn.</summary>
    private void PresentShadowCasters()
    {
        if (_atmospherePass?.MaterialOverride is not ShaderMaterial pass) return;
        var casters = new Vector4[AtmosphereCasters];
        int count = 0;
        foreach (string id in _shadowCasters)
        {
            if (count == AtmosphereCasters) break;
            if (!Actors.TryGetValue(id, out var actor) || !actor.IsVisibleInTree()) continue;
            foreach (var child in actor.GetChildren())
            {
                if (child is not MeshInstance3D { Mesh: { } mesh } instance || !instance.Visible || count == AtmosphereCasters) continue;
                var box = instance.GlobalTransform * mesh.GetAabb();
                if (box.Size.X <= 0 && box.Size.Z <= 0) continue;
                var centre = box.GetCenter();
                casters[count++] = new Vector4(centre.X, centre.Z, Math.Max(box.Size.X, box.Size.Z) * 0.5f, box.Position.Y);
            }
        }
        pass.SetShaderParameter("casters", casters);
        pass.SetShaderParameter("caster_count", count);
    }

    /// <summary>Draws the field's panoramas with soft edges (<see cref="PanoramaSoftEdges"/>) over the atmosphere's sky,
    /// or as the console drew them.</summary>
    private void SetPanoramaSoftEdges(bool soft)
    {
        foreach (var layer in BackgroundLayers)
            if (layer.Mode == BackgroundMode.Panorama) layer.Material.SetShaderParameter("soft_edges", soft);
    }

    /// <summary>
    /// Lays (or replaces) the field's modern atmosphere; null removes it. The sky shows only where nothing else is drawn;
    /// the firelight comes from the fires placed with <see cref="SetFireSmoke"/> (the first <see cref="AtmosphereFires"/>),
    /// following them as they are placed and removed. Levels are 0 to 1 except the firelight's, which may exceed 1, and the
    /// haze's far distance must pass its near one.
    /// </summary>
    public Error SetAtmosphere(Atmosphere? atmosphere)
    {
        if (_atmosphereSky != null && IsInstanceValid(_atmosphereSky)) _atmosphereSky.QueueFree();
        if (_atmospherePass != null && IsInstanceValid(_atmospherePass)) _atmospherePass.QueueFree();
        _atmosphereSky = _atmospherePass = null;
        SetPanoramaSoftEdges(false);
        foreach (var layer in BackgroundLayers)
            if (layer.Mode == BackgroundMode.Panorama) layer.Material.SetShaderParameter("ring_drawn", false);
        _backdropShown = null; _backdropAny = false;
        if (atmosphere is not { } a) return Error.Ok;
        static bool Level(float value) => float.IsFinite(value) && value >= 0 && value <= 1;
        if (!(Level(a.HazeLimit) && Level(a.Shimmer) && Level(a.Sharpen) && float.IsFinite(a.SkyHorizon) && a.SkyHorizon > -90 && a.SkyHorizon < 90
            && a.SkyCentre.IsFinite() && float.IsFinite(a.SkyInner) && float.IsFinite(a.SkyOuter) && a.SkyInner >= 0 && a.SkyOuter >= 0 && float.IsFinite(a.SkyCeiling) && a.SkyCeiling >= 0
            && Level(a.Shadows) && float.IsFinite(a.BackdropRadius) && a.BackdropRadius >= 0 && float.IsFinite(a.BackdropHeight) && a.BackdropHeight >= 0
            && float.IsFinite(a.FireLight) && a.FireLight >= 0
            && float.IsFinite(a.FireReach) && a.FireReach > 0 && float.IsFinite(a.HazeNear) && float.IsFinite(a.HazeFar) && a.HazeFar > a.HazeNear))
            return Error.InvalidParameter;
        var everywhere = new Aabb(new Vector3(-100000, -100000, -100000), new Vector3(200000, 200000, 200000));
        static Vector3 Rgb(Color c) => new(c.R, c.G, c.B);
        var sky = new ShaderMaterial { Shader = AtmosphereSkyShader(), RenderPriority = -128 };
        sky.SetShaderParameter("sky_high", Rgb(a.SkyHigh));
        sky.SetShaderParameter("sky_low", Rgb(a.SkyLow));
        sky.SetShaderParameter("sky_smoke", Rgb(a.SkySmoke));
        sky.SetShaderParameter("sky_horizon", Mathf.DegToRad(a.SkyHorizon));
        sky.SetShaderParameter("haze", new Vector4(a.Haze.R, a.Haze.G, a.Haze.B, a.HazeLimit));
        sky.SetShaderParameter("haze_span", new Vector2(a.HazeNear, a.HazeFar));
        _atmosphereSky = new MeshInstance3D { Name = "AtmosphereSky", Mesh = new QuadMesh { Size = new(2, 2) }, MaterialOverride = sky, CustomAabb = everywhere, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        // Drawn first among the scene's see-through surfaces, so it reads back only the opaque scene and every fire,
        // smoke or sprite drawn after it stays on top.
        var pass = new ShaderMaterial { Shader = AtmospherePassShader(), RenderPriority = -128 };
        pass.SetShaderParameter("sky_high", Rgb(a.SkyHigh));
        pass.SetShaderParameter("sky_low", Rgb(a.SkyLow));
        pass.SetShaderParameter("sky_smoke", Rgb(a.SkySmoke));
        pass.SetShaderParameter("sky_horizon", Mathf.DegToRad(a.SkyHorizon));
        pass.SetShaderParameter("haze", new Vector4(a.Haze.R, a.Haze.G, a.Haze.B, a.HazeLimit));
        pass.SetShaderParameter("haze_span", new Vector2(a.HazeNear, a.HazeFar));
        pass.SetShaderParameter("fire_light", a.FireLight);
        pass.SetShaderParameter("fire_reach", a.FireReach);
        pass.SetShaderParameter("shimmer", a.Shimmer);
        pass.SetShaderParameter("sharpen", a.Sharpen);
        pass.SetShaderParameter("shadows", a.Shadows);
        _backdrop = a.BackdropRadius > 0 && a.BackdropHeight > 0 ? new Vector2(a.BackdropRadius, a.BackdropHeight) : Vector2.Zero;
        _backdropShown = null;
        _skyOver = new Vector4(a.SkyCentre.X, a.SkyCentre.Y, a.SkyInner, a.SkyOuter);
        _skyCeiling = a.SkyCeiling;
        _atmospherePass = new MeshInstance3D { Name = "AtmospherePass", Mesh = new QuadMesh { Size = new(2, 2) }, MaterialOverride = pass, CustomAabb = everywhere, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        SetPanoramaSoftEdges(true);
        AddChild(_atmosphereSky);
        AddChild(_atmospherePass);
        RefreshAtmosphereFires();
        RefreshFireHighlight();
        return Error.Ok;
    }

    /// <summary>Follows the display's headroom above white (<paramref name="headroom"/>, 1 without HDR) with the shader
    /// fires, their light and the sky's glow, up to <see cref="FireHighlightLimit"/>.</summary>
    private void PresentFireHighlight(float headroom)
    {
        float gain = Math.Clamp(headroom, 1, FireHighlightLimit);
        if (Mathf.IsEqualApprox(gain, _fireHighlightGain)) return;
        _fireHighlightGain = gain;
        RefreshFireHighlight();
    }

    private void RefreshFireHighlight()
    {
        foreach (var node in _fireSmoke.Values)
            foreach (var child in node.GetChildren())
                if (child is MeshInstance3D { MaterialOverride: ShaderMaterial material }) material.SetShaderParameter("wol_fs_hdr", _fireHighlightGain);
        (_atmosphereSky?.MaterialOverride as ShaderMaterial)?.SetShaderParameter("wol_at_hdr", _fireHighlightGain);
        (_atmospherePass?.MaterialOverride as ShaderMaterial)?.SetShaderParameter("wol_at_hdr", _fireHighlightGain);
    }

    // The fires the pass lights the scene from: each one's base in the scene (xyz) and flame width (w), and its colour (rgb)
    // and fire level (a).
    private void RefreshAtmosphereFires()
    {
        if (_atmospherePass?.MaterialOverride is not ShaderMaterial pass) return;
        var fires = new Vector4[AtmosphereFires];
        var colours = new Vector4[AtmosphereFires];
        int count = 0;
        var toScene = IsInsideTree() ? GlobalTransform : Transform3D.Identity;
        foreach (var e in _fireSmokeEffects.Values)
        {
            if (count == AtmosphereFires) break;
            var p = toScene * e.Position;
            fires[count] = new Vector4(p.X, p.Y, p.Z, e.Width);
            colours[count] = new Vector4(e.Fire.R, e.Fire.G, e.Fire.B, Math.Clamp(e.FireLevel, 0, 1));
            count++;
        }
        pass.SetShaderParameter("fires", fires);
        pass.SetShaderParameter("fire_colours", colours);
        pass.SetShaderParameter("fire_count", count);
        // The painted sky's centre and reaches, from the scene's x and z into the world the pass reads, as the fires are.
        var centre = toScene * new Vector3(_skyOver.X, 0, _skyOver.Y);
        float scale = toScene.Basis.Scale.X;
        pass.SetShaderParameter("sky_over", new Vector4(centre.X, centre.Z, _skyOver.Z * scale, _skyOver.W * scale));
        var ceiling = toScene * new Vector3(_skyOver.X, _skyCeiling, _skyOver.Y);
        pass.SetShaderParameter("sky_floor", new Vector2(centre.Y, ceiling.Y));
    }
    private float _skyCeiling;
    // The panorama ring's radius and height in the scene (zero: none), and the panorama it last showed (null: none yet).
    private Vector2 _backdrop;
    private BackgroundLayer? _backdropShown;
    private bool _backdropAny;

    /// <summary>Each frame: the panorama ring shows the field's panorama while it shows (its band on the screen then
    /// draws nothing), and nothing while it hides.</summary>
    private void PresentBackdropRing()
    {
        if (_atmospherePass?.MaterialOverride is not ShaderMaterial pass) return;
        BackgroundLayer? shown = null;
        if (_backdrop != Vector2.Zero)
            foreach (var layer in BackgroundLayers)
                if (layer.Mode == BackgroundMode.Panorama && layer.View is { Visible: true }) { shown = layer; break; }
        if (shown == _backdropShown && _backdropAny) return;
        _backdropShown = shown; _backdropAny = true;
        foreach (var layer in BackgroundLayers)
            if (layer.Mode == BackgroundMode.Panorama) layer.Material.SetShaderParameter("ring_drawn", _backdrop != Vector2.Zero);
        foreach (var material in new[] { pass, _atmosphereSky?.MaterialOverride as ShaderMaterial })
        {
            if (material == null) continue;
            if (shown == null) { material.SetShaderParameter("ring", Vector4.Zero); continue; }
            var toScene = IsInsideTree() ? GlobalTransform : Transform3D.Identity;
            var centre = toScene * new Vector3(_skyOver.X, 0, _skyOver.Y);
            float scale = toScene.Basis.Scale.X;
            material.SetShaderParameter("ring", new Vector4(centre.X, centre.Z, _backdrop.X * scale, _backdrop.Y * scale));
            material.SetShaderParameter("ring_floor_turns", new Vector2(centre.Y, Math.Abs(shown.BaseTurns) > 0 ? Math.Abs(shown.BaseTurns) : 1));
            material.SetShaderParameter("ring_picture", shown.Material.GetShaderParameter("panorama"));
            material.SetShaderParameter("ring_size", new Vector2(shown.Width, shown.PixelHeight));
        }
    }

    // The painted sky's centre (scene x, z) and the reaches it starts at and covers from, as SetAtmosphere was given them.
    private Vector4 _skyOver;
}
