using Godot;

namespace Wol.Engine.World;

/// <summary>
/// Whole-screen filters over the finished field picture, in a reference screen of <see cref="Frame"/> pixels:
/// <list type="bullet">
/// <item>a lens warp: each point at <c>r</c> reference pixels from the centre is moved to <c>r × scale × falloff^r</c>,
/// so a falloff below 1 bends the picture in like a barrel and above 1 out like a pincushion;</item>
/// <item>scanlines: every other reference line darkened by an amount (subtracted), the lines swapping with the
/// parity;</item>
/// <item>an overlay picture added over the screen.</item>
/// </list>
/// The warp's scale and falloff ease on the field's presentation clock.
/// </summary>
public partial class ScreenFilter : ColorRect
{
    private const string Code = @"
shader_type canvas_item;
uniform sampler2D screen : hint_screen_texture, filter_linear;
uniform sampler2D overlay : filter_linear;
uniform bool overlaid = false;
uniform vec2 frame = vec2(320.0, 224.0);
uniform float warp_scale = 1.0;
uniform float warp_falloff = 1.0;
uniform float lines = 0.0;
uniform int parity = 0;
float warped(float r) { return r * warp_scale * pow(warp_falloff, r); }
void fragment() {
    vec2 point = (SCREEN_UV - 0.5) * frame;
    vec2 source = SCREEN_UV;
    if (warp_scale != 1.0 || warp_falloff != 1.0) {
        // The point that lands here: solve warped(r) = R by a few steps of Newton's method.
        float target = length(point), r = target;
        for (int i = 0; i < 6; i++) {
            float slope = warp_scale * pow(warp_falloff, r) * (1.0 + r * log(warp_falloff));
            r -= (warped(r) - target) / max(abs(slope), 0.0001) * sign(slope);
        }
        source = target > 0.0 ? point / target * r / frame + 0.5 : vec2(0.5);
    }
    vec3 colour = all(greaterThanEqual(source, vec2(0.0))) && all(lessThanEqual(source, vec2(1.0))) ? texture(screen, source).rgb : vec3(0.0);
    if (lines > 0.0 && (int(floor(SCREEN_UV.y * frame.y)) + parity) % 2 == 1) colour -= vec3(lines);
    if (overlaid) colour += texture(overlay, SCREEN_UV).rgb;
    COLOR = vec4(clamp(colour, 0.0, 1.0), 1.0);
}";

    /// <summary>The reference screen the filters measure in, in pixels.</summary>
    public Vector2 Frame = new(320, 224);
    private ShaderMaterial _material = null!;
    private float _scale = 1, _falloff = 1, _startScale = 1, _startFalloff = 1, _endScale = 1, _endFalloff = 1, _lines;
    private int _tick, _ticks, _parity, _period, _periodTick;
    private CameraEase _ease;
    private Texture2D? _overlay;
    private static readonly StringName FrameParameter = "frame", ScaleParameter = "warp_scale", FalloffParameter = "warp_falloff", LinesParameter = "lines", ParityParameter = "parity", OverlaidParameter = "overlaid", OverlayParameter = "overlay";
    // What the material was last given (null: never), so an easing tick sends only what changed.
    private Vector2? _sentFrame;
    private float? _sentScale, _sentFalloff, _sentLines;
    private int? _sentParity;
    private bool _sentOverlay;
    private Texture2D? _sentPicture;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AnchorRight = 1;
        AnchorBottom = 1;
        _material = new ShaderMaterial { Shader = new Shader { Code = Code } };
        (_sentFrame, _sentScale, _sentFalloff, _sentLines, _sentParity, _sentOverlay, _sentPicture) = (null, null, null, null, null, false, null);
        Material = _material;
        Show();
    }

    /// <summary>Eases the lens warp to a scale and falloff (1 and 1 is none) over the ticks.</summary>
    public void Warp(float scale, float falloff, CameraEase ease, int ticks)
    {
        (_startScale, _startFalloff, _endScale, _endFalloff, _ease, _tick, _ticks) = (_scale, _falloff, scale, falloff, ease, 0, ticks);
        if (ticks <= 0) (_scale, _falloff) = (scale, falloff);
        Show();
    }

    /// <summary>Whether a warp is still easing.</summary>
    public bool Warping => _tick < _ticks;

    /// <summary>Darkens every other reference line by the amount (0 for none), the lines swapping every <paramref name="period"/> ticks (0 never).</summary>
    public void Scanlines(float amount, int period) { (_lines, _period, _periodTick) = (amount, period, 0); Show(); }

    /// <summary>Adds a picture over the screen (null for none).</summary>
    public void Overlay(Texture2D? picture) { _overlay = picture; Show(); }

    /// <summary>Takes every filter away.</summary>
    public void Clear()
    {
        (_scale, _falloff, _tick, _ticks, _lines, _overlay) = (1, 1, 0, 0, 0, null);
        Show();
    }

    /// <summary>Advances the warp's ease and the scanlines' swapping by one presentation tick.</summary>
    public void Step()
    {
        if (_lines > 0 && _period > 0 && ++_periodTick >= _period) { _periodTick = 0; _parity ^= 1; if (_material != null) { _material.SetShaderParameter(ParityParameter, _parity); _sentParity = _parity; } }
        if (_tick < _ticks)
        {
            _tick++;
            float t = _ease.Apply(_tick / (float)_ticks);
            (_scale, _falloff) = (Mathf.Lerp(_startScale, _endScale, t), Mathf.Lerp(_startFalloff, _endFalloff, t));
            Show();
        }
    }

    private new void Show()
    {
        if (_material == null) return;
        Visible = _scale != 1 || _falloff != 1 || _tick < _ticks || _lines > 0 || _overlay != null;
        if (_sentFrame != Frame) { _material.SetShaderParameter(FrameParameter, Frame); _sentFrame = Frame; }
        if (_sentScale != _scale) { _material.SetShaderParameter(ScaleParameter, _scale); _sentScale = _scale; }
        if (_sentFalloff != _falloff) { _material.SetShaderParameter(FalloffParameter, _falloff); _sentFalloff = _falloff; }
        if (_sentLines != _lines) { _material.SetShaderParameter(LinesParameter, _lines); _sentLines = _lines; }
        if (_sentParity != _parity) { _material.SetShaderParameter(ParityParameter, _parity); _sentParity = _parity; }
        if (!_sentOverlay || _sentPicture != _overlay)
        {
            _material.SetShaderParameter(OverlaidParameter, _overlay != null);
            _material.SetShaderParameter(OverlayParameter, _overlay == null ? default : Variant.From(_overlay));
            _sentOverlay = true; _sentPicture = _overlay;
        }
    }
}
