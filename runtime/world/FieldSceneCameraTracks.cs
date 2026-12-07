using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<PresentationReceipt, CameraPart> _cameraTrackWaits = new(6,EqualityComparer<PresentationReceipt>.Default);
    /// <summary>
    /// Eases a camera scalar to a value over the ticks (at once with none). A roll (radians about the view) turns
    /// evenly from where it is to the value given, however far: the caller picks the way round.
    /// </summary>
    public Error SetCameraScalar(CameraPart component, float value, int ticks, bool relative = false, in PresentationReceipt receipt = default, CameraCompletion? completed = null, CameraEase ease = default)
    {
        if (component is not (CameraPart.Scale or CameraPart.Orbit or CameraPart.Pitch or CameraPart.Focal or CameraPart.Projection or CameraPart.Roll) || !float.IsFinite(value)) return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses();
        float start = component switch { CameraPart.Scale => CameraScale, CameraPart.Orbit => OrbitHeading, CameraPart.Pitch => OrbitPitch, CameraPart.Projection=>1/Mathf.Tan(Mathf.DegToRad(Camera.Fov)/2), CameraPart.Roll => CameraRoll, _ => Camera.Fov };
        float end = relative ? start + value : value;
        if (!float.IsFinite(end)) return Error.InvalidParameter;
        if(component==CameraPart.Projection && end<=0)return Error.InvalidParameter;
        if(component is CameraPart.Focal or CameraPart.Projection)ReplaceCameraTrack(component==CameraPart.Focal?CameraPart.Projection:CameraPart.Focal,default,default,null);
        if (component == CameraPart.Orbit && !relative)
        {
            float turn = Mathf.Wrap(end - start, -Mathf.Pi, Mathf.Pi); if (Mathf.IsEqualApprox(turn, -Mathf.Pi)) turn = Mathf.Pi;
            end = start + turn;
        }
        if (component == CameraPart.Roll && ticks == 0) { ReplaceCameraTrack(component, default, default, null); CameraRoll = Mathf.Wrap(end, -Mathf.Pi, Mathf.Pi); CameraViewRotation = new Quaternion(Vector3.Back, CameraRoll); _cameraPoseDirty = true; return Error.Ok; }
        return ReplaceCameraTrack(component, new(start, end, PresentationTick, ticks, component == CameraPart.Orbit, ease), receipt, completed);
    }

    /// <summary>
    /// Moves the eye or the target from where it is to <paramref name="end"/> over the ticks, along a path and with an
    /// ease (<see cref="CameraPath"/>; an orbit, turn or radius goes about the other point where it stands now).
    /// </summary>
    /// <para>With <paramref name="followsStaged"/> the end is the part's staged point (<see cref="SetCameraPoint"/>) as it
    /// stands each tick, so staging it again retargets the move.</para>
    public Error GuideCamera(CameraPart component, Vector3 end, int ticks, CameraEase ease, CameraPath path, in PresentationReceipt receipt = default, CameraCompletion? completed = null, bool followsStaged = false)
    {
        if (component is not (CameraPart.Eye or CameraPart.Target) || !end.IsFinite()) return Error.InvalidParameter;
        if (path.Kind == CameraPathKind.Actor && !Actors.ContainsKey(path.Actor)) return Error.DoesNotExist;
        bool eye = component == CameraPart.Eye;
        var start = eye ? (EyeResponse.Enabled ? _cameraEyeGoal : CameraEye) : (TargetResponse.Enabled ? _cameraTargetGoal : CameraTarget);
        if (path.Kind is CameraPathKind.Radius or CameraPathKind.Orbit or CameraPathKind.Turn or CameraPathKind.Follow) path = path with { Other = eye ? CameraTarget : CameraEye };
        var error = ReplaceCameraTrack(component, new(start, end, PresentationTick, ticks, ease, path, followsStaged), receipt, completed);
        if (error == Error.Ok) CameraFit = null;
        return error;
    }

    /// <summary>Gives the eye and target momentum (or takes it off): a move that ends then carries its last step into the next.</summary>
    public void SetCameraMomentum(bool eye, bool target)
    {
        CameraMomentum[(int)CameraPart.Eye] = (eye, false, default, default);
        CameraMomentum[(int)CameraPart.Target] = (target, false, default, default);
    }

    /// <summary>Stops the eye and target where they stand, taking their momentum off.</summary>
    public void StopCameraPoints()
    {
        ReplaceCameraTrack(CameraPart.Eye, default, default, null); ReplaceCameraTrack(CameraPart.Target, default, default, null);
        SetCameraMomentum(false, false);
    }

    /// <summary>
    /// Has an actor's place carry both camera points (they are then offsets from it); "" lets go, folding its last
    /// place into the points so the camera stays where it is.
    /// </summary>
    public Error SetCameraAnchor(string actor)
    {
        if (actor != "" && !Actors.ContainsKey(actor)) return Error.DoesNotExist;
        if (actor == "" && CameraAnchor != "" && Actors.TryGetValue(CameraAnchor, out var released))
        {
            var offset = released.Position;
            CameraEye += offset; CameraTarget += offset; _cameraEyeGoal += offset; _cameraTargetGoal += offset;
        }
        CameraAnchor = actor; _cameraPoseDirty = true;
        return Error.Ok;
    }
    public Error InterpolateCamera(CameraPart component, int ticks, bool snapStart = false, in PresentationReceipt receipt = default, CameraCompletion? completed = null)
    {
        if (component is not (CameraPart.Eye or CameraPart.Target)) return Error.InvalidParameter;
        var points = CameraPoints[(int)component];
        if (!points.Start.IsFinite() || !points.End.IsFinite()) return Error.InvalidParameter;
        var error = ReplaceCameraTrack(component, new(points.Start, points.End, PresentationTick, ticks), receipt, completed);
        if (error != Error.Ok) return error;
        CameraFit = null;
        if (snapStart) { CameraCutPending = true; if (component == CameraPart.Eye) CameraEye = _cameraEyeGoal = points.Start; else CameraTarget = _cameraTargetGoal = points.Start; }
        return Error.Ok;
    }
    public Error SnapCamera(CameraPart component, Vector3 destination)
    {
        if (component is not (CameraPart.Eye or CameraPart.Target) || !destination.IsFinite()) return Error.InvalidParameter;
        ReplaceCameraTrack(component, default, default, null); CameraFit = null; CameraCutPending = true; _cameraPoseDirty=true;
        if (component == CameraPart.Eye) CameraEye = _cameraEyeGoal = destination; else CameraTarget = _cameraTargetGoal = destination;
        return Error.Ok;
    }
    public Error MoveCamera(CameraPart component, Vector3 destination, float speed, int maximumTicks, float stopDistance = 0, in PresentationReceipt receipt = default, CameraCompletion? completed = null)
    {
        if (component is not (CameraPart.Eye or CameraPart.Target) || !destination.IsFinite() || !float.IsFinite(speed) || !float.IsFinite(stopDistance)) return Error.InvalidParameter;
        var current = component == CameraPart.Eye ? (EyeResponse.Enabled ? _cameraEyeGoal : CameraEye) : (TargetResponse.Enabled ? _cameraTargetGoal : CameraTarget);
        var error = ReplaceCameraTrack(component, new(destination, current.DirectionTo(destination) * Math.Max(0, speed), current.DistanceTo(destination), Math.Max(0, stopDistance), PresentationTick, maximumTicks), receipt, completed);
        if (error == Error.Ok) CameraFit = null; return error;
    }
    public bool CancelCameraTrack(in PresentationReceipt receipt)
    {
        if (!_cameraTrackWaits.Remove(receipt, out var component)) return false;
        if (CameraTracks[(int)component].Receipt != receipt) return false;
        CameraTracks[(int)component] = default; return true;
    }
    private Error ReplaceCameraTrack(CameraPart component, in CameraTrack transition, in PresentationReceipt receipt, CameraCompletion? completed)
    {
        if (completed != null && (!receipt.Awaited || _cameraTrackWaits.ContainsKey(receipt))) return Error.InvalidParameter;
        var previous = CameraTracks[(int)component];
        if (previous.Receipt is { } interrupted) _cameraTrackWaits.Remove(interrupted);
        ref var next = ref CameraTracks[(int)component]; next = transition;
        if (completed != null) { next.Receipt = receipt; next.Completed = completed; _cameraTrackWaits.Add(receipt, component); }
        if (previous.Receipt is { } oldReceipt) previous.Completed?.Invoke(oldReceipt, true);
        return Error.Ok;
    }
}
