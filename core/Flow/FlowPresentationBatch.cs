using System;

namespace Wol.Engine.Flow;

public enum FlowDelayClock : byte { Owner, Independent }

public readonly struct FlowPresentationBinding<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    public Func<TWorld, TPresentation>? Value { get; }
    public Func<TWorld, long>? Delay { get; }
    public bool Await { get; }
    public bool PauseWithOwner { get; } = true;
    public FlowPresentationBinding(Func<TWorld, TPresentation> value, bool awaitCommand) { ArgumentNullException.ThrowIfNull(value); Value = value; Await = awaitCommand; }
    public FlowPresentationBinding(Func<TWorld, long> delay, FlowDelayClock clock=FlowDelayClock.Owner)
    {
        ArgumentNullException.ThrowIfNull(delay); Delay=delay; Await=true;
        PauseWithOwner=clock switch { FlowDelayClock.Owner=>true,FlowDelayClock.Independent=>false,_=>throw new ArgumentOutOfRangeException(nameof(clock)) };
    }
}

/// <summary>Commands authored on one transition begin together; only explicitly awaited receipts gate its continuation.</summary>
public sealed class FlowPresentationBatch<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    private readonly FlowPresentationBinding<TWorld, TPresentation>[] _commands;
    public int Count => _commands.Length;
    public ref readonly FlowPresentationBinding<TWorld, TPresentation> this[int index] => ref _commands[index];
    public FlowPresentationBatch(ReadOnlySpan<FlowPresentationBinding<TWorld, TPresentation>> commands)
    {
        if (commands.Length is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(commands));
        foreach (var command in commands) if ((command.Value == null) == (command.Delay == null)) throw new ArgumentException("A batch entry needs exactly one typed presentation or delay binding.", nameof(commands));
        _commands = commands.ToArray();
    }
}
