using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal sealed class TimedBindings : FlowStateSchema<World, Drawing>, IFlowPresentationBindings<World, Drawing>
{
    public TimedBindings() { Integer("duration", static world => world.Calls, static (world, value) => world.Calls = checked((int)value)); }
    public Func<World, Drawing> BindPresentation(JsonElement command)
    {
        if (command.GetProperty("type").GetString() != "draw") throw new ArgumentException("Unbound timed fixture command.");
        int value = command.GetProperty("args").GetProperty("value").GetInt32(); return world => new(world.Actor, value);
    }
}
internal static class TimedBatchContracts
{
    public static void Run()
    {
        var world = new World(new Member(0, 10)) { Calls = 3 }; var sink = new BatchPresentation();
        var program = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] {
            new(new FlowPresentationBatch<World, Drawing>(new FlowPresentationBinding<World, Drawing>[] {
                new(static world => (long)world.Calls), new(static world => new Drawing(world.Actor, 0), true), new(static _ => 2L) })),
            new(static world => { world.Actor.Hp++; }), new(FlowOperation.End) });
        var runtime = new FlowRuntime<World, Drawing>(world, new[] { program }, sink); sink.Runtime = runtime;
        runtime.Start(0); runtime.Drain(); var receipt = sink.Receipts[0]; world.Calls = 100;
        if (!runtime.Complete(receipt)) throw new Exception("A timed group lost its presentation receipt."); runtime.Drain();
        for (int tick = 0; tick < 2; tick++) runtime.AdvanceTick();
        if (world.Actor.Hp != 10 || sink.Count != 1) throw new Exception("A grouped clock delay ended early or was dispatched to presentation.");
        runtime.AdvanceTick(); if (world.Actor.Hp != 11 || runtime.Status(0) != FlowStatus.Complete) throw new Exception("A grouped wait did not sample the actual duration exactly once.");
        world.Calls = 2; runtime.Start(0); runtime.Drain(); runtime.AdvanceTick(); runtime.AdvanceTick();
        if (world.Actor.Hp != 11 || runtime.Status(0) != FlowStatus.AwaitingPresentation) throw new Exception("A clock deadline completed an outstanding presentation.");
        runtime.Complete(sink.Receipts[0]); runtime.Drain(); if (world.Actor.Hp != 12) throw new Exception("A presentation after its deadline did not resume the event.");
        world.Calls = 3; runtime.Start(0); runtime.Drain(); runtime.AdvanceTick(); runtime.Suspend(0);
        runtime.Complete(sink.Receipts[0]); for (int tick = 0; tick < 10; tick++) runtime.AdvanceTick();
        if (world.Actor.Hp != 12) throw new Exception("A suspended grouped wait consumed source ticks.");
        runtime.Resume(0); runtime.AdvanceTick(); if (world.Actor.Hp != 12) throw new Exception("A suspended group lost its remaining delay.");
        runtime.AdvanceTick(); if (world.Actor.Hp != 13) throw new Exception("A suspended group did not preserve its presentation completion.");
        runtime.Start(0); runtime.Drain(); int cancellations = sink.Cancellations; runtime.Cancel(0);
        if (sink.Cancellations != cancellations + 1 || runtime.Complete(sink.Receipts[0])) throw new Exception("Cancelling a timed batch retired a fake delay receipt or retained its real receipt.");
        for (int tick = 0; tick < 4; tick++) runtime.AdvanceTick(); if (world.Actor.Hp != 13) throw new Exception("A cancelled grouped timer remained runnable.");
        sink.Immediate = true; world.Calls = 1;
        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { runtime.Start(0); runtime.Drain(); runtime.AdvanceTick(); runtime.AdvanceTick(); }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0) throw new Exception("Grouped source waits allocated runtime state.");
        var bindings = new TimedBindings(); FlowProgram<World, Drawing> authored;
        using (var json = JsonDocument.Parse("""{"entry":"start","nodes":{"start":{"transitions":[{"automatic":true,"commands":[{"type":"wait","args":{"ticks":5},"await":true},{"type":"draw","args":{"value":0},"await":true}],"to":"last"}]},"last":{"transitions":[{"automatic":true,"commands":[{"type":"wait","args":{},"args_from":{"ticks":["duration"]},"await":true}],"end":"ready"}]}}}"""))
            authored = FlowProgram<World, Drawing>.Compile(json.RootElement, bindings);
        var authoredRuntime = new FlowRuntime<World, Drawing>(world, new[] { authored }, sink); sink.Runtime = authoredRuntime; world.Calls = 2;
        authoredRuntime.Start(0); authoredRuntime.Drain();
        for (int tick = 0; tick < 6; tick++) authoredRuntime.AdvanceTick();
        if (authoredRuntime.Status(0) != FlowStatus.Delayed) throw new Exception("Authored waits did not preserve grouped and bound durations after releasing JSON.");
        authoredRuntime.AdvanceTick(); if (authoredRuntime.Status(0) != FlowStatus.Complete) throw new Exception("An authored bound wait missed its source deadline.");
        const string completionSource = """{"id":"source-wait","entry":"start","nodes":{"start":{"transitions":[{"automatic":true,"commands":[{"type":"wait","args":{"ticks":2},"await":true}],"to":"waiting"}]},"waiting":{"transitions":[{"action":"event.complete","when":{"scope":"facts","path":["command_id"],"value_path":["_event_pending","source-wait"]},"effects":[{"op":"set","path":["duration"],"value":7}],"end":"ready"}]}}}""";
        using (var json = JsonDocument.Parse(completionSource)) authored = FlowProgram<World, Drawing>.Compile(json.RootElement, bindings);
        var folded = new FlowRuntime<World, Drawing>(world, new[] { authored }, sink); sink.Runtime = folded; world.Calls = 0;
        folded.Start(0); folded.Drain(); folded.AdvanceTick(); if (world.Calls != 0) throw new Exception("A folded source handshake skipped its owned delay.");
        folded.AdvanceTick(); if (world.Calls != 7 || folded.Status(0) != FlowStatus.Complete) throw new Exception("A source completion handshake required a synthetic action or replayed its effects.");
        string[] invalidCompletions = {
            completionSource.Replace("\"await\":true", "\"await\":false"),
            completionSource.Replace("\"_event_pending\",\"source-wait\"", "\"_event_pending\",\"other-event\""),
            completionSource.Replace("\"entry\":\"start\"", "\"entry\":\"waiting\""),
            completionSource.Replace("\"scope\":\"facts\"", "\"scope\":\"world\"")
        };
        foreach (string invalid in invalidCompletions)
        {
            bool refused = false; try { using var json = JsonDocument.Parse(invalid); FlowProgram<World, Drawing>.Compile(json.RootElement, bindings); } catch (ArgumentException) { refused = true; }
            if (!refused) throw new Exception("An unowned source completion handshake was accepted.");
        }
        Console.WriteLine("TYPED_FLOW_COMPLETION_FOLD_PASS direct_owner=1 no_action_queue=1 foreign_owner_rejected=1 unissued_entry_rejected=1");
        Console.WriteLine($"TYPED_FLOW_TIMED_BATCH_PASS runtime_bytes={bytes} no_dummy_commands=1 bound_duration=1 sampled_once=1 selective_wait=1 suspended_clock=1 released_json=1");
        {
            const string mixedSource="""{"entry":"start","nodes":{"start":{"transitions":[{"automatic":true,"commands":[{"type":"wait","args":{"ticks":3},"await":true},{"type":"wait","args":{"ticks":5,"pause_clock":false},"await":true},{"type":"draw","args":{"value":0},"await":true}],"to":"done"}]},"done":{"transitions":[{"automatic":true,"effects":[{"op":"set","path":["duration"],"value":77}],"end":"complete"}]}}}""";
            FlowProgram<World,Drawing> mixed;
            using (var json=JsonDocument.Parse(mixedSource)) mixed=FlowProgram<World,Drawing>.Compile(json.RootElement,new TimedBindings());
            var mixedWorld=new World(new Member(0,10)); var mixedSink=new BatchPresentation();
            var clocks=new FlowRuntime<World,Drawing>(mixedWorld,new[]{mixed},mixedSink); mixedSink.Runtime=clocks;
            clocks.Start(0); clocks.Drain(); clocks.AdvanceTick(); clocks.Suspend(0); clocks.Complete(mixedSink.Receipts[0]);
            for (int tick=0;tick<10;tick++) clocks.AdvanceTick();
            if (mixedWorld.Calls!=0 || !clocks.IsSuspended(0)) throw new Exception("An independent deadline consumed an owner-paused delay.");
            clocks.Resume(0); clocks.AdvanceTick(); if (mixedWorld.Calls!=0) throw new Exception("A mixed wait shortened its retained owner clock.");
            clocks.AdvanceTick(); if (mixedWorld.Calls!=77) throw new Exception("The independent deadline restarted after owner resume.");
            mixedWorld.Calls=0; clocks.Start(0); clocks.Drain(); clocks.AdvanceTick(); clocks.Suspend(0); clocks.AdvanceTick(); clocks.Resume(0); clocks.Complete(mixedSink.Receipts[0]);
            clocks.AdvanceTick(); clocks.AdvanceTick(); if (mixedWorld.Calls!=0) throw new Exception("An owner clock completed the group's later independent deadline.");
            clocks.AdvanceTick(); if (mixedWorld.Calls!=77) throw new Exception("The group's later independent deadline was extended by owner suspension.");
            mixedWorld.Calls=0; clocks.Start(0); clocks.Drain(); clocks.Suspend(0); var cancelled=mixedSink.Receipts[0]; clocks.Cancel(0);
            for (int tick=0;tick<20;tick++) clocks.AdvanceTick();
            if (mixedWorld.Calls!=0 || clocks.Complete(cancelled)) throw new Exception("Cancellation retained an independent deadline or native receipt.");
            foreach (bool grouped in new[]{false,true})
            {
                string independentSource=mixedSource.Replace("{\"type\":\"wait\",\"args\":{\"ticks\":3},\"await\":true},","");
                if (!grouped) independentSource=independentSource.Replace(",{\"type\":\"draw\",\"args\":{\"value\":0},\"await\":true}","");
                using var json=JsonDocument.Parse(independentSource); var independent=FlowProgram<World,Drawing>.Compile(json.RootElement,new TimedBindings());
                var independentWorld=new World(new Member(0,10)); var independentSink=new BatchPresentation(); var independentRuntime=new FlowRuntime<World,Drawing>(independentWorld,new[]{independent},independentSink); independentSink.Runtime=independentRuntime;
                independentRuntime.Start(0); independentRuntime.Drain(); independentRuntime.Suspend(0);
                if (grouped) independentRuntime.Complete(independentSink.Receipts[0]);
                for (int tick=0;tick<5;tick++) independentRuntime.AdvanceTick();
                if (independentWorld.Calls!=0) throw new Exception("A completed independent timer executed a suspended routine.");
                independentRuntime.Resume(0); independentRuntime.Drain();
                if (independentWorld.Calls!=77) throw new Exception("A completed independent timer demanded extra source ticks after resume.");
            }
            mixedSink.Immediate=true;
            for (int warm=0;warm<64;warm++)
            {
                mixedWorld.Calls=0; clocks.Start(0); clocks.Drain(); clocks.AdvanceTick(); clocks.Suspend(0); for (int tick=0;tick<5;tick++) clocks.AdvanceTick(); clocks.Resume(0); clocks.AdvanceTick(); clocks.AdvanceTick();
            }
            long beforeClocks=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<10000;repeat++)
            {
                mixedWorld.Calls=0; clocks.Start(0); clocks.Drain(); clocks.AdvanceTick(); clocks.Suspend(0); for (int tick=0;tick<5;tick++) clocks.AdvanceTick(); clocks.Resume(0); clocks.AdvanceTick(); clocks.AdvanceTick();
                if (mixedWorld.Calls!=77) throw new Exception("Mixed clocks lost a source deadline during reuse.");
            }
            long clockBytes=GC.GetAllocatedBytesForCurrentThread()-beforeClocks;
            if (clockBytes!=0) throw new Exception("Mixed source clocks allocate at suspension, deadline or resume.");
            Console.WriteLine($"TYPED_FLOW_INDEPENDENT_CLOCKS_PASS runtime_bytes={clockBytes} mixed_group=1 independent_elapsed_while_paused=1 owner_remaining=1 scalar=1 cancelled_deadlines=1 no_early_continuation=1");
        }
    }
}
