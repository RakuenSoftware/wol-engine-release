using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    /// <summary>A triangle corner; <paramref name="Light"/> carries a surface's light normal (custom channel 0, the vertex
    /// light's) through the refinement.</summary>
    private readonly record struct ModelCorner(int Vertex, Vector2 Uv, Color Color, Vector3 Normal = default, Vector3 Light = default, ModelOrderCorners Order = default);
    /// <summary>A corner's ordering-table corners (custom channels 1..3, FieldSceneOrderingTable): its source primitive's, kept by every
    /// triangle refined from it.</summary>
    private readonly record struct ModelOrderCorners(Vector4 A, Vector4 B, Vector4 C);
    private readonly record struct ModelTriangle(ModelCorner A, ModelCorner B, ModelCorner C, int Surface, bool Refine, int Tube = -1, bool Band = false);
    private readonly Dictionary<int, (ArrayMesh Mesh, string Key)> _roundedModels = new();
    private bool _roundCurvedModels;

    /// <summary>Display enhancement: every model's straight-segment approximations of round shapes (rings, rims, domes,
    /// arches, discs, wheels) are drawn as circles, decided from the geometry by <see cref="ModelCurvature"/>. Flat and
    /// sharp geometry, ground, backdrop shells, billboards and blended overlays stay exact. Source meshes, collision and
    /// positions never change; turning it off restores the original meshes.</summary>
    public bool RoundCurvedModels
    {
        get => _roundCurvedModels;
        set { if (_roundCurvedModels == value) return; _roundCurvedModels = value; var result = ApplyCurvedModelRounding(); if (result != Error.Ok) PresentationFailed?.Invoke("Rounded model display: " + result); }
    }

    /// <summary>Applies <see cref="RoundCurvedModels"/> to every model. Models that cannot be refined (skinned or
    /// morphing) keep their source mesh.</summary>
    public Error ApplyCurvedModelRounding()
    {
        _roundingPending = null; _roundingGeneration++;   // a background pass still running is superseded
        var jobs = PrepareRounding(out var compute); compute();
        return ShowRounding(jobs);
    }

    /// <summary>
    /// <see cref="ApplyCurvedModelRounding"/> for a scene's load: the models are read now and shown as authored; their
    /// welding, classification and refinement run in the background and each rounded display mesh replaces its source on
    /// the first processed frame after the pass completes (a load is behind a held or black picture meanwhile). A later
    /// <see cref="ApplyCurvedModelRounding"/> supersedes a pass still running.
    /// </summary>
    public void BeginCurvedModelRounding()
    {
        int generation = ++_roundingGeneration;
        var jobs = PrepareRounding(out var compute);
        if (jobs.Count == 0) { ShowRounding(jobs); return; }
        _roundingWork.RemoveAll(work => work.IsCompleted);
        var work = System.Threading.Tasks.Task.Run(compute);
        _roundingWork.Add(work);   // kept even when superseded: the scene's deletion waits for every pass it started
        _roundingPending = (generation, jobs, work);
    }

    /// <summary>Every background pass this scene started and that may still run, superseded ones included. A pass builds
    /// Godot resources, so none may outlive the scene: one still running when the process quits constructs a mesh after
    /// the engine's teardown and crashes the exit.</summary>
    private readonly List<System.Threading.Tasks.Task> _roundingWork = new();

    /// <summary>Supersedes every background pass and waits for them to stop (each stops at its next model).</summary>
    private void EndCurvedModelRounding()
    {
        _roundingPending = null; _roundingGeneration++;
        try { System.Threading.Tasks.Task.WaitAll(_roundingWork.ToArray()); } catch (AggregateException) { }
        _roundingWork.Clear();
    }

    /// <summary>Sets <see cref="RoundCurvedModels"/> with the change shown by a background pass
    /// (<see cref="BeginCurvedModelRounding"/>) instead of at once.</summary>
    public void RoundCurvedModelsInBackground(bool value) { _roundCurvedModels = value; BeginCurvedModelRounding(); }

    /// <summary>A background rounding pass is still running.</summary>
    public bool RoundingPending => _roundingPending != null;

    /// <summary>Shows a completed background pass (<see cref="BeginCurvedModelRounding"/>); the scene calls it each processed
    /// frame. False while the pass still runs.</summary>
    public bool ShowCompletedRounding()
    {
        if (_roundingPending is not { } pending) return true;
        if (!pending.Work.IsCompleted) return false;
        _roundingPending = null;
        if (pending.Generation != _roundingGeneration) return true;
        Error result;
        try { pending.Work.GetAwaiter().GetResult(); result = ShowRounding(pending.Jobs); }
        catch (Exception error) { PresentationFailed?.Invoke("Rounded model display: " + error.Message); return true; }
        if (result != Error.Ok) PresentationFailed?.Invoke("Rounded model display: " + result);
        if (Camera != null && Geometry != null) WarmUpDrawingsUnder(Geometry);   // the rounded meshes' first draw, like the load's
        return true;
    }

    private (int Generation, List<RoundingJob> Jobs, System.Threading.Tasks.Task Work)? _roundingPending;
    private int _roundingGeneration;

    /// <summary>Reads every model (main thread) and returns the pure part of the pass: welding, classification, refinement
    /// and refinement into plain per-corner arrays on the worker pool. No Godot object is made there: each rounded display
    /// mesh is built from the arrays on the main thread when the pass is shown.</summary>
    private List<RoundingJob> PrepareRounding(out Action compute)
    {
        var jobs = new List<RoundingJob>();
        for (int model = 0; model < ModelMeshes.Count; model++)
        {
            if (!_roundCurvedModels || ModelMeshes[model].GetBlendShapeCount() != 0) { Restore(model); continue; }
            if (Gather(ModelMeshes[model], out var surfaces) != Error.Ok) { Restore(model); continue; }
            var materials = new Material[surfaces.Length]; for (int surface = 0; surface < materials.Length; surface++) materials[surface] = ModelMeshes[model].SurfaceGetMaterial(surface);
            jobs.Add(new RoundingJob { Model = model, Sources = surfaces, Materials = materials, Surfaces = surfaces.Length, Scale = ProfileScale(model), Previous = _roundedModels.TryGetValue(model, out var shown) ? shown.Key : null });
        }
        float groundSize = HasBounds ? GroundShare * SceneExtent : 0, extent = SceneExtent; bool bounded = HasBounds;
        int generation = _roundingGeneration;
        compute = () => System.Threading.Tasks.Parallel.ForEach(jobs, (job, loop) =>
        {
            if (System.Threading.Volatile.Read(ref _roundingGeneration) != generation) { loop.Stop(); return; }   // superseded or ending
            if (Weld(job.Sources, out var positions, out var triangles, out var eligible) != Error.Ok) { job.Restore = true; return; }
            var faces = new List<(int, int, int)>(triangles.Count);
            foreach (var triangle in triangles) faces.Add((triangle.A.Vertex, triangle.B.Vertex, triangle.C.Vertex));
            job.Report = ModelCurvature.Classify(positions, faces, eligible, groundSize, profile => (bounded ? profile.Radius * job.Scale * 2 / extent : 0) >= EnclosureShare);
            if (!job.Report.Curved) return;
            job.Key = $"auto:{job.Report.Subdivisions}";
            if (job.Previous == job.Key) return;
            job.Result = RefineRounded(positions, triangles, job.Surfaces, job.Report.Subdivisions, 0, 1, 89, job.Report, out var arrays);
            if (job.Result == Error.Ok) job.Arrays = arrays;
        });
        return jobs;
    }

    /// <summary>Shows a completed pass's results, building each rounded display mesh (main thread).</summary>
    private Error ShowRounding(List<RoundingJob> jobs)
    {
        foreach (var job in jobs)
        {
            if (job.Restore || job.Report == null || !job.Report.Curved) { Restore(job.Model); continue; }
            if (job.Arrays == null && job.Result == Error.Ok) continue;   // already shown with this key
            var result = job.Result == Error.Ok ? ShowRounded(job.Model, job.Key, RoundedMesh(job.Arrays!, job.Materials)) : job.Result;
            if (result != Error.Ok) { Restore(job.Model); if (result != Error.Unavailable) return result; }
        }
        return Error.Ok;
    }

    private sealed class RoundingJob
    {
        public int Model, Surfaces; public float Scale; public string Key = ""; public string? Previous; public bool Restore;
        public SurfaceSource[] Sources = null!; public Material[] Materials = null!;
        public ModelCurvatureReport? Report; public Error Result = Error.Ok; public SurfaceArrays[]? Arrays;
    }

    /// <summary>One refined surface's per-corner arrays.</summary>
    private sealed record SurfaceArrays(Vector3[] Vertices, Vector3[] Normals, Vector2[] Uvs, Color[] Colors, float[]? Lights = null, float[]? Order = null);

    /// <summary>The scale <see cref="ProfileShare"/> applies to a model's profiles (its first instance's).</summary>
    private float ProfileScale(int model)
    {
        foreach (var view in _modelViews) if (view.Model && view.View is MeshInstance3D mesh && (mesh.Mesh == ModelMeshes[model] || mesh.Mesh == DisplayedModelMesh(model))) return mesh.Transform.Basis.Scale.X * mesh.GetParent<Node3D>().Scale.X;
        return 1;
    }

    /// <summary>The mesh a model's instances display: its prepared rounded mesh, or the source mesh.</summary>
    public ArrayMesh DisplayedModelMesh(int model) => _roundedModels.TryGetValue(model, out var rounded) ? rounded.Mesh : ModelMeshes[model];

    /// <summary>The authored mesh behind a displayed mesh (itself when it is not a rounded display).</summary>
    public Mesh SourceMeshOf(Mesh shown) { foreach (var pair in _roundedModels) if (pair.Value.Mesh == shown) return ModelMeshes[pair.Key]; return shown; }

    /// <summary>The scene's largest horizontal size.</summary>
    public float SceneExtent => HasBounds ? Math.Max(Bounds.Size.X, Bounds.Size.Z) : float.PositiveInfinity;

    /// <summary>A profile's diameter over the scene's largest horizontal size (instances placed with their scale).</summary>
    public float ProfileShare(int model, CurvedProfile profile)
    {
        float scale = ProfileScale(model);
        return HasBounds ? profile.Radius * scale * 2 / SceneExtent : 0;
    }

    /// <summary>Share of the scene's size from which a profile is the scene's surrounding shell (a backdrop or sky
    /// cylinder spanning the scene), not an object in it.</summary>
    public const float EnclosureShare = .75f;

    /// <summary>Share of the scene's size from which an uneven, mostly level piece is ground (terrain, floors).</summary>
    public const float GroundShare = .25f;

    private bool Encloses(int model, CurvedProfile profile) => ProfileShare(model, profile) >= EnclosureShare;

    /// <summary>Classifies one model's geometry (null for skinned/morphing or non-triangle models).</summary>
    public ModelCurvatureReport? ModelCurvatureOf(int model)
    {
        if ((uint)model >= ModelMeshes.Count) return null;
        return Collect(ModelMeshes[model], out var positions, out var triangles, out var eligible) != Error.Ok ? null : Classify(model, positions, triangles, eligible);
    }

    private ModelCurvatureReport Classify(int model, List<Vector3> positions, List<ModelTriangle> triangles, List<bool> eligible)
    {
        var faces = new List<(int, int, int)>(triangles.Count);
        foreach (var triangle in triangles) faces.Add((triangle.A.Vertex, triangle.B.Vertex, triangle.C.Vertex));
        return ModelCurvature.Classify(positions, faces, eligible, HasBounds ? GroundShare * SceneExtent : 0, profile => Encloses(model, profile));
    }

    /// <summary>Prepare a scene-owned rounded display mesh once. Source meshes, materials,
    /// authored topology, collision and event coordinates remain unchanged. <paramref name="roundCircles"/> refines the
    /// circular profiles <see cref="ModelCurvature"/> finds onto true circles.</summary>
    public Error RoundModel(int model, int subdivisions = 2, float strength = .65f, float maxDisplacement = .2f, float creaseAngleDegrees = 65, bool roundCircles = false)
    {
        if ((uint)model >= ModelMeshes.Count || subdivisions is < 0 or > 3 || !float.IsFinite(strength) || strength is < 0 or > 1 || strength == 0 && !roundCircles ||
            !float.IsFinite(maxDisplacement) || maxDisplacement <= 0 || !float.IsFinite(creaseAngleDegrees) || creaseAngleDegrees is <= 0 or >= 90) return Error.InvalidParameter;
        if (subdivisions == 0) { Restore(model); return Error.Ok; }
        ModelCurvatureReport? report = null;
        if (roundCircles)
        {
            if (Collect(ModelMeshes[model], out var positions, out var triangles, out var eligible) is var collected && collected != Error.Ok) return collected;
            report = Classify(model, positions, triangles, eligible);
            if (!report.Curved && strength == 0) return Error.Ok;
        }
        return BuildRounded(model, subdivisions, strength, maxDisplacement, creaseAngleDegrees, report, $"{subdivisions}:{strength}:{maxDisplacement}:{creaseAngleDegrees}:{roundCircles}");
    }

    private void Restore(int model)
    {
        if (!_roundedModels.Remove(model, out var previous)) return;
        foreach (var view in _modelViews) if (view.Model && view.View is MeshInstance3D mesh && mesh.Mesh == previous.Mesh) { ReleaseDepthCue(mesh); ReleaseOrdering(mesh); mesh.Mesh = ModelMeshes[model]; }
        _lightNormalSurfaces.RemoveAll(entry => entry.Mesh == previous.Mesh);
        previous.Mesh.Dispose();
    }

    /// <summary>One triangle surface's corner arrays as built (or read back), and whether it is shape geometry.</summary>
    private sealed record SurfaceSource(Vector3[] Vertices, Vector2[] Uvs, Color[]? Colors, int[]? Indices, bool Shape, float[]? Lights = null, float[]? Order = null);
    /// <summary>The corner arrays each built model mesh was made from (<see cref="LoadModels"/>), so rounding need not read
    /// them back from the rendering server.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ArrayMesh, SurfaceSource[]> _modelSources = new();

    private static bool ShapeMaterial(Material? material) => material is not BaseMaterial3D standard || standard.BillboardMode == BaseMaterial3D.BillboardModeEnum.Disabled && standard.Transparency != BaseMaterial3D.TransparencyEnum.Alpha;

    /// <summary>A static triangle mesh's surfaces (main thread: reads the mesh); Unavailable for skinned, morphing or
    /// non-triangle meshes. Shape marks faces of ordinary opaque/cut-out materials (billboards and blended overlays are not
    /// shape geometry).</summary>
    private Error Gather(ArrayMesh source, out SurfaceSource[] surfaces)
    {
        surfaces = [];
        if (source.GetBlendShapeCount() != 0) return Error.Unavailable;
        int count = source.GetSurfaceCount();
        if (_modelSources.TryGetValue(source, out var built) && built.Length == count)
        {
            surfaces = new SurfaceSource[count];
            for (int surface = 0; surface < count; surface++) surfaces[surface] = built[surface] with { Shape = ShapeMaterial(source.SurfaceGetMaterial(surface)) };
            return Error.Ok;
        }
        var read = new SurfaceSource[count];
        for (int surface = 0; surface < count; surface++)
        {
            if (source.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) return Error.Unavailable;
            using var arrays = source.SurfaceGetArrays(surface);
            if (arrays[(int)Mesh.ArrayType.Bones].VariantType != Variant.Type.Nil) return Error.Unavailable;
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var uvs = arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.Nil ? new Vector2[vertices.Length] : arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var colors = arrays[(int)Mesh.ArrayType.Color].VariantType == Variant.Type.Nil ? null : arrays[(int)Mesh.ArrayType.Color].AsColorArray();
            var indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            // A surface with light normals (custom channel 0, three floats a vertex): each corner keeps its own.
            var lights = (source.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FormatCustom0) != 0 ? arrays[(int)Mesh.ArrayType.Custom0].AsFloat32Array() : null;
            if (lights != null && lights.Length != vertices.Length * 3) return Error.InvalidData;
            // Ordering-table corners (custom channels 1..3, four floats each a vertex) ride along unchanged.
            float[]? order = null;
            if ((source.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FormatCustom3) != 0)
            {
                var o1 = arrays[(int)Mesh.ArrayType.Custom1].AsFloat32Array(); var o2 = arrays[(int)Mesh.ArrayType.Custom2].AsFloat32Array(); var o3 = arrays[(int)Mesh.ArrayType.Custom3].AsFloat32Array();
                if (o1.Length != vertices.Length * 4 || o2.Length != o1.Length || o3.Length != o1.Length) return Error.InvalidData;
                order = new float[vertices.Length * 12];
                for (int i = 0; i < vertices.Length; i++) for (int k = 0; k < 4; k++) { order[i * 12 + k] = o1[i * 4 + k]; order[i * 12 + 4 + k] = o2[i * 4 + k]; order[i * 12 + 8 + k] = o3[i * 4 + k]; }
            }
            read[surface] = new(vertices, uvs, colors, indices, ShapeMaterial(source.SurfaceGetMaterial(surface)), lights, order);
        }
        surfaces = read; return Error.Ok;
    }

    /// <summary>Welded positions and per-corner triangles of gathered surfaces (plain arithmetic: any thread).</summary>
    private static Error Weld(SurfaceSource[] surfaces, out List<Vector3> positions, out List<ModelTriangle> triangles, out List<bool> eligible)
    {
        positions = new(); triangles = new(); eligible = new(); var addresses = new Dictionary<Vector3, int>();
        for (int surface = 0; surface < surfaces.Length; surface++)
        {
            var (vertices, uvs, colors, indices, shape, lights, order) = surfaces[surface];
            if (lights != null && lights.Length != vertices.Length * 3 || order != null && order.Length != vertices.Length * 12) return Error.InvalidData;
            int count = indices?.Length ?? vertices.Length;
            if (count % 3 != 0 || uvs.Length != vertices.Length || colors != null && colors.Length != vertices.Length) return Error.InvalidData;
            var corners = new ModelCorner[3];
            for (int index = 0; index < count; index++)
            {
                int at = indices?[index] ?? index;
                if ((uint)at >= vertices.Length || !vertices[at].IsFinite() || !uvs[at].IsFinite()) return Error.InvalidData;
                if (!addresses.TryGetValue(vertices[at], out int vertex)) { vertex = positions.Count; addresses.Add(vertices[at], vertex); positions.Add(vertices[at]); }
                var orderCorners = order == null ? default : new ModelOrderCorners(new(order[at * 12], order[at * 12 + 1], order[at * 12 + 2], order[at * 12 + 3]), new(order[at * 12 + 4], order[at * 12 + 5], order[at * 12 + 6], order[at * 12 + 7]), new(order[at * 12 + 8], order[at * 12 + 9], order[at * 12 + 10], order[at * 12 + 11]));
                corners[index % 3] = new(vertex, uvs[at], colors?[at] ?? Colors.White, default, lights != null ? new Vector3(lights[at * 3], lights[at * 3 + 1], lights[at * 3 + 2]) : default, orderCorners);
                if (index % 3 == 2) { triangles.Add(new(corners[0], corners[1], corners[2], surface, true)); eligible.Add(shape); }
            }
        }
        return Error.Ok;
    }

    /// <summary>Welded positions and per-corner triangles of a static triangle mesh (<see cref="Gather"/>, <see cref="Weld"/>).</summary>
    private Error Collect(ArrayMesh source, out List<Vector3> positions, out List<ModelTriangle> triangles, out List<bool> eligible)
    {
        positions = new(); triangles = new(); eligible = new();
        var gathered = Gather(source, out var surfaces); if (gathered != Error.Ok) return gathered;
        return Weld(surfaces, out positions, out triangles, out eligible);
    }

    private static Vector3 Blend(Vector3 first, Vector3 second) { var sum = first + (first.Dot(second) < 0 ? -second : second); return sum.IsZeroApprox() ? first : sum.Normalized(); }

    private Error BuildRounded(int model, int subdivisions, float strength, float maxDisplacement, float creaseAngleDegrees, ModelCurvatureReport? report, string key)
    {
        _roundedModels.TryGetValue(model, out var previous);
        if (previous.Mesh != null && previous.Key == key) return Error.Ok;
        var source = ModelMeshes[model];
        var collected = Collect(source, out var positions, out var triangles, out _); if (collected != Error.Ok) return collected;
        var refined = RefineRounded(positions, triangles, source.GetSurfaceCount(), subdivisions, strength, maxDisplacement, creaseAngleDegrees, report, out var arrays);
        return refined != Error.Ok ? refined : CommitRounded(model, key, arrays!);
    }

    /// <summary>The rounded geometry of one model (plain arithmetic on the collected lists; no engine objects), as one
    /// set of per-corner arrays per surface.</summary>
    private static Error RefineRounded(List<Vector3> positions, List<ModelTriangle> triangles, int surfaces, int subdivisions, float strength, float maxDisplacement, float creaseAngleDegrees, ModelCurvatureReport? report, out SurfaceArrays[]? output)
    {
        output = null;
        var circles = new List<CurvedProfile>(); var circleEdges = new Dictionary<(int A, int B), int>(); var tubes = new List<(CurvedProfile A, CurvedProfile B)>();
        if (report != null)
        {
            circles.AddRange(report.Profiles);
            for (int profile = 0; profile < circles.Count; profile++) if (circles[profile].Kind != CurvedProfileKind.Curve) foreach (var (a, b) in circles[profile].Edges) circleEdges.TryAdd(a < b ? (a, b) : (b, a), profile);
            // Plain refinement (strength 0) only touches the pieces that hold a profile; the rest stays as authored.
            if (strength == 0)
                for (int index = 0; index < triangles.Count; index++)
                {
                    int piece = report.Component[triangles[index].A.Vertex];
                    triangles[index] = triangles[index] with { Refine = piece >= 0 && report.Components[piece] == ExactReason.None };
                }
            foreach (var edge in circleEdges)
            {
                var circle = circles[edge.Value];
                foreach (int vertex in new[] { edge.Key.A, edge.Key.B })
                {
                    var radial = positions[vertex] - circle.Center; radial -= circle.Normal * radial.Dot(circle.Normal);
                    positions[vertex] = circle.Center + radial.Normalized() * circle.Radius;
                }
            }
            // Triangles whose corners all lie on two parallel coaxial profiles are the side of a cylinder or frustum;
            // their inner points follow it, so cross-sections between the profiles stay round.
            var vertexProfiles = new Dictionary<int, List<int>>();
            foreach (var edge in circleEdges)
                foreach (int vertex in new[] { edge.Key.A, edge.Key.B })
                {
                    if (!vertexProfiles.TryGetValue(vertex, out var list)) { list = new(); vertexProfiles.Add(vertex, list); }
                    if (!list.Contains(edge.Value)) list.Add(edge.Value);
                }
            var tubeOf = new Dictionary<(int, int), int>();
            for (int index = 0; index < triangles.Count; index++)
            {
                var triangle = triangles[index];
                if (!vertexProfiles.TryGetValue(triangle.A.Vertex, out var pa) || !vertexProfiles.TryGetValue(triangle.B.Vertex, out var pb) || !vertexProfiles.TryGetValue(triangle.C.Vertex, out var pc)) continue;
                var candidates = new List<int>(pa); foreach (int p in pb) if (!candidates.Contains(p)) candidates.Add(p); foreach (int p in pc) if (!candidates.Contains(p)) candidates.Add(p);
                int tube = -1;
                for (int i = 0; i < candidates.Count && tube < 0; i++) for (int j = i + 1; j < candidates.Count && tube < 0; j++)
                {
                    int p = candidates[i], q = candidates[j];
                    bool covers(List<int> list) => list.Contains(p) || list.Contains(q);
                    if (!covers(pa) || !covers(pb) || !covers(pc)) continue;
                    var first = circles[p]; var second = circles[q]; var axis = second.Center - first.Center;
                    if (axis.LengthSquared() < .0004f || Math.Abs(first.Normal.Dot(second.Normal)) < .995f || Math.Abs(axis.Normalized().Dot(first.Normal)) < .995f) continue;
                    var pair = p < q ? (p, q) : (q, p);
                    if (!tubeOf.TryGetValue(pair, out tube)) { tube = tubes.Count; tubes.Add((circles[pair.Item1], circles[pair.Item2])); tubeOf.Add(pair, tube); }
                }
                if (tube >= 0) triangles[index] = triangle with { Tube = tube };
            }
        }
        // Curved bands: refined faces touching a profile. Their corners take the normal of the neighbouring band faces
        // that bend less than the profiles turn (the facets of one round surface); new edge points then follow the
        // cubic surface through those normals, so walls, domes and roofs between the profiles round off too, while
        // flat faces (equal normals) and creases (different normals) stay straight.
        bool smoothing = report != null && strength == 0;
        if (smoothing)
        {
            var onProfile = new HashSet<int>(); foreach (var profile in report!.Profiles) foreach (int vertex in profile.Vertices) onProfile.Add(vertex);
            float soft = Mathf.Cos(Mathf.DegToRad(Math.Min(ModelCurvature.MaximumTurn, report.MaxSegmentTurn * 1.25f + 5)));
            var faceNormals = new Vector3[triangles.Count]; var areas = new float[triangles.Count]; var incident = new Dictionary<int, List<int>>();
            for (int index = 0; index < triangles.Count; index++)
            {
                var triangle = triangles[index]; var cross = (positions[triangle.B.Vertex] - positions[triangle.A.Vertex]).Cross(positions[triangle.C.Vertex] - positions[triangle.A.Vertex]);
                faceNormals[index] = cross.Normalized(); areas[index] = cross.Length();
                bool inBand = triangle.Refine && areas[index] > 1e-12f && (onProfile.Contains(triangle.A.Vertex) || onProfile.Contains(triangle.B.Vertex) || onProfile.Contains(triangle.C.Vertex));
                triangles[index] = triangle with { Band = inBand };
                if (inBand) foreach (int vertex in new[] { triangle.A.Vertex, triangle.B.Vertex, triangle.C.Vertex }) { if (!incident.TryGetValue(vertex, out var list)) { list = new(); incident.Add(vertex, list); } list.Add(index); }
            }
            Vector3 CornerNormal(int index, int vertex)
            {
                var own = faceNormals[index]; if (!triangles[index].Band) return own; var sum = Vector3.Zero;
                foreach (int other in incident[vertex]) { float alignment = faceNormals[other].Dot(own); if (Math.Abs(alignment) >= soft) sum += faceNormals[other] * Math.Sign(alignment) * areas[other]; }
                return sum.IsZeroApprox() ? own : sum.Normalized();
            }
            for (int index = 0; index < triangles.Count; index++)
            {
                var triangle = triangles[index];
                triangles[index] = triangle with { A = triangle.A with { Normal = CornerNormal(index, triangle.A.Vertex) }, B = triangle.B with { Normal = CornerNormal(index, triangle.B.Vertex) }, C = triangle.C with { Normal = CornerNormal(index, triangle.C.Vertex) } };
            }
        }
        int refined = 0; foreach (var triangle in triangles) if (triangle.Refine && (!smoothing || triangle.Band)) refined++;
        while (subdivisions > 1 && refined * Math.Pow(4, subdivisions) > 50000) subdivisions--;
        if (refined * Math.Pow(4, subdivisions) > 50000) return Error.OutOfMemory;
        float creaseCosine = Mathf.Cos(Mathf.DegToRad(creaseAngleDegrees));
        // Smoothing divides only the edges whose new point still changes the shape: circle and cylinder edges spanning
        // more than ModelCurvature.TargetSegmentTurn and smooth band edges whose end normals turn by more. A face is split
        // at the points of its divided edges (red-green), so flat faces, edges already fine and edges along a cylinder keep
        // their triangles and no T-junctions arise.
        float fine = Mathf.Cos(Mathf.DegToRad(ModelCurvature.TargetSegmentTurn));
        ModelCorner CornerAt(ModelTriangle triangle, int vertex) => triangle.A.Vertex == vertex ? triangle.A : triangle.B.Vertex == vertex ? triangle.B : triangle.C;
        // How closely two points face each other about a tube's axis (the cosine of the angle between them).
        float Across(int tube, Vector3 first, Vector3 second)
        {
            var axis = (tubes[tube].B.Center - tubes[tube].A.Center).Normalized(); first -= tubes[tube].A.Center; second -= tubes[tube].A.Center;
            first -= axis * first.Dot(axis); second -= axis * second.Dot(axis);
            return first.IsZeroApprox() || second.IsZeroApprox() ? 1 : first.Normalized().Dot(second.Normalized());
        }
        // A tube's side quads: each edge other than a rim's shared by exactly two side faces of one tube and surface, wound
        // the same way, with the same texture corners at both ends (no seam).
        Dictionary<(int A, int B), (int First, int Second)> TubeQuads(List<ModelTriangle> list, Dictionary<(int A, int B), int> rims)
        {
            var quads = new Dictionary<(int A, int B), (int First, int Second)>();
            for (int index = 0; index < list.Count; index++)
            {
                var triangle = list[index]; if (triangle.Tube < 0 || !triangle.Refine) continue;
                foreach (var (p, q) in new[] { (triangle.A.Vertex, triangle.B.Vertex), (triangle.B.Vertex, triangle.C.Vertex), (triangle.C.Vertex, triangle.A.Vertex) })
                {
                    var key = p < q ? (p, q) : (q, p); if (p == q || rims.ContainsKey(key)) continue;
                    if (!quads.TryGetValue(key, out var pair)) { quads.Add(key, (index, -1)); continue; }
                    var other = pair.Second == -1 ? list[pair.First] : default;
                    bool matches = pair.Second == -1 && other.Tube == triangle.Tube && other.Surface == triangle.Surface;
                    foreach (int vertex in new[] { p, q })
                    {
                        if (!matches) break;
                        var mine = CornerAt(triangle, vertex); var theirs = CornerAt(other, vertex);
                        matches = mine.Uv == theirs.Uv && mine.Color == theirs.Color && mine.Light == theirs.Light && mine.Order == theirs.Order;
                    }
                    // Wound the same way: the other face runs q to p.
                    if (matches) matches = CornerAt(other, q) is var start && (other.A == start ? other.B : other.B == start ? other.C : other.A).Vertex == p;
                    quads[key] = matches ? (pair.First, index) : (-2, -2);
                }
            }
            return quads;
        }
        for (int step = 0; step < subdivisions; step++)
        {
            // A side quad's diagonal is not divided: the quad splits at its new rim points and turns its diagonal (below).
            var quads = smoothing && tubes.Count > 0 ? TubeQuads(triangles, circleEdges) : null;
            var edges = new Dictionary<(int A, int B), (int Opposite0, int Opposite1, int Count, Vector3 Normal, bool Crease)>();
            var tubeEdges = new Dictionary<(int A, int B), int>();
            // Per edge: the endpoint normals when every face on it is a band face with the same normals there.
            var smoothEdges = new Dictionary<(int A, int B), (Vector3 A, Vector3 B, bool Smooth)>();
            var neighbours = new HashSet<int>[positions.Count];
            for (int vertex = 0; vertex < neighbours.Length; vertex++) neighbours[vertex] = new();
            foreach (var triangle in triangles)
            {
                if (!triangle.Refine) continue;
                var normal = (positions[triangle.B.Vertex] - positions[triangle.A.Vertex]).Cross(positions[triangle.C.Vertex] - positions[triangle.A.Vertex]).Normalized();
                for (int side = 0; side < 3; side++)
                {
                    int a = side == 0 ? triangle.A.Vertex : side == 1 ? triangle.B.Vertex : triangle.C.Vertex;
                    int b = side == 0 ? triangle.B.Vertex : side == 1 ? triangle.C.Vertex : triangle.A.Vertex;
                    int opposite = side == 0 ? triangle.C.Vertex : side == 1 ? triangle.A.Vertex : triangle.B.Vertex;
                    if (a == b) continue;
                    neighbours[a].Add(b); neighbours[b].Add(a);
                    var edgeKey = a < b ? (a, b) : (b, a);
                    if (triangle.Tube >= 0) tubeEdges.TryAdd(edgeKey, triangle.Tube);
                    if (smoothing)
                    {
                        var na = side == 0 ? triangle.A.Normal : side == 1 ? triangle.B.Normal : triangle.C.Normal; var nb = side == 0 ? triangle.B.Normal : side == 1 ? triangle.C.Normal : triangle.A.Normal;
                        if (a > b) (na, nb) = (nb, na);
                        if (!smoothEdges.TryGetValue(edgeKey, out var known)) smoothEdges.Add(edgeKey, (na, nb, triangle.Band));
                        else if (known.Smooth && (!triangle.Band || Math.Abs(known.A.Dot(na)) < .999f || Math.Abs(known.B.Dot(nb)) < .999f)) smoothEdges[edgeKey] = known with { Smooth = false };
                    }
                    if (edges.TryGetValue(edgeKey, out var edge)) edges[edgeKey] = (edge.Opposite0, opposite, edge.Count + 1, edge.Normal, edge.Crease || normal.Dot(edge.Normal) < creaseCosine);
                    else edges.Add(edgeKey, (opposite, -1, 1, normal, false));
                }
            }
            bool Divides((int A, int B) edgeKey)
            {
                if (!smoothing) return true;
                Vector3 first, second;
                if (circleEdges.TryGetValue(edgeKey, out int profile)) { first = positions[edgeKey.A] - circles[profile].Center; second = positions[edgeKey.B] - circles[profile].Center; first -= circles[profile].Normal * first.Dot(circles[profile].Normal); second -= circles[profile].Normal * second.Dot(circles[profile].Normal); }
                else if (tubeEdges.TryGetValue(edgeKey, out int tube))
                {
                    if (quads != null && quads.TryGetValue(edgeKey, out var quad) && quad.Second >= 0) return false;
                    var axis = (tubes[tube].B.Center - tubes[tube].A.Center).Normalized(); first = positions[edgeKey.A] - tubes[tube].A.Center; second = positions[edgeKey.B] - tubes[tube].A.Center;
                    first -= axis * first.Dot(axis); second -= axis * second.Dot(axis);
                }
                else if (smoothEdges.TryGetValue(edgeKey, out var ends) && ends.Smooth) { first = ends.A; second = ends.B; }
                else return false;
                return !first.IsZeroApprox() && !second.IsZeroApprox() && first.Normalized().Dot(second.Normalized()) < fine;
            }
            var divided = new List<(int A, int B)>(); foreach (var edge in edges.Keys) if (Divides(edge)) divided.Add(edge);
            if (divided.Count == 0) break;
            var pinned = new bool[positions.Count];
            foreach (var edge in edges) if (edge.Value.Count != 2 || edge.Value.Crease) { pinned[edge.Key.A] = true; pinned[edge.Key.B] = true; }
            foreach (var edge in circleEdges) { pinned[edge.Key.A] = true; pinned[edge.Key.B] = true; }
            var nextPositions = new List<Vector3>(positions.Count + divided.Count);
            for (int vertex = 0; vertex < positions.Count; vertex++)
            {
                var point = positions[vertex]; int count = neighbours[vertex].Count;
                if (strength > 0 && !pinned[vertex] && count >= 3)
                {
                    float beta = count == 3 ? 3f / 16 : 3f / (8 * count); var sum = Vector3.Zero;
                    foreach (int neighbour in neighbours[vertex]) sum += positions[neighbour];
                    var target = point * (1 - count * beta) + sum * beta;
                    point += ((target - point) * strength).LimitLength(maxDisplacement / subdivisions);
                }
                nextPositions.Add(point);
            }
            var midpoints = new Dictionary<(int A, int B), int>(divided.Count);
            var nextCircleEdges = new Dictionary<(int A, int B), int>(circleEdges.Count * 2);
            foreach (var edgeKey in divided)
            {
                var edge = edges[edgeKey]; var middle = (positions[edgeKey.A] + positions[edgeKey.B]) / 2; var point = middle;
                if (circleEdges.TryGetValue(edgeKey, out int profile))
                {
                    var circle = circles[profile]; var radial = middle - circle.Center; radial -= circle.Normal * radial.Dot(circle.Normal);
                    point = circle.Center + radial.Normalized() * circle.Radius;
                    int midpoint = nextPositions.Count;
                    nextCircleEdges.Add((edgeKey.A, midpoint), profile); nextCircleEdges.Add((edgeKey.B, midpoint), profile);
                }
                else if (tubeEdges.TryGetValue(edgeKey, out int tube))
                {
                    var ends = tubes[tube]; var axis = ends.B.Center - ends.A.Center;
                    float t = Math.Clamp((middle - ends.A.Center).Dot(axis) / axis.LengthSquared(), 0, 1);
                    var center = ends.A.Center.Lerp(ends.B.Center, t); var radial = middle - center; var normal = axis.Normalized(); radial -= normal * radial.Dot(normal);
                    point = center + radial.Normalized() * Mathf.Lerp(ends.A.Radius, ends.B.Radius, t);
                }
                else if (smoothing && smoothEdges.TryGetValue(edgeKey, out var ends) && ends.Smooth)
                {
                    // Midpoint of the cubic edge whose end tangents lie in the endpoint tangent planes.
                    var a = positions[edgeKey.A]; var b = positions[edgeKey.B];
                    var first = (2 * a + b - (b - a).Dot(ends.A) * ends.A) / 3; var second = (2 * b + a - (a - b).Dot(ends.B) * ends.B) / 3;
                    // The bulge never exceeds the sagitta of the circular arc whose ends turn by the normals' angle.
                    float angle = Mathf.Acos(Math.Clamp(Math.Abs(ends.A.Dot(ends.B)), 0, 1));
                    point = middle + ((a + 3 * first + 3 * second + b) / 8 - middle).LimitLength(a.DistanceTo(b) / 2 * Mathf.Tan(angle / 4));
                }
                else if (strength > 0 && edge.Count == 2 && !edge.Crease)
                {
                    var target = (positions[edgeKey.A] + positions[edgeKey.B]) * .375f + (positions[edge.Opposite0] + positions[edge.Opposite1]) * .125f;
                    point += ((target - middle) * strength).LimitLength(maxDisplacement / subdivisions);
                }
                midpoints.Add(edgeKey, nextPositions.Count); nextPositions.Add(point);
            }
            var nextTriangles = new List<ModelTriangle>(triangles.Count + divided.Count * 2);
            foreach (var triangle in triangles)
            {
                var a = triangle.A; var b = triangle.B; var c = triangle.C;
                if (!triangle.Refine || a.Vertex == b.Vertex || b.Vertex == c.Vertex || c.Vertex == a.Vertex) { nextTriangles.Add(triangle); continue; }
                // The points of the face's divided edges.
                ModelCorner? Middle(ModelCorner p, ModelCorner q) => midpoints.TryGetValue(p.Vertex < q.Vertex ? (p.Vertex, q.Vertex) : (q.Vertex, p.Vertex), out int point)
                    ? new ModelCorner(point, (p.Uv + q.Uv) / 2, p.Color.Lerp(q.Color, .5f), Blend(p.Normal, q.Normal), (p.Light + q.Light) / 2, a.Order) : null;
                var ab = Middle(a, b); var bc = Middle(b, c); var ca = Middle(c, a);
                if (ab is { } abm && bc is { } bcm && ca is { } cam)
                {
                    nextTriangles.Add(triangle with { A = a, B = abm, C = cam }); nextTriangles.Add(triangle with { A = abm, B = b, C = bcm });
                    nextTriangles.Add(triangle with { A = cam, B = bcm, C = c }); nextTriangles.Add(triangle with { A = abm, B = bcm, C = cam });
                }
                else if (ab is { } ab2 && bc is { } bc2) { nextTriangles.Add(triangle with { A = ab2, B = b, C = bc2 }); nextTriangles.Add(triangle with { A = a, B = ab2, C = bc2 }); nextTriangles.Add(triangle with { A = a, B = bc2, C = c }); }
                else if (bc is { } bc3 && ca is { } ca3) { nextTriangles.Add(triangle with { A = bc3, B = c, C = ca3 }); nextTriangles.Add(triangle with { A = a, B = b, C = bc3 }); nextTriangles.Add(triangle with { A = a, B = bc3, C = ca3 }); }
                else if (ca is { } ca4 && ab is { } ab4) { nextTriangles.Add(triangle with { A = a, B = ab4, C = ca4 }); nextTriangles.Add(triangle with { A = ab4, B = b, C = c }); nextTriangles.Add(triangle with { A = ab4, B = c, C = ca4 }); }
                else if (ab is { } ab5) { nextTriangles.Add(triangle with { A = a, B = ab5, C = c }); nextTriangles.Add(triangle with { A = ab5, B = b, C = c }); }
                else if (bc is { } bc5) { nextTriangles.Add(triangle with { A = a, B = b, C = bc5 }); nextTriangles.Add(triangle with { A = a, B = bc5, C = c }); }
                else if (ca is { } ca5) { nextTriangles.Add(triangle with { A = a, B = b, C = ca5 }); nextTriangles.Add(triangle with { A = ca5, B = b, C = c }); }
                else nextTriangles.Add(triangle);
            }
            foreach (var edge in circleEdges) if (!midpoints.ContainsKey(edge.Key)) nextCircleEdges.Add(edge.Key, edge.Value);   // fine enough already
            if (quads != null)
            {
                // Each side quad's diagonal joins its corners nearest in angle about the tube, so every band between two
                // cross-sections stays on the cylinder instead of fanning out from the old corners.
                var turned = new bool[nextTriangles.Count];
                foreach (var (edge, (first, second)) in TubeQuads(nextTriangles, nextCircleEdges))
                {
                    if (second < 0 || turned[first] || turned[second]) continue;
                    var one = nextTriangles[first]; var other = nextTriangles[second];
                    // one runs p, q, r along its winding; other runs q, p, s.
                    var corners = new[] { one.A, one.B, one.C }; int at = 0;
                    while (!(corners[at].Vertex == edge.A && corners[(at + 1) % 3].Vertex == edge.B || corners[at].Vertex == edge.B && corners[(at + 1) % 3].Vertex == edge.A)) at++;
                    var p = corners[at]; var q = corners[(at + 1) % 3]; var r = corners[(at + 2) % 3];
                    var s = other.A.Vertex != p.Vertex && other.A.Vertex != q.Vertex ? other.A : other.B.Vertex != p.Vertex && other.B.Vertex != q.Vertex ? other.B : other.C;
                    Vector3 P = nextPositions[p.Vertex], Q = nextPositions[q.Vertex], R = nextPositions[r.Vertex], S = nextPositions[s.Vertex];
                    if (Across(one.Tube, R, S) <= Across(one.Tube, P, Q) + 1e-4f) continue;
                    var facing = (Q - P).Cross(R - P);
                    if ((S - P).Cross(R - P).Dot(facing) <= 0 || (Q - S).Cross(R - S).Dot(facing) <= 0) continue;
                    nextTriangles[first] = one with { A = p, B = s, C = r }; nextTriangles[second] = one with { A = s, B = q, C = r };
                    turned[first] = turned[second] = true;
                }
            }
            positions = nextPositions; triangles = nextTriangles; circleEdges = nextCircleEdges;
        }
        output = new SurfaceArrays[surfaces];
        // A surface whose corners carry light normals came from a surface with them (Collect).
        var orderedSurfaces = new bool[surfaces]; foreach (var triangle in triangles) if (triangle.A.Order != default) orderedSurfaces[triangle.Surface] = true;
        var litSurfaces = new bool[surfaces]; foreach (var triangle in triangles) if (triangle.A.Light != Vector3.Zero || triangle.B.Light != Vector3.Zero || triangle.C.Light != Vector3.Zero) litSurfaces[triangle.Surface] = true;
        for (int surface = 0; surface < surfaces; surface++)
        {
            var vertices = new List<Vector3>(); var uvs = new List<Vector2>(); var colors = new List<Color>(); var normals = new List<Vector3>();
            var lights = litSurfaces[surface] ? new List<float>() : null;
            var orders = orderedSurfaces[surface] ? new List<float>() : null;
            foreach (var triangle in triangles) if (triangle.Surface == surface)
            {
                var a = positions[triangle.A.Vertex]; var b = positions[triangle.B.Vertex]; var c = positions[triangle.C.Vertex]; var normal = (b - a).Cross(c - a).Normalized();
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                foreach (var corner in new[] { triangle.A, triangle.B, triangle.C }) normals.Add(triangle.Band && !corner.Normal.IsZeroApprox() ? corner.Normal * (corner.Normal.Dot(normal) < 0 ? -1 : 1) : normal);
                uvs.Add(triangle.A.Uv); uvs.Add(triangle.B.Uv); uvs.Add(triangle.C.Uv);
                colors.Add(triangle.A.Color); colors.Add(triangle.B.Color); colors.Add(triangle.C.Color);
                if (lights != null) foreach (var corner in new[] { triangle.A, triangle.B, triangle.C }) lights.AddRange([corner.Light.X, corner.Light.Y, corner.Light.Z]);
                if (orders != null) for (int corner = 0; corner < 3; corner++) { var o = triangle.A.Order; orders.AddRange([o.A.X, o.A.Y, o.A.Z, o.A.W, o.B.X, o.B.Y, o.B.Z, o.B.W, o.C.X, o.C.Y, o.C.Z, o.C.W]); }
            }
            if (vertices.Count == 0) { output = null; return Error.InvalidData; }
            output[surface] = new(vertices.ToArray(), normals.ToArray(), uvs.ToArray(), colors.ToArray(), lights?.ToArray(), orders?.ToArray());
        }
        return Error.Ok;
    }

    private Error CommitRounded(int model, string key, SurfaceArrays[] surfaces)
    {
        var source = ModelMeshes[model]; var materials = new Material[surfaces.Length];
        for (int surface = 0; surface < surfaces.Length; surface++) materials[surface] = source.SurfaceGetMaterial(surface);
        return ShowRounded(model, key, RoundedMesh(surfaces, materials));
    }

    /// <summary>A rounded display mesh from refined surfaces, each with its source surface's material (main thread).</summary>
    private static ArrayMesh RoundedMesh(SurfaceArrays[] surfaces, Material[] materials)
    {
        var rounded = new ArrayMesh();
        for (int surface = 0; surface < surfaces.Length; surface++)
        {
            using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = surfaces[surface].Vertices; arrays[(int)Mesh.ArrayType.Normal] = surfaces[surface].Normals;
            arrays[(int)Mesh.ArrayType.TexUV] = surfaces[surface].Uvs; arrays[(int)Mesh.ArrayType.Color] = surfaces[surface].Colors;
            if (surfaces[surface].Lights is { } lights) arrays[(int)Mesh.ArrayType.Custom0] = lights;
            long format = surfaces[surface].Lights == null ? 0 : (long)Mesh.ArrayCustomFormat.RgbFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift;
            if (surfaces[surface].Order is { } order)
            {
                var parts = new[] { new float[order.Length / 3], new float[order.Length / 3], new float[order.Length / 3] };
                for (int i = 0; i < order.Length / 12; i++) for (int k = 0; k < 12; k++) parts[k / 4][i * 4 + k % 4] = order[i * 12 + k];
                arrays[(int)Mesh.ArrayType.Custom1] = parts[0]; arrays[(int)Mesh.ArrayType.Custom2] = parts[1]; arrays[(int)Mesh.ArrayType.Custom3] = parts[2];
                format |= (long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift | (long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom2Shift | (long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom3Shift;
            }
            rounded.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, (Mesh.ArrayFormat)format);
            rounded.SurfaceSetMaterial(surface, materials[surface]);
        }
        return rounded;
    }

    /// <summary>Shows a model's rounded display mesh on its instances (main thread).</summary>
    private Error ShowRounded(int model, string key, ArrayMesh rounded)
    {
        _roundedModels.TryGetValue(model, out var previous);
        var source = ModelMeshes[model];
        // A surface with light normals stays under the vertex light (FieldSceneVertexLight) with its standard material.
        for (int surface = 0; surface < rounded.GetSurfaceCount(); surface++)
            if ((rounded.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FormatCustom0) != 0) { var lit = _lightNormalSurfaces.Find(entry => entry.Mesh == source && entry.Surface == surface); if (lit.Material != null) RegisterLightNormals(rounded, surface, lit.Material, lit.Set); }
        foreach (var view in _modelViews) if (view.Model && view.View is MeshInstance3D mesh && (mesh.Mesh == source || previous.Mesh != null && mesh.Mesh == previous.Mesh)) { ReleaseDepthCue(mesh); ReleaseOrdering(mesh); mesh.Mesh = rounded; }
        _roundedModels[model] = (rounded, key);
        if (previous.Mesh != null) _lightNormalSurfaces.RemoveAll(entry => entry.Mesh == previous.Mesh);
        previous.Mesh?.Dispose(); return Error.Ok;
    }
}
