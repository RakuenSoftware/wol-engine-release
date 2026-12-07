using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Wol.Engine.Combat;

public enum SequencePhase : byte { Idle, Prepared, Playing, Complete }

/// <summary>Owns ordered action storage and waits for the current action's exact playback receipt.</summary>
public sealed class CommandSequence<TAction> where TAction : struct
{
    private List<TAction> _actions;
    private int _index = -1;
    public SequencePhase Phase { get; private set; }
    public long Requested { get; private set; }
    public long Completed { get; private set; }
    public int Count => _actions.Count;
    public int Index => _index;
    public bool AwaitingPlayback => Completed != Requested;
    public CommandSequence(int capacity = 32)
    {
        if (capacity < 0 || capacity > CommandExecutor<object, TAction>.MaximumSteps) throw new ArgumentOutOfRangeException(nameof(capacity));
        _actions = new(capacity);
    }
    public Span<TAction> Preparation
    {
        get
        {
            if (Phase != SequencePhase.Prepared) throw new InvalidOperationException("Only a prepared sequence can be calculated.");
            return CollectionsMarshal.AsSpan(_actions);
        }
    }

    public ref readonly TAction Current
    {
        get
        {
            if (Phase != SequencePhase.Playing) throw new InvalidOperationException("No action is playing.");
            return ref CollectionsMarshal.AsSpan(_actions)[_index];
        }
    }

    /// <summary>The playing plan's action at <paramref name="index"/> (any position, for a presentation that reads ahead).</summary>
    public ref readonly TAction Planned(int index)
    {
        if (Phase != SequencePhase.Playing) throw new InvalidOperationException("No action is playing.");
        if ((uint)index >= (uint)_actions.Count) throw new ArgumentOutOfRangeException(nameof(index));
        return ref CollectionsMarshal.AsSpan(_actions)[index];
    }

    public void Begin(ref List<TAction> producer)
    {
        ArgumentNullException.ThrowIfNull(producer);
        if (Phase is not (SequencePhase.Idle or SequencePhase.Complete) || AwaitingPlayback) throw new InvalidOperationException("A sequence is already active.");
        if (producer.Count > CommandExecutor<object, TAction>.MaximumSteps) throw new ArgumentException("The plan exceeds its action limit.", nameof(producer));
        var spare = _actions; _actions = producer; producer = spare; producer.Clear();
        _index = -1;
        Phase = SequencePhase.Prepared;
    }

    /// <summary>Append a calculated presentation operation while preparation still owns the sequence.</summary>
    public void AppendPrepared(in TAction action)
    {
        if (Phase!=SequencePhase.Prepared) throw new InvalidOperationException("Only a prepared sequence accepts an additional operation.");
        if (_actions.Count==CommandExecutor<object,TAction>.MaximumSteps) throw new InvalidOperationException("The plan exceeds its action limit.");
        _actions.Add(action);
    }

    public bool Advance()
    {
        if (Phase == SequencePhase.Complete || AwaitingPlayback) return false;
        if (Phase is not (SequencePhase.Prepared or SequencePhase.Playing)) throw new InvalidOperationException("The sequence has not begun.");
        _index++;
        if (_index == _actions.Count) { Phase = SequencePhase.Complete; return false; }
        Requested = checked(Requested + 1);
        Phase = SequencePhase.Playing;
        return true;
    }

    public bool Acknowledge(long receipt)
    {
        if (!AwaitingPlayback || receipt != Requested) return false;
        Completed = receipt;
        return true;
    }
}
