using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.Display;
using Wol.Engine.World;

namespace Wol.Engine.Contracts;

/// <summary>Display-space blending (<see cref="DisplaySpace"/>), rendered under every renderer with the same expectations (the
/// display values a console's frame buffer or the Compatibility renderer's 8-bit target holds): a field's 3D draws add, subtract
/// and mix display values (64 + 64 = 128, 128 - 64 = 64, half of 255 over 0 = 128; linear-light blending gives 90, 114 and 188),
/// a texel times a vertex colour is the product of display values (200 x 0.5 = 100; linear: 146), the clear colour and an
/// opaque colour arrive unchanged through the environment's decode, a screen-drawn piece adds its texel times colour (200 x
/// 64 / 128 on 64 = 164; linear: 117), the window's canvas blends display values (64 + 64 = 128), and a window fill
/// subtracted on the canvas from the window's 3D picture darkens it as retail's does (200 - 128 = 72; linear: 160). The settings: no HDR 2D canvas where display space is active, HDR output still requested where it is offered, the
/// highlight headroom 1.</summary>
public partial class DisplaySpaceContracts : Node
{
    public override async void _Ready()
    {
        try
        {
            DisplaySpace.Enabled = true;
            var settings = new DisplaySettings(); AddChild(settings); settings.SetProcess(false); settings.UpdateHdrOutput();
            bool modern = DisplaySpace.Modern, offered = DisplayServer.GetName() != "headless" && DisplayServer.HasFeature(DisplayServer.Feature.HdrOutput);
            if ((DisplaySpace.Active != modern || GetWindow().UseHdr2D || GetWindow().HdrOutputRequested != (modern && offered && settings.HdrEnabled) || settings.HdrHeadroom != 1))
                throw new InvalidOperationException($"Display-space settings: active {DisplaySpace.Active}, HDR 2D {GetWindow().UseHdr2D}, requested {GetWindow().HdrOutputRequested}, headroom {settings.HdrHeadroom}.");
            GD.Print("WOL_DISPLAY_SPACE_SETTINGS_PASS active=", DisplaySpace.Active, " hdr_2d=0 hdr_requested_where_offered=1 headroom=1");
            if (DisplayServer.GetName() == "headless") { GetTree().Quit(); return; }
            var results = new System.Collections.Generic.List<string>(); var failures = new System.Collections.Generic.List<string>();
            async Task Case(string name, int clear, string group, int expected, Image? texel = null, Action<FieldScene>? extra = null)
            {
                int got = await Draw(clear, group, texel, extra);
                results.Add($"{name}={got}");
                if (Math.Abs(got - expected) > 1) failures.Add($"{name}: expected {expected}, drew {got}");
            }
            await Case("add", 64, Quad("add", 64 / 255f, 1), 128);
            await Case("subtract", 128, Quad("subtract", 64 / 255f, 1), 64);
            await Case("mix", 0, Quad("mix", 1, .5f), 128);
            await Case("clear", 24, "", 24);
            await Case("opaque", 0, Quad("opaque", 40 / 255f, 1), 40);
            using (var picture = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8))
            {
                picture.Fill(Color.Color8(200, 200, 200));
                await Case("texel_times_colour", 0, Quad("opaque", .5f, 1, "t"), 100, picture);
            }
            // Camera-facing model surfaces must use the same display-space texel/blend path as ordinary model surfaces.
            using (var picture = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8))
            {
                picture.Fill(Color.Color8(64, 64, 64));
                foreach (string billboard in new[] { "y", "full" })
                    await Case("billboard_" + billboard + "_add", 64,
                        Quad("add", 1, 1, "t").Replace("\"unshaded\":true", "\"unshaded\":true,\"billboard\":\"" + billboard + "\""), 128, picture);
            }
            // A consumer retains its field while a battle owns the tree, then reattaches the same field. Its display
            // watcher must resume for newly added views on every return without adding another persistent exit callback.
            {
                var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; AddChild(viewport);
                var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
                using var document = Json.ParseString("""{"schema":1,"walkmeshes":[],"models":[],"objects":[]}""").AsGodotDictionary();
                if (field.LoadField(document, new Godot.Collections.Dictionary()) != Error.Ok || field.SetScreenBackground(Color.Color8(64, 64, 64)) != Error.Ok)
                    throw new InvalidOperationException("The retained field fixture did not load.");
                field.Camera.Position = Vector3.Zero; field.Camera.SetOrthogonal(4, .05f, 100);
                using var picture = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
                picture.Fill(Color.Color8(64, 64, 64)); var texture = ImageTexture.CreateFromImage(picture);
                int exits = 0; field.TreeExiting += () => exits++;
                for (int visit = 0; visit < 3; visit++)
                {
                    if (visit != 0)
                    {
                        viewport.RemoveChild(field);
                        if (field.GetSignalConnectionList(Node.SignalName.TreeExiting).Count != 1)
                            throw new InvalidOperationException("A detached field retained a display exit callback beside its consumer's callback.");
                        viewport.AddChild(field);
                    }
                    field.Camera.Current = true; field.SetOrderingTable(null);
                    var view = new MeshInstance3D
                    {
                        Mesh = new QuadMesh { Size = new(20, 20) }, Position = new(0, 0, -5),
                        MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoTexture = texture,
                            CullMode = BaseMaterial3D.CullModeEnum.Disabled }
                    };
                    field.AddChild(view); field.SetOrderingTable(null);
                    if (DisplaySpace.Active && view.MaterialOverride is not ShaderMaterial)
                        throw new InvalidOperationException($"A new display view was not bound after field return {visit}.");
                    for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                    using var shown = viewport.GetTexture().GetImage();
                    int got = shown.GetPixel(32, 32).R8; results.Add($"retained_field_{visit}={got}");
                    if (Math.Abs(got - 128) > 1) failures.Add($"field visit {visit}: a new billboard added {got}, not 128");
                    field.RemoveChild(view); view.Free();
                }
                viewport.RemoveChild(field); field.Free(); viewport.QueueFree();
                if (exits != 3) throw new InvalidOperationException($"The retained field exited {exits} times, not 3.");
                GD.Print("WOL_DISPLAY_SPACE_RETAINED_FIELD_PASS visits=3 exits=3 fresh_billboards=3");
            }
            // A running field replaces a model's mesh before preparing its appearance and scrolling its texture.
            // The old affine/display/depth-cue overrides belong to the old mesh, including when its replacement has
            // the same surface count. Releasing them after changing Mesh cannot restore their original bindings.
            for (int variant = 0; variant < 4; variant++)
            {
                int cued = variant & 1;
                var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = false, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; AddChild(viewport);
                var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
                string oldGroup = Quad("opaque", 64 / 255f, 1, "page").Replace("\"uv\":[0,0, 1,0, 0,1, 1,1, 0,1, 1,0]", "\"uv\":[0.25,0.25, 0.75,0.25, 0.25,0.75, 0.75,0.75, 0.25,0.75, 0.75,0.25]");
                string newGroup = Quad("opaque", 128 / 255f, 1, "page").Replace("\"uv\":[0,0, 1,0, 0,1, 1,1, 0,1, 1,0]", "\"uv\":[0.25,0.25, 0.75,0.25, 0.25,0.75, 0.75,0.75, 0.25,0.75, 0.75,0.25]");
                if (cued != 0) { oldGroup = oldGroup.Replace("\"unshaded\":true", "\"unshaded\":true,\"depth_cue\":true"); newGroup = newGroup.Replace("\"unshaded\":true", "\"unshaded\":true,\"depth_cue\":true"); }
                using var document = Json.ParseString($$"""{"schema":1,"walkmeshes":[],"models":[{"blocks":[{"groups":[{{oldGroup}}]}]},{"blocks":[{"groups":[{{newGroup}}]}]}],"objects":[{"id":0,"model":0,"position":[0,0,0]}]}""").AsGodotDictionary();
                using var page = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); page.Fill(Colors.White);
                using var textures = new Godot.Collections.Dictionary { ["page"] = ImageTexture.CreateFromImage(page) };
                if (field.LoadField(document, textures) != Error.Ok || field.SetAffineTextures(new(320, 240)) != Error.Ok) throw new InvalidOperationException("The replacement fixture did not load with affine textures.");
                if (cued != 0 && field.SetModelDepthCue(new ModelDepthCue(new Color(.25f, .25f, .25f), new Color(.25f, .25f, .25f), 0, 0)) != Error.Ok) throw new InvalidOperationException("The replacement fixture refused depth cue.");
                field.Camera.Position = Vector3.Zero; field.Camera.SetOrthogonal(4, .05f, 100); field.Camera.Current = true;
                for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                var view = (ModelInstance)field.Actors["0"].GetChild(0);
                if (view.GetSurfaceOverrideMaterial(0) is not ShaderMaterial) throw new InvalidOperationException("The replacement fixture did not bind its live shader override.");
                using var initial = viewport.GetTexture().GetImage(); int cuedColour = initial.GetPixel(32, 32).R8;
                if (cued != 0 && (cuedColour == 0 || cuedColour == 255)) throw new InvalidOperationException("The replacement fixture's depth cue did not draw its finite mid-range colour.");
                var replacement = field.ModelMeshes[1];
                if (variant < 2)
                {
                    if (field.ReplaceModelMesh("0", replacement) != Error.Ok || view.Mesh != replacement) throw new InvalidOperationException("The live model mesh was not replaced.");
                }
                else
                {
                    if (field.RoundModel(0, subdivisions: 1) != Error.Ok || view.Mesh == field.ModelMeshes[0]) throw new InvalidOperationException("The live model mesh was not rounded.");
                    if (view.GetSurfaceOverrideMaterial(0) != null) throw new InvalidOperationException("Model rounding retained its old surface shader override.");
                    if (variant == 3)
                    {
                        for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                        if (view.GetSurfaceOverrideMaterial(0) is not ShaderMaterial || field.RoundModel(0, subdivisions: 0) != Error.Ok || view.Mesh != field.ModelMeshes[0]) throw new InvalidOperationException("The presented rounded mesh was not restored.");
                    }
                }
                if (view.GetSurfaceOverrideMaterial(0) != null) throw new InvalidOperationException("A model replacement retained its old surface shader override.");
                if (field.PrepareModelStyle("0", out var prepared) != Error.Ok || prepared != view || prepared.PrepareTextureCoordinates(Vector2.One) != Error.Ok) throw new InvalidOperationException("The replaced model could not prepare its own appearance and UVs.");
                if (prepared.TranslateTextureCoordinates(new(-1 / 256f, 0)) != Error.Ok || prepared.TextureOffset != new Vector2(255 / 256f, 0)) throw new InvalidOperationException("The replaced model could not scroll its texture by one texel.");
                for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                // Depth cue replaces vertex colour, so changing the mesh's vertex colour must preserve the cued draw.
                using var shown = viewport.GetTexture().GetImage(); int got = shown.GetPixel(32, 32).R8, expected = cued != 0 ? cuedColour : variant == 0 ? 128 : 64;
                if (Math.Abs(got - expected) > 1) throw new InvalidOperationException($"The replaced model rendered {got}, not {expected} (depth cue {cued}).");
                results.Add($"replaced_model_{variant}={got}"); viewport.RemoveChild(field); field.Free(); viewport.QueueFree();
            }
            // Private vertex colours must update through already-active display/ordering/depth-cue wrappers, without
            // changing the loaded mesh, another instance, or any geometry/UV/custom ordering attributes.
            for (int cued = 0; cued < 2; cued++)
            {
                var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = false, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; AddChild(viewport);
                var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
                string group = Quad("opaque", 128 / 255f, 1, "page");
                group = group[..^1] + ",\"order_corners\":[" + string.Join(",", Enumerable.Repeat("-9,9,-5,9,9,-5,-9,-9,-5,9,-9,-5", 6)) + "]}";
                if (cued == 0) group = group.Replace("\"unshaded\":true", "\"unshaded\":false");
                if (cued != 0) group = group.Replace("\"unshaded\":true", "\"unshaded\":true,\"depth_cue\":true");
                using var document = Json.ParseString($$"""{"schema":1,"walkmeshes":[],"models":[{"blocks":[{"groups":[{{group}}]}]}],"objects":[{"id":0,"model":0,"position":[0,0,0]},{"id":1,"model":0,"position":[10,0,0]}]}""").AsGodotDictionary();
                using var page = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); page.Fill(Colors.White);
                using var textures = new Godot.Collections.Dictionary { ["page"] = ImageTexture.CreateFromImage(page) };
                if (field.LoadField(document, textures) != Error.Ok || field.SetAffineTextures(new(320, 240)) != Error.Ok) throw new Exception("Vertex colour fixture did not load.");
                if (field.SetOrderingTable(new OrderingTable(64, 341 / 4096f, 1 / 16f, 1 / 4f, 4, .25f, new Rect2(-100, -100, 200, 200), 32767)) != Error.Ok || field.SetModelOrder("0", ModelOrder.Average) != Error.Ok) throw new Exception("Vertex colour ordering was refused.");
                if (cued != 0 && field.SetModelDepthCue(new ModelDepthCue(new Color(.25f, .25f, .25f), new Color(.25f, .25f, .25f), 0, 0)) != Error.Ok) throw new Exception("Vertex colour depth cue was refused.");
                field.Camera.Position = Vector3.Zero; field.Camera.SetOrthogonal(4, .05f, 100); field.Camera.Current = true;
                for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                var view = (ModelInstance)field.Actors["0"].GetChild(0);
                var source = field.ModelMeshes[0]; using var original = source.SurfaceGetArrays(0);
                using var initial = viewport.GetTexture().GetImage(); int cuedValue = initial.GetPixel(32, 32).R8;
                Color[] first = [Colors.Red, Colors.Green, Colors.Blue, Colors.White, Colors.Blue, Colors.Green];
                if (field.SetModelVertexColours("0", [first], true) != Error.Ok || view.Mesh == source) throw new Exception("Vertex colours did not get a private drawing.");
                var privateMesh = view.Mesh;
                if (((StandardMaterial3D)privateMesh.SurfaceGetMaterial(0)).ShadingMode != BaseMaterial3D.ShadingModeEnum.Unshaded || cued == 0 && ((StandardMaterial3D)source.SurfaceGetMaterial(0)).ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded) throw new Exception("Vertex colours leaked their unshaded mode to the source.");
                if (((StandardMaterial3D)privateMesh.SurfaceGetMaterial(0)).AlbedoTexture != ((StandardMaterial3D)source.SurfaceGetMaterial(0)).AlbedoTexture) throw new Exception("Vertex colours detached the live source texture.");
                using (var changed = privateMesh.SurfaceGetArrays(0))
                {
                    var colours = changed[(int)Mesh.ArrayType.Color].AsColorArray();
                    for (int vertex = 0; vertex < 6; vertex++) if (!colours[vertex].IsEqualApprox(first[vertex])) throw new Exception("Per-corner vertex colours collapsed or reordered.");
                    foreach (var attribute in new[] { Mesh.ArrayType.Vertex, Mesh.ArrayType.Normal })
                        if (!original[(int)attribute].AsVector3Array().AsSpan().SequenceEqual(changed[(int)attribute].AsVector3Array())) throw new Exception("Vertex colour update changed geometry.");
                    if (!original[(int)Mesh.ArrayType.TexUV].AsVector2Array().AsSpan().SequenceEqual(changed[(int)Mesh.ArrayType.TexUV].AsVector2Array())) throw new Exception("Vertex colour update changed UVs.");
                    foreach (var attribute in new[] { Mesh.ArrayType.Custom1, Mesh.ArrayType.Custom2, Mesh.ArrayType.Custom3 })
                        if (original[(int)attribute].AsByteArray().Length == 0 || !original[(int)attribute].AsByteArray().AsSpan().SequenceEqual(changed[(int)attribute].AsByteArray())) throw new Exception("Vertex colour update changed ordering attributes.");
                }
                if (field.SetModelVertexColours("0", [new Color[5]], true) != Error.InvalidData || view.Mesh != privateMesh || field.SetModelVertexColours("0", [[new(float.NaN, 0, 0), Colors.White, Colors.White, Colors.White, Colors.White, Colors.White]], true) != Error.InvalidParameter) throw new Exception("Invalid vertex colours mutated the drawing.");
                foreach (int level in new[] { 64, 192 })
                {
                    Color[] uniform = new Color[6]; Array.Fill(uniform, Color.Color8((byte)level, (byte)level, (byte)level));
                    if (field.SetModelVertexColours("0", [uniform], true) != Error.Ok || view.Mesh != privateMesh) throw new Exception("Changing vertex colours grew private meshes.");
                    for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                    using var shown = viewport.GetTexture().GetImage(); int got = shown.GetPixel(32, 32).R8, expected = cued != 0 ? cuedValue : level;
                    if (Math.Abs(got - expected) > 1) throw new Exception($"Live vertex colours rendered {got}, expected {expected} (cue {cued}).");
                    var shader = view.GetSurfaceOverrideMaterial(0);
                    if (field.SetModelVertexColours("0", [uniform], true) != Error.Ok || view.GetSurfaceOverrideMaterial(0) != shader) throw new Exception("Unchanged vertex colours invalidated the presentation.");
                }
                viewport.RemoveChild(field);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                viewport.AddChild(field);
                for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                using (var retained = viewport.GetTexture().GetImage())
                    if (view.Mesh != privateMesh || Math.Abs(retained.GetPixel(32, 32).R8 - (cued != 0 ? cuedValue : 192)) > 1) throw new Exception("Retained field lost its vertex colours or presentation bindings.");
                using var untouched = source.SurfaceGetArrays(0);
                if (!untouched[(int)Mesh.ArrayType.Color].AsColorArray().AsSpan().SequenceEqual(original[(int)Mesh.ArrayType.Color].AsColorArray()) || ((ModelInstance)field.Actors["1"].GetChild(0)).Mesh != source) throw new Exception("Private vertex colours leaked to another instance.");
                if (field.SetModelVertexColours("0", null) != Error.Ok || view.Mesh != source) throw new Exception("Vertex colours did not restore their source on retirement.");
                if (field.SetModelVertexColours("0", [first], true) != Error.Ok || field.ReplaceModelMesh("0", source) != Error.Ok || view.Mesh != source) throw new Exception("Mesh replacement retained a private colour drawing.");
                if (field.SetModelVertexColours("0", [first], true) != Error.Ok || field.SetModel("0", 0) != Error.Ok || ((ModelInstance)field.Actors["0"].GetChild(0)).Mesh != source) throw new Exception("Model pool reuse retained vertex colours.");
                if (field.PrepareModelStyle("0", out _) != Error.Ok || field.SetModelVertexColours("0", null) != Error.Ok || field.SetModelVertexColours("0", [first], true) != Error.Busy) throw new Exception("An untouched appearance could not retire, or prepared appearance accepted geometry changes.");
                viewport.RemoveChild(field); field.Free(); viewport.QueueFree();
            }
            GD.Print("WOL_DISPLAY_SPACE_VERTEX_COLOURS_PASS corners=1 private=1 geometry=1 uv=1 ordering_attributes=1 live_update=1 depth_cue=1 retained=1 unchanged=1 invalid=1 retirement=1 replacement=1 reuse=1");
            GD.Print("WOL_DISPLAY_SPACE_REPLACED_MODEL_PASS affine=1 depth_cue=1 appearance=1 uv_scroll=1 rounded=1 restored=1");
            // A screen-drawn piece (screen polygon, as sprite pieces draw): texel 200 x colour 64 / 128, added on 64: 164 (linear: 117).
            using (var piece = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8))
            {
                piece.Fill(Color.Color8(200, 200, 200)); var pieceTexture = ImageTexture.CreateFromImage(piece);
                Vector2[] corners = [new(-4000, -4000), new(4000, -4000), new(-4000, 4000), new(4000, 4000)], uv = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];
                var half = new Color(.5f, .5f, .5f, 1);
                await Case("screen_piece_add", 64, "", 164, null, field =>
                {
                    if (field.ShowScreenPolygons("piece", [new ScreenPolygon(pieceTexture, corners, uv, [half, half, half, half], 5, CanvasItemMaterial.BlendModeEnum.Add)]) != Error.Ok)
                        throw new InvalidOperationException("The screen piece was refused.");
                });
            }
            // The window's canvas: two rectangles, the upper one added.
            var below = new ColorRect { Color = Color.Color8(64, 64, 64), Size = new(64, 64) };
            var above = new ColorRect { Color = Color.Color8(64, 64, 64), Size = new(64, 64), Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add } };
            var layer = new CanvasLayer { Layer = 100 }; AddChild(layer); layer.AddChild(below); layer.AddChild(above);
            for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
            using (var shown = GetViewport().GetTexture().GetImage())
            {
                int canvas = shown.GetPixel(32, 32).R8; results.Add($"canvas_add={canvas}");
                if (Math.Abs(canvas - 128) > 1) failures.Add($"the window's canvas added {canvas}, not 128");
            }
            layer.QueueFree();
            // A window's subtracted fill over the window's own 3D picture (a dialogue window on its screen polygon canvas over
            // the field): opaque 200 in 3D, 128 subtracted on the canvas: 72 (linear-light blending: 160).
            {
                var field = new FieldScene(); AddChild(field); field.SetPhysicsProcess(false);
                using var document = Json.ParseString($$"""{"schema":1,"walkmeshes":[],"models":[{"blocks":[{"groups":[{{Quad("opaque", 200 / 255f, 1)}}]}]}],"objects":[{"id":0,"model":0,"position":[0,0,0]}]}""").AsGodotDictionary();
                if (field.LoadField(document, new Godot.Collections.Dictionary()) != Error.Ok) throw new InvalidOperationException("The window fixture did not load.");
                field.Camera.Position = Vector3.Zero; field.Camera.SetOrthogonal(4, .05f, 100); field.Camera.Current = true;
                var fillLayer = new CanvasLayer { Layer = 100 }; AddChild(fillLayer);
                var canvas = new Wol.Engine.Ui.ScreenPolygonCanvas(); canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); fillLayer.AddChild(canvas);
                var grey = Color.Color8(128, 128, 128);
                if (canvas.Show([new Wol.Engine.Ui.CanvasPolygon(null, [new(0, 0), new(320, 0), new(0, 240), new(320, 240)], [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], [grey, grey, grey, grey], CanvasItemMaterial.BlendModeEnum.Sub)], new(320, 240)) != Error.Ok)
                    throw new InvalidOperationException("The window fill was refused.");
                for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
                using var shown = GetViewport().GetTexture().GetImage();
                var size = shown.GetSize(); int fill = shown.GetPixel(size.X / 2, size.Y / 2).R8; results.Add($"window_fill_over_3d={fill}");
                if (Math.Abs(fill - 72) > 1) failures.Add($"the window fill over the 3D picture shows {fill}, not 72");
                fillLayer.QueueFree(); field.QueueFree();
            }
            if (failures.Count > 0) throw new InvalidOperationException(string.Join("; ", failures) + " (linear-light blending differs)");
            GD.Print("WOL_DISPLAY_SPACE_RENDERED_PASS ", string.Join(" ", results));
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GD.Print("WOL_DISPLAY_SPACE_FAIL " + error.Message); GetTree().Quit(1); }
    }

    /// <summary>A quad filling the view 5 ahead: blend, grey vertex colour, opacity, texture name.</summary>
    private static string Quad(string blend, float grey, float opacity, string texture = "")
    {
        string g = grey.ToString(System.Globalization.CultureInfo.InvariantCulture), o = opacity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string colour = $"{g},{g},{g},1";
        // The grey is the display value the contracts read back, so the colours are held as display values (a linear one
        // is encoded on its way out).
        return $"{{\"texture\":\"{texture}\",\"vertex_color_srgb\":true,\"unshaded\":true,\"blend\":\"{blend}\",\"opacity\":{o},\"vertices\":[-9,9,-5, 9,9,-5, -9,-9,-5, 9,-9,-5, -9,-9,-5, 9,9,-5],\"uv\":[0,0, 1,0, 0,1, 1,1, 0,1, 1,0],\"colors\":[{colour},{colour},{colour},{colour},{colour},{colour}]}}";
    }

    /// <summary>The grey level drawn at the centre of a 64 x 64 8-bit view of a field with the clear colour and the group.</summary>
    private async Task<int> Draw(int clear, string group, Image? texel, Action<FieldScene>? extra = null)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; AddChild(viewport);
        try
        {
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            string models = group == "" ? "[]" : $"[{{\"blocks\":[{{\"groups\":[{group}]}}]}}]", objects = group == "" ? "[]" : """[{"id":0,"model":0,"position":[0,0,0]}]""";
            using var document = Json.ParseString($$"""{"schema":1,"walkmeshes":[],"models":{{models}},"objects":{{objects}}}""").AsGodotDictionary();
            using var textures = new Godot.Collections.Dictionary();
            if (texel != null) textures["t"] = ImageTexture.CreateFromImage(texel);
            if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("The display-space fixture did not load.");
            if (field.SetScreenBackground(Color.Color8((byte)clear, (byte)clear, (byte)clear)) != Error.Ok) throw new InvalidOperationException("The clear colour was refused.");
            field.Camera.Position = Vector3.Zero; field.Camera.SetOrthogonal(4, .05f, 100); field.Camera.Current = true;
            extra?.Invoke(field);
            for (int frame = 0; frame < 3; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
            using var drawn = viewport.GetTexture().GetImage();
            if (drawn.GetFormat() != Image.Format.Rgba8 && drawn.GetFormat() != Image.Format.Rgb8) drawn.Convert(Image.Format.Rgba8);
            return drawn.GetPixel(32, 32).R8;
        }
        finally { viewport.QueueFree(); }
    }
}
