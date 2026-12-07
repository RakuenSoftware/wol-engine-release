using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.Ui;

/// <summary>A flat screen polygon: three or four corners in the canvas's virtual pixels (a quad's corners in the GPU's
/// order 0, 1, 2, 3, drawn as the triangles 0-1-2 and 1-3-2), texture coordinates normalised to the texture, one colour
/// per corner (texel × colour, or the colour alone without a texture) and a blend. Textures remain caller-owned;
/// polygons whose accepted texture expires before the deferred draw no longer draw.</summary>
public readonly record struct CanvasPolygon(Texture2D? Texture, Vector2[] Corners, Vector2[] Uv, Color[] Colors, CanvasItemMaterial.BlendModeEnum Blend = CanvasItemMaterial.BlendModeEnum.Mix);

/// <summary>
/// A control that draws an ordered list of flat polygons over a fixed virtual resolution (a console's frame), scaled to fill
/// its own rectangle, nearest sampling, each polygon blended over what the list drew before it (mix, add or subtract). Each run
/// of polygons with the same blend is one canvas item, so the list order is kept. Independent of any scene: menus and other
/// full-screen programs draw their whole frame through it.
/// </summary>
public partial class ScreenPolygonCanvas : Control
{
    private readonly List<CanvasPolygon> _polygons = new();
    private readonly List<Rid> _runs = new();
    private readonly Dictionary<CanvasItemMaterial.BlendModeEnum, CanvasItemMaterial> _materials = new();
    private ImageTexture? _white;
    private readonly Dictionary<CanvasItemMaterial.BlendModeEnum, ShaderMaterial> _sampled = new();
    public Vector2 VirtualSize { get; private set; } = new(320, 240);
    public int Count => _polygons.Count;
    /// <summary>The canvas items the last draw used, one per run of polygons with the same blend, in drawing order (each
    /// item's draw index is its place here).</summary>
    public int Runs => _runs.Count;

    /// <summary>Draw in whole virtual pixels and sample each once, at its integer corner, as a GPU drawing at the virtual
    /// resolution does: a triangle covers a virtual pixel when the pixel's integer point is inside it (top-left rule: a point
    /// on a left or top edge is inside, on a right or bottom edge outside), and then the whole pixel; its texture coordinate
    /// and colour are taken where the triangle's affine interpolation stands at that point, the texel is the one whose index
    /// that coordinate truncates to (texel units: a coordinate of n reads texel n), and every control pixel of the virtual
    /// pixel shows it. Off: the triangles' own edges at control resolution, each control pixel sampled at its own centre
    /// (finer than the virtual frame where a polygon is scaled or an edge is sloped).</summary>
    public bool SamplesVirtualPixels { get => _samplesVirtualPixels; set { if (_samplesVirtualPixels != value) { _samplesVirtualPixels = value; QueueRedraw(); } } }
    private bool _samplesVirtualPixels;

    /// <summary>The material the runs of a blend draw with (a canvas-item material, or the virtual-pixel sampler's shader with
    /// the control-pixels-per-virtual-pixel scale set at the last draw).</summary>
    public Material MaterialFor(CanvasItemMaterial.BlendModeEnum blend)
    {
        if (!_samplesVirtualPixels)
        {
            if (!_materials.TryGetValue(blend, out var material)) _materials[blend] = material = new CanvasItemMaterial { BlendMode = blend };
            return material;
        }
        if (!_sampled.TryGetValue(blend, out var sampled)) _sampled[blend] = sampled = new ShaderMaterial { Shader = new Shader { Code = SamplerCode(blend) } };
        return sampled;
    }

    /// <summary>The virtual-pixel sampler: the control-space offset from the fragment to its virtual pixel's integer corner
    /// (through the screen derivatives of the virtual position), the texture coordinate and colour moved by it along their
    /// own derivatives (the colour is the corners' own, passed on from the vertex stage: the fragment's COLOR already holds the
    /// texel at the fragment's centre), the texel by truncation in texel units (a 1/256 texel bias keeps exact coordinates on
    /// their texel), clamped to the texture.</summary>
    private static string SamplerCode(CanvasItemMaterial.BlendModeEnum blend) =>
        "shader_type canvas_item;render_mode " + (blend switch { CanvasItemMaterial.BlendModeEnum.Add => "blend_add", CanvasItemMaterial.BlendModeEnum.Sub => "blend_sub", _ => "blend_mix" }) + ";" +
        "uniform vec2 pixel_scale=vec2(1.0);varying vec2 virtual_position;varying vec4 corner_colour;" +
        "void vertex(){virtual_position=VERTEX/pixel_scale;corner_colour=COLOR;}" +
        "void fragment(){vec2 to_corner=floor(virtual_position)-virtual_position;" +
        "vec2 screen=inverse(mat2(dFdx(virtual_position),dFdy(virtual_position)))*to_corner;" +
        "vec2 uv=UV+dFdx(UV)*screen.x+dFdy(UV)*screen.y;vec4 colour=corner_colour+dFdx(corner_colour)*screen.x+dFdy(corner_colour)*screen.y;" +
        "ivec2 size=textureSize(TEXTURE,0);ivec2 texel=clamp(ivec2(floor(uv*vec2(size)+1.0/256.0)),ivec2(0),size-1);" +
        "COLOR=texelFetch(TEXTURE,texel,0)*colour;}";

    public ScreenPolygonCanvas() { MouseFilter = MouseFilterEnum.Ignore; TextureFilter = TextureFilterEnum.Nearest; }

    /// <summary>Replace the drawn list. Refuses (and keeps the previous list) a polygon that is not a triangle or quad, whose
    /// texture coordinates or colours do not match its corners, with an already-disposed texture, with a non-finite value,
    /// or with an unknown blend.</summary>
    public Error Show(IReadOnlyList<CanvasPolygon> polygons, Vector2 virtualSize)
    {
        if (!virtualSize.IsFinite() || virtualSize.X <= 0 || virtualSize.Y <= 0) return Error.InvalidParameter;
        foreach (var p in polygons)
        {
            if (p.Texture is { } texture && !GodotObject.IsInstanceValid(texture)) return Error.InvalidData;
            if (p.Corners == null || p.Corners.Length is not (3 or 4) || p.Uv == null || p.Uv.Length != p.Corners.Length || p.Colors == null || p.Colors.Length != p.Corners.Length) return Error.InvalidData;
            if (p.Blend is not (CanvasItemMaterial.BlendModeEnum.Mix or CanvasItemMaterial.BlendModeEnum.Add or CanvasItemMaterial.BlendModeEnum.Sub)) return Error.InvalidData;
            for (int i = 0; i < p.Corners.Length; i++)
                if (!p.Corners[i].IsFinite() || !p.Uv[i].IsFinite() || !float.IsFinite(p.Colors[i].R) || !float.IsFinite(p.Colors[i].G) || !float.IsFinite(p.Colors[i].B) || !float.IsFinite(p.Colors[i].A)) return Error.InvalidData;
        }
        _polygons.Clear(); _polygons.AddRange(polygons); VirtualSize = virtualSize; QueueRedraw(); return Error.Ok;
    }

    /// <summary>Where a virtual pixel stands in this control.</summary>
    public Vector2 ToControl(Vector2 point) => point * Size / VirtualSize;

    public override void _Notification(int what) { if (what == NotificationResized) QueueRedraw(); }

    private static readonly StringName PixelScale = "pixel_scale";

    public override void _Draw()
    {
        if (_white == null) { using var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); image.Fill(Colors.White); _white = ImageTexture.CreateFromImage(image); }
        int run = -1; CanvasItemMaterial.BlendModeEnum? blend = null; Rid item = default; var scale = Size / VirtualSize;
        foreach (var p in _polygons)
        {
            // Show borrows the consumer's texture. Retirement can dispose it before this deferred draw; omit the
            // expired polygon before selecting a blend run, preserving the surviving polygons' order and texture intent.
            if (p.Texture is { } picture && !GodotObject.IsInstanceValid(picture)) continue;
            if (p.Blend != blend)
            {
                blend = p.Blend; run++;
                if (run == _runs.Count)
                {
                    // Each run's draw index is its place in the list: the renderer sorts a parent's child items by draw index
                    // (an unstable sort), so runs left at the same index could be drawn out of order.
                    var rid = RenderingServer.CanvasItemCreate(); RenderingServer.CanvasItemSetParent(rid, GetCanvasItem()); RenderingServer.CanvasItemSetDrawIndex(rid, _runs.Count);
                    RenderingServer.CanvasItemSetDefaultTextureFilter(rid, RenderingServer.CanvasItemTextureFilter.Nearest); _runs.Add(rid);
                }
                item = _runs[run]; RenderingServer.CanvasItemClear(item);
                var material = MaterialFor(p.Blend);
                if (material is ShaderMaterial sampled) sampled.SetShaderParameter(PixelScale, scale);
                RenderingServer.CanvasItemSetMaterial(item, material.GetRid());
            }
            var texture = (p.Texture ?? _white).GetRid(); var c = p.Corners;
            if (_samplesVirtualPixels)
            {
                Covered(item, p, 0, 1, 2, scale, texture);
                if (c.Length == 4) Covered(item, p, 1, 3, 2, scale, texture);
                continue;
            }
            if (c.Length == 4)
            {
                RenderingServer.CanvasItemAddPrimitive(item, new[] { c[0] * scale, c[1] * scale, c[2] * scale }, new[] { p.Colors[0], p.Colors[1], p.Colors[2] }, new[] { p.Uv[0], p.Uv[1], p.Uv[2] }, texture);
                RenderingServer.CanvasItemAddPrimitive(item, new[] { c[1] * scale, c[3] * scale, c[2] * scale }, new[] { p.Colors[1], p.Colors[3], p.Colors[2] }, new[] { p.Uv[1], p.Uv[3], p.Uv[2] }, texture);
            }
            else RenderingServer.CanvasItemAddPrimitive(item, new[] { c[0] * scale, c[1] * scale, c[2] * scale }, p.Colors, p.Uv, texture);
        }
        for (int index = run + 1; index < _runs.Count; index++) RenderingServer.CanvasItemClear(_runs[index]);
    }

    /// <summary>
    /// The virtual pixels triangle (a, b, c) of <paramref name="p"/> covers (<see cref="Covers"/>), as one rectangle per run of
    /// covered pixels on a row, each corner carrying the triangle's affine texture coordinate and colour at that point (the
    /// same planes the triangle has, extended to the rectangle's corners), so the sampler's value at each pixel's integer
    /// corner is the triangle's there.
    /// </summary>
    private static void Covered(Rid item, in CanvasPolygon p, int a, int b, int c, Vector2 scale, Rid texture)
    {
        var spans = Spans(p.Corners[a], p.Corners[b], p.Corners[c]);
        if (spans.Count == 0) return;
        var points = new Vector2[spans.Count * 4]; var colours = new Color[points.Length]; var uvs = new Vector2[points.Length]; var indices = new int[spans.Count * 6];
        Vector2 p0 = p.Corners[a], p1 = p.Corners[b], p2 = p.Corners[c];
        double area = (double)(p1.X - p0.X) * (p2.Y - p0.Y) - (double)(p2.X - p0.X) * (p1.Y - p0.Y);
        for (int i = 0; i < spans.Count; i++)
        {
            var (y, x0, x1) = spans[i];
            Vector2[] corners = [new(x0, y), new(x1 + 1, y), new(x0, y + 1), new(x1 + 1, y + 1)];
            for (int k = 0; k < 4; k++)
            {
                double x = corners[k].X, yy = corners[k].Y;
                double w0 = ((double)(p2.X - p1.X) * (yy - p1.Y) - (double)(p2.Y - p1.Y) * (x - p1.X)) / area;
                double w1 = ((double)(p0.X - p2.X) * (yy - p2.Y) - (double)(p0.Y - p2.Y) * (x - p2.X)) / area;
                double w2 = 1 - w0 - w1;
                points[i * 4 + k] = corners[k] * scale;
                uvs[i * 4 + k] = new Vector2((float)(w0 * p.Uv[a].X + w1 * p.Uv[b].X + w2 * p.Uv[c].X), (float)(w0 * p.Uv[a].Y + w1 * p.Uv[b].Y + w2 * p.Uv[c].Y));
                Color ca = p.Colors[a], cb = p.Colors[b], cc = p.Colors[c];
                colours[i * 4 + k] = new Color((float)(w0 * ca.R + w1 * cb.R + w2 * cc.R), (float)(w0 * ca.G + w1 * cb.G + w2 * cc.G), (float)(w0 * ca.B + w1 * cb.B + w2 * cc.B), (float)(w0 * ca.A + w1 * cb.A + w2 * cc.A));
            }
            int o = i * 4; indices[i * 6] = o; indices[i * 6 + 1] = o + 1; indices[i * 6 + 2] = o + 2; indices[i * 6 + 3] = o + 1; indices[i * 6 + 4] = o + 3; indices[i * 6 + 5] = o + 2;
        }
        RenderingServer.CanvasItemAddTriangleArray(item, indices, points, colours, uvs, texture: texture);
    }

    /// <summary>
    /// Whether a triangle covers the virtual pixel whose integer point is (<paramref name="x"/>, <paramref name="y"/>): the
    /// point is inside every edge, or on an edge that is a top edge (horizontal, the triangle below it) or a left edge (the
    /// triangle to its right). A triangle with no area covers nothing.
    /// </summary>
    public static bool Covers(Vector2 p0, Vector2 p1, Vector2 p2, int x, int y)
    {
        double area = (double)(p1.X - p0.X) * (p2.Y - p0.Y) - (double)(p2.X - p0.X) * (p1.Y - p0.Y);
        if (area == 0) return false;
        int sign = area > 0 ? 1 : -1;
        double Edge(Vector2 s, Vector2 e) => sign * ((double)(e.X - s.X) * (y - s.Y) - (double)(e.Y - s.Y) * (x - s.X));
        bool TopLeft(Vector2 s, Vector2 e) { double dy = (e.Y - s.Y) * sign, dx = (e.X - s.X) * sign; return dy < 0 || (dy == 0 && dx > 0); }
        double e0 = Edge(p1, p2), e1 = Edge(p2, p0), e2 = Edge(p0, p1);
        return !(e0 < 0 || e1 < 0 || e2 < 0 || (e0 == 0 && !TopLeft(p1, p2)) || (e1 == 0 && !TopLeft(p2, p0)) || (e2 == 0 && !TopLeft(p0, p1)));
    }

    /// <summary>The covered virtual pixels of a triangle as runs (row, first x, last x).</summary>
    public static List<(int Y, int X0, int X1)> Spans(Vector2 p0, Vector2 p1, Vector2 p2)
    {
        var spans = new List<(int, int, int)>();
        int top = (int)Math.Ceiling(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y))), bottom = (int)Math.Floor(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y)));
        int left = (int)Math.Ceiling(Math.Min(p0.X, Math.Min(p1.X, p2.X))), right = (int)Math.Floor(Math.Max(p0.X, Math.Max(p1.X, p2.X)));
        for (int y = top; y <= bottom; y++)
        {
            int start = int.MinValue;
            for (int x = left; x <= right + 1; x++)
            {
                bool inside = x <= right && Covers(p0, p1, p2, x, y);
                if (inside && start == int.MinValue) start = x;
                else if (!inside && start != int.MinValue) { spans.Add((y, start, x - 1)); start = int.MinValue; }
            }
        }
        return spans;
    }

    public override void _ExitTree() { foreach (var rid in _runs) RenderingServer.FreeRid(rid); _runs.Clear(); _white?.Dispose(); _white = null; }
}
