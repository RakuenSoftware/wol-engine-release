using System;

namespace Wol.Engine.Combat;

public enum CommandPhase : byte
{
    Idle,
    BeforeAction,
    Committed,
    Executing,
    Executed,
    Cancelled,
    Resolved,
    Failed,
}

public readonly record struct CommandResult(bool Succeeded, string? Error = null)
{
    public static readonly CommandResult Success = new(true);
}

/// <summary>One authored operation. Conditions read the same live state as its command.</summary>
public readonly record struct CommandStep<TWorld, TCommand>(TCommand Command, Predicate<TWorld>? When = null)
    where TWorld : class
    where TCommand : struct;

/// <summary>Game rules mutate their typed world and the actual actors referenced by a command.</summary>
public interface ICombatRules<TWorld, TCommand>
    where TWorld : class
    where TCommand : struct
{
    CommandResult Execute(TWorld world, in TCommand command, CommandExecutor<TWorld, TCommand> executor);
}

/// <summary>Single-threaded command ownership. Requests and results are values; game state is never copied.</summary>
public sealed partial class CommandExecutor<TWorld, TCommand>
    where TWorld : class
    where TCommand : struct
{
    public const int MaximumSteps = 256;
    private readonly ICombatRules<TWorld, TCommand> _rules;
    private TCommand _command;
    private bool _executing, _cancelled, _finished = true;
    private int _remaining;

    public long Serial { get; private set; }
    public CommandPhase Phase { get; private set; }
    public string? Error { get; private set; }
    public bool HasPending => Phase == CommandPhase.BeforeAction;
    public ref readonly TCommand CurrentCommand
    {
        get
        {
            if (_finished) throw new InvalidOperationException("No staged command is owned.");
            return ref _command;
        }
    }

    public CommandExecutor(ICombatRules<TWorld, TCommand> rules)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
    }

    public long Stage(in TCommand command)
    {
        if (_executing || !_finished)
            throw new InvalidOperationException("The current command has not finished.");
        Serial = checked(Serial + 1);
        _command = command;
        _cancelled = false; _finished = false;
        Error = null;
        Phase = CommandPhase.BeforeAction;
        return Serial;
    }

    public void CommitPending()
    {
        if (Phase != CommandPhase.BeforeAction) throw new InvalidOperationException("No command awaits commitment.");
        Phase = _cancelled ? CommandPhase.Cancelled : CommandPhase.Committed;
    }

    public bool InterruptPending()
    {
        if (Phase != CommandPhase.BeforeAction || _cancelled) return false;
        _cancelled = true;
        return true;
    }

    public CommandResult Execute(TWorld world)
    {
        if (Phase == CommandPhase.Cancelled) return CommandResult.Success;
        if (Phase != CommandPhase.Committed) return new(false, "Combat execution requires a committed command.");
        Phase = CommandPhase.Executing;
        try
        {
            var result = ExecuteImmediate(world, in _command);
            Error = result.Error;
            Phase = result.Succeeded ? CommandPhase.Executed : CommandPhase.Failed;
            return result;
        }
        catch
        {
            Phase = CommandPhase.Failed;
            throw;
        }
    }

    /// <summary>Resolve an operation whose surrounding event already owns its request lifecycle.</summary>
    public CommandResult ExecuteImmediate(TWorld world, in TCommand command)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_executing) return new(false, "A combat command is already executing.");
        _executing = true;
        _remaining = MaximumSteps;
        try { return _rules.Execute(world, in command, this); }
        finally { _executing = false; }
    }

    /// <summary>Run one child operation in the current composition without creating a temporary step array.</summary>
    public CommandResult ExecuteChild(TWorld world,in TCommand command)
    {
        if (!_executing) return ExecuteImmediate(world,in command);
        if (--_remaining<0) return new(false,"Combat command sequence budget exceeded.");
        return _rules.Execute(world,in command,this);
    }

    /// <summary>Execute an ordered composition; nested compositions share the same bounded budget.</summary>
    public CommandResult ExecuteSteps(TWorld world, ReadOnlySpan<CommandStep<TWorld, TCommand>> steps)
    {
        ArgumentNullException.ThrowIfNull(world);
        bool ownsExecution = !_executing;
        if (ownsExecution) { _executing = true; _remaining = MaximumSteps; }
        try
        {
            foreach (ref readonly var step in steps)
            {
                if (step.When != null && !step.When(world)) continue;
                var command = step.Command;
                var result = ExecuteChild(world, in command);
                if (!result.Succeeded) return result;
            }
            return CommandResult.Success;
        }
        finally { if (ownsExecution) _executing = false; }
    }

    public void Finish()
    {
        if (_finished || Phase is not (CommandPhase.Executed or CommandPhase.Cancelled or CommandPhase.Failed))
            throw new InvalidOperationException("Only an executed, cancelled or failed command can finish once.");
        if (Phase != CommandPhase.Failed) Phase = _cancelled ? CommandPhase.Cancelled : CommandPhase.Resolved;
        _command = default; _finished = true;
    }
}
