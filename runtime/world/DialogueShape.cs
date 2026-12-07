using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>
/// A dialogue's shaped frame, such as a speech balloon: points in the box's own pixels, polygons of them (three or four
/// points, a four-point one taken round its edge as 0, 1, 3, 2) filled with a paper texture that repeats every
/// <see cref="PaperPeriod"/> screen pixels, edges drawn in the outline colour, and a black shadow at the offset. It
/// opens and closes by scaling about the box's centre along a quarter sine over its ticks; the text shows once open.
/// </summary>
public sealed record DialogueShape(Vector2[] Points, int[][] Polygons, (int From, int To)[] Edges, Texture2D Paper, float PaperPeriod, Color Outline, Vector2 Shadow);

/// <summary>A shaped frame as drawn: its shape, its box and how far it has opened.</summary>
public partial class DialogueShapeView : Control
{
    public required DialogueShape Shape;
    public Rect2 Box;
    public int Tick, Ticks = 1;
    public bool Closing;
    public bool Open => !Closing && Tick >= Ticks;
    public bool Closed => Closing && Tick <= 0;

    /// <summary>Sets the opening or closing time, keeping how far it has gone.</summary>
    public void Retime(int ticks)
    {
        ticks = Math.Max(1, ticks);
        Tick = (int)MathF.Ceiling(Tick * ticks / (float)Ticks);
        Ticks = ticks;
    }

    public void Step()
    {
        Tick = Closing ? Math.Max(0, Tick - 1) : Math.Min(Ticks, Tick + 1);
        QueueRedraw();
    }

    public override void _Draw()
    {
        float scale = Mathf.Sin(Tick / (float)Ticks * Mathf.Pi / 2);
        if (scale <= 0) return;
        var centre = Box.Size / 2;
        Vector2 Place(int index) => centre + (Shape.Points[index] - centre) * scale;
        foreach (var polygon in Shape.Polygons)
        {
            var shadow = new Vector2[polygon.Length];
            for (int i = 0; i < polygon.Length; i++) shadow[i] = Place(polygon[i]) + Shape.Shadow;
            DrawColoredPolygon(Fan(shadow), Colors.Black);
        }
        foreach (var polygon in Shape.Polygons)
        {
            var points = new Vector2[polygon.Length];
            var uv = new Vector2[polygon.Length];
            for (int i = 0; i < polygon.Length; i++)
            {
                points[i] = Place(polygon[i]);
                uv[i] = (points[i] + Box.Position) / Shape.PaperPeriod;
            }
            DrawPolygon(Fan(points), new[] { Colors.White }, Fan(uv), Shape.Paper);
        }
        foreach (var (from, to) in Shape.Edges) DrawLine(Place(from), Place(to), Shape.Outline, 1);
    }

    private static Vector2[] Fan(Vector2[] points) => points.Length == 4 ? new[] { points[0], points[1], points[3], points[2] } : points;
}
