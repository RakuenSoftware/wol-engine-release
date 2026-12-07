using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;

/// <summary>Ordering-table placement (FieldScene.SetOrderingTable / SetModelOrder, FieldSceneOrderingTable): invalid tables and
/// rules are refused, a model without "order_corners" cannot be ordered, an ordered standard surface draws an override made
/// from it (cleared with the rule); rendered: a small quad whose primitive average is nearer than a long floor's covers the
/// floor where the floor's own pixels are nearer (the depth test alone hides its foot), a primitive with a corner behind the
/// eye is not drawn, a model whose screen bound lies off screen (beyond its margin) is not drawn, colour depth 5 keeps the
/// picture's top 5 bits a channel, and the depth rule gives both back.</summary>
public static class OrderingTableContracts
{
    private static readonly OrderingTable Table = new(64, 341 / 4096f, 1 / 16f, 1 / 4f, 4, 16 / 64f, new Rect2(-7.4f, -8.2f, 12.8f, 18.4f), 32767);

    /// <summary>A quad group (two triangles 0-1-2, 3-2-1) whose every vertex carries the quad's four corners; a lit one is
    /// shaded and carries light normals (toward +z) instead of being unshaded.</summary>
    private static string Quad(Vector3[] c, string colour, bool lit = false)
    {
        static string P(Vector3 v) => $"{v.X},{v.Y},{v.Z}";
        int[] order = [0, 1, 2, 3, 2, 1];
        string vertices = string.Join(",", Array.ConvertAll(order, i => P(c[i]))), corners = string.Join(",", Array.ConvertAll(order, _ => $"{P(c[0])},{P(c[1])},{P(c[2])},{P(c[3])}"));
        string colours = string.Join(",", Array.ConvertAll(order, _ => colour + ",1"));
        string shading = lit ? $"\"light_normals\":[{string.Join(",", Array.ConvertAll(order, _ => "0,0,1"))}]" : "\"unshaded\":true";
        return $"{{\"texture\":\"\",{shading},\"vertices\":[{vertices}],\"uv\":[{string.Join(",", Array.ConvertAll(order, _ => "0,0"))}],\"colors\":[{colours}],\"order_corners\":[{corners}]}}";
    }

    private static Godot.Collections.Dictionary Document()
    {
        // Model 0: a green floor from 2 to 40 units ahead at y -1; model 1: a red quad 6 ahead reaching below the floor; model
        // 2: a blue quad with a corner behind the eye; model 3: a plain triangle without corners; model 4: a lit quad (light
        // normals) behind the eye.
        string floor = Quad([new(-3, -1, -2), new(3, -1, -2), new(-3, -1, -40), new(3, -1, -40)], "0,1,0");
        string red = Quad([new(-.5f, 0, -6), new(.5f, 0, -6), new(-.5f, -1.6f, -6), new(.5f, -1.6f, -6)], "1,0,0");
        string blue = Quad([new(1, 1.2f, -8), new(2, 1.2f, -8), new(1, .2f, -8), new(2, .2f, 1)], "0,0,1");
        string lit = Quad([new(-.5f, 0, 6), new(.5f, 0, 6), new(-.5f, -1, 6), new(.5f, -1, 6)], "1,1,1", lit: true);
        return Json.ParseString($$"""
            {"schema":1,"presentation_hz":30,"walkmeshes":[],
             "models":[{"blocks":[{"groups":[{{floor}}]}]},{"blocks":[{"groups":[{{red}}]}]},{"blocks":[{"groups":[{{blue}}]}]},
                       {"blocks":[{"groups":[{"texture":"","unshaded":true,"vertices":[0,0,0, 1,0,0, 0,1,0],"uv":[0,0, 0,0, 0,0],"colors":[1,1,1,1, 1,1,1,1, 1,1,1,1]}]}]},
                       {"blocks":[{"groups":[{{lit}}]}]}],
             "objects":[{"id":0,"model":0,"position":[0,0,0]},{"id":1,"model":1,"position":[0,0,0]},{"id":2,"model":2,"position":[0,0,0]},{"id":3,"model":3,"position":[0,0,-50]},{"id":4,"model":4,"position":[0,0,0]}]}
            """).AsGodotDictionary();
    }

    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using var document = Document(); using var textures = new Godot.Collections.Dictionary();
            if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("The ordering fixture did not load.");
            if (field.SetOrderingTable(Table with { EntryDepth = 0 }) != Error.InvalidParameter || field.SetOrderingTable(Table with { Screen = new Rect2() }) != Error.InvalidParameter
                || field.SetOrderingTable(Table with { LastEntry = -1 }) != Error.InvalidParameter || field.SetOrderingTable(Table with { LastEntry = float.NaN }) != Error.InvalidParameter
                || field.SetOrderingTable(Table with { Touch = new Rect2(-1, -1, -2, 2) }) != Error.InvalidParameter || field.SetOrderingTable(Table with { Touch = new Rect2(-1, float.NaN, 2, 2) }) != Error.InvalidParameter) throw new InvalidOperationException("An invalid table was taken.");
            if (field.SetOrderingTable(Table) != Error.Ok) throw new InvalidOperationException("The table was refused.");
            if (field.SetModelOrder("3", ModelOrder.Average) != Error.Unavailable || field.SetModelOrder("9", ModelOrder.Average) != Error.DoesNotExist || field.SetModelOrder("0", (ModelOrder)9) != Error.InvalidParameter)
                throw new InvalidOperationException("A model without corners, a missing actor or an unknown rule was ordered.");
            if (field.SetModelOrder("0", ModelOrder.Average) != Error.Ok || field.ModelOrderOf("0") != ModelOrder.Average) throw new InvalidOperationException("The floor's rule was refused.");
            var view = (MeshInstance3D)field.Actors["0"].GetChild(0);
            if (view.GetSurfaceOverrideMaterial(0) is not ShaderMaterial ordered || !ordered.Shader.Code.Contains("wol_order_rule") || ordered.Shader.GetShaderUniformList().Count < 5)
                throw new InvalidOperationException("The ordered surface does not draw the ordering override, or it did not compile.");
            Follow(field, view, ordered);
            // The depth rule gives the surface back (in display space it keeps drawing the override, by the depth test: rule 0).
            bool display = Wol.Engine.Display.DisplaySpace.Active;
            if (field.SetModelOrder("0", ModelOrder.Depth) != Error.Ok || (display ? view.GetSurfaceOverrideMaterial(0) != ordered : view.GetSurfaceOverrideMaterial(0) != null)) throw new InvalidOperationException("The depth rule did not give the surface back.");
            var bound = new ModelScreenBound(new Vector3(0, 0, -6), .5f, Vector2.Zero, .1f);
            if (field.SetModelScreenBound("0", bound with { HalfSize = float.NaN }) != Error.InvalidParameter || field.SetModelScreenBound("0", bound with { Margin = new Vector2(-1, 0) }) != Error.InvalidParameter
                || field.SetModelScreenBound("9", bound) != Error.DoesNotExist) throw new InvalidOperationException("An invalid screen bound or a missing actor was taken.");
            if (field.SetModelScreenBound("0", bound) != Error.Ok || field.ModelScreenBoundOf("0") != bound || field.SetModelScreenBound("0", null) != Error.Ok || field.ModelScreenBoundOf("0") != null)
                throw new InvalidOperationException("The screen bound was not kept, or not removed.");
            if (field.SetColourDepth(9) != Error.InvalidParameter || field.SetColourDepth(5) != Error.Ok || field.ColourDepth != 5 || field.SetColourDepth(8) != Error.Ok || field.ColourDepth != 0)
                throw new InvalidOperationException("The colour depth took an invalid depth, or did not keep 5, or 8 did not turn it off.");
            FollowLit(field);
            // Exercise the actual public presentation path with an owned vertex-light shader. Uniform names are stable,
            // but values and shader identity may change; no benchmark calls a private renderer function.
            using var litDocument = Document();
            using (var models = litDocument["models"].AsGodotArray())
            using (var model = models[0].AsGodotDictionary())
            using (var blocks = model["blocks"].AsGodotArray())
            using (var first = blocks[0].AsGodotDictionary())
            using (var groups = first["groups"].AsGodotArray())
            using (var group = groups[0].AsGodotDictionary())
            {
                group["unshaded"] = false;
                group["light_normals"] = new float[] { 0,1,0, 0,1,0, 0,1,0, 0,1,0, 0,1,0, 0,1,0 };
                models.Resize(1);
            }
            using (var objects = litDocument["objects"].AsGodotArray())objects.Resize(1);
            var litField = new FieldScene(); host.AddChild(litField); litField.SetPhysicsProcess(false);
            try
            {
                using var emptyTextures = new Godot.Collections.Dictionary();
                if(litField.LoadField(litDocument,emptyTextures)!=Error.Ok)throw new InvalidOperationException("Ordered-light fixture did not load");
                var standard = (StandardMaterial3D)litField.ModelMeshes[0].SurfaceGetMaterial(0);
                var light = new VertexLight(Vector3.One/2,[Vector3.Up],[Vector3.One],4096,128,255f/128);
                litField.SetVertexLight(light);litField.SetOrderingTable(Table);litField.SetModelOrder("0",ModelOrder.Average);
                var litView=(MeshInstance3D)litField.Actors["0"].GetChild(0);
                var source=(ShaderMaterial)litField.ModelMeshes[0].SurfaceGetMaterial(0);
                var orderedLight=(ShaderMaterial)litView.GetSurfaceOverrideMaterial(0);
                for(int warm=0;warm<64;warm++)litField._Process(0);
                var watch = new System.Diagnostics.Stopwatch();
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                long allocated=GC.GetAllocatedBytesForCurrentThread();watch.Start();
                for(int tick=0;tick<10000;tick++)litField._Process(0);
                watch.Stop();allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
                GD.Print($"WOL_ORDERED_MATERIAL_BENCH ticks=10000 elapsed_ms={watch.Elapsed.TotalMilliseconds:F3} managed_bytes={allocated} bytes_per_tick={allocated/10000.0:F3}");
                // Replace the actual public mesh every tick while the generated source Shader stays shared.
                using var replacement=(ArrayMesh)litField.ModelMeshes[0].Duplicate();
                var meshes=new Mesh[]{litField.ModelMeshes[0],replacement};
                for(int warm=0;warm<64;warm++){if(litField.ReplaceModelMesh("0",meshes[warm&1])!=Error.Ok)throw new Exception("Public mesh replacement refused");litField._Process(0);}
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                allocated=GC.GetAllocatedBytesForCurrentThread();watch.Restart();
                for(int tick=0;tick<10000;tick++){if(litField.ReplaceModelMesh("0",meshes[tick&1])!=Error.Ok)throw new Exception("Public mesh replacement refused");litField._Process(0);}
                watch.Stop();allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
                GD.Print($"WOL_ORDERED_REPLACEMENT_BENCH ticks=10000 elapsed_ms={watch.Elapsed.TotalMilliseconds:F3} managed_bytes={allocated} bytes_per_tick={allocated/10000.0:F3}");
                if(litField.ReplaceModelMesh("0",meshes[0])!=Error.Ok)throw new Exception("Public source mesh restoration refused");litField._Process(0);
                orderedLight=(ShaderMaterial)litView.GetSurfaceOverrideMaterial(0);
                standard.AlbedoColor=new Color(.2f,.4f,.6f);litField.SetVertexLight(light with { Back=new Vector3(.3f,.2f,.1f) });litField.AdvancePresentation();litField._Process(0);
                if(!orderedLight.GetShaderParameter("albedo_color").AsColor().IsEqualApprox(standard.AlbedoColor) || !orderedLight.GetShaderParameter("light_back").AsVector3().IsEqualApprox(new(.3f,.2f,.1f)))throw new InvalidOperationException("Cached names froze live material/light values");
                source.Shader=new Shader { Code=source.Shader.Code };litField.AdvancePresentation();litField._Process(0);
                if(orderedLight.Shader==null || !orderedLight.Shader.Code.Contains("wol_order_rule") || !orderedLight.GetShaderParameter("albedo_color").AsColor().IsEqualApprox(standard.AlbedoColor))throw new InvalidOperationException("Source shader replacement lost ordering or live parameters");
                var sharedActor=new Node3D();litField.AddChild(sharedActor);litField.Actors.Add("shared",sharedActor);
                if(litField.SetModel("shared",0)!=Error.Ok)throw new Exception("Shared shader model did not attach");
                litField.SetModelOrder("shared",ModelOrder.Average);litField._Process(0);
                var sharedView=(MeshInstance3D)sharedActor.GetChild(0);
                var sharedOrdered=(ShaderMaterial)sharedView.GetSurfaceOverrideMaterial(0);
                litField.SetModelOrder("0",ModelOrder.Depth);litField.AdvancePresentation();litField._Process(0);
                litField.SetModelOrder("0",ModelOrder.Average);litField.AdvancePresentation();litField._Process(0);
                litField.SetModel("0",0);litField.AdvancePresentation();litField._Process(0);litField.SetModelOrder("0",ModelOrder.Average);litField.AdvancePresentation();litField._Process(0);
                if(litField.RemoveActor("0")!=Error.Ok)throw new InvalidOperationException("Ordered actor retirement failed");
                // Retiring one binding must leave shared shader metadata alive for another binding.
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                standard.AlbedoColor=new Color(.6f,.3f,.1f);litField.SetVertexLight(light with { Back=new Vector3(.1f,.2f,.3f) });litField._Process(0);
                if(!sharedOrdered.GetShaderParameter("albedo_color").AsColor().IsEqualApprox(standard.AlbedoColor) || !sharedOrdered.GetShaderParameter("light_back").AsVector3().IsEqualApprox(new(.1f,.2f,.3f)))throw new InvalidOperationException("Retiring a binding lost shared shader names or live values");
                if(litField.RemoveActor("shared")!=Error.Ok)throw new Exception("Shared shader actor retirement failed");
                GD.Print("WOL_ORDERED_MATERIAL_LIFETIME_PASS live_values=1 shader_replaced=1 release_rebind=1 model_replaced=1 actor_removed=1 shared_binding_survived=1");
            }
            finally { litField.Free(); }
            GD.Print("WOL_ORDERING_TABLE_CONTRACTS_PASS refused_invalid=1 touch_invalid=1 corners_required=1 override=1 follows_source=1 unchanged_unsent=1 follows_lit=1 released=1 screen_bound=1 colour_depth=1");
        }
        finally { field.QueueFree(); }
    }

    /// <summary>The override takes a source colour as a vector (its display value, which the renderer would linearise as a
    /// colour). The override and the view's instance uniforms are sent only what changed: a value put on them behind the
    /// scene's back survives an unchanged frame (nothing was sent again), while a source material's colour, texture and render
    /// state, and the table, reach them on the next frame after the first.</summary>
    private static void Follow(FieldScene field, MeshInstance3D view, ShaderMaterial ordered)
    {
        const double frame = 1 / 60.0;
        var source = (StandardMaterial3D)((ArrayMesh)view.Mesh).SurfaceGetMaterial(0);
        field._Process(frame);
        var stray = new Color(1, 0, 1);
        ordered.SetShaderParameter("albedo", stray); var strayLimits = new Vector4(5f, 0f, 0f, 0f); view.SetInstanceShaderParameter("wol_order_limits", strayLimits);
        field._Process(frame); field._Process(frame);
        if (ordered.GetShaderParameter("albedo").AsColor() != stray || view.GetInstanceShaderParameter("wol_order_limits").AsVector4() != strayLimits)
            throw new InvalidOperationException("An unchanged frame sent the override's values or the view's instance uniforms again.");
        var colour = new Color(.25f, .5f, .75f); source.AlbedoColor = colour;
        field._Process(frame);
        if (ordered.GetShaderParameter("albedo").AsVector4() != new Vector4(colour.R, colour.G, colour.B, colour.A)) throw new InvalidOperationException("The source material's colour did not reach the override after the first frame.");
        using var image = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); var texture = ImageTexture.CreateFromImage(image);
        source.AlbedoTexture = texture;
        field._Process(frame);
        if (!ordered.GetShaderParameter("textured").AsBool() || ordered.GetShaderParameter("texture_albedo").AsGodotObject() != texture) throw new InvalidOperationException("The source material's texture did not reach the override.");
        var opaque = ordered.Shader;
        source.Transparency = BaseMaterial3D.TransparencyEnum.Alpha; ordered.SetShaderParameter("albedo", stray);
        field._Process(frame);
        if (ordered.Shader == opaque || !ordered.Shader.Code.Contains("ALPHA = albedo.a") || ordered.GetShaderParameter("albedo").AsVector4() != new Vector4(colour.R, colour.G, colour.B, colour.A))
            throw new InvalidOperationException("The source material's blending did not reach the override, or its new shader was not given every value.");
        source.Transparency = BaseMaterial3D.TransparencyEnum.Disabled; source.AlbedoTexture = null; source.AlbedoColor = Colors.White;
        field._Process(frame);
        if (ordered.Shader != opaque || ordered.GetShaderParameter("textured").AsBool() || ordered.GetShaderParameter("albedo").AsVector4() != Vector4.One) throw new InvalidOperationException("The source material's restored state did not reach the override.");
        if (field.SetOrderingTable(Table with { Lateral = 1000 }) != Error.Ok || view.GetInstanceShaderParameter("wol_order_limits").AsVector4().X != 1000) throw new InvalidOperationException("A changed table did not reach the view's instance uniforms.");
        field.SetOrderingTable(Table);
        if (view.GetInstanceShaderParameter("wol_order_limits").AsVector4().X != Table.Lateral) throw new InvalidOperationException("The table given back did not reach the view's instance uniforms.");
    }

    /// <summary>An ordered vertex-lit surface draws an override copied from the vertex light's material, which follows the
    /// standard material's colour (through the light's material, each presentation tick) and a changed light.</summary>
    private static void FollowLit(FieldScene field)
    {
        const double frame = 1 / 60.0;
        var view = (MeshInstance3D)field.Actors["4"].GetChild(0); var mesh = (ArrayMesh)view.Mesh;
        var source = (StandardMaterial3D)mesh.SurfaceGetMaterial(0);
        var light = new VertexLight(new(.25f, .25f, .25f), [new(0, 0, 1)], [new(.75f, .75f, .75f)], 4096, 128, 2);
        if (field.SetVertexLight(light) != Error.Ok || mesh.SurfaceGetMaterial(0) is not ShaderMaterial lit) throw new InvalidOperationException("The lit quad did not take the vertex light.");
        try
        {
            if (field.SetModelOrder("4", ModelOrder.Average) != Error.Ok || view.GetSurfaceOverrideMaterial(0) is not ShaderMaterial ordered || !ordered.Shader.Code.Contains("wol_order_rule") || !ordered.Shader.Code.Contains("light_directions"))
                throw new InvalidOperationException("The ordered lit surface does not draw an override copied from the vertex light's material.");
            field._Process(frame);
            ordered.SetShaderParameter("albedo_color", new Color(1, 0, 1));
            field._Process(frame);
            if (ordered.GetShaderParameter("albedo_color").AsColor() != new Color(1, 0, 1)) throw new InvalidOperationException("An unchanged frame copied the vertex light's material again.");
            var colour = new Color(.5f, .25f, 1); source.AlbedoColor = colour;
            field.AdvancePresentation(); field._Process(frame);
            if (lit.GetShaderParameter("albedo_color").AsColor() != colour || ordered.GetShaderParameter("albedo_color").AsColor() != colour) throw new InvalidOperationException("The standard material's colour did not reach the lit material and its ordered override.");
            if (field.SetVertexLight(light with { Back = new(.5f, .5f, .5f) }) != Error.Ok) throw new InvalidOperationException("The changed light was refused.");
            field._Process(frame);
            if (ordered.GetShaderParameter("light_back").AsVector3() != new Vector3(.5f, .5f, .5f)) throw new InvalidOperationException("A changed light did not reach the ordered override.");
            // The override keeps an actor's own light (SetActorVertexLight) within Godot's 16 instance uniforms.
            if (!ordered.Shader.Code.Contains("wol_light_direction0") || CountInstanceUniforms(ordered.Shader.Code) > 16)
                throw new InvalidOperationException("The ordered lit override has no room for an actor's own light.");
            if (field.SetActorVertexLight("4", light with { Colours = [new(.125f, .25f, .5f)] }) != Error.Ok
                || view.GetInstanceShaderParameter("wol_light_direction0").AsVector4() != new Vector4(0, 0, 1, 1)
                || view.GetInstanceShaderParameter("wol_light_direction1").AsVector4() != new Vector4(0, 0, 0, .125f)
                || view.GetInstanceShaderParameter("wol_light_direction2").AsVector4() != new Vector4(0, 0, 0, .25f)
                || view.GetInstanceShaderParameter("wol_light_colour1").AsVector4() != new Vector4(0, 0, 0, .5f))
                throw new InvalidOperationException("An actor's own light did not reach its ordered instance packed as the shader reads it.");
            field.SetActorVertexLight("4", null);
            if (field.SetModelOrder("4", ModelOrder.Depth) != Error.Ok) throw new InvalidOperationException("The lit quad's depth rule was refused.");
        }
        finally { field.SetVertexLight(null); }
    }

    private static int CountInstanceUniforms(string code) => code.Split('\n').Count(line => line.TrimStart().StartsWith("instance uniform", StringComparison.Ordinal));

    public static async Task RunRendered(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using (var document = Document()) using (var textures = new Godot.Collections.Dictionary())
                if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("The ordering fixture did not load.");
            field.Camera.Projection = Camera3D.ProjectionType.Perspective; field.Camera.Fov = 60; field.Camera.Position = Vector3.Zero; field.Camera.LookAt(new Vector3(0, 0, -1)); field.Camera.Near = .05f; field.Camera.Far = 100; field.Camera.Current = true;
            // The red quad's foot (y -1.3 at 6 ahead) is seen through the floor, whose pixel there is 4.6 ahead; the blue quad's
            // upper left corner region.
            var foot = field.Camera.UnprojectPosition(new Vector3(0, -1.4f, -6)); var blue = field.Camera.UnprojectPosition(new Vector3(1.3f, 1f, -8));
            async Task<(Color Foot, Color Blue)> Draw()
            {
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var drawn = viewport.GetTexture().GetImage(); return (drawn.GetPixel((int)foot.X, (int)foot.Y), drawn.GetPixel((int)blue.X, (int)blue.Y));
            }
            static bool Is(Color colour, Color expected) => Math.Abs(colour.R - expected.R) < .1f && Math.Abs(colour.G - expected.G) < .1f && Math.Abs(colour.B - expected.B) < .1f && colour.A > .5f;
            var depth = await Draw();
            if (!Is(depth.Foot, new Color(0, 1, 0)) || !Is(depth.Blue, new Color(0, 0, 1))) throw new InvalidOperationException($"Without the table the floor did not hide the red foot, or the blue quad was not drawn: {depth}.");
            if (field.SetOrderingTable(Table) != Error.Ok) throw new InvalidOperationException("The table was refused.");
            foreach (var id in new[] { "0", "1", "2" }) if (field.SetModelOrder(id, ModelOrder.Average) != Error.Ok) throw new InvalidOperationException($"Actor {id}'s rule was refused.");
            var ordered = await Draw();
            if (!Is(ordered.Foot, new Color(1, 0, 0)) || Is(ordered.Blue, new Color(0, 0, 1))) throw new InvalidOperationException($"The nearer entry did not cover the floor, or the refused primitive was drawn: {ordered}.");
            // The red quad's screen bound: on screen it is drawn; moved 20 units aside (off screen) the whole quad is not drawn
            // and the floor shows at its foot; a margin wide enough to reach it draws it again; removed, drawn.
            if (field.SetModelScreenBound("1", new ModelScreenBound(new Vector3(0, -.8f, -6), .8f, Vector2.Zero, .1f)) != Error.Ok) throw new InvalidOperationException("The red quad's bound was refused.");
            var onScreen = await Draw();
            // A bound far larger than the screen around the quad: drawn, whichever way the projection turns y.
            if (field.SetModelScreenBound("1", new ModelScreenBound(new Vector3(0, -.8f, -6), 40, Vector2.Zero, .1f)) != Error.Ok) throw new InvalidOperationException("The red quad's bound was refused.");
            var covering = await Draw();
            if (field.SetModelScreenBound("1", new ModelScreenBound(new Vector3(20, -.8f, -6), .8f, Vector2.Zero, .1f)) != Error.Ok) throw new InvalidOperationException("The red quad's bound was refused.");
            var aside = await Draw();
            if (field.SetModelScreenBound("1", new ModelScreenBound(new Vector3(20, -.8f, -6), .8f, new Vector2(8, 0), .1f)) != Error.Ok) throw new InvalidOperationException("The red quad's bound was refused.");
            var widened = await Draw();
            // A negative half size: drawn only while the square lies within the screen (a small one around the quad), not
            // when it reaches past it (one far larger than the screen).
            if (field.SetModelScreenBound("1", new ModelScreenBound(new Vector3(0, -.8f, -6), -.8f, Vector2.Zero, .1f)) != Error.Ok) throw new InvalidOperationException("The red quad's bound was refused.");
            var within = await Draw();
            if (field.SetModelScreenBound("1", new ModelScreenBound(new Vector3(0, -.8f, -6), -40, Vector2.Zero, .1f)) != Error.Ok) throw new InvalidOperationException("The red quad's bound was refused.");
            var beyond = await Draw();
            field.SetModelScreenBound("1", null);
            if (!Is(onScreen.Foot, new Color(1, 0, 0)) || !Is(covering.Foot, new Color(1, 0, 0)) || !Is(aside.Foot, new Color(0, 1, 0)) || !Is(widened.Foot, new Color(1, 0, 0)))
                throw new InvalidOperationException($"The screen bound did not keep the quad on screen ({onScreen.Foot}, covering {covering.Foot}), drop it aside ({aside.Foot}) or keep it within the margin ({widened.Foot}).");
            if (!Is(within.Foot, new Color(1, 0, 0)) || !Is(beyond.Foot, new Color(0, 1, 0)))
                throw new InvalidOperationException($"A negative half size did not keep the quad while within the screen ({within.Foot}) or drop it past the screen ({beyond.Foot}).");
            // The last entry: the floor (average entry 84) past entry 50 is not drawn, the red quad (entry 24) is; the floor
            // point between the eye and the red quad's foot shows the clear colour.
            var floorPoint = field.Camera.UnprojectPosition(new Vector3(0, -1, -3));
            async Task<Color> Floor() { await Draw(); using var drawn = viewport.GetTexture().GetImage(); return drawn.GetPixel((int)floorPoint.X, (int)floorPoint.Y); }
            var floorShown = await Floor();
            if (field.SetOrderingTable(Table with { LastEntry = 50 }) != Error.Ok) throw new InvalidOperationException("The table with a last entry was refused.");
            var lastFoot = (await Draw()).Foot; var floorCut = await Floor();
            if (field.SetOrderingTable(Table) != Error.Ok) throw new InvalidOperationException("The table was refused.");
            if (!Is(floorShown, new Color(0, 1, 0)) || floorCut.A > .5f || !Is(lastFoot, new Color(1, 0, 0)))
                throw new InvalidOperationException($"The last entry did not drop the floor past it ({floorShown} -> {floorCut}) or dropped the red quad before it ({lastFoot}).");
            // The touch area (y down): the red quad's corners lie at screen-down y 0 and about 0.46. An area holding the lower
            // corner's y keeps it; one below both corners (0.6..1) refuses it although the quad covers the screen there, and the
            // floor shows at its foot; one left of every corner (x -1..-0.5) refuses it too (and the floor, whose corners lie
            // beyond it as well: nothing red there); set back, drawn.
            if (field.SetOrderingTable(Table with { Touch = new Rect2(-1, .3f, 2, .7f) }) != Error.Ok) throw new InvalidOperationException("The touch area was refused.");
            var touching = await Draw();
            if (field.SetOrderingTable(Table with { Touch = new Rect2(-1, .6f, 2, .4f) }) != Error.Ok) throw new InvalidOperationException("The touch area was refused.");
            var below = await Draw();
            if (field.SetOrderingTable(Table with { Touch = new Rect2(-1, -1, .5f, 2) }) != Error.Ok) throw new InvalidOperationException("The touch area was refused.");
            var left = await Draw();
            if (field.SetOrderingTable(Table) != Error.Ok) throw new InvalidOperationException("The table was refused.");
            if (!Is(touching.Foot, new Color(1, 0, 0)) || !Is(below.Foot, new Color(0, 1, 0)) || Is(left.Foot, new Color(1, 0, 0)))
                throw new InvalidOperationException($"The touch area did not keep a touching quad ({touching.Foot}) or refuse one whose corners miss it in y ({below.Foot}) or in x ({left.Foot}).");
            // Colour depth 5: the drawn picture keeps 5 bits a channel (red 255 shows 248).
            if (field.SetColourDepth(5) != Error.Ok) throw new InvalidOperationException("Colour depth 5 was refused.");
            var shallow = await Draw();
            field.SetColourDepth(0);
            var full = await Draw();
            if (Math.Abs(shallow.Foot.R - 248 / 255f) > .002f || shallow.Foot.G > .002f || Math.Abs(full.Foot.R - 1) > .002f)
                throw new InvalidOperationException($"Colour depth 5 did not show red 255 as 248 ({shallow.Foot}), or depth 0 did not show it whole ({full.Foot}).");
            foreach (var id in new[] { "0", "1", "2" }) field.SetModelOrder(id, ModelOrder.Depth);
            var back = await Draw();
            if (!Is(back.Foot, new Color(0, 1, 0)) || !Is(back.Blue, new Color(0, 0, 1))) throw new InvalidOperationException($"The depth rule did not restore the depth test: {back}.");
            GD.Print("WOL_ORDERING_TABLE_RENDERED_PASS entry_covers=1 refused=1 depth_restored=1 screen_bound=1 inverted_bound=1 last_entry=1 touch=1 colour_depth=1");
        }
        finally { viewport.QueueFree(); }
    }
}
