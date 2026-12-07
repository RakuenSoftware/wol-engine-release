using System;

namespace Wol.Engine.Flow;

public readonly record struct FlowEndReason(string Name)
{
    public static readonly FlowEndReason Complete = new("complete"), Cancelled = new("cancelled"), Faulted = new("faulted");
}

public readonly record struct FlowEndCondition<TWorld>(Predicate<TWorld> When, FlowEndReason Reason) where TWorld : class;

/// <summary>Eligibility, ownership and suspension policy compiled for one event.</summary>
public sealed record FlowLifecycle<TWorld> where TWorld : class
{
    public bool AutoStart { get; init; }
    public bool Repeatable { get; init; }
    public Predicate<TWorld>? Eligible { get; init; }
    public Predicate<TWorld>? Sustain { get; init; }
    public Predicate<TWorld>? Paused { get; init; }
    public Action<TWorld>? Enter { get; init; }
    public Action<TWorld, FlowEndReason>? End { get; init; }
    public ReadOnlyMemory<FlowEndCondition<TWorld>> EndWhen { get; init; }
}
