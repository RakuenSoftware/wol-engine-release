// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Wol.Engine.Models;

/// <summary>
/// Projects a skinned Godot rig onto a camera-attached stand-in mesh when any vertex comes closer than a
/// console hardware projection's near-depth divide limit (for example PS1 GTE H/2 clamping and GPU triangle-size
/// culling). Console-specific projection and drop predicates are injected by the caller so the Godot backend
/// stays console-agnostic.
/// </summary>
public sealed class RigNearProjector
{
    public delegate (System.Numerics.Vector2 Screen, System.Numerics.Vector3 Drawn) ProjectVertex(
        System.Numerics.Vector3 local, float projection, float least, float nearest);

    public delegate bool DropTriangle(
        System.Numerics.Vector2 a, System.Numerics.Vector2 b, System.Numerics.Vector2 c);

    private sealed class Surfaces
    {
        public required MeshInstance3D Instance;
        public required Skeleton3D Skeleton;
        public Transform3D[] Poses = Array.Empty<Transform3D>();
        public Transform3D Rig;
        public required Godot.Collections.Array[] Arrays;
        public required Vector3[][] Vertices;
        public required int[][] Bones, Faces;
        public MeshInstance3D? Stand;
        public Mesh? Source;
        public Dictionary<int, Aabb> Pieces = new();
        public Vector3[]?[] Normals = Array.Empty<Vector3[]?>();
        public int[] BindBones = Array.Empty<int>();
        public Transform3D[] BindPoses = Array.Empty<Transform3D>();
        public Vector3[][]? Turned;
        public Vector3[][]? Locals, Placed;
        public Vector2[][]? Screen;
        public bool Shown;
        public bool Hidden;
    }

    private static readonly Mesh.ArrayType[] StandInChannels =
    {
        Mesh.ArrayType.Color, Mesh.ArrayType.TexUV, Mesh.ArrayType.TexUV2,
    };

    private List<Surfaces>? _surfaces;

    public void Update(
        Node3D root,
        Camera3D camera,
        float projection,
        float far,
        float unitsPerMetre,
        ProjectVertex project,
        DropTriangle drop)
    {
        if (_surfaces != null && _surfaces.Exists(e =>
            !GodotObject.IsInstanceValid(e.Instance) || !GodotObject.IsInstanceValid(e.Skeleton)
            || (e.Instance.Mesh != e.Source && e.Instance.Mesh != null)))
        {
            foreach (var entry in _surfaces)
            {
                if (entry.Stand != null && GodotObject.IsInstanceValid(entry.Stand)) entry.Stand.QueueFree();
                entry.Stand = null;
                if (entry.Hidden && GodotObject.IsInstanceValid(entry.Instance)) entry.Instance.Visible = true;
                entry.Hidden = false;
            }
            _surfaces = null;
        }

        if (_surfaces == null)
        {
            _surfaces = new List<Surfaces>();
            foreach (var found in root.FindChildren("*", "MeshInstance3D", true, false))
            {
                var instance = (MeshInstance3D)found;
                if (instance.Name == "Shadow" || instance.Mesh is not ArrayMesh whole || instance.Skin == null
                    || instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton) is not { } skeleton) continue;
                int count = whole.GetSurfaceCount();
                var entry = new Surfaces
                {
                    Instance = instance,
                    Skeleton = skeleton,
                    Arrays = new Godot.Collections.Array[count],
                    Vertices = new Vector3[count][],
                    Bones = new int[count][],
                    Faces = new int[count][],
                };
                for (int i = 0; i < count; i++)
                {
                    var arrays = whole.SurfaceGetArrays(i);
                    var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
                    var weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                    int per = vertices.Length > 0 ? bones.Length / vertices.Length : 0;
                    var bone = new int[vertices.Length];
                    for (int v = 0; v < vertices.Length; v++)
                    {
                        int best = 0;
                        for (int k = 1; k < per; k++) if (weights[v * per + k] > weights[v * per + best]) best = k;
                        bone[v] = per > 0 ? bones[v * per + best] : 0;
                    }
                    entry.Arrays[i] = arrays;
                    entry.Vertices[i] = vertices;
                    entry.Bones[i] = bone;
                    entry.Faces[i] = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil
                        ? Enumerable.Range(0, vertices.Length).ToArray()
                        : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                }
                entry.Source = whole;
                instance.TreeExiting += () =>
                {
                    if (entry.Stand != null && GodotObject.IsInstanceValid(entry.Stand)) entry.Stand.QueueFree();
                    entry.Stand = null;
                };
                entry.Normals = new Vector3[]?[count];
                for (int i = 0; i < count; i++)
                    entry.Normals[i] = entry.Arrays[i][(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.Nil
                        ? null : entry.Arrays[i][(int)Mesh.ArrayType.Normal].AsVector3Array();
                int binds = instance.Skin.GetBindCount();
                entry.BindBones = new int[binds];
                entry.BindPoses = new Transform3D[binds];
                for (int b = 0; b < binds; b++)
                {
                    int bone = instance.Skin.GetBindBone(b);
                    entry.BindBones[b] = bone >= 0 ? bone : skeleton.FindBone(instance.Skin.GetBindName(b));
                    entry.BindPoses[b] = instance.Skin.GetBindPose(b);
                }
                for (int i = 0; i < count; i++)
                    for (int v = 0; v < entry.Vertices[i].Length; v++)
                    {
                        int bind = entry.Bones[i][v];
                        var local = instance.Skin.GetBindPose(bind) * entry.Vertices[i][v];
                        entry.Pieces[bind] = entry.Pieces.TryGetValue(bind, out var box) ? box.Expand(local) : new Aabb(local, Vector3.Zero);
                    }
                _surfaces.Add(entry);
            }
        }

        float least = projection / 2f * 4096f / far;
        var eye = camera.GlobalTransform.AffineInverse();
        var from = camera.GlobalPosition;

        void Restore()
        {
            foreach (var entry in _surfaces!)
            {
                if (entry.Stand != null) { entry.Stand.QueueFree(); entry.Stand = null; }
                if (entry.Hidden) { entry.Instance.Visible = true; entry.Hidden = false; }
            }
        }

        void Hide()
        {
            foreach (var entry in _surfaces!)
            {
                if (entry.Stand != null) { entry.Stand.QueueFree(); entry.Stand = null; }
                if (entry.Instance.Visible) { entry.Instance.Visible = false; entry.Hidden = true; }
            }
        }

        if (!root.Visible || root.GlobalPosition.DistanceTo(from) * unitsPerMetre > least + 2048f) { Restore(); return; }

        float nearest = float.MaxValue;
        foreach (var entry in _surfaces)
        {
            int boneCount = entry.Skeleton.GetBoneCount();
            if (entry.Poses.Length != boneCount) entry.Poses = new Transform3D[boneCount];
            entry.Rig = entry.Skeleton.GlobalTransform;
            for (int b = 0; b < boneCount; b++)
            {
                entry.Poses[b] = entry.Skeleton.GetBoneGlobalPose(b);
                nearest = Math.Min(nearest, -(eye * (entry.Rig * entry.Poses[b].Origin)).Z * unitsPerMetre);
            }
        }
        if (nearest > least + 160f) { Restore(); return; }

        foreach (var entry in _surfaces)
            for (int b = 0; b < entry.Poses.Length; b++) entry.Poses[b] = entry.Rig * entry.Poses[b];

        bool any = false, front = false, below = false;
        foreach (var entry in _surfaces)
        {
            var instance = entry.Instance;
            if (entry.Locals == null)
            {
                entry.Locals = new Vector3[entry.Arrays.Length][];
                entry.Turned = new Vector3[entry.Arrays.Length][];
                entry.Placed = new Vector3[entry.Arrays.Length][];
                entry.Screen = new Vector2[entry.Arrays.Length][];
                for (int surface = 0; surface < entry.Arrays.Length; surface++)
                {
                    int corners = entry.Vertices[surface].Length;
                    (entry.Locals[surface], entry.Turned[surface], entry.Placed[surface], entry.Screen[surface]) =
                        (new Vector3[corners], new Vector3[corners], new Vector3[corners], new Vector2[corners]);
                }
            }
            entry.Shown = instance.IsInsideTree() && (instance.Visible || entry.Hidden)
                && (instance.GetParent() is not Node3D parent || parent.IsVisibleInTree());
            for (int surface = 0; entry.Shown && surface < entry.Arrays.Length; surface++)
            {
                var vertices = entry.Vertices[surface];
                var local = entry.Locals[surface];
                var normals = entry.Normals[surface];
                var turned = entry.Turned![surface];
                for (int v = 0; v < vertices.Length; v++)
                {
                    int bind = entry.Bones[surface][v];
                    var frame = entry.Poses[Math.Max(0, entry.BindBones[bind])] * entry.BindPoses[bind];
                    var world = frame * vertices[v];
                    if (normals != null) turned[v] = (frame.Basis * normals[v]).Normalized();
                    local[v] = eye * world * unitsPerMetre;
                    any = true;
                    front |= local[v].Z < 0;
                    below |= -local[v].Z < least;
                }
            }
        }
        if (!any) { Restore(); return; }
        if (!front || Inside(from)) { Hide(); return; }
        if (!below) { Restore(); return; }

        float nearClip = Math.Max(camera.Near * unitsPerMetre * 1.05f, 1f);
        var kept = new List<int>();
        for (int m = 0; m < _surfaces.Count; m++)
        {
            var entry = _surfaces[m];
            var instance = entry.Instance;
            if (!instance.IsInsideTree() || !(instance.Visible || entry.Hidden) || (!entry.Shown && entry.Arrays.Length > 0))
            {
                if (entry.Stand != null) entry.Stand.Visible = false;
                continue;
            }
            var mesh = new ArrayMesh();
            for (int surface = 0; surface < entry.Arrays.Length; surface++)
            {
                var local = entry.Locals![surface];
                var placed = entry.Placed![surface];
                var screen = entry.Screen![surface];
                for (int v = 0; v < local.Length; v++)
                {
                    var (s, drawn) = project(new(local[v].X, local[v].Y, local[v].Z), projection, least, nearClip);
                    screen[v] = new Vector2(s.X, s.Y);
                    placed[v] = new Vector3(drawn.X, drawn.Y, drawn.Z) / unitsPerMetre;
                }
                kept.Clear();
                var faces = entry.Faces[surface];
                for (int f = 0; f + 2 < faces.Length; f += 3)
                {
                    var sa = screen[faces[f]];
                    var sb = screen[faces[f + 1]];
                    var sc = screen[faces[f + 2]];
                    if (drop(new(sa.X, sa.Y), new(sb.X, sb.Y), new(sc.X, sc.Y))) continue;
                    kept.Add(faces[f]); kept.Add(faces[f + 1]); kept.Add(faces[f + 2]);
                }
                using var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                var source = entry.Arrays[surface];
                arrays[(int)Mesh.ArrayType.Vertex] = placed;
                foreach (var kind in StandInChannels)
                {
                    using var channel = source[(int)kind];
                    arrays[(int)kind] = channel;
                }
                using var sourceNormals = source[(int)Mesh.ArrayType.Normal];
                if (sourceNormals.VariantType != Variant.Type.Nil)
                {
                    var turned = entry.Turned![surface];
                    for (int v = 0; v < turned.Length; v++) turned[v] = (eye.Basis * turned[v]).Normalized();
                    arrays[(int)Mesh.ArrayType.Normal] = turned;
                }
                arrays[(int)Mesh.ArrayType.Index] = kept.Count > 0 ? kept.ToArray() : new[] { 0, 0, 0 };
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                mesh.SurfaceSetMaterial(surface, instance.GetActiveMaterial(surface));
            }
            if (entry.Stand == null || entry.Stand.GetParent() != camera)
            {
                entry.Stand?.QueueFree();
                var stand = entry.Stand = new MeshInstance3D { Name = $"RetailView{instance.GetInstanceId()}", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                camera.AddChild(stand);
            }
            entry.Stand.Transform = Transform3D.Identity;
            entry.Stand.Mesh = mesh;
            entry.Stand.Visible = true;
            if (instance.Visible) { instance.Visible = false; entry.Hidden = true; }
        }
    }

    private bool Inside(Vector3 point)
    {
        if (_surfaces == null) return false;
        foreach (var entry in _surfaces)
        {
            if (!entry.Instance.IsInsideTree() || (entry.Instance.GetParent() is Node3D parent && !parent.IsVisibleInTree())) continue;
            foreach (var (bind, box) in entry.Pieces)
            {
                if (box.Size.X <= 0 || box.Size.Y <= 0 || box.Size.Z <= 0 || bind >= entry.BindBones.Length) continue;
                var frame = entry.Poses[Math.Max(0, entry.BindBones[bind])];
                if (box.HasPoint(frame.AffineInverse() * point)) return true;
            }
        }
        return false;
    }
}
