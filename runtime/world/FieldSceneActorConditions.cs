using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public enum ActorConditionEnd : byte { Satisfied, Removed }
public readonly record struct ActorConditionResult(float Value, int ActorTick, ActorConditionEnd End);
public delegate void ActorConditionCompletion(in PresentationReceipt receipt, in ActorConditionResult result);
public readonly record struct ActorDistanceCondition(ThresholdCondition Threshold, string? Target = null, Vector3? Position = null,
    bool MotionDestination = false, int Period = 1, PositionAxes Axes = PositionAxes.Xyz, float Quantum = 0, bool OrIncreasing = false);

public partial class FieldScene
{
    private struct ActorConditionWait
    {
        public PresentationReceipt Receipt;
        public ActorConditionCompletion Completed;
        public string Actor, Target;
        public Node3D Source;
        public Node3D? Destination;
        public bool Distance, OrIncreasing, OutsideSurfaceContact;
        public MotionMeasure Measure;
        public ThresholdCondition Threshold;
        public int Layer, Period, Previous, Next;
        public PositionAxes Axes;
        public Vector3 Position;
        public float Quantum, PreviousDistance;
    }
    private ActorConditionWait[] _actorConditions = [];
    private int[] _freeActorConditions = [];
    private int _freeActorConditionCount, _actorConditionCount, _actorConditionHead = -1, _actorConditionTail = -1;
    private readonly Dictionary<PresentationReceipt, int> _actorConditionAddresses = new();
    private readonly Queue<(PresentationReceipt Receipt, ActorConditionCompletion Completed, ActorConditionResult Result)> _actorConditionCompletions = new();
    private bool _notifyingActorConditions;
    public int ActorConditionCount => _actorConditionCount;
    public void PrepareActorConditions(int capacity)
    {
        if (capacity is < 1 or > 16384 || _actorConditionCount != 0 || _actorConditionCompletions.Count != 0 || _notifyingActorConditions) throw new InvalidOperationException("Prepare actor conditions before starting field events.");
        if (capacity <= _actorConditions.Length) return;
        _actorConditions = new ActorConditionWait[capacity]; _freeActorConditions = new int[capacity]; _freeActorConditionCount = capacity;
        for (int index = 0; index < capacity; index++) _freeActorConditions[index] = capacity - index - 1;
        _actorConditionAddresses.EnsureCapacity(capacity); _actorConditionCompletions.EnsureCapacity(capacity);
    }
    public Error WaitForActorMotion(string actor, MotionMeasure measure, ThresholdCondition threshold, in PresentationReceipt receipt, ActorConditionCompletion completed, int layer = -1,int period=1,bool outsideSurfaceContact=false)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (period<1 || !receipt.Awaited || _actorConditionAddresses.ContainsKey(receipt) || (uint)measure>(uint)MotionMeasure.TurnPending || (uint)threshold.Comparison>(uint)ThresholdComparison.GreaterOrEqual || !float.IsFinite(threshold.Threshold)) return Error.InvalidData;
        if (!Actors.TryGetValue(actor, out var source)) return Error.DoesNotExist;
        if (layer == -1) layer = ActorWalkmeshes.GetValueOrDefault(actor);
        if (measure == MotionMeasure.GroundClearance && (uint)layer >= WalkmeshLayers.Length) return Error.InvalidData;
        if (_actorConditionCount + _actorConditionCompletions.Count >= _actorConditions.Length) return Error.OutOfMemory;
        int slot = _freeActorConditions[--_freeActorConditionCount];
        _actorConditionAddresses.Add(receipt, slot);
        _actorConditions[slot] = new() { Actor = actor, Target = "", Source = source, Receipt = receipt, Completed = completed, Measure = measure, Threshold = threshold, Layer = layer, Period=period, OutsideSurfaceContact=outsideSurfaceContact, Previous = _actorConditionTail, Next = -1 };
        if (_actorConditionTail >= 0) _actorConditions[_actorConditionTail].Next = slot; else _actorConditionHead = slot;
        _actorConditionTail = slot; _actorConditionCount++;
        return Error.Ok;
    }
    public Error WaitForActorDistance(string actor, in ActorDistanceCondition condition, in PresentationReceipt receipt, ActorConditionCompletion completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!receipt.Awaited || _actorConditionAddresses.ContainsKey(receipt) || (uint)condition.Threshold.Comparison>(uint)ThresholdComparison.GreaterOrEqual || !float.IsFinite(condition.Threshold.Threshold) || condition.Threshold.Threshold < 0 ||
            condition.Period < 1 || (byte)condition.Axes is 0 or > 7 || !float.IsFinite(condition.Quantum) || condition.Quantum < 0 || condition.Position is { } point && !point.IsFinite()) return Error.InvalidData;
        if (!Actors.TryGetValue(actor, out var source)) return Error.DoesNotExist;
        Node3D? destination = null; string target = condition.Target ?? "";
        if (target != "" && !Actors.TryGetValue(target, out destination)) return Error.DoesNotExist;
        Vector3 position = condition.Position ?? default;
        if (condition.MotionDestination)
        {
            if (!ActorMotion.TryGetValue(actor, out var motion) || !motion.Destination.HasValue) return Error.InvalidData;
            position = motion.Destination.Value; target = ""; destination = null;
        }
        else if (target == "" && !condition.Position.HasValue) return Error.InvalidData;
        if (_actorConditionCount + _actorConditionCompletions.Count >= _actorConditions.Length) return Error.OutOfMemory;
        int slot = _freeActorConditions[--_freeActorConditionCount];
        _actorConditionAddresses.Add(receipt, slot);
        _actorConditions[slot] = new() { Actor = actor, Target = target, Source = source, Destination = destination, Distance = true, Position = position, Receipt = receipt, Completed = completed,
            Threshold = condition.Threshold, Period = condition.Period, Axes = condition.Axes, Quantum = condition.Quantum, OrIncreasing = condition.OrIncreasing, PreviousDistance = float.PositiveInfinity, Previous = _actorConditionTail, Next = -1 };
        if (_actorConditionTail >= 0) _actorConditions[_actorConditionTail].Next = slot; else _actorConditionHead = slot;
        _actorConditionTail = slot; _actorConditionCount++;
        return Error.Ok;
    }
    public bool CancelActorCondition(in PresentationReceipt receipt)
    {
        if (!_actorConditionAddresses.Remove(receipt, out int index)) return false;
        ref var wait = ref _actorConditions[index];
        if (wait.Previous >= 0) _actorConditions[wait.Previous].Next = wait.Next; else _actorConditionHead = wait.Next;
        if (wait.Next >= 0) _actorConditions[wait.Next].Previous = wait.Previous; else _actorConditionTail = wait.Previous;
        wait = default; _freeActorConditions[_freeActorConditionCount++] = index; _actorConditionCount--;
        return true;
    }
    private void AdvanceActorConditions()
    {
        for (int index = _actorConditionHead; index >= 0;)
        {
            ref var wait = ref _actorConditions[index]; int next = wait.Next; float value; bool ready;
            if (ActorPresentationTick % wait.Period != 0) { index = next; continue; }
            if (wait.Distance)
            {
                var target = wait.Destination?.Position ?? wait.Position; var origin = wait.Source.Position;
                for (int axis = 0; axis < 3; axis++) if (((byte)wait.Axes & (1 << axis)) == 0) { origin[axis] = 0; target[axis] = 0; }
                if (wait.Quantum > 0) for (int axis = 0; axis < 3; axis++) { origin[axis] = Mathf.Floor(origin[axis] / wait.Quantum) * wait.Quantum; target[axis] = Mathf.Floor(target[axis] / wait.Quantum) * wait.Quantum; }
                value = origin.DistanceTo(target); if (wait.Quantum > 0) value = Mathf.Floor(value / wait.Quantum) * wait.Quantum;
                ready = wait.Threshold.Matches(value) || wait.OrIncreasing && value > wait.PreviousDistance; wait.PreviousDistance = value;
            }
            else if (wait.Measure == MotionMeasure.TurnPending)
            {
                value = ActorHeadingJobs.TryGetValue(wait.Actor, out var turn) && !turn.Settled ? 1 : 0; ready = wait.Threshold.Matches(value);
            }
            else if (wait.Measure == MotionMeasure.GroundClearance)
            {
                var position = wait.Source.Position; var surface = SurfacePosition(position, -1, WalkmeshLayers[wait.Layer]);
                if (!surface.Ok && !wait.OutsideSurfaceContact) { index = next; continue; }
                value = surface.Ok?position.Y-surface.Position.Y:0; ready = wait.Threshold.Matches(value);
            }
            else
            {
                var vector = wait.Measure >= MotionMeasure.VelocityX ? ActorMotion.TryGetValue(wait.Actor, out var motion) ? motion.Velocity : Vector3.Zero : wait.Source.Position;
                value = vector[(int)wait.Measure % 3]; ready = wait.Threshold.Matches(value);
            }
            if (!ready) { index = next; continue; }
            var receipt = wait.Receipt; var completed = wait.Completed;
            CancelActorCondition(receipt); _actorConditionCompletions.Enqueue((receipt, completed, new(value, ActorPresentationTick, ActorConditionEnd.Satisfied))); index = next;
        }
        NotifyActorConditions();
    }
    private void RemoveActorConditions(string actor)
    {
        for (int index = _actorConditionHead; index >= 0;)
        {
            ref var wait = ref _actorConditions[index]; int next = wait.Next;
            if (wait.Actor != actor && wait.Target != actor) { index = next; continue; }
            var receipt = wait.Receipt; var completed = wait.Completed;
            CancelActorCondition(receipt); _actorConditionCompletions.Enqueue((receipt, completed, new(0, ActorPresentationTick, ActorConditionEnd.Removed))); index = next;
        }
    }
    private void NotifyActorConditions()
    {
        if (_notifyingActorConditions) return; _notifyingActorConditions = true;
        try { while (_actorConditionCompletions.TryDequeue(out var completion)) completion.Completed(completion.Receipt, completion.Result); }
        finally { _notifyingActorConditions = false; }
    }
}
