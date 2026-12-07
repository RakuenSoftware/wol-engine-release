using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace Wol.Engine.Flow;

/// <summary>Game-owned compilation of imported operations into concrete, typed state access.</summary>
public interface IFlowBindings<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    Action<TWorld> BindEffect(JsonElement effect);
    Predicate<TWorld> BindCondition(JsonElement condition);
}

/// <summary>Compiles authored commands into presentation data bound to actual state.</summary>
public interface IFlowPresentationBindings<TWorld, TPresentation> : IFlowBindings<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    Func<TWorld, TPresentation> BindPresentation(JsonElement command);
}

public interface IFlowCompletionBindings<TWorld, TPresentation> : IFlowPresentationBindings<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    Func<TWorld, TPresentation> BindPresentation(JsonElement command, JsonElement completionEffects);
}

public interface IFlowDelayBindings<TWorld> where TWorld : class
{
    Func<TWorld, long> BindDelay(JsonElement command);
}

public sealed partial class FlowProgram<TWorld, TPresentation> where TWorld : class where TPresentation : struct
{
    /// <summary>
    /// Compile an authored automatic flow once while loading. JSON and node names never enter the execution loop.
    /// Presentation commands require concrete bindings; unbound actions and lifecycle behavior are rejected.
    /// </summary>
    public static FlowProgram<TWorld, TPresentation> Compile(JsonElement authored, IFlowBindings<TWorld, TPresentation> bindings, int? waitSignal = null, int? observerSlot = null)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        if (waitSignal < 0) throw new ArgumentOutOfRangeException(nameof(waitSignal));
        IFlowDependencyBindings? dependencies = null;
        if (observerSlot.HasValue)
        {
            dependencies = bindings as IFlowDependencyBindings ?? throw new ArgumentException("The authoring bindings cannot collect field dependencies.");
            dependencies.ObserveEvent(observerSlot.Value);
        }
        try
        {
        var instructions = new List<FlowInstruction<TWorld, TPresentation>>();
        var labels = new List<(string Name, int Instruction)>();
        var jumps = new List<(int Instruction, string Destination)>();
        string entry = authored.GetProperty("entry").GetString() ?? throw new ArgumentException("An event has no entry node.", nameof(authored));
        foreach (var property in authored.EnumerateObject())
            if (property.Name is not ("id" or "entry" or "nodes" or "when" or "sustain" or "pause_when" or "auto_start" or "repeatable" or "enter" or "on_end" or "end_when" or "interrupts" or "journal_transitions" or "source" or "enter_commands" or "end_commands" or "cancel_wait_on_end" or "start_action" or "instruction_budget"))
                throw new ArgumentException("Unbound event property: " + property.Name, nameof(authored));
        if (authored.TryGetProperty("journal_transitions", out var journal) && journal.GetBoolean()) throw new ArgumentException("A journal requires a typed observer binding.", nameof(authored));
        // Native receipts always retire with their owner. The old opt-in flag carries no mutable transport state.
        if (authored.TryGetProperty("cancel_wait_on_end", out var cancelOnEnd)) _ = cancelOnEnd.GetBoolean();
        FlowInstructionBudget? budget = null;
        if (authored.TryGetProperty("instruction_budget", out var authoredBudget))
        {
            foreach (var property in authoredBudget.EnumerateObject()) if (property.Name is not ("group" or "per_tick" or "maximum")) throw new ArgumentException("Unbound instruction budget property: " + property.Name, nameof(authored));
            budget = new(authoredBudget.GetProperty("group").GetInt32(), authoredBudget.GetProperty("per_tick").GetInt32(), authoredBudget.GetProperty("maximum").GetInt32());
        }
        FlowPresentationBatch<TWorld, TPresentation>? endPresentations = null;
        if (authored.TryGetProperty("end_commands", out var endCommands) && endCommands.GetArrayLength()!=0)
        {
            if (bindings is not IFlowPresentationBindings<TWorld, TPresentation> presentationBindings) throw new ArgumentException("Retirement commands need concrete presentation bindings.");
            var bound = new FlowPresentationBinding<TWorld, TPresentation>[endCommands.GetArrayLength()]; int index=0;
            foreach (var command in endCommands.EnumerateArray())
            {
                if (command.GetProperty("type").GetString()=="wait" || command.TryGetProperty("await",out var awaited) && awaited.GetBoolean()) throw new ArgumentException("Retirement commands cannot wait or own a receipt.");
                bound[index++]=new(presentationBindings.BindPresentation(command),false);
            }
            endPresentations=new(bound);
        }
        FlowLifecycle<TWorld>? lifecycle = null;
        if (authored.TryGetProperty("when", out _) || authored.TryGetProperty("sustain", out _) || authored.TryGetProperty("pause_when", out _) || authored.TryGetProperty("auto_start", out _) || authored.TryGetProperty("repeatable", out _) || authored.TryGetProperty("enter", out _) || authored.TryGetProperty("on_end", out _) || authored.TryGetProperty("end_when",out _) || authored.TryGetProperty("interrupts",out _) || authored.TryGetProperty("start_action", out _))
        {
            Action<TWorld>? enterEffect = null; Action<TWorld, FlowEndReason>? endEffect = null;
            if (authored.TryGetProperty("enter", out var enter))
            {
                var effects = new Action<TWorld>[enter.GetArrayLength()]; int index = 0; foreach (var effect in enter.EnumerateArray()) effects[index++] = bindings.BindEffect(effect);
                enterEffect = world => { foreach (var effect in effects) effect(world); };
            }
            if (authored.TryGetProperty("on_end", out var ending))
            {
                var effects = new Action<TWorld>[ending.GetArrayLength()]; int index = 0; foreach (var effect in ending.EnumerateArray()) effects[index++] = bindings.BindEffect(effect);
                endEffect = (world, _) => { foreach (var effect in effects) effect(world); };
            }
            FlowEndCondition<TWorld>[] endings=[];
            if (authored.TryGetProperty("end_when",out var endWhen))
            {
                endings=new FlowEndCondition<TWorld>[endWhen.GetArrayLength()]; int index=0;
                foreach (var rule in endWhen.EnumerateArray())
                {
                    foreach (var property in rule.EnumerateObject()) if (property.Name is not ("when" or "reason")) throw new ArgumentException("Unbound event ending property: "+property.Name);
                    string reason=rule.GetProperty("reason").GetString()!;
                    if (string.IsNullOrEmpty(reason)) throw new ArgumentException("An event ending needs its concrete reason.");
                    endings[index++]=new(bindings.BindCondition(rule.GetProperty("when")),new(reason));
                }
            }
            lifecycle = new()
            {
                AutoStart = authored.TryGetProperty("auto_start", out var autoStart) && autoStart.GetBoolean(),
                Repeatable = authored.TryGetProperty("repeatable", out var repeatable) && repeatable.GetBoolean(),
                Eligible = authored.TryGetProperty("when", out var when) ? bindings.BindCondition(when) : null,
                Sustain = authored.TryGetProperty("sustain", out var sustain) ? bindings.BindCondition(sustain) : null,
                Paused = authored.TryGetProperty("pause_when", out var pause) ? bindings.BindCondition(pause) : null,
                Enter = enterEffect, End = endEffect, EndWhen=endings
            };
        }
        // Imported completion nodes are old transport handshakes. The issuing instruction now owns
        // its receipts directly; a guarded completion can fold only behind an awaited incoming edge.
        var completionNodes = new Dictionary<string, bool>(StringComparer.Ordinal);
        var resultCompletions = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var node in authored.GetProperty("nodes").EnumerateObject())
            foreach (var transition in node.Value.GetProperty("transitions").EnumerateArray())
                if (transition.TryGetProperty("action", out var action) && action.GetString() == "event.complete")
                {
                    completionNodes.TryAdd(node.Name, false);
                    if (transition.TryGetProperty("effects", out var effects))
                    {
                        int facts = 0;
                        foreach (var effect in effects.EnumerateArray()) if (effect.TryGetProperty("scope", out var scope) && scope.GetString() == "facts") facts++;
                        if (facts != 0)
                        {
                            if (resultCompletions.TryGetValue(node.Name, out var previous))
                            {
                                if (!JsonElement.DeepEquals(previous, effects)) throw new ArgumentException("Result branches require the same bound result assignments.");
                            }
                            else resultCompletions.Add(node.Name, effects);
                        }
                    }
                }
        foreach (var node in authored.GetProperty("nodes").EnumerateObject())
            if (resultCompletions.TryGetValue(node.Name, out var expectedResult))
                foreach (var transition in node.Value.GetProperty("transitions").EnumerateArray())
                    if (!transition.TryGetProperty("action", out var action) || action.GetString() != "event.complete" || !transition.TryGetProperty("effects", out var effects) || !JsonElement.DeepEquals(expectedResult, effects)) throw new ArgumentException("Every result branch must bind the same result assignments.");
        bool hasEnterCommands = authored.TryGetProperty("enter_commands", out var enterCommands);
        bool entryAwaited = false;
        if (hasEnterCommands) foreach (var command in enterCommands.EnumerateArray())
            if (command.TryGetProperty("await", out var awaiting) && awaiting.GetBoolean()) entryAwaited = true;
        if (completionNodes.ContainsKey(entry))
        {
            if (!entryAwaited) throw new ArgumentException("An event cannot enter at an unissued completion handshake.");
            completionNodes[entry] = true;
        }
        foreach (var node in authored.GetProperty("nodes").EnumerateObject())
            foreach (var transition in node.Value.GetProperty("transitions").EnumerateArray())
                if (transition.TryGetProperty("to", out var to) && completionNodes.ContainsKey(to.GetString()!))
                {
                    bool awaited = false;
                    if (transition.TryGetProperty("commands", out var incomingCommands)) foreach (var command in incomingCommands.EnumerateArray())
                        if (command.TryGetProperty("await", out var awaitValue) && awaitValue.GetBoolean()) awaited = true;
                    if (!awaited) throw new ArgumentException("A completion handshake has an incoming edge without an owned awaited instruction.");
                    completionNodes[to.GetString()!] = true;
                }
        foreach (var node in completionNodes) if (!node.Value) throw new ArgumentException("A completion handshake has no issuing instruction.");
        if (hasEnterCommands && enterCommands.GetArrayLength() != 0)
        {
            resultCompletions.TryGetValue(entry, out var entryResult);
            instructions.Add(CompilePresentations(enterCommands, bindings, entryResult));
        }
        jumps.Add((instructions.Count, entry)); instructions.Add(new(FlowOperation.Jump));
        foreach (var node in authored.GetProperty("nodes").EnumerateObject())
        {
            foreach (var property in node.Value.EnumerateObject())
                if (property.Name != "transitions") throw new ArgumentException("A synchronous event contains an unsupported node property: " + property.Name, nameof(authored));
            foreach (var label in labels) if (label.Name == node.Name) throw new ArgumentException("Duplicate event node.", nameof(authored));
            labels.Add((node.Name, instructions.Count));
            bool unconditional = false;
            foreach (var transition in node.Value.GetProperty("transitions").EnumerateArray())
            {
                if (unconditional) throw new ArgumentException("An event transition is unreachable.", nameof(authored));
                foreach (var property in transition.EnumerateObject())
                    if (property.Name is not ("automatic" or "action" or "when" or "effects" or "commands" or "source" or "to" or "end" or "meter"))
                        throw new ArgumentException("A synchronous event contains an unsupported transition property: " + property.Name, nameof(authored));
                bool completion = transition.TryGetProperty("action", out var requestedAction) && requestedAction.GetString() == "event.complete";
                JsonElement resultGuard = default;
                if (completion)
                {
                    if (!completionNodes.ContainsKey(node.Name) || transition.TryGetProperty("automatic", out _)) throw new ArgumentException("A completion handshake contains unbound behavior.");
                    var guard = transition.GetProperty("when");
                    if (guard.TryGetProperty("all", out var guarded))
                    {
                        int siblings = 0; foreach (var _ in guard.EnumerateObject()) siblings++;
                        if (siblings != 1 || guarded.GetArrayLength() < 2) throw new ArgumentException("A guarded completion needs its receipt and a bound result condition.");
                        guard = guarded[0];
                        if (guarded.GetArrayLength() == 2) resultGuard = guarded[1];
                        else
                        {
                            var remaining = new JsonElement[guarded.GetArrayLength() - 1];
                            for (int index = 0; index < remaining.Length; index++) remaining[index] = guarded[index + 1];
                            resultGuard = JsonSerializer.SerializeToElement(new { all = remaining });
                        }
                    }
                    int properties = 0;
                    foreach (var property in guard.EnumerateObject()) { properties++; if (property.Name is not ("scope" or "path" or "value_path")) throw new ArgumentException("A completion handshake has an unbound result predicate."); }
                    var path = guard.GetProperty("path"); var owner = guard.GetProperty("value_path");
                    if (properties != 3 || guard.GetProperty("scope").GetString() != "facts" || path.GetArrayLength() != 1 || path[0].GetString() != "command_id" || owner.GetArrayLength() != 2 || owner[0].GetString() != "_event_pending" || owner[1].GetString() != authored.GetProperty("id").GetString()) throw new ArgumentException("A completion handshake does not identify this event's owned instruction.");
                }
                else if (transition.TryGetProperty("action", out _) || !transition.TryGetProperty("automatic", out var automatic) || !automatic.GetBoolean())
                    throw new ArgumentException("An event cannot wait for an unbound action.", nameof(authored));
                int branch = -1;
                Predicate<TWorld>? condition = null;
                if (completion && resultGuard.ValueKind != JsonValueKind.Undefined)
                {
                    branch = instructions.Count; condition = bindings.BindCondition(resultGuard);
                    instructions.Add(new(condition, 0));
                }
                else if (!completion && transition.TryGetProperty("when", out var predicate))
                {
                    branch = instructions.Count; condition = bindings.BindCondition(predicate);
                    instructions.Add(new(condition, 0));
                }
                else unconditional = true;
                if (!resultCompletions.ContainsKey(node.Name) && transition.TryGetProperty("effects", out var effects) && effects.GetArrayLength() != 0)
                {
                    var bound = new Action<TWorld>[effects.GetArrayLength()]; int index = 0; foreach (var effect in effects.EnumerateArray()) bound[index++] = bindings.BindEffect(effect);
                    instructions.Add(new((Action<TWorld>)(world => { foreach (var effect in bound) effect(world); })));
                }
                if (transition.TryGetProperty("commands", out var commands) && commands.GetArrayLength() != 0)
                {
                    JsonElement completionEffects = default;
                    if (transition.TryGetProperty("to", out var resultNode)) resultCompletions.TryGetValue(resultNode.GetString()!, out completionEffects);
                    instructions.Add(CompilePresentations(commands, bindings, completionEffects));
                }
                // A metered transition counts one instruction of the program's budget after its effects and
                // commands (and after any awaited command completes); "meter" raises the tick's limit.
                if (transition.TryGetProperty("meter", out var meter))
                {
                    if (budget == null) throw new ArgumentException("A metered transition needs the event's instruction budget.", nameof(authored));
                    if (completion || meter.GetInt32() < 0) throw new ArgumentException("An event has an invalid instruction meter.", nameof(authored));
                    instructions.Add(new(FlowOperation.Meter, meter.GetInt32()));
                }
                bool hasDestination = transition.TryGetProperty("to", out var destination);
                bool hasEnd = transition.TryGetProperty("end", out var end);
                if (hasDestination == hasEnd) throw new ArgumentException("An event transition requires one destination or end.", nameof(authored));
                if (hasDestination)
                {
                    string label = destination.GetString() ?? throw new ArgumentException("An event destination is missing.", nameof(authored));
                    jumps.Add((instructions.Count, label)); instructions.Add(new(FlowOperation.Jump));
                }
                else
                {
                    if (end.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(end.GetString())) throw new ArgumentException("An event has an invalid ending.", nameof(authored));
                    instructions.Add(new(new FlowEndReason(end.GetString()!)));
                }
                if (branch >= 0) instructions[branch] = new(condition!, instructions.Count);
            }
            if (!unconditional)
            {
                if (waitSignal == null || waitSignal < 0) throw new ArgumentException("A conditional event node needs its bound state-change signal.", nameof(authored));
                instructions.Add(new(FlowOperation.Signal, waitSignal.Value));
                jumps.Add((instructions.Count, node.Name)); instructions.Add(new(FlowOperation.Jump));
            }
        }
        foreach (var jump in jumps)
        {
            int target = -1;
            foreach (var label in labels) if (label.Name == jump.Destination) { target = label.Instruction; break; }
            if (target < 0) throw new ArgumentException("An event destination does not exist: " + jump.Destination, nameof(authored));
            instructions[jump.Instruction] = new(FlowOperation.Jump, target);
        }
        FlowInterrupt<TWorld>[] interrupts=[];
        if (authored.TryGetProperty("interrupts",out var authoredInterrupts))
        {
            interrupts=new FlowInterrupt<TWorld>[authoredInterrupts.GetArrayLength()]; int index=0;
            foreach (var interrupt in authoredInterrupts.EnumerateArray())
            {
                foreach (var property in interrupt.EnumerateObject()) if (property.Name is not ("when" or "effects" or "to")) throw new ArgumentException("Unbound interrupt property: "+property.Name);
                string destination=interrupt.GetProperty("to").GetString()!; int target=-1;
                foreach (var label in labels) if (label.Name==destination) { target=label.Instruction; break; }
                if (target<0) throw new ArgumentException("An interrupt destination does not exist: "+destination);
                Action<TWorld>? apply=null;
                if (interrupt.TryGetProperty("effects",out var effects) && effects.GetArrayLength()!=0)
                {
                    var bound=new Action<TWorld>[effects.GetArrayLength()]; int effectIndex=0;
                    foreach (var effect in effects.EnumerateArray()) bound[effectIndex++]=bindings.BindEffect(effect);
                    apply=world=> { foreach (var effect in bound) effect(world); };
                }
                interrupts[index++]=new(bindings.BindCondition(interrupt.GetProperty("when")),apply,target);
            }
        }
        return new(CollectionsMarshal.AsSpan(instructions), waitSignal.HasValue ? checked(waitSignal.Value + 1) : 0, lifecycle, waitSignal, authored.TryGetProperty("start_action", out var startAction) ? startAction.GetString() ?? throw new ArgumentException("A start action is null.") : null, endPresentations, interrupts, budget);
        }
        finally { dependencies?.EndObservation(); }
    }
    private static FlowInstruction<TWorld, TPresentation> CompilePresentations(JsonElement commands, IFlowBindings<TWorld, TPresentation> bindings, JsonElement completionEffects)
    {
        bool hasResult = completionEffects.ValueKind != JsonValueKind.Undefined;
        if (hasResult)
        {
            int awaitedCount = 0;
            foreach (var command in commands.EnumerateArray()) if (command.TryGetProperty("await", out var awaitValue) && awaitValue.GetBoolean()) awaitedCount++;
            if (awaitedCount != 1 || bindings is not IFlowCompletionBindings<TWorld, TPresentation>) throw new ArgumentException("A result handshake needs one owned typed result producer.");
        }
        var batch = new FlowPresentationBinding<TWorld, TPresentation>[commands.GetArrayLength()]; int index = 0;
        foreach (var command in commands.EnumerateArray())
        {
            bool awaitCommand = command.TryGetProperty("await", out var awaited) && awaited.GetBoolean();
            if (command.GetProperty("type").GetString() == "wait")
            {
                if (hasResult) throw new ArgumentException("A source delay produces no presentation result.");
                if (!awaitCommand || bindings is not IFlowDelayBindings<TWorld> clockBindings) throw new ArgumentException("An authored wait needs an awaited source-clock binding.");
                bool pauseWithOwner=!command.GetProperty("args").TryGetProperty("pause_clock",out var policy) || policy.GetBoolean();
                batch[index++] = new(clockBindings.BindDelay(command),pauseWithOwner?FlowDelayClock.Owner:FlowDelayClock.Independent);
            }
            else
            {
                if (bindings is not IFlowPresentationBindings<TWorld, TPresentation> presentationBindings) throw new ArgumentException("An event has no typed presentation bindings.", nameof(bindings));
                var boundPresentation = hasResult && awaitCommand ? ((IFlowCompletionBindings<TWorld, TPresentation>)bindings).BindPresentation(command, completionEffects) : presentationBindings.BindPresentation(command);
                batch[index++] = new(boundPresentation, awaitCommand);
            }
        }
        if (batch.Length == 1 && batch[0].Delay is { } onlyDelay) return new(FlowOperation.Delay, onlyDelay,batch[0].PauseWithOwner);
        return new(new FlowPresentationBatch<TWorld, TPresentation>(batch));
    }

}
