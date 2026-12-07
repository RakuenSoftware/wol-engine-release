using System;
using System.Collections.Generic;
using Wol.Engine.Flow;
using Godot;

namespace Wol.Engine.World;

public enum RigAnimationEnd : byte { Finished, Interrupted, Removed }
public delegate void RigCompletion(in PresentationReceipt receipt, RigAnimationEnd ending);

public partial class FieldScene
{
    private struct RigWait
    {
        public RigInstance Rig;
        public RigWaitMode Mode;
        public PresentationReceipt Receipt;
        public RigCompletion Completed;
        public int Previous, Next;
        public ulong Sequence;
    }
    private RigWait[] _rigWaits = [];
    private int[] _freeRigWaits = [];
    private int _freeRigWaitCount;
    private readonly Dictionary<PresentationReceipt, int> _rigWaitAddresses = new();
    private readonly Queue<(PresentationReceipt Receipt, RigCompletion Completed, RigAnimationEnd Ending)> _rigCompletions = new();
    private bool _notifyingRigs, _selectingRig;
    private ulong _nextRigWaitSequence;
    public int RigWaitCount => _rigWaitAddresses.Count;

    public void PrepareRigWaits(int capacity)
    {
        if (capacity is < 1 or > 16384) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (_rigWaits.Length >= capacity) return;
        if (_rigWaitAddresses.Count != 0 || _rigCompletions.Count != 0 || _notifyingRigs) throw new InvalidOperationException("Prepare rig receipts before starting events.");
        _rigWaits = new RigWait[capacity]; _freeRigWaits = new int[capacity]; _freeRigWaitCount = capacity;
        for (int slot = 0; slot < capacity; slot++) _freeRigWaits[slot] = capacity - slot - 1;
        _rigWaitAddresses.EnsureCapacity(capacity); _rigCompletions.EnsureCapacity(capacity);
    }
    public Error WaitForRig(string actor, RigWaitMode mode, in PresentationReceipt receipt, RigCompletion completed)
    {
        if (mode is not (RigWaitMode.Clip or RigWaitMode.Blend) || !receipt.Awaited || completed == null || _rigWaitAddresses.ContainsKey(receipt)) return Error.InvalidParameter;
        if (!Rigs.TryGetValue(actor,out var rig)) return Error.DoesNotExist;
        var state=rig.Sequence;
        if (mode == RigWaitMode.Clip && RigSequences.TryGetValue(actor, out var active) && active.Loop) return Error.Unavailable;
        if (_rigWaitAddresses.Count + _rigCompletions.Count >= _rigWaits.Length) return Error.OutOfMemory;
        if (mode == RigWaitMode.Clip ? !RigSequences.ContainsKey(actor) : state.BlendRemaining <= 0)
        {
            _rigCompletions.Enqueue((receipt, completed, RigAnimationEnd.Finished)); NotifyRigCompletions(); return Error.Ok;
        }
        int slot = _freeRigWaits[--_freeRigWaitCount];
        ref int head = ref (mode == RigWaitMode.Clip ? ref state.ClipWait : ref state.BlendWait);
        ref int tail = ref (mode == RigWaitMode.Clip ? ref state.ClipWaitTail : ref state.BlendWaitTail);
        _rigWaits[slot] = new() { Rig = rig, Mode = mode, Receipt = receipt, Completed = completed, Previous = tail, Next = -1, Sequence = ++_nextRigWaitSequence };
        if (tail >= 0) _rigWaits[tail].Next = slot; else head = slot;
        tail = slot; _rigWaitAddresses.Add(receipt, slot); return Error.Ok;
    }
    public bool CancelRigWait(in PresentationReceipt receipt)
    {
        if (!_rigWaitAddresses.Remove(receipt, out int slot)) return false;
        ref var wait = ref _rigWaits[slot]; var state = wait.Rig.Sequence;
        ref int head = ref (wait.Mode == RigWaitMode.Clip ? ref state.ClipWait : ref state.BlendWait);
        ref int tail = ref (wait.Mode == RigWaitMode.Clip ? ref state.ClipWaitTail : ref state.BlendWaitTail);
        if (wait.Previous >= 0) _rigWaits[wait.Previous].Next = wait.Next; else head = wait.Next;
        if (wait.Next >= 0) _rigWaits[wait.Next].Previous = wait.Previous; else tail = wait.Previous;
        wait = default; _freeRigWaits[_freeRigWaitCount++] = slot; return true;
    }
    private void FinishRigWaits(string actor, RigWaitMode? mode, RigAnimationEnd ending)
    {
        if (!Rigs.TryGetValue(actor,out var rig)) return;
        var state=rig.Sequence;
        while (true)
        {
            int clip = mode == RigWaitMode.Blend ? -1 : state.ClipWait, blend = mode == RigWaitMode.Clip ? -1 : state.BlendWait;
            int slot = clip < 0 ? blend : blend < 0 || _rigWaits[clip].Sequence < _rigWaits[blend].Sequence ? clip : blend;
            if (slot < 0) return;
            var wait = _rigWaits[slot];
            CancelRigWait(wait.Receipt); _rigCompletions.Enqueue((wait.Receipt, wait.Completed, ending));
        }
    }
    private void NotifyRigCompletions()
    {
        if (_notifyingRigs || _selectingRig) return; _notifyingRigs = true;
        try { while (_rigCompletions.TryDequeue(out var item)) item.Completed(item.Receipt, item.Ending); }
        finally { _notifyingRigs = false; }
    }
}
