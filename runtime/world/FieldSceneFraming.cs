using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    public Error FitCamera(CameraFitting? fitting)
    {
        if (fitting == null) { CameraFit = null; return Error.Ok; }
        if (Camera.Projection == Camera3D.ProjectionType.Orthogonal) return Error.Unavailable;
        if (fitting.Actors == null ||
            !fitting.ReferenceSize.IsFinite() || fitting.ReferenceSize.X <= 0 || fitting.ReferenceSize.Y <= 0 ||
            !float.IsFinite(fitting.ReferenceDistance) || fitting.ReferenceDistance <= 0 ||
            !float.IsFinite(fitting.MinimumDistance) || fitting.MinimumDistance <= 0 ||
            !float.IsFinite(fitting.Radius) || fitting.Radius <= 0 ||
            !float.IsFinite(fitting.Azimuth) || !float.IsFinite(fitting.Elevation) || Math.Abs(fitting.Elevation) >= Math.PI / 2 ||
            !float.IsFinite(fitting.Quantum) || fitting.Quantum < 0 || !float.IsFinite(fitting.ProjectionQuantum) || fitting.ProjectionQuantum < 0 ||
            !float.IsFinite(fitting.Response) || fitting.Response <= 0 || fitting.Response > 1) return Error.InvalidData;
        if (fitting.SelectionMask.HasValue && (fitting.Actors.Length>64 || fitting.Actors.Length<64 && (fitting.SelectionMask.Value>>fitting.Actors.Length)!=0)) return Error.InvalidData;
        int count=0;for (int index=0;index<fitting.Actors.Length;index++) if (fitting.Includes(index)) { count++;if (fitting.Actors[index]==null || !Actors.ContainsKey(fitting.Actors[index])) return Error.DoesNotExist; }
        if (count==0 && !fitting.AllowEmpty) return Error.InvalidData;
        if (count > 0 || CameraFit == null) { CameraFitEyeGoal = CameraEye; CameraFitTargetGoal = CameraTarget; }
        CameraFit = fitting; CameraFrame.Reset(); CameraScriptMode = true;
        for (int part = 0; part < CameraTracks.Length; part++) ReplaceCameraTrack((CameraPart)part, default, default, null);
        return Error.Ok;
    }

    public void BeginCameraFrame()
    {
        CameraFrame.Begin(CameraEye, CameraTarget, CameraFit); CameraFit = null; CameraScriptMode = true;
    }

    public void RestoreCameraFrame()
    {
        if (!CameraFrame.Active) return;
        CameraEye = _cameraEyeGoal = CameraFrame.SavedEye; CameraTarget = _cameraTargetGoal = CameraFrame.SavedTarget; CameraFit = CameraFrame.SavedFit;
        CameraFrame.Reset(); CameraCutPending = true;
    }

    /// <summary>Store a shot binding; inactive frames remain detached from the live camera.</summary>
    /// <remarks><paramref name="period"/> is the ticks per curve step (see <see cref="CameraChannelTrack"/>); <paramref name="group"/> names the binding for a frame-group wait.</remarks>
    public Error BindCameraFrame(CameraPart component, Vector3 position, string? actor = null, string? other = null, float height = 0, int ticks = 1, CameraCurve curve = CameraCurve.Linear, int period = 1, int group = 0)
    {
        if (component is not (CameraPart.Eye or CameraPart.Target) || !position.IsFinite() || !float.IsFinite(height) || curve is not (CameraCurve.Linear or CameraCurve.Approach) || period < 1 || group < 0) return Error.InvalidData;
        if (!string.IsNullOrEmpty(actor) && !Actors.ContainsKey(actor) || !string.IsNullOrEmpty(other) && !Actors.ContainsKey(other)) return Error.DoesNotExist;
        var start = component == CameraPart.Eye ? CameraEye : CameraTarget;
        CameraFrame.Bindings[(int)component] = new() { Active = true, Actor = actor, Other = other, Position = position, Height = height,
            Start = start, Current = start, Tick = PresentationTick, Duration = Math.Max(1, ticks), Period = period, Group = group, Curve = curve };
        return Error.Ok;
    }

    /// <summary>Store an authored channel without implicitly selecting its frame.</summary>
    public Error SetCameraFrameChannel(CameraChannel channel, float start, float end, int ticks = 1, CameraCurve curve = CameraCurve.Linear,
        float quantum = 0, bool relativeStart = false, bool relativeEnd = false, bool shortest = false, string? basisActor = null, float basisOffset = 0, int period = 1, int group = 0)
    {
        if ((uint)channel>(uint)CameraChannel.EyeHeight || curve is not (CameraCurve.Linear or CameraCurve.Approach) || !float.IsFinite(start) || !float.IsFinite(end) ||
            !float.IsFinite(quantum) || quantum < 0 || !float.IsFinite(basisOffset) || period < 1 || group < 0) return Error.InvalidData;
        float basis = 0;
        if (basisActor != null) { if (!Actors.ContainsKey(basisActor)) return Error.DoesNotExist; basis = ActorHeadings.GetValueOrDefault(basisActor) + basisOffset; }
        ref float current = ref CameraFrame.Channel(channel);
        start += basis + (relativeStart ? current : 0); end += relativeEnd ? start : basis;
        if (!float.IsFinite(start) || !float.IsFinite(end)) return Error.InvalidData;
        if (shortest && !relativeEnd) end = start + Mathf.Wrap(end - start, -Mathf.Pi, Mathf.Pi);
        current = start; CameraFrame.Tracks[(int)channel] = new(start, end, PresentationTick, ticks, curve, quantum, period, group);
        return Error.Ok;
    }
}
