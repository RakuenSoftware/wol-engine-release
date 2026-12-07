using System;
using System.Threading;
using System.Collections.Generic;

namespace Wol.Engine.Flow;

public interface IFlowControl
{
    long Tick { get; }
    void Invalidate(int slot);
    void Changed(int slot);
    int Signal(int signal);
}

public interface IFlowControl<TWorld> : IFlowControl where TWorld : class
{
    bool Complete(in PresentationReceipt receipt);
    bool Complete<TResult>(in PresentationReceipt receipt, in TResult result, FlowResultEffect<TWorld, TResult> apply) where TResult : struct;
}

public enum FlowStatus : byte { Idle, Running, Delayed, AwaitingSignal, AwaitingPresentation, Complete, Cancelled, Faulted }

/// <summary>Routes completion directly to its owner; old scene and cancelled receipts cannot match.</summary>
public readonly record struct PresentationReceipt(long Runtime, int Slot, long Sequence, int Command = 0)
{
    internal static long IssuerSequence;
    public bool Awaited => Command >= 0;
    public bool Equals(PresentationReceipt other)=>Runtime==other.Runtime && Slot==other.Slot && Sequence==other.Sequence && Command==other.Command;
    public override int GetHashCode()=>unchecked(((Runtime.GetHashCode()*397^Slot)*397^Sequence.GetHashCode())*397^Command);
}

public delegate void FlowResultEffect<TWorld, TResult>(TWorld world, in TResult result) where TWorld : class where TResult : struct;

public interface IFlowPresentation<TPresentation> where TPresentation : struct
{
    void Present(in PresentationReceipt receipt, in TPresentation command);
    void Cancel(in PresentationReceipt receipt);
}

/// <summary>Single-threaded shared event execution over the actual game world.</summary>
public sealed class FlowRuntime<TWorld, TPresentation> : IFlowControl<TWorld> where TWorld : class where TPresentation : struct
{
    private sealed class Cursor(FlowProgram<TWorld, TPresentation> program)
    {
        public readonly FlowProgram<TWorld, TPresentation> Program = program;
        public FlowStatus Status;
        public int Instruction, HeapIndex = -1;
        public long Sequence, Deadline;
        public long OwnerDelayDeadline=-1, IndependentDelayDeadline=-1;
        public bool Queued, Issuing, Retiring, Suspended, LifecycleBusy, HasRun, Dirty, Completing;
        public long RemainingDelay = -1;
        public readonly ulong[] Pending = new ulong[(program.MaximumPresentationCount + 63) / 64];
        public int PendingCount;
        public int WaitingSignal = -1, PreviousWaiter = -1, NextWaiter = -1;
        public int Meter = -1;
    }

    private readonly long _identity = Interlocked.Increment(ref PresentationReceipt.IssuerSequence);
    private readonly Cursor[] _cursors;
    private readonly int[] _runnable, _sleepers, _dirty, _clockObservers;
    private readonly int[] _signalHeads, _signalTails;
    private readonly IFlowPresentation<TPresentation> _presentation;
    private readonly Dictionary<string, int[]> _actionStarts = new(StringComparer.Ordinal);
    // Instruction budget per group: the tick it was last opened, instructions counted and the limit reached so far.
    private readonly long[] _meterTick;
    private readonly int[] _meterUsed, _meterLimit;
    private int _queueRead, _queueWrite, _queueCount, _sleepCount, _dirtyRead, _dirtyWrite, _dirtyCount;
    private bool _pumping;
    private int _bindingDepth;
    public int ProgramCount => _cursors.Length;
    public TWorld World { get; }
    public long Tick { get; private set; }
    public const int InstructionsPerDrain = 65536;

    public FlowRuntime(TWorld world, ReadOnlySpan<FlowProgram<TWorld, TPresentation>> programs, IFlowPresentation<TPresentation> presentation, ReadOnlySpan<int> clockObservers = default)
    {
        ArgumentNullException.ThrowIfNull(world); ArgumentNullException.ThrowIfNull(presentation);
        for (int index = 0; index < clockObservers.Length; index++)
        {
            if ((uint)clockObservers[index] >= programs.Length) throw new ArgumentOutOfRangeException(nameof(clockObservers));
            for (int previous = 0; previous < index; previous++) if (clockObservers[previous] == clockObservers[index]) throw new ArgumentException("A clock observer is registered twice.", nameof(clockObservers));
        }
        _clockObservers = clockObservers.ToArray();
        World = world; _presentation = presentation;
        _cursors = new Cursor[programs.Length]; _runnable = new int[programs.Length]; _sleepers = new int[programs.Length]; _dirty = new int[programs.Length];
        int signalCount = 0;
        for (int i = 0; i < programs.Length; i++)
        {
            _cursors[i] = new(programs[i] ?? throw new ArgumentException("A program is missing.", nameof(programs)));
            signalCount = Math.Max(signalCount, programs[i].SignalCount);
        }
        var groups = new Dictionary<int, (int Index, FlowInstructionBudget Budget)>();
        for (int i = 0; i < programs.Length; i++)
            if (programs[i].Budget is { } budget)
            {
                if (!groups.TryGetValue(budget.Group, out var group)) { group = (groups.Count, budget); groups.Add(budget.Group, group); }
                else if (group.Budget != budget) throw new ArgumentException("Programs of one instruction budget group disagree on its limits.", nameof(programs));
                _cursors[i].Meter = group.Index;
            }
        _meterTick = new long[groups.Count]; _meterUsed = new int[groups.Count]; _meterLimit = new int[groups.Count];
        Array.Fill(_meterTick, -1);
        _signalHeads = new int[signalCount]; _signalTails = new int[signalCount];
        Array.Fill(_signalHeads, -1); Array.Fill(_signalTails, -1);
        for (int slot = 0; slot < _cursors.Length; slot++) if (_cursors[slot].Program.Lifecycle?.AutoStart == true) Invalidate(slot);
        var actions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int slot = 0; slot < programs.Length; slot++)
            if (programs[slot].StartAction is { } action)
            {
                if (!actions.TryGetValue(action, out var slots)) { slots = new(); actions.Add(action, slots); }
                slots.Add(slot);
            }
        foreach (var action in actions) _actionStarts.Add(action.Key, action.Value.ToArray());
    }

    public FlowStatus Status(int slot) => _cursors[slot].Status;
    public int Instruction(int slot) => _cursors[slot].Instruction;
    public bool IsSuspended(int slot) => _cursors[slot].Suspended;

    public int StartAction(string action)
    {
        if (!_actionStarts.TryGetValue(action, out var slots)) return 0;
        int started = 0; foreach (int slot in slots) if (Start(slot)) started++; return started;
    }

    public bool Suspend(int slot)
    {
        var cursor = _cursors[slot];
        if (cursor.Suspended || cursor.Status is FlowStatus.Idle or FlowStatus.Complete or FlowStatus.Cancelled or FlowStatus.Faulted) return false;
        cursor.Suspended = true;
        if (cursor.OwnerDelayDeadline>=0)
        {
            cursor.RemainingDelay=Math.Max(0,cursor.OwnerDelayDeadline-Tick); cursor.OwnerDelayDeadline=-1; ScheduleSleeper(slot);
        }
        return true;
    }

    public bool Resume(int slot)
    {
        var cursor = _cursors[slot];
        if (!cursor.Suspended) return false;
        cursor.Suspended = false;
        if (cursor.RemainingDelay >= 0)
        {
            if (cursor.RemainingDelay>0) cursor.OwnerDelayDeadline=checked(Tick+cursor.RemainingDelay);
            cursor.RemainingDelay = -1;
            ScheduleSleeper(slot);
            if (cursor.PendingCount==0 && cursor.HeapIndex<0) { cursor.Status=FlowStatus.Running; Enqueue(slot); }
        }
        else if (cursor.Status == FlowStatus.Running) Enqueue(slot);
        return true;
    }

    public void Changed(int slot)
    {
        Invalidate(slot);
        if (_cursors[slot].Program.StateSignal is { } signal) Signal(signal);
    }

    public void Invalidate(int slot)
    {
        var cursor = _cursors[slot];
        if (cursor.Program.Lifecycle == null || cursor.Dirty) return;
        cursor.Dirty = true; _dirty[_dirtyWrite] = slot; _dirtyWrite = (_dirtyWrite + 1) % _dirty.Length; _dirtyCount++;
    }

    public bool Start(int slot)
    {
        var cursor = _cursors[slot]; var lifecycle = cursor.Program.Lifecycle;
        if (cursor.Retiring || cursor.Issuing || cursor.LifecycleBusy || cursor.Status is not (FlowStatus.Idle or FlowStatus.Complete or FlowStatus.Cancelled)) return false;
        _bindingDepth++;
        try
        {
            if (lifecycle != null && (cursor.HasRun && !lifecycle.Repeatable || lifecycle.Eligible != null && !lifecycle.Eligible(World))) return false;
            cursor.Instruction = 0; cursor.Status = FlowStatus.Running; cursor.Suspended = false; cursor.RemainingDelay = cursor.OwnerDelayDeadline = cursor.IndependentDelayDeadline = -1; cursor.HasRun = true;
            cursor.LifecycleBusy = true;
            try { lifecycle?.Enter?.Invoke(World); }
            catch { cursor.Status = FlowStatus.Faulted; throw; }
            finally { cursor.LifecycleBusy = false; }
            if (lifecycle?.Paused?.Invoke(World) == true) Suspend(slot);
            Enqueue(slot); return true;
        }
        finally { _bindingDepth--; }

    }

    public bool Complete(in PresentationReceipt receipt)
    {
        if (receipt.Runtime != _identity || (uint)receipt.Slot >= _cursors.Length) return false;
        var cursor = _cursors[receipt.Slot];
        if (cursor.Completing || cursor.Status != FlowStatus.AwaitingPresentation || cursor.Sequence != receipt.Sequence || (uint)receipt.Command >= cursor.Program.MaximumPresentationCount) return false;
        int index = receipt.Command >> 6; ulong mask = 1UL << (receipt.Command & 63);
        if ((cursor.Pending[index] & mask) == 0) return false;
        cursor.Pending[index] &= ~mask; cursor.PendingCount--;
        if (cursor.PendingCount == 0 && !cursor.Issuing && cursor.HeapIndex < 0 && cursor.RemainingDelay < 0) { cursor.Status = FlowStatus.Running; Enqueue(receipt.Slot); }
        return true;
    }

    /// <summary>Validate ownership before applying a typed result to the actual world. Failed bindings retain prior writes and retire their outstanding siblings.</summary>
    public bool Complete<TResult>(in PresentationReceipt receipt, in TResult result, FlowResultEffect<TWorld, TResult> apply) where TResult : struct
    {
        ArgumentNullException.ThrowIfNull(apply);
        if (receipt.Runtime != _identity || (uint)receipt.Slot >= _cursors.Length) return false;
        var cursor = _cursors[receipt.Slot];
        if (cursor.Completing || cursor.Status != FlowStatus.AwaitingPresentation || cursor.Sequence != receipt.Sequence || (uint)receipt.Command >= cursor.Program.MaximumPresentationCount) return false;
        int index = receipt.Command >> 6; ulong mask = 1UL << (receipt.Command & 63);
        if ((cursor.Pending[index] & mask) == 0) return false;
        _bindingDepth++; cursor.Completing = true;
        try { apply(World, result); }
        catch
        {
            try { if (cursor.Status is not (FlowStatus.Complete or FlowStatus.Cancelled or FlowStatus.Faulted)) Finish(receipt.Slot, FlowEndReason.Faulted); }
            finally { cursor.Status = FlowStatus.Faulted; }
            throw;
        }
        finally { cursor.Completing = false; _bindingDepth--; }
        return Complete(receipt);
    }

    public bool Cancel(int slot, FlowEndReason reason = default)
    {
        if (reason.Name == null) reason = FlowEndReason.Cancelled;
        var cursor = _cursors[slot];
        if (cursor.Status is FlowStatus.Idle or FlowStatus.Complete or FlowStatus.Cancelled or FlowStatus.Faulted) return false;
        if (cursor.Retiring) return false;
        _bindingDepth++;
        try
        {
            cursor.Status = FlowStatus.Cancelled; cursor.Suspended = false; cursor.RemainingDelay = -1; cursor.Retiring = true;
            Exception? failure = null;
            try { RetireWaits(slot); }
            catch (Exception error) { failure=error; }
            finally { cursor.Retiring = false; }
            try { Finish(slot,reason); }
            catch (Exception error) { failure ??= error; }
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return true;
        }
        finally { _bindingDepth--; }

    }

    /// <summary>Release the exact native subscriptions owned by this cursor, before cancellation or an interrupt jump.</summary>
    private void RetireWaits(int slot)
    {
        var cursor=_cursors[slot];
        if (cursor.HeapIndex>=0) RemoveSleeper(cursor.HeapIndex);
        if (cursor.WaitingSignal>=0) RemoveWaiter(slot);
        cursor.RemainingDelay=-1;
        cursor.OwnerDelayDeadline=cursor.IndependentDelayDeadline=-1;
        Exception? failure=null;
        for (int index=0;index<cursor.Pending.Length;index++)
        {
            ulong bits=cursor.Pending[index]; cursor.Pending[index]=0;
            while (bits!=0)
            {
                int bit=System.Numerics.BitOperations.TrailingZeroCount(bits); bits&=bits-1;
                try { _presentation.Cancel(new(_identity,slot,cursor.Sequence,index*64+bit)); }
                catch (Exception error) { failure??=error; }
            }
        }
        cursor.PendingCount=0;
        if (failure!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void Interrupt(int slot,in FlowInterrupt<TWorld> interrupt)
    {
        var cursor=_cursors[slot]; cursor.Status=FlowStatus.Running; cursor.Retiring=true;
        try
        {
            RetireWaits(slot); interrupt.Apply?.Invoke(World);
            cursor.Instruction=interrupt.Destination; cursor.Suspended=false;
        }
        catch
        {
            cursor.Retiring=false;
            try { Finish(slot,FlowEndReason.Faulted); }
            finally { cursor.Status=FlowStatus.Faulted; }
            throw;
        }
        finally { cursor.Retiring=false; }
        Enqueue(slot);
    }

    /// <summary>Signals are delivered to currently waiting events, with no replay or copied input state.</summary>
    public int Signal(int signal)
    {
        if (signal < 0) throw new ArgumentOutOfRangeException(nameof(signal));
        if (signal >= _signalHeads.Length) return 0;
        int resumed = 0;
        while (_signalHeads[signal] >= 0)
        {
            int slot = _signalHeads[signal]; var cursor = _cursors[slot]; RemoveWaiter(slot);
            cursor.Status = FlowStatus.Running; Enqueue(slot); resumed++;
        }
        return resumed;
    }

    /// <summary>One original game tick. Rendering frequency does not advance this clock.</summary>
    public void AdvanceTick()
    {
        if (_pumping || _bindingDepth != 0) throw new InvalidOperationException("The event clock cannot advance inside an event binding.");
        Tick = checked(Tick + 1);
        foreach (int slot in _clockObservers) Changed(slot);
        while (_sleepCount != 0 && _cursors[_sleepers[0]].Deadline <= Tick)
        {
            int slot = _sleepers[0]; RemoveSleeper(0);
            var cursor=_cursors[slot];
            if (cursor.OwnerDelayDeadline<=Tick) cursor.OwnerDelayDeadline=-1;
            if (cursor.IndependentDelayDeadline<=Tick) cursor.IndependentDelayDeadline=-1;
            ScheduleSleeper(slot);
            if (cursor.HeapIndex<0 && cursor.RemainingDelay<0 && cursor.PendingCount==0) { cursor.Status=FlowStatus.Running; Enqueue(slot); }
        }
        Drain();
    }

    public void Drain()
    {
        if (_pumping || _bindingDepth != 0) throw new InvalidOperationException("Event execution cannot be re-entered.");
        _pumping = true;
        int remaining = InstructionsPerDrain;
        try
        {
            while (_queueCount != 0 || _dirtyCount != 0)
            {
                Reconcile(ref remaining);
                if (_queueCount == 0) continue;
                int slot = _runnable[_queueRead]; _queueRead = (_queueRead + 1) % _runnable.Length; _queueCount--;
                var cursor = _cursors[slot]; cursor.Queued = false;
                if (cursor.Meter >= 0 && cursor.Status == FlowStatus.Running && !cursor.Suspended && _meterTick[cursor.Meter] == Tick &&
                    _meterUsed[cursor.Meter] >= Math.Min(_meterLimit[cursor.Meter], cursor.Program.Budget!.Value.Maximum))
                {
                    // Its group spent this tick's budget: the cursor starts again on the next tick.
                    cursor.Status = FlowStatus.Delayed; cursor.OwnerDelayDeadline = checked(Tick + 1); ScheduleSleeper(slot); continue;
                }
                try
                {
                    while (cursor.Status == FlowStatus.Running && !cursor.Suspended)
                    {
                        if (--remaining < 0) throw new InvalidOperationException($"Event instruction budget exceeded at program {slot}, instruction {cursor.Instruction}.");
                        if (cursor.Instruction == cursor.Program.Length) { Finish(slot, FlowEndReason.Complete); break; }
                        ref readonly var instruction = ref cursor.Program[cursor.Instruction++];
                        switch (instruction.Operation)
                        {
                            case FlowOperation.Effect: instruction.Effect!(World); break;
                            case FlowOperation.Branch: if (!instruction.Condition!(World)) cursor.Instruction = instruction.Operand; break;
                            case FlowOperation.Jump: cursor.Instruction = instruction.Operand; break;
                            case FlowOperation.Delay:
                                long ticks = instruction.Ticks?.Invoke(World) ?? instruction.Operand;
                                if (ticks < 0) throw new InvalidOperationException("An event delay cannot be negative.");
                                if (ticks == 0) break;
                                cursor.Status = FlowStatus.Delayed;
                                if (instruction.PauseWithOwner) cursor.OwnerDelayDeadline=checked(Tick+ticks); else cursor.IndependentDelayDeadline=checked(Tick+ticks);
                                ScheduleSleeper(slot); break;
                            case FlowOperation.Signal:
                                cursor.Status = FlowStatus.AwaitingSignal; cursor.WaitingSignal = instruction.Operand;
                                cursor.PreviousWaiter = _signalTails[instruction.Operand]; cursor.NextWaiter = -1;
                                if (cursor.PreviousWaiter < 0) _signalHeads[instruction.Operand] = slot;
                                else _cursors[cursor.PreviousWaiter].NextWaiter = slot;
                                _signalTails[instruction.Operand] = slot; break;
                            case FlowOperation.Present:
                                var command = instruction.Presentation!(World);
                                cursor.Sequence = checked(cursor.Sequence + 1); cursor.Status = FlowStatus.AwaitingPresentation;
                                cursor.Pending[0] = 1; cursor.PendingCount = 1; cursor.Issuing = true;
                                try { _presentation.Present(new(_identity, slot, cursor.Sequence), in command); }
                                finally { cursor.Issuing = false; }
                                if (cursor.PendingCount == 0 && cursor.Status == FlowStatus.AwaitingPresentation) cursor.Status = FlowStatus.Running;
                                break;
                            case FlowOperation.PresentBatch:
                                cursor.Sequence = checked(cursor.Sequence + 1); cursor.Status = FlowStatus.AwaitingPresentation; cursor.Issuing = true;
                                long ownerDelay=0,independentDelay=0;
                                try
                                {
                                    var batch = instruction.Presentations!;
                                    for (int index = 0; index < batch.Count && cursor.Status == FlowStatus.AwaitingPresentation; index++)
                                    {
                                        ref readonly var binding = ref batch[index];
                                        if (binding.Delay is { } delay)
                                        {
                                            long duration = delay(World); if (duration < 0) throw new InvalidOperationException("A grouped event delay cannot be negative.");
                                            if (binding.PauseWithOwner) ownerDelay=Math.Max(ownerDelay,duration); else independentDelay=Math.Max(independentDelay,duration); continue;
                                        }
                                        var value = binding.Value!(World);
                                        if (binding.Await) { cursor.Pending[index >> 6] |= 1UL << (index & 63); cursor.PendingCount++; }
                                        _presentation.Present(new(_identity, slot, cursor.Sequence, binding.Await ? index : -1), in value);
                                    }
                                }
                                finally { cursor.Issuing = false; }
                                if (cursor.Status == FlowStatus.AwaitingPresentation)
                                {
                                    if (ownerDelay!=0 || independentDelay!=0)
                                    {
                                        if (ownerDelay!=0) { if (cursor.Suspended) cursor.RemainingDelay=ownerDelay; else cursor.OwnerDelayDeadline=checked(Tick+ownerDelay); }
                                        if (independentDelay!=0) cursor.IndependentDelayDeadline=checked(Tick+independentDelay);
                                        ScheduleSleeper(slot);
                                    }
                                    else if (cursor.PendingCount == 0) cursor.Status = FlowStatus.Running;
                                }
                                break;
                            case FlowOperation.End: Finish(slot, instruction.Ending); break;
                            case FlowOperation.Meter:
                            {
                                // One counted instruction of the group's budget; the group stops for this tick at its limit.
                                int meter = cursor.Meter; var budget = cursor.Program.Budget!.Value;
                                if (_meterTick[meter] != Tick) { _meterTick[meter] = Tick; _meterUsed[meter] = 0; _meterLimit[meter] = budget.PerTick; }
                                _meterLimit[meter] = (int)Math.Min((long)_meterLimit[meter] + instruction.Operand, int.MaxValue);
                                if (++_meterUsed[meter] >= Math.Min(_meterLimit[meter], budget.Maximum))
                                {
                                    cursor.Status = FlowStatus.Delayed; cursor.OwnerDelayDeadline = checked(Tick + 1); ScheduleSleeper(slot);
                                }
                                break;
                            }
                            default: throw new InvalidOperationException("Invalid event operation.");
                        }
                        Reconcile(ref remaining);
                    }
                }
                catch
                {
                    try { if (cursor.Status is not (FlowStatus.Complete or FlowStatus.Cancelled or FlowStatus.Faulted)) Finish(slot, FlowEndReason.Faulted); }
                    finally { cursor.Status = FlowStatus.Faulted; }
                    throw;
                }
            }
        }
        finally { _pumping = false; }
    }

    private void Finish(int slot, FlowEndReason reason)
    {
        var cursor = _cursors[slot];
        if (reason == FlowEndReason.Faulted && cursor.Status != FlowStatus.Cancelled)
        {
            Cancel(slot, reason);
            return;
        }
        if (cursor.Status != FlowStatus.Cancelled) cursor.Status = FlowStatus.Complete;
        cursor.LifecycleBusy = true;
        try
        {
            Exception? failure=null;
            try { cursor.Program.Lifecycle?.End?.Invoke(World, reason); }
            catch (Exception error) { failure=error; }
            if (cursor.Program.EndPresentations is { } cleanup) for (int index=0;index<cleanup.Count;index++)
            {
                try { var command=cleanup[index].Value!(World); _presentation.Present(new(_identity,slot,cursor.Sequence,-1),in command); }
                catch (Exception error) { failure ??= error; }
            }
            if (failure!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally { cursor.LifecycleBusy = false; }
    }

    private void Reconcile(ref int remaining)
    {
        while (_dirtyCount != 0)
        {
            if (--remaining < 0) throw new InvalidOperationException("Event lifecycle budget exceeded.");
            int slot = _dirty[_dirtyRead]; _dirtyRead = (_dirtyRead + 1) % _dirty.Length; _dirtyCount--;
            var cursor = _cursors[slot]; cursor.Dirty = false; var lifecycle = cursor.Program.Lifecycle!;
            if (cursor.LifecycleBusy || cursor.Retiring) { Invalidate(slot); continue; }
            if (cursor.Status is FlowStatus.Idle or FlowStatus.Complete or FlowStatus.Cancelled)
            {
                if (lifecycle.AutoStart) Start(slot);
            }
            else if (cursor.Status != FlowStatus.Faulted)
            {
                bool ended=false;
                foreach (ref readonly var ending in lifecycle.EndWhen.Span)
                    if (ending.When(World)) { Cancel(slot,ending.Reason); ended=true; break; }
                if (ended) continue;
                if (lifecycle.Sustain?.Invoke(World) == false) Cancel(slot);
                else if (lifecycle.Paused?.Invoke(World) == true) Suspend(slot);
                else
                {
                    foreach (ref readonly var interrupt in cursor.Program.Interrupts)
                        if (interrupt.When(World)) { Interrupt(slot,in interrupt); break; }
                    Resume(slot);
                }
            }
        }
    }

    private void Enqueue(int slot)
    {
        var cursor = _cursors[slot]; if (cursor.Queued || cursor.Suspended) return;
        _runnable[_queueWrite] = slot; _queueWrite = (_queueWrite + 1) % _runnable.Length; _queueCount++; cursor.Queued = true;
    }

    private void RemoveWaiter(int slot)
    {
        var cursor = _cursors[slot]; int signal = cursor.WaitingSignal;
        if (cursor.PreviousWaiter < 0) _signalHeads[signal] = cursor.NextWaiter;
        else _cursors[cursor.PreviousWaiter].NextWaiter = cursor.NextWaiter;
        if (cursor.NextWaiter < 0) _signalTails[signal] = cursor.PreviousWaiter;
        else _cursors[cursor.NextWaiter].PreviousWaiter = cursor.PreviousWaiter;
        cursor.WaitingSignal = cursor.PreviousWaiter = cursor.NextWaiter = -1;
    }

    /// <summary>One heap entry per cursor, addressing the next of its two source-clock deadlines.</summary>
    private void ScheduleSleeper(int slot)
    {
        var cursor=_cursors[slot];
        if (cursor.HeapIndex>=0) RemoveSleeper(cursor.HeapIndex);
        long owner=cursor.OwnerDelayDeadline,independent=cursor.IndependentDelayDeadline;
        if (owner<0 && independent<0) return;
        cursor.Deadline=owner<0?independent:independent<0?owner:Math.Min(owner,independent);
        cursor.HeapIndex=_sleepCount; _sleepers[_sleepCount++]=slot; SiftUp(cursor.HeapIndex);
    }

    private void RemoveSleeper(int index)
    {
        _cursors[_sleepers[index]].HeapIndex = -1;
        int last = --_sleepCount; if (last == index) return;
        int moved = _sleepers[last]; _sleepers[index] = moved; _cursors[moved].HeapIndex = index;
        index = SiftUp(index);
        while (index * 2 + 1 < _sleepCount)
        {
            int child = index * 2 + 1;
            if (child + 1 < _sleepCount && Earlier(_sleepers[child + 1], _sleepers[child])) child++;
            if (!Earlier(_sleepers[child], moved)) break;
            _sleepers[index] = _sleepers[child]; _cursors[_sleepers[index]].HeapIndex = index; index = child;
        }
        _sleepers[index] = moved; _cursors[moved].HeapIndex = index;
    }

    private int SiftUp(int index)
    {
        int slot = _sleepers[index];
        while (index != 0)
        {
            int parent = (index - 1) / 2; if (!Earlier(slot, _sleepers[parent])) break;
            _sleepers[index] = _sleepers[parent]; _cursors[_sleepers[index]].HeapIndex = index; index = parent;
        }
        _sleepers[index] = slot; _cursors[slot].HeapIndex = index; return index;
    }

    private bool Earlier(int first, int second) => _cursors[first].Deadline < _cursors[second].Deadline ||
        _cursors[first].Deadline == _cursors[second].Deadline && first < second;
}
