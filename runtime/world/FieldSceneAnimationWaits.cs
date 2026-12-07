using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public enum ActorAnimationEnd : byte { Finished, Interrupted, Removed }
public delegate void ActorAnimationCompletion(in PresentationReceipt receipt, ActorAnimationEnd ending);

public partial class FieldScene
{
    private readonly record struct AnimationWait(PresentationReceipt Receipt, ActorAnimationCompletion Completed, long Order);
    private readonly Dictionary<string, List<AnimationWait>> _animationWaits = new();
    private readonly Dictionary<PresentationReceipt, (string Actor, int Index)> _animationWaitAddresses = new();
    private readonly PriorityQueue<(AnimationWait Wait, ActorAnimationEnd End), long> _animationCompletions = new();
    private int _animationWaitCapacity;
    private long _animationWaitOrder;
    private bool _notifyingAnimations;

    public void PrepareActorAnimationWaits(string actorId, int capacity = 4)
    {
        if (!Actors.ContainsKey(actorId) || capacity is < 1 or > 256) throw new ArgumentException("Invalid animation wait actor or capacity.");
        if (_notifyingAnimations || _animationWaitAddresses.Count != 0) throw new InvalidOperationException("Prepare animation waits before starting scene events.");
        if (!_animationWaits.TryGetValue(actorId, out var waits)) { waits = new(); _animationWaits.Add(actorId, waits); }
        int previous = waits.Capacity; waits.EnsureCapacity(capacity); _animationWaitCapacity += waits.Capacity - previous;
        _animationWaitAddresses.EnsureCapacity(_animationWaitCapacity); _animationCompletions.EnsureCapacity(_animationWaitCapacity + 1);
    }
    public Error WaitForActorAnimation(string actorId, in PresentationReceipt receipt, ActorAnimationCompletion completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!receipt.Awaited || !_animationWaits.TryGetValue(actorId, out var waits) || _animationWaitAddresses.ContainsKey(receipt)) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (waits.Count == waits.Capacity) return Error.OutOfMemory;
        var wait = new AnimationWait(receipt, completed, checked(++_animationWaitOrder));
        _animationWaitAddresses.Add(receipt, (actorId, waits.Count)); waits.Add(wait);
        if (AnimationStates.GetValueOrDefault(actorId).Done) { FinishActorAnimation(actorId, ActorAnimationEnd.Finished); NotifyAnimationCompletions(); }
        return Error.Ok;
    }
    public bool CancelActorAnimationWait(in PresentationReceipt receipt)
    {
        if (!_animationWaitAddresses.Remove(receipt, out var address)) return false;
        var waits = _animationWaits[address.Actor]; var last = waits[^1];
        if (address.Index != waits.Count - 1) { waits[address.Index] = last; _animationWaitAddresses[last.Receipt] = (address.Actor, address.Index); }
        waits.RemoveAt(waits.Count - 1); return true;
    }
    private void FinishActorAnimation(string actorId, ActorAnimationEnd ending)
    {
        if (!_animationWaits.TryGetValue(actorId, out var waits) || waits.Count == 0) return;
        foreach (var wait in waits)
        {
            _animationWaitAddresses.Remove(wait.Receipt);
            if (_animationCompletions.Count >= _animationWaitCapacity + 1) throw new InvalidOperationException("Animation completion capacity exceeded.");
            _animationCompletions.Enqueue((wait, ending), wait.Order);
        }
        waits.Clear();
        if (ending == ActorAnimationEnd.Finished && AnimationStates.TryGetValue(actorId, out var state) &&
            !CharacterDefinitions[actorId].HoldCompletion.GetValueOrDefault(state.Clip))
        { ActorForcedAnimations.Remove(actorId); UpdateCharacterDirection(actorId, false); }
    }
    private void NotifyAnimationCompletions()
    {
        if (_notifyingAnimations) return; _notifyingAnimations = true;
        try { while (_animationCompletions.TryDequeue(out var completion, out _)) completion.Wait.Completed(completion.Wait.Receipt, completion.End); }
        finally { _notifyingAnimations = false; }
    }
}
