using System;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal static class SuspensionContracts
{
    public static void Run()
    {
        var world = new World(new Member(0, 10)); var sink = new Presentation();
        FlowProgram<World, Drawing>[] programs = [
            new(new FlowInstruction<World, Drawing>[] { new(FlowOperation.Delay, 3), new(static state => { state.Calls++; }), new(FlowOperation.End) }),
            new(new FlowInstruction<World, Drawing>[] { new(static state => new Drawing(state.Actor, 1)), new(static state => { state.Calls += 10; }), new(FlowOperation.End) }),
            new(new FlowInstruction<World, Drawing>[] { new(FlowOperation.Signal, 0), new(static state => { state.Calls += 100; }), new(FlowOperation.End) }, 1)];
        var runtime = new FlowRuntime<World, Drawing>(world, programs, sink); sink.Runtime = runtime;
        if (runtime.Suspend(0) || runtime.Resume(0)) throw new Exception("An idle event acquired suspension ownership.");
        runtime.Start(0); runtime.Drain(); runtime.AdvanceTick();
        if (!runtime.Suspend(0) || runtime.Suspend(0) || !runtime.IsSuspended(0)) throw new Exception("Delay suspension was not owned exactly once.");
        for (int tick = 0; tick < 20; tick++) runtime.AdvanceTick();
        if (world.Calls != 0 || runtime.Status(0) != FlowStatus.Delayed) throw new Exception("Suspended time consumed a source delay.");
        runtime.Resume(0); runtime.AdvanceTick(); if (world.Calls != 0) throw new Exception("Resume shortened the remaining delay.");
        runtime.AdvanceTick(); if (world.Calls != 1) throw new Exception("Resume failed to preserve exactly two remaining ticks.");
        runtime.Start(1); runtime.Drain(); var receipt = sink.Last;
        runtime.Suspend(1); if (!runtime.Complete(receipt) || runtime.Complete(receipt)) throw new Exception("A suspended event lost or duplicated its receipt.");
        runtime.Drain(); if (world.Calls != 1 || runtime.Status(1) != FlowStatus.Running || !runtime.IsSuspended(1)) throw new Exception("Presentation completion bypassed suspension.");
        runtime.Resume(1); runtime.Drain(); if (world.Calls != 11) throw new Exception("Completed presentation did not continue on resume.");
        runtime.Start(2); runtime.Drain(); runtime.Suspend(2);
        if (runtime.Signal(0) != 1 || runtime.Signal(0) != 0) throw new Exception("Suspended signals were replayed or discarded.");
        runtime.Drain(); if (world.Calls != 11) throw new Exception("Signal delivery resumed a suspended event.");
        runtime.Resume(2); runtime.Drain(); if (world.Calls != 111) throw new Exception("Signal continuation was lost during suspension.");
        runtime.Start(1); runtime.Drain(); receipt = sink.Last; runtime.Suspend(1); runtime.Cancel(1);
        if (runtime.Resume(1) || runtime.Complete(receipt) || sink.Cancellations != 1) throw new Exception("Cancelled suspension retained a presentation or clock.");
        runtime.Start(0); runtime.Suspend(0); runtime.Drain();
        for (int tick = 0; tick < 3; tick++) runtime.AdvanceTick();
        runtime.Resume(0); runtime.Drain();
        if (runtime.Status(0) != FlowStatus.Delayed) throw new Exception("Suspension before issuance skipped the original instruction.");
        runtime.Cancel(0);
        // Exercise the same steady-state loop twice so CLR tiering is outside the measured run.
        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++)
            {
                runtime.Start(0); runtime.Drain(); runtime.Suspend(0); runtime.Resume(0); runtime.Cancel(0);
                runtime.Start(2); runtime.Drain(); runtime.Suspend(2); runtime.Signal(0); runtime.Drain(); runtime.Resume(2); runtime.Drain();
            }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0) throw new Exception("Event suspension allocates temporary state.");
        Console.WriteLine($"TYPED_FLOW_SUSPENSION_PASS runtime_bytes={bytes} remaining_ticks=1 completed_receipt=1 consumed_signal=1 cancellation=1 no_replay=1");
    }
}
