using Godot;
using System;

namespace Wol.Engine.World;

/// <summary>How the screen fades: mixing toward black, subtracting a grey, or adding a white.</summary>

public partial class FieldScene
{
    private readonly CanvasItemMaterial?[] _screenEffectMaterials = new CanvasItemMaterial?[3];
    public bool HasColorEffect { get; private set; }
    public CanvasItemMaterial.BlendModeEnum ColorEffectBlend { get; private set; }
    public float ColorEffectGain { get; private set; }=1;
    private bool _releaseColorEffectWhenZero;
    public Error SetScreenBackground(Color color)
    {
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A)) return Error.InvalidParameter;
        PrepareEnvironment();ScreenBackground=color;FieldEnvironment!.Environment.BackgroundColor=Wol.Engine.Display.DisplaySpace.EnvironmentColor(color);return Error.Ok;
    }
    /// <summary>The background colour in display values.</summary>
    public Color ScreenBackground { get; private set; } = Colors.Black;
    /// <summary>Fades the screen to black (or back) over the ticks, mixing toward black.</summary>
    public void FadeScreen(bool fadeIn, int ticks) => SetScreenFade(ScreenFadeMode.Mix, ScreenFadeLevel, (fadeIn ? -1f : 1f) / Math.Max(1, ticks));

    /// <summary>
    /// Fades the whole screen, everything drawn beneath the field's screen layer and its dialogue too: from
    /// <paramref name="level"/> (0 none, 1 whole) by <paramref name="ratePerTick"/> a tick, toward whole above 0 and
    /// toward none below, holding at 0. Mixing toward black; or, as consoles that blend in display values do,
    /// subtracting a grey (a lit colour keeps its strongest channel longest) or adding a white.
    /// </summary>
    public void SetScreenFade(ScreenFadeMode mode, float level, float ratePerTick)
    {
        if (ScreenLayer == null) CreateScreenLayer();
        ScreenFadeMode = mode; ScreenFadeLevel = Math.Clamp(level, 0, 1); ScreenFadeRate = ratePerTick;
        ShowScreenFade();
    }

    /// <summary>Whether the fade is still going toward its end.</summary>
    public bool ScreenFading => ScreenFadeRate > 0 && ScreenFadeLevel < 1 || ScreenFadeRate < 0 && ScreenFadeLevel > 0;

    /// <summary>Blanks the display (black whatever the fade), or shows it again.</summary>
    public void SetScreenBlank(bool blank)
    {
        if (ScreenLayer == null) CreateScreenLayer();
        ScreenBlanked = blank; ShowScreenFade();
    }

    private void AdvanceScreenFade()
    {
        if (ScreenFadeRate == 0) return;
        ScreenFadeLevel = Math.Clamp(ScreenFadeLevel + ScreenFadeRate, 0, 1);
        ShowScreenFade();
    }

    private static readonly StringName ScreenFadeLevelParameter = "level", ScreenFadeModeParameter = "mode", ScreenFadeLinearParameter = "linear";

    private void ShowScreenFade()
    {
        if (ScreenFade == null) return;
        var material = (ShaderMaterial)ScreenFade.Material;
        material.SetShaderParameter(ScreenFadeLevelParameter, ScreenBlanked ? 1 : ScreenFadeLevel);
        material.SetShaderParameter(ScreenFadeModeParameter, ScreenBlanked ? 0 : (int)ScreenFadeMode);
        material.SetShaderParameter(ScreenFadeLinearParameter, GetTree()?.Root.UseHdr2D == true);
        ScreenFade.Visible = ScreenBlanked || ScreenFadeLevel > 0;
    }

    private const string ScreenFadeShader = @"shader_type canvas_item;
uniform sampler2D screen_texture : hint_screen_texture, filter_nearest;
uniform float level = 0.0;
uniform int mode = 0;
uniform bool linear = false;
vec3 to_srgb(vec3 c) { return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c)); }
vec3 to_linear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c)); }
void fragment() {
    vec3 c = texture(screen_texture, SCREEN_UV).rgb;
    if (linear) c = to_srgb(c);
    c = mode == 1 ? max(c - level, vec3(0.0)) : mode == 2 ? min(c + level, vec3(1.0)) : c * (1.0 - level);
    if (linear) c = to_linear(c);
    COLOR = vec4(c, 1.0);
}";
    public Error SetScreenColorEffect(Color color, int ticks, CanvasItemMaterial.BlendModeEnum blend = CanvasItemMaterial.BlendModeEnum.Mix, bool actorClock = false,float gain=1,bool releaseWhenZero=false)
    {
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A) || !float.IsFinite(gain) || gain<0) return Error.InvalidParameter;
        int index = blend switch { CanvasItemMaterial.BlendModeEnum.Mix => 0, CanvasItemMaterial.BlendModeEnum.Add => 1, CanvasItemMaterial.BlendModeEnum.Sub => 2, _ => -1 };
        if (index < 0 || !float.IsFinite(color.R*gain) || !float.IsFinite(color.G*gain) || !float.IsFinite(color.B*gain)) return Error.InvalidParameter;
        if (ScreenLayer == null) CreateScreenLayer();
        HasColorEffect=true;ColorEffectBlend=blend;ColorEffectGain=gain;_releaseColorEffectWhenZero=releaseWhenZero;
        color=new(color.R*gain,color.G*gain,color.B*gain,color.A);
        ScreenEffect.Material = _screenEffectMaterials[index];
        EffectJob = new() { Active = true, Start = ScreenEffect.Color, End = color, ActorClock = actorClock, Tick = actorClock ? ActorPresentationTick : PresentationTick, Ticks = Math.Max(1, ticks) };
        return Error.Ok;
    }
    /// <summary>
    /// The screen echo (<see cref="World.ScreenEcho"/>), drawn in the field's view under every canvas layer, so a game's
    /// HUD and screen pictures stay above it. Made the first time it is asked for.
    /// </summary>
    public ScreenEcho Echo()
    {
        if (_echo != null) return _echo;
        _echo = new ScreenEcho { Name = "Echo" };
        AddChild(_echo);
        return _echo;
    }
    private ScreenEcho? _echo;

    /// <summary>The whole-screen filters (<see cref="World.ScreenFilter"/>), on their own canvas layer under a game's HUD. Made the first time they are asked for.</summary>
    public ScreenFilter Filter(int layer = 5)
    {
        if (_filter != null) return _filter;
        var canvas = new CanvasLayer { Layer = layer, Name = "Filter" };
        AddChild(canvas);
        _filter = new ScreenFilter { Name = "Filter" };
        canvas.AddChild(_filter);
        return _filter;
    }
    private ScreenFilter? _filter;

    /// <summary>The glow on near things (<see cref="World.ScreenGlow"/>). Made the first time it is asked for.</summary>
    public ScreenGlow Glow()
    {
        if (_glow != null) return _glow;
        _glow = new ScreenGlow { Name = "Glow" };
        AddChild(_glow);
        return _glow;
    }
    private ScreenGlow? _glow;

    public void SetScreenPrompt(string text, bool visible = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (ScreenLayer == null) CreateScreenLayer();
        InputPrompt.Text = text; InputPrompt.Visible = visible;
    }
}
