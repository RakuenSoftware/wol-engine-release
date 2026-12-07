using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>How a circular profile was recognised.</summary>
public enum CurvedProfileKind
{
    /// <summary>A planar run of mesh edges that turns by the same angle at every vertex (rings, rims, meridians, arches).</summary>
    Arc,
    /// <summary>A planar run of mesh edges turning the same way by gradually changing angles that is not a circle (an
    /// oval room, a curved roof line). It is smoothed, not projected; its radius is half its extent.</summary>
    Curve,
    /// <summary>The convex outline of a flat polygon cap (discs, wheels, lids) whose corners lie evenly on a circle.</summary>
    Outline,
}

/// <summary>A circle that a run of model vertices approximates with straight segments.</summary>
public sealed record CurvedProfile(Vector3 Center, Vector3 Normal, float Radius, float SegmentTurn, CurvedProfileKind Kind, bool Closed, int[] Vertices, (int A, int B)[] Edges);

/// <summary>Why a connected piece of a model is kept exact.</summary>
public enum ExactReason { None, Ground, NoProfile }

/// <summary>The curvature classification of one model.</summary>
public sealed class ModelCurvatureReport
{
    /// <summary>Accepted circular profiles; their edges are refined onto the circle.</summary>
    public readonly List<CurvedProfile> Profiles = new();
    /// <summary>Circular profiles larger than the scene allows for an object: surrounding backdrop/sky shells stay exact.</summary>
    public readonly List<CurvedProfile> Enclosures = new();
    /// <summary>Per welded vertex: the connected piece it belongs to (-1 for vertices of no eligible face).</summary>
    public int[] Component = Array.Empty<int>();
    /// <summary>Per connected piece: whether it is refined, or why it stays exact.</summary>
    public readonly List<ExactReason> Components = new();
    public int EligibleFaces, CurvedFaces, GroundFaces;
    /// <summary>Largest per-segment turn of an accepted profile (degrees); drives the subdivision count.</summary>
    public float MaxSegmentTurn;
    public bool Curved => Profiles.Count > 0;
    /// <summary>Subdivision steps that bring every accepted profile below <see cref="ModelCurvature.TargetSegmentTurn"/> per segment.</summary>
    public int Subdivisions => MaxSegmentTurn <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(Math.Log2(MaxSegmentTurn / ModelCurvature.TargetSegmentTurn)), 1, 3);
}

/// <summary>
/// Decides from geometry alone which parts of a model are straight-segment approximations of round shapes. A circular
/// profile is a planar chain of mesh edges of equal length that turns by the same angle (4-75 degrees) at every vertex:
/// a closed ring of at least five segments, or an open arc of at least four segments turning at least 45 degrees in total;
/// or the evenly spaced convex outline of a flat cap. Boxes (90 degree corners), irregular rocks (unequal turns), flat
/// sheets (no turn) and straight edges never form one. Large connected pieces that face mostly up are ground
/// (terrain) and stay exact; profiles the scene reports as surrounding it (backdrop/sky shells) stay exact.
/// </summary>
public static class ModelCurvature
{
    public const float MinimumTurn = 4, MaximumTurn = 75, TargetSegmentTurn = 7.5f;
    private const float GroundSlope = .866f; // cos 30: faces within 30 degrees of horizontal
    private const float GroundShare = .5f;

    /// <summary>Classifies welded geometry. <paramref name="faces"/> index <paramref name="positions"/>; ineligible faces
    /// (billboards, blended overlays) are ignored.
    /// Uneven pieces facing mostly up whose horizontal size reaches <paramref name="groundSize"/> are ground.
    /// <paramref name="enclosure"/> tells profiles that surround the scene (backdrop/sky shells).</summary>
    public static ModelCurvatureReport Classify(IReadOnlyList<Vector3> positions, IReadOnlyList<(int A, int B, int C)> faces, IReadOnlyList<bool> eligible, float groundSize, Func<CurvedProfile, bool> enclosure)
    {
        var report = new ModelCurvatureReport();
        int count = positions.Count;
        // Unique, non-degenerate geometric faces (double-sided copies collapse).
        var unique = new List<(int A, int B, int C)>(); var seen = new HashSet<(int, int, int)>();
        for (int index = 0; index < faces.Count; index++)
        {
            if (!eligible[index]) continue; var (a, b, c) = faces[index];
            if (a == b || b == c || a == c) continue;
            int x = a, y = b, z = c; if (x > y) (x, y) = (y, x); if (y > z) (y, z) = (z, y); if (x > y) (x, y) = (y, x);
            if (!seen.Add((x, y, z))) continue;
            if ((positions[b] - positions[a]).Cross(positions[c] - positions[a]).LengthSquared() < 1e-14f) continue;
            unique.Add((a, b, c));
        }
        report.EligibleFaces = unique.Count;
        // Vertex-connected pieces.
        var parent = new int[count]; for (int vertex = 0; vertex < count; vertex++) parent[vertex] = vertex;
        int Find(int v) { while (parent[v] != v) { parent[v] = parent[parent[v]]; v = parent[v]; } return v; }
        void Union(int p, int q) { p = Find(p); q = Find(q); if (p != q) parent[p] = q; }
        var used = new bool[count];
        foreach (var (a, b, c) in unique) { Union(a, b); Union(b, c); used[a] = used[b] = used[c] = true; }
        report.Component = new int[count]; var roots = new Dictionary<int, int>();
        for (int vertex = 0; vertex < count; vertex++)
        {
            if (!used[vertex]) { report.Component[vertex] = -1; continue; }
            int root = Find(vertex); if (!roots.TryGetValue(root, out int piece)) { piece = roots.Count; roots.Add(root, piece); report.Components.Add(ExactReason.NoProfile); }
            report.Component[vertex] = piece;
        }
        // Level share of each piece's area.
        int pieces = report.Components.Count;
        var area = new double[pieces]; var level = new double[pieces];
        foreach (var (a, b, c) in unique)
        {
            int piece = report.Component[a]; var cross = (positions[b] - positions[a]).Cross(positions[c] - positions[a]);
            area[piece] += cross.Length() / 2; if (Math.Abs(cross.Normalized().Y) >= GroundSlope) level[piece] += cross.Length() / 2;
        }
        // Ground: a large piece whose area mostly faces up or down (terrain, floors, cave and arena floors). It stays
        // exact. Small level pieces (roof caps, lids, bowls, table tops) are objects.
        var pieceFaces = new List<(int A, int B, int C)>[pieces];
        for (int piece = 0; piece < pieces; piece++) pieceFaces[piece] = new();
        foreach (var face in unique) pieceFaces[report.Component[face.A]].Add(face);
        var ground = new bool[pieces];
        for (int piece = 0; piece < pieces; piece++)
            if (area[piece] > 0 && level[piece] / area[piece] >= GroundShare && HorizontalSize(positions, pieceFaces[piece]) >= groundSize)
            { ground[piece] = true; report.Components[piece] = ExactReason.Ground; report.GroundFaces += pieceFaces[piece].Count; }
        var objectFaces = new List<(int A, int B, int C)>(); foreach (var face in unique) if (!ground[report.Component[face.A]]) objectFaces.Add(face);
        // Edge graph of the object pieces and candidate profiles.
        var neighbours = new Dictionary<int, List<int>>();
        var meshEdges = new HashSet<(int, int)>();
        void Link(int p, int q)
        {
            var key = p < q ? (p, q) : (q, p); if (!meshEdges.Add(key)) return;
            if (!neighbours.TryGetValue(p, out var lp)) { lp = new(); neighbours.Add(p, lp); } lp.Add(q);
            if (!neighbours.TryGetValue(q, out var lq)) { lq = new(); neighbours.Add(q, lq); } lq.Add(p);
        }
        var edgeNormals = new Dictionary<(int, int), List<Vector3>>();
        foreach (var face in objectFaces)
        {
            Link(face.A, face.B); Link(face.B, face.C); Link(face.C, face.A);
            var normal = (positions[face.B] - positions[face.A]).Cross(positions[face.C] - positions[face.A]).Normalized();
            foreach (var (p, q) in new[] { (face.A, face.B), (face.B, face.C), (face.C, face.A) })
            { var key = p < q ? (p, q) : (q, p); if (!edgeNormals.TryGetValue(key, out var list)) { list = new(); edgeNormals.Add(key, list); } list.Add(normal); }
        }
        // A run is a shape edge where the mesh ends or a face along it leaves the run's plane; a run drawn across a flat
        // area (a tiled floor) has coplanar faces on both sides.
        // 2: a face along it leaves the plane; 1: the mesh ends there in the plane; 0: coplanar faces on both sides.
        int ShapeEdge(int p, int q, Vector3 plane)
        {
            if (!edgeNormals.TryGetValue(p < q ? (p, q) : (q, p), out var list)) return 1;
            foreach (var normal in list) if (Math.Abs(normal.Dot(plane)) < .9f) return 2;
            return list.Count == 1 ? 1 : 0;
        }
        bool Rises(int p, int q)
        {
            if (!edgeNormals.TryGetValue(p < q ? (p, q) : (q, p), out var list)) return false;
            foreach (var normal in list) if (Math.Abs(normal.Y) < GroundSlope) return true;
            return false;
        }
        var candidates = new List<CurvedProfile>();
        FindArcs(positions, neighbours, ShapeEdge, candidates);
        FindOutlines(positions, objectFaces, meshEdges, candidates);
        // Remove repeats (the same vertices found twice); profiles spanning the scene are enclosures.
        var keys = new HashSet<string>(); var curvedEdges = new HashSet<(int, int)>();
        foreach (var profile in candidates)
        {
            var sorted = (int[])profile.Vertices.Clone(); Array.Sort(sorted);
            if (!keys.Add(string.Join(',', sorted))) continue;
            if (enclosure(profile)) { report.Enclosures.Add(profile); continue; }
            // A flat outline (no face along it leaves its plane) rounds only when its piece lies inside it: a disc, lid
            // or wheel. The rim of a hole or notch in a sheet borders other geometry and stays exact.
            bool flatOutline = profile.Kind != CurvedProfileKind.Curve && Array.TrueForAll(profile.Edges, edge => ShapeEdge(edge.A, edge.B, profile.Normal) == 1);
            // A level run along level faces is the edge of a floor (a notch, a plaza outline) that borders other
            // ground; it counts only where something rises from it on every edge (a rim, curb or wall).
            if (!flatOutline && Math.Abs(profile.Normal.Y) >= GroundSlope && !Array.TrueForAll(profile.Edges, edge => Rises(edge.A, edge.B))) continue;
            if (flatOutline)
            {
                int piece = report.Component[profile.Vertices[0]]; bool inside = true;
                foreach (var face in pieceFaces[piece])
                    foreach (int vertex in new[] { face.A, face.B, face.C })
                    { var delta = positions[vertex] - profile.Center; if ((delta - profile.Normal * delta.Dot(profile.Normal)).Length() > profile.Radius * 1.06f + .003f) { inside = false; break; } }
                if (!inside) continue;
            }
            report.Profiles.Add(profile); report.MaxSegmentTurn = Math.Max(report.MaxSegmentTurn, profile.SegmentTurn); report.Components[report.Component[profile.Vertices[0]]] = ExactReason.None;
            foreach (var edge in profile.Edges) curvedEdges.Add(edge.A < edge.B ? edge : (edge.B, edge.A));
        }
        foreach (var face in objectFaces)
            if (curvedEdges.Contains(face.A < face.B ? (face.A, face.B) : (face.B, face.A)) || curvedEdges.Contains(face.B < face.C ? (face.B, face.C) : (face.C, face.B)) || curvedEdges.Contains(face.C < face.A ? (face.C, face.A) : (face.A, face.C))) report.CurvedFaces++;
        return report;
    }

    private static float HorizontalSize(IReadOnlyList<Vector3> positions, List<(int A, int B, int C)> faces)
    {
        float lowX = float.PositiveInfinity, lowZ = float.PositiveInfinity, highX = float.NegativeInfinity, highZ = float.NegativeInfinity;
        foreach (var (a, b, c) in faces) foreach (int vertex in new[] { a, b, c }) { var p = positions[vertex]; lowX = Math.Min(lowX, p.X); highX = Math.Max(highX, p.X); lowZ = Math.Min(lowZ, p.Z); highZ = Math.Max(highZ, p.Z); }
        return Math.Max(highX - lowX, highZ - lowZ);
    }

    /// <summary>Planar curve runs: from each pair of consecutive edges, follow the mesh edge that keeps the plane and
    /// either turns again by about the same angle (a corner) or runs straight on (a wall split by a door or window).
    /// Corners must turn the same way, by gradually changing angles, with similar spacing. Runs whose corners lie on
    /// one circle are arcs; others are smooth curves. <paramref name="shapeEdge"/> rejects runs with any edge that is not a shape
    /// edges (lines drawn across a flat area).</summary>
    private static void FindArcs(IReadOnlyList<Vector3> positions, Dictionary<int, List<int>> neighbours, Func<int, int, Vector3, int> shapeEdge, List<CurvedProfile> profiles)
    {
        var found = new HashSet<string>();
        var raw = new List<(List<int> Chain, List<int> Corners, List<float> Turns, bool Closed, Vector3 Normal)>();
        foreach (var start in neighbours)
        {
            int a = start.Key;
            foreach (int b in start.Value)
            {
                foreach (int c in neighbours[b])
                {
                    if (c == a) continue;
                    var u = positions[b] - positions[a]; var v = positions[c] - positions[b]; float lu = u.Length(), lv = v.Length();
                    if (lu < 1e-5f || lv < 1e-5f) continue;
                    var normal = u.Cross(v); if (normal.LengthSquared() < 1e-14f) continue; normal = normal.Normalized();
                    float turn = Mathf.RadToDeg(Mathf.Atan2(u.Cross(v).Dot(normal), u.Dot(v)));
                    if (turn is < MinimumTurn or > MaximumTurn) continue;
                    var chain = new List<int> { a, b, c }; var corners = new List<int> { b }; var turns = new List<float> { turn }; var members = new HashSet<int> { a, b, c };
                    bool closed = false; float scale = Math.Max(lu, lv), spacing = -1;
                    while (chain.Count < 160)
                    {
                        int p = chain[^2], q = chain[^1]; var direction = positions[q] - positions[p]; int best = -1; float bestError = float.PositiveInfinity, bestTurn = 0; bool corner = false;
                        float previous = turns[^1], tolerance = Math.Max(2.5f, .35f * previous);
                        // A corner at q closes the straight run from the previous corner; its length must match the last one.
                        float run = positions[q].DistanceTo(positions[corners[^1]]);
                        bool spaced = spacing < 0 || run >= spacing * .5f && run <= spacing * 2;
                        foreach (int r in neighbours[q])
                        {
                            if (r == p || r != chain[0] && members.Contains(r)) continue;
                            var w = positions[r] - positions[q]; if (w.LengthSquared() < 1e-10f || Math.Abs((positions[r] - positions[a]).Dot(normal)) > .05f * scale) continue;
                            float step = Mathf.RadToDeg(Mathf.Atan2(direction.Cross(w).Dot(normal), direction.Dot(w)));
                            float bend = Math.Abs(step - previous), straight = Math.Abs(step);
                            if (spaced && step >= MinimumTurn && step <= MaximumTurn && bend <= tolerance && bend < bestError) { bestError = bend; best = r; corner = true; bestTurn = step; }
                            if (straight <= 1.5f && straight < bestError) { bestError = straight; best = r; corner = false; }
                        }
                        if (best < 0) break;
                        if (corner) { spacing = run; corners.Add(q); turns.Add(bestTurn); }
                        if (best == chain[0]) { closed = true; break; }
                        chain.Add(best); members.Add(best);
                    }
                    if (closed)
                    {
                        var last = positions[a] - positions[chain[^1]]; var first = positions[b] - positions[a];
                        float step = Mathf.RadToDeg(Mathf.Atan2(last.Cross(first).Dot(normal), last.Dot(first)));
                        if (step >= MinimumTurn && step <= MaximumTurn) { corners.Add(a); turns.Add(step); }
                    }
                    if (closed ? corners.Count < 5 : corners.Count < 3) continue;
                    float total = 0; foreach (float t in turns) total += t; if (!closed && total < 45) continue;
                    var sorted = chain.ToArray(); Array.Sort(sorted); if (!found.Add(string.Join(',', sorted))) continue;
                    raw.Add((chain, corners, turns, closed, normal));
                }
            }
        }
        // Longest first; a chain contained in an accepted chain adds nothing.
        raw.Sort((x, y) => y.Chain.Count.CompareTo(x.Chain.Count));
        var kept = new List<HashSet<int>>();
        foreach (var (walked, corners, turns, closed, normal) in raw)
        {
            float smallest = float.PositiveInfinity, largest = 0, mean = 0; foreach (float t in turns) { smallest = Math.Min(smallest, t); largest = Math.Max(largest, t); mean += t / turns.Count; }
            var circle = largest <= smallest * 1.5f + 2 ? FitCircle(positions, corners) : null;
            var chain = walked;
            if (circle != null)
            {
                var c = circle.Value;
                bool Within(int vertex) => (positions[vertex] - c.Center).Length() <= c.Radius * 1.06f + .003f;
                if (closed) { if (!chain.TrueForAll(Within)) circle = null; }
                else
                {
                    // An open arc ends where the straight run after its last corner leaves the circle.
                    int first = chain.IndexOf(corners[0]), last = chain.IndexOf(corners[^1]);
                    while (first > 0 && Within(chain[first - 1])) first--;
                    while (last < chain.Count - 1 && Within(chain[last + 1])) last++;
                    chain = chain.GetRange(first, last - first + 1);
                }
            }
            if (circle == null)
            {
                // A smooth curve: at least four corners when open; it ends one segment after its end corners.
                if (!closed && corners.Count < 4) continue;
                chain = walked;
                if (!closed) { int first = Math.Max(0, walked.IndexOf(corners[0]) - 1), last = Math.Min(walked.Count - 1, walked.IndexOf(corners[^1]) + 1); chain = walked.GetRange(first, last - first + 1); }
            }
            if (!closed && chain.Count < 5) continue; // an open run needs at least four segments
            var set = new HashSet<int>(chain); bool contained = false;
            foreach (var other in kept) if (set.IsSubsetOf(other)) { contained = true; break; }
            if (contained) continue;
            var edges = new (int, int)[chain.Count - 1 + (closed ? 1 : 0)];
            for (int index = 0; index < edges.Length; index++) edges[index] = (chain[index], chain[(index + 1) % chain.Count]);
            // Every edge must be a shape edge. A run whose faces all lie in its own plane is the outline of a flat
            // sheet; only a complete one (disc, lid, wheel, round hole) counts, not a stretch of a wall's edge.
            var plane = circle?.Normal ?? normal; int shape = 0, bent = 0;
            foreach (var (p, q) in edges) { int kind = shapeEdge(p, q, plane); if (kind > 0) shape++; if (kind > 1) bent++; }
            if (shape < edges.Length || bent == 0 && !closed) continue;
            kept.Add(set);
            if (circle != null) profiles.Add(new(circle.Value.Center, circle.Value.Normal, circle.Value.Radius, largest, CurvedProfileKind.Arc, closed, chain.ToArray(), edges));
            else
            {
                var low = positions[chain[0]]; var high = low; var middle = Vector3.Zero; foreach (int vertex in chain) { low = low.Min(positions[vertex]); high = high.Max(positions[vertex]); middle += positions[vertex] / chain.Count; }
                profiles.Add(new(middle, normal, (high - low).Length() / 2, largest, CurvedProfileKind.Curve, closed, chain.ToArray(), edges));
            }
        }
    }

    /// <summary>Least-squares circle through planar points; null unless every point lies on it.</summary>
    private static (Vector3 Center, Vector3 Normal, float Radius)? FitCircle(IReadOnlyList<Vector3> positions, IReadOnlyList<int> ring)
    {
        var origin = positions[ring[0]]; var u = (positions[ring[1]] - origin).Normalized(); var normal = Vector3.Zero;
        for (int n = 2; n < ring.Count && normal.IsZeroApprox(); n++) normal = u.Cross(positions[ring[n]] - origin).Normalized();
        if (normal.IsZeroApprox()) return null; var v = normal.Cross(u);
        double xx = 0, xy = 0, yy = 0, xs = 0, ys = 0, xq = 0, yq = 0, qs = 0;
        foreach (int vertex in ring)
        {
            var delta = positions[vertex] - origin; double x = delta.Dot(u), y = delta.Dot(v), q = x * x + y * y;
            xx += x * x; xy += x * y; yy += y * y; xs += x; ys += y; xq += x * q; yq += y * q; qs += q;
        }
        var equations = new Basis(new((float)xx, (float)xy, (float)xs), new((float)xy, (float)yy, (float)ys), new((float)xs, (float)ys, ring.Count));
        if (Math.Abs(equations.Determinant()) < 1e-10f) return null;
        var fitted = equations.Inverse() * new Vector3((float)xq, (float)yq, (float)qs); float cx = fitted.X / 2, cy = fitted.Y / 2;
        float radius = Mathf.Sqrt(Math.Max(0, fitted.Z + cx * cx + cy * cy)); if (radius < .03f || !float.IsFinite(radius)) return null;
        var center = origin + u * cx + v * cy;
        foreach (int vertex in ring)
        {
            var delta = positions[vertex] - center;
            if (Math.Abs(delta.Dot(normal)) > radius * .05f + .003f || Math.Abs(delta.Length() - radius) > radius * .06f + .003f) return null;
        }
        return (center, normal, radius);
    }

    /// <summary>Flat caps: the convex outline of each coplanar connected patch, and complete regular sub-rings inside it
    /// (a wheel joined to its frame by a spoke), when their corners lie evenly on a circle.</summary>
    private static void FindOutlines(IReadOnlyList<Vector3> positions, List<(int A, int B, int C)> faces, HashSet<(int, int)> meshEdges, List<CurvedProfile> profiles)
    {
        var patches = new List<(Vector3 Normal, float Distance, HashSet<int> Vertices, Dictionary<(int, int), int> Edges)>();
        var byPlane = new Dictionary<(Vector3I, int), int>(); var nearby = new Dictionary<(Vector3I, int), List<int>>();
        foreach (var (a, b, c) in faces)
        {
            var normal = (positions[b] - positions[a]).Cross(positions[c] - positions[a]).Normalized();
            var direction = new Vector3I((int)Mathf.Round(normal.X * 1024), (int)Mathf.Round(normal.Y * 1024), (int)Mathf.Round(normal.Z * 1024));
            if (direction.X < 0 || direction.X == 0 && direction.Y < 0 || direction.X == 0 && direction.Y == 0 && direction.Z < 0) { direction = -direction; normal = -normal; }
            var key = (direction, (int)Mathf.Round(normal.Dot(positions[a]) * 1024));
            if (!byPlane.TryGetValue(key, out int patch))
            {
                patch = -1; var coarse = (new Vector3I((int)Mathf.Round(normal.X * 32), (int)Mathf.Round(normal.Y * 32), (int)Mathf.Round(normal.Z * 32)), (int)Mathf.Round(normal.Dot(positions[a]) * 8));
                if (!nearby.TryGetValue(coarse, out var near)) { near = new(); nearby.Add(coarse, near); }
                foreach (int other in near)
                {
                    if (patch >= 0) break; var p = patches[other];
                    if (p.Normal.Dot(normal) > .996f && Math.Abs(p.Normal.Dot(positions[a]) - p.Distance) < .02f && Math.Abs(p.Normal.Dot(positions[b]) - p.Distance) < .02f && Math.Abs(p.Normal.Dot(positions[c]) - p.Distance) < .02f) patch = other;
                }
                if (patch < 0) { patch = patches.Count; patches.Add((normal, normal.Dot(positions[a]), new(), new())); near.Add(patch); }
                byPlane.Add(key, patch);
            }
            var entry = patches[patch]; entry.Vertices.Add(a); entry.Vertices.Add(b); entry.Vertices.Add(c);
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) }) { var edge = p < q ? (p, q) : (q, p); entry.Edges[edge] = entry.Edges.GetValueOrDefault(edge) + 1; }
        }
        foreach (var patch in patches)
        {
            // Connected sets of the patch.
            var adjacency = new Dictionary<int, List<int>>();
            foreach (var (p, q) in patch.Edges.Keys)
            {
                if (!adjacency.TryGetValue(p, out var lp)) { lp = new(); adjacency.Add(p, lp); } lp.Add(q);
                if (!adjacency.TryGetValue(q, out var lq)) { lq = new(); adjacency.Add(q, lq); } lq.Add(p);
            }
            var visited = new HashSet<int>();
            foreach (int start in adjacency.Keys)
            {
                if (!visited.Add(start)) continue; var component = new List<int>(); var pending = new Stack<int>(); pending.Push(start);
                while (pending.TryPop(out int current)) { component.Add(current); foreach (int next in adjacency[current]) if (visited.Add(next)) pending.Push(next); }
                if (component.Count < 5) continue;
                var origin = positions[component[0]]; var normal = patch.Normal; var u = normal.Cross(Math.Abs(normal.Y) < .9f ? Vector3.Up : Vector3.Right).Normalized(); var v = normal.Cross(u);
                var projected = new List<(Vector2 Point, int Vertex)>();
                foreach (int vertex in component) { var delta = positions[vertex] - origin; projected.Add((new(delta.Dot(u), delta.Dot(v)), vertex)); }
                projected.Sort((x, y) => x.Point.X == y.Point.X ? x.Point.Y.CompareTo(y.Point.Y) : x.Point.X.CompareTo(y.Point.X));
                // Boundary edges of this connected set (used by one face of the patch).
                // The set's mesh edges: a cap's rim runs along them (or through one vertex on a chord).
                var members = new HashSet<int>(component); var open = new HashSet<(int, int)>();
                foreach (var pair in patch.Edges) if (members.Contains(pair.Key.Item1)) open.Add(pair.Key);
                if (projected.Count <= 48)
                {
                    var covered = new HashSet<int>(); bool found = true;
                    while (found)
                    {
                        found = false;
                        for (int i = 0; i < projected.Count - 2 && !found; i++) for (int j = i + 1; j < projected.Count - 1 && !found; j++) for (int k = j + 1; k < projected.Count && !found; k++)
                        {
                            if (covered.Contains(projected[i].Vertex) || covered.Contains(projected[j].Vertex) || covered.Contains(projected[k].Vertex)) continue;
                            var first = projected[j].Point - projected[i].Point; var second = projected[k].Point - projected[i].Point; float determinant = 2 * first.Cross(second);
                            if (Math.Abs(determinant) < 1e-7f) continue;
                            var center = projected[i].Point + new Vector2((second.Y * first.LengthSquared() - first.Y * second.LengthSquared()) / determinant, (first.X * second.LengthSquared() - second.X * first.LengthSquared()) / determinant);
                            float radius = center.DistanceTo(projected[i].Point); if (radius < .03f) continue;
                            var ring = new List<(int Vertex, float Angle)>();
                            foreach (var point in projected) if (!covered.Contains(point.Vertex) && Math.Abs(point.Point.DistanceTo(center) - radius) < radius * .035f + .003f) ring.Add((point.Vertex, Mathf.Atan2(point.Point.Y - center.Y, point.Point.X - center.X)));
                            if (ring.Count < 6) continue; ring.Sort((x, y) => x.Angle.CompareTo(y.Angle));
                            if (!EvenRing(positions, ring, open, component, radius)) continue;
                            var vertices = new int[ring.Count]; for (int n = 0; n < ring.Count; n++) { vertices[n] = ring[n].Vertex; covered.Add(ring[n].Vertex); }
                            AddOutline(positions, vertices, open, profiles); found = true;
                        }
                    }
                }
                // Convex hull of the set.
                var hull = new List<int>();
                for (int n = 0; n < projected.Count; n++) { while (hull.Count >= 2 && (projected[hull[^1]].Point - projected[hull[^2]].Point).Cross(projected[n].Point - projected[hull[^1]].Point) <= 1e-7f) hull.RemoveAt(hull.Count - 1); hull.Add(n); }
                int lower = hull.Count;
                for (int n = projected.Count - 2; n >= 0; n--) { while (hull.Count > lower && (projected[hull[^1]].Point - projected[hull[^2]].Point).Cross(projected[n].Point - projected[hull[^1]].Point) <= 1e-7f) hull.RemoveAt(hull.Count - 1); hull.Add(n); }
                if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
                if (hull.Count < 5) continue;
                var outline = new int[hull.Count]; for (int n = 0; n < hull.Count; n++) outline[n] = projected[hull[n]].Vertex;
                var circle = FitCircle(positions, outline); if (circle == null) continue;
                var c = circle.Value; float smallest = float.PositiveInfinity, largest = 0;
                for (int n = 0; n < outline.Length; n++)
                {
                    var radial = positions[outline[n]] - c.Center; var next = positions[outline[(n + 1) % outline.Length]] - c.Center;
                    float angle = Mathf.Acos(Math.Clamp(radial.Normalized().Dot(next.Normalized()), -1, 1)); smallest = Math.Min(smallest, angle); largest = Math.Max(largest, angle);
                }
                if (smallest < .05f || largest > smallest * 1.8f) continue;
                AddOutline(positions, outline, open, profiles);
            }
        }
    }

    private static bool EvenRing(IReadOnlyList<Vector3> positions, List<(int Vertex, float Angle)> ring, HashSet<(int, int)> open, List<int> component, float radius)
    {
        float smallest = float.PositiveInfinity, largest = 0;
        for (int n = 0; n < ring.Count; n++)
        {
            int start = ring[n].Vertex, end = ring[(n + 1) % ring.Count].Vertex;
            if (!open.Contains(start < end ? (start, end) : (end, start)))
            {
                // The rim may run through one intermediate boundary vertex on the chord.
                bool connected = false; var origin = positions[start]; var chord = positions[end] - origin; float squared = chord.LengthSquared(); float tolerance = Math.Min(.015625f, radius * .025f + .002f);
                foreach (int middle in component)
                {
                    if (middle == start || middle == end) continue;
                    if (!open.Contains(start < middle ? (start, middle) : (middle, start)) || !open.Contains(middle < end ? (middle, end) : (end, middle))) continue;
                    var delta = positions[middle] - origin; float t = delta.Dot(chord) / squared;
                    if (t > 0 && t < 1 && (delta - chord * t).LengthSquared() < tolerance * tolerance) { connected = true; break; }
                }
                if (!connected) return false;
            }
            float angle = Mathf.PosMod(ring[(n + 1) % ring.Count].Angle - ring[n].Angle, Mathf.Tau); smallest = Math.Min(smallest, angle); largest = Math.Max(largest, angle);
        }
        return smallest >= .05f && largest <= smallest * 1.8f;
    }

    /// <summary>An outline's chords become circle edges, including boundary edges lying on a chord.</summary>
    private static void AddOutline(IReadOnlyList<Vector3> positions, int[] ring, HashSet<(int, int)> open, List<CurvedProfile> profiles)
    {
        var circle = FitCircle(positions, ring); if (circle == null) return; var c = circle.Value;
        var edges = new List<(int, int)>(); var vertices = new List<int>(ring);
        float tolerance = Math.Min(.015625f, c.Radius * .025f + .002f);
        for (int n = 0; n < ring.Length; n++)
        {
            int a = ring[n], b = ring[(n + 1) % ring.Length]; edges.Add((a, b));
            var start = positions[a]; var direction = positions[b] - start; float length = direction.LengthSquared();
            foreach (var (p, q) in open)
            {
                if (p == a && q == b || p == b && q == a) continue;
                var first = positions[p] - start; var second = positions[q] - start; float t0 = first.Dot(direction) / length, t1 = second.Dot(direction) / length;
                if (t0 >= -1e-5f && t0 <= 1.00001f && t1 >= -1e-5f && t1 <= 1.00001f && (first - direction * t0).LengthSquared() < tolerance * tolerance && (second - direction * t1).LengthSquared() < tolerance * tolerance)
                { edges.Add((p, q)); if (!vertices.Contains(p)) vertices.Add(p); if (!vertices.Contains(q)) vertices.Add(q); }
            }
        }
        profiles.Add(new(c.Center, c.Normal, c.Radius, 360f / ring.Length, CurvedProfileKind.Outline, true, vertices.ToArray(), edges.ToArray()));
    }
}
