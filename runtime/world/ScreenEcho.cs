using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>How the screen echo's picture is laid over the frame: half and half, added, subtracted, or a quarter added.</summary>

/// <summary>
/// The screen echo: the frame drawn again over itself, turned and scaled about the screen's centre, offset, tinted and
/// blended (a zoom blur, an after-image, a swirl). Reading the previous frame, echo and all, its echoes build into a
/// trail; reading this frame, it is a soft, solid double. It lies only over what is farther from the eye than its depth
/// (0 over everything), so nearer things stay sharp, and reading this frame it leaves out what is nearer than that too.
/// Turn, scale, tint and offset ease on the field's presentation clock. It is a quad over the whole view, drawn after
/// the field's other see-through things and onto them. It reads the picture saturated at white, as the console's
/// framebuffer holds it, so an HDR frame's echo stays bounded.
/// </summary>
public partial class ScreenEcho : MeshInstance3D
{
    private const string Code = @"
shader_type spatial;
render_mode unshaded, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, BLEND;
uniform sampler2D screen : hint_screen_texture, filter_nearest;
uniform sampler2D depth_texture : hint_depth_texture, filter_nearest;
uniform sampler2D previous : filter_nearest;
uniform bool trail = false;
uniform vec2 scale = vec2(1.0);
uniform vec2 offset = vec2(0.0);
uniform vec3 tint = vec3(1.0);
uniform float turn = 0.0;
uniform float depth_limit = 0.0;
uniform vec2 frame = vec2(320.0, 224.0);
uniform float weight = 1.0;
uniform float coverage = 1.0;
void vertex() {
    POSITION = vec4(VERTEX.xy, 0.0, 1.0);
}
float distance_at(vec2 uv, mat4 inverse_projection) {
    vec4 view = inverse_projection * vec4(uv * 2.0 - 1.0, texture(depth_texture, uv).r, 1.0);
    return -view.z / view.w;
}
void fragment() {
    if (depth_limit > 0.0 && distance_at(SCREEN_UV, INV_PROJECTION_MATRIX) < depth_limit) discard;
    vec2 point = (SCREEN_UV - 0.5 - offset) * frame;
    point = mat2(vec2(cos(turn), -sin(turn)), vec2(sin(turn), cos(turn))) * point;
    vec2 source = point / frame / scale + 0.5;
    if (any(lessThan(source, vec2(0.0))) || any(greaterThan(source, vec2(1.0)))) discard;
    if (!trail && depth_limit > 0.0 && distance_at(source, INV_PROJECTION_MATRIX) < depth_limit) discard;
    // The picture is read as a framebuffer holds it, saturated at white: what an HDR frame (bloom, brightened effects)
    // holds above white is not echoed, and fed back frame after frame it cannot build without bound.
    ALBEDO = clamp(trail ? texture(previous, source).rgb : texture(screen, source).rgb, 0.0, 1.0) * tint * weight;
    ALPHA = coverage;
}";

    /// <summary>One eased value of the echo.</summary>
    private struct Channel
    {
        public Vector3 Value, Start, End;
        public int Tick, Ticks;
        public CameraEase Ease;

        public void Set(Vector3 value, CameraEase ease, int ticks)
        {
            if (ticks <= 0) { Value = value; Tick = Ticks = 0; return; }
            Start = Value; End = value; Ease = ease; Tick = 0; Ticks = ticks;
        }

        public void Step()
        {
            if (Tick >= Ticks) return;
            Tick++;
            Value = Start.Lerp(End, Ease.Apply(Tick / (float)Ticks));
        }
    }

    private Channel _scale = new() { Value = Vector3.One }, _tint = new() { Value = Vector3.One }, _offset, _turn;
    private float _depth;
    private ShaderMaterial _material = null!;
    private static readonly Dictionary<ScreenEchoBlend, Shader> Shaders = new();
    private ScreenEchoBlend _blend;
    private int _stopping = -1;
    private bool _reads = true;
    private Texture2Drd? _previous;
    private Rid _previousRd;
    private static readonly StringName TrailParameter = "trail", PreviousParameter = "previous", ScaleParameter = "scale", TintParameter = "tint", OffsetParameter = "offset", TurnParameter = "turn", DepthParameter = "depth_limit";
    // What the material was last given (null: not since its shader was set), so a tick or frame sends only what changed.
    private bool? _sentTrail;
    private Vector2? _sentScale, _sentOffset;
    private Vector3? _sentTint;
    private float? _sentTurn, _sentDepth;

    public override void _Ready()
    {
        Mesh = new QuadMesh { Size = new Vector2(2, 2) };
        CastShadow = ShadowCastingSetting.Off;
        // The quad covers the view wherever it stands; it is never left out as off screen.
        ExtraCullMargin = 16384;
        IgnoreOcclusionCulling = true;
        _material = new ShaderMaterial { Shader = Shaded(ScreenEchoBlend.Half), RenderPriority = (int)Material.RenderPriorityMax };
        _sentTrail = null; _sentScale = _sentOffset = null; _sentTint = null; _sentTurn = _sentDepth = null;
        MaterialOverride = _material;
        Visible = false;
        RenderingServer.FramePostDraw += Keep;
        Blend(_blend);
    }

    /// <summary>The echo's shader for a blend: half and half mixed in at half cover, the others added or subtracted.</summary>
    private static Shader Shaded(ScreenEchoBlend blend)
    {
        if (!Shaders.TryGetValue(blend, out var shader))
            Shaders[blend] = shader = new Shader { Code = Code.Replace("BLEND", blend switch { ScreenEchoBlend.Add or ScreenEchoBlend.QuarterAdd => "blend_add", ScreenEchoBlend.Subtract => "blend_sub", _ => "blend_mix" }) };
        return shader;
    }

    public override void _ExitTree()
    {
        RenderingServer.FramePostDraw -= Keep;
        _material.SetShaderParameter(TrailParameter, false); _sentTrail = false;
        _material.SetShaderParameter(PreviousParameter, default);
        _previous = null;
        if (_previousRd.IsValid) RenderingServer.GetRenderingDevice().FreeRid(_previousRd);
        _previousRd = default;
    }

    /// <summary>Keeps the frame just drawn for the next frame's echo, while the echo is on.</summary>
    private void Keep()
    {
        var device = RenderingServer.GetRenderingDevice();
        if (!Visible || device == null || !IsInsideTree()) return;
        var frame = RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid());
        if (!frame.IsValid) return;
        var format = device.TextureGetFormat(frame);
        if (_previous == null || _previous.GetWidth() != format.Width || _previous.GetHeight() != format.Height)
        {
            if (_previousRd.IsValid) device.FreeRid(_previousRd);
            var kept = new RDTextureFormat
            {
                Width = format.Width, Height = format.Height, Format = format.Format, TextureType = RenderingDevice.TextureType.Type2D,
                UsageBits = RenderingDevice.TextureUsageBits.SamplingBit | RenderingDevice.TextureUsageBits.CanCopyToBit,
            };
            _previousRd = device.TextureCreate(kept, new RDTextureView());
            _previous = new Texture2Drd { TextureRdRid = _previousRd };
            _material.SetShaderParameter(PreviousParameter, _previous);
            // The first frame has no predecessor: it echoes itself.
            _material.SetShaderParameter(TrailParameter, false); _sentTrail = false;
        }
        else
        {
            // A turned echo always reads the previous frame (BATTLE.PRG 0x8007d8d8).
            bool trail = _reads || _turn.Value.X != 0 || _turn.End.X != 0;
            if (_sentTrail != trail) { _material.SetShaderParameter(TrailParameter, trail); _sentTrail = trail; }
        }
        device.TextureCopy(frame, _previousRd, Vector3.Zero, Vector3.Zero, new Vector3(format.Width, format.Height, 1), 0, 0, 0, 0);
    }

    /// <summary>Starts the echo (reading the previous frame for a trail, or this one), or stops it after the ticks given.</summary>
    public void Enable(bool on, bool trail = true, int stopTicks = 0)
    {
        if (on && !Visible && _material != null) { _material.SetShaderParameter(TrailParameter, false); _sentTrail = false; }
        if (on) { Visible = true; _stopping = -1; _reads = trail; }
        else if (Visible) { if (stopTicks <= 0) Visible = false; else _stopping = stopTicks; }
    }

    /// <summary>Eases any of its scale, tint (1 leaves the picture as it is) and offset (a fraction of the screen) over the ticks.</summary>
    public void Ease(Vector2? scale, Vector3? tint, Vector2? offset, CameraEase ease, int ticks)
    {
        if (scale is { } s) _scale.Set(new Vector3(s.X, s.Y, 0), ease, ticks);
        if (tint is { } t) _tint.Set(t, ease, ticks);
        if (offset is { } o) _offset.Set(new Vector3(o.X, o.Y, 0), ease, ticks);
    }

    public void Blend(ScreenEchoBlend blend)
    {
        _blend = blend;
        if (_material == null) return;
        _material.Shader = Shaded(blend);
        _sentTrail = null; _sentScale = _sentOffset = null; _sentTint = null; _sentTurn = _sentDepth = null;
        _material.SetShaderParameter("weight", blend == ScreenEchoBlend.QuarterAdd ? 0.25f : 1f);
        _material.SetShaderParameter("coverage", blend == ScreenEchoBlend.Half ? 0.5f : 1f);
    }

    /// <summary>Whether it reads the previous frame (a trail) or this one, without starting or stopping it.</summary>
    public void Source(bool trail) => _reads = trail;

    /// <summary>The distance from the eye (field units) beyond which it lies; 0 for everywhere.</summary>
    public void Depth(float distance) => _depth = Math.Max(0, distance);

    /// <summary>Eases its turn about the screen's centre (radians, clockwise on screen) over the ticks.</summary>
    public void Turn(float radians, CameraEase ease, int ticks) => _turn.Set(new Vector3(radians, 0, 0), ease, ticks);

    public void Clear()
    {
        Visible = false;
        if (_material != null) { _material.SetShaderParameter(TrailParameter, false); _sentTrail = false; }
        _stopping = -1;
        _blend = ScreenEchoBlend.Half;
        _scale.Set(Vector3.One, default, 0);
        _tint.Set(Vector3.One, default, 0);
        _offset.Set(Vector3.Zero, default, 0);
        _turn.Set(Vector3.Zero, default, 0);
        _depth = 0;
        Blend(ScreenEchoBlend.Half);
    }

    /// <summary>Advances the eased values by one presentation tick.</summary>
    public void Step()
    {
        _scale.Step(); _tint.Step(); _offset.Step(); _turn.Step();
        if (_stopping > 0 && --_stopping == 0) { Visible = false; _stopping = -1; }
        Vector2 scale = new(_scale.Value.X, _scale.Value.Y), offset = new(_offset.Value.X, _offset.Value.Y); var tint = _tint.Value; float turn = _turn.Value.X;
        if (_sentScale != scale) { _material.SetShaderParameter(ScaleParameter, scale); _sentScale = scale; }
        if (_sentTint != tint) { _material.SetShaderParameter(TintParameter, tint); _sentTint = tint; }
        if (_sentOffset != offset) { _material.SetShaderParameter(OffsetParameter, offset); _sentOffset = offset; }
        if (_sentTurn != turn) { _material.SetShaderParameter(TurnParameter, turn); _sentTurn = turn; }
        if (_sentDepth != _depth) { _material.SetShaderParameter(DepthParameter, _depth); _sentDepth = _depth; }
    }
}
