using System;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;

/// <summary>Screen polygons at a view depth (FieldScene.ShowScreenPolygons): invalid polygons are rejected without changing
/// what is shown, and corners stand where a perspective or offset frustum camera shows their screen point at the depth
/// (headless) and stay there when the camera moves after they were shown (they ride on the camera); a full-screen polygon nearer than an opaque box covers it, one farther than the box is hidden
/// where the box stands and shows around it, a quad's two triangles cover its whole rectangle, and a hidden key draws
/// nothing (rendered).</summary>
public static class ScreenPolygonContracts
{
    private static readonly Color Green = new(0, 1, 0);

    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using (var document = Json.ParseString("{\"schema\":1,\"models\":[],\"objects\":[],\"walkmeshes\":[]}").AsGodotDictionary())
            using (var textures = new Godot.Collections.Dictionary())
                if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("Cannot load the screen polygon fixture.");
            Vector2[] corners = [new(0, 0), new(10, 0), new(0, 10), new(10, 10)];
            Color[] colours = [Green, Green, Green, Green];
            ScreenPolygon Quad(float depth) => new(null, corners, [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], colours, depth);
            if (field.ShowScreenPolygons("p", [Quad(4)]) != Error.Ok) throw new InvalidOperationException("A valid screen polygon was refused.");
            int rejected = 0;
            foreach (var bad in new[] { Quad(0), Quad(float.NaN), Quad(4) with { Corners = [Vector2.Zero, Vector2.One] }, Quad(4) with { Uv = [Vector2.Zero] }, Quad(4) with { Blend = (CanvasItemMaterial.BlendModeEnum)7 }, Quad(4) with { Colors = [Green, Green, Green, new Color(float.NaN, 0, 0)] } })
                if (field.ShowScreenPolygons("p", [Quad(4), bad]) == Error.InvalidData) rejected++;
            if (rejected != 6 || field.ShowScreenPolygons("", [Quad(4)]) != Error.InvalidParameter) throw new InvalidOperationException($"Invalid screen polygons were accepted ({rejected} of 6 refused).");
            // Placement: each corner stands where the camera's own projection shows the screen point, at the asked view depth,
            // for a perspective camera and a frustum camera with an offset (ProjectPosition treats a frustum as symmetric).
            int placed = 0;
            void Placed(string name)
            {
                var placement = new FieldScene.ScreenDepthPlacement(field.Camera); var size = field.Camera.GetViewport().GetVisibleRect().Size;
                foreach (var point in new[] { new Vector2(0, 0), size / 2, new Vector2(size.X * .8f, size.Y * .3f), size })
                    foreach (float depth in new[] { .5f, 4f, 37f })
                    {
                        var at = placement.At(point, depth); var back = field.Camera.UnprojectPosition(at);
                        float viewDepth = -(field.Camera.GetCameraTransform().AffineInverse() * at).Z;
                        if (back.DistanceTo(point) > .01f * Math.Max(1, size.X / 64) || Math.Abs(viewDepth - depth) > 1e-3f * depth) throw new InvalidOperationException($"A {name} camera's screen point {point} at depth {depth} was placed at {at}, seen at {back} depth {viewDepth}.");
                        placed++;
                    }
            }
            field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.Fov = 40; field.Camera.Position = new(1, 2, 10); field.Camera.LookAt(Vector3.Zero);
            Placed("perspective");
            field.Camera.SetFrustum(.0219f, new Vector2(0, .0051f), .05f, 2000);
            Placed("frustum");
            // The polygons ride on the camera: shown, then the camera moves (as the presentation moves it after the tick, or
            // between ticks), every corner still stands at its screen point and at its depth.
            field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.Fov = 40; field.Camera.Position = new(1, 2, 10); field.Camera.LookAt(Vector3.Zero);
            var toViewport = field.DialogueLayer.GetGlobalTransformWithCanvas();
            Vector2[] riding = [new(20, 30), new(120, 30), new(20, 90), new(120, 90)];
            if (field.ShowScreenPolygons("ride", [new ScreenPolygon(null, riding, [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], colours, 6)]) != Error.Ok) throw new InvalidOperationException("Cannot show the riding polygon.");
            field.Camera.Position = new(-3, 1, 7); field.Camera.LookAt(new(1, 0, -2));
            MeshInstance3D? instance = null;
            foreach (var child in field.Camera.GetChildren()) if (child is MeshInstance3D { Mesh: ImmediateMesh } found && found.Mesh.GetSurfaceCount() > 0) instance = found;
            if (instance == null) throw new InvalidOperationException("The screen polygons are not on the camera.");
            var vertices = instance.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] order = [0, 1, 2, 1, 3, 2]; int ridden = 0;
            for (int k = 0; k < vertices.Length; k++)
            {
                var world = instance.GlobalTransform * vertices[k]; var expected = toViewport * riding[order[k]];
                var seen = field.Camera.UnprojectPosition(world); float viewDepth = -(field.Camera.GetCameraTransform().AffineInverse() * world).Z;
                if (seen.DistanceTo(expected) > .05f || Math.Abs(viewDepth - 6) > 1e-3f) throw new InvalidOperationException($"After the camera moved, corner {order[k]} stands at {seen} depth {viewDepth}, not at {expected} depth 6.");
                ridden++;
            }
            field.HideScreenPolygons("ride");
            // More runs than one mesh holds (600 polygons alternating two textures): every run is drawn, spread over three
            // meshes, the extra meshes hidden again when the key shows fewer.
            using var dark = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); using var light = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); light.Fill(Colors.White);
            var textureA = ImageTexture.CreateFromImage(dark); var textureB = ImageTexture.CreateFromImage(light);
            var many = new ScreenPolygon[600]; for (int n = 0; n < many.Length; n++) many[n] = Quad(4) with { Texture = n % 2 == 0 ? textureA : textureB };
            int before = field.Camera.GetChildCount();
            if (field.ShowScreenPolygons("runs", many) != Error.Ok) throw new InvalidOperationException("600 runs were refused.");
            int Surfaces() { int total = 0, shown = 0; for (int c = before; c < field.Camera.GetChildCount(); c++) if (field.Camera.GetChild(c) is MeshInstance3D { Visible: true, Mesh: ImmediateMesh made }) { total += made.GetSurfaceCount(); shown++; } return total * 10 + shown; }
            int spread = Surfaces();
            if (field.ShowScreenPolygons("runs", [Quad(4)]) != Error.Ok) throw new InvalidOperationException("One run was refused.");
            int single = Surfaces();
            if (spread != 6003 || single != 11) throw new InvalidOperationException($"600 runs were not drawn over three meshes ({spread / 10} surfaces in {spread % 10}), or one run left them shown ({single / 10} in {single % 10}).");
            field.HideScreenPolygons("runs");
            // A run of polygons keeps one material: the same picture and blend are drawn in one surface, and a polygon
            // that asks to be sampled another way is drawn in its own.
            if (field.ShowScreenPolygons("filters", [Quad(4) with { Texture = textureA }, Quad(4) with { Texture = textureA, Smooth = true }]) != Error.Ok) throw new InvalidOperationException("The filtered polygons were refused.");
            int filtered = Surfaces();
            if (filtered != 21) throw new InvalidOperationException($"Two polygons of one picture, one of them sampled bilinearly, were not drawn in two surfaces ({filtered / 10} surfaces in {filtered % 10}).");
            if (field.ShowScreenPolygons("filters", [Quad(4) with { Texture = textureA, Smooth = true }, Quad(4) with { Texture = textureA, Smooth = true }]) != Error.Ok) throw new InvalidOperationException("The filtered polygons were refused.");
            int one = Surfaces();
            if (one != 11) throw new InvalidOperationException($"Two polygons of one picture, both sampled bilinearly, were not drawn in one surface ({one / 10} surfaces in {one % 10}).");
            field.HideScreenPolygons("filters");
            GD.Print($"WOL_SCREEN_POLYGON_CONTRACTS_PASS rejected={rejected} empty_key=1 placed={placed} ride_camera={ridden} runs_spread=1 filters_split=1");
        }
        finally { field.QueueFree(); }
    }

    public static async Task RunRendered(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using (var document = Json.ParseString("{\"schema\":1,\"models\":[],\"objects\":[],\"walkmeshes\":[]}").AsGodotDictionary())
            using (var textures = new Godot.Collections.Dictionary())
                if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("Cannot load the screen polygon fixture.");
            field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.Fov = 40; field.Camera.Position = new(0, 0, 10); field.Camera.LookAt(Vector3.Zero); field.Camera.Current = true;
            // An opaque red box 2 wide at the origin: its front face 9 units from the camera, covering the view's centre only.
            var box = new MeshInstance3D { Mesh = new BoxMesh { Size = new(2, 2, 2) }, MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1, 0, 0) } };
            field.Geometry.AddChild(box);
            field.CreateScreenLayer();
            var toLayer = field.DialogueLayer.GetGlobalTransformWithCanvas().AffineInverse();
            Vector2[] corners = [toLayer * new Vector2(0, 0), toLayer * new Vector2(64, 0), toLayer * new Vector2(0, 64), toLayer * new Vector2(64, 64)];
            ScreenPolygon Screen(float depth) => new(null, corners, [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], [Green, Green, Green, Green], depth);
            async Task<(Color Centre, Color Edge)> Draw()
            {
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var drawn = viewport.GetTexture().GetImage(); return (drawn.GetPixel(32, 32), drawn.GetPixel(3, 60));
            }
            bool Is(Color colour, Color expected) => Math.Abs(colour.R - expected.R) < .1f && Math.Abs(colour.G - expected.G) < .1f && Math.Abs(colour.B - expected.B) < .1f && colour.A > .5f;
            if (field.ShowScreenPolygons("p", [Screen(5)]) != Error.Ok) throw new InvalidOperationException("Cannot show the near polygon.");
            var near = await Draw();
            if (!Is(near.Centre, Green) || !Is(near.Edge, Green)) throw new InvalidOperationException($"A polygon nearer than the box did not cover the view: {near}.");
            if (field.ShowScreenPolygons("p", [Screen(20)]) != Error.Ok) throw new InvalidOperationException("Cannot show the far polygon.");
            var far = await Draw();
            if (!Is(far.Centre, new Color(1, 0, 0)) || !Is(far.Edge, Green)) throw new InvalidOperationException($"A polygon behind the box was not hidden by it alone: {far}.");
            field.HideScreenPolygons("p");
            var hidden = await Draw();
            if (!Is(hidden.Centre, new Color(1, 0, 0)) || hidden.Edge.A > .1f) throw new InvalidOperationException($"A hidden polygon still drew: {hidden}.");
            // A frustum camera with an offset: a small quad at the viewport's corner region, nearer than the box, shows there and
            // nowhere else.
            field.Camera.SetFrustum(.05f, new Vector2(0, .01f), .05f, 100);
            Vector2[] small = [toLayer * new Vector2(4, 4), toLayer * new Vector2(14, 4), toLayer * new Vector2(4, 14), toLayer * new Vector2(14, 14)];
            if (field.ShowScreenPolygons("p", [new ScreenPolygon(null, small, [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], [Green, Green, Green, Green], 5)]) != Error.Ok) throw new InvalidOperationException("Cannot show the frustum polygon.");
            await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using (var drawn = viewport.GetTexture().GetImage())
                if (!Is(drawn.GetPixel(9, 9), Green) || Is(drawn.GetPixel(32, 32), Green) || Is(drawn.GetPixel(20, 20), Green)) throw new InvalidOperationException($"An offset frustum camera's polygon was not drawn at its screen place: {drawn.GetPixel(9, 9)} {drawn.GetPixel(20, 20)} {drawn.GetPixel(32, 32)}.");
            // Colours above 1 modulate the texel past its own value (the console's texel x colour / 128 reaches nearly 2x),
            // the result clamped per channel; colours at or below 1 keep their value; alpha stays the blend's.
            field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.Fov = 40;
            using var greyImage = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); greyImage.Fill(new Color(64 / 255f, 128 / 255f, 192 / 255f));
            var grey = ImageTexture.CreateFromImage(greyImage);
            async Task<Color> Modulated(Texture2D? texture, Color colour)
            {
                if (field.ShowScreenPolygons("p", [new ScreenPolygon(texture, corners, [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], [colour, colour, colour, colour], 5)]) != Error.Ok) throw new InvalidOperationException("Cannot show the colour polygon.");
                return (await Draw()).Edge;
            }
            bool Near(Color c, float r, float g, float b) => Math.Abs(c.R - r) < .02f && Math.Abs(c.G - g) < .02f && Math.Abs(c.B - b) < .02f;
            var over = await Modulated(grey, new Color(1.5f, 1.5f, 1.5f));
            if (!Near(over, 96 / 255f, 192 / 255f, 1)) throw new InvalidOperationException($"A colour of 1.5 on texels (64, 128, 192) drew {over}, not (96, 192, 255).");
            var two = await Modulated(grey, new Color(255 / 128f, 1, .5f));
            if (!Near(two, 64 / 255f * 255 / 128f, 128 / 255f, 96 / 255f)) throw new InvalidOperationException($"Colours (1.99, 1, .5) on texels (64, 128, 192) drew {two}.");
            var flat = await Modulated(null, new Color(.5f, 1, .25f));
            if (!Near(flat, .5f, 1, .25f)) throw new InvalidOperationException($"An untextured colour (.5, 1, .25) drew {flat}.");
            var bright = await Modulated(null, new Color(1.6f, .2f, 1));
            if (!Near(bright, 1, .2f, 1)) throw new InvalidOperationException($"An untextured colour (1.6, .2, 1) drew {bright}, not clamped to (1, .2, 1).");
            // A picture sampled as the polygon asks: nearest by default, bilinear where it asks for it, as a console's
            // effects do. Two texels side by side, red then green: nearest shows the texel the point falls in, bilinear
            // shows the two mixed where the point lies between them.
            using var pairImage = Image.CreateEmpty(2, 1, false, Image.Format.Rgba8);
            pairImage.SetPixel(0, 0, new Color(1, 0, 0)); pairImage.SetPixel(1, 0, new Color(0, 1, 0));
            var pair = ImageTexture.CreateFromImage(pairImage);
            Vector2[] pictureUv = [Vector2.Zero, new Vector2(1, 0), new Vector2(0, 1), Vector2.One];
            async Task<Color> Sampled(bool smooth)
            {
                if (field.ShowScreenPolygons("p", [new ScreenPolygon(pair, corners, pictureUv, [Colors.White, Colors.White, Colors.White, Colors.White], 5, CanvasItemMaterial.BlendModeEnum.Mix, smooth)]) != Error.Ok) throw new InvalidOperationException("Cannot show the sampled polygon.");
                return (await Draw()).Centre;
            }
            var nearest = await Sampled(false);
            if (Math.Abs(nearest.R) > .1f || Math.Abs(nearest.G - 1) > .1f) throw new InvalidOperationException($"A nearest-sampled picture drew {nearest} between its texels, not the texel there.");
            var bilinear = await Sampled(true);
            if (Math.Abs(bilinear.R - .5f) > .15f || Math.Abs(bilinear.G - .5f) > .15f) throw new InvalidOperationException($"A bilinear-sampled picture drew {bilinear} between its texels, not the two mixed.");
            field.HideScreenPolygons("p");
            GD.Print("WOL_SCREEN_POLYGON_DEPTH_CONTRACTS_PASS near_covers=1 far_hidden=1 far_shows_around=1 quad_split=1 hidden=1 frustum_offset=1 colour_above_one=1 colour_clamped=1 sampled_nearest=1 sampled_bilinear=1");
        }
        finally { viewport.QueueFree(); }
    }
}
