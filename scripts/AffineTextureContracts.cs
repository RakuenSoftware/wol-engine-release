using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;

/// <summary>
/// PlayStation texture addressing (FieldScene.SetAffineTextures, FieldSceneAffineTextures). Headless: a negative or one-sided
/// grid is refused, a grid draws every model view through the override carrying the addressing, zero gives the surfaces back.
/// Rendered: textured triangles and quads taken from a console's own GPU packets (screen corners and texel coordinates of a
/// field frame's polygons, including large ones reaching far past the screen) are placed at those screen corners, each moved
/// by a fraction of a pixel right and down (truncated away again) and at a different view depth, textured with a picture whose every texel shows its own coordinates, and drawn as models
/// (by the depth test, and ordered), and as screen polygons, at the grid's own size and at three times it. Every grid pixel
/// whose whole square lies inside one triangle and whose exact coordinate lies more than 1/512 texel from a texel edge
/// ("settled") must show the texel a software PlayStation rasteriser (<see cref="Rasterise"/>) gives it; all pixels are
/// reported; with the addressing off the perspective-correct sampling does not match (reported, and required to differ).
/// </summary>
public static class AffineTextureContracts
{
    private const int GridWidth = 320, GridHeight = 224;

    /// <summary>A field frame's textured polygons (GP0 2Ch / 24h packets: x, y, u, v per corner, in the packet's order).</summary>
    private static readonly int[][] Packets =
    [
        [85,190,145,119, 60,190,164,119, 85,221,145,142, 60,221,164,142],
        [99,34,32,128, 99,7,63,128, 126,34,32,159, 126,7,63,159],
        [268,188,126,64, 202,169,126,126, 353,176,64,64, 282,159,64,126],
        [353,176,0,190, 282,159,46,190, 356,89,0,114, 283,82,46,114],
        [356,89,0,114, 283,82,46,114, 376,12,0,48, 320,13,46,48],
        [169,256,64,64, 110,228,64,126, 268,188,126,64, 202,169,126,126],
        [307,74,110,40, 308,35,110,27, 335,77,80,40, 336,35,80,27],
        [444,196,64,64, 268,188,126,126, 353,176,64,126],
        [51,218,85,169, 2,192,85,252, 169,256,0,169, 110,228,0,252],
        [2,192,64,128, -141,190,126,173, -148,184,126,190],
        [353,269,126,64, 169,256,64,126, 268,188,126,126],
        [353,269,126,64, 268,188,126,126, 444,196,64,64],
        [18,203,115,59, 8,200,111,58, 17,149,115,16, 7,150,110,17],
        [-92,239,167,169, -124,207,167,252, 51,218,85,169, 2,192,85,252],
        [289,-26,32,128, 308,10,63,128, 254,-7,32,159, 272,29,63,159],
        [-47,283,167,82, -92,239,167,169, 116,254,85,82, 51,218,85,169],
        [80,252,105,37, 79,174,105,14, 86,256,110,37, 85,176,110,14],
        [92,217,100,56, 173,257,97,11, 92,225,104,56, 173,266,101,11],
        [92,190,85,56, 173,224,86,11, 92,198,90,56, 173,234,89,11],
        [98,276,64,128, 107,183,95,128, 209,286,64,159, 217,193,95,159],
        [186,177,64,128, 233,254,95,128, 94,233,64,159, 142,310,95,159],
        [224,167,64,128, 265,261,95,128, 112,217,64,159, 153,310,95,159],
        // Large polygons far past the screen edges (a backdrop shell's), minified and magnified.
        [99,43,0,0, -172,45,255,0, 98,-134,0,255, -181,-150,255,255],
        [-300,-150,10,10, 620,-140,200,20, -280,340,30,240, 640,350,250,230],
        [35,47,3,7, 8,13,60,9, 99,12,31,62],
    ];

    /// <summary>Corner k of packet p stands at this view depth (varied, so perspective and screen-linear interpolation differ).</summary>
    private static float Depth(int packet, int corner) => 2f + 7f * ((packet * 5 + corner * 3) % 4) / 3f;

    /// <summary>The fraction of a grid pixel corner k of packet p is placed past its packet position along an axis (0 x, 1 y):
    /// the addressing truncates it away (the GTE's whole-pixel corners).</summary>
    private static float Fraction(int packet, int corner, int axis) => ((packet * 7 + corner * 3 + axis * 2) % 5) * .18f;

    private static ImageTexture CodedTexture()
    {
        // Texel (u, v): red (u mod 64) x 4 + 2, green (v mod 64) x 4 + 2, blue (u / 64 x 4 + v / 64) x 16 + 8.
        var data = new byte[256 * 256 * 4];
        for (int v = 0; v < 256; v++)
            for (int u = 0; u < 256; u++)
            {
                int at = (v * 256 + u) * 4;
                data[at] = (byte)((u & 63) * 4 + 2); data[at + 1] = (byte)((v & 63) * 4 + 2); data[at + 2] = (byte)(((u >> 6) * 4 + (v >> 6)) * 16 + 8); data[at + 3] = 255;
            }
        using var image = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, data);
        return ImageTexture.CreateFromImage(image);
    }

    private static (int U, int V)? Decode(Color c)
    {
        if (c.A < .5f) return null;
        int r = (int)Math.Round(c.R * 255), g = (int)Math.Round(c.G * 255), b = (int)Math.Round(c.B * 255);
        int high = (int)Math.Round((b - 8) / 16.0);
        if (high < 0 || high > 15) return null;
        return (((high >> 2) << 6) | Math.Clamp((int)Math.Round((r - 2) / 4.0), 0, 63), ((high & 3) << 6) | Math.Clamp((int)Math.Round((g - 2) / 4.0), 0, 63));
    }

    private static int Corners(int packet) => Packets[packet].Length / 4;

    /// <summary>A packet's corner in view space: its screen point (grid units, y down) at its depth, through a perspective
    /// camera at the origin looking down -z with vertical field of view <paramref name="fov"/> over the grid's aspect.</summary>
    private static Vector3 ViewPoint(int packet, int corner, float fov)
    {
        int[] p = Packets[packet]; float d = Depth(packet, corner), t = MathF.Tan(fov * MathF.PI / 360f);
        float nx = 2f * (p[corner * 4] + Fraction(packet, corner, 0)) / GridWidth - 1, ny = 1 - 2f * (p[corner * 4 + 1] + Fraction(packet, corner, 1)) / GridHeight;
        return new Vector3(nx * d * t * GridWidth / GridHeight, ny * d * t, -d);
    }

    private static Vector2 Uv(int packet, int corner) => new(Packets[packet][corner * 4 + 2] / 256f, Packets[packet][corner * 4 + 3] / 256f);

    private static Godot.Collections.Dictionary Document(float fov)
    {
        var models = new List<string>(); var objects = new List<string>();
        static string P(Vector3 v) => FormattableString.Invariant($"{v.X},{v.Y},{v.Z}");
        for (int packet = 0; packet < Packets.Length; packet++)
        {
            int[] order = Corners(packet) == 4 ? [0, 1, 2, 3, 2, 1] : [0, 1, 2];
            var c = new Vector3[4]; for (int k = 0; k < 4; k++) c[k] = ViewPoint(packet, Math.Min(k, Corners(packet) - 1), fov);
            string vertices = string.Join(",", Array.ConvertAll(order, i => P(c[i])));
            string uv = string.Join(",", Array.ConvertAll(order, i => FormattableString.Invariant($"{Uv(packet, i).X},{Uv(packet, i).Y}")));
            string corners = string.Join(",", Array.ConvertAll(order, _ => $"{P(c[0])},{P(c[1])},{P(c[2])},{P(c[3])}"));
            string colours = string.Join(",", Array.ConvertAll(order, _ => "1,1,1,1"));
            models.Add($"{{\"blocks\":[{{\"groups\":[{{\"texture\":\"coded\",\"unshaded\":true,\"vertices\":[{vertices}],\"uv\":[{uv}],\"colors\":[{colours}],\"order_corners\":[{corners}]}}]}}]}}");
            objects.Add($"{{\"id\":{packet},\"model\":{packet},\"position\":[0,0,0]}}");
        }
        return Json.ParseString($"{{\"schema\":1,\"presentation_hz\":30,\"walkmeshes\":[],\"models\":[{string.Join(",", models)}],\"objects\":[{string.Join(",", objects)}]}}").AsGodotDictionary();
    }

    /// <summary>
    /// A software PlayStation rasteriser's textured triangle (the frame oracle's: integer screen corners, each frame pixel
    /// sampled at its centre, the texture coordinate the screen-barycentric (affine) mix of the corners' texel coordinates,
    /// truncated to the texel). Gives per grid pixel whose whole square lies inside the triangle: (texel u, v) and the exact
    /// coordinate.
    /// </summary>
    private static void Rasterise((int X, int Y, int U, int V)[] t, Dictionary<(int, int), (int U, int V, double Eu, double Ev)> into)
    {
        var (a, b, c) = (t[0], t[1], t[2]);
        double area = (double)(b.X - a.X) * (c.Y - a.Y) - (double)(c.X - a.X) * (b.Y - a.Y);
        if (area == 0) return;
        bool Inside(double x, double y)
        {
            double w0 = ((b.X - x) * (c.Y - y) - (c.X - x) * (b.Y - y)) / area, w1 = ((c.X - x) * (a.Y - y) - (a.X - x) * (c.Y - y)) / area;
            return w0 >= 0 && w1 >= 0 && 1 - w0 - w1 >= 0;
        }
        int x0 = Math.Max(0, Math.Min(a.X, Math.Min(b.X, c.X))), x1 = Math.Min(GridWidth - 1, Math.Max(a.X, Math.Max(b.X, c.X)));
        int y0 = Math.Max(0, Math.Min(a.Y, Math.Min(b.Y, c.Y))), y1 = Math.Min(GridHeight - 1, Math.Max(a.Y, Math.Max(b.Y, c.Y)));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                if (!(Inside(x, y) && Inside(x + 1, y) && Inside(x, y + 1) && Inside(x + 1, y + 1))) continue;
                double px = x + .5, py = y + .5;
                double w0 = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area, w1 = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area, w2 = 1 - w0 - w1;
                double eu = w0 * a.U + w1 * b.U + w2 * c.U, ev = w0 * a.V + w1 * b.V + w2 * c.V;
                into[(x, y)] = ((int)eu, (int)ev, eu, ev);
            }
    }

    private static Dictionary<(int, int), (int U, int V, double Eu, double Ev)> Expected(int packet)
    {
        int[] p = Packets[packet]; var into = new Dictionary<(int, int), (int U, int V, double Eu, double Ev)>();
        (int, int, int, int) C(int k) => (p[k * 4], p[k * 4 + 1], p[k * 4 + 2], p[k * 4 + 3]);
        Rasterise([C(0), C(1), C(2)], into);
        if (Corners(packet) == 4) Rasterise([C(1), C(2), C(3)], into);
        return into;
    }

    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using var document = Document(60); using var textures = new Godot.Collections.Dictionary { ["coded"] = CodedTexture() };
            if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("The affine fixture did not load.");
            if (field.SetAffineTextures(new Vector2I(-1, 4)) != Error.InvalidParameter || field.SetAffineTextures(new Vector2I(0, 4)) != Error.InvalidParameter || field.AffineTextureGrid != Vector2I.Zero)
                throw new InvalidOperationException("A negative or one-sided grid was taken.");
            var view = (MeshInstance3D)field.Actors["0"].GetChild(0);
            if (field.SetAffineTextures(new Vector2I(GridWidth, GridHeight)) != Error.Ok || field.AffineTextureGrid != new Vector2I(GridWidth, GridHeight)) throw new InvalidOperationException("The grid was refused.");
            if (view.GetSurfaceOverrideMaterial(0) is not ShaderMaterial addressed || !addressed.Shader.Code.Contains("wol_affine_uv") || !addressed.Shader.Code.Contains("textureLod(texture_albedo, wol_uv, 0.0)"))
                throw new InvalidOperationException("A model surface does not draw the addressing override.");
            bool display = Wol.Engine.Display.DisplaySpace.Active;
            if (field.SetAffineTextures(Vector2I.Zero) != Error.Ok || (display ? view.GetSurfaceOverrideMaterial(0) != addressed : view.GetSurfaceOverrideMaterial(0) != null))
                throw new InvalidOperationException("Turning the addressing off did not give the surface back.");
            GD.Print("WOL_AFFINE_TEXTURE_CONTRACTS_PASS refused_invalid=1 override=1 released=1");
        }
        finally { field.QueueFree(); }
    }

    public static async Task RunRendered(Node host)
    {
        const float fov = 60;
        var table = new OrderingTable(64, 341 / 4096f, 1 / 16f, 1 / 4f, 4, 16 / 64f, new Rect2(-7.4f, -8.2f, 12.8f, 18.4f), 32767);
        var report = new List<string>(); string failure = "";
        foreach (int scale in new[] { 1, 3 })
        {
            var viewport = new SubViewport { Size = new(GridWidth * scale, GridHeight * scale), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
            try
            {
                var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
                var coded = CodedTexture();
                using (var document = Document(fov)) using (var textures = new Godot.Collections.Dictionary { ["coded"] = coded })
                    if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("The affine fixture did not load.");
                field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.KeepAspect = Camera3D.KeepAspectEnum.Height; field.Camera.Fov = fov;
                field.Camera.Transform = Transform3D.Identity; field.Camera.Near = .05f; field.Camera.Far = 100; field.Camera.Current = true;
                async Task<Image> Draw()
                {
                    await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    return viewport.GetTexture().GetImage();
                }
                // Every packet alone, in each way of drawing; counts of compared pixels and of those showing another texel.
                async Task<(int Compared, int Wrong, int Settled, int SettledWrong, string First)> Pass(string how)
                {
                    int compared = 0, wrong = 0; string first = ""; var near = new int[4]; int settledCount = 0, settledWrong = 0;
                    for (int packet = 0; packet < Packets.Length; packet++)
                    {
                        if (how == "screen")
                        {
                            if (field.ScreenLayer == null) field.CreateScreenLayer();
                            foreach (var (_, actor) in field.Actors) actor.Visible = false;
                            var corners = new Vector2[Corners(packet)]; var uv = new Vector2[corners.Length]; var colours = new Color[corners.Length];
                            for (int k = 0; k < corners.Length; k++) { corners[k] = field.DialogueLayer.GetGlobalTransformWithCanvas().AffineInverse() * (new Vector2(Packets[packet][k * 4] + Fraction(packet, k, 0), Packets[packet][k * 4 + 1] + Fraction(packet, k, 1)) * scale); uv[k] = Uv(packet, k); colours[k] = Colors.White; }
                            if (field.ShowScreenPolygons("packet", [new ScreenPolygon(coded, corners, uv, colours, Depth(packet, 0))]) != Error.Ok) throw new InvalidOperationException("A screen polygon was refused.");
                        }
                        else foreach (var (id, actor) in field.Actors) actor.Visible = id == packet.ToString();
                        using var drawn = await Draw();
                        foreach (var ((x, y), (u, v, eu, ev)) in Expected(packet))
                        {
                            compared++;
                            var shown = Decode(drawn.GetPixel(x * scale + scale / 2, y * scale + scale / 2));
                            // Settled: more than 1/512 texel from a texel edge (nearer, the rounding of the arithmetic decides).
                            double edgeU = Math.Abs(eu - Math.Round(eu)), edgeV = Math.Abs(ev - Math.Round(ev));
                            bool settled = (int)Math.Floor(eu) == u && (int)Math.Floor(ev) == v && edgeU > 1 / 512.0 && edgeV > 1 / 512.0;
                            if (settled) settledCount++;
                            if (shown == (u, v)) continue;
                            if (settled && settledWrong++ == 0) first = $"packet {packet} pixel ({x},{y}) shows {shown?.ToString() ?? "nothing"}, the rasteriser ({u},{v})";
                            double edge = Math.Min(Math.Abs(eu - Math.Round(eu)), Math.Abs(ev - Math.Round(ev)));
                            int bucket = edge < 1 / 256.0 ? 0 : edge < 1 / 64.0 ? 1 : edge < 1 / 16.0 ? 2 : 3; near[bucket]++;
                            wrong++;
                            if (OS.HasEnvironment("WOL_AFFINE_DEBUG") && wrong < 40) GD.Print(FormattableString.Invariant($"AFFINE_DIFF {how} x{scale} packet {packet} ({x},{y}) shown {shown} gpu ({u},{v}) exact ({eu:F4},{ev:F4})"));
                        }
                    }
                    field.HideScreenPolygons("packet");
                    GD.Print($"AFFINE_PASS x{scale} {how} affine={field.AffineTextureGrid != Vector2I.Zero} ordered={field.OrderingTable != null} wrong={wrong}/{compared} edge<1/256:{near[0]} <1/64:{near[1]} <1/16:{near[2]} more:{near[3]} settled_wrong={settledWrong}/{settledCount}");
                    return (compared, wrong, settledCount, settledWrong, first);
                }
                var results = new Dictionary<string, (int Compared, int Wrong, int Settled, int SettledWrong, string First)>();
                foreach (var affine in new[] { false, true })
                {
                    if (field.SetAffineTextures(affine ? new Vector2I(GridWidth, GridHeight) : Vector2I.Zero) != Error.Ok) throw new InvalidOperationException("The grid was refused.");
                    if (field.SetOrderingTable(null) != Error.Ok) throw new InvalidOperationException("The table was not cleared.");
                    foreach (var (id, _) in field.Actors) field.SetModelOrder(id, ModelOrder.Depth);
                    results[(affine ? "affine" : "perspective") + "/depth"] = await Pass("models");
                    if (field.SetOrderingTable(table) != Error.Ok) throw new InvalidOperationException("The table was refused.");
                    foreach (var (id, _) in field.Actors) if (field.SetModelOrder(id, ModelOrder.Average) != Error.Ok) throw new InvalidOperationException($"Actor {id}'s rule was refused.");
                    results[(affine ? "affine" : "perspective") + "/ordered"] = await Pass("models");
                    results[(affine ? "affine" : "perspective") + "/screen"] = await Pass("screen");
                }
                foreach (var (name, r) in results) report.Add($"x{scale}:{name}:settled_differ={r.SettledWrong}/{r.Settled}:all_differ={r.Wrong}/{r.Compared}");
                foreach (var name in new[] { "affine/depth", "affine/ordered", "affine/screen" })
                    if (results[name].Settled < 90000 || results[name].SettledWrong != 0) failure += $"At x{scale} the {name} drawing does not address the rasteriser's texels: {results[name].SettledWrong} of {results[name].Settled} settled pixels differ, first {results[name].First}. ";
                if (results["perspective/depth"].SettledWrong == 0) failure += $"At x{scale} perspective-correct sampling matched the rasteriser everywhere: the fixture does not tell them apart. ";
            }
            finally { viewport.QueueFree(); }
        }
        if (failure != "") throw new InvalidOperationException(failure);
        GD.Print("WOL_AFFINE_TEXTURE_RENDERED_PASS " + string.Join(" ", report));
    }
}
