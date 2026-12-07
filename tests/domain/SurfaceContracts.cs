using System;
using Godot;
using Wol.Engine.World;

namespace Wol.Engine.DomainContracts;

internal static class SurfaceContracts
{
    public static void Run()
    {
        Vector3[] vertices = [new(0,0,0), new(1,0,0), new(0,0,1), new(1,0,1), new(0,1,0), new(1,1,0), new(0,1,1)];
        WalkTriangle[] triangles = [
            new(new[] {0,1,2}, new[] {-1,1,-1}, true, 0, false, 0, new[] { new SurfaceRegion(new(.5f,0), new(1,0), 4, 0) }),
            new(new[] {1,3,2}, new[] {-1,-1,0}, true, 0, false, 0, []),
            new(new[] {4,5,6}, new[] {-1,-1,-1}, true, 0, true, 0, [])];
        var surface = new WalkSurface(vertices, triangles);
        var held = surface.Project(new(.25f, 0, .25f)); var upper = surface.Project(new(.25f, 1, .25f));
        if (!held.Ok || held.Triangle != 0 || held.Position.Y != 0 || !upper.Ok || upper.Triangle != 2 || upper.Position.Y != 1) throw new Exception("Nearest layered surface changed.");
        if (!surface.Project(new(.75f,0,.75f), 0).Ok || surface.Project(new(2,0,2), 0).Ok || surface.Project(Vector3.Zero, 999).Ok) throw new Exception("Adjacency traversal or missing-surface rejection changed.");
        if (surface.Project(new(.75f,0,.1f), 0, new(Class: 4)).Ok || !surface.Project(new(.25f,0,.1f), 0, new(Class: 4)).Ok || !surface.Project(new(.75f,0,.1f), 0, new(Class: 1)).Ok || !surface.Project(new(.75f,0,.1f), 0, new(Class: 4, IgnoreMaterial: true)).Ok) throw new Exception("Material-region constraints changed.");
        if (surface.Project(new(.25f,0,.25f), 2, new()).Ok || !surface.Project(new(.25f,0,.25f), 2, new(AllowUphill: true)).Ok) throw new Exception("Jump-only uphill constraints changed.");
        for (int i = 0; i < 32; i++) surface.Project(new(.25f, i % 2, .25f));
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            var hit = surface.Project(new(.25f, i % 2, .25f)); if (!hit.Ok || hit.Position.Y != i % 2) throw new Exception("Repeated queries reused another hit's result.");
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (bytes != 0 || held.Position.Y != 0 || held.Triangle != 0) throw new Exception("Surface queries allocate or overwrite earlier values.");
        Console.WriteLine($"TYPED_SURFACE_CONTRACTS_PASS runtime_bytes={bytes} layered=1 adjacency=1 regions=1 uphill=1 invalid_triangle=1 retained_result_value=1");
        Vector2[] concaveCorners = [new(0,0), new(3,0), new(3,3), new(2,3), new(2,1), new(1,1), new(1,3), new(0,3)];
        var concave = new PolygonRegion(concaveCorners); Array.Reverse(concaveCorners); var reversed = new PolygonRegion(concaveCorners);
        if (!concave.Contains(new(.5f,2)) || concave.Contains(new(1.5f,2)) || !concave.Contains(new(1,2)) || concave.Contains(new(-.1f,0)) || !reversed.Contains(new(.5f,2)) || reversed.Contains(new(1.5f,2))) throw new Exception("A prepared region lost concavity, boundary inclusion or winding independence.");
        var volume = new PolygonRegion([new(-1,-1), new(1,-1), new(1,1), new(-1,1)], 0);
        if (!volume.Intersects(new(0,-.5f,0), .75f) || volume.Intersects(Vector3.Zero, .75f) || volume.Intersects(new(0,-.75f,0), .75f) || volume.Intersects(new(2,-.5f,0), .75f) || volume.Intersects(new(float.NaN,0,0), 1)) throw new Exception("A trigger plane lost strict actor-span intersection.");
        for (int warm = 0; warm < 64; warm++) { concave.Contains(new(.5f,2)); volume.Intersects(new(0,-.5f,0), .75f); }
        long regionBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int repeat = 0; repeat < 10000; repeat++) { if (!concave.Contains(new(.5f,2)) || !volume.Intersects(new(0,-.5f,0), .75f)) throw new Exception("An installed region changed."); }
        long regionBytes = GC.GetAllocatedBytesForCurrentThread() - regionBefore;
        if (regionBytes != 0) throw new Exception("Prepared regions allocate.");
        Console.WriteLine($"TYPED_REGION_PASS runtime_bytes={regionBytes} concave=1 winding=2 inclusive_edges=1 strict_plane=1 actor_span=1");
    }
}
