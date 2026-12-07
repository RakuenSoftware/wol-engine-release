// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Wol.Engine.Models;
using Wol.Engine.Imaging;

namespace Wol.Engine;

/// <summary>Owns Godot resources and glTF export for a decoded, game-independent rig.</summary>
public partial class RiggedModel3D : Node3D
{
    public RiggedModel3D(RiggedModel model)
    {
        Name = "Character";
        var space = new Node3D { Name = "Space", Basis = new Basis(new Quaternion(model.Rotation.X, model.Rotation.Y, model.Rotation.Z, model.Rotation.W)).Scaled(Vector3.One * model.Scale) };
        AddChild(space);
        space.Owner = this;
        var skeleton = new Skeleton3D { Name = "Skeleton" };
        space.AddChild(skeleton);
        skeleton.Owner = this;
        for (int i = 0; i < model.Bones.Count; i++)
        {
            var bone = model.Bones[i];
            skeleton.AddBone($"b{i}");
            if (bone.Parent >= 0) skeleton.SetBoneParent(i, bone.Parent);
            skeleton.SetBoneRest(i, new Transform3D(Basis.Identity, new Vector3(bone.RestPosition.X, bone.RestPosition.Y, bone.RestPosition.Z)));
            skeleton.ResetBonePose(i);
        }
        var mesh = new ArrayMesh();
        for (int surfaceIndex = 0; surfaceIndex < model.Surfaces.Count; surfaceIndex++)
        {
            var surface = model.Surfaces[surfaceIndex];
            using var builder = new SurfaceTool();
            builder.SetSkinWeightCount(SurfaceTool.SkinWeightCount.Skin4Weights);
            builder.Begin(Mesh.PrimitiveType.Triangles);
            foreach (var vertex in surface.Vertices)
            {
                builder.SetUV(new Vector2(vertex.UV.X, vertex.UV.Y));
                if (surface.VertexColours) builder.SetColor(new Color(vertex.Colour.X, vertex.Colour.Y, vertex.Colour.Z, vertex.Colour.W));
                builder.SetBones(new[] { vertex.Bone, 0, 0, 0 });
                builder.SetWeights(new[] { 1f, 0, 0, 0 });
                builder.AddVertex(new Vector3(vertex.Position.X, vertex.Position.Y, vertex.Position.Z));
            }
            var material = new StandardMaterial3D
            {
                ResourceName = surface.Blend.ToString().ToLowerInvariant() + surfaceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                AlbedoColor = new Color(surface.ColourMultiplier.X, surface.ColourMultiplier.Y, surface.ColourMultiplier.Z, surface.ColourMultiplier.W),
                Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
                AlphaScissorThreshold = 0.5f,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = surface.TwoSided ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Back,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest,
            };
            if (surface.Texture is { } texture)
            {
                using var image = Image.CreateFromData(texture.Width, texture.Height, false,
                    texture.Format == RasterFormat.Rgba8 ? Image.Format.Rgba8 : Image.Format.L8, texture.Pixels);
                material.AlbedoTexture = ImageTexture.CreateFromImage(image);
            }
            if (surface.Blend != RigBlend.Opaque)
            {
                material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                material.BlendMode = surface.Blend switch { RigBlend.Add => BaseMaterial3D.BlendModeEnum.Add, RigBlend.Subtract => BaseMaterial3D.BlendModeEnum.Sub, _ => BaseMaterial3D.BlendModeEnum.Mix };
                material.DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled;
            }
            if (surface.VertexColours)
            {
                material.VertexColorUseAsAlbedo = true;
                material.VertexColorIsSrgb = true;
            }
            builder.SetMaterial(material);
            builder.Commit(mesh);
        }
        var instance = new MeshInstance3D { Name = "Mesh", Mesh = mesh, Skeleton = new NodePath(".."), Skin = skeleton.CreateSkinFromRestTransforms() };
        skeleton.AddChild(instance);
        instance.Owner = this;
        var player = new AnimationPlayer { Name = "AnimationPlayer" };
        AddChild(player);
        player.Owner = this;
        var library = new AnimationLibrary();
        foreach (var (name, animation) in model.Animations) library.AddAnimation(name, CreateAnimation(animation));
        player.AddAnimationLibrary("", library);
    }

    public byte[] Export()
    {
        using var document = new GltfDocument();
        using var state = new GltfState();
        var error = document.AppendFromScene(this, state);
        if (error != Error.Ok) throw new InvalidDataException($"The rig could not be converted ({error}).");
        byte[] buffer = document.GenerateBuffer(state);
        if (buffer.Length == 0) throw new InvalidDataException("The rig could not be built.");
        return buffer;
    }

    public static Animation CreateAnimation(RigClip source)
    {
        var animation = new Animation { Length = source.Length, LoopMode = Animation.LoopModeEnum.None };
        foreach (var bone in source.Tracks)
        {
            if (bone.Positions.Count > 0)
            {
                int track = animation.AddTrack(Animation.TrackType.Position3D);
                animation.TrackSetPath(track, $"Space/Skeleton:b{bone.Bone}");
                foreach (var key in bone.Positions) animation.PositionTrackInsertKey(track, key.Time, new Vector3(key.Value.X, key.Value.Y, key.Value.Z));
                animation.PositionTrackInsertKey(track, source.Length, animation.PositionTrackInterpolate(track, source.Length));
            }
            if (bone.Rotations.Count > 0)
            {
                int track = animation.AddTrack(Animation.TrackType.Rotation3D);
                animation.TrackSetPath(track, $"Space/Skeleton:b{bone.Bone}");
                foreach (var key in bone.Rotations) animation.RotationTrackInsertKey(track, key.Time, new Quaternion(key.Value.X, key.Value.Y, key.Value.Z, key.Value.W));
                animation.RotationTrackInsertKey(track, source.Length, animation.RotationTrackInterpolate(track, source.Length));
            }
            if (bone.Scales.Count > 0)
            {
                int track = animation.AddTrack(Animation.TrackType.Scale3D);
                animation.TrackSetPath(track, $"Space/Skeleton:b{bone.Bone}");
                // A zero bone scale hides it, but a singular transform breaks Godot's skeleton pose.
                foreach (var key in bone.Scales) animation.ScaleTrackInsertKey(track, key.Time,
                    new Vector3(key.Value.X, key.Value.Y, key.Value.Z).Max(Vector3.One / 4096));
                animation.ScaleTrackInsertKey(track, source.Length, animation.ScaleTrackInterpolate(track, source.Length));
            }
        }
        animation.LoopMode = source.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
        return animation;
    }

    /// <summary>Installs portable clips on the actual imported skeleton; existing clips are retained.</summary>
    public static void InstallClips(AnimationPlayer player, Skeleton3D skeleton, IEnumerable<(string Clip, RigClip Animation)> clips)
    {
        var library = player.GetAnimationLibrary("");
        string path = player.GetNode(player.RootNode).GetPathTo(skeleton).ToString();
        foreach (var (name, data) in clips)
        {
            if (library.HasAnimation(name)) continue;
            var animation = CreateAnimation(data);
            for (int track = 0; track < animation.GetTrackCount(); track++)
            {
                string original = animation.TrackGetPath(track).ToString();
                int bone = original.IndexOf(':');
                if (bone > 0) animation.TrackSetPath(track, path + original[bone..]);
            }
            library.AddAnimation(name, animation);
        }
    }
}
