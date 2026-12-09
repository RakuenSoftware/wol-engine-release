using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

/// <summary>A polygon drawn in screen space at a view depth: three or four corners in the screen layer's coordinates (a
/// quad's corners 0, 1, 2, 3 make the triangles 0-1-2 and 1-3-2), texture coordinates (0..1) and colours per corner (texel
/// times colour, channels up to 255 / 128 so a colour can brighten its texel, the result clamped; the colour alone without
/// a texture), the canvas blend, and <see cref="Depth"/>: the distance along the
/// camera's view axis, in world units, at which the polygon stands. Scene geometry nearer than that covers it; it covers
/// geometry farther away. <see cref="Smooth"/> samples its texture bilinearly, as a console's effects do, where by default
/// it is sampled nearest.</summary>
public readonly record struct ScreenPolygon(Texture2D? Texture, Vector2[] Corners, Vector2[] Uv, Color[] Colors, float Depth, CanvasItemMaterial.BlendModeEnum Blend = CanvasItemMaterial.BlendModeEnum.Mix, bool Smooth = false);

public partial class FieldScene
{
    /// <summary>A key's meshes: a mesh holds at most <see cref="RenderingServer.MaxMeshSurfaces"/> runs, the next runs go to
    /// the key's next mesh (made when first needed).</summary>
    private sealed class ScreenPolygonDisplay
    {
        public readonly List<(MeshInstance3D Instance, ImmediateMesh Mesh)> Parts = new();
    }
    /// <summary>The surfaces one mesh may hold (the renderer's limit).</summary>
    private const int ScreenPolygonSurfaces = 256;
    private readonly Dictionary<string, ScreenPolygonDisplay> _screenPolygons = new();
    private readonly Dictionary<(Texture2D? Texture, CanvasItemMaterial.BlendModeEnum Blend, int Order, bool Smooth, bool PixelArt), ShaderMaterial> _screenPolygonMaterials = new();

    /// <summary>The frame last drawn in the screen layer's 320 x 224 frame, read back from the viewport (RGBA8, sRGB), or null
    /// when nothing is drawn (a headless display, a scene outside the tree, a frame off the viewport).</summary>
    public Image? CaptureScreenFrame()
    {
        if (DisplayServer.GetName() == "headless" || !IsInsideTree()) return null;
        if (ScreenLayer == null) CreateScreenLayer();
        var viewport = GetViewport(); using var image = viewport.GetTexture().GetImage();
        if (image == null || image.IsEmpty()) return null;
        image.Convert(Image.Format.Rgba8); if (viewport.UseHdr2D) image.LinearToSrgb();
        var shown = viewport.GetScreenTransform() * (DialogueLayer.GetGlobalTransformWithCanvas() * new Rect2(0, 0, 320, 224));
        var region = new Rect2I((Vector2I)shown.Position.Round(), (Vector2I)shown.Size.Round()).Intersection(new Rect2I(Vector2I.Zero, image.GetSize()));
        return region.Size.X > 0 && region.Size.Y > 0 ? image.GetRegion(region) : null;
    }

    /// <summary>Show <paramref name="polygons"/> under <paramref name="key"/> (replacing what the key showed), each corner
    /// placed where the camera sees the screen point at the polygon's depth (<see cref="ScreenDepthPlacement"/>), so the scene's depth test sorts it. Drawn in list
    /// order where polygons overlap at equal depth. Rejected (nothing changes): a corner count other than 3 or 4, mismatched
    /// coordinate or colour counts, a non-finite value, a depth not above zero, or another blend than mix, add or
    /// subtract.</summary>
    public Error ShowScreenPolygons(string key, IReadOnlyList<ScreenPolygon> polygons)
    {
        if (key.Length == 0) return Error.InvalidParameter;
        foreach (var polygon in polygons)
        {
            if (polygon.Corners is not { Length: 3 or 4 } || polygon.Uv?.Length != polygon.Corners.Length || polygon.Colors?.Length != polygon.Corners.Length) return Error.InvalidData;
            if (!float.IsFinite(polygon.Depth) || polygon.Depth <= 0 || polygon.Blend is not (CanvasItemMaterial.BlendModeEnum.Mix or CanvasItemMaterial.BlendModeEnum.Add or CanvasItemMaterial.BlendModeEnum.Sub)) return Error.InvalidData;
            for (int corner = 0; corner < polygon.Corners.Length; corner++)
            {
                var color = polygon.Colors[corner];
                if (!polygon.Corners[corner].IsFinite() || !polygon.Uv[corner].IsFinite() || !float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A)) return Error.InvalidData;
            }
        }
        if (ScreenLayer == null) CreateScreenLayer();
        if (!_screenPolygons.TryGetValue(key, out var display)) _screenPolygons.Add(key, display = new());
        foreach (var (instance, part) in display.Parts) { part.ClearSurfaces(); instance.Visible = false; }
        int meshes = 0, surfaces = ScreenPolygonSurfaces, runs = 0; ImmediateMesh mesh = null!;
        var toViewport = DialogueLayer.GetGlobalTransformWithCanvas();
        var place = new ScreenDepthPlacement(Camera);
        for (int index = 0; index < polygons.Count;)
        {
            // One surface per run of polygons with the same texture, blend and filter; the runs keep the list order.
            var first = polygons[index]; int run = index;
            while (run < polygons.Count && polygons[run].Texture == first.Texture && polygons[run].Blend == first.Blend && polygons[run].Smooth == first.Smooth) run++;
            if (surfaces == ScreenPolygonSurfaces)
            {
                if (meshes == display.Parts.Count)
                {
                    // The polygons are screen-space: they ride on the camera, so a camera the presentation moves after this call
                    // (its tick pose committed later, or interpolated between ticks) still shows them at their screen points.
                    var made = new ImmediateMesh(); var instance = new MeshInstance3D { Mesh = made, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                    Camera.AddChild(instance); display.Parts.Add((instance, made));
                }
                var next = display.Parts[meshes++]; next.Instance.Transform = Transform3D.Identity; next.Instance.Visible = true; mesh = next.Mesh; surfaces = 0;
                next.Instance.SetInstanceShaderParameter(AffineParameter, AffineValue);
            }
            surfaces++;
            // Each run draws after the one before it: the renderer sorts its translucent surfaces by priority alone where
            // they stand at one depth, and not stably, so the runs take rising priorities in their list order.
            mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, ScreenPolygonMaterial(first.Texture, first.Blend, runs++, first.Smooth));
            for (; index < run; index++)
            {
                var polygon = polygons[index];
                void Corner(int corner)
                {
                    // The mesh keeps vertex colours in 8 bits a channel (0..1); a colour above 1 would clamp there, so the
                    // channels travel scaled by ColourCarry and the material scales them back.
                    var colour = polygon.Colors[corner];
                    mesh.SurfaceSetColor(new Color(Math.Min(colour.R, ColourMost) * ColourCarry, Math.Min(colour.G, ColourMost) * ColourCarry, Math.Min(colour.B, ColourMost) * ColourCarry, colour.A)); mesh.SurfaceSetUV(polygon.Uv[corner]);
                    mesh.SurfaceAddVertex(place.AtLocal(toViewport * polygon.Corners[corner], polygon.Depth));
                }
                Corner(0); Corner(1); Corner(2);
                if (polygon.Corners.Length == 4) { Corner(1); Corner(3); Corner(2); }
            }
            mesh.SurfaceEnd();
        }
        return Error.Ok;
    }

    /// <summary>Where the camera sees a viewport point at a view depth, through the projection it renders with (perspective,
    /// orthogonal, or a frustum with an offset: Camera3D.ProjectPosition places a frustum camera's points as if its frustum
    /// were symmetric and stood at that depth): the point's ray between the near and far planes of the inverse projection,
    /// cut at the depth, in world space.</summary>
    internal readonly struct ScreenDepthPlacement
    {
        private readonly Projection _inverse;
        private readonly Transform3D _camera;
        private readonly Vector2 _size;

        public ScreenDepthPlacement(Camera3D camera)
        {
            _inverse = camera.GetCameraProjection().Inverse(); _camera = camera.GetCameraTransform(); _size = camera.GetViewport().GetVisibleRect().Size;
        }

        public Vector3 At(Vector2 point, float depth) => _camera * AtLocal(point, depth);

        /// <summary><see cref="At"/> in the camera's own space (the polygons' mesh is the camera's child).</summary>
        public Vector3 AtLocal(Vector2 point, float depth)
        {
            var ndc = new Vector2(point.X / _size.X * 2 - 1, 1 - point.Y / _size.Y * 2);
            var inverse = _inverse;
            Vector3 Unproject(float z) { var v = inverse * new Vector4(ndc.X, ndc.Y, z, 1); return new Vector3(v.X, v.Y, v.Z) / v.W; }
            Vector3 near = Unproject(-1), far = Unproject(1);
            return near.Lerp(far, (-depth - near.Z) / (far.Z - near.Z));
        }
    }

    public void HideScreenPolygons(string key)
    {
        if (_screenPolygons.TryGetValue(key, out var display)) foreach (var (instance, mesh) in display.Parts) { instance.Visible = false; mesh.ClearSurfaces(); }
    }

    /// <summary>Vertex colour channels travel as colour x 128 / 255 in the mesh's 8-bit colours: a colour m / 128 (the console's
    /// modulation, m = 0..255) is the byte m exactly, so texel x colour is texel x m / 128 with no rounding of m.</summary>
    private const float ColourCarry = 128f / 255f, ColourMost = 255f / 128f;
    private static readonly Dictionary<(CanvasItemMaterial.BlendModeEnum Blend, bool Smooth, bool PixelArt), Shader> ScreenPolygonShaders = new();



    /// <summary>Unshaded, double-sided, texel (nearest, or bilinear where the polygon asks for it) times vertex colour, the colour's channels allowed above 1 (up to
    /// 255 / 128; the result clamps per channel), floored to the frame buffer's depth (<see cref="SetColourDepth"/>), depth tested without writing depth, blended as asked; the
    /// render priority keeps the runs in list order.</summary>
    private ShaderMaterial ScreenPolygonMaterial(Texture2D? texture, CanvasItemMaterial.BlendModeEnum blend, int order, bool smooth)
    {
        int priority = Math.Clamp(order, 0, 127);
        // A pixel-art texture (PixelArtTextures.Mark) is sampled as pixel art, whatever filter the polygon asks for.
        bool art = PixelArtTextures.Marked(texture);
        if (art) smooth = false;
        if (_screenPolygonMaterials.TryGetValue((texture, blend, priority, smooth, art), out var known)) return known;
        if (!ScreenPolygonShaders.TryGetValue((blend, smooth, art), out var shader))
        {
            string mode = blend switch { CanvasItemMaterial.BlendModeEnum.Add => "blend_add", CanvasItemMaterial.BlendModeEnum.Sub => "blend_sub", _ => "blend_mix" };
            ScreenPolygonShaders[(blend, smooth, art)] = shader = new Shader
            {
                // The product is made on display values (the texture sampled as stored, no colour-space decode), kept to the
                // frame buffer's depth (floored, as a written colour keeps its top bits) and then handed to the output space.
                // With a depth set the texels are 5-bit words decoded to full range (c x 255 / 31) and are shown as the GPU
                // shows them, c x 8:
                // shown exactly under Compatibility (wol_shown), decoded to linear where the output is linear.
                Code = WithAffineTextures(Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial;\nrender_mode unshaded, cull_disabled, depth_draw_never, " + mode + ";\n" + DisplayFunction +
                       "uniform sampler2D polygon_texture : filter_" + (smooth ? "linear" : "nearest") + ";\nuniform bool textured = false;\nuniform float colour_step = 0.0;\n" +
                       (art ? PixelArtSampling : "") +
                       "void fragment() {\n\tvec4 texel = textured ? " + (art ? "wol_pixel_art(polygon_texture, UV)" : "texture(polygon_texture, UV)") + " : vec4(1.0);\n" +
                       "\tif (textured && colour_step > 0.0) texel.rgb = floor(texel.rgb * 31.0 + 0.5) * (8.0 / 255.0);\n" +
                       "\tvec3 shown = min(texel.rgb * COLOR.rgb * (255.0 / 128.0), vec3(1.0));\n" +
                       "\tif (colour_step > 0.0) shown = floor(shown * (255.0 / colour_step) + 0.002) * (colour_step / 255.0);\n" +
                       "\tALBEDO = OUTPUT_IS_SRGB ? wol_shown(shown) : wol_out(shown);\n" +
                       "\tALPHA = texel.a * COLOR.a;\n}\n")),
            };
        }
        var material = new ShaderMaterial { Shader = shader, RenderPriority = priority };
        material.SetShaderParameter("textured", texture != null);
        material.SetShaderParameter(ColourStepParameter, ColourStep);
        if (texture != null) material.SetShaderParameter("polygon_texture", texture);
        return _screenPolygonMaterials[(texture, blend, priority, smooth, art)] = material;
    }
}
