using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<PresentationReceipt, ActorTravelState> _travelWaits = new();

    public Error PrepareActorTravel(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!_actorTravelStates.ContainsKey(actorId)) _actorTravelStates.Add(actorId, new(actorId));
        ActorJobs.EnsureCapacity(_actorTravelStates.Count); _travelWaits.EnsureCapacity(_actorTravelStates.Count); ActorHeadings.EnsureCapacity(Actors.Count);
        return Error.Ok;
    }

    public Error TravelActor(string actorId, in ActorTravelOptions options, in PresentationReceipt receipt = default, ActorTravelCompletion? completed = null)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (!options.Destination.IsFinite() || options.ArrivalFacing is { } arrivalFacing && !float.IsFinite(arrivalFacing) || options.Speed is { } speedValue && !float.IsFinite(speedValue) ||
            options.Ticks is < 1 || options.MaxTicks is < 1 || options.GravityPerTick is { } gravityValue && !double.IsFinite(gravityValue) ||
            options.GroundLayer is { } layerId && (uint)layerId >= WalkmeshLayers.Length ||
            completed != null && (!receipt.Awaited || _travelWaits.ContainsKey(receipt))) return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses();
        var target = options.Destination; if (!options.HasHeight) target.Y = actor.Position.Y;
        float speed = (options.Speed ?? ActorSpeeds.GetValueOrDefault(actorId, DefaultActorSpeed)) * ActorTimeScales.GetValueOrDefault(actorId, 1);
        double duration = options.Ticks ?? Math.Ceiling((double)actor.Position.DistanceTo(target) / Math.Max(.01f, speed) * PresentationHz);
        if (!double.IsFinite(duration) || duration > int.MaxValue) return Error.InvalidParameter;
        int ticks = Math.Max(1, (int)duration);
        if (options.GroundLayer is { } layer)
        {
            var surface = SurfacePosition(target, -1, WalkmeshLayers[layer]); if (surface.Ok) target = surface.Position;
        }
        if (options.MaxTicks is { } maximum)
        {
            int limited = Math.Min(ticks, maximum); target = actor.Position.Lerp(target, (float)limited / ticks); ticks = limited;
        }
        float arc = 0;
        if (options.Jump)
        {
            var physics = CharacterDefinitions.GetValueOrDefault(actorId)?.Physics.GetValueOrDefault(ActorForcedAnimations.GetValueOrDefault(actorId, "")) ?? default;
            double gravity = options.GravityPerTick ?? physics.GravityPerTick * Math.Pow((physics.Hz ?? PresentationHz) / PresentationHz, 2);
            arc = (float)(gravity * ticks * ticks / 8);
            if (!float.IsFinite(arc)) return Error.InvalidParameter;
        }
        if (!_actorTravelStates.TryGetValue(actorId, out var travel)) { PrepareActorTravel(actorId); travel = _actorTravelStates[actorId]; }
        if (ActorJobs.TryGetValue(actorId, out var previous)) FinishActorTravel(previous, ActorTravelEnd.Interrupted);
        travel.Move(actor.Position, target, ActorPresentationTick, ticks); travel.Arc = arc; travel.ArrivalFacing=options.ArrivalFacing;
        travel.HideOnArrival=options.HideOnArrival;if(options.ShowOnStart)actor.Visible=true;
        ActorPhysics.TryGetValue(actorId, out var actorPhysics);
        travel.FollowSurface = !options.Jump && (options.FollowSurface ?? !options.HasHeight) &&
            (actorPhysics?.Elevation ?? true) && (actorPhysics?.Walkmesh ?? true) && WalkmeshLayers.Length > 0;
        travel.Receipt = completed == null ? null : receipt; travel.Completion = completed;
        ActorJobs[actorId] = travel; if (completed != null) _travelWaits.Add(receipt, travel);
        // A glide keeps the actor's facing; otherwise it faces the way it goes.
        if (!options.KeepFacing) { var direction = target - actor.Position; ActorHeadings[actorId] = Mathf.Atan2(direction.X, direction.Z); }
        _presentationDirty = true; UpdateCharacterDirection(actorId, !options.KeepFacing); return Error.Ok;
    }

    public Error FollowActor(string actorId, string targetId, int ticks = -1, in PresentationReceipt receipt = default, ActorTravelCompletion? completed = null)
    {
        if (!Actors.ContainsKey(actorId) || !Actors.ContainsKey(targetId)) return Error.DoesNotExist;
        if (actorId == targetId || ticks < -1 || completed != null && (!receipt.Awaited || _travelWaits.ContainsKey(receipt))) return Error.InvalidParameter;
        if (!_actorTravelStates.TryGetValue(actorId, out var travel)) { PrepareActorTravel(actorId); travel = _actorTravelStates[actorId]; }
        if (ActorJobs.TryGetValue(actorId, out var previous)) FinishActorTravel(previous, ActorTravelEnd.Interrupted);
        travel.FollowActor(targetId, ActorPresentationTick, ticks); travel.Receipt = completed == null ? null : receipt; travel.Completion = completed;
        ActorJobs[actorId] = travel; if (completed != null) _travelWaits.Add(receipt, travel); return Error.Ok;
    }

    /// <summary>Walk through the actor's actual collision and navigation body until near the target or persistently blocked.</summary>
    public Error ApproachActor(string actorId, Vector3 destination, float speed, float stopRadius, int blockedLimit,
        float positionQuantum = 0, in PresentationReceipt receipt = default, ActorTravelCompletion? completed = null)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (!destination.IsFinite() || !float.IsFinite(speed) || speed <= 0 || !float.IsFinite(stopRadius) || stopRadius < 0 ||
            blockedLimit < 1 || !float.IsFinite(positionQuantum) || positionQuantum < 0 ||
            completed != null && (!receipt.Awaited || _travelWaits.ContainsKey(receipt))) return Error.InvalidParameter;
        if (!_actorTravelStates.TryGetValue(actorId, out var travel)) return Error.Unconfigured;
        _presentation?.RestorePresentationPoses();
        if (ActorJobs.TryGetValue(actorId, out var previous)) FinishActorTravel(previous, ActorTravelEnd.Interrupted);
        travel.Move(actor.Position, destination, ActorPresentationTick, 0);
        travel.Approach = true; travel.Speed = speed; travel.StopRadius = stopRadius;
        travel.BlockedLimit = blockedLimit; travel.BlockedTicks = 0; travel.PreviousPosition = actor.Position;
        travel.PositionQuantum = positionQuantum;
        travel.Receipt = completed == null ? null : receipt; travel.Completion = completed;
        ActorJobs[actorId] = travel; if (completed != null) _travelWaits.Add(receipt, travel);
        return Error.Ok;
    }

    public Error WalkActorHeading(string actorId, float radians, int ticks, in PresentationReceipt receipt = default, ActorTravelCompletion? completed = null)
    {
        if (!float.IsFinite(radians) || ticks < 1) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses();
        var destination = actor.Position + new Vector3(Mathf.Sin(radians), 0, Mathf.Cos(radians)) * ActorSpeeds.GetValueOrDefault(actorId, DefaultActorSpeed) * ticks / (float)PresentationHz;
        var result = TravelActor(actorId, new(destination, Ticks: ticks), receipt, completed);
        if (result == Error.Ok) { ActorHeadings[actorId] = radians; UpdateCharacterDirection(actorId, true); } return result;
    }

    public Error StopActor(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (ActorSteering.TryGetValue(actorId, out var steering)) { steering.Calls = 0; steering.Walking = false; steering.Triangle = -1; }
        ActorMotion.Remove(actorId);
        if (ActorJobs.TryGetValue(actorId, out var travel)) FinishActorTravel(travel, ActorTravelEnd.Interrupted);
        return Error.Ok;
    }

    public bool CancelActorTravel(in PresentationReceipt receipt)
    {
        if (!_travelWaits.TryGetValue(receipt, out var travel)) return false;
        FinishActorTravel(travel, ActorTravelEnd.Interrupted, notify: false); return true;
    }

    private void FinishActorTravel(ActorTravelState travel, ActorTravelEnd ending, bool notify = true)
    {
        var receipt = travel.Receipt; var completed = travel.Completion;
        travel.Receipt = null; travel.Completion = null; ActorJobs.Remove(travel.Actor);
        if (receipt.HasValue) _travelWaits.Remove(receipt.Value);
        if (ending==ActorTravelEnd.Arrived && travel.ArrivalFacing is { } facing) SetActorFacing(travel.Actor,facing);
        if (Actors.ContainsKey(travel.Actor)) UpdateCharacterDirection(travel.Actor, false);
        if(ending==ActorTravelEnd.Arrived && travel.HideOnArrival && Actors.TryGetValue(travel.Actor,out var actor))actor.Visible=false;
        if (notify && receipt.HasValue) completed?.Invoke(receipt.Value, ending);
    }
}
