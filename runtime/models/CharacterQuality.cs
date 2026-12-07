// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.Models;

/// <summary>
/// Shared character quality preference: Original (sharp nearest-neighbour textures and unshaded meshes) or
/// Enhanced (4× edge-following pixel-art texture scaling, smooth shading, and cubic head-shell rounding).
/// </summary>
public partial class CharacterQuality : Node
{
    public static bool Enhanced { get; private set; }
    public static event Action? Changed;

    private static readonly Dictionary<ulong, ImageTexture> Scaled = new();
    private const string Original = "wol_original_texture";
    private const string OriginalMesh = "wol_original_mesh";
    private static readonly Dictionary<ulong, ArrayMesh> RoundedMeshes = new();

    public override void _Ready()
    {
        Enhanced = Wol.Engine.Display.DisplaySettings.Preference("characters", "enhanced", false);
    }

    public static void Choose(bool enhanced, bool save = true)
    {
        if (Enhanced == enhanced) return;
        Enhanced = enhanced;
        if (!save) { Changed?.Invoke(); return; }
        Wol.Engine.Display.DisplaySettings.SetPreference("characters", "enhanced", enhanced);
        Changed?.Invoke();
    }

    public static void Refresh() => Changed?.Invoke();

    public static void Apply(Node rig, int head = -1)
    {
        foreach (var found in rig.FindChildren("*", "MeshInstance3D", true, false))
        {
            var instance = (MeshInstance3D)found;
            if (instance.Mesh is not ArrayMesh mesh || instance.Name == "RetailView") continue;
            var whole = instance.HasMeta(OriginalMesh) ? instance.GetMeta(OriginalMesh).As<ArrayMesh>() : mesh;
            if (!instance.HasMeta(OriginalMesh)) instance.SetMeta(OriginalMesh, whole);
            if (Enhanced)
            {
                if (!RoundedMeshes.TryGetValue(whole.GetRid().Id, out var rounded)) RoundedMeshes[whole.GetRid().Id] = rounded = Rounded(whole, instance.Skin != null ? head : -1);
                instance.Mesh = rounded;
            }
            else instance.Mesh = whole;
            for (int surface = 0; surface < instance.Mesh.GetSurfaceCount(); surface++)
                if (instance.Mesh.SurfaceGetMaterial(surface) is StandardMaterial3D material) Apply(material);
        }
    }

    public static ArrayMesh Rounded(ArrayMesh mesh, int head)
    {
        var result = new ArrayMesh();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            var arrays = mesh.SurfaceGetArrays(surface);
            var material = mesh.SurfaceGetMaterial(surface);
            bool skinned = arrays[(int)Mesh.ArrayType.Bones].VariantType != Variant.Type.Nil;
            var positions = new List<Vector3>(arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array());
            var uvs = arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.Nil ? new List<Vector2>(new Vector2[positions.Count]) : new List<Vector2>(arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array());
            var colours = arrays[(int)Mesh.ArrayType.Color].VariantType == Variant.Type.Nil ? null : new List<Color>(arrays[(int)Mesh.ArrayType.Color].AsColorArray());
            var owner = new List<int>();
            if (skinned)
            {
                var bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
                int per = positions.Count > 0 ? bones.Length / positions.Count : 4;
                for (int v = 0; v < positions.Count; v++) owner.Add(bones[v * per]);
            }
            else for (int v = 0; v < positions.Count; v++) owner.Add(0);
            var indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil
                ? new List<int>(System.Linq.Enumerable.Range(0, positions.Count))
                : new List<int>(arrays[(int)Mesh.ArrayType.Index].AsInt32Array());
            bool rounds = skinned && head >= 0 && Closed(positions, owner, indices, head);
            for (int level = 0; rounds && level < 2; level++) Divide(positions, uvs, colours, owner, indices, head);
            var output = new Godot.Collections.Array();
            output.Resize((int)Mesh.ArrayType.Max);
            output[(int)Mesh.ArrayType.Vertex] = positions.ToArray();
            output[(int)Mesh.ArrayType.Normal] = Normals(positions, owner, indices);
            output[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
            if (skinned)
            {
                var newBones = new int[positions.Count * 4];
                var newWeights = new float[positions.Count * 4];
                for (int v = 0; v < positions.Count; v++) { newBones[v * 4] = owner[v]; newWeights[v * 4] = 1; }
                output[(int)Mesh.ArrayType.Bones] = newBones;
                output[(int)Mesh.ArrayType.Weights] = newWeights;
            }
            output[(int)Mesh.ArrayType.Index] = indices.ToArray();
            if (colours != null) output[(int)Mesh.ArrayType.Color] = colours.ToArray();
            result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, output);
            result.SurfaceSetMaterial(result.GetSurfaceCount() - 1, material);
        }
        return result;
    }

    private static Vector3[] Normals(List<Vector3> positions, List<int> owner, List<int> indices)
    {
        (int, int, int, int) Key(int v) => ((int)MathF.Round(positions[v].X * 64), (int)MathF.Round(positions[v].Y * 64), (int)MathF.Round(positions[v].Z * 64), owner[v]);
        var sums = new Dictionary<(int, int, int, int), Vector3>();
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            Vector3 a = positions[indices[t]], b = positions[indices[t + 1]], c = positions[indices[t + 2]];
            var normal = (c - a).Cross(b - a);
            for (int k = 0; k < 3; k++) sums[Key(indices[t + k])] = sums.GetValueOrDefault(Key(indices[t + k])) + normal;
        }
        var normals = new Vector3[positions.Count];
        for (int v = 0; v < positions.Count; v++)
            normals[v] = sums.TryGetValue(Key(v), out var n) && n.LengthSquared() > 0 ? n.Normalized() : Vector3.Up;
        return normals;
    }

    public static DirectionalLight3D Light(Node3D parent)
    {
        var light = new DirectionalLight3D { Name = "CharacterLight", LightEnergy = 0.7f, ShadowEnabled = false, LightSpecular = 0 };
        parent.AddChild(light);
        return light;
    }

    public static void Follow(DirectionalLight3D light, Camera3D camera, WorldEnvironment environment)
    {
        light.Visible = Enhanced;
        var settings = environment.Environment;
        if (settings.AmbientLightSource != Godot.Environment.AmbientSource.Color || settings.AmbientLightEnergy != 0.55f)
        {
            settings.AmbientLightSource = Godot.Environment.AmbientSource.Color;
            settings.AmbientLightColor = Colors.White;
            settings.AmbientLightEnergy = 0.55f;
        }
        var basis = camera.GlobalBasis;
        var from = (basis.Z * 0.6f - basis.X * 0.5f + Vector3.Up * 0.8f).Normalized();
        light.GlobalTransform = new Transform3D(Basis.LookingAt(-from, Mathf.Abs(from.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up), Vector3.Zero);
    }

    private static bool Closed(List<Vector3> positions, List<int> owner, List<int> indices, int head)
    {
        (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 64), (int)MathF.Round(p.Y * 64), (int)MathF.Round(p.Z * 64));
        var edges = new Dictionary<((int, int, int), (int, int, int)), int>();
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            if (owner[indices[t]] != head || owner[indices[t + 1]] != head || owner[indices[t + 2]] != head) continue;
            for (int k = 0; k < 3; k++)
            {
                var a = Key(positions[indices[t + k]]);
                var b = Key(positions[indices[t + (k + 1) % 3]]);
                if (a == b) continue;
                var edge = a.CompareTo(b) < 0 ? (a, b) : (b, a);
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            }
        }
        if (edges.Count < 20) return false;
        int open = 0, layered = 0;
        foreach (int count in edges.Values)
        {
            if (count > 2) layered++;
            if (count == 1) open++;
        }
        return layered * 40 <= edges.Count && open * 10 <= edges.Count * 3;
    }

    private static void Divide(List<Vector3> positions, List<Vector2> uvs, List<Color>? colours, List<int> owner, List<int> indices, int head)
    {
        (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 64), (int)MathF.Round(p.Y * 64), (int)MathF.Round(p.Z * 64));
        bool OnHead(int t) => owner[indices[t]] == head && owner[indices[t + 1]] == head && owner[indices[t + 2]] == head;
        var normals = new Dictionary<(int, int, int), Vector3>();
        var edges = new Dictionary<((int, int, int), (int, int, int)), int>();
        ((int, int, int), (int, int, int)) Edge((int, int, int) a, (int, int, int) b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            if (!OnHead(t)) continue;
            Vector3 a = positions[indices[t]], b = positions[indices[t + 1]], c = positions[indices[t + 2]];
            var normal = (b - a).Cross(c - a);
            foreach (var p in new[] { a, b, c }) normals[Key(p)] = normals.GetValueOrDefault(Key(p)) + normal;
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) }) edges[Edge(Key(p), Key(q))] = edges.GetValueOrDefault(Edge(Key(p), Key(q))) + 1;
        }
        Vector3 Normal(Vector3 p) => normals.TryGetValue(Key(p), out var n) && n.LengthSquared() > 0 ? n.Normalized() : Vector3.Zero;
        var made = new Dictionary<(int, int), int>();
        int Middle(int i, int j)
        {
            if (made.TryGetValue((Math.Min(i, j), Math.Max(i, j)), out int found)) return found;
            Vector3 a = positions[i], b = positions[j], na = Normal(a), nb = Normal(b);
            var middle = (a + b) / 2;
            if (edges.GetValueOrDefault(Edge(Key(a), Key(b))) == 2)
                middle -= ((b - a).Dot(na) * na + (a - b).Dot(nb) * nb) / 8;
            positions.Add(middle);
            uvs.Add((uvs[i] + uvs[j]) / 2);
            colours?.Add(colours[i].Lerp(colours[j], 0.5f));
            owner.Add(head);
            return made[(Math.Min(i, j), Math.Max(i, j))] = positions.Count - 1;
        }
        var next = new List<int>(indices.Count * 2);
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            int a = indices[t], b = indices[t + 1], c = indices[t + 2];
            if (!OnHead(t)) { next.Add(a); next.Add(b); next.Add(c); continue; }
            int ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
            next.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
        }
        indices.Clear();
        indices.AddRange(next);
    }

    private static void Apply(StandardMaterial3D material)
    {
        if (material.AlbedoTexture is not Texture2D current)
        {
            material.ShadingMode = Enhanced ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded;
            material.SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled;
            return;
        }
        var original = material.HasMeta(Original) ? material.GetMeta(Original).As<Texture2D>() : current;
        if (!material.HasMeta(Original)) material.SetMeta(Original, original);
        if (Enhanced)
        {
            if (!Scaled.TryGetValue(original.GetRid().Id, out var scaled))
            {
                var image = original.GetImage();
                if (image == null || image.IsEmpty()) return;
                var larger = Enlarge(image);
                larger.GenerateMipmaps();
                Scaled[original.GetRid().Id] = scaled = ImageTexture.CreateFromImage(larger);
            }
            material.AlbedoTexture = scaled;
            material.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
            material.ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel;
            material.DiffuseMode = BaseMaterial3D.DiffuseModeEnum.LambertWrap;
            material.SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled;
            material.Roughness = 1;
            material.Metallic = 0;
        }
        else
        {
            material.AlbedoTexture = original;
            material.TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest;
            material.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
        }
    }

    public static Image Enlarge(Image source)
    {
        var image = (Image)source.Duplicate();
        if (image.IsCompressed()) image.Decompress();
        image.Convert(Image.Format.Rgba8);
        var doubled = Upscale(Upscale(image));
        int width = doubled.GetWidth(), height = doubled.GetHeight();
        byte[] from = doubled.GetData();
        int At(int x, int y) => (Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)) * 4;
        byte[] Smooth(byte[] data)
        {
            var result = new byte[data.Length];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int p = At(x, y);
                    float r = 0, g = 0, b = 0, total = 0;
                    for (int dy = -2; dy <= 2; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int q = At(x + dx, y + dy);
                            if (!Alike(data, p, q, 12)) continue;
                            float w = 1f / (1 + dx * dx + dy * dy);
                            r += data[q] * w; g += data[q + 1] * w; b += data[q + 2] * w; total += w;
                        }
                    result[p] = (byte)Math.Round(r / total); result[p + 1] = (byte)Math.Round(g / total); result[p + 2] = (byte)Math.Round(b / total);
                    result[p + 3] = data[p + 3];
                }
            return result;
        }
        var smooth = Smooth(from);
        var blurred = Smooth(smooth);
        var to = new byte[from.Length];
        for (int i = 0; i < to.Length; i += 4)
        {
            for (int k = 0; k < 3; k++) to[i + k] = (byte)Math.Clamp(smooth[i + k] + 0.6f * (smooth[i + k] - blurred[i + k]), 0, 255);
            to[i + 3] = from[i + 3];
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, to);
    }

    private static bool Alike(byte[] data, int a, int b, float brightness = 48)
    {
        bool clearA = data[a + 3] < 128, clearB = data[b + 3] < 128;
        if (clearA || clearB) return clearA == clearB;
        float r1 = data[a], g1 = data[a + 1], b1 = data[a + 2], r2 = data[b], g2 = data[b + 1], b2 = data[b + 2];
        float y1 = 0.299f * r1 + 0.587f * g1 + 0.114f * b1, y2 = 0.299f * r2 + 0.587f * g2 + 0.114f * b2;
        float u1 = -0.169f * r1 - 0.331f * g1 + 0.5f * b1, u2 = -0.169f * r2 - 0.331f * g2 + 0.5f * b2;
        float v1 = 0.5f * r1 - 0.419f * g1 - 0.081f * b1, v2 = 0.5f * r2 - 0.419f * g2 - 0.081f * b2;
        return Math.Abs(y1 - y2) <= brightness && Math.Abs(u1 - u2) <= 7 && Math.Abs(v1 - v2) <= 6;
    }

    public static Image Upscale(Image source)
    {
        var image = (Image)source.Duplicate();
        if (image.IsCompressed()) image.Decompress();
        image.Convert(Image.Format.Rgba8);
        int width = image.GetWidth(), height = image.GetHeight();
        byte[] from = image.GetData(), to = new byte[width * height * 16];
        int At(int x, int y) => (Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)) * 4;
        bool Same(int a, int b) => Alike(from, a, b);
        void Put(int x, int y, int source) => Array.Copy(from, source, to, (y * width * 2 + x) * 4, 4);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int p = At(x, y), up = At(x, y - 1), left = At(x - 1, y), right = At(x + 1, y), down = At(x, y + 1);
                Put(x * 2, y * 2, Same(left, up) && !Same(left, down) && !Same(up, right) ? up : p);
                Put(x * 2 + 1, y * 2, Same(up, right) && !Same(up, left) && !Same(right, down) ? right : p);
                Put(x * 2, y * 2 + 1, Same(down, left) && !Same(down, right) && !Same(left, up) ? left : p);
                Put(x * 2 + 1, y * 2 + 1, Same(right, down) && !Same(right, up) && !Same(down, left) ? down : p);
            }
        return Image.CreateFromData(width * 2, height * 2, false, Image.Format.Rgba8, to);
    }
}
