using System;
using System.Collections.Generic;
using Godot;
using GDictionary = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

namespace Wol.Engine.World;

public readonly record struct SurfaceConstraints(int Class = 0, bool IgnoreMaterial = false, bool AllowUphill = false, bool InvertWalkable = false);
public readonly record struct SurfaceHit(bool Ok, Vector3 Position, int Triangle)
{
    public static readonly SurfaceHit Missing = new(false, default, -1);
}
public readonly record struct SurfaceRegion(Vector2 Origin, Vector2 Normal, int Positive, int Negative);
/// <summary>A surface that carries bodies standing on it (Grounded) or jumping over it (Airborne): units per second along a world heading.</summary>
public readonly record struct SurfacePush(float Speed, float Heading, bool Grounded, bool Airborne);
public readonly record struct WalkTriangle(int[] Vertices, int[] Neighbours, bool Walkable, int BlockedClasses, bool JumpUpHill, int JumpBlockedClasses, SurfaceRegion[] Regions, int MaterialIndex = 0, float SlideSpeed = 0, SurfacePush Push = default);

/// <summary>Owns converted walk geometry, its spatial index and reusable single-threaded query traversal.</summary>
public sealed class WalkSurface
{
    public Vector3[] Vertices { get; }
    public WalkTriangle[] Triangles { get; }
    /// <summary>Whether a triangle marked unwalkable stops bodies moving on this surface. A title whose higher layers
    /// let bodies cross such triangles (they only lose that layer's height there) clears it; queries that look for the
    /// unwalkable triangles themselves (<see cref="SurfaceConstraints.InvertWalkable"/>) are unaffected.</summary>
    public bool BlocksUnwalkable { get; set; } = true;
    /// <summary>A body moving on this surface may enter the triangle.</summary>
    public bool Passable(int index) => Triangles[index].Walkable || !BlocksUnwalkable;
    private readonly Dictionary<Vector2I, List<int>> _cells = new();
    private readonly Queue<int> _candidates;
    private readonly uint[] _visited;
    private uint _generation;

    public WalkSurface(Vector3[] vertices, WalkTriangle[] triangles)
    {
        ArgumentNullException.ThrowIfNull(vertices); ArgumentNullException.ThrowIfNull(triangles);
        Vertices = vertices; Triangles = triangles;
        _candidates = new(triangles.Length); _visited = new uint[triangles.Length];
        for (int index = 0; index < triangles.Length; index++)
        {
            ref readonly var triangle = ref triangles[index];
            if (triangle.Vertices.Length != 3 || triangle.Neighbours.Length != 3) throw new ArgumentException("Walk triangles need three corners and neighbours.", nameof(triangles));
            foreach (int vertex in triangle.Vertices) if ((uint)vertex >= vertices.Length) throw new ArgumentException("Walk triangle references a missing vertex.", nameof(triangles));
            var a = vertices[triangle.Vertices[0]]; var b = vertices[triangle.Vertices[1]]; var c = vertices[triangle.Vertices[2]];
            float margin = Math.Max(a.DistanceTo(b), Math.Max(a.DistanceTo(c), b.DistanceTo(c))) * .00001f + .000001f;
            var low = new Vector2I(Mathf.FloorToInt((Math.Min(a.X, Math.Min(b.X, c.X)) - margin) / 4), Mathf.FloorToInt((Math.Min(a.Z, Math.Min(b.Z, c.Z)) - margin) / 4));
            var high = new Vector2I(Mathf.FloorToInt((Math.Max(a.X, Math.Max(b.X, c.X)) + margin) / 4), Mathf.FloorToInt((Math.Max(a.Z, Math.Max(b.Z, c.Z)) + margin) / 4));
            for (int z = low.Y; z <= high.Y; z++) for (int x = low.X; x <= high.X; x++)
            {
                var key = new Vector2I(x, z); if (!_cells.TryGetValue(key, out var entries)) _cells[key] = entries = new(); entries.Add(index);
            }
        }
    }

    /// <summary>Decode the imported boundary format once. No dictionary is retained by the surface.</summary>
    public static WalkSurface Load(GDictionary layer)
    {
        using var source = layer["vertices"].AsGodotArray(); var vertices = new Vector3[source.Count];
        for (int i = 0; i < vertices.Length; i++) { using var point = source[i].AsGodotArray(); vertices[i] = new(point[0].AsSingle(), point[1].AsSingle(), point[2].AsSingle()); }
        using var faces = layer["triangles"].AsGodotArray(); var triangles = new WalkTriangle[faces.Count];
        for (int index = 0; index < triangles.Length; index++)
        {
            using var face = faces[index].AsGodotDictionary(); using var indices = face["vertices"].AsGodotArray();
            using var neighbours = face.GetValueOrDefault("neighbours", new GArray { -1, -1, -1 }).AsGodotArray();
            using var regions = face.GetValueOrDefault("regions", new GArray()).AsGodotArray(); var compiledRegions = new SurfaceRegion[regions.Count];
            for (int i = 0; i < regions.Count; i++)
            {
                using var region = regions[i].AsGodotDictionary(); using var origin = region["origin"].AsGodotArray(); using var normal = region["normal"].AsGodotArray();
                compiledRegions[i] = new(new(origin[0].AsSingle(), origin[1].AsSingle()), new(normal[0].AsSingle(), normal[1].AsSingle()), region.GetValueOrDefault("positive_blocked", 0).AsInt32(), region.GetValueOrDefault("negative_blocked", 0).AsInt32());
            }
            SurfacePush push = default;
            if (face.TryGetValue("surface_push", out var pushed))
            {
                using var carried = pushed.AsGodotDictionary();
                push = new(carried["speed"].AsSingle(), carried["heading"].AsSingle(), carried.GetValueOrDefault("grounded", true).AsBool(), carried.GetValueOrDefault("airborne", false).AsBool());
            }
            triangles[index] = new(new[] { indices[0].AsInt32(), indices[1].AsInt32(), indices[2].AsInt32() }, new[] { neighbours[0].AsInt32(), neighbours[1].AsInt32(), neighbours[2].AsInt32() }, face.GetValueOrDefault("walkable", true).AsBool(), face.GetValueOrDefault("blocked_classes", 0).AsInt32(), face.GetValueOrDefault("jump_uphill", false).AsBool(), face.GetValueOrDefault("jump_blocked_classes", 0).AsInt32(), compiledRegions,face.GetValueOrDefault("material_index",0).AsInt32(), face.GetValueOrDefault("slide_speed", 0f).AsSingle(), push);
        }
        return new(vertices, triangles) { BlocksUnwalkable = layer.GetValueOrDefault("unwalkable_blocks", true).AsBool() };
    }

    public SurfaceHit Project(Vector3 point, int startTriangle = -1, SurfaceConstraints? movement = null)
    {
        _candidates.Clear();
        _generation = unchecked(_generation + 1);
        if (_generation == 0) { Array.Clear(_visited); _generation = 1; }
        if (startTriangle >= Triangles.Length) return SurfaceHit.Missing;
        if (startTriangle < 0)
        {
            if (_cells.TryGetValue(new(Mathf.FloorToInt(point.X / 4), Mathf.FloorToInt(point.Z / 4)), out var entries)) foreach (int candidate in entries) _candidates.Enqueue(candidate);
        }
        else _candidates.Enqueue(startTriangle);
        var nearest = SurfaceHit.Missing; float distance = float.PositiveInfinity;
        int movementClass = movement?.Class ?? 0; bool unrestricted = movement?.IgnoreMaterial ?? false;
        while (_candidates.Count > 0)
        {
            int index = _candidates.Dequeue(); if ((uint)index >= Triangles.Length || _visited[index] == _generation) continue;
            _visited[index] = _generation; ref readonly var triangle = ref Triangles[index];
            bool invert = movement?.InvertWalkable ?? false;
            if (!unrestricted && ((invert ? triangle.Walkable : !Passable(index)) || (triangle.BlockedClasses & movementClass) != 0)) continue;
            var a = Vertices[triangle.Vertices[0]]; var b = Vertices[triangle.Vertices[1]]; var c = Vertices[triangle.Vertices[2]];
            float determinant = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z); if (Math.Abs(determinant) < .000001f) continue;
            float u = ((b.Z - c.Z) * (point.X - c.X) + (c.X - b.X) * (point.Z - c.Z)) / determinant, v = ((c.Z - a.Z) * (point.X - c.X) + (a.X - c.X) * (point.Z - c.Z)) / determinant;
            var weights = new Vector3(u, v, 1 - u - v); float height = a.Y * weights.X + b.Y * weights.Y + c.Y * weights.Z;
            if (!unrestricted && movement.HasValue && !movement.Value.AllowUphill && triangle.JumpUpHill && height > point.Y + .00001f) continue;
            if (Math.Min(weights.X, Math.Min(weights.Y, weights.Z)) >= -.00001f)
            {
                bool restricted = false;
                if (!unrestricted) foreach (ref readonly var region in triangle.Regions.AsSpan())
                {
                    float side = (point.X - region.Origin.X) * region.Normal.X + (point.Z - region.Origin.Y) * region.Normal.Y;
                    if (((side > 0 ? region.Positive : region.Negative) & movementClass) != 0) { restricted = true; break; }
                }
                if (restricted) continue;
                if (Math.Abs(point.Y - height) < distance) { distance = Math.Abs(point.Y - height); nearest = new(true, new(point.X, height, point.Z), index); }
                if (startTriangle >= 0) return nearest;
            }
            else if (startTriangle >= 0)
            {
                int corner = weights.X <= weights.Y && weights.X <= weights.Z ? 0 : weights.Y <= weights.Z ? 1 : 2;
                int neighbour = triangle.Neighbours[(corner + 1) % 3]; if (neighbour >= 0) _candidates.Enqueue(neighbour);
            }
        }
        return nearest;
    }
    /// <summary>Clip a segment at the first boundary of its connected permitted surface.</summary>
    public SurfaceHit Constrain(Vector3 origin,Vector3 destination,bool invertWalkable=false)
    {
        var start=Project(origin,-1,new(AllowUphill:true,InvertWalkable:invertWalkable));if(!start.Ok)return SurfaceHit.Missing;
        int triangleIndex=start.Triangle;var cursor=origin;
        for(int iteration=0;iteration<Triangles.Length*3+1;iteration++)
        {
            ref readonly var triangle=ref Triangles[triangleIndex];
            var a=Vertices[triangle.Vertices[0]];var b=Vertices[triangle.Vertices[1]];var c=Vertices[triangle.Vertices[2]];
            float winding=(b.X-a.X)*(c.Z-a.Z)-(b.Z-a.Z)*(c.X-a.X);
            if(Math.Abs(winding)<.000001f)return SurfaceHit.Missing;
            float sign=winding>0?1:-1,first=2;int crossed=-1;
            for(int edge=0;edge<3;edge++)
            {
                var left=Vertices[triangle.Vertices[edge]];var right=Vertices[triangle.Vertices[(edge+1)%3]];
                float endSide=((right.X-left.X)*(destination.Z-left.Z)-(right.Z-left.Z)*(destination.X-left.X))*sign;
                if(endSide>=-.00001f)continue;
                float startSide=((right.X-left.X)*(cursor.Z-left.Z)-(right.Z-left.Z)*(cursor.X-left.X))*sign;
                float ratio=Math.Max(0,startSide)/(Math.Max(0,startSide)-endSide);
                if(ratio<first){first=ratio;crossed=edge;}
            }
            if(crossed<0)return new(true,destination,triangleIndex);
            var boundary=cursor.Lerp(destination,first);boundary.Y=destination.Y;
            int neighbour=triangle.Neighbours[crossed];
            if((uint)neighbour>=Triangles.Length || Triangles[neighbour].Walkable==invertWalkable)return new(true,boundary,triangleIndex);
            triangleIndex=neighbour;cursor=boundary;
        }
        return SurfaceHit.Missing;
    }

}
