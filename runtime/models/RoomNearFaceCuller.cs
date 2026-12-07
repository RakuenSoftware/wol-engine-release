// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.Models;

/// <summary>
/// Dynamically culls near-plane and oversized projected faces on static room <see cref="ArrayMesh"/> surfaces
/// using injected console projection and drop predicates (e.g. PS1 GTE near-cut and GPU 1023×511 drop).
/// Rebuilds a group's mesh only when its dropped-triangle mask changes.
/// </summary>
public sealed class RoomNearFaceCuller
{
    private sealed class RoomFaces
    {
        public required MeshInstance3D View;
        public required ArrayMesh Mesh;
        public required Vector3[][] Vertices, Normals;
        public required Vector2[][] Uv;
        public required Color[][] Colors;
        public required float[]?[][] Custom;
        public required Material[] Materials;
        public required int[][] Faces;
        public required bool[][] Dropped;
    }

    private readonly List<RoomFaces> _rooms = new();

    public void Clear() => _rooms.Clear();

    public void Register(MeshInstance3D view, ArrayMesh mesh, int[][] faces)
    {
        if (mesh.GetBlendShapeCount() > 0 || faces.Length != mesh.GetSurfaceCount()) return;
        int count = faces.Length;
        var vertices = new Vector3[count][];
        var normals = new Vector3[count][];
        var uv = new Vector2[count][];
        var colors = new Color[count][];
        var custom = new float[]?[count][];
        var materials = new Material[count];
        var dropped = new bool[count][];
        for (int i = 0; i < count; i++)
        {
            var arrays = mesh.SurfaceGetArrays(i);
            vertices[i] = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            uv[i] = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            colors[i] = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
            normals[i] = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            custom[i] = new float[]?[4];
            for (int channel = 1; channel <= 3; channel++)
                if (arrays[(int)Mesh.ArrayType.Custom0 + channel] is { VariantType: not Variant.Type.Nil } corners)
                    custom[i][channel] = corners.AsFloat32Array();
            materials[i] = mesh.SurfaceGetMaterial(i);
            int triangles = 0;
            foreach (int c in faces[i]) triangles += c;
            dropped[i] = new bool[triangles];
        }
        _rooms.Add(new RoomFaces
        {
            View = view,
            Mesh = mesh,
            Vertices = vertices,
            Normals = normals,
            Uv = uv,
            Colors = colors,
            Custom = custom,
            Materials = materials,
            Faces = faces,
            Dropped = dropped,
        });
    }

    public void Update(
        Camera3D camera,
        float projection,
        float far,
        float nearCut,
        float unitsPerMetre,
        bool disableCulling,
        RigNearProjector.ProjectVertex project,
        RigNearProjector.DropTriangle drop)
    {
        float reject = 4f * nearCut * 4096f / far;
        float least = projection / 2f * 4096f / far;
        var view = camera.GlobalTransform.AffineInverse();
        var screen = new System.Numerics.Vector2[6];
        foreach (var room in _rooms)
        {
            var toEye = view * room.View.GlobalTransform;
            bool changed = false;
            for (int surface = 0; surface < room.Faces.Length; surface++)
            {
                var vertices = room.Vertices[surface];
                int at = 0, triangle = 0;
                for (int face = 0; face < room.Faces[surface].Length; face++)
                {
                    int count = room.Faces[surface][face] * 3;
                    if (screen.Length < count) screen = new System.Numerics.Vector2[count];
                    float farthest = 0f;
                    for (int v = 0; v < count; v++)
                    {
                        var local = toEye * vertices[at + v] * unitsPerMetre;
                        farthest = Math.Max(farthest, -local.Z);
                        screen[v] = project(new(local.X, local.Y, local.Z), projection, least, 0f).Screen;
                    }
                    bool near = !disableCulling && farthest < reject;
                    for (int v = 0; v < count; v += 3, triangle++)
                    {
                        bool dropped = near || (!disableCulling && drop(screen[v], screen[v + 1], screen[v + 2]));
                        if (dropped != room.Dropped[surface][triangle]) { room.Dropped[surface][triangle] = dropped; changed = true; }
                    }
                    at += count;
                }
            }
            if (!changed) continue;
            room.Mesh.ClearSurfaces();
            for (int surface = 0; surface < room.Faces.Length; surface++)
            {
                var kept = new List<int>();
                for (int triangle = 0; triangle < room.Dropped[surface].Length; triangle++)
                    if (!room.Dropped[surface][triangle])
                        for (int v = triangle * 3; v < triangle * 3 + 3; v++) kept.Add(v);
                if (kept.Count == 0) kept.AddRange(new[] { 0, 0, 0 });
                using var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                Vector3[] vertices = room.Vertices[surface], normals = room.Normals[surface];
                var uv = room.Uv[surface];
                var colors = room.Colors[surface];
                arrays[(int)Mesh.ArrayType.Vertex] = kept.ConvertAll(v => vertices[v]).ToArray();
                arrays[(int)Mesh.ArrayType.TexUV] = kept.ConvertAll(v => uv[v]).ToArray();
                arrays[(int)Mesh.ArrayType.Color] = kept.ConvertAll(v => colors[v]).ToArray();
                arrays[(int)Mesh.ArrayType.Normal] = kept.ConvertAll(v => normals[v]).ToArray();
                long format = 0;
                for (int channel = 1; channel <= 3; channel++)
                {
                    int type = (int)Mesh.ArrayType.Custom0 + channel;
                    if (room.Custom[surface][channel] is not { } corners) continue;
                    var selected = new float[kept.Count * 4];
                    for (int v = 0; v < kept.Count; v++) Array.Copy(corners, kept[v] * 4, selected, v * 4, 4);
                    arrays[type] = selected;
                    format |= (long)Mesh.ArrayCustomFormat.RgbaFloat << ((int)Mesh.ArrayFormat.FormatCustom0Shift + channel * 3);
                }
                room.Mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, (Mesh.ArrayFormat)format);
                room.Mesh.SurfaceSetMaterial(surface, room.Materials[surface]);
            }
        }
    }
}
