using System;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.World;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

/// <summary>
/// The per-vertex display-space light (FieldScene.SetVertexLight over a group's "light_normals", per named "light_set"): the normals ride in CUSTOM0
/// with their lengths; a shaded surface with light normals draws the vertex-lit shader material while the light is on and its
/// standard material again when it is cleared; unshaded surfaces and surfaces without light normals keep theirs; a model
/// loaded while the light is on is lit at once; invalid lights and light normals are refused. Rendered: three quads with
/// texel 100 under back 3c0h/800h and light 600h/800h toward +z, stepped as a GTE (1/1000h, 1/80h, at most FFh/80h): a
/// normal along the light (shade 9ch/80h: 100 x 156 / 128 -> 122), one 1.25 long (b4h: 141), one turned away (3ch: 47),
/// each within one level. Without the light the same quads are lit by the scene's lights (a different value).
/// </summary>
public static class VertexLightContracts
{
    private static GArray Model(float x, Vector3 normal, bool unshaded = false, bool lightNormals = true, string set = "")
    {
        float[] p = [x - .4f, -.4f, 0, x + .4f, -.4f, 0, x - .4f, .4f, 0, x + .4f, -.4f, 0, x + .4f, .4f, 0, x - .4f, .4f, 0];
        var uv = new float[12]; var colours = new float[24]; var n = new float[18];
        for (int i = 0; i < 6; i++) { uv[i * 2] = .5f; uv[i * 2 + 1] = .5f; colours[i * 4] = colours[i * 4 + 1] = colours[i * 4 + 2] = colours[i * 4 + 3] = 1; n[i * 3] = normal.X; n[i * 3 + 1] = normal.Y; n[i * 3 + 2] = normal.Z; }
        var group = new GDictionary { ["texture"] = "grey", ["vertices"] = p, ["uv"] = uv, ["colors"] = colours, ["cull"] = "none" };
        if (lightNormals) group["light_normals"] = n;
        if (unshaded) group["unshaded"] = true;
        if (set != "") group["light_set"] = set;
        return new GArray { new GDictionary { ["blocks"] = new GArray { new GDictionary { ["groups"] = new GArray { group } } } } };
    }

    public static async Task Run(Node host)
    {
        var viewport = new SubViewport { Size = new(96, 32), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using var empty = Json.ParseString("""{"schema":1,"models":[],"objects":[],"walkmeshes":[]}""").AsGodotDictionary();
            if (field.LoadField(empty, new()) != Error.Ok) throw new InvalidOperationException("Cannot load the vertex light fixture.");
            using var image = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); image.Fill(Color.Color8(100, 100, 100));
            var textures = new GDictionary { ["grey"] = ImageTexture.CreateFromImage(image) };
            var light = new VertexLight(new(0x3c0 / 2048f, 0x3c0 / 2048f, 0x3c0 / 2048f), [new(0, 0, 1)], [new(0x600 / 2048f, 0x600 / 2048f, 0x600 / 2048f)], 4096, 128, 255f / 128);
            // Refusals: a light with more colours than directions, a light normal list of the wrong length.
            if (field.SetVertexLight(light with { Colours = [Vector3.One, Vector3.One] }) != Error.InvalidParameter) throw new InvalidOperationException("An invalid vertex light was accepted.");
            var wrong = Model(0, Vector3.Back); ((GDictionary)((GArray)((GDictionary)((GArray)((GDictionary)wrong[0])["blocks"])[0])["groups"])[0])["light_normals"] = new float[3];
            if (field.LoadModels(wrong, textures) != Error.InvalidData) throw new InvalidOperationException("Light normals of the wrong length were accepted.");
            // Before the light: quads 0 (along the light), 1 (1.25 long), an unshaded one and one without light normals.
            foreach (var model in new[] { Model(-1, new(0, 0, 1)), Model(0, new(0, 0, 1.25f)), Model(5, Vector3.Back, unshaded: true), Model(6, Vector3.Back, lightNormals: false) })
                if (field.LoadModels(model, textures) != Error.Ok) throw new InvalidOperationException("Cannot load a vertex light quad.");
            var meshes = field.ModelMeshes;
            if ((meshes[0].SurfaceGetFormat(0) & Mesh.ArrayFormat.FormatCustom0) == 0 || (meshes[3].SurfaceGetFormat(0) & Mesh.ArrayFormat.FormatCustom0) != 0) throw new InvalidOperationException("Light normals are not carried in CUSTOM0.");
            var custom = meshes[1].SurfaceGetArrays(0)[(int)Mesh.ArrayType.Custom0].AsFloat32Array();
            if (custom.Length != 18 || Math.Abs(custom[2] - 1.25f) > 1e-6f) throw new InvalidOperationException("A light normal lost its length.");
            if (field.SetVertexLight(light) != Error.Ok) throw new InvalidOperationException("Cannot set the vertex light.");
            if (meshes[0].SurfaceGetMaterial(0) is not ShaderMaterial || meshes[1].SurfaceGetMaterial(0) is not ShaderMaterial) throw new InvalidOperationException("A lit surface with light normals kept its standard material.");
            if (meshes[2].SurfaceGetMaterial(0) is not StandardMaterial3D || meshes[3].SurfaceGetMaterial(0) is not StandardMaterial3D) throw new InvalidOperationException("An unshaded surface or one without light normals took the vertex light.");
            // Loaded while the light is on: the quad turned away (normal across the light).
            if (field.LoadModels(Model(1, new(1, 0, 0)), textures) != Error.Ok || meshes[4].SurfaceGetMaterial(0) is not ShaderMaterial) throw new InvalidOperationException("A model loaded under the vertex light was not lit by it.");
            for (int index = 0; index < 3; index++) { var view = new MeshInstance3D { Mesh = meshes[index == 2 ? 4 : index] }; field.Geometry.AddChild(view); }
            var camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 1, KeepAspect = Camera3D.KeepAspectEnum.Height, Position = new(0, 0, 4) }; viewport.AddChild(camera); camera.Current = true;
            async Task<int[]> Drawn()
            {
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var drawn = viewport.GetTexture().GetImage();
                return [drawn.GetPixel(16, 16).R8, drawn.GetPixel(48, 16).R8, drawn.GetPixel(80, 16).R8];
            }
            var lit = await Drawn(); int[] expected = [122, 141, 47];
            for (int index = 0; index < 3; index++)
                if (Math.Abs(lit[index] - expected[index]) > 1) throw new InvalidOperationException($"Vertex light quad {index}: drawn {lit[index]}, expected {expected[index]} (drawn {string.Join(",", lit)}).");
            // The colour limit: the light times the vertex colour (1 here) stops at 1, so the lit quads keep their texel.
            if (field.SetVertexLight(light with { ColourLimit = true }) != Error.Ok) throw new InvalidOperationException("Cannot set a colour-limited vertex light.");
            var held = await Drawn(); int[] heldExpected = [100, 100, 47];
            for (int index = 0; index < 3; index++)
                if (Math.Abs(held[index] - heldExpected[index]) > 1) throw new InvalidOperationException($"Colour-limited quad {index}: drawn {held[index]}, expected {heldExpected[index]}.");
            if (field.SetVertexLight(light) != Error.Ok) throw new InvalidOperationException("Cannot restore the vertex light.");
            // A named light set: its surfaces take only that set's light, and the unnamed light leaves them alone.
            if (field.LoadModels(Model(9, new(0, 0, 1), set: "objects"), textures) != Error.Ok || meshes[5].SurfaceGetMaterial(0) is not StandardMaterial3D) throw new InvalidOperationException("A surface of a named light set took the unnamed light.");
            if (field.SetVertexLight(light, "objects") != Error.Ok || meshes[5].SurfaceGetMaterial(0) is not ShaderMaterial || field.SetLight("objects") != light) throw new InvalidOperationException("A named light set's surface was not lit by its light.");
            if (field.SetVertexLight(null, "objects") != Error.Ok || meshes[5].SurfaceGetMaterial(0) is not StandardMaterial3D || meshes[0].SurfaceGetMaterial(0) is not ShaderMaterial) throw new InvalidOperationException("Clearing a named set's light touched the wrong surfaces.");
            if (field.SetVertexLight(null) != Error.Ok || meshes[0].SurfaceGetMaterial(0) is not StandardMaterial3D || meshes[4].SurfaceGetMaterial(0) is not StandardMaterial3D) throw new InvalidOperationException("A cleared vertex light kept its shader materials.");
            var plain = await Drawn();
            if (plain[0] == lit[0] && plain[1] == lit[1]) throw new InvalidOperationException("The cleared vertex light drew as before.");
            GD.Print($"WOL_VERTEX_LIGHT_CONTRACTS_PASS drawn={string.Join(",", lit)} expected=122,141,47 custom0_lengths=1 restored=1 later_models=1 refused=2 light_sets=1");
        }
        finally { viewport.QueueFree(); }
    }
}
