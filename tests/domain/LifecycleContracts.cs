using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal sealed class LifeWorld
{
    public bool Enabled, Alive = true, Paused;
    public int Entered, Ended, Value;
    public FlowEndReason Reason;
    public FlowRuntime<LifeWorld, int> Runtime = null!;
}
internal sealed class LifePresentation : IFlowPresentation<int>
{
    public PresentationReceipt Receipt;
    public int Cancellations;
    public void Present(in PresentationReceipt receipt, in int command) { Receipt = receipt; }
    public void Cancel(in PresentationReceipt receipt) { Cancellations++; }
}
internal static class LifecycleContracts
{
    public static void Run()
    {
        var policy = new FlowLifecycle<LifeWorld>
        {
            AutoStart = true, Eligible = static world => world.Enabled, Sustain = static world => world.Alive, Paused = static world => world.Paused,
            Enter = static world => world.Entered++, End = static (world, reason) => { world.Ended++; world.Reason = reason; world.Enabled = false; world.Runtime.Invalidate(0); }
        };
        var world = new LifeWorld(); var sink = new LifePresentation();
        var delayed = new FlowProgram<LifeWorld, int>(new FlowInstruction<LifeWorld, int>[] { new(FlowOperation.Delay, 2), new(static state => { state.Value++; }), new(FlowOperation.End) }, lifecycle: policy);
        var runtime = new FlowRuntime<LifeWorld, int>(world, new[] { delayed }, sink); world.Runtime = runtime;
        runtime.Drain(); if (world.Entered != 0 || runtime.Status(0) != FlowStatus.Idle) throw new Exception("Ineligible auto-start ran its entry mutations.");
        world.Enabled = true; runtime.Invalidate(0); runtime.Drain();
        if (world.Entered != 1 || runtime.Status(0) != FlowStatus.Delayed) throw new Exception("A dirty eligible lifecycle did not start.");
        world.Paused = true; runtime.Invalidate(0); runtime.Drain();
        for (int tick = 0; tick < 20; tick++) runtime.AdvanceTick();
        if (!runtime.IsSuspended(0) || world.Value != 0) throw new Exception("Lifecycle pause consumed event ticks.");
        world.Paused = false; runtime.Invalidate(0); runtime.Drain(); runtime.AdvanceTick();
        if (world.Value != 0) throw new Exception("Lifecycle resume shortened a source delay."); runtime.AdvanceTick();
        if (world.Value != 1 || world.Ended != 1 || world.Reason != FlowEndReason.Complete) throw new Exception("Completed lifecycle ended incorrectly.");
        world.Enabled = true; runtime.Invalidate(0); runtime.Drain();
        if (runtime.Start(0) || world.Entered != 1) throw new Exception("A non-repeatable lifecycle restarted.");

        var repeated = new FlowProgram<LifeWorld, int>(new FlowInstruction<LifeWorld, int>[] { new(FlowOperation.Signal, 0), new(static state => { state.Value++; }), new(FlowOperation.End) }, 1, policy with { Repeatable = true });
        world = new LifeWorld(); runtime = new(world, new[] { repeated }, sink); world.Runtime = runtime;
        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++)
            {
                world.Enabled = true; runtime.Invalidate(0); runtime.Invalidate(0); runtime.Drain();
                world.Paused = true; runtime.Invalidate(0); runtime.Drain(); runtime.Signal(0); runtime.Drain();
                world.Paused = false; runtime.Invalidate(0); runtime.Drain();
            }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0 || world.Value != 20000 || world.Entered != 20000 || world.Ended != 20000 || runtime.Status(0) != FlowStatus.Complete) throw new Exception("Indexed lifecycle dispatch allocates, repeats or loses its end policy.");

        var awaiting = new FlowProgram<LifeWorld, int>(new FlowInstruction<LifeWorld, int>[] { new(static _ => 1), new(FlowOperation.End) }, lifecycle: policy);
        world = new LifeWorld { Enabled = true }; sink = new(); runtime = new(world, new[] { awaiting }, sink); world.Runtime = runtime;
        runtime.Drain(); world.Alive = false; runtime.Invalidate(0); runtime.Drain();
        if (world.Ended != 1 || world.Reason != FlowEndReason.Cancelled || sink.Cancellations != 1 || runtime.Complete(sink.Receipt)) throw new Exception("Sustain failure retained presentation ownership or ended twice.");
        var replacedPolicy=policy with { Repeatable=true, Sustain=null, EndWhen=new FlowEndCondition<LifeWorld>[] { new(static state=>!state.Alive,new("replaced")) } };
        var replacedProgram=new FlowProgram<LifeWorld,int>(new FlowInstruction<LifeWorld,int>[] { new(static _=>1),new(FlowOperation.End) },lifecycle:replacedPolicy);
        world=new LifeWorld { Enabled=true }; sink=new(); runtime=new(world,new[]{replacedProgram},sink); world.Runtime=runtime;
        runtime.Drain(); var replacedReceipt=sink.Receipt; world.Alive=false; runtime.Invalidate(0); runtime.Drain();
        if (world.Ended!=1 || world.Reason.Name!="replaced" || sink.Cancellations!=1 || runtime.Complete(replacedReceipt)) throw new Exception("A named ownership change lost its ending reason or presentation retirement.");
        for (int warm=0;warm<64;warm++)
        {
            world.Enabled=world.Alive=true; runtime.Invalidate(0); runtime.Drain(); world.Alive=false; runtime.Invalidate(0); runtime.Drain();
        }
        long beforeReplacements=GC.GetAllocatedBytesForCurrentThread();
        for (int repeat=0;repeat<10000;repeat++)
        {
            world.Enabled=world.Alive=true; runtime.Invalidate(0); runtime.Drain(); world.Alive=false; runtime.Invalidate(0); runtime.Drain();
        }
        long replacementBytes=GC.GetAllocatedBytesForCurrentThread()-beforeReplacements;
        if (replacementBytes!=0 || world.Ended!=10065 || sink.Cancellations!=10065) throw new Exception("Named event endings allocated or repeated retirement.");

        var failing = new FlowProgram<LifeWorld, int>(new FlowInstruction<LifeWorld, int>[] { new(static state => { state.Value++; throw new InvalidOperationException("Deliberate bound-effect failure."); }), new(FlowOperation.End) }, lifecycle: policy);
        world = new LifeWorld { Enabled = true }; runtime = new(world, new[] { failing }, new LifePresentation()); world.Runtime = runtime;
        bool refused = false; try { runtime.Drain(); } catch (InvalidOperationException) { refused = true; }
        if (!refused || world.Value != 1 || world.Ended != 1 || world.Reason != FlowEndReason.Faulted || runtime.Status(0) != FlowStatus.Faulted) throw new Exception("Failed lifecycle rolled back, lost its reason or repeated end effects.");
        var schema = new FlowStateSchema<BoundWorld, int>();
        schema.Integer("actor/hp", static state => state.Actor.Hp, static (state, value) => state.Actor.Hp = value);
        schema.Integer("other", static state => state.Other, static (state, value) => state.Other = value);
        schema.Boolean("enabled", static state => state.Enabled, static (state, value) => state.Enabled = value);
        FlowProgram<BoundWorld, int> importedProgram;
        using (var document = JsonDocument.Parse("""{"id":"conditional","auto_start":true,"repeatable":true,"when":{"path":["enabled"],"value":true},"enter":[{"op":"add","path":["other"],"value":1}],"on_end":[{"op":"set","path":["enabled"],"value":false}],"entry":"gate","nodes":{"gate":{"transitions":[{"automatic":true,"when":{"path":["actor","hp"],"op":"gte","value":10},"effects":[{"op":"add","path":["actor","hp"],"value":-1}],"source":{"field":1,"pc":0},"end":"complete"}]}}}"""))
            importedProgram = FlowProgram<BoundWorld, int>.Compile(document.RootElement, schema, waitSignal: 7);
        var importedWorld = new BoundWorld { Enabled = true }; importedWorld.Actor.Hp = 3;
        var importedRuntime = new FlowRuntime<BoundWorld, int>(importedWorld, new[] { importedProgram }, new LifePresentation());
        importedRuntime.Drain();
        if (importedRuntime.Status(0) != FlowStatus.AwaitingSignal || importedWorld.Other != 1 || importedWorld.Actor.Hp != 3) throw new Exception("An authored conditional wait polled or skipped its entry policy.");
        for (int tick = 0; tick < 30; tick++) importedRuntime.AdvanceTick();
        if (importedWorld.Other != 1) throw new Exception("An unchanged conditional event restarted on clock ticks.");
        importedWorld.Actor.Hp = 10; if (importedRuntime.Signal(7) != 1) throw new Exception("Conditional source wakeup was lost."); importedRuntime.Drain();
        if (importedWorld.Actor.Hp != 9 || importedWorld.Enabled || importedRuntime.Status(0) != FlowStatus.Complete) throw new Exception("Authored conditional continuation lost its bound end mutations.");
        long importedBytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++)
            {
                importedWorld.Actor.Hp = 3; importedWorld.Enabled = true; importedRuntime.Invalidate(0); importedRuntime.Drain();
                importedWorld.Actor.Hp = 10; importedRuntime.Signal(7); importedRuntime.Drain();
            }
            importedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (importedBytes != 0 || importedWorld.Other != 20001) throw new Exception("Authored lifecycle/conditional waits allocate or repeat incorrectly.");
        FlowProgram<BoundWorld,int> namedEnding;
        using (var document=JsonDocument.Parse("""{"id":"owned-routine","auto_start":true,"end_when":[{"when":{"path":["actor","hp"],"op":"lt","value":0},"reason":"replaced"}],"on_end":[{"op":"set","path":["other"],"value":77}],"entry":"wait","nodes":{"wait":{"transitions":[{"automatic":true,"when":{"path":["actor","hp"],"op":"gte","value":10},"end":"complete"}]}}}"""))
            namedEnding=FlowProgram<BoundWorld,int>.Compile(document.RootElement,schema,waitSignal:7);
        var namedWorld=new BoundWorld(); namedWorld.Actor.Hp=3;
        var namedRuntime=new FlowRuntime<BoundWorld,int>(namedWorld,new[]{namedEnding},new LifePresentation()); namedRuntime.Drain();
        namedWorld.Actor.Hp=-1; namedRuntime.Invalidate(0); namedRuntime.Drain();
        if (namedRuntime.Status(0)!=FlowStatus.Cancelled || namedWorld.Other!=77 || namedEnding.Lifecycle!.EndWhen.Span[0].Reason.Name!="replaced") throw new Exception("An authored ownership ending failed to release its conditional wait.");
        Console.WriteLine($"TYPED_FLOW_NAMED_ENDINGS_PASS runtime_bytes={replacementBytes} released_source=1 reason=1 stale_receipt=1 exact_retirement=1 indexed_invalidation=1");
        Console.WriteLine($"TYPED_FLOW_LIFECYCLE_AUTHORING_PASS runtime_bytes={importedBytes} released_source=1 conditional_signal=1 no_tick_polling=1");
        var guardedPolicy = policy with
        {
            AutoStart = false,
            Enter = static state =>
            {
                bool refused = false; try { state.Runtime.AdvanceTick(); } catch (InvalidOperationException) { refused = true; }
                if (!refused) throw new Exception("Lifecycle entry advanced the source clock recursively.");
            },
            End = static (state, _) =>
            {
                bool refused = false; try { state.Runtime.Drain(); } catch (InvalidOperationException) { refused = true; }
                if (!refused) throw new Exception("External cancellation re-entered event execution.");
            }
        };
        var guardedProgram = new FlowProgram<LifeWorld, int>(new FlowInstruction<LifeWorld, int>[] { new(static _ => 1), new(FlowOperation.End) }, lifecycle: guardedPolicy);
        world = new LifeWorld { Enabled = true }; runtime = new(world, new[] { guardedProgram }, new LifePresentation()); world.Runtime = runtime;
        if (!runtime.Start(0)) throw new Exception("A guarded lifecycle could not start."); runtime.Drain();
        if (!runtime.Cancel(0) || runtime.Tick != 0) throw new Exception("A guarded cancellation failed."); runtime.AdvanceTick();
        if (runtime.Tick != 1) throw new Exception("Lifecycle callback ownership leaked beyond its invocation.");
        Console.WriteLine($"TYPED_FLOW_LIFECYCLE_PASS runtime_bytes={bytes} indexed_dirty=1 actual_state=1 repeat_policy=1 source_pause=1 sustain_retirement=1 exact_end=1");
    }
}
