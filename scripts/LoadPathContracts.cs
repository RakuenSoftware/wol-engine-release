using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Wol.Engine.World;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.Contracts;

/// <summary>
/// Load-path speed without changed results: <see cref="CharacterAsset.Load"/> reads each per-animation table once (hold,
/// loop, instant, layered, motion, event and loop-start entries still apply to exactly their clips);
/// <see cref="FieldScene.LoadModels"/> builds the same surfaces from a packed vertex list as from a variant list, and keeps
/// a group's own normals when it carries them; and
/// <see cref="FieldScene.RoundCurvedModels"/>, which classifies and refines models on the worker pool, shows the same
/// geometry as the one-model <see cref="FieldScene.RoundModel"/> refinement.
/// </summary>
public partial class LoadPathContracts : Node
{
    public override async void _Ready()
    {
        try
        {
            Characters(); Models(); OwnNormals(); Rounding(); await BackgroundRounding();
            GD.Print("LOAD_PATH_PASS character_tables=1 plain_tree=1 packed_vertices=1 parallel_rounding=1 kept_arrays=1 background_rounding=1 light_normals_kept=1 own_normals_kept=1"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private static void Characters()
    {
        using var image = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8); var picture = ImageTexture.CreateFromImage(image);
        GDictionary Sample(int ticks) => new() { ["frame"] = 1, ["ticks"] = ticks };
        var definition = new GDictionary
        {
            ["schema"] = 1, ["frames"] = new GDictionary { ["1"] = new GDictionary { ["offset"] = new GArray { 0, 0 } } },
            ["animations"] = new GDictionary { ["hold.0"] = new GArray { Sample(2), Sample(2) }, ["walk.0"] = new GArray { Sample(1) }, ["plain.0"] = new GArray { Sample(3) } },
            ["completion"] = new GDictionary { ["hold.0"] = "hold" }, ["loops"] = new GDictionary { ["plain.0"] = true, ["walk.0"] = false },
            ["instant_animations"] = new GArray { "plain.0" }, ["loop_starts"] = new GDictionary { ["hold.0"] = 2 },
            ["motions"] = new GDictionary { ["walk.0"] = new GArray { .5 } },
            ["events"] = new GDictionary { ["hold.0"] = new GArray { new GDictionary { ["tick"] = 1, ["type"] = "marker", ["name"] = "step" } } },
        };
        var images = new GDictionary { ["1"] = picture };
        static void Check(CharacterAsset asset)
        {
            if (!asset.Definition.HoldCompletion["hold.0"] || asset.Definition.HoldCompletion["walk.0"] || asset.Definition.HoldCompletion["plain.0"]) throw new Exception("Completion applied to the wrong clips.");
            if (asset.Frames.GetAnimationLoop("hold.0") || asset.Frames.GetAnimationLoop("walk.0") || !asset.Frames.GetAnimationLoop("plain.0")) throw new Exception("Loop flags applied to the wrong clips (an authored false must beat the walk default).");
            if (!asset.Clips["plain.0"].Instant || asset.Clips["hold.0"].Instant || asset.Clips["hold.0"].LoopFrom != 2 || asset.Clips["walk.0"].LoopFrom != 0) throw new Exception("Instant or loop-start entries applied to the wrong clips.");
            if (asset.Clips["walk.0"].Motion.Length != 1 || asset.Clips["hold.0"].Motion.Length != 0 || asset.Clips["hold.0"].Markers.Length != 1 || asset.Clips["walk.0"].Markers.Length != 0) throw new Exception("Motion or event entries applied to the wrong clips.");
            if (asset.Frames.GetFrameCount("hold.0") != 2 || !Mathf.IsEqualApprox(asset.Frames.GetAnimationSpeed("plain.0"), 30)) throw new Exception("Clip frames or speed changed.");
            if (asset.Clips["hold.0"].Markers[0].Name != "step" || asset.Clips["hold.0"].Ends[^1] != 4 || asset.Clips["hold.0"].Name.ToString() != "hold.0" || asset.Directions["hold"][4] != "hold.4") throw new Exception("Markers, clip ends, names or directions changed.");
        }
        if (CharacterAsset.Load(definition, images, 30, out var asset) != Error.Ok) throw new Exception("The character did not load.");
        using (asset) Check(asset);
        // The decoders' plain tree (no Godot container) loads through the same loader into the same bank.
        var plain = (Dictionary<string, object?>)CharacterAsset.Plain(definition)!;
        if (CharacterAsset.Load(plain, new Dictionary<string, Texture2D> { ["1"] = picture }, 30, out var direct) != Error.Ok) throw new Exception("The plain character tree did not load.");
        using (direct) Check(direct);
        if (CharacterAsset.Load(new Dictionary<string, object?> { ["schema"] = 2 }, new Dictionary<string, Texture2D>(), 30, out var rejected) != Error.InvalidData) throw new Exception("A wrong schema was accepted.");
        rejected.Dispose();
    }

    private static GDictionary Model(Variant vertices, Variant uv, Variant colors) => new()
    {
        ["blocks"] = new GArray { new GDictionary { ["groups"] = new GArray { new GDictionary { ["vertices"] = vertices, ["uv"] = uv, ["colors"] = colors, ["texture"] = "", ["cull"] = "back" } } } },
    };

    private static void Models()
    {
        float[] p = { 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 }, t = { 0, 0, 1, 0, 0, 1, 1, 1, 0, 1, 1, 0 }, c = Enumerable.Repeat(.5f, 24).ToArray();
        static GArray Listed(float[] values) { var list = new GArray(); foreach (float value in values) list.Add(value); return list; }
        var packed = new FieldScene(); var listed = new FieldScene();
        if (packed.LoadModels(new GArray { Model(p, t, c) }, new GDictionary()) != Error.Ok || listed.LoadModels(new GArray { Model(Listed(p), Listed(t), Listed(c)) }, new GDictionary()) != Error.Ok) throw new Exception("A model list did not load.");
        using var a = packed.ModelMeshes[0].SurfaceGetArrays(0); using var b = listed.ModelMeshes[0].SurfaceGetArrays(0);
        if (!a[(int)Mesh.ArrayType.Vertex].AsVector3Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Vertex].AsVector3Array()) || !a[(int)Mesh.ArrayType.Normal].AsVector3Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Normal].AsVector3Array()) ||
            !a[(int)Mesh.ArrayType.TexUV].AsVector2Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.TexUV].AsVector2Array()) || !a[(int)Mesh.ArrayType.Color].AsColorArray().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Color].AsColorArray()) ||
            a[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length != 6) throw new Exception("Packed and listed vertices built different surfaces.");
        if (packed.ModelMeshes[0].GetSurfaceCount() != 1 || ((BaseMaterial3D)packed.ModelMeshes[0].SurfaceGetMaterial(0)).CullMode != BaseMaterial3D.CullModeEnum.Back) throw new Exception("The packed model's surface or material changed.");
        packed.Free(); listed.Free();
    }

    /// <summary>A group's own normals: a group that carries them keeps them (the surface lights by them, not by the
    /// faces' own), and normals that do not fit the vertices or are not a direction are refused.</summary>
    private static void OwnNormals()
    {
        static GDictionary Group(GDictionary model) => (GDictionary)((GArray)((GDictionary)((GArray)model["blocks"])[0])["groups"])[0];
        float[] p = { 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 }, t = { 0, 0, 1, 0, 0, 1, 1, 1, 0, 1, 1, 0 }, c = Enumerable.Repeat(.5f, 24).ToArray();
        var field = new FieldScene();
        var carried = Model(p, t, c);
        Group(carried)["normals"] = Enumerable.Repeat(new float[] { 0, 0, 1 }, 6).SelectMany(x => x).ToArray();
        if (field.LoadModels(new GArray { carried }, new GDictionary()) != Error.Ok) throw new Exception("A model with its own normals did not load.");
        using var arrays = field.ModelMeshes[0].SurfaceGetArrays(0);
        var kept = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        // The mesh keeps its normals in a 16-bit form, so they are compared with room for that.
        if (kept.Length != 6) throw new Exception("The model did not keep its own normals.");
        foreach (var normal in kept) if (normal.DistanceTo(Vector3.Back) > 0.001f) throw new Exception("The model did not keep its own normals.");
        // Normals that do not fit the vertices, or that are not a direction, are refused.
        var shortOnes = Model(p, t, c);
        Group(shortOnes)["normals"] = new float[] { 0, 0, 1 };
        if (field.LoadModels(new GArray { shortOnes }, new GDictionary()) != Error.InvalidData) throw new Exception("Normals that do not fit the vertices were accepted.");
        var noDirection = Model(p, t, c);
        Group(noDirection)["normals"] = Enumerable.Repeat(new float[] { 0, 0, 0 }, 6).SelectMany(x => x).ToArray();
        if (field.LoadModels(new GArray { noDirection }, new GDictionary()) != Error.InvalidData) throw new Exception("A normal that is not a direction was accepted.");
        field.Free();
    }

    /// <summary>An open n-sided pipe (a curved model) and a box (not curved), each placed by its own actor.</summary>
    private static FieldScene Scene(Node parent, bool loaded = false, bool lit = false)
    {
        var field = new FieldScene(); parent.AddChild(field); field.SetProcess(false); field.SetPhysicsProcess(false);
        foreach (int sides in new[] { 6, 4, 8 })
        {
            var vertices = new List<Vector3>();
            for (int side = 0; side < sides; side++)
            {
                float a = side * Mathf.Tau / sides, b = (side + 1) % sides * Mathf.Tau / sides;
                var left = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)); var right = new Vector3(Mathf.Cos(b), 0, Mathf.Sin(b));
                vertices.AddRange([left, right, left + Vector3.Up * 1.5f, right, right + Vector3.Up * 1.5f, left + Vector3.Up * 1.5f]);
            }
            if (loaded)
            {
                // Through the scene's model builder: rounding then reads the corner arrays the builder kept.
                var flat = vertices.SelectMany(point => new[] { point.X, point.Y, point.Z }).ToArray();
                var model = Model(flat, new float[vertices.Count * 2], Enumerable.Repeat(1f, vertices.Count * 4).ToArray());
                // Light normals (the vertex light's custom channel): each vertex its own, lengths kept.
                if (lit) ((GDictionary)((GArray)((GDictionary)((GArray)model["blocks"])[0])["groups"])[0])["light_normals"] = vertices.SelectMany(point => new[] { point.X * .5f, 1f, point.Z * .5f }).ToArray();
                if (field.LoadModels(new GArray { model }, new GDictionary()) != Error.Ok) throw new Exception("A built model did not load.");
            }
            else
            {
                var mesh = new ArrayMesh(); using var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max); arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays); mesh.SurfaceSetMaterial(0, new StandardMaterial3D());
                field.ModelMeshes.Add(mesh);
            }
            var actor = new Node3D(); field.AddChild(actor); string id = "m" + (field.ModelMeshes.Count - 1); field.Actors.Add(id, actor);
            if (field.SetModel(id, field.ModelMeshes.Count - 1) != Error.Ok) throw new Exception("A model did not attach.");
        }
        return field;
    }

    /// <summary>A load's background pass (<see cref="FieldScene.BeginCurvedModelRounding"/>) shows the authored meshes until
    /// it completes, then exactly the synchronous pass's meshes; a synchronous pass started meanwhile supersedes it.</summary>
    private async System.Threading.Tasks.Task BackgroundRounding()
    {
        var expected = Scene(this); expected.RoundCurvedModels = true;
        var background = Scene(this);
        background.RoundCurvedModelsInBackground(true);
        if (!background.RoundingPending) throw new Exception("The background pass did not start.");
        for (int model = 0; model < background.ModelMeshes.Count; model++) if (background.DisplayedModelMesh(model) != background.ModelMeshes[model]) throw new Exception("A model changed before the background pass completed.");
        for (int frame = 0; frame < 600 && !background.ShowCompletedRounding(); frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (background.RoundingPending) throw new Exception("The background pass never completed.");
        for (int model = 0; model < background.ModelMeshes.Count; model++)
        {
            var shown = background.DisplayedModelMesh(model); var reference = expected.DisplayedModelMesh(model);
            if ((shown == background.ModelMeshes[model]) != (reference == expected.ModelMeshes[model])) throw new Exception($"Model {model}: the background pass rounded differently.");
            for (int surface = 0; surface < shown.GetSurfaceCount() && shown != background.ModelMeshes[model]; surface++)
            {
                using var a = shown.SurfaceGetArrays(surface); using var b = reference.SurfaceGetArrays(surface);
                if (!a[(int)Mesh.ArrayType.Vertex].AsVector3Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Vertex].AsVector3Array())) throw new Exception($"Model {model}: the background pass built different geometry.");
            }
        }
        // Light normals ride through a background pass: the rounded surface keeps the custom channel, one normal a corner,
        // each the source's or a blend of two sources' (the refinement's midpoints), exactly as the synchronous pass makes them.
        var litSync = Scene(this, loaded: true, lit: true); litSync.RoundCurvedModels = true;
        var litBackground = Scene(this, loaded: true, lit: true); litBackground.RoundCurvedModelsInBackground(true);
        for (int frame = 0; frame < 600 && !litBackground.ShowCompletedRounding(); frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        int litRounded = 0;
        for (int model = 0; model < litBackground.ModelMeshes.Count; model++)
        {
            var shown = litBackground.DisplayedModelMesh(model); var reference = litSync.DisplayedModelMesh(model);
            if (shown == litBackground.ModelMeshes[model]) continue;
            litRounded++;
            for (int surface = 0; surface < shown.GetSurfaceCount(); surface++)
            {
                if ((shown.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FormatCustom0) == 0) throw new Exception($"Model {model}: the background pass dropped the light normals.");
                using var a = shown.SurfaceGetArrays(surface); using var b = reference.SurfaceGetArrays(surface);
                var lights = a[(int)Mesh.ArrayType.Custom0].AsFloat32Array();
                if (lights.Length != a[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length * 3 || !lights.AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Custom0].AsFloat32Array())) throw new Exception($"Model {model}: the background pass changed the light normals.");
            }
        }
        if (litRounded == 0) throw new Exception("No lit contract model was rounded.");
        // Superseded: a pass begun and then replaced by turning rounding off leaves every model as authored.
        background.BeginCurvedModelRounding(); background.RoundCurvedModels = false;
        for (int frame = 0; frame < 30; frame++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); background.ShowCompletedRounding(); }
        for (int model = 0; model < background.ModelMeshes.Count; model++) if (background.DisplayedModelMesh(model) != background.ModelMeshes[model]) throw new Exception("A superseded background pass still showed its meshes.");
    }

    private void Rounding()
    {
        var parallel = Scene(this); parallel.RoundCurvedModels = true;
        var serial = Scene(this);
        for (int model = 0; model < serial.ModelMeshes.Count; model++)
        {
            var report = serial.ModelCurvatureOf(model) ?? throw new Exception("A contract model could not be classified.");
            bool curved = report.Curved;
            if (curved && serial.RoundModel(model, report.Subdivisions, 0, 1, 89, roundCircles: true) != Error.Ok) throw new Exception("The serial refinement failed.");
            var shown = parallel.DisplayedModelMesh(model); var expected = serial.DisplayedModelMesh(model);
            if ((shown == parallel.ModelMeshes[model]) == curved) throw new Exception($"Model {model}: the parallel pass {(curved ? "left a curved model as authored" : "refined a model that is not curved")}.");
            if (!curved) continue;
            if (shown.GetSurfaceCount() != expected.GetSurfaceCount()) throw new Exception("The parallel pass built a different surface count.");
            for (int surface = 0; surface < shown.GetSurfaceCount(); surface++)
            {
                using var a = shown.SurfaceGetArrays(surface); using var b = expected.SurfaceGetArrays(surface);
                if (!a[(int)Mesh.ArrayType.Vertex].AsVector3Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Vertex].AsVector3Array()) ||
                    !a[(int)Mesh.ArrayType.Normal].AsVector3Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Normal].AsVector3Array()))
                    throw new Exception($"Model {model} surface {surface}: the parallel pass built different geometry.");
                if (shown.SurfaceGetMaterial(surface) != parallel.ModelMeshes[model].SurfaceGetMaterial(surface)) throw new Exception("The parallel pass lost the source material.");
            }
        }
        // Models from the builder round from its kept corner arrays to the same geometry as from the server's copy.
        var built = Scene(this, loaded: true); built.RoundCurvedModels = true;
        for (int model = 0; model < built.ModelMeshes.Count; model++)
        {
            var shown = built.DisplayedModelMesh(model); var expected = parallel.DisplayedModelMesh(model);
            if ((shown == built.ModelMeshes[model]) != (expected == parallel.ModelMeshes[model]) || shown.GetSurfaceCount() != expected.GetSurfaceCount()) throw new Exception($"Model {model}: kept arrays and read-back arrays rounded differently.");
            for (int surface = 0; surface < shown.GetSurfaceCount(); surface++)
            {
                using var a = shown.SurfaceGetArrays(surface); using var b = expected.SurfaceGetArrays(surface);
                if (!a[(int)Mesh.ArrayType.Vertex].AsVector3Array().AsSpan().SequenceEqual(b[(int)Mesh.ArrayType.Vertex].AsVector3Array())) throw new Exception($"Model {model}: kept arrays built different rounded geometry.");
            }
        }
        parallel.RoundCurvedModels = false;
        for (int model = 0; model < parallel.ModelMeshes.Count; model++) if (parallel.DisplayedModelMesh(model) != parallel.ModelMeshes[model]) throw new Exception("Turning rounding off did not restore every model.");
    }
}
