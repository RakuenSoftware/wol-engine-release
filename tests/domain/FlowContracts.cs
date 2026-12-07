using System;
using Wol.Engine.Flow;
using System.Text.Json;

namespace Wol.Engine.DomainContracts;

internal readonly record struct Drawing(Member Actor, int Value);

internal sealed class Presentation : IFlowPresentation<Drawing>
{
    public FlowRuntime<World, Drawing>? Runtime;
    public PresentationReceipt Last;
    public bool Immediate;
    public int Count, Cancellations;
    public void Present(in PresentationReceipt receipt, in Drawing command)
    {
        Last = receipt; Count++;
        if (!ReferenceEquals(command.Actor, Runtime!.World.Actor)) throw new Exception("Presentation copied its actor.");
        if (Immediate && !Runtime.Complete(in receipt)) throw new Exception("Synchronous receipt was refused.");
    }
    public void Cancel(in PresentationReceipt receipt) { Cancellations++; }
}

internal class Bindings : IFlowBindings<World, Drawing>
{
    public Action<World> BindEffect(JsonElement effect)
    {
        if (effect.GetProperty("op").GetString() != "change_hp") throw new ArgumentException("Unknown test operation.");
        int amount = effect.GetProperty("amount").GetInt32();
        return state => { state.Actor.Hp += amount; state.Calls++; };
    }
    public Predicate<World> BindCondition(JsonElement condition)
    {
        int hp = condition.GetProperty("hp").GetInt32();
        return state => state.Actor.Hp == hp;
    }
}

internal static class FlowContracts
{
    public static void Run()
    {
        var actor = new Member(0, 10); var world = new World(actor); var presentation = new Presentation();
        FlowInstruction<World, Drawing>[] instructions = [
            new(static state => { state.Actor.Hp -= 2; }),
            new(static state => state.Actor.Hp == 8, 6),
            new(FlowOperation.Delay, 3),
            new(static state => new Drawing(state.Actor, state.Actor.Hp)),
            new(FlowOperation.Signal, 0),
            new(static state => { state.Calls++; }),
            new(FlowOperation.End)];
        var program = new FlowProgram<World, Drawing>(instructions, 1);
        instructions[0] = new(static state => { state.Actor.Hp = -999; });
        var runtime = new FlowRuntime<World, Drawing>(world, new[] { program }, presentation); presentation.Runtime = runtime;
        if (!runtime.Start(0) || runtime.Start(0)) throw new Exception("Event ownership is ambiguous.");
        runtime.Drain(); runtime.AdvanceTick(); runtime.AdvanceTick();
        if (actor.Hp != 8 || runtime.Status(0) != FlowStatus.Delayed || presentation.Count != 0) throw new Exception("Instructions were mutable or the source wait ran early.");
        runtime.AdvanceTick(); var first = presentation.Last;
        if (runtime.Status(0) != FlowStatus.AwaitingPresentation || presentation.Count != 1) throw new Exception("Source wait did not emit at tick three.");
        if (runtime.Complete(first with { Sequence = first.Sequence + 1 }) || !runtime.Complete(first) || runtime.Complete(first)) throw new Exception("Receipt was scanned, duplicated or misrouted.");
        runtime.Drain(); if (runtime.Signal(1) != 0 || runtime.Signal(0) != 1) throw new Exception("Signals resumed the wrong event."); runtime.Drain();
        if (world.Calls != 1 || runtime.Status(0) != FlowStatus.Complete) throw new Exception("Continuation failed.");
        actor.Hp = 10; runtime.Start(0); runtime.Drain(); runtime.AdvanceTick(); runtime.AdvanceTick(); runtime.AdvanceTick();
        if (!runtime.Cancel(0) || presentation.Cancellations != 1 || runtime.Complete(presentation.Last)) throw new Exception("Cancelled presentation retained a valid receipt.");
        actor.Hp = 10; runtime.Start(0); runtime.Drain();
        if (runtime.Complete(first)) throw new Exception("Old receipt completed a restarted event.");
        runtime.Cancel(0);

        // Retained field and encounter execution have separate ownership, even with identical slot/sequence.
        var battlePresentation = new Presentation();
        var battle = new FlowRuntime<World, Drawing>(world, new[] { program }, battlePresentation); battlePresentation.Runtime = battle;
        if (battle.Complete(first)) throw new Exception("A field receipt crossed into a battle.");

        var immediateProgram = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] {
            new(static state => new Drawing(state.Actor, state.Actor.Hp)), new(static state => { state.Calls++; }), new(FlowOperation.End) });
        var immediate = new Presentation { Immediate = true };
        var immediateRuntime = new FlowRuntime<World, Drawing>(world, new[] { immediateProgram }, immediate); immediate.Runtime = immediateRuntime;
        for (int i = 0; i < 32; i++) { immediateRuntime.Start(0); immediateRuntime.Drain(); }
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) { immediateRuntime.Start(0); immediateRuntime.Drain(); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (bytes != 0 || immediate.Count != 10032 || immediateRuntime.Status(0) != FlowStatus.Complete) throw new Exception("Typed event execution allocates or loses synchronous completions.");

        // Fixed-capacity sleep heap: cancellation removes its actual entry; equal deadlines retain source order.
        var delays = new FlowProgram<World, Drawing>[129];
        for (int i = 0; i < delays.Length; i++) delays[i] = new(new FlowInstruction<World, Drawing>[] {
            new(FlowOperation.Delay, i % 7 + 1), new(static state => { state.Calls++; }), new(FlowOperation.End) });
        var sleepers = new FlowRuntime<World, Drawing>(world, delays, presentation);
        int initialCalls = world.Calls;
        for (int i = 0; i < delays.Length; i++) sleepers.Start(i);
        sleepers.Drain();
        for (int i = 0; i < delays.Length; i += 3) sleepers.Cancel(i);
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = 1; tick <= 7; tick++)
        {
            sleepers.AdvanceTick();
            for (int i = 0; i < delays.Length; i++)
                if (sleepers.Status(i) != (i % 3 == 0 ? FlowStatus.Cancelled : i % 7 + 1 <= tick ? FlowStatus.Complete : FlowStatus.Delayed))
                    throw new Exception("Sleep cancellation corrupted another deadline.");
        }
        long sleepBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (sleepBytes != 0 || world.Calls - initialCalls != 86) throw new Exception("Sleeping events allocate or executed cancelled work.");

        var loop = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] { new(FlowOperation.Jump, 0) });
        var bounded = new FlowRuntime<World, Drawing>(world, new[] { loop }, presentation); bounded.Start(0);
        bool rejected = false; try { bounded.Drain(); } catch (InvalidOperationException) { rejected = true; }
        if (!rejected || bounded.Status(0) != FlowStatus.Faulted) throw new Exception("Malformed event can monopolize execution.");
        FlowProgram<World, Drawing> compiled;
        const string authored = """
            {"entry":"check","nodes":{
                "finish":{"transitions":[{"automatic":true,"effects":[{"op":"change_hp","amount":3}],"end":"complete"}]},
                "check":{"transitions":[{"automatic":true,"when":{"hp":10},"effects":[{"op":"change_hp","amount":-2}],"to":"finish"},{"automatic":true,"end":"complete"}]}
            }}
            """;
        using (var document = JsonDocument.Parse(authored)) compiled = FlowProgram<World, Drawing>.Compile(document.RootElement, new Bindings());
        var loaded = new FlowRuntime<World, Drawing>(world, new[] { compiled }, presentation);
        for (int i = 0; i < 32; i++) { actor.Hp = 10; loaded.Start(0); loaded.Drain(); }
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) { actor.Hp = 10; loaded.Start(0); loaded.Drain(); }
        long loadedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (loadedBytes != 0 || actor.Hp != 11) throw new Exception("Loaded events retained JSON state or allocate during execution.");
        using (var document = JsonDocument.Parse(authored.Replace("\"to\":\"finish\"", "\"to\":\"missing\"")))
        {
            rejected = false;
            try { FlowProgram<World, Drawing>.Compile(document.RootElement, new Bindings()); } catch (ArgumentException) { rejected = true; }
            if (!rejected) throw new Exception("A missing source node was accepted.");
        }
        using (var document = JsonDocument.Parse(authored.Replace("\"end\":\"complete\"", "\"commands\":[{\"type\":\"unbound\"}],\"end\":\"complete\"")))
        {
            rejected = false;
            try { FlowProgram<World, Drawing>.Compile(document.RootElement, new Bindings()); } catch (ArgumentException) { rejected = true; }
            if (!rejected) throw new Exception("Unbound source behavior was silently discarded.");
        }
        var signalPrograms = new FlowProgram<World, Drawing>[8];
        for (int i = 0; i < signalPrograms.Length; i++)
        {
            int digit = i + 1;
            signalPrograms[i] = new(new FlowInstruction<World, Drawing>[] { new(FlowOperation.Signal, i % 2), new(state => { state.Calls = state.Calls * 10 + digit; }), new(FlowOperation.End) }, 2);
        }
        var signals = new FlowRuntime<World, Drawing>(world, signalPrograms, presentation);
        for (int iteration = 0; iteration < 10032; iteration++)
        {
            if (iteration == 32) allocated = GC.GetAllocatedBytesForCurrentThread();
            world.Calls = 0;
            for (int i = 0; i < signalPrograms.Length; i++) signals.Start(i);
            signals.Drain(); signals.Cancel(1); signals.Cancel(4); signals.Cancel(7);
            if (signals.Signal(0) != 3) throw new Exception("Signal lost a registered waiter."); signals.Drain();
            if (world.Calls != 137 || signals.Signal(1) != 2) throw new Exception("Signal order changed or cancellation corrupted its index."); signals.Drain();
            if (world.Calls != 13746) throw new Exception("A signal woke unrelated events.");
        }
        long signalBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (signalBytes != 0) throw new Exception("Signal registration, delivery or cancellation allocates.");
        Console.WriteLine($"TYPED_FLOW_CONTRACTS_PASS event_bytes={bytes} sleeping_bytes={sleepBytes} direct_receipts=1 live_actor=1 original_ticks=1 cancelled_deadlines=1 synchronous_completions=1 bounded_execution=1");
        Console.WriteLine($"TYPED_FLOW_AUTHORING_PASS runtime_bytes={loadedBytes} released_source=1 resolved_branches=1 rejected_unbound_behavior=1");
        Console.WriteLine($"TYPED_FLOW_SIGNALS_PASS runtime_bytes={signalBytes} indexed_waiters=1 fifo_delivery=1 cancelled_head_middle_tail=1");
    }
}
