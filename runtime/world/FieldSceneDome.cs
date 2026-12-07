using System.Collections.Generic;
using Godot;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

/// <summary>
/// A field's sky dome (a document's <c>sky_dome</c>): five colours from the zenith, through rings at <c>ring</c> of
/// the way up and down, the horizon, to the nadir, shaded by how far up a pixel looks; a sphere of <c>radius</c> pixels
/// on a screen of <c>lines</c> lines, laid flat on it, drawn behind everything. It shows while no panorama does.
/// </summary>
public partial class FieldScene
{
    private MeshInstance3D? _dome;
    private static readonly StringName DomeBandsParameter = "bands";
    // The room's own dome colours (display values, 0 to 1), which a transform starts from.
    private readonly Vector3[] _domeBands = new Vector3[5];

    private Error LoadDome(GDictionary document)
    {
        _dome = null;
        if (document.GetValueOrDefault("sky_dome").VariantType != Variant.Type.Dictionary) return Error.Ok;
        var dome = document["sky_dome"].AsGodotDictionary();
        var bands = dome["colours"].AsGodotArray();
        if (bands.Count != 5) return Error.InvalidData;
        var shader = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial; render_mode unshaded,depth_draw_never,cull_disabled,fog_disabled; uniform vec3 bands[5]; uniform float ring; uniform float radius; uniform float lines; void vertex(){POSITION=vec4(VERTEX.xy,CLIP_SPACE_FAR,1.0);} void fragment(){vec2 p=(SCREEN_UV-0.5)*vec2(lines*VIEWPORT_SIZE.x/VIEWPORT_SIZE.y,lines)/radius; vec3 view=vec3(p.x,-p.y,-sqrt(max(0.0,1.0-dot(p,p)))); float up=normalize(mat3(INV_VIEW_MATRIX)*view).y; vec3 c; if(up>ring){c=mix(bands[1],bands[0],(up-ring)/(1.0-ring));} else if(up>0.0){c=mix(bands[2],bands[1],up/ring);} else if(up>-ring){c=mix(bands[2],bands[3],-up/ring);} else {c=mix(bands[3],bands[4],(-up-ring)/(1.0-ring));} ALBEDO=wol_out(wol_encode(c));}") };
        var material = new ShaderMaterial { Shader = shader, RenderPriority = -128 };
        for (int i = 0; i < 5; i++)
        {
            var band = bands[i].AsGodotArray();
            _domeBands[i] = new Vector3(band[0].AsInt32(), band[1].AsInt32(), band[2].AsInt32()) / 255f;
        }
        material.SetShaderParameter("ring", dome.GetValueOrDefault("ring", 0.5).AsSingle());
        material.SetShaderParameter("radius", dome.GetValueOrDefault("radius", 409).AsSingle());
        material.SetShaderParameter("lines", dome.GetValueOrDefault("lines", 224).AsSingle());
        _dome = new MeshInstance3D { Name = "Dome", Mesh = new QuadMesh { Size = new(2, 2) }, MaterialOverride = material, CustomAabb = new Aabb(new(-100000, -100000, -100000), new(200000, 200000, 200000)) };
        // It draws in screen space, at the far plane, so it stands anywhere in the field.
        AddChild(_dome);
        SetDomeTransform(new ColourTransform(1, 0, Vector3.Zero, Vector3.Zero, false));
        return Error.Ok;
    }

    /// <summary>
    /// Transforms the dome's colours from the room's own, in display values: each takes its scale times the colour,
    /// plus grey times the colour's grey ((2r + 3g + b) / 6), plus the offset, clamped to 0 to 1.
    /// </summary>
    public void SetDomeTransform(in ColourTransform transform)
    {
        if (_dome?.MaterialOverride is not ShaderMaterial material) return;
        var colours = new Vector3[5];
        for (int i = 0; i < 5; i++)
        {
            var own = _domeBands[i];
            float grey = (2 * own.X + 3 * own.Y + own.Z) / 6;
            var shown = (own * transform.Scale + new Vector3(grey, grey, grey) * transform.Grey + transform.Offset).Clamp(Vector3.Zero, Vector3.One);
            var linear = new Color(shown.X, shown.Y, shown.Z).SrgbToLinear();
            colours[i] = new Vector3(linear.R, linear.G, linear.B);
        }
        material.SetShaderParameter(DomeBandsParameter, colours);
    }

    /// <summary>Shows the dome while no panorama is shown (none, or each placed by angles and hidden).</summary>
    private void ShowDome()
    {
        if (_dome == null) return;
        bool panorama = false;
        foreach (var layer in BackgroundLayers) if (layer.Mode == BackgroundMode.Panorama && !layer.AngularHidden) panorama = true;
        _dome.Visible = !panorama;
    }
}
