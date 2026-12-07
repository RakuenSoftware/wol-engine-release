using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private BackBufferCopy? _colourDepthCopy;
    private ColorRect? _colourDepthView;
    private int _colourDepthBits;

    /// <summary>The frame buffer's bits per channel (0: the display's own). With 1..7 the picture drawn so far (the 3D view,
    /// then the screen layer's distortion and colour effect) is shown at that depth: each channel's 8-bit value keeps its top
    /// bits, v -&gt; floor(v / 2^(8 - bits)) x 2^(8 - bits) (a 15-bit frame buffer stores a written colour's top 5 bits and shows
    /// them as v &lt;&lt; 3; the low bits are dropped, not rounded); screen polygons floor their own colour so before blending.
    /// Drawn on the screen layer twice: before the distortion (the frame the distortion copies and the colour effect blends on
    /// holds the stored values) and above the colour effect, below the
    /// dialogue layer and the fade; the same under every renderer (an HDR 2D canvas's linear values are encoded to display
    /// values first and decoded back after).</summary>
    public Error SetColourDepth(int bits)
    {
        if (bits is < 0 or > 8) return Error.InvalidParameter;
        _colourDepthBits = bits is 0 or 8 ? 0 : bits;
        // Blended screen polygons keep their own colour to the depth before they are added or mixed in (the frame buffer
        // holds the floored value the blend then reads).
        foreach (var material in _screenPolygonMaterials.Values) material.SetShaderParameter(ColourStepParameter, ColourStep);
        if (_colourDepthBits == 0) { if (_colourDepthView != null) { _colourDepthView.Visible = false; _colourDepthCopy!.Visible = false; _colourDepthFirst!.Visible = false; _colourDepthFirstCopy!.Visible = false; _colourDepthFirstAfter!.Visible = false; } return Error.Ok; }
        if (ScreenLayer == null) CreateScreenLayer();
        if (_colourDepthView == null)
        {
            // The copies give each quantizer the picture drawn so far (a canvas layer's screen texture is otherwise taken once,
            // before its first reader). The first stands before the distortion: the frame it copies and the frame the colour
            // effect blends on hold the stored 5-bit values (a subtracting effect on a 255 shows 248 - c, as the GPU's blend
            // reads the frame buffer); the second after the colour effect keeps the blended result to the depth.
            (_colourDepthFirstCopy, _colourDepthFirst) = Quantizer();
            (_colourDepthCopy, _colourDepthView) = Quantizer();
            // A copy after the first quantizer: the distortion samples the stored frame, not the copy taken before it.
            _colourDepthFirstAfter = new BackBufferCopy { CopyMode = BackBufferCopy.CopyModeEnum.Viewport }; ScreenLayer!.AddChild(_colourDepthFirstAfter);
            int before = ScreenWarp.GetIndex();
            ScreenLayer.MoveChild(_colourDepthFirstCopy, before); ScreenLayer.MoveChild(_colourDepthFirst, before + 1); ScreenLayer.MoveChild(_colourDepthFirstAfter, before + 2);
            int above = ScreenEffect.GetIndex() + 1;
            ScreenLayer.MoveChild(_colourDepthCopy, above); ScreenLayer.MoveChild(_colourDepthView, above + 1);
        }
        foreach (var view in new[] { _colourDepthFirst!, _colourDepthView })
        {
            var quantizing = (ShaderMaterial)view.Material;
            quantizing.SetShaderParameter("keep_step", (float)(1 << (8 - _colourDepthBits)));
            quantizing.SetShaderParameter("linear_canvas", GetViewport()?.UseHdr2D ?? false);
        }
        _colourDepthFirstCopy!.Visible = true; _colourDepthFirst!.Visible = true; _colourDepthFirstAfter!.Visible = true;
        _colourDepthCopy!.Visible = true; _colourDepthView.Visible = true;
        return Error.Ok;
    }

    private BackBufferCopy? _colourDepthFirstCopy;
    private ColorRect? _colourDepthFirst;
    private BackBufferCopy? _colourDepthFirstAfter;

    /// <summary>A whole-screen copy and the quantizer drawing it back at the set depth, added to the screen layer.</summary>
    private (BackBufferCopy Copy, ColorRect View) Quantizer()
    {
        var copy = new BackBufferCopy { CopyMode = BackBufferCopy.CopyModeEnum.Viewport };
        var view = new ColorRect
        {
            Color = Colors.White, MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = new ShaderMaterial
            {
                Shader = new Shader
                {
                    Code = """
                        shader_type canvas_item;
                        render_mode unshaded, blend_disabled;
                        uniform sampler2D drawn : hint_screen_texture, filter_nearest, repeat_disable;
                        uniform float keep_step = 8.0;
                        uniform bool linear_canvas = false;
                        void fragment() {
                            vec3 c = clamp(texture(drawn, SCREEN_UV).rgb, 0.0, 1.0);
                            // An HDR 2D canvas holds linear values: the display value is their sRGB encoding.
                            if (linear_canvas) c = mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
                            vec3 q = floor(floor(c * 255.0 + 0.5) / keep_step) * keep_step / 255.0;
                            if (linear_canvas) q = mix(q / 12.92, pow((q + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), q));
                            COLOR = vec4(q, 1.0);
                        }
                        """,
                },
            },
        };
        view.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        ScreenLayer!.AddChild(copy); ScreenLayer.AddChild(view);
        return (copy, view);
    }

    public int ColourDepth => _colourDepthBits;
    private static readonly StringName ColourStepParameter = "colour_step";
    /// <summary>The 8-bit step a colour keeps at the set depth (0: no depth set).</summary>
    private float ColourStep => _colourDepthBits == 0 ? 0f : 1 << (8 - _colourDepthBits);
}
