using Godot;
using System;

namespace Wol.Engine.World;

public readonly record struct CameraCapture(Vector3 Eye, Vector3 Target);

public partial class FieldScene
{
    /// <summary>Rotate the view about its eye without moving the authored eye or target.</summary>
    public Error SetCameraViewRotation(Quaternion rotation)
    {
        if(!rotation.IsFinite() || !rotation.IsNormalized())return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses();CameraViewRotation=rotation;_cameraPoseDirty=true;return Error.Ok;
    }

    /// <summary>
    /// Moves the eye and target together by an offset in the view's own axes (across, up, toward the target) and rolls
    /// the view by an angle (radians), on top of the pose until nudged again: a game's per-tick shake.
    /// </summary>
    public Error NudgeCamera(Vector3 offset, float roll)
    {
        if(!offset.IsFinite() || !float.IsFinite(roll))return Error.InvalidParameter;
        if(offset==CameraNudge && roll==CameraNudgeRoll)return Error.Ok;
        CameraNudge=offset;CameraNudgeRoll=roll;_cameraPoseDirty=true;return Error.Ok;
    }

    /// <summary>Shift the projection origin in fractions of the near-plane height.</summary>
    public Error SetCameraFrustumOffset(Vector2 offset)
    {
        if(!offset.IsFinite())return Error.InvalidParameter;
        if(Camera.Projection!=Camera3D.ProjectionType.Frustum)return Error.Unavailable;
        Camera.FrustumOffset=offset*Camera.Size;_cameraPoseDirty=true;return Error.Ok;
    }
    private static readonly StringName CameraLeftAction = "field_camera_left", CameraRightAction = "field_camera_right";
    public bool CameraOrbitControlEnabled { get; private set; }
    public byte CameraOrbitStopMask { get; private set; }
    private float _manualOrbitStep = Mathf.Pi / 4;
    private int _manualOrbitTicks = 8;
    public Error SetCameraOrbitControl(bool enabled, float step = Mathf.Pi / 4, int ticks = 8)
    {
        if (!float.IsFinite(step) || step <= 0 || step > Mathf.Pi || ticks < 1) return Error.InvalidParameter;
        CameraOrbitControlEnabled = enabled; _manualOrbitStep = step; _manualOrbitTicks = ticks; return Error.Ok;
    }
    public void SetCameraOrbitStops(byte mask) => CameraOrbitStopMask = mask;
    public Error OrbitCameraFromInput(int direction)
    {
        if (direction is not (-1 or 1)) return Error.InvalidParameter;
        if (!CameraOrbitControlEnabled || CameraTracks[(int)CameraPart.Orbit].Active) return Error.Busy;
        float next = OrbitHeading + direction * _manualOrbitStep;
        int sector = (int)Math.Floor(Mathf.PosMod(next, Mathf.Tau) / (Math.PI / 4) + .000001) & 7;
        if ((CameraOrbitStopMask & (1 << sector)) != 0) return Error.Unavailable;
        return SetCameraScalar(CameraPart.Orbit, direction * _manualOrbitStep, _manualOrbitTicks, relative: true);
    }
    public CameraResponse EyeResponse { get; private set; }
    public CameraResponse TargetResponse { get; private set; }
    private Vector3 _cameraEyeGoal, _cameraTargetGoal;
    /// <summary>The pre-response destinations that tracks and following write; the rendered eye and target approach them.</summary>
    public Vector3 CameraEyeGoal => EyeResponse.Enabled ? _cameraEyeGoal : CameraEye;
    public Vector3 CameraTargetGoal => TargetResponse.Enabled ? _cameraTargetGoal : CameraTarget;
    public Error SetCameraResponse(int eyeRate, int targetRate, double quantum, int fractionBits = 16, bool invertY = false)
    {
        if (eyeRate == 0 || targetRate == 0 || eyeRate is < -32768 or > 65535 || targetRate is < -32768 or > 65535 || !double.IsFinite(quantum) || quantum <= 0 || fractionBits is < 0 or > 24) return Error.InvalidParameter;
        if (!EyeResponse.Enabled) { _cameraEyeGoal = CameraEye; _cameraTargetGoal = CameraTarget; }
        EyeResponse = new(eyeRate, quantum, fractionBits, invertY); TargetResponse = new(targetRate, quantum, fractionBits, invertY);
        return Error.Ok;
    }
    public Error SetCameraPoint(CameraPart component, bool end, Vector3 position)
    {
        if (component is not (CameraPart.Eye or CameraPart.Target) || !position.IsFinite()) return Error.InvalidParameter;
        ref var points = ref CameraPoints[(int)component];
        if (end) points.End = position; else points.Start = position;
        return Error.Ok;
    }
    public CameraCapture CaptureCamera(bool target, bool position)
    {
        if (target) CameraPoints[(int)CameraPart.Target].Start = CameraTarget;
        if (position) CameraPoints[(int)CameraPart.Eye].Start = CameraEye;
        return new(CameraEye, CameraTarget);
    }
    /// <summary>Place the drawn eye and target directly, for a caller that computes its whole camera itself: the response
    /// goals take the same points, so no response, follow or presentation step moves the view elsewhere.</summary>
    public Error SetCameraView(Vector3 eye, Vector3 target)
    {
        if (!eye.IsFinite() || !target.IsFinite()) return Error.InvalidParameter;
        CameraEye = eye; CameraTarget = target; _cameraEyeGoal = eye; _cameraTargetGoal = target; _cameraPoseDirty = true;
        return Error.Ok;
    }
    public void SetCameraScriptMode(bool enabled)
    {
        CameraScriptMode = enabled; if (!enabled) CameraFit = null;
    }
    public Error FollowCamera(string actor, float ticks = 0)
    {
        if (!float.IsFinite(ticks) || ticks < 0) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        CameraFit = null; CameraScriptMode = false; CameraFollowId = actor; CameraFollowTicks = ticks; return Error.Ok;
    }
    public Error SetCameraGeometry(float distance, float verticalFov, float azimuth, float pitchDegrees, float spriteNear = 0)
    {
        if (!float.IsFinite(distance) || !float.IsFinite(verticalFov) || !float.IsFinite(azimuth) || !float.IsFinite(pitchDegrees) || !float.IsFinite(spriteNear) || verticalFov is <= 0 or >= 180 || Camera == null) return Error.InvalidParameter;
        SpriteNearClip = Math.Max(0, spriteNear); CameraDistance = Math.Max(.01f, distance);
        Camera.Fov = verticalFov; OrbitHeading = azimuth; OrbitPitch = Mathf.DegToRad(pitchDegrees);
        CameraOffset = new Vector3(Mathf.Sin(OrbitHeading) * Mathf.Cos(OrbitPitch), Mathf.Sin(OrbitPitch), Mathf.Cos(OrbitHeading) * Mathf.Cos(OrbitPitch)) * CameraDistance * CameraScale;
        return Error.Ok;
    }
    public Error SetCameraLimits(Vector2 minimum, Vector2 maximum,WalkSurface? confinement=null,bool invertWalkable=false)
    {
        if (!minimum.IsFinite() || !maximum.IsFinite() || minimum.X > maximum.X || minimum.Y > maximum.Y) return Error.InvalidParameter;
        var low = new Vector3(minimum.X, 0, minimum.Y); var high = new Vector3(maximum.X, 0, maximum.Y);
        CameraLimits = new(low, high - low);CameraConfinement=confinement;CameraConfinementInverted=invertWalkable;return Error.Ok;
    }
    public Error SetCameraBoundsPadding(Vector2 padding)
    {
        if (!padding.IsFinite()) return Error.InvalidParameter;
        CameraBoundsPadding = padding; return Error.Ok;
    }
    public void SetCameraHeightCheck(bool enabled) => CameraHeightCheck = enabled;
    /// <summary>Blurs what lies beyond <paramref name="far"/> and nearer than <paramref name="near"/> (a distance of zero or
    /// less leaves that side sharp), reaching <paramref name="amount"/> over each transition. Both sides sharp, or no
    /// amount, removes the camera's depth of field.</summary>
    public Error SetDepthOfField(float far, float farTransition, float near, float nearTransition, float amount)
    {
        if (!float.IsFinite(far) || !float.IsFinite(farTransition) || !float.IsFinite(near) || !float.IsFinite(nearTransition) || !float.IsFinite(amount) || farTransition < 0 || nearTransition < 0 || amount < 0 || Camera == null) return Error.InvalidParameter;
        if (far <= 0 && near <= 0 || amount <= 0) { Camera.Attributes = null; return Error.Ok; }
        if (Camera.Attributes is not CameraAttributesPractical focus) Camera.Attributes = focus = new CameraAttributesPractical();
        focus.DofBlurFarEnabled = far > 0; focus.DofBlurFarDistance = Math.Max(far, .01f); focus.DofBlurFarTransition = farTransition;
        focus.DofBlurNearEnabled = near > 0; focus.DofBlurNearDistance = Math.Max(near, .01f); focus.DofBlurNearTransition = nearTransition;
        focus.DofBlurAmount = Math.Min(amount, 1);
        return Error.Ok;
    }
}
