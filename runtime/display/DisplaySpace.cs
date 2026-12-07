using Godot;
using System;

namespace Wol.Engine.Display;

/// <summary>
/// Display-space blending for the modern renderers (Forward+, Mobile). Those renderers keep the 3D picture in linear light and,
/// with an HDR 2D canvas, the 2D one too, so a blended draw (additive, subtractive, an alpha mix) adds or mixes linear values. A
/// console that blends the values it shows (a 15-bit frame buffer) and the Compatibility renderer (an 8-bit sRGB target) add and
/// mix display values instead; the results differ wherever anything is blended. With display space on:
/// <list type="bullet">
/// <item>the window's canvas is an 8-bit display-value canvas (no HDR 2D), so 2D draws blend display values as Compatibility does;</item>
/// <item>the engine's spatial shaders write display values into the 3D buffer (their source-coloured inputs re-encoded with
/// <c>wol_in</c>, their display-value results not decoded: <c>wol_out</c>), so 3D draws blend display values too;</item>
/// <item>the field environment ends the 3D picture with <see cref="Correction"/>, a colour correction that decodes the buffer's
/// display values to linear after the tonemapper's own sRGB encoding, so the picture reaches the canvas as the values drawn;</item>
/// <item>environment colours (clear, fog, ambient) are given as the display values they stand for (<see cref="EnvironmentColor"/>).</item>
/// </list>
/// HDR output stays requested and active where the screen offers it (the picture is shown at reference white); highlights
/// above reference white need an HDR 2D canvas and are off (additive highlight gain 1). Compatibility always blends display
/// values: there display space is never active and nothing changes. Off by default; a project turns it on with the project
/// setting <c>rendering/wol/display_space_blending</c> (or <see cref="Enabled"/> before its first scene is built).
/// </summary>
public static class DisplaySpace
{
    /// <summary>A decoded byte color in the host's display-value color representation, without gamma conversion.</summary>
    public static Color FromRgba32(Imaging.Rgba32 color) => Color.Color8(color.Red, color.Green, color.Blue, color.Alpha);

    public const string Setting = "rendering/wol/display_space_blending";
    private static readonly StringName Parameter = "wol_display_space";
    private static bool? _enabled;
    private static ImageTexture? _correction;

    /// <summary>Display space requested (the project setting until set).</summary>
    public static bool Enabled
    {
        get => _enabled ??= ProjectSettings.HasSetting(Setting) && ProjectSettings.GetSetting(Setting).AsBool();
        set { _enabled = value; Publish(); }
    }

    /// <summary>The renderer keeps its 3D picture in linear light (Forward+ or Mobile).</summary>
    public static bool Modern => RenderingServer.GetCurrentRenderingMethod().ToString() is "forward_plus" or "mobile";

    /// <summary>Display space in effect: requested on a modern renderer.</summary>
    public static bool Active => Enabled && Modern;

    /// <summary>The shader code every engine spatial shader that takes part declares (once): the global switch and the
    /// transfer functions. <c>wol_in(v)</c>: a source-coloured input (decoded to linear by the renderer) as the display value it
    /// was stored as while display space is active, else unchanged. <c>wol_out(v)</c>: a display value as the albedo a
    /// non-sRGB output takes (itself in display space, else decoded to linear); Compatibility shaders keep their own path
    /// (OUTPUT_IS_SRGB). <c>wol_encode</c> / <c>wol_decode</c>: the sRGB transfer, exact.</summary>
    public static string Functions
    {
        get
        {
            Register();
            return """

                global uniform bool wol_display_space;
                vec3 wol_encode(vec3 c) { c = max(c, vec3(0.0)); return mix(1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, c * 12.92, lessThan(c, vec3(0.0031308))); }
                vec3 wol_decode(vec3 c) { c = max(c, vec3(0.0)); return mix(pow((c + 0.055) / 1.055, vec3(2.4)), c / 12.92, lessThan(c, vec3(0.04045))); }
                vec3 wol_in(vec3 v) { return wol_display_space ? wol_encode(v) : v; }
                vec3 wol_out(vec3 shown) { return wol_display_space ? shown : wol_decode(shown); }

                """;
        }
    }

    /// <summary>A spatial shader's code with <see cref="Functions"/> after its render_mode (or first line), unless it has them.</summary>
    public static string WithFunctions(string code)
    {
        if (code.Contains("global uniform bool wol_display_space;", StringComparison.Ordinal)) return code;
        int renderMode = code.IndexOf("render_mode", StringComparison.Ordinal);
        int at = renderMode >= 0 ? code.IndexOf(';', renderMode) + 1 : code.IndexOf(';') + 1;
        return code.Insert(at, Functions);
    }

    /// <summary>The colour an environment is given for the display value <paramref name="shown"/>: the renderer decodes an
    /// environment colour to linear, so in display space it is given encoded once more (its decode is the display value).</summary>
    public static Color EnvironmentColor(Color shown) => Active ? shown.LinearToSrgb() : shown;

    /// <summary>The colour correction that ends a display-space 3D picture: the tonemapper encodes the buffer to sRGB, then
    /// samples this one-dimensional table at that value; it holds the sRGB decode, so the canvas receives the buffer's own
    /// display values. 4096 float texels (texel i holds the decode of (i + 1/2) / 4096): linear interpolation stays within
    /// 1e-6 of the decode, well below an 8-bit step.</summary>
    public static ImageTexture Correction
    {
        get
        {
            if (_correction != null) return _correction;
            const int size = 4096;
            var data = new byte[size * 4 * 4];
            for (int i = 0; i < size; i++)
            {
                double e = (i + .5) / size, l = e < 0.04045 ? e / 12.92 : Math.Pow((e + 0.055) / 1.055, 2.4);
                for (int c = 0; c < 3; c++) BitConverter.TryWriteBytes(data.AsSpan((i * 4 + c) * 4, 4), (float)l);
                BitConverter.TryWriteBytes(data.AsSpan((i * 4 + 3) * 4, 4), 1f);
            }
            using var image = Image.CreateFromData(size, 1, false, Image.Format.Rgbaf, data);
            return _correction = ImageTexture.CreateFromImage(image);
        }
    }

    /// <summary>Give an environment the display-space ending while display space is active, and take it away when not.</summary>
    public static void PrepareEnvironment(Godot.Environment environment)
    {
        if (Active)
        {
            environment.AdjustmentEnabled = true; environment.AdjustmentBrightness = 1; environment.AdjustmentContrast = 1; environment.AdjustmentSaturation = 1;
            environment.AdjustmentColorCorrection = Correction; environment.TonemapMode = Godot.Environment.ToneMapper.Linear; environment.TonemapExposure = 1;
        }
        else if (_correction != null && environment.AdjustmentColorCorrection == _correction)
        {
            environment.AdjustmentColorCorrection = null; environment.AdjustmentEnabled = false;
        }
    }

    private static bool _registered;
    private static void Register()
    {
        if (_registered) return;
        _registered = true;
        // The engine owns the parameter (a project must not declare it in its shader globals).
        RenderingServer.GlobalShaderParameterAdd(Parameter, RenderingServer.GlobalShaderParameterType.Bool, Active);
    }

    private static void Publish()
    {
        Register(); RenderingServer.GlobalShaderParameterSet(Parameter, Active);
    }
}
