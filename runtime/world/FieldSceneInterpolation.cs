using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private SceneManager? _presentation;
    private bool _presentationDirty;
    private bool _cameraPoseDirty;
    private readonly List<(string Actor, Node3D View, Basis BindBasis, bool Model)> _modelViews = new();
    private readonly HashSet<string> _presentationSnaps = new();

    /// <summary>
    /// Return the visuals to their authoritative poses before a source command outside the scene's own changes them, and
    /// publish the change with the next rendered frame: a frame the field's clock does not step (a menu over a stopped
    /// field) still shows what the source last set.
    /// </summary>
    public void BeginSourceChange()
    {
        _presentation?.RestorePresentationPoses();
        _presentationDirty = true;
    }

    /// <summary>Publish the complete source pose after synchronous source commands have been applied.</summary>
    public void CommitPresentationFrame()
    {
        _presentation?.RestorePresentationPoses();
        var anchor=CameraAnchor!="" && Actors.TryGetValue(CameraAnchor,out var anchored)?anchored.Position:Vector3.Zero;
        if (_cameraPoseDirty || CameraScriptMode || EyeResponse.Enabled || EventControlledInput) Camera.Position=CameraEye+anchor+CameraShakeOffset;
        if ((_cameraPoseDirty || CameraScriptMode) && CameraEye.DistanceSquaredTo(CameraTarget)>.00001f)
        {
            var direction=CameraTarget+CameraShakeTargetOffset-(CameraEye+CameraShakeOffset);
            Camera.Basis=Basis.LookingAt(direction,Math.Abs(direction.Normalized().Dot(Vector3.Up))>.99999f?Vector3.Forward:Vector3.Up)*new Basis(CameraViewRotation*new Quaternion(Vector3.Back,CameraNudgeRoll))*(MirrorView?ViewMirror:Basis.Identity);
        }
        _cameraPoseDirty=false;
        float viewYaw=Mathf.Atan2(Camera.Basis.Z.X,Camera.Basis.Z.Z);
        if (!Mathf.IsEqualApprox(viewYaw,CharacterCameraYaw))
        {
            foreach (var entry in CharacterDefinitions) if (entry.Value.CameraFacing)
            {
                string clip=AnimationStates.TryGetValue(entry.Key,out var activeTimeline)?activeTimeline.Clip:SpriteStates[entry.Key].Clip;
                UpdateCharacterDirection(entry.Key,clip.StartsWith("walk.",StringComparison.Ordinal));
            }
            CharacterCameraYaw=viewYaw;
        }
        foreach (var entry in CharacterSprites) entry.Value.Visible=SpriteShown(entry.Key,SpriteStates[entry.Key]);
        if (_presentation == null) return;
        double seconds = 1 / PresentationHz; ulong frame = (ulong)PresentationTick;
        foreach (var pair in CharacterSprites)
            if (pair.Key != PlayerId || !ControlEnabled || EventControlledInput) _presentation.CapturePresentationPose(pair.Value, seconds, frame, snap: _presentationSnaps.Contains(pair.Key));
        foreach (var pair in Rigs)
            if (pair.Key != PlayerId || !ControlEnabled || EventControlledInput) _presentation.CapturePresentationPose(pair.Value, seconds, frame, snap: _presentationSnaps.Contains(pair.Key));
        foreach (var pair in _modelViews)
            if (pair.Actor != PlayerId || !ControlEnabled || EventControlledInput) _presentation.CapturePresentationPose(pair.View, seconds, frame, snap: _presentationSnaps.Contains(pair.Actor));
        foreach (var effect in ParticleEffects) if (effect.Age >= 0) for (int index=0;index<effect.Count;index++)
            { var particle=effect.Particles[index]; if (particle.Sprite != null) { _presentation.CapturePresentationPose(particle.Sprite, seconds, frame, snap: particle.ResetPose); particle.ResetPose = false; } }
        foreach (var job in ScreenQuads.Values) if (job.Active && !job.ScreenPosition.HasValue) _presentation.CapturePresentationPose(job.Anchor, seconds, (ulong)ActorPresentationTick, "actors", applyVisual: false);
        if (CameraScriptMode || EyeResponse.Enabled || EventControlledInput || PlayerId == "") { _presentation.CapturePresentationPose(Camera, seconds, frame, snap: CameraCutPending); CameraCutPending = false; }
        bool playerSnap = !EventControlledInput && ControlEnabled && _presentationSnaps.Contains(PlayerId); _presentationSnaps.Clear(); if (playerSnap) _presentationSnaps.Add(PlayerId); _presentationDirty = false;
    }
    public override void _Process(double delta)
    {
        StepWarmUp(); ShowCompletedRounding();
        // Query every rendered frame: system brightness and output can change independently
        // of gameplay ticks. Only unshaded additive effects consume display headroom.
        float headroom = GetViewport().UseHdr2D ? GetWindow().GetOutputMaxLinearValue() : 1;
        float gain = float.IsFinite(AdditiveHighlightLimit) ? Math.Clamp(headroom, 1, Math.Max(1, AdditiveHighlightLimit)) : 1;
        if (!Mathf.IsEqualApprox(gain, _additiveHighlightGain))
        {
            _additiveHighlightGain = gain;
            foreach (var entry in _spriteMaterials) if (entry.Key.Blend == "add") entry.Value.SetShaderParameter(AdditiveHighlightParameter, gain);
            foreach (var entry in _particleMaterials) if (entry.Key.Blend == "add") entry.Value.SetShaderParameter(AdditiveHighlightParameter, gain);
        }
        PresentFireHighlight(headroom);
        PresentBackdropRing();
        PresentShadowCasters();
        if (_presentationDirty) CommitPresentationFrame();
        UpdateSpriteDepthSources();
        if (DepthCue != null || _depthCueBindings.Count != 0) PresentDepthCue();
        PresentOrderingTable();
        if (ScreenQuads.Count == 0 && ModelScreenScales.Count == 0) return;
        var camera = _presentation?.SamplePresentationPose(Camera).Transform ?? Camera.GlobalTransform; var view = camera.AffineInverse(); var projection = Camera.GetCameraProjection(); var viewport = GetViewport().GetVisibleRect().Size;
        foreach (var scale in ModelScreenScales.Values)
        {
            var pose = _presentation!.PresentationInterpolation ? _presentation.SamplePresentationPose(scale.View).Transform : ((Node3D)scale.View.GetParent()).GlobalTransform * scale.Pose;
            double focal = projection.Y.Y * scale.ReferenceSize.Y / 2;
            if (scale.FocalQuantum > 0) focal = Math.Round(focal / scale.FocalQuantum, MidpointRounding.AwayFromZero) * scale.FocalQuantum;
            double depth = Camera.Projection == Camera3D.ProjectionType.Orthogonal ? 1 : -(view * pose.Origin).Z;
            if (scale.DepthQuantum > 0 && Camera.Projection != Camera3D.ProjectionType.Orthogonal) depth = Math.Floor(depth / scale.DepthQuantum) * scale.DepthQuantum;
            if (depth <= 0 || focal <= 0) { _presentation.ApplyPresentationPose(scale.View, pose); continue; }
            double inverse = focal / (depth * scale.PixelsPerUnit);
            if (scale.InverseQuantum > 0) inverse = Math.Max(scale.InverseQuantum, Math.Floor(inverse / scale.InverseQuantum) * scale.InverseQuantum);
            double factor = 1 / inverse;
            if (scale.ScaleQuantum > 0) factor = Math.Floor(factor / scale.ScaleQuantum) * scale.ScaleQuantum;
            _presentation.ApplyPresentationPose(scale.View, new(pose.Basis.Scaled(Vector3.One * (float)factor), pose.Origin));
        }
        if (ScreenQuads.Count == 0) return;
        var canvas = DialogueLayer.GetGlobalTransform().AffineInverse();
        foreach (var job in ScreenQuads.Values)
        {
            if (!job.Active) { job.Control.Visible=false;continue; }
            if (job.ScreenPosition is { } fixedPosition) { var panel = job.Control; panel.Position = fixedPosition; panel.Visible = true; continue; }
            var anchor = job.Anchor; var world = _presentation?.SamplePresentationPose(anchor).Transform.Origin ?? anchor.GlobalPosition; var point = view * world; var clip = projection * new Vector4(point.X, point.Y, point.Z, 1); var control = job.Control;
            control.Visible = point.Z < 0 && clip.W > 0;
            if (control.Visible) control.Position = canvas * new Vector2((clip.X / clip.W + 1) * viewport.X / 2, (1 - clip.Y / clip.W) * viewport.Y / 2);
        }
    }
}
