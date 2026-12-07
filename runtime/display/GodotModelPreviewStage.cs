// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using NumVector2 = System.Numerics.Vector2;
using NumVector3 = System.Numerics.Vector3;

namespace Wol.Engine.Display;

/// <summary>
/// Reusable Godot 3D model preview stage (<see cref="SubViewport"/> + <see cref="Camera3D"/>) implementing
/// <see cref="IModelPreviewStage"/> for status/equipment menu screens.
/// </summary>
public sealed partial class GodotModelPreviewStage : Node, IModelPreviewStage
{
    private readonly Vector2I _size;
    private readonly float _fovDegrees;
    private readonly float _near;
    private readonly float _far;
    private SubViewport? _viewport;
    private Camera3D? _camera;
    private string _clip = "";
    private bool _hasSubject;

    public GodotModelPreviewStage(int width = 640, int height = 576, float fovDegrees = 28.072487f, float near = 0.05f, float far = 32f)
    {
        _size = new Vector2I(width, height);
        _fovDegrees = fovDegrees;
        _near = near;
        _far = far;
    }

    public bool HasSubject => _hasSubject;

    public Texture2D EnsureTexture()
    {
        EnsureStage();
        return _viewport!.GetTexture();
    }

    private void EnsureStage()
    {
        if (_viewport != null) return;
        _viewport = new SubViewport
        {
            Name = "Stage",
            OwnWorld3D = true,
            TransparentBg = true,
            Size = _size,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        _camera = new Camera3D
        {
            KeepAspect = Camera3D.KeepAspectEnum.Height,
            Fov = _fovDegrees,
            Near = _near,
            Far = _far,
            Current = true,
        };
        _viewport.AddChild(_camera);
        AddChild(_viewport);
    }

    public void Clear()
    {
        _hasSubject = false;
        if (_viewport == null) return;
        foreach (var child in _viewport.GetChildren())
            if (child != _camera) { _viewport.RemoveChild(child); child.QueueFree(); }
    }

    public void ShowActorCopy(World.IPortableFieldPresentation? field, string actorId, string clipName)
    {
        if (field is World.GodotPortableFieldPresentation godotField
            && godotField.Inner.Actors.TryGetValue(actorId, out var source)
            && GodotObject.IsInstanceValid(source))
        {
            var player = source.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } list ? (AnimationPlayer)list[0] : null;
            ShowCopy(source, player, clipName);
        }
        else
        {
            Clear();
        }
    }

    /// <summary>Clones <paramref name="source"/> into the preview stage and plays <paramref name="clip"/> in a loop.</summary>
    public void ShowCopy(Node3D? source, AnimationPlayer? sourcePlayer, string clip, bool revealHeld = true, bool unshaded = true)
    {
        EnsureStage();
        Clear();
        _clip = clip;
        _hasSubject = source != null;
        if (source == null) return;
        var copy = (Node3D)source.Duplicate();
        copy.Transform = Transform3D.Identity;
        copy.Visible = true;
        _viewport!.AddChild(copy);
        if (revealHeld) RevealHeld(copy, false);
        if (unshaded)
        {
            foreach (var node in copy.FindChildren("*", "MeshInstance3D", true, false))
            {
                var mesh = (MeshInstance3D)node;
                if (mesh.Mesh == null) continue;
                for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
                    if (mesh.Mesh.SurfaceGetMaterial(surface) is StandardMaterial3D material && material.Duplicate() is StandardMaterial3D plain)
                    {
                        plain.AlbedoColor = plain.VertexColorUseAsAlbedo ? new Color(2, 2, 2) : Colors.White;
                        plain.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
                        mesh.SetSurfaceOverrideMaterial(surface, plain);
                    }
            }
        }
        if (sourcePlayer != null && source.GetPathTo(sourcePlayer) is var path && copy.GetNodeOrNull<AnimationPlayer>(path) is { } player)
        {
            player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Idle;
            player.Active = true;
            if (player.HasAnimation(clip)) player.Play(clip);
            player.AnimationFinished += _ => { if (player.HasAnimation(_clip)) player.Play(_clip); };
        }
    }

    private static void RevealHeld(Node node, bool held)
    {
        held |= node.Name == "Weapon" || node.Name == "Shield";
        if (held && node is Node3D shown) shown.Visible = true;
        foreach (var child in node.GetChildren()) RevealHeld(child, held);
    }

    public void SetCameraPose(NumVector3 eye, NumVector3 lookAt)
    {
        if (_camera == null) return;
        _camera.LookAtFromPosition(new Vector3(eye.X, eye.Y, eye.Z), new Vector3(lookAt.X, lookAt.Y, lookAt.Z), Vector3.Up);
    }

    public NumVector2? ProjectBone(string boneName, float virtualWidth, float virtualHeight, float yOffset = 0f)
    {
        if (_camera == null || _viewport == null || string.IsNullOrEmpty(boneName)) return null;
        if (_viewport.FindChildren("*", "Skeleton3D", true, false) is not { Count: > 0 } found) return null;
        var bones = (Skeleton3D)found[0];
        int index = bones.FindBone(boneName);
        if (index < 0) return null;
        var point = bones.GlobalTransform * bones.GetBoneGlobalPose(index).Origin;
        if (_camera.IsPositionBehind(point)) return null;
        var on = _camera.UnprojectPosition(point);
        return new NumVector2(on.X * virtualWidth / _size.X, on.Y * virtualHeight / _size.Y + yOffset);
    }
}
