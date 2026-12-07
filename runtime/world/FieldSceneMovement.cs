using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public partial class FieldScene
{
    public Error SetSurfaceMaterial(int index,int? blockedClasses=null,int? jumpBlockedClasses=null,bool? walkable=null,bool? jumpUpHill=null)
    {
        if(index<0 || blockedClasses is <0 || jumpBlockedClasses is <0)return Error.InvalidParameter;
        foreach(var layer in WalkmeshLayers)
            for(int triangle=0;triangle<layer.Triangles.Length;triangle++)
            {
                ref var face=ref layer.Triangles[triangle];
                if(face.MaterialIndex!=index)continue;
                face=face with {BlockedClasses=blockedClasses??face.BlockedClasses,JumpBlockedClasses=jumpBlockedClasses??face.JumpBlockedClasses,Walkable=walkable??face.Walkable,JumpUpHill=jumpUpHill??face.JumpUpHill};
            }
        return Error.Ok;
    }
    private static readonly StringName FieldLeftAction = "ui_left", FieldRightAction = "ui_right", FieldUpAction = "ui_up", FieldDownAction = "ui_down", FieldJumpAction = "field_jump";
    public SurfaceHit SurfacePosition(Vector3 point, int startTriangle = -1, WalkSurface? layer = null, SurfaceConstraints? movement = null)
        => (layer ?? WalkLayer)?.Project(point, startTriangle, movement) ?? SurfaceHit.Missing;

    public override void _PhysicsProcess(double delta)
    {
        _presentation?.RestorePresentationPoses();
        if (PlayerId == "") return;
        if (!EventControlledInput && ControlEnabled && (!DialoguesHoldPlayer || Dialogues.Count == 0))
        {
            var axis = Input.GetVector(FieldLeftAction, FieldRightAction, FieldUpAction, FieldDownAction);
            MoveActor(new(axis.X,0,axis.Y),delta,jump:InputMap.HasAction(FieldJumpAction) && Input.IsActionJustPressed(FieldJumpAction),cameraRelative:true);
        }
        if (!EventControlledInput && !CameraScriptMode && !EyeResponse.Enabled) UpdateFollowCamera((float)(delta * PresentationHz));
        if (_presentation != null && delta > 0)
        {
            ulong frame = Godot.Engine.GetPhysicsFrames();
            if (!EventControlledInput && ControlEnabled)
            {
                if (CharacterSprites.TryGetValue(PlayerId, out var sprite)) _presentation.CapturePresentationPose(sprite, delta, frame, "physics", _presentationSnaps.Contains(PlayerId));
                if (Rigs.TryGetValue(PlayerId, out var rig)) _presentation.CapturePresentationPose(rig, delta, frame, "physics", _presentationSnaps.Contains(PlayerId));
                foreach (var pair in _modelViews) if (pair.Actor == PlayerId) _presentation.CapturePresentationPose(pair.View, delta, frame, "physics", _presentationSnaps.Contains(PlayerId));
            }
            if (!EventControlledInput) _presentationSnaps.Remove(PlayerId);
            if (!EventControlledInput && !CameraScriptMode && !EyeResponse.Enabled) { _presentation.CapturePresentationPose(Camera, delta, frame, "physics", CameraCutPending); CameraCutPending = false; }
        }
    }

    public Error SetActorControlInput(string actor,Vector2 axis,bool jump=false,float speedScale=1,string? locomotion=null)
    {
        if (!Actors.ContainsKey(actor) || actor!=PlayerId) return Error.DoesNotExist;
        if (!axis.IsFinite() || !float.IsFinite(speedScale) || speedScale<=0) return Error.InvalidParameter;
        _controlAxis=axis.LimitLength(1); _controlJump|=jump; _controlSpeed=speedScale; _controlAnimation=locomotion; _controlPending=true;
        return Error.Ok;
    }

    private void UpdateFollowCamera(float step)
    {
        var target = Actors.GetValueOrDefault(CameraFollowId, Actors[PlayerId]);
        float smoothing = CameraFollowTicks > 0 ? Math.Min(1, step / CameraFollowTicks) : 1;
        var eye = EyeResponse.Enabled ? _cameraEyeGoal : CameraEye; var at = TargetResponse.Enabled ? _cameraTargetGoal : CameraTarget;
        // A focus height lifts the watched point and the eye together, so the camera keeps its pitch about the point;
        // without one the eye stands off the feet and the camera watches half a unit above them.
        var focus = target.GlobalPosition + new Vector3(0, CameraFocusHeight ?? 0, 0);
        eye = eye.Lerp(focus + CameraOffset, smoothing); at = at.Lerp(CameraFocusHeight != null ? focus : target.GlobalPosition + new Vector3(0, .5f, 0), smoothing);
        if (CameraLimits is { } limits)
        {
            var unclamped = at; var min = limits.Position; var max = limits.End;
            var seed=new Vector3(Math.Clamp(at.X,min.X,max.X),at.Y,Math.Clamp(at.Z,min.Z,max.Z));
            if(CameraConfinement is { } surface)
            {
                var confined=surface.Constrain(seed,at,CameraConfinementInverted);
                if(confined.Ok)
                {
                    bool stopped=!Mathf.IsEqualApprox(confined.Position.X,at.X) || !Mathf.IsEqualApprox(confined.Position.Z,at.Z);
                    at=confined.Position;
                    if(CameraFollowHeightHold && stopped)
                    {
                        if(!_cameraHeightHeld)
                        {
                            _cameraHeightHeld=true;_cameraHeldHeight=target.GlobalPosition.Y;
                            if(target==Actors[PlayerId] && PlayerJump.Active){var floor=SurfacePosition(target.Position,PlayerTriangle);if(floor.Ok)_cameraHeldHeight=floor.Position.Y;}
                        }
                        at.Y=_cameraHeldHeight+(CameraFocusHeight??0);
                    }
                    else _cameraHeightHeld=false;
                }
            }
            else at=seed;
            eye += at - unclamped;
        }
        if (CameraHeightCheck && WalkmeshLayers.Length > 0)
        {
            var surface = SurfacePosition(eye, -1, WalkmeshLayers[^1]);
            if (surface.Ok) eye.Y = Math.Max(eye.Y, surface.Position.Y);
        }
        _cameraEyeGoal = eye; _cameraTargetGoal = at;
        EyeResponse.Advance(ref CameraEye, eye); TargetResponse.Advance(ref CameraTarget, at);
        CameraFollowTicks = Math.Max(0, CameraFollowTicks - step); Camera.Position = CameraEye + CameraShakeOffset;
        if (CameraEye.DistanceSquaredTo(CameraTarget) > .00001f) Camera.LookAt(CameraTarget + CameraShakeTargetOffset);
        Camera.Basis *= new Basis(CameraViewRotation * new Quaternion(Vector3.Back, CameraNudgeRoll));
        if (MirrorView && CameraEye.DistanceSquaredTo(CameraTarget) > .00001f)
        {
            var direction = CameraTarget + CameraShakeTargetOffset - Camera.Position;
            Camera.Basis = Basis.LookingAt(direction, Math.Abs(direction.Normalized().Dot(Vector3.Up)) > .99999f ? Vector3.Forward : Vector3.Up) * new Basis(CameraViewRotation * new Quaternion(Vector3.Back, CameraNudgeRoll)) * ViewMirror;
        }
    }

    /// <summary>When set, a body with box bounds is reachable for the action button from anywhere inside its box widened
    /// by this margin on each side (instead of the radial reach). Null keeps the radial reach for every body.</summary>
    public float? InteractionBoxMargin;
    public void RequestInteraction()
    {
        if (!ControlEnabled || PlayerId == "") return;
        string selected = ""; float distance = float.PositiveInfinity;
        foreach (var target in InteractionTargets)
        {
            string id = target.Key; var settings = target.Value;
            if (id == PlayerId || !settings.Interact || !Actors.TryGetValue(id, out var actor) || settings.Eligible==null && !actor.Visible || !ActorInteractions.GetValueOrDefault(id, true) || !settings.Enabled) continue;
            var offset = actor.Position + ActorInteractionOffsets.GetValueOrDefault(id) - Actors[PlayerId].Position; float separation = new Vector2(offset.X, offset.Z).Length();
            var bounds = ActorBounds.GetValueOrDefault(id);
            // A box-bounded body is talked to from inside its box widened by InteractionBoxMargin on each side.
            bool reached = bounds?.Shape == ActorBoundsShape.Box && InteractionBoxMargin is { } margin ? Math.Abs(offset.X) <= bounds.Width + margin && Math.Abs(offset.Z) <= bounds.Depth + margin : separation <= (bounds?.Radius ?? .35f) + .85f;
            if (Math.Abs(offset.Y) > 1.5f || !reached) continue;
            float? tolerance=settings.FacingTolerance!=null?settings.FacingTolerance():ActorInteractionAngles.TryGetValue(id,out float authored)?authored:null;
            if (tolerance.HasValue && separation > .0001f && Math.Abs(Mathf.AngleDifference(ActorHeadings.GetValueOrDefault(PlayerId), Mathf.Atan2(offset.X, offset.Z))) > tolerance.Value) continue;
            if (separation < distance) { selected = id; distance = separation; }
        }
        if (selected != "") InteractionRequested?.Invoke(selected, false);
    }

    /// <summary>Current downhill speed of the controlled body on a sliding surface, in units per second.</summary>
    public float PlayerSlideSpeed;
    /// <summary>Scene-wide multiplier and heading offset (radians) applied to every pushing surface.</summary>
    public float SurfacePushScale = 1, SurfacePushHeading;
    /// <summary>While set, a follow target stopped by the camera confinement keeps the ground height the followed
    /// body had when it was stopped, until the target is free again. Otherwise the height follows the body.</summary>
    public bool CameraFollowHeightHold;
    /// <summary>The height above the followed body's feet that a following camera watches, with its eye lifted by the
    /// same amount. Null keeps the eye off the feet and the watched point half a unit above them.</summary>
    public float? CameraFocusHeight { get; set; }
    private bool _cameraHeightHeld;
    private float _cameraHeldHeight;
    /// <summary>Collision surfaces that turn the body standing on them about their origin as they rotate.</summary>
    public readonly HashSet<string> ActorCarrySurfaces = new();
    /// <summary>The collision-surface actor carrying the controlled body, or empty while it stands on the walk surface.</summary>
    public string PlayerSupport { get; private set; } = "";
    /// <summary>How far below a collision surface's top the controlled body may be and still step onto it.</summary>
    public float SurfaceStepHeight = .25f;
    /// <summary>How far a collision surface must rise above the walk surface before it carries the body standing on it.</summary>
    public float SurfaceSupportClearance = .15625f;
    private Vector3 _supportPosition; private float _supportYaw, _supportRadius;

    private readonly HashSet<string> _pushedBodies = new();
    private WalkSurface[]? _pushLayers;
    private bool _pushPresent;
    /// <summary>Carry every body that stands on (or jumps over) a pushing triangle and was not moved by its own
    /// movement step this tick. Travelling bodies and trail followers keep their authored motion.</summary>
    private void PushBodies()
    {
        if (!ReferenceEquals(_pushLayers, WalkmeshLayers))
        {
            _pushLayers = WalkmeshLayers; _pushPresent = false;
            foreach (var surface in WalkmeshLayers) foreach (var face in surface.Triangles) if (face.Push.Speed != 0) { _pushPresent = true; break; }
        }
        if (!_pushPresent || SurfacePushScale == 0) { _pushedBodies.Clear(); return; }
        float step = (float)(1 / PresentationHz);
        foreach (var pair in ActorPhysics)
        {
            string id = pair.Key; var body = pair.Value; bool player = id == PlayerId;
            if (_pushedBodies.Contains(id) || !body.Walkmesh || !body.SurfacePushed || !player && body.FollowPlayer || ActorJobs.ContainsKey(id) || !Actors.TryGetValue(id, out var actor)) continue;
            int layerId = ActorWalkmeshes.GetValueOrDefault(id); if ((uint)layerId >= WalkmeshLayers.Length) continue;
            var layer = player ? WalkLayer ?? WalkmeshLayers[layerId] : WalkmeshLayers[layerId];
            ActorSteering.TryGetValue(id, out var steering); int start = player ? PlayerTriangle : steering?.Triangle ?? -1;
            var standing = layer.Project(actor.Position, start); if (!standing.Ok) continue;
            var push = layer.Triangles[standing.Triangle].Push; bool airborne = body.Jump.Active;
            if (push.Speed == 0 || !(airborne ? push.Airborne : push.Grounded && !(player && PlayerSupport != ""))) continue;
            float heading = push.Heading + SurfacePushHeading;
            var target = actor.Position + new Vector3(Mathf.Sin(heading), 0, Mathf.Cos(heading)) * (push.Speed * SurfacePushScale * step);
            var moved = layer.Project(target, standing.Triangle, new SurfaceConstraints(Class: body.MovementClass ?? (player ? MovementClasses.Player : MovementClasses.Actor)));
            if (!moved.Ok) continue;
            _presentation?.RestorePresentationPoses();
            actor.Position = airborne ? new(moved.Position.X, actor.Position.Y, moved.Position.Z) : moved.Position;
            if (player) PlayerTriangle = moved.Triangle; else if (steering != null) steering.Triangle = moved.Triangle;
        }
        _pushedBodies.Clear();
    }

    public void MoveActor(Vector3 direction, double delta, string id = "", bool jump = false,bool cameraRelative=false,float speedScale=1,string? locomotion=null)
    {
        _presentation?.RestorePresentationPoses();
        if (!direction.IsFinite() || !double.IsFinite(delta) || !float.IsFinite(speedScale) || speedScale<=0) return;
        if (id == "") id = PlayerId;
        if (cameraRelative) { direction=Camera.Basis.X*direction.X+Camera.Basis.Z*direction.Z; direction.Y=0; direction=direction.Normalized(); }
        // Input owners enforce ControlEnabled. Scripted movement uses this same body while player input is locked.
        if (!Actors.TryGetValue(id, out var actor) || delta <= 0) return;
        var layer = id == PlayerId ? WalkLayer : WalkmeshLayers.Length > 0 ? WalkmeshLayers[ActorWalkmeshes.GetValueOrDefault(id)] : null;
        int triangleId = id == PlayerId ? PlayerTriangle : (ActorSteering.GetValueOrDefault(id)?.Triangle ?? -1);
        ActorPhysics.TryGetValue(id, out var physics);
        int layerId = ActorWalkmeshes.GetValueOrDefault(id); var layerControls = ActorCollisionLayers.GetValueOrDefault(id);
        var constraints = new SurfaceConstraints(IgnoreMaterial: layerControls?.Unrestricted(layerId) == true);
        int movementClass = (physics?.MovementClass ?? (id == PlayerId ? MovementClasses.Player : MovementClasses.Actor));
        bool useSurface = (physics?.Walkmesh ?? true) && layer != null;
        var grounded = useSurface ? SurfacePosition(actor.Position, triangleId, layer, layerControls?.Unrestricted(layerId) == true ? constraints : null) : new SurfaceHit(true, actor.Position, -1);
        if (!grounded.Ok) return;
        var triangles = useSurface ? layer!.Triangles : System.Array.Empty<WalkTriangle>();
        if (id == PlayerId && useSurface && jump && !PlayerJump.Active)
        {
            var settings = CharacterDefinitions.GetValueOrDefault(id)?.Jump;
            if (settings != null && (triangles[grounded.Triangle].JumpBlockedClasses & (movementClass >> 1)) == 0)
            {
                PlayerJump = new() {
                    Active = true, Origin = actor.Position.Y, Animation = settings.Animation,
                    Hz = settings.Hz ?? PresentationHz, TakeoffTicks = settings.TakeoffTicks,
                    VelocityPerTick = settings.VelocityPerTick, GravityPerTick = settings.GravityPerTick
                };
                ActorForcedAnimations[id] = settings.Animation; AnimationStates.Remove(id);
            }
        }
        bool airborne = id == PlayerId && PlayerJump.Active; float startHeight = actor.Position.Y;
        if (airborne)
        {
            float height = PlayerJump.Advance(delta, PresentationHz);
            actor.Position = new(actor.Position.X, height, actor.Position.Z);
        }
        direction.Y = 0; direction = direction.LimitLength(1);
        // A sliding surface carries a grounded body downhill. Its speed starts from the landing fall speed,
        // grows by half the body's own gravity and stops at the surface's terminal speed.
        var slide = Vector3.Zero;
        if (id == PlayerId && !airborne)
        {
            float terminal = useSurface ? triangles[grounded.Triangle].SlideSpeed : 0; var gravity = CharacterDefinitions.GetValueOrDefault(id)?.Jump;
            if (terminal > 0 && gravity != null)
            {
                var face = triangles[grounded.Triangle]; var a = layer!.Vertices[face.Vertices[0]]; var normal = (layer.Vertices[face.Vertices[1]] - a).Cross(layer.Vertices[face.Vertices[2]] - a);
                if (normal.Y < 0) normal = -normal;
                var downhill = new Vector3(normal.X, 0, normal.Z);
                if (downhill.LengthSquared() > 1e-12f) slide = downhill.Normalized() * (PlayerSlideSpeed * (float)delta);
                double rate = gravity.Hz ?? PresentationHz;
                PlayerSlideSpeed = Math.Min(terminal, PlayerSlideSpeed + (float)(gravity.GravityPerTick * rate * rate / 2 * delta));
            }
            else PlayerSlideSpeed = 0;
        }
        // A body standing on a collision surface moves with it. A carrying surface also turns the body about its
        // origin by its own change of heading, at the distance the body last walked to.
        // A pushing surface (conveyor, current) carries the body along its heading, turned and scaled by the scene.
        // A body standing on another actor's collision surface is not on the walk surface and is not pushed by it.
        _pushedBodies.Add(id);
        if (useSurface && (physics?.SurfacePushed ?? true) && triangles[grounded.Triangle].Push is { Speed: not 0 } push && (airborne ? push.Airborne : push.Grounded && !(id == PlayerId && PlayerSupport != "")))
        {
            float heading = push.Heading + SurfacePushHeading;
            slide += new Vector3(Mathf.Sin(heading), 0, Mathf.Cos(heading)) * (push.Speed * SurfacePushScale * (float)delta);
        }
        var carry = Vector3.Zero;
        if (id == PlayerId && PlayerSupport != "")
        {
            bool supported = false;
            if (!airborne && ActorCollisionSurfaces.Contains(PlayerSupport) && Actors.TryGetValue(PlayerSupport, out var supporter) && ActorPhysics.GetValueOrDefault(PlayerSupport)?.SurfaceEnabled != false) ActorSurfaceHeight(PlayerSupport, actor.GlobalPosition, true, out supported, out _);
            else supporter = null;
            if (!supported) PlayerSupport = "";
            else
            {
                var origin = supporter!.Position; carry = origin - _supportPosition;
                if (ActorCarrySurfaces.Contains(PlayerSupport))
                {
                    var offset = actor.Position - _supportPosition; offset.Y = 0; float heading = supporter.Rotation.Y;
                    if (slide == Vector3.Zero) _supportRadius = offset.Length();
                    if (offset.LengthSquared() > 1e-12f) carry = origin + offset.Normalized().Rotated(Vector3.Up, Mathf.AngleDifference(_supportYaw, heading)) * _supportRadius - actor.Position;
                    _supportYaw = heading;
                }
                carry.Y = 0; _supportPosition = origin;
            }
        }
        var displacement = slide + carry + direction * (id == PlayerId ? MovementSpeed : ActorSpeeds.GetValueOrDefault(id, DefaultActorSpeed) * ActorTimeScales.GetValueOrDefault(id, 1)) * (float)delta*speedScale;
        Span<Vector3> candidates = stackalloc Vector3[6]; int candidateCount = 0; candidates[candidateCount++] = actor.Position + displacement;
        var triangle = useSurface ? triangles[grounded.Triangle] : default;
        constraints = constraints with { AllowUphill = useSurface && triangle.JumpUpHill };
        var vertices = useSurface ? layer!.Vertices : System.Array.Empty<Vector3>();
        for (int edge = 0; edge < (useSurface ? 3 : 0); edge++)
        {
            int neighbour = triangle.Neighbours[edge];
            if (neighbour >= 0 && layer!.Passable(neighbour)) continue;
            var indices = triangle.Vertices; var a = vertices[indices[edge]]; var b = vertices[indices[(edge + 1) % 3]];
            var tangent = new Vector3(b.X - a.X, 0, b.Z - a.Z).Normalized(); candidates[candidateCount++] = actor.Position + tangent * displacement.Dot(tangent);
        }
        candidates[candidateCount++] = actor.Position + new Vector3(displacement.X, 0, 0); candidates[candidateCount++] = actor.Position + new Vector3(0, 0, displacement.Z);
        var ownVolume = ActorBounds.GetValueOrDefault(id); float ownRadius = ownVolume?.Radius ?? .25f, ownHeight = ownVolume?.Height ?? 1.5f;
        bool checkCollisions = physics?.Collision ?? true;
        float airborneY = actor.Position.Y; var movementOrigin = actor.Position;
        var best = SurfaceHit.Missing; int bestLayer = layerId; float progress = 0; string bestStand = ""; float bestTop = 0;
        foreach (var candidate in candidates[..candidateCount])
        {
            if (ActorZones.TryGetValue(id, out var zone))
            {
                if (!zone.Contains(new(candidate.X, candidate.Z))) continue;
            }
            constraints = constraints with { Class = movementClass, IgnoreMaterial = layerControls?.Unrestricted(layerId) == true };
            var moved = useSurface ? layerControls?.Disabled(layerId) == true ? SurfaceHit.Missing : SurfacePosition(candidate, grounded.Triangle, layer, constraints) : new SurfaceHit(true, candidate, -1);
            int selectedLayer = layerId;
            if (useSurface && (airborne || !moved.Ok))
            {
                float support = moved.Ok ? moved.Position.Y : float.NegativeInfinity;
                foreach (int otherLayer in MovementLayers)
                {
                    if (otherLayer == layerId || layerControls?.Disabled(otherLayer) == true) continue;
                    constraints = constraints with { IgnoreMaterial = layerControls?.Unrestricted(otherLayer) == true };
                    var alternative = SurfacePosition(candidate, -1, WalkmeshLayers[otherLayer], constraints);
                    if (!alternative.Ok) continue; float height = alternative.Position.Y;
                    if (height > actor.Position.Y + .00001f || height < support - .00001f || Math.Abs(height - support) <= .00001f && otherLayer >= selectedLayer) continue;
                    moved = alternative; selectedLayer = otherLayer; support = height;
                }
            }
            if (!moved.Ok) continue;
            var position = moved.Position; bool blocked = false; string stand = ""; float top = float.NegativeInfinity;
            // The controlled body stands on a collision surface it is above or within a step below, passes under one
            // that clears its head and is stopped by any other. The surface it already stands on keeps it.
            if (id == PlayerId && ActorCollisionSurfaces.Count > 0)
            {
                var probe = actor.GlobalPosition + position - actor.Position; float feet = actor.Position.Y;
                foreach (string surface in ActorCollisionSurfaces)
                {
                    // A surface is its model, not its body: only an inactive actor has none.
                    if (surface == id || !Actors.ContainsKey(surface) || ActorPhysics.GetValueOrDefault(surface)?.SurfaceEnabled == false) continue;
                    if (ActorSurfaceHeight(surface, probe, true, out bool under, out float level) != Error.Ok || !under) continue;
                    bool stands = surface == PlayerSupport && !airborne || (feet > level ? !airborne && level > position.Y : Math.Max(feet, startHeight) > level - SurfaceStepHeight);
                    if (stands) { if (level > top) { top = level; stand = surface; } }
                    else if (feet <= level && level - (ActorBounds.GetValueOrDefault(surface)?.Height ?? 1.5f) <= feet + ownHeight) { blocked = true; break; }
                }
            }
            if (checkCollisions && !blocked) foreach (var collider in ActorBounds)
            {
                string other = collider.Key;
                if (other == id || id == PlayerId && ActorCollisionSurfaces.Contains(other) || !Actors.TryGetValue(other, out var otherActor) || !(ActorPhysics.GetValueOrDefault(other)?.Collision ?? (otherActor.Visible && CharacterDefinitions.ContainsKey(other)))) continue;
                var volume = collider.Value; var offset = otherActor.Position - new Vector3(position.X, airborne ? airborneY : stand != "" ? top : position.Y, position.Z);
                bool overlaps = volume.Shape == ActorBoundsShape.Box ? Math.Abs(offset.X) < volume.Width && Math.Abs(offset.Z) < volume.Depth : new Vector2(offset.X, offset.Z).Length() < (volume.Radius ?? .25f) + ownRadius;
                if (overlaps && offset.Y < ownHeight && offset.Y > -volume.Height) { blocked = true; break; }
            }
            if (!blocked && candidate == candidates[0]) { best = moved; bestLayer = selectedLayer; bestStand = stand; bestTop = top; break; }
            float distance = new Vector2(position.X - movementOrigin.X, position.Z - movementOrigin.Z).Dot(new(direction.X, direction.Z));
            if (!blocked && distance > progress) { best = moved; bestLayer = selectedLayer; bestStand = stand; bestTop = top; progress = distance; }
        }
        if (best.Ok)
        {
            var position = best.Position;
            if (id == PlayerId)
            {
                // A surface level with the walk surface is stood on without carrying the body.
                string support = !airborne && bestStand != "" && bestTop - position.Y >= SurfaceSupportClearance ? bestStand : "";
                if (support != "" && support != PlayerSupport)
                {
                    var supporter = Actors[support]; var offset = position - supporter.Position; offset.Y = 0;
                    _supportPosition = supporter.Position; _supportYaw = supporter.Rotation.Y; _supportRadius = offset.Length();
                }
                PlayerSupport = support;
                if (bestStand != "") position.Y = bestTop;
            }
            actor.Position = airborne ? new(position.X, actor.Position.Y, position.Z) : position;
            int selectedLayer = bestLayer;
            if (id == PlayerId)
            {
                PlayerTriangle = best.Triangle;
                if (selectedLayer != layerId)
                {
                    WalkLayer = WalkmeshLayers[selectedLayer];
                }
            }
            else { if (!ActorSteering.TryGetValue(id, out var steering)) { steering = new(); ActorSteering.Add(id, steering); } steering.Triangle = best.Triangle; }
            ActorWalkmeshes[id] = selectedLayer;
        }
        if (airborne)
        {
            float floor = best.Ok ? bestStand != "" ? Math.Max(best.Position.Y, bestTop) : best.Position.Y : grounded.Position.Y;
            if (PlayerJump.Elapsed > PlayerJump.TakeoffTicks + 1 && actor.Position.Y <= floor)
            {
                double fallTime = Math.Max(0, PlayerJump.Elapsed - PlayerJump.TakeoffTicks);
                PlayerSlideSpeed = (float)Math.Max(0, (PlayerJump.GravityPerTick * (fallTime - .5) - PlayerJump.VelocityPerTick) * (PlayerJump.Hz ?? PresentationHz) / 2);
                actor.Position = new(actor.Position.X, floor, actor.Position.Z); PlayerJump = default; ActorForcedAnimations.Remove(id); AnimationStates.Remove(id);
            }
        }
        if (!direction.IsZeroApprox()) ActorHeadings[id] = Mathf.Atan2(direction.X, direction.Z);
        UpdateCharacterDirection(id, !direction.IsZeroApprox(),locomotion:locomotion);
        if (id==PlayerId && ControlEnabled && (!DialoguesHoldPlayer || Dialogues.Count == 0))
            foreach (var target in InteractionTargets)
            {
                string contactId = target.Key; var settings = target.Value;
                if (contactId == PlayerId || !settings.Contact || !Actors.TryGetValue(contactId, out var contactActor) || settings.Eligible==null && !contactActor.Visible || !settings.Enabled) continue;
                var offset = contactActor.Position + ActorInteractionOffsets.GetValueOrDefault(contactId) - Actors[PlayerId].Position; var volume = ActorBounds.GetValueOrDefault(contactId);
                bool inside = volume?.Shape == ActorBoundsShape.Box ? Math.Abs(offset.X) <= (volume?.Width ?? .25f) && Math.Abs(offset.Z) <= (volume?.Depth ?? .25f) : new Vector2(offset.X, offset.Z).Length() < (volume?.Radius ?? .35f) + .25f;
                if (inside && offset.Y >= -(volume?.Height ?? 1.5f) && offset.Y <= (ActorBounds.GetValueOrDefault(PlayerId)?.Height ?? 1.5f)) InteractionRequested?.Invoke(contactId, true);
            }

    }
}
