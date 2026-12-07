using System;

namespace Wol.Engine.Flow;

public enum FlowOperation : byte { Effect, Branch, Jump, Delay, Signal, Present, PresentBatch, End, Meter }
/// <summary>
/// A per-tick instruction budget shared by every program of one group. Each Meter instruction counts one source
/// instruction and raises the group's limit for the current tick by its operand; when the count reaches the limit (which
/// starts each tick at PerTick) or Maximum, the cursor stops for the rest of the tick and resumes on the next one.
/// </summary>
public readonly record struct FlowInstructionBudget(int Group, int PerTick, int Maximum);
public readonly record struct FlowInterrupt<TWorld>(Predicate<TWorld> When, Action<TWorld>? Apply, int Destination) where TWorld : class;

/// <summary>A load-time binding to concrete game state, never a runtime property path.</summary>
public readonly struct FlowInstruction<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    public FlowOperation Operation { get; }
    public int Operand { get; }
    public FlowEndReason Ending { get; }
    public Action<TWorld>? Effect { get; }
    public Func<TWorld, long>? Ticks { get; }
    public Predicate<TWorld>? Condition { get; }
    public Func<TWorld, TPresentation>? Presentation { get; }
    public FlowPresentationBatch<TWorld, TPresentation>? Presentations { get; }
    public bool PauseWithOwner { get; } = true;

    public FlowInstruction(Action<TWorld> effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        Operation = FlowOperation.Effect; Effect = effect;
    }

    public FlowInstruction(Predicate<TWorld> condition, int whenFalse)
    {
        ArgumentNullException.ThrowIfNull(condition);
        Operation = FlowOperation.Branch; Condition = condition; Operand = whenFalse;
    }

    public FlowInstruction(Func<TWorld, TPresentation> presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        Operation = FlowOperation.Present; Presentation = presentation;
    }

    public FlowInstruction(FlowPresentationBatch<TWorld, TPresentation> presentations)
    {
        ArgumentNullException.ThrowIfNull(presentations);
        Operation = FlowOperation.PresentBatch; Presentations = presentations;
    }

    public FlowInstruction(FlowOperation operation, Func<TWorld, long> ticks, bool pauseWithOwner=true)
    {
        if (operation != FlowOperation.Delay) throw new ArgumentException("Only a delay accepts a tick binding.", nameof(operation));
        ArgumentNullException.ThrowIfNull(ticks); Operation = operation; Ticks = ticks; PauseWithOwner=pauseWithOwner;
    }

    public FlowInstruction(FlowEndReason ending)
    {
        if (string.IsNullOrEmpty(ending.Name)) throw new ArgumentException("An event ending needs a name.", nameof(ending));
        Operation = FlowOperation.End; Ending = ending;
    }

    public FlowInstruction(FlowOperation operation, int operand = 0)
    {
        if (operation is not (FlowOperation.Jump or FlowOperation.Delay or FlowOperation.Signal or FlowOperation.End or FlowOperation.Meter))
            throw new ArgumentException("This operation requires a typed binding.", nameof(operation));
        if (operand < 0) throw new ArgumentOutOfRangeException(nameof(operand));
        if (operation == FlowOperation.End && operand != 0) throw new ArgumentOutOfRangeException(nameof(operand));
        Operation = operation; Operand = operand; Ending = FlowEndReason.Complete;
    }
}

/// <summary>Immutable shared instructions. Only execution cursors change while a scene runs.</summary>
public sealed partial class FlowProgram<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    private readonly FlowInstruction<TWorld, TPresentation>[] _instructions;
    private readonly FlowInterrupt<TWorld>[] _interrupts;
    public ReadOnlySpan<FlowInterrupt<TWorld>> Interrupts => _interrupts;
    public int Length => _instructions.Length;
    public int SignalCount { get; }
    public int? StateSignal { get; }
    public FlowLifecycle<TWorld>? Lifecycle { get; }
    public FlowPresentationBatch<TWorld, TPresentation>? EndPresentations { get; }
    public string? StartAction { get; }
    public int MaximumPresentationCount { get; } = 1;
    public FlowInstructionBudget? Budget { get; }
    public ref readonly FlowInstruction<TWorld, TPresentation> this[int index] => ref _instructions[index];

    public FlowProgram(ReadOnlySpan<FlowInstruction<TWorld, TPresentation>> instructions, int signalCount = 0, FlowLifecycle<TWorld>? lifecycle = null, int? stateSignal = null, string? startAction = null, FlowPresentationBatch<TWorld, TPresentation>? endPresentations = null, ReadOnlySpan<FlowInterrupt<TWorld>> interrupts = default, FlowInstructionBudget? budget = null)
    {
        if (instructions.Length == 0) throw new ArgumentException("An event needs instructions.", nameof(instructions));
        if (signalCount < 0) throw new ArgumentOutOfRangeException(nameof(signalCount));
        if (startAction != null && string.IsNullOrWhiteSpace(startAction)) throw new ArgumentException("A start action requires an identity.", nameof(startAction));
        // Programs own their instructions at load time; never copy them during execution.
        if (stateSignal.HasValue && (stateSignal < 0 || stateSignal >= signalCount)) throw new ArgumentOutOfRangeException(nameof(stateSignal));
        _instructions = instructions.ToArray(); SignalCount = signalCount; Lifecycle = lifecycle; StateSignal = stateSignal; StartAction = startAction;
        if (endPresentations != null) for (int index=0;index<endPresentations.Count;index++)
            if (endPresentations[index].Await || endPresentations[index].Delay != null) throw new ArgumentException("An event's retirement cannot retain an awaited instruction.", nameof(endPresentations));
        EndPresentations = endPresentations;
        if (!interrupts.IsEmpty && lifecycle==null) throw new ArgumentException("Interrupts require an owned lifecycle.",nameof(interrupts));
        foreach (ref readonly var interrupt in interrupts)
            if (interrupt.When==null || (uint)interrupt.Destination>=instructions.Length) throw new ArgumentException("An interrupt leaves its program or has no bound condition.",nameof(interrupts));
        _interrupts=interrupts.ToArray();
        if (budget is { } limits && (limits.Group < 0 || limits.PerTick < 1 || limits.Maximum < 1)) throw new ArgumentOutOfRangeException(nameof(budget));
        Budget = budget;
        foreach (ref readonly var instruction in instructions)
        {
            if (instruction.Operation == FlowOperation.PresentBatch) MaximumPresentationCount = Math.Max(MaximumPresentationCount, instruction.Presentations?.Count ?? throw new ArgumentException("Missing presentation batch."));
            if (instruction.Operation == FlowOperation.Effect && instruction.Effect == null || instruction.Operation == FlowOperation.Branch && instruction.Condition == null || instruction.Operation == FlowOperation.Present && instruction.Presentation == null)
                throw new ArgumentException("An event instruction has no typed binding.", nameof(instructions));
            if (instruction.Operation is FlowOperation.Jump or FlowOperation.Branch && instruction.Operand >= instructions.Length)
                throw new ArgumentException("An event branch leaves its program.", nameof(instructions));
            if (instruction.Operation == FlowOperation.Meter && budget == null)
                throw new ArgumentException("A metered instruction needs its program's instruction budget.", nameof(instructions));
            if (instruction.Operation == FlowOperation.Signal && instruction.Operand >= signalCount)
                throw new ArgumentException("An event waits for an undeclared signal.", nameof(instructions));
        }
    }
}
