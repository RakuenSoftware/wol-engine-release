using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public readonly record struct SurfaceContact(bool Intersects, float Height);
public readonly record struct ActorVisibility(bool Visible);
public readonly record struct ActorAlignment(bool Facing);
public readonly record struct CameraOrbit(float Heading, float Pitch, float Distance);

public partial class FieldScene
{
    public Error PrepareSurfaceProbe(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        ActorCollisionSurfaces.EnsureCapacity(Actors.Count);
        foreach (var view in _modelViews)
            if (view.Actor == actorId && view.Model && view.View is MeshInstance3D mesh && mesh.Mesh != null && !_projectedFaces.ContainsKey(SourceMeshOf(mesh.Mesh)))
                _projectedFaces.Add(SourceMeshOf(mesh.Mesh), SourceMeshOf(mesh.Mesh).GetFaces());
        return Error.Ok;
    }
    /// <summary>Marks an actor's model as a surface the controlled body stands on. A carrying surface also turns that body about its origin as it rotates. Omitted options keep their state.</summary>
    public Error SetActorCollisionSurface(string actorId, bool? enabled, bool? carry = null)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (enabled == true) ActorCollisionSurfaces.Add(actorId); else if (enabled == false) ActorCollisionSurfaces.Remove(actorId);
        if (carry == true) ActorCarrySurfaces.Add(actorId); else if (carry == false) ActorCarrySurfaces.Remove(actorId);
        return Error.Ok;
    }
    public Error ProbeActorSurface(string actorId, string targetId, out SurfaceContact contact)
    {
        contact = default;
        if (!Actors.ContainsKey(actorId) || !Actors.TryGetValue(targetId, out var target)) return Error.DoesNotExist;
        bool intersects = false; float height = 0;
        if (ActorCollisionSurfaces.Contains(actorId)) { var error = ActorSurfaceHeight(actorId, target.GlobalPosition, false, out intersects, out height); if (error != Error.Ok) return error; }
        contact = new(intersects, intersects ? height : 0); return Error.Ok;
    }
    /// <summary>Highest point of an actor's model surface above or below a world point.</summary>
    private Error ActorSurfaceHeight(string actorId, Vector3 point, bool cache, out bool intersects, out float height)
    {
        intersects = false; height = float.NegativeInfinity;
        foreach (var view in _modelViews)
        {
            if (view.Actor != actorId || !view.Model || view.View is not MeshInstance3D mesh || mesh.Mesh == null) continue;
            // Surfaces are the authored geometry, never a rounded display.
            var surface = SourceMeshOf(mesh.Mesh);
            if (!_projectedFaces.TryGetValue(surface, out var faces))
            {
                if (!cache) return Error.Unconfigured;
                faces = surface.GetFaces(); _projectedFaces.Add(surface, faces);
            }
            var transform = mesh.GlobalTransform;
            for (int index = 0; index + 2 < faces.Length; index += 3)
            {
                Vector3 a = transform * faces[index], b = transform * faces[index + 1], c = transform * faces[index + 2];
                float determinant = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (Math.Abs(determinant) < .000001f) continue;
                float u = ((b.Z - c.Z) * (point.X - c.X) + (c.X - b.X) * (point.Z - c.Z)) / determinant;
                float v = ((c.Z - a.Z) * (point.X - c.X) + (a.X - c.X) * (point.Z - c.Z)) / determinant;
                if (u < -.00001f || v < -.00001f || u + v > 1.00001f) continue;
                intersects = true; height = Math.Max(height, u * a.Y + v * b.Y + (1 - u - v) * c.Y);
            }
        }
        return Error.Ok;
    }
    public Error QueryActorVisibility(string actorId, Vector2 viewport, Rect2 rectangle, out ActorVisibility visibility)
    {
        visibility = default;
        if (!viewport.IsFinite() || viewport.X <= 0 || viewport.Y <= 0 || !rectangle.Position.IsFinite() || !rectangle.Size.IsFinite() || rectangle.Size.X < 0 || rectangle.Size.Y < 0) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        var local = Camera.ToLocal(actor.GlobalPosition);
        if (-local.Z < Camera.Near) return Error.Ok;
        var clip = Camera.GetCameraProjection() * new Vector4(local.X, local.Y, local.Z, 1);
        if (Math.Abs(clip.W) <= .000001f) return Error.Ok;
        var point = new Vector2(clip.X / clip.W * .5f + .5f, .5f - clip.Y / clip.W * .5f) * viewport;
        visibility = new(rectangle.HasPoint(point)); return Error.Ok;
    }
    public Error SampleSurface(Vector3 point, int layer, out SurfaceHit surface)
    {
        surface = SurfaceHit.Missing;
        if (!point.IsFinite() || (uint)layer >= WalkmeshLayers.Length) return Error.InvalidData;
        surface = SurfacePosition(point, -1, WalkmeshLayers[layer]); return surface.Ok ? Error.Ok : Error.InvalidData;
    }
    public Error QueryActorAlignment(string actorId, Vector3 point, out ActorAlignment alignment)
    {
        alignment = default;
        if (!point.IsFinite()) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        var delta = point - actor.Position; float heading = Mathf.Atan2(delta.X, delta.Z);
        alignment = new(Math.Abs(Mathf.Wrap(heading - ActorHeadings.GetValueOrDefault(actorId), -Mathf.Pi, Mathf.Pi)) <= Mathf.Tau / 4096);
        return Error.Ok;
    }
    public CameraOrbit MeasureCameraOrbit()
    {
        var offset = CameraPoints[(int)CameraPart.Eye].End - CameraPoints[(int)CameraPart.Target].End;
        return new(Mathf.PosMod(Mathf.Atan2(offset.X, offset.Z), Mathf.Tau), Mathf.RadToDeg(Mathf.Atan2(offset.Y, new Vector2(offset.X, offset.Z).Length())), offset.Length());
    }
}
