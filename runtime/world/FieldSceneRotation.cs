using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<PresentationReceipt, string> _rotationWaits = new();
    public Error PrepareActorRotation(string actor)
    {
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        ActorRotations.EnsureCapacity(Actors.Count); _closedDoorHeadings.EnsureCapacity(Actors.Count); _rotationWaits.EnsureCapacity(Actors.Count);
        return Error.Ok;
    }
    public Error SetActorDoor(string actorId, bool open, float radians, int ticks, in PresentationReceipt receipt = default, ActorRotationCompletion? completed = null)
    {
        if (!float.IsFinite(radians) || ticks < 1 || completed != null && (!receipt.Awaited || _rotationWaits.ContainsKey(receipt))) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses();
        float start = actor.Rotation.Y;
        float closed = _closedDoorHeadings.GetValueOrDefault(actorId, start), finish = closed + (open ? radians : 0);
        if (!float.IsFinite(start) || !float.IsFinite(finish)) return Error.InvalidParameter;
        if (ActorRotations.TryGetValue(actorId, out var previous)) FinishActorRotation(actorId, previous, ActorRotationEnd.Interrupted);
        _closedDoorHeadings.TryAdd(actorId, closed);
        ActorRotations[actorId] = new(start, finish, ActorPresentationTick, ticks, completed == null ? null : receipt, completed);
        if (completed != null) _rotationWaits.Add(receipt, actorId);
        _presentationDirty = true; return Error.Ok;
    }
    public bool CancelActorRotation(in PresentationReceipt receipt)
    {
        if (!_rotationWaits.Remove(receipt, out var actor)) return false;
        if (!ActorRotations.TryGetValue(actor, out var rotation) || rotation.Receipt != receipt) return false;
        ActorRotations.Remove(actor); return true;
    }
    private void FinishActorRotation(string actorId, in ActorRotation rotation, ActorRotationEnd ending)
    {
        ActorRotations.Remove(actorId);
        if (rotation.Receipt is { } receipt) { _rotationWaits.Remove(receipt); rotation.Completed?.Invoke(receipt, ending); }
    }
}
