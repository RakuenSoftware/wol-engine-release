// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Wol.Engine.Models;
using Wol.Engine.Imaging;
using NVector3 = System.Numerics.Vector3;
using NVector2 = System.Numerics.Vector2;
using NVector4 = System.Numerics.Vector4;

namespace Wol.Engine.Tests;

public partial class ValidateRiggedModel : Node
{
    public override void _Ready()
    {
        RiggedModel3D? rig = null;
        Node? imported = null;
        var instances = new List<Node3D>();
        try
        {
            var data = new RiggedModel { Scale = 0.5f };
            data.Bones.Add(new(-1, NVector3.Zero));
            data.Bones.Add(new(0, new NVector3(-2, 0, 0)));
            foreach (var blend in Enum.GetValues<RigBlend>())
            {
                var surface = new RigSurface
                {
                    Blend = blend, TwoSided = true, VertexColours = true,
                    ColourMultiplier = new NVector4(2, 2, 2, 1),
                    Texture = new RasterImage(1, 1, pixels: new byte[] { 128, 64, 32, 255 }),
                };
                foreach (var point in new[] { new NVector3(-2, 0, 0), new NVector3(-1, 0, 0), new NVector3(-2, 1, 0) })
                    surface.Vertices.Add(new(point, NVector2.Zero, NVector4.One, 1));
                data.Surfaces.Add(surface);
            }
            var clip = new RigClip { Length = 1, Loop = true };
            var track = new RigBoneTrack { Bone = 0 };
            track.Positions.Add(new(0, NVector3.Zero));
            track.Positions.Add(new(0.1, new NVector3(3, 0, 0)));
            clip.Tracks.Add(track);
            data.Animations.Add(("stride", clip));
            var hiddenBone = new RigClip { Length = 1 };
            var hiddenTrack = new RigBoneTrack { Bone = 1 };
            hiddenTrack.Scales.Add(new(0, NVector3.Zero));
            hiddenBone.Tracks.Add(hiddenTrack);
            using (var hidden = RiggedModel3D.CreateAnimation(hiddenBone))
                if (hidden.ScaleTrackInterpolate(0, 0) != Vector3.One / 4096)
                    throw new InvalidOperationException("A hidden bone produced a singular backend transform.");
            rig = new RiggedModel3D(data);
            var skeleton = rig.GetNode<Skeleton3D>("Space/Skeleton");
            var mesh = rig.GetNode<MeshInstance3D>("Space/Skeleton/Mesh").Mesh;
            var animation = rig.GetNode<AnimationPlayer>("AnimationPlayer").GetAnimation("stride");
            if (skeleton.GetBoneCount() != 2 || skeleton.GetBoneParent(1) != 0 || skeleton.GetBoneGlobalRest(1).Origin != new Vector3(-2, 0, 0) ||
                rig.GetNode<Node3D>("Space").Scale != Vector3.One * 0.5f || mesh.GetSurfaceCount() != 4)
                throw new InvalidOperationException("The backend changed bone hierarchy, units or surfaces.");
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                var material = (StandardMaterial3D)mesh.SurfaceGetMaterial(i);
                var expected = (RigBlend)i;
                if (material.ResourceName != expected.ToString().ToLowerInvariant() + i || material.CullMode != BaseMaterial3D.CullModeEnum.Disabled ||
                    !material.VertexColorUseAsAlbedo || material.AlbedoTexture == null ||
                    material.Transparency != (expected == RigBlend.Opaque ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.Alpha))
                    throw new InvalidOperationException("The backend changed material pass semantics.");
            }
            if (animation.LoopMode != Animation.LoopModeEnum.Linear || animation.TrackGetKeyTime(0, animation.TrackGetKeyCount(0) - 1) != 1 ||
                animation.TrackGetKeyValue(0, animation.TrackGetKeyCount(0) - 1).AsVector3() != new Vector3(3, 0, 0))
                throw new InvalidOperationException("The backend failed to hold the final pose before enabling looping.");
            byte[] bytes = rig.Export();
            rig.Free(); rig = null;
            using var document = new GltfDocument();
            using var state = new GltfState();
            if (document.AppendFromBuffer(bytes, "", state) != Error.Ok || (imported = document.GenerateScene(state)) == null)
                throw new InvalidOperationException("The typed rig failed its glTF round trip.");
            var restored = imported.GetNode<AnimationPlayer>("AnimationPlayer").GetAnimation("stride");
            if (Math.Abs(restored.Length - 1) > 1e-6 || restored.PositionTrackInterpolate(0, restored.Length) != new Vector3(3, 0, 0))
                throw new InvalidOperationException("The glTF round trip dropped the held final frame.");
            imported.Free(); imported = null;
            using (var backend = new GodotAssetBackend())
            {
                IAssetBackend assets = backend;
                var plane = new RasterImage(1, 1, pixels: new byte[] { 12, 64, 200, 128 });
                if (assets.DecodeImage(assets.EncodeImage(plane)).Pixel(0, 0) != plane.Pixel(0, 0))
                    throw new InvalidOperationException("The asset interface changed image pixels.");
                var held = new RigClip { Length = 1 };
                var heldTrack = new RigBoneTrack { Bone = 0 };
                heldTrack.Positions.Add(new(0, new NVector3(2, 0, 0)));
                held.Tracks.Add(heldTrack);
                data.Animations.Add(("held", held));
                byte[] artifact = assets.CompileModel(data);
                var first = backend.InstantiateModel("fixture", artifact);
                instances.Add(first); AddChild(first);
                var second = backend.InstantiateModel("fixture", artifact);
                instances.Add(second); AddChild(second);
                var firstMesh = (ArrayMesh)((MeshInstance3D)first.FindChildren("*", "MeshInstance3D", true, false)[0]).Mesh;
                var secondMesh = (ArrayMesh)((MeshInstance3D)second.FindChildren("*", "MeshInstance3D", true, false)[0]).Mesh;
                var firstMaterial = (StandardMaterial3D)firstMesh.SurfaceGetMaterial(0);
                var secondMaterial = (StandardMaterial3D)secondMesh.SurfaceGetMaterial(0);
                firstMaterial.AlbedoColor = Colors.Red;
                if (firstMesh == secondMesh || firstMaterial == secondMaterial || secondMaterial.AlbedoColor == Colors.Red)
                    throw new InvalidOperationException("Model instances shared mutable mesh/material resources.");
                var player = (AnimationPlayer)first.FindChildren("*", "AnimationPlayer", true, false)[0];
                if (player.GetAnimation("stride").LoopMode != Animation.LoopModeEnum.Linear ||
                    player.GetAnimation("held").LoopMode != Animation.LoopModeEnum.None)
                    throw new InvalidOperationException("Backend artifacts lost their loop/hold metadata.");
                for (int i = 0; i < secondMesh.GetSurfaceCount(); i++)
                {
                    var material = (StandardMaterial3D)secondMesh.SurfaceGetMaterial(i);
                    if (!material.VertexColorUseAsAlbedo || material.AlbedoColor.R != 2 ||
                        material.Transparency != (i == 0 ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.Alpha))
                        throw new InvalidOperationException("The backend failed to reconstruct blend/vertex-colour semantics.");
                }
                var actualSkeleton = (Skeleton3D)first.FindChildren("*", "Skeleton3D", true, false)[0];
                RiggedModel3D.InstallClips(player, actualSkeleton, new[] { ("late", held) });
                var installed = player.GetAnimation("late");
                string bonePath = player.GetNode(player.RootNode).GetPathTo(actualSkeleton).ToString() + ":b0";
                if (installed.TrackGetPath(0).ToString() != bonePath || installed.PositionTrackInterpolate(0, 1) != new Vector3(2, 0, 0))
                    throw new InvalidOperationException("Portable clips were not rebound to the imported skeleton.");
                RiggedModel3D.InstallClips(player, actualSkeleton, new[] { ("late", clip) });
                if (player.GetAnimation("late") != installed)
                    throw new InvalidOperationException("Installing a repeated clip replaced an existing resource.");
                backend.ClearModels();
                if (secondMesh.GetSurfaceCount() != 4 || secondMaterial.AlbedoColor == Colors.Red)
                    throw new InvalidOperationException("Clearing backend templates damaged live model instances.");
                bool rejected = false;
                try { backend.InstantiateModel("damaged", new byte[] { 0, 1 }); }
                catch (IOException) { rejected = true; }
                if (!rejected) throw new InvalidOperationException("A damaged model artifact was accepted.");
            }
            foreach (var instance in instances) instance.Free();
            instances.Clear();
            GD.Print("RIGGED_MODEL_CONTRACTS_OK: typed rig, hierarchy, materials, duration and glTF round trip");
            GD.Print("ASSET_BACKEND_CONTRACTS_OK: portable interface, opaque artifacts, image pixels, loop metadata, instance ownership and late clips");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            rig?.Free(); imported?.Free();
            foreach (var instance in instances) instance.Free();
            GD.PrintErr("RIGGED_MODEL_CONTRACTS_FAILED: " + error);
            GetTree().Quit(1);
        }
    }
}
