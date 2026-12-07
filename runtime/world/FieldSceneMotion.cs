using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

/// <summary>Only the specified components change; omitted components keep their integrator values.</summary>
public readonly record struct MotionComponents(float? X = null, float? Y = null, float? Z = null);

/// <summary>A prepared change to an actor's actual motion, expressed in scene units per second.</summary>
public readonly record struct ActorMotionUpdate(
    MotionComponents Velocity = default, MotionComponents Acceleration = default,
    MotionComponents AngularVelocity = default, MotionComponents AngularAcceleration = default,
    string? VelocityFromActor = null, Vector3? VelocityRotation = null,
    bool? Local = null, MotionIntegration? Integration = null, float? HeadingOffset = null,
    Vector3? Destination = null, string? DestinationFromActor = null, float? DestinationY = null,
    Vector3? DestinationOffset = null, bool MirrorDestinationX = false, bool CaptureDestination = false,
    int Ticks = 1, bool Ballistic = false, float PositionQuantum = 0,
    bool GroundDestination = false, bool InitialVerticalStep = false, MotionComponents VelocityDelta = default, float? SpeedTowardDestination = null, float? VelocityScale = null,MotionComponents AccelerationDelta=default,float? SteeringRadians=null,float SteeringVelocityQuantum=0,float SteeringAngleQuantum=0,float? BallisticSpeed=null);

public partial class FieldScene
{
    /// <summary>Reserve the integrator at program installation, outside command dispatch.</summary>
    public Error PrepareActorMotion(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!_actorMotionStates.ContainsKey(actorId)) _actorMotionStates.Add(actorId, new());
        ActorMotion.EnsureCapacity(_actorMotionStates.Count);
        return Error.Ok;
    }

    /// <summary>Advance the owning integrator without advancing animations or the presentation clock.</summary>
    public Error AdvanceActorMotion(string id, int ticks)
    {
        if ((uint)ticks > 255) return Error.InvalidParameter;
        if (!Actors.ContainsKey(id)) return Error.DoesNotExist;
        if (!ActorMotion.TryGetValue(id, out var motion)) return Error.Ok;
        _presentation?.RestorePresentationPoses();
        _presentationDirty = true;
        if (motion.Polar != null) { PlacePolar(id, motion); return Error.Ok; }
        for (int tick = 0; tick < ticks; tick++)
        {
                var velocity = motion.Velocity; var acceleration = motion.Acceleration;
                bool implicitIntegration = motion.Integration == MotionIntegration.SemiImplicit;
                if (implicitIntegration) velocity += acceleration / (float)PresentationHz;
                var travel = motion.Local ? velocity.Rotated(Vector3.Up, ActorHeadings.GetValueOrDefault(id) + motion.HeadingOffset) : velocity; Actors[id].Position += travel / (float)PresentationHz;
                bool groundContact = false;
                if (ActorPhysics.TryGetValue(id, out var actorPhysics) && actorPhysics.Ground && WalkmeshLayers.Length > 0)
                {
                    var groundLayer = WalkmeshLayers[ActorWalkmeshes.GetValueOrDefault(id)];
                    var surface = SurfacePosition(Actors[id].Position, -1, groundLayer);
                    if (surface.Ok && Actors[id].Position.Y <= surface.Position.Y)
                    {
                        var position = Actors[id].Position; position.Y = surface.Position.Y; Actors[id].Position = position;
                        if (velocity.Y <= 0)
                        {
                            velocity.Y = -velocity.Y * actorPhysics.Restitution;
                            if (velocity.Y < Math.Abs(acceleration.Y) / (float)PresentationHz) velocity.Y = 0;
                            groundContact = true;
                        }
                    }
                }
                if (!implicitIntegration && !groundContact) velocity += acceleration / (float)PresentationHz; motion.Velocity = velocity;
        }
        return Error.Ok;
    }

    public Error ResetActorMotion(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        ActorMotion.Remove(actorId); return Error.Ok;
    }

    public Error SetActorMotion(string actorId, in ActorMotionUpdate update)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (update.Ticks < 1 || !float.IsFinite(update.PositionQuantum) || update.PositionQuantum < 0 ||
            update.Integration.HasValue && update.Integration.Value is not (MotionIntegration.SemiImplicit or MotionIntegration.Explicit) ||
            update.Destination.HasValue && update.DestinationFromActor != null ||
            update.Destination is { } authoredPoint && !authoredPoint.IsFinite() ||
            update.DestinationOffset is { } offset && !offset.IsFinite() ||
            update.VelocityRotation is { } rotation && !rotation.IsFinite() ||
            update.DestinationY is { } height && !float.IsFinite(height) ||
            update.HeadingOffset is { } heading && !float.IsFinite(heading)) return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses();
        ActorMotion.TryGetValue(actorId, out var current);
        var velocity = current?.Velocity ?? Vector3.Zero;
        var acceleration = current?.Acceleration ?? Vector3.Zero;
        var angularVelocity = current?.AngularVelocity ?? Vector3.Zero;
        var angularAcceleration = current?.AngularAcceleration ?? Vector3.Zero;
        bool local = current?.Local ?? false;
        float headingOffset = current?.HeadingOffset ?? 0;
        var integration = current?.Integration ?? MotionIntegration.SemiImplicit;
        Vector3? destination = current?.Destination;
        if (update.VelocityFromActor != null)
        {
            if (!Actors.ContainsKey(update.VelocityFromActor)) return Error.DoesNotExist;
            if (ActorMotion.TryGetValue(update.VelocityFromActor, out var inherited))
            { velocity = inherited.Velocity; local = inherited.Local; headingOffset = inherited.HeadingOffset; }
            else velocity = Vector3.Zero;
        }
        velocity = new(update.Velocity.X ?? velocity.X, update.Velocity.Y ?? velocity.Y, update.Velocity.Z ?? velocity.Z);
        acceleration = new(update.Acceleration.X ?? acceleration.X, update.Acceleration.Y ?? acceleration.Y, update.Acceleration.Z ?? acceleration.Z);
        angularVelocity = new(update.AngularVelocity.X ?? angularVelocity.X, update.AngularVelocity.Y ?? angularVelocity.Y, update.AngularVelocity.Z ?? angularVelocity.Z);
        angularAcceleration = new(update.AngularAcceleration.X ?? angularAcceleration.X, update.AngularAcceleration.Y ?? angularAcceleration.Y, update.AngularAcceleration.Z ?? angularAcceleration.Z);
        if(update.VelocityScale is { } factor) {if(!float.IsFinite(factor))return Error.InvalidParameter;velocity*=factor;}
        velocity+=new Vector3(update.VelocityDelta.X??0,update.VelocityDelta.Y??0,update.VelocityDelta.Z??0);
        acceleration+=new Vector3(update.AccelerationDelta.X??0,update.AccelerationDelta.Y??0,update.AccelerationDelta.Z??0);
        if (update.VelocityRotation is { } angles) velocity = Basis.FromEuler(angles) * velocity;
        local = update.Local ?? local; integration = update.Integration ?? integration; headingOffset = update.HeadingOffset ?? headingOffset;
        var position = actor.Position;
        if (update.DestinationFromActor != null || update.Destination.HasValue)
        {
            Vector3 point;
            if (update.DestinationFromActor != null)
            {
                if (!Actors.TryGetValue(update.DestinationFromActor, out var target)) return Error.DoesNotExist;
                point = target.Position;
            }
            else point = update.Destination!.Value;
            if (update.DestinationY is { } y) point.Y = y;
            if (update.DestinationOffset is { } delta)
            {
                if (update.MirrorDestinationX)
                {
                    if (!CharacterSprites.ContainsKey(actorId)) return Error.DoesNotExist;
                    if (SpriteStates.GetValueOrDefault(actorId)?.MirroredTransform == true) delta.X = -delta.X;
                }
                point += delta;
            }
            if(update.CaptureDestination && update.PositionQuantum>0)
            {
                float quantum=update.PositionQuantum;
                point=new Vector3(Mathf.Floor(point.X/quantum),Mathf.Ceil(point.Y/quantum),Mathf.Floor(point.Z/quantum))*quantum;
            }
            destination = point;
            if (!update.CaptureDestination && !update.Ballistic)
            {
                velocity = (point - position) * (float)PresentationHz / update.Ticks;
                if (local) velocity = velocity.Rotated(Vector3.Up, -ActorHeadings.GetValueOrDefault(actorId) - headingOffset);
            }
        }
        if (update.SpeedTowardDestination is { } speed)
        {
            if (!float.IsFinite(speed) || !destination.HasValue) return Error.InvalidParameter;
            var point=destination.Value;var origin=position;float quantum=update.PositionQuantum;
            if(quantum>0)
            {
                point=new Vector3(Mathf.Floor(point.X/quantum),Mathf.Ceil(point.Y/quantum),Mathf.Floor(point.Z/quantum))*quantum;
                origin=new Vector3(Mathf.Floor(position.X/quantum),Mathf.Ceil(position.Y/quantum),Mathf.Floor(position.Z/quantum))*quantum;
            }
            velocity=(point-origin).Normalized()*speed;local=false;
        }
        if(update.SteeringRadians is { } steering)
        {
            if(!destination.HasValue || !float.IsFinite(steering) || steering<0 || !float.IsFinite(update.SteeringVelocityQuantum) || update.SteeringVelocityQuantum<0 || !float.IsFinite(update.SteeringAngleQuantum) || update.SteeringAngleQuantum<0)return Error.InvalidParameter;
            if(local)velocity=velocity.Rotated(Vector3.Up,ActorHeadings.GetValueOrDefault(actorId)+headingOffset);
            var point=destination.Value;var origin=position;float quantum=update.PositionQuantum;
            if(quantum>0)
            {
                point=new(Mathf.Floor(point.X/quantum)*quantum,Mathf.Ceil(point.Y/quantum)*quantum,Mathf.Floor(point.Z/quantum)*quantum);
                origin=new(Mathf.Floor(origin.X/quantum)*quantum,Mathf.Ceil(origin.Y/quantum)*quantum,Mathf.Floor(origin.Z/quantum)*quantum);
            }
            float vq=update.SteeringVelocityQuantum,aq=update.SteeringAngleQuantum;
            if(vq>0)velocity=new(Mathf.Floor(velocity.X/vq)*vq,Mathf.Ceil(velocity.Y/vq)*vq,Mathf.Floor(velocity.Z/vq)*vq);
            var delta=point-origin;float steeringSpeed=velocity.Length();if(vq>0)steeringSpeed=Mathf.Floor(steeringSpeed/vq)*vq;
            float desiredHeading=Mathf.Atan2(delta.Z,delta.X),desiredPitch=Mathf.Atan2(delta.Y,new Vector2(delta.X,delta.Z).Length());
            float steeringHeading=Mathf.Atan2(velocity.Z,velocity.X),pitch=Mathf.Atan2(velocity.Y,new Vector2(velocity.X,velocity.Z).Length());
            if(aq>0){steeringHeading=Mathf.Round(steeringHeading/aq)*aq;pitch=Mathf.Round(pitch/aq)*aq;desiredHeading=Mathf.Round(desiredHeading/aq)*aq;desiredPitch=Mathf.Round(desiredPitch/aq)*aq;}
            steeringHeading-=Math.Clamp(Mathf.Wrap(steeringHeading-desiredHeading,-Mathf.Pi,Mathf.Pi),-steering,steering);pitch-=Math.Clamp(Mathf.Wrap(pitch-desiredPitch,-Mathf.Pi,Mathf.Pi),-steering,steering);
            velocity=new(Mathf.Cos(pitch)*Mathf.Cos(steeringHeading)*steeringSpeed,Mathf.Sin(pitch)*steeringSpeed,Mathf.Cos(pitch)*Mathf.Sin(steeringHeading)*steeringSpeed);
            if(vq>0)velocity=new(Mathf.Floor(velocity.X/vq)*vq,Mathf.Ceil(velocity.Y/vq)*vq,Mathf.Floor(velocity.Z/vq)*vq);
            local=false;
        }
        if (update.Ballistic && update.BallisticSpeed is { } launchSpeed)
        {
            // Fixed horizontal speed: the flight lasts the horizontal distance over that speed, and the vertical
            // launch velocity is the one that meets the destination height under the current acceleration.
            if (!destination.HasValue || !float.IsFinite(launchSpeed) || launchSpeed <= 0 || !float.IsFinite(acceleration.Y)) return Error.InvalidParameter;
            var point = destination.Value;
            if (update.GroundDestination && WalkmeshLayers.Length > 0)
            {
                var surface = SurfacePosition(point, -1, WalkmeshLayers[0]);
                if (surface.Ok) point.Y = Math.Max(point.Y, surface.Position.Y);
            }
            var flat = new Vector2(point.X - position.X, point.Z - position.Z); float distance = flat.Length();
            if (distance <= 0 || !float.IsFinite(distance)) return Error.InvalidParameter;
            float seconds = distance / launchSpeed;
            velocity = new(flat.X / distance * launchSpeed, (point.Y - position.Y) / seconds - acceleration.Y * seconds / 2, flat.Y / distance * launchSpeed);
            local = false;
        }
        else if (update.Ballistic)
        {
            if (!destination.HasValue || acceleration.Y == 0 || !float.IsFinite(acceleration.Y) || !float.IsFinite(velocity.Y)) return Error.InvalidParameter;
            double flightTicks = Math.Truncate(-2.0 * velocity.Y * PresentationHz / acceleration.Y);
            if (!double.IsFinite(flightTicks) || flightTicks < 0 || flightTicks > int.MaxValue) return Error.InvalidParameter;
            float quantum = update.PositionQuantum;
            if (quantum > 0) position = new Vector3(Mathf.Floor(position.X / quantum), Mathf.Floor(position.Y / quantum), Mathf.Floor(position.Z / quantum)) * quantum;
            var point = destination.Value;
            if (update.GroundDestination && WalkmeshLayers.Length > 0)
            {
                var surface = SurfacePosition(point, -1, WalkmeshLayers[0]);
                if (surface.Ok) point.Y = Math.Max(point.Y, surface.Position.Y);
            }
            float seconds = (float)(flightTicks / PresentationHz);
            if (seconds == 0) { velocity.X = 0; velocity.Z = 0; }
            else { velocity.X = (point.X - position.X) / seconds; velocity.Z = (point.Z - position.Z) / seconds; velocity.Y += (point.Y - position.Y) / seconds; }
            if (update.InitialVerticalStep) { position += Vector3.Up * velocity.Y / (float)PresentationHz; velocity.Y += acceleration.Y / (float)PresentationHz; }
            local = false;
        }
        if (!velocity.IsFinite() || !acceleration.IsFinite() || !angularVelocity.IsFinite() || !angularAcceleration.IsFinite() || !position.IsFinite() || destination is { } goal && !goal.IsFinite()) return Error.InvalidParameter;
        // Publish only after every source, component and launch calculation has validated.
        _presentationDirty = true;
        if (current == null)
        {
            if (!_actorMotionStates.TryGetValue(actorId, out current)) { current = new(); _actorMotionStates.Add(actorId, current); }
            current.Reset(); ActorMotion[actorId] = current;
        }
        current.Velocity = velocity; current.Acceleration = acceleration; current.AngularVelocity = angularVelocity; current.AngularAcceleration = angularAcceleration;
        current.Destination = destination; current.Local = local; current.HeadingOffset = headingOffset; current.Integration = integration;
        actor.Position = position; if (current.Polar != null) PlacePolar(actorId, current); return Error.Ok;
    }

    /// <summary>Start, change or (null) stop the actor's polar placement around its motion destination; it applies at
    /// once and again every motion tick, and the actor's motion is not integrated while it is set.</summary>
    public Error SetActorPolarPlacement(string actorId, ActorPolarPlacement? placement)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (placement is { IsValid: false }) return Error.InvalidParameter;
        if (!ActorMotion.TryGetValue(actorId, out var motion))
        {
            if (placement == null) return Error.Ok;
            if (!_actorMotionStates.TryGetValue(actorId, out motion)) { motion = new(); _actorMotionStates.Add(actorId, motion); }
            motion.Reset(); ActorMotion[actorId] = motion;
        }
        if (placement != null && motion.Destination == null) return Error.Unconfigured;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        motion.Polar = placement; if (placement != null) PlacePolar(actorId, motion); return Error.Ok;
    }

    private void PlacePolar(string id, ActorMotionState motion)
    {
        if (motion.Polar is not { } polar || motion.Destination is not { } center) return;
        var (x, y, z) = polar.SourceOffset();
        Actors[id].Position = center + new Vector3((float)x * polar.AxisScale.X, (float)y * polar.AxisScale.Y, (float)z * polar.AxisScale.Z);
    }
}
