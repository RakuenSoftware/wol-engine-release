using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

/// <summary>Per-tick instruction budgets: a group stops for the tick at its limit and resumes on the next tick.</summary>
internal static class InstructionBudgetContracts
{
    private sealed class Counts { public int A, B, C; }
    private static Counts counts = new();

    public static void Run()
    {
        var world = new World(new Member(0, 10)); var sink = new Presentation();
        var shared = new FlowInstructionBudget(1, 8, 0x401);
        // An unyielding loop: each pass is one counted instruction.
        FlowProgram<World, Drawing> Loop(Action<World> body, int bonus, FlowInstructionBudget budget) => new(new FlowInstruction<World, Drawing>[] {
            new(body), new(FlowOperation.Meter, bonus), new(FlowOperation.Jump, 0) }, budget: budget);
        FlowProgram<World, Drawing>[] programs = [
            Loop(static _ => counts.A++, 0, shared),
            Loop(static _ => counts.B++, 0, shared),
            Loop(static _ => counts.C++, 4, new(2, 8, 0x401))];
        var runtime = new FlowRuntime<World, Drawing>(world, programs, sink); sink.Runtime = runtime;
        runtime.Start(0); runtime.Start(1); runtime.Drain();
        if (counts.A != 8 || counts.B != 0 || runtime.Status(0) != FlowStatus.Delayed || runtime.Status(1) != FlowStatus.Delayed)
            throw new Exception($"A group did not stop at its per-tick limit (A={counts.A}, B={counts.B}).");
        runtime.AdvanceTick();
        if (counts.A != 16 || counts.B != 0) throw new Exception("The budget was not reopened on the next tick in program order.");
        runtime.Cancel(0); runtime.AdvanceTick();
        if (counts.B != 8) throw new Exception("A program of the group did not take the budget its sibling left.");
        runtime.Cancel(1);
        // Each counted instruction raising the limit by 4 never reaches it; the maximum still stops the tick.
        runtime.Start(2); runtime.Drain();
        if (counts.C != 0x401 || runtime.Status(2) != FlowStatus.Delayed) throw new Exception($"The budget maximum did not bound a raised limit (C={counts.C}).");
        runtime.AdvanceTick(); if (counts.C != 0x802) throw new Exception("The raised limit leaked into the next tick.");
        // A budget-stopped program pauses with its owner and keeps its place.
        runtime.Suspend(2); for (int tick = 0; tick < 5; tick++) runtime.AdvanceTick();
        if (counts.C != 0x802) throw new Exception("A suspended program spent its budget.");
        runtime.Resume(2); runtime.AdvanceTick(); if (counts.C != 0xc03) throw new Exception("A resumed program lost its place.");
        runtime.Cancel(2);

        bool rejected = false;
        try { _ = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] { new(FlowOperation.Meter, 0), new(FlowOperation.End) }); } catch (ArgumentException) { rejected = true; }
        if (!rejected) throw new Exception("A metered instruction ran without a budget.");
        rejected = false;
        try { _ = new FlowRuntime<World, Drawing>(world, new[] { Loop(static _ => { }, 0, shared), Loop(static _ => { }, 0, shared with { PerTick = 9 }) }, sink); } catch (ArgumentException) { rejected = true; }
        if (!rejected) throw new Exception("One group accepted two different limits.");

        // Authored form: "instruction_budget" on the event, "meter" on a transition.
        using var authored = JsonDocument.Parse("""
            {"id":"loop","entry":"a","instruction_budget":{"group":3,"per_tick":8,"maximum":1025},
             "nodes":{"a":{"transitions":[{"automatic":true,"effects":[{"op":"change_hp","amount":1}],"meter":0,"to":"a"}]}}}
            """);
        var compiled = FlowProgram<World, Drawing>.Compile(authored.RootElement, new Bindings());
        var authoredRuntime = new FlowRuntime<World, Drawing>(world, new[] { compiled }, sink); sink.Runtime = authoredRuntime;
        world.Actor.Hp = 0; authoredRuntime.Start(0); authoredRuntime.Drain();
        if (world.Actor.Hp != 8) throw new Exception($"An authored metered loop ran {world.Actor.Hp} instructions in one tick.");
        authoredRuntime.AdvanceTick(); if (world.Actor.Hp != 16) throw new Exception("An authored metered loop did not resume.");
        rejected = false;
        using (var unbudgeted = JsonDocument.Parse("""{"id":"x","entry":"a","nodes":{"a":{"transitions":[{"automatic":true,"meter":0,"to":"a"}]}}}"""))
            try { FlowProgram<World, Drawing>.Compile(unbudgeted.RootElement, new Bindings()); } catch (ArgumentException) { rejected = true; }
        if (!rejected) throw new Exception("An authored meter compiled without a budget.");

        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 2000; tick++) authoredRuntime.AdvanceTick();
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0) throw new Exception("Instruction budgets allocate per tick.");
        authoredRuntime.Cancel(0);
        Console.WriteLine($"TYPED_FLOW_INSTRUCTION_BUDGET_PASS per_tick=8 shared_group=1 raised_limit=1 maximum=1025 suspended_keeps_place=1 authored=1 runtime_bytes={bytes}");
    }
}
