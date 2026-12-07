using System;
using Godot;

namespace Wol.Engine.World;

/// <summary>An installed horizontal region, optionally intersected by an actor's vertical span.</summary>
public sealed class PolygonRegion
{
    private readonly Vector2[] _vertices;
    public float? PlaneHeight { get; }
    public PolygonRegion(ReadOnlySpan<Vector2> vertices, float? planeHeight = null)
    {
        if (vertices.Length < 3 || planeHeight is { } plane && !float.IsFinite(plane)) throw new ArgumentException("Invalid polygon region.");
        foreach (var vertex in vertices) if (!vertex.IsFinite()) throw new ArgumentException("A polygon region has a nonfinite corner.");
        _vertices = vertices.ToArray(); PlaneHeight = planeHeight;
    }
    public bool Contains(Vector2 point)
    {
        if (!point.IsFinite()) return false;
        bool inside = false;
        for (int index = 0, previous = _vertices.Length - 1; index < _vertices.Length; previous = index++)
        {
            var a = _vertices[previous]; var b = _vertices[index];
            double cross = ((double)b.X - a.X) * (point.Y - a.Y) - ((double)b.Y - a.Y) * (point.X - a.X);
            if (Math.Abs(cross) <= .000001 && point.X >= Math.Min(a.X, b.X) && point.X <= Math.Max(a.X, b.X) && point.Y >= Math.Min(a.Y, b.Y) && point.Y <= Math.Max(a.Y, b.Y)) return true;
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < ((double)b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }
    public bool Intersects(Vector3 point, float height)
    {
        if (!point.IsFinite() || !float.IsFinite(height) || height < 0) return false;
        if (PlaneHeight is { } plane && !(point.Y < plane && plane < point.Y + height)) return false;
        return Contains(new(point.X, point.Z));
    }
}
