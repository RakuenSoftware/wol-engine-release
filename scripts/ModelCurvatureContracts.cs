using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Wol.Engine.World;

namespace Wol.Engine.Contracts;

/// <summary>
/// Geometry-driven rounded display: <see cref="ModelCurvature"/> tells faceted round shapes (rings, rims, walls with
/// doors and windows, domes, ovals, discs) from flat, sharp, irregular, ground and backdrop geometry, and
/// <see cref="FieldScene.RoundCurvedModels"/> refines exactly the curved ones while every source mesh stays untouched.
/// </summary>
public partial class ModelCurvatureContracts : Node
{
    private static readonly Func<CurvedProfile, bool> Nowhere = _ => false;

    public override void _Ready()
    {
        try
        {
            // Classifier on plain geometry.
            Expect("hexagonal pipe", Prism(6, 1, 1.5f, caps: false), curved: true, kind: CurvedProfileKind.Arc);
            Expect("octagonal barrel", Prism(8, .5f, 1, caps: true), curved: true, kind: CurvedProfileKind.Arc);
            Expect("box", Prism(4, 1, 1, caps: true), curved: false);
            Expect("irregular rock", Rock(), curved: false);
            Expect("tiled floor", Grid(8, 8, (x, z) => 0), curved: false);
            var terrain = Expect("terrain", Grid(24, 24, (x, z) => Mathf.Sin(x * .7f) * .6f + Mathf.Cos(z * .9f) * .5f), curved: false, groundSize: 10);
            if (terrain.GroundFaces != terrain.EligibleFaces) throw new Exception("Uneven level terrain was not ground.");
            Expect("wall ring with door and windows", Wall(), curved: true, kind: CurvedProfileKind.Arc);
            Expect("oval room", Oval(), curved: true, kind: CurvedProfileKind.Curve);
            Expect("dome", Dome(), curved: true, kind: CurvedProfileKind.Arc);
            Expect("flat disc", Disc(10), curved: true);
            Expect("wheel with spokes", Wheel(), curved: true, kind: CurvedProfileKind.Outline);
            var shell = Prism(16, 50, 40, caps: false);
            var backdrop = ModelCurvature.Classify(shell.Positions, shell.Faces, Enumerable.Repeat(true, shell.Faces.Count).ToList(), 0, profile => profile.Radius >= 40);
            if (backdrop.Curved || backdrop.Enclosures.Count == 0) throw new Exception("A surrounding backdrop shell was rounded.");
            var hidden = Prism(6, 1, 1.5f, caps: false);
            if (ModelCurvature.Classify(hidden.Positions, hidden.Faces, Enumerable.Repeat(false, hidden.Faces.Count).ToList(), 0, Nowhere).Curved) throw new Exception("Billboard or blended faces were classified.");

            // Scene display: curved models refined, everything else keeps its source mesh, all reversible.
            var field = new FieldScene(); AddChild(field); field.SetProcess(false); field.SetPhysicsProcess(false);
            var shapes = new[] { ("pipe", Prism(6, 1, 1.5f, caps: false), true), ("box", Prism(4, 1, 1, caps: true), false), ("rock", Rock(), false), ("floor", Grid(8, 8, (x, z) => 0), false) };
            var sources = new List<Vector3[]>();
            for (int model = 0; model < shapes.Length; model++)
            {
                var mesh = Mesh(shapes[model].Item2); field.ModelMeshes.Add(mesh); sources.Add(Vertices(mesh));
                var actor = new Node3D(); field.AddChild(actor); field.Actors.Add(shapes[model].Item1, actor); if (field.SetModel(shapes[model].Item1, model) != Error.Ok) throw new Exception("Cannot place " + shapes[model].Item1);
            }
            var billboard = Mesh(Prism(6, 1, 1.5f, caps: false)); ((StandardMaterial3D)billboard.SurfaceGetMaterial(0)).BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled;
            field.ModelMeshes.Add(billboard); var sprite = new Node3D(); field.AddChild(sprite); field.Actors.Add("sprite", sprite); field.SetModel("sprite", shapes.Length);
            field.RoundCurvedModels = true;
            for (int model = 0; model < shapes.Length; model++)
            {
                var shown = (ArrayMesh)field.Actors[shapes[model].Item1].GetNode<MeshInstance3D>("Model").Mesh;
                if (shapes[model].Item3 == (shown == field.ModelMeshes[model])) throw new Exception($"{shapes[model].Item1}: rounded={shown != field.ModelMeshes[model]}");
                if (shown != field.ModelMeshes[model] && shown.SurfaceGetMaterial(0) != field.ModelMeshes[model].SurfaceGetMaterial(0)) throw new Exception("Rounding replaced a material.");
            }
            if (sprite.GetNode<MeshInstance3D>("Model").Mesh != billboard) throw new Exception("A billboard model was rounded.");
            var pipe = Vertices((ArrayMesh)field.Actors["pipe"].GetNode<MeshInstance3D>("Model").Mesh);
            foreach (var point in pipe) if (Math.Abs(new Vector2(point.X, point.Z).Length() - 1) > .0005f) throw new Exception("The pipe's cross-sections are not circles: " + point);
            int sides = pipe.Where(point => Math.Abs(point.Y) < 1e-5f).Select(point => Mathf.Round(Mathf.Atan2(point.Z, point.X) * 1000)).Distinct().Count();
            if (sides < 48) throw new Exception("The hexagonal rim was not refined to at least 48 sides: " + sides);
            // Only edges that change the shape are divided: the pipe's straight sides along its axis stay single edges, and
            // faces split beside divided ones leave no T-junctions (the only open edges are the two rims).
            int pipeTriangles = pipe.Length / 3, openEdges = 0; var pipeEdges = new Dictionary<(Vector3I, Vector3I), int>();
            for (int corner = 0; corner < pipe.Length; corner++)
            {
                var p = (Vector3I)(pipe[corner] * 10000).Round(); var q = (Vector3I)(pipe[corner / 3 * 3 + (corner + 1) % 3] * 10000).Round();
                var key = p < q ? (p, q) : (q, p); pipeEdges[key] = pipeEdges.GetValueOrDefault(key) + 1;
            }
            foreach (int uses in pipeEdges.Values) if (uses == 1) openEdges++;
            if (openEdges != 2 * sides) throw new Exception($"The rounded pipe has cracks or T-junctions: {openEdges} open edges for two {sides}-sided rims.");
            if (pipeTriangles >= 12 * 64) throw new Exception($"The whole pipe was divided uniformly: {pipeTriangles} triangles.");
            // With continuous texture corners each side quad divides only around the pipe and turns its diagonal: two
            // triangles per final segment, none along the axis.
            var tubeShape = Prism(6, 1, 1.5f, caps: false); var tubeCorners = new List<Vector3>(); var tubeUvs = new List<Vector2>();
            foreach (var (a, b, c) in tubeShape.Faces) foreach (int vertex in new[] { a, b, c }) { var point = tubeShape.Positions[vertex]; tubeCorners.Add(point); tubeUvs.Add(new(vertex / 2 / 6f, point.Y)); }
            var tubeMesh = new ArrayMesh();
            using (var tubeArrays = new Godot.Collections.Array())
            {
                tubeArrays.Resize((int)Godot.Mesh.ArrayType.Max); tubeArrays[(int)Godot.Mesh.ArrayType.Vertex] = tubeCorners.ToArray(); tubeArrays[(int)Godot.Mesh.ArrayType.TexUV] = tubeUvs.ToArray();
                tubeMesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, tubeArrays); tubeMesh.SurfaceSetMaterial(0, new StandardMaterial3D());
            }
            var tubeField = new FieldScene(); AddChild(tubeField); tubeField.SetProcess(false); tubeField.SetPhysicsProcess(false); tubeField.ModelMeshes.Add(tubeMesh); var tubeActor = new Node3D(); tubeField.AddChild(tubeActor); tubeField.Actors.Add("tube", tubeActor); tubeField.SetModel("tube", 0);
            tubeField.RoundCurvedModels = true; var tube = Vertices((ArrayMesh)tubeActor.GetNode<MeshInstance3D>("Model").Mesh);
            foreach (var point in tube) if (Math.Abs(new Vector2(point.X, point.Z).Length() - 1) > .0005f) throw new Exception("The textured pipe's cross-sections are not circles: " + point);
            if (tube.Length / 3 != 2 * sides) throw new Exception($"The textured pipe's sides were divided along its axis: {tube.Length / 3} triangles for {sides} segments.");
            var held = field.Actors["pipe"].GetNode<MeshInstance3D>("Model").Mesh.GetInstanceId();
            field.RoundCurvedModels = true; if (field.Actors["pipe"].GetNode<MeshInstance3D>("Model").Mesh.GetInstanceId() != held) throw new Exception("Repeated preference rebuilt the display.");
            field.RoundCurvedModels = false;
            foreach (var (name, _, _) in shapes) if (field.Actors[name].GetNode<MeshInstance3D>("Model").Mesh != field.ModelMeshes[shapes.ToList().FindIndex(shape => shape.Item1 == name)]) throw new Exception("Turning the display off left " + name + " rounded.");
            for (int model = 0; model < shapes.Length; model++) if (!sources[model].AsSpan().SequenceEqual(Vertices(field.ModelMeshes[model]))) throw new Exception("Source geometry changed.");
            // Domes: the display lies closer to the sphere than the facets do.
            var dome = Dome(); var domeField = new FieldScene(); AddChild(domeField); domeField.SetProcess(false); domeField.SetPhysicsProcess(false); domeField.ModelMeshes.Add(Mesh(dome)); var cap = new Node3D(); domeField.AddChild(cap); domeField.Actors.Add("dome", cap); domeField.SetModel("dome", 0);
            domeField.RoundCurvedModels = true; var shownDome = Vertices((ArrayMesh)cap.GetNode<MeshInstance3D>("Model").Mesh);
            float before = Deviation(Subdivided(dome)), after = shownDome.Max(point => Math.Abs(point.Length() - 2));
            if (after >= before * .5f) throw new Exception($"The dome was not rounded: facet deviation {before}, display deviation {after}.");
            GD.Print($"MODEL_CURVATURE_PASS pipe_sides={sides} pipe_triangles={pipeTriangles} textured_pipe_triangles={tube.Length / 3} pipe_radius_exact=1 box=exact rock=exact floor=exact terrain=ground backdrop=exact billboard=exact wall_with_openings=arc oval=curve dome_deviation={before:0.###}->{after:0.###} reversible=1 source_unchanged=1");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private sealed record Shape(List<Vector3> Positions, List<(int A, int B, int C)> Faces);

    private static ModelCurvatureReport Expect(string name, Shape shape, bool curved, CurvedProfileKind? kind = null, float groundSize = float.PositiveInfinity)
    {
        var report = ModelCurvature.Classify(shape.Positions, shape.Faces, Enumerable.Repeat(true, shape.Faces.Count).ToList(), groundSize, Nowhere);
        if (report.Curved != curved) throw new Exception($"{name}: curved={report.Curved}, profiles={string.Join(",", report.Profiles.Select(p => p.Kind + ":" + p.Radius))}");
        if (kind != null && !report.Profiles.Any(profile => profile.Kind == kind)) throw new Exception($"{name}: no {kind} profile ({string.Join(",", report.Profiles.Select(p => p.Kind))}).");
        return report;
    }

    private static Shape Prism(int sides, float radius, float height, bool caps)
    {
        var shape = new Shape(new(), new());
        for (int side = 0; side < sides; side++) { float angle = side * Mathf.Tau / sides + (sides == 4 ? Mathf.Pi / 4 : 0); var point = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius; shape.Positions.Add(point); shape.Positions.Add(point + Vector3.Up * height); }
        for (int side = 0; side < sides; side++) { int a = side * 2, b = (side + 1) % sides * 2; shape.Faces.Add((a, b, a + 1)); shape.Faces.Add((b, b + 1, a + 1)); }
        if (caps)
        {
            int bottom = shape.Positions.Count; shape.Positions.Add(Vector3.Zero); shape.Positions.Add(Vector3.Up * height);
            for (int side = 0; side < sides; side++) { int a = side * 2, b = (side + 1) % sides * 2; shape.Faces.Add((bottom, b, a)); shape.Faces.Add((bottom + 1, a + 1, b + 1)); }
        }
        return shape;
    }

    private static Shape Rock()
    {
        // An irregular closed lump: a jittered octahedron.
        var shape = new Shape(new() { new(1.3f, .1f, .2f), new(-.9f, -.2f, .1f), new(.1f, 1.1f, -.3f), new(-.2f, -1.2f, .2f), new(.3f, .2f, 1.4f), new(-.1f, .1f, -.8f) }, new());
        shape.Faces.AddRange([(0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5)]);
        return shape;
    }

    private static Shape Grid(int columns, int rows, Func<float, float, float> height)
    {
        var shape = new Shape(new(), new());
        for (int z = 0; z <= rows; z++) for (int x = 0; x <= columns; x++) shape.Positions.Add(new(x, height(x, z), z));
        for (int z = 0; z < rows; z++) for (int x = 0; x < columns; x++) { int a = z * (columns + 1) + x, b = a + 1, c = a + columns + 1, d = c + 1; if ((x + z) % 2 == 0) { shape.Faces.Add((a, c, b)); shape.Faces.Add((b, c, d)); } else { shape.Faces.Add((a, c, d)); shape.Faces.Add((a, d, b)); } }
        return shape;
    }

    /// <summary>A twelve-sided room wall with one side left open (a doorway) and two sides split by window columns.</summary>
    private static Shape Wall()
    {
        var shape = new Shape(new(), new()); const int sides = 12; const float radius = 4, height = 2.5f;
        for (int side = 0; side < sides - 1; side++)
        {
            var a = new Vector3(Mathf.Cos(side * Mathf.Tau / sides), 0, Mathf.Sin(side * Mathf.Tau / sides)) * radius; var b = new Vector3(Mathf.Cos((side + 1) * Mathf.Tau / sides), 0, Mathf.Sin((side + 1) * Mathf.Tau / sides)) * radius;
            int columns = side % 4 == 1 ? 3 : 1;
            for (int column = 0; column < columns; column++)
            {
                var left = a.Lerp(b, column / (float)columns); var right = a.Lerp(b, (column + 1f) / columns);
                int p = Index(shape, left), q = Index(shape, right), r = Index(shape, left + Vector3.Up * height), s = Index(shape, right + Vector3.Up * height);
                shape.Faces.Add((p, q, r)); shape.Faces.Add((q, s, r));
            }
        }
        return shape;
    }

    private static int Index(Shape shape, Vector3 point)
    {
        for (int index = 0; index < shape.Positions.Count; index++) if (shape.Positions[index].IsEqualApprox(point)) return index;
        shape.Positions.Add(point); return shape.Positions.Count - 1;
    }

    private static Shape Oval()
    {
        // An elliptical ring wall (radii 4 and 2.5): turns change gradually, corners are not on one circle.
        var shape = new Shape(new(), new()); const int sides = 16;
        for (int side = 0; side < sides; side++) { float angle = side * Mathf.Tau / sides; var point = new Vector3(Mathf.Cos(angle) * 4, 0, Mathf.Sin(angle) * 2.5f); shape.Positions.Add(point); shape.Positions.Add(point + Vector3.Up * 2); }
        for (int side = 0; side < sides; side++) { int a = side * 2, b = (side + 1) % sides * 2; shape.Faces.Add((a, b, a + 1)); shape.Faces.Add((b, b + 1, a + 1)); }
        return shape;
    }

    private static Shape Dome()
    {
        var shape = new Shape(new(), new()); const int around = 8, up = 4; const float radius = 2;
        for (int ring = 0; ring < up; ring++) for (int side = 0; side < around; side++)
        {
            float elevation = ring * Mathf.Pi / 2 / up, angle = side * Mathf.Tau / around;
            shape.Positions.Add(new Vector3(Mathf.Cos(elevation) * Mathf.Cos(angle), Mathf.Sin(elevation), Mathf.Cos(elevation) * Mathf.Sin(angle)) * radius);
        }
        int top = shape.Positions.Count; shape.Positions.Add(Vector3.Up * radius);
        for (int ring = 0; ring < up - 1; ring++) for (int side = 0; side < around; side++) { int a = ring * around + side, b = ring * around + (side + 1) % around, c = a + around, d = b + around; shape.Faces.Add((a, b, c)); shape.Faces.Add((b, d, c)); }
        for (int side = 0; side < around; side++) shape.Faces.Add(((up - 1) * around + side, (up - 1) * around + (side + 1) % around, top));
        return shape;
    }

    private static Shape Disc(int sides)
    {
        var shape = new Shape(new() { Vector3.Zero }, new());
        for (int side = 0; side < sides; side++) shape.Positions.Add(new Vector3(Mathf.Cos(side * Mathf.Tau / sides), 0, Mathf.Sin(side * Mathf.Tau / sides)));
        for (int side = 0; side < sides; side++) shape.Faces.Add((0, 1 + (side + 1) % sides, 1 + side));
        return shape;
    }

    /// <summary>A flat twelve-sided wheel whose rim corners join the hub only through overlapping spoke triangles, so no
    /// mesh edge runs along the rim.</summary>
    private static Shape Wheel()
    {
        var shape = new Shape(new() { Vector3.Zero }, new());
        for (int side = 0; side < 12; side++) shape.Positions.Add(new Vector3(Mathf.Cos(side * Mathf.Tau / 12), Mathf.Sin(side * Mathf.Tau / 12), 0));
        for (int side = 0; side < 12; side++) shape.Faces.Add((0, 1 + side, 1 + (side + 2) % 12));
        return shape;
    }

    /// <summary>The facets' largest distance from the sphere, measured at their edge midpoints and centres.</summary>
    private static List<Vector3> Subdivided(Shape shape)
    {
        var points = new List<Vector3>();
        foreach (var (a, b, c) in shape.Faces) { var p = shape.Positions[a]; var q = shape.Positions[b]; var r = shape.Positions[c]; points.AddRange([(p + q) / 2, (q + r) / 2, (r + p) / 2, (p + q + r) / 3]); }
        return points;
    }

    private static float Deviation(List<Vector3> points) => points.Max(point => Math.Abs(point.Length() - 2));

    private static ArrayMesh Mesh(Shape shape)
    {
        var vertices = new List<Vector3>(); var uvs = new List<Vector2>();
        foreach (var (a, b, c) in shape.Faces) { vertices.AddRange([shape.Positions[a], shape.Positions[b], shape.Positions[c]]); uvs.AddRange([Vector2.Zero, Vector2.Right, Vector2.Down]); }
        using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Godot.Mesh.ArrayType.Max);
        arrays[(int)Godot.Mesh.ArrayType.Vertex] = vertices.ToArray(); arrays[(int)Godot.Mesh.ArrayType.TexUV] = uvs.ToArray();
        var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays); mesh.SurfaceSetMaterial(0, new StandardMaterial3D()); return mesh;
    }

    private static Vector3[] Vertices(ArrayMesh mesh) { using var arrays = mesh.SurfaceGetArrays(0); return arrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array(); }
}
