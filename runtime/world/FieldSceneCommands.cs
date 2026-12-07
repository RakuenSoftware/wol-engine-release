using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

/// <summary>The field's native script commands (<see cref="FieldCommand"/>) and the walks, routes, shapes and waits they run.</summary>
public partial class FieldScene
{
    private sealed class ActorWalk
    {
        public Vector3 Destination;
        public float? Heading;
        public float FramesPerUnit, FramesPerTurn, TicksPerFrame;
        public int Phase;
    }

    private readonly Dictionary<string, ActorWalk> _walks = new();

    /// <summary>An actor's route: the points still ahead and its pace in units a tick.</summary>
    private sealed class ActorRoute { public readonly List<Vector3> Points = new(); public float Pace; }
    private readonly Dictionary<string, ActorRoute> _routes = new();

    /// <summary>An actor's body as the commands shape it: angles and scale, each easing to a target, and the sway.</summary>
    public sealed class ActorShape
    {
        public Vector3 Angles, Scale = Vector3.One;
        internal Vector3 AnglesFrom, AnglesTo, ScaleFrom, ScaleTo = Vector3.One;
        internal int AnglesTick, AnglesTicks, ScaleTick, ScaleTicks;
        public int SwayPeriod, SwayCount;
        internal bool SwayFalling;
        internal float SwayTicksPerStep = 1, SwayTicks;
        /// <summary>The body: the sway about up, then the angles (x first), then the scale.</summary>
        public Basis Body => new Basis(Vector3.Up, -SwayCount / 2 * Mathf.Tau / 4096) * Basis.FromEuler(Angles, EulerOrder.Xyz) * Basis.FromScale(Scale);
    }
    private readonly Dictionary<string, ActorShape> _shapes = new();

    /// <summary>The shape the commands have given an actor, if any.</summary>
    public bool TryGetActorShape(string actor, out ActorShape shape) => _shapes.TryGetValue(actor, out shape!);

    private ActorShape Shape(string actor) => _shapes.TryGetValue(actor, out var shape) ? shape : _shapes[actor] = new ActorShape();
    private readonly List<(PresentationReceipt Receipt, string Actor, ActorActivity Activity, Action<PresentationReceipt> Done)> _activityWaits = new();
    private readonly Dictionary<(string Actor, string Clip, int Loop, float Blend, float Start), RigAnimation> _commandClips = new();
    /// <summary>Whether each clip loops as it was made, read before anything plays it (playing sets its loop mode).</summary>
    private readonly Dictionary<Animation, bool> _authoredLoops = new();

    /// <summary>The script's own easing curves, which eases 4 to 7 name; 0 to 3 are the base shapes.</summary>
    public readonly CameraEase[] CameraCurves = new CameraEase[4];
    public CameraEase ScriptCurve(int ease) => ease >= 4 ? CameraCurves[(ease - 4) & 3] : new CameraEase((CameraEaseShape)(ease & 3));

    /// <summary>The commands still waited on, for diagnosis.</summary>
    public string CommandWaits => $"activity [{string.Join(", ", _activityWaits.ConvertAll(w => $"{w.Actor}:{w.Activity}={Activity(w.Actor)}"))}] camera [{string.Join(", ", _cameraStillWaits.ConvertAll(w => $"{w.Mask:x}/{CameraStill:x}"))}] fade {_fadeWaits.Count} pictures {_pictureWaits.Count}";

    /// <summary>What an actor is still doing.</summary>
    public ActorActivity Activity(string actor) =>
        (ActorJobs.ContainsKey(actor) ? ActorActivity.Travelling : 0) | (ActorHeadingJobs.ContainsKey(actor) ? ActorActivity.Turning : 0)
        | (IsRigAnimating(actor) ? ActorActivity.Animating : 0)
        | (_walks.TryGetValue(actor, out var walk) ? walk.Phase < 3 ? ActorActivity.Walking : ActorActivity.Arriving : 0)
        | (_routes.ContainsKey(actor) ? ActorActivity.Routing : 0)
        | (_shapes.TryGetValue(actor, out var shape) ? (shape.ScaleTick < shape.ScaleTicks ? ActorActivity.Scaling : 0) | (shape.AnglesTick < shape.AnglesTicks ? ActorActivity.Shaping : 0) : 0);

    private static int FrameTicks(float frames, float ticksPerFrame) => (int)Math.Round(Math.Ceiling(frames - 1e-4) * ticksPerFrame);

    /// <summary>
    /// Presents one of the field's native commands; <paramref name="done"/> completes an awaited one. Returns
    /// <see cref="Error.Unavailable"/> for a command the field does not present. The host supplies a resolved
    /// <paramref name="cameraAnchor"/> when a guide follows a bone.
    /// </summary>
    public Error Present(in PresentationReceipt receipt, FieldCommand command, Action<PresentationReceipt> done, Node3D? cameraAnchor = null)
    {
        float ticksPerFrame = (float)(PresentationHz / (command.FrameRate > 0 ? command.FrameRate : PresentationHz));
        int Ticks(float frames) => FrameTicks(frames, ticksPerFrame);
        static Vector3 Point(System.Numerics.Vector3 vector) => new(vector.X, vector.Y, vector.Z);
        Vector3 Destination(string actor, System.Numerics.Vector3 point, bool relative) => Point(point) + (relative && Actors.TryGetValue(actor, out var at) ? at.Position : Vector3.Zero);
        switch (command)
        {
            case ActorPlace place:
                return SetActorPosition(place.Actor, Point(place.Position));
            case ActorFace face:
                if (!Actors.ContainsKey(face.Actor)) return Error.DoesNotExist;
                ActorHeadingJobs.Remove(face.Actor);
                UpdateCharacterDirection(face.Actor, false, Mathf.Wrap(face.Heading, -Mathf.Pi, Mathf.Pi));
                return Error.Ok;
            case ActorTurn turn:
                // Over a set number of frames, or at a rate in frames a turn.
                if (turn.Frames is { } frames)
                {
                    if (!Actors.ContainsKey(turn.Actor)) return Error.DoesNotExist;
                    PrepareActorAim(turn.Actor);
                    return TurnActor(turn.Actor, turn.Heading, Ticks(frames), turn.Direction);
                }
                return Turn(turn.Actor, turn.Heading, turn.Direction, turn.FramesPerTurn, ticksPerFrame);
            case ActorGlide glide:
                if (!Actors.ContainsKey(glide.Actor)) return Error.DoesNotExist;
                _walks.Remove(glide.Actor);
                return Glide(glide.Actor, Destination(glide.Actor, glide.Destination, glide.Relative), glide.FramesPerUnit, ticksPerFrame);
            case ActorWalkTo walkTo:
            {
                string actor = walkTo.Actor;
                if (!Actors.TryGetValue(actor, out var node)) return Error.DoesNotExist;
                var walk = new ActorWalk
                {
                    Destination = Destination(actor, walkTo.Destination, walkTo.Relative), Heading = walkTo.Heading,
                    FramesPerUnit = walkTo.FramesPerUnit, FramesPerTurn = walkTo.FramesPerTurn, TicksPerFrame = ticksPerFrame,
                };
                var offset = walk.Destination - node.Position;
                if (walk.FramesPerUnit == 0 && walk.FramesPerTurn == 0)
                {
                    _walks.Remove(actor); StopActor(actor); ActorHeadingJobs.Remove(actor);
                    float facing = walk.Heading is { } final ? final : new Vector2(offset.X, offset.Z).LengthSquared() > 0 ? Mathf.Atan2(offset.X, offset.Z) : ActorHeadings.GetValueOrDefault(actor);
                    UpdateCharacterDirection(actor, false, Mathf.Wrap(facing, -Mathf.Pi, Mathf.Pi));
                    return SetActorPosition(actor, walk.Destination);
                }
                _walks[actor] = walk;
                walk.Phase = 1;
                return new Vector2(offset.X, offset.Z).LengthSquared() > 0 ? Turn(actor, Mathf.Atan2(offset.X, offset.Z), 0, walk.FramesPerTurn, walk.TicksPerFrame) : Error.Ok;
            }
            case ActorClip clip:
            {
                string actor = clip.Actor;
                if (!Rigs.ContainsKey(actor)) return Error.DoesNotExist;
                if (!Rigs[actor].Player.HasAnimation(clip.Clip)) return Error.DoesNotExist;
                // Without a loop given, the clip loops as it was made to.
                var animation = Rigs[actor].Player.GetAnimation(clip.Clip);
                if (!_authoredLoops.TryGetValue(animation, out bool authored)) _authoredLoops[animation] = authored = animation.LoopMode != Animation.LoopModeEnum.None;
                int loop = clip.Loop is { } given ? given ? 1 : 0 : authored ? 1 : 0;
                var key = (actor, clip.Clip, loop, clip.BlendSeconds, clip.StartSeconds);
                if (!_commandClips.TryGetValue(key, out var request))
                {
                    request = new RigAnimation { Clips = new[] { clip.Clip }, Loop = loop == 1, BlendTicks = (float)(clip.BlendSeconds * PresentationHz), StartSeconds = clip.StartSeconds };
                    var prepared = PrepareRigAnimation(actor, request); if (prepared != Error.Ok) return prepared;
                    _commandClips[key] = request;
                }
                return clip.Queue ? QueueRigAnimation(actor, request) : PlayRigAnimation(actor, request);
            }
            case ActorRouteTo routeTo:
            {
                if (!Actors.ContainsKey(routeTo.Actor)) return Error.DoesNotExist;
                var route = new ActorRoute { Pace = routeTo.Speed / ticksPerFrame };
                foreach (var point in routeTo.Points) route.Points.Add(Point(point));
                _walks.Remove(routeTo.Actor); StopActor(routeTo.Actor);
                if (route.Points.Count == 0) _routes.Remove(routeTo.Actor); else _routes[routeTo.Actor] = route;
                return Error.Ok;
            }
            case ActorReshape reshape:
            {
                if (!Actors.ContainsKey(reshape.Actor)) return Error.DoesNotExist;
                var shape = Shape(reshape.Actor);
                if (reshape.Angles is { } angles)
                {
                    shape.AnglesFrom = shape.Angles;
                    shape.AnglesTo = Point(angles) + (reshape.Relative ? shape.Angles : Vector3.Zero);
                    var change = (shape.AnglesTo - shape.AnglesFrom).Abs();
                    shape.AnglesTick = 0;
                    shape.AnglesTicks = reshape.FramesPerTurn <= 0 ? 0 : Ticks(Math.Max(change.X, Math.Max(change.Y, change.Z)) / Mathf.Tau * reshape.FramesPerTurn);
                    if (shape.AnglesTicks == 0) shape.Angles = shape.AnglesTo;
                }
                if (reshape.Scale is { } scale)
                {
                    shape.ScaleFrom = shape.Scale; shape.ScaleTo = Point(scale); shape.ScaleTick = 0;
                    shape.ScaleTicks = (int)Math.Round(reshape.Frames * ticksPerFrame);
                    if (shape.ScaleTicks == 0) shape.Scale = shape.ScaleTo;
                }
                return SetActorBody(reshape.Actor, shape.Body);
            }
            case ActorSway sway:
            {
                if (!Actors.ContainsKey(sway.Actor)) return Error.DoesNotExist;
                var shape = Shape(sway.Actor);
                shape.SwayPeriod = sway.Period; shape.SwayCount = 0; shape.SwayFalling = false; shape.SwayTicksPerStep = ticksPerFrame; shape.SwayTicks = 0;
                return SetActorBody(sway.Actor, shape.Body);
            }
            case ActorRimCommand rim:
                if (!Actors.ContainsKey(rim.Actor)) return Error.DoesNotExist;
                return SetActorRim(rim.Actor, Point(rim.Offset), rim.Push, rim.Tint is { } rimTint ? new Color(rimTint.X, rimTint.Y, rimTint.Z, rimTint.W) : null);
            case ActorWait wait:
                if (!Actors.ContainsKey(wait.Actor)) { done(receipt); return Error.Ok; }
                _activityWaits.Add((receipt, wait.Actor, wait.Activity, done));
                return Error.Ok;
            case CameraStage stage:
                return SetCameraPoint(stage.Part, true, Point(stage.Position));
            case CameraSnap snap:
                SetCameraScriptMode(true);
                return SnapCamera(snap.Part, CameraPoints[(int)snap.Part].End);
            case CameraGuide guide:
            {
                var path = guide.Path switch
                {
                    CameraPathKind.Orbit or CameraPathKind.Turn => new CameraPath(guide.Path, Heading: ScriptCurve(guide.HeadingEase), Distance: ScriptCurve(guide.DistanceEase), Height: ScriptCurve(guide.HeightEase),
                        Direction: guide.Direction, Turn: guide.Turn, DistanceScale: guide.DistanceScale, EndHeight: guide.EndHeight),
                    CameraPathKind.Actor => new CameraPath(CameraPathKind.Actor, Actor: guide.Actor, Anchor: cameraAnchor, Offset: Point(guide.Offset)),
                    _ => new CameraPath(guide.Path),
                };
                if (path.Kind == CameraPathKind.Actor && !Actors.ContainsKey(guide.Actor)) return Error.Ok;
                SetCameraScriptMode(true);
                return GuideCamera(guide.Part, CameraPoints[(int)guide.Part].End, Ticks(Math.Max(1, guide.Frames)), ScriptCurve(guide.Ease), path, followsStaged: true);
            }
            case CameraStillWait cameraWait:
                _cameraStillWaits.Add((receipt, cameraWait.Mask, done));
                return Error.Ok;
            case CameraRollTo roll:
            {
                float delta = Mathf.PosMod(roll.Angle - CameraRoll, Mathf.Tau);
                if (roll.Direction < 0 || roll.Direction == 0 && delta > Mathf.Pi) delta -= Mathf.Tau;
                return SetCameraScalar(CameraPart.Roll, CameraRoll + delta, Ticks(roll.Frames), ease: ScriptCurve(roll.Ease));
            }
            case CameraProjectionTo projection:
                return SetCameraScalar(CameraPart.Projection, projection.Value, Math.Max(1, Ticks(projection.Frames)), ease: ScriptCurve(projection.Ease));
            case CameraShake shake:
                return ShakeCameraWave(shake.Cycles, shake.Amplitude, Point(shake.EyeAxes),
                    Point(shake.TargetAxes), shake.Envelope, Ticks(shake.Frames));
            case CameraAnchorTo anchor:
                return SetCameraAnchor(Actors.ContainsKey(anchor.Actor) ? anchor.Actor : "");
            case CameraMomentumOf momentum:
                SetCameraMomentum(momentum.Eye, momentum.Target);
                return Error.Ok;
            case CameraStop:
                StopCameraPoints();
                return Error.Ok;
            case CameraCurveSet curve:
                CameraCurves[curve.Slot & 3] = new CameraEase(curve.Shape, curve.Power);
                return Error.Ok;
            case ScreenFade fade:
                SetScreenFade(fade.Mode, ScreenFadeLevel, (fade.Out ? 1 : -1) * fade.Rate / ticksPerFrame);
                if (command.Awaited && fade.Out) _fadeWaits.Add((receipt, done));
                return Error.Ok;
            case ScreenBlank blank:
                SetScreenBlank(blank.Blank);
                return Error.Ok;
            case ScreenFadeWait:
                _fadeWaits.Add((receipt, done));
                return Error.Ok;
            case ScreenEchoCommand echoed:
            {
                var echo = Echo();
                var ease = ScriptCurve(echoed.Ease);
                int ticks = Ticks(echoed.Frames);
                Vector2? scale = echoed.Scale is { } size ? new Vector2(size.X, size.Y) : null;
                Vector3? tint = echoed.Tint is { } rgb ? Point(rgb) : null;
                Vector2? offset = echoed.Offset is { } shift ? new Vector2(shift.X, shift.Y) : null;
                if (echoed.Reset) echo.Clear();
                if (echoed.Preset) { echo.Enable(true, trail: false); echo.Ease(null, tint, offset, ease, 0); }
                if (echoed.Enabled is { } enabled) echo.Enable(enabled, stopTicks: Ticks(echoed.StopFrames));
                if (echoed.Blend is { } blend) echo.Blend(blend);
                if (!echoed.Preset) echo.Ease(scale, tint, offset, ease, ticks);
                if (echoed.Trail is { } trail) echo.Source(trail);
                if (echoed.Depth is { } depth) echo.Depth(depth);
                if (echoed.Turn is { } turn) echo.Turn(turn, ease, ticks);
                return Error.Ok;
            }
            case ScreenWarp warp:
            {
                // A warp asked for while one is still easing is passed over.
                var filter = Filter();
                if (filter.Warping && warp.UnlessBusy) return Error.Ok;
                filter.Warp(warp.Scale, warp.Falloff, ScriptCurve(warp.Ease), Ticks(warp.Frames));
                return Error.Ok;
            }
            case ScreenScanlines lines:
                Filter().Scanlines(lines.Amount, Ticks(lines.PeriodFrames));
                return Error.Ok;
            case ScreenGlowTo glow:
                Glow().Depth = glow.Depth;
                return Error.Ok;
            case ScreenFiltersOff:
                _filter?.Clear();
                if (_glow != null) _glow.Depth = 0;
                return Error.Ok;
            case PictureSet picture:
                return SetScreenPicture(Math.Min(picture.Layer, 2), picture.Blend, new Vector2(picture.Position.X, picture.Position.Y), picture.Scale, picture.Brightness, picture.Behind, picture.Rows);
            case PictureEase eased:
                return EaseScreenPicture(Math.Min(eased.Layer, 2), new Vector2(eased.Position.X, eased.Position.Y), eased.Scale, eased.Brightness, ScriptCurve(eased.Ease), Ticks(eased.Frames));
            case PictureWait:
                _pictureWaits.Add((receipt, done));
                return Error.Ok;
            case PictureClear:
                ClearScreenPictures();
                return Error.Ok;
        }
        return Error.Unavailable;
    }

    private readonly List<(PresentationReceipt Receipt, int Mask, Action<PresentationReceipt> Done)> _cameraStillWaits = new();

    private readonly List<(PresentationReceipt Receipt, Action<PresentationReceipt> Done)> _fadeWaits = new(), _pictureWaits = new();

    /// <summary>The camera's still parts: 1 target, 2 eye, 4 roll, 8 projection, 0x80 shake (0x70 always).</summary>
    public int CameraStill =>
        (CameraTracks[(int)CameraPart.Target].Active ? 0 : 1) | (CameraTracks[(int)CameraPart.Eye].Active ? 0 : 2)
        | (CameraTracks[(int)CameraPart.Roll].Active ? 0 : 4) | (CameraTracks[(int)CameraPart.Projection].Active ? 0 : 8) | 0x70 | (CameraWaving ? 0 : 0x80);

    /// <summary>Drops a command's wait (its flow let go of it).</summary>
    public void CancelCommand(in PresentationReceipt receipt)
    {
        for (int index = _cameraStillWaits.Count - 1; index >= 0; index--) if (_cameraStillWaits[index].Receipt.Equals(receipt)) _cameraStillWaits.RemoveAt(index);
        var dropped = receipt;
        _fadeWaits.RemoveAll(wait => wait.Receipt.Equals(dropped)); _pictureWaits.RemoveAll(wait => wait.Receipt.Equals(dropped));
        for (int index = _activityWaits.Count - 1; index >= 0; index--) if (_activityWaits[index].Receipt.Equals(receipt)) _activityWaits.RemoveAt(index);
    }

    private Error Turn(string actor, float heading, int direction, float framesPerTurn, float ticksPerFrame)
    {
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        PrepareActorAim(actor);
        float start = ActorHeadings.GetValueOrDefault(actor), delta = Mathf.PosMod(heading - start, Mathf.Tau);
        if (direction < 0 || direction == 0 && delta > Mathf.Pi) delta -= Mathf.Tau;
        return TurnActor(actor, heading, FrameTicks(Math.Abs(delta) / Mathf.Tau * framesPerTurn, ticksPerFrame), Math.Sign(delta));
    }

    private Error Glide(string actor, Vector3 destination, float framesPerUnit, float ticksPerFrame)
    {
        if (!Actors.TryGetValue(actor, out var node)) return Error.DoesNotExist;
        int ticks = FrameTicks(node.Position.DistanceTo(destination) * framesPerUnit, ticksPerFrame);
        if (ticks <= 0) return SetActorPosition(actor, destination);
        PrepareActorTravel(actor);
        return TravelActor(actor, new ActorTravelOptions(destination, Ticks: ticks, KeepFacing: true));
    }

    /// <summary>Steps the walks' phases and completes the waits whose actors are done, once a presentation tick.</summary>
    private void AdvanceCommands()
    {
        foreach (var (actor, walk) in _walks)
        {
            if (!Actors.ContainsKey(actor)) { _walks.Remove(actor); continue; }
            if (walk.Phase == 1 && !ActorHeadingJobs.ContainsKey(actor)) { walk.Phase = 2; Glide(actor, walk.Destination, walk.FramesPerUnit, walk.TicksPerFrame); }
            if (walk.Phase == 2 && !ActorJobs.ContainsKey(actor)) { walk.Phase = 3; if (walk.Heading is { } final) Turn(actor, final, 0, walk.FramesPerTurn, walk.TicksPerFrame); }
            if (walk.Phase == 3 && !ActorHeadingJobs.ContainsKey(actor)) _walks.Remove(actor);
        }
        foreach (var (actor, route) in _routes)
        {
            if (!Actors.TryGetValue(actor, out var node)) { _routes.Remove(actor); continue; }
            var offset = route.Points[0] - node.Position;
            float distance = new Vector2(offset.X, offset.Z).Length();
            if (distance > route.Pace / 18) UpdateCharacterDirection(actor, false, Mathf.Atan2(offset.X, offset.Z));
            if (distance <= route.Pace) { node.Position = route.Points[0]; route.Points.RemoveAt(0); if (route.Points.Count == 0) _routes.Remove(actor); }
            else node.Position += offset / distance * route.Pace;
            _presentationDirty = true;
        }
        foreach (var (actor, shape) in _shapes)
        {
            if (!Actors.ContainsKey(actor)) { _shapes.Remove(actor); continue; }
            bool changed = false;
            if (shape.AnglesTick < shape.AnglesTicks) { shape.Angles = shape.AnglesFrom.Lerp(shape.AnglesTo, ++shape.AnglesTick / (float)shape.AnglesTicks); changed = true; }
            if (shape.ScaleTick < shape.ScaleTicks) { shape.Scale = shape.ScaleFrom.Lerp(shape.ScaleTo, ++shape.ScaleTick / (float)shape.ScaleTicks); changed = true; }
            if (shape.SwayPeriod != 0 && (shape.SwayTicks += 1) >= shape.SwayTicksPerStep)
            {
                shape.SwayTicks -= shape.SwayTicksPerStep; changed = true;
                if (!shape.SwayFalling) { if (++shape.SwayCount >= shape.SwayPeriod) { shape.SwayCount = shape.SwayPeriod; shape.SwayFalling = true; } }
                else if (--shape.SwayCount <= 0) { shape.SwayCount = 0; shape.SwayFalling = false; }
            }
            else if (shape.SwayPeriod == 0 && shape.SwayCount != 0) { shape.SwayCount = 0; changed = true; }
            if (changed) SetActorBody(actor, shape.Body);
        }
        for (int index = 0; index < _fadeWaits.Count; index++)
        {
            var wait = _fadeWaits[index];
            if (ScreenFading) continue;
            _fadeWaits.RemoveAt(index--); wait.Done(wait.Receipt);
        }
        for (int index = 0; index < _pictureWaits.Count; index++)
        {
            var wait = _pictureWaits[index];
            if (!ScreenPicturesIdle) continue;
            _pictureWaits.RemoveAt(index--); wait.Done(wait.Receipt);
        }
        for (int index = 0; index < _cameraStillWaits.Count; index++)
        {
            var wait = _cameraStillWaits[index];
            if ((CameraStill & wait.Mask) != wait.Mask) continue;
            _cameraStillWaits.RemoveAt(index--);
            wait.Done(wait.Receipt);
        }
        for (int index = 0; index < _activityWaits.Count; index++)
        {
            var wait = _activityWaits[index];
            if (Actors.ContainsKey(wait.Actor) && (Activity(wait.Actor) & wait.Activity) != 0) continue;
            _activityWaits.RemoveAt(index--);
            wait.Done(wait.Receipt);
        }
    }
}
