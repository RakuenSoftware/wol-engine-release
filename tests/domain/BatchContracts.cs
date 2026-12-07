using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal sealed class ReceiptWorldA { }
internal sealed class ReceiptWorldB { }

internal sealed class BatchPresentation : IFlowPresentation<Drawing>
{
    public FlowRuntime<World, Drawing> Runtime = null!;
    public readonly PresentationReceipt[] Receipts = new PresentationReceipt[256];
    public int Count, Cancellations;
    public bool Immediate, CancelFirst, ThrowCancellation;
    public int FailValue = -1;
    public void Present(in PresentationReceipt receipt, in Drawing drawing)
    {
        if (!ReferenceEquals(drawing.Actor, Runtime.World.Actor)) throw new Exception("Batch presentation copied its actor.");
        Receipts[drawing.Value] = receipt; Count++;
        if (drawing.Value == FailValue) throw new InvalidOperationException("Deliberate retirement command failure.");
        if (CancelFirst)
        {
            if (!Runtime.Cancel(receipt.Slot) || Runtime.Start(receipt.Slot)) throw new Exception("Cancellation re-entered an issuing command group.");
        }
        else if (Immediate && receipt.Awaited && !Runtime.Complete(receipt)) throw new Exception("Immediate grouped receipt was lost.");
    }
    public void Cancel(in PresentationReceipt receipt)
    {
        Cancellations++;
        if (Runtime.Complete(receipt)) throw new Exception("Cancellation left an acknowledging command alive.");
        if (ThrowCancellation) throw new InvalidOperationException("Deliberate presentation retirement failure.");
    }
}

internal sealed class BatchBindings : Bindings, IFlowPresentationBindings<World, Drawing>
{
    public Func<World, Drawing> BindPresentation(JsonElement command)
    {
        if (command.GetProperty("type").GetString() != "draw") throw new ArgumentException("Unknown presentation command.");
        int value = command.GetProperty("args").GetProperty("value").GetInt32();
        return state => new(state.Actor, value);
    }
}

internal static class BatchContracts
{
    public static void Run()
    {
        var world = new World(new Member(0, 10)); var sink = new BatchPresentation();
        FlowPresentationBinding<World, Drawing>[] source = [new(static state => new(state.Actor, 0), true), new(static state => new(state.Actor, 1), false), new(static state => new(state.Actor, 2), true)];
        var batch = new FlowPresentationBatch<World, Drawing>(source);
        source[0] = new(static state => throw new Exception("Mutable authoring leaked into execution."), true);
        var program = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] { new(batch), new(static state => { state.Calls++; }), new(FlowOperation.End) });
        var runtime = new FlowRuntime<World, Drawing>(world, new[] { program }, sink); sink.Runtime = runtime;
        runtime.Start(0); runtime.Drain(); var first = sink.Receipts[0];
        if (sink.Count != 3 || runtime.Status(0) != FlowStatus.AwaitingPresentation || world.Calls != 0 || runtime.Complete(sink.Receipts[1])) throw new Exception("Commands were serialized instead of starting together, or a non-awaited receipt could resume the flow.");
        if (!runtime.Complete(sink.Receipts[2]) || runtime.Complete(sink.Receipts[2])) throw new Exception("Grouped receipt was lost or duplicated.");
        runtime.Drain(); if (world.Calls != 0) throw new Exception("One completion released the entire group.");
        if (!runtime.Complete(first)) throw new Exception("Last grouped receipt was rejected."); runtime.Drain();
        if (world.Calls != 1 || runtime.Status(0) != FlowStatus.Complete) throw new Exception("Grouped continuation did not execute exactly once.");
        runtime.Start(0); runtime.Drain(); first = sink.Receipts[0];
        if (!runtime.Cancel(0) || sink.Cancellations != 2 || runtime.Complete(first)) throw new Exception("Group cancellation failed to retire exactly the awaited commands.");
        runtime.Start(0); runtime.Drain(); if (runtime.Complete(first)) throw new Exception("A receipt crossed a restarted group."); runtime.Cancel(0);

        sink.Immediate = true;
        for (int iteration = 0; iteration < 64; iteration++) { runtime.Start(0); runtime.Drain(); }
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 10000; iteration++) { runtime.Start(0); runtime.Drain(); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (bytes != 0 || runtime.Status(0) != FlowStatus.Complete) throw new Exception("Grouped synchronous dispatch allocates or loses its continuation.");

        sink.Immediate = false; sink.CancelFirst = true; int priorCount = sink.Count;
        runtime.Start(0); runtime.Drain();
        if (runtime.Status(0) != FlowStatus.Cancelled || sink.Count != priorCount + 1) throw new Exception("Issuance continued after cancellation.");
        sink.CancelFirst = false; sink.ThrowCancellation = true; int priorCancelled = sink.Cancellations;
        runtime.Start(0); runtime.Drain(); bool failed = false; try { runtime.Cancel(0); } catch (InvalidOperationException) { failed = true; }
        if (!failed || sink.Cancellations != priorCancelled + 2 || runtime.Status(0) != FlowStatus.Cancelled) throw new Exception("One failed cancellation abandoned its sibling.");
        sink.ThrowCancellation = false;

        // Pending-command masks cross machine-word boundaries without growing or searching a global pending-command table.
        var wideCommands = new FlowPresentationBinding<World, Drawing>[131];
        for (int index = 0; index < wideCommands.Length; index++) { int command = index; wideCommands[index] = new(state => new(state.Actor, command), true); }
        var wideProgram = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] { new(new FlowPresentationBatch<World, Drawing>(wideCommands)), new(FlowOperation.End) });
        var wideSink = new BatchPresentation(); var wide = new FlowRuntime<World, Drawing>(world, new[] { wideProgram }, wideSink); wideSink.Runtime = wide;
        wide.Start(0); wide.Drain(); for (int index = 130; index >= 0; index--) if (!wide.Complete(wideSink.Receipts[index])) throw new Exception("A grouped receipt bit was truncated."); wide.Drain();
        if (wide.Status(0) != FlowStatus.Complete) throw new Exception("A wide command group remained pending.");
        wide.Start(0); wide.Drain(); wide.Cancel(0); if (wideSink.Cancellations != 131) throw new Exception("Wide cancellation skipped pending receipts.");

        var faultCommands = new FlowPresentationBatch<World, Drawing>(new FlowPresentationBinding<World, Drawing>[] { new(static state => new(state.Actor, 0), true), new(static _ => throw new InvalidOperationException("Deliberate command-binding failure."), true) });
        var faultProgram = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] { new(static state => { state.Actor.Hp--; }), new(faultCommands), new(FlowOperation.End) });
        var faultSink = new BatchPresentation(); var fault = new FlowRuntime<World, Drawing>(world, new[] { faultProgram }, faultSink); faultSink.Runtime = fault;
        fault.Start(0); int hp = world.Actor.Hp; failed = false; try { fault.Drain(); } catch (InvalidOperationException) { failed = true; }
        if (!failed || fault.Status(0) != FlowStatus.Faulted || faultSink.Cancellations != 1 || world.Actor.Hp != hp - 1) throw new Exception("A failing group retained presentation ownership or rolled back live mutations.");
        FlowProgram<World, Drawing> loaded;
        using (var document = JsonDocument.Parse("""{"entry":"begin","nodes":{"begin":{"transitions":[{"automatic":true,"effects":[{"op":"change_hp","amount":-1}],"commands":[{"type":"draw","args":{"value":0},"await":true},{"type":"draw","args":{"value":1}},{"type":"draw","args":{"value":2},"await":true}],"end":"complete"}]}}}"""))
            loaded = FlowProgram<World, Drawing>.Compile(document.RootElement, new BatchBindings());
        var loadedSink = new BatchPresentation { Immediate = true }; var imported = new FlowRuntime<World, Drawing>(world, new[] { loaded }, loadedSink); loadedSink.Runtime = imported;
        for (int iteration = 0; iteration < 64; iteration++) { world.Actor.Hp = 10; imported.Start(0); imported.Drain(); }
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 10000; iteration++) { world.Actor.Hp = 10; imported.Start(0); imported.Drain(); }
        long importedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (importedBytes != 0 || world.Actor.Hp != 9 || loadedSink.Count != 30192 || imported.Status(0) != FlowStatus.Complete) throw new Exception("Authored command groups retained JSON, serialized their commands or allocated while running.");
        var identitySinkA = new LifePresentation(); var identitySinkB = new LifePresentation();
        var identityProgramA = new FlowProgram<ReceiptWorldA, int>(new FlowInstruction<ReceiptWorldA, int>[] { new(static _ => 1), new(FlowOperation.End) });
        var identityProgramB = new FlowProgram<ReceiptWorldB, int>(new FlowInstruction<ReceiptWorldB, int>[] { new(static _ => 1), new(FlowOperation.End) });
        var identityA = new FlowRuntime<ReceiptWorldA, int>(new(), new[] { identityProgramA }, identitySinkA);
        var identityB = new FlowRuntime<ReceiptWorldB, int>(new(), new[] { identityProgramB }, identitySinkB);
        identityA.Start(0); identityA.Drain(); identityB.Start(0); identityB.Drain();
        if (identityA.Complete(identitySinkB.Receipt) || identityB.Complete(identitySinkA.Receipt) || !identityA.Complete(identitySinkA.Receipt) || !identityB.Complete(identitySinkB.Receipt)) throw new Exception("Receipt identities collided across different world types.");
        Console.WriteLine($"TYPED_FLOW_BATCH_AUTHORING_PASS runtime_bytes={importedBytes} released_source=1 bound_commands=3");
        Console.WriteLine($"TYPED_FLOW_BATCH_PASS runtime_bytes={bytes} simultaneous_start=1 selective_wait=1 direct_receipts=1 synchronous=1 cancelled_issuance=1 failed_retirement=1 wide_masks=1");
        {
            FlowProgram<World, Drawing> entry;
            using (var document = JsonDocument.Parse("""{"id":"boot","start_action":"boot","repeatable":true,"enter_commands":[{"type":"draw","args":{"value":0},"await":true}],"entry":"logos","nodes":{"logos":{"transitions":[{"action":"event.complete","when":{"scope":"facts","path":["command_id"],"value_path":["_event_pending","boot"]},"effects":[{"op":"change_hp","amount":-1}],"end":"complete"}]}}}"""))
                entry = FlowProgram<World, Drawing>.Compile(document.RootElement, new BatchBindings());
            var entryWorld = new World(new Member(0, 10)); var entrySink = new BatchPresentation(); var entered = new FlowRuntime<World, Drawing>(entryWorld, new[] { entry }, entrySink); entrySink.Runtime = entered;
            if (entered.StartAction("missing") != 0 || entered.StartAction("boot") != 1 || entered.StartAction("boot") != 0) throw new Exception("Named entry dispatch lost lifecycle ownership.");
            entered.Drain(); var firstEntry = entrySink.Receipts[0];
            if (entryWorld.Actor.Hp != 10 || entered.Status(0) != FlowStatus.AwaitingPresentation) throw new Exception("Entry commands did not own their completion barrier.");
            entered.Cancel(0); entered.StartAction("boot"); entered.Drain();
            if (entered.Complete(firstEntry) || !entered.Complete(entrySink.Receipts[0])) throw new Exception("An entry command accepted a retired receipt.");
            entered.Drain(); if (entryWorld.Actor.Hp != 9) throw new Exception("Entry command completion skipped its continuation.");
            entrySink.Immediate = true;
            for (int warm = 0; warm < 64; warm++) { entered.StartAction("boot"); entered.Drain(); }
            long beforeEntry = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { entered.StartAction("boot"); entered.Drain(); }
            long entryBytes = GC.GetAllocatedBytesForCurrentThread() - beforeEntry;
            if (entryBytes != 0 || entryWorld.Actor.Hp != 9 - 10064) throw new Exception("Named entry dispatch allocates or duplicates entry effects.");
            Console.WriteLine($"TYPED_FLOW_ENTRY_COMMANDS_PASS runtime_bytes={entryBytes} named_start=1 owned_entry_receipt=1 stale_rejected=1 released_source=1");
        }
        {
            const string sourceText="""{"id":"effect","repeatable":true,"cancel_wait_on_end":true,"on_end":[{"op":"change_hp","amount":-1}],"end_commands":[{"type":"draw","args":{"value":1}},{"type":"draw","args":{"value":2}}],"entry":"play","nodes":{"play":{"transitions":[{"automatic":true,"commands":[{"type":"draw","args":{"value":0},"await":true}],"end":"complete"}]}}}""";
            FlowProgram<World,Drawing> effect;
            using (var document=JsonDocument.Parse(sourceText)) effect=FlowProgram<World,Drawing>.Compile(document.RootElement,new BatchBindings());
            var effectWorld=new World(new Member(0,20000)); var effectSink=new BatchPresentation();
            var effects=new FlowRuntime<World,Drawing>(effectWorld,new[]{effect},effectSink); effectSink.Runtime=effects;
            effects.Start(0); effects.Drain(); var held=effectSink.Receipts[0];
            effectSink.ThrowCancellation=true;
            bool rejected=false; try { effects.Cancel(0); } catch (InvalidOperationException) { rejected=true; }
            if (!rejected || effectSink.Count!=3 || effectWorld.Calls!=1 || effects.Complete(held) || effects.Cancel(0) || effectSink.Receipts[1].Awaited || effectSink.Receipts[2].Awaited) throw new Exception("Cancellation failure skipped cleanup, created an awaited retirement, or ran end effects twice.");
            effectSink.ThrowCancellation=false; effectSink.Immediate=true; effectSink.FailValue=1;
            effects.Start(0); rejected=false; try { effects.Drain(); } catch (InvalidOperationException) { rejected=true; }
            if (!rejected || effectSink.Count!=6 || effectWorld.Calls!=2 || effects.Cancel(0)) throw new Exception("A failed cleanup skipped later retirement commands or repeated lifecycle effects.");
            effectSink.FailValue=-1;
            // A fresh owner exercises normal completion and exact cancellation without exception allocations.
            effectSink=new BatchPresentation(); effects=new(effectWorld,new[]{effect},effectSink); effectSink.Runtime=effects;
            for (int warm=0;warm<64;warm++) { effects.Start(0); effects.Drain(); effects.Cancel(0); }
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int iteration=0;iteration<10000;iteration++)
            {
                effectSink.Immediate=(iteration&1)==0; effects.Start(0); effects.Drain();
                if (!effectSink.Immediate) effects.Cancel(0);
            }
            long retirementBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            if (retirementBytes!=0 || effectWorld.Calls!=10066 || effectSink.Count!=30192) throw new Exception("Native effect retirement allocated or lost cleanup commands.");
            foreach (string invalid in new[]{sourceText.Replace("\"value\":1}","\"value\":1},\"await\":true"),sourceText.Replace("\"type\":\"draw\",\"args\":{\"value\":1}","\"type\":\"wait\",\"args\":{\"ticks\":1}")})
            {
                using var document=JsonDocument.Parse(invalid); rejected=false;
                try { FlowProgram<World,Drawing>.Compile(document.RootElement,new BatchBindings()); } catch (ArgumentException) { rejected=true; }
                if (!rejected) throw new Exception("An event retirement retained a wait or awaited command.");
            }
            Console.WriteLine($"TYPED_FLOW_RETIREMENT_COMMANDS_PASS runtime_bytes={retirementBytes} released_source=1 exact_cleanup=1 failed_cancel=1 failed_cleanup=1");
        }
        {
            const string authored="""{"id":"interruptible","repeatable":true,"on_end":[{"op":"change_hp","amount":-2}],"interrupts":[{"when":{"hp":9},"effects":[{"op":"change_hp","amount":1}],"to":"alternate"}],"entry":"play","nodes":{"play":{"transitions":[{"automatic":true,"commands":[{"type":"draw","args":{"value":0},"await":true}],"to":"wrong"}]},"wrong":{"transitions":[{"automatic":true,"effects":[{"op":"change_hp","amount":1000}],"end":"complete"}]},"alternate":{"transitions":[{"automatic":true,"commands":[{"type":"draw","args":{"value":1},"await":true}],"end":"complete"}]}}}""";
            FlowProgram<World,Drawing> interruptible;
            using (var interruptSource=JsonDocument.Parse(authored)) interruptible=FlowProgram<World,Drawing>.Compile(interruptSource.RootElement,new BatchBindings());
            var state=new World(new Member(0,10)); var display=new BatchPresentation(); var execution=new FlowRuntime<World,Drawing>(state,new[]{interruptible},display); display.Runtime=execution;
            for (int warm=0;warm<64;warm++)
            {
                state.Actor.Hp=10; execution.Start(0); execution.Drain(); state.Actor.Hp=9; execution.Invalidate(0); execution.Drain(); execution.Complete(display.Receipts[1]); execution.Drain();
            }
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<10000;repeat++)
            {
                state.Actor.Hp=10; execution.Start(0); execution.Drain(); var stale=display.Receipts[0];
                state.Actor.Hp=9; execution.Invalidate(0); execution.Drain();
                if (execution.Complete(stale) || state.Actor.Hp!=10 || execution.Status(0)!=FlowStatus.AwaitingPresentation || !execution.Complete(display.Receipts[1])) throw new Exception("An interrupt resumed an old receipt, ran end effects, or failed to issue its destination.");
                execution.Drain(); if (state.Actor.Hp!=8) throw new Exception("An interrupt executed its displaced continuation.");
            }
            long interruptBytes=GC.GetAllocatedBytesForCurrentThread()-before;
            if (interruptBytes!=0 || state.Calls!=20128 || display.Cancellations!=10064) throw new Exception("Interrupt dispatch allocated, copied state, or lost exact retirement.");
            display.ThrowCancellation=true; state.Actor.Hp=10; execution.Start(0); execution.Drain(); state.Actor.Hp=9; execution.Invalidate(0);
            bool interruptFailed=false; try { execution.Drain(); } catch (InvalidOperationException) { interruptFailed=true; }
            if (!interruptFailed || execution.Status(0)!=FlowStatus.Faulted || state.Actor.Hp!=7 || execution.Cancel(0)) throw new Exception("A failed interrupt retained its source or ran lifecycle cleanup twice.");
            foreach (string invalid in new[]{authored.Replace("\"to\":\"alternate\"","\"to\":\"missing\""),authored.Replace("\"when\":{\"hp\":9},\"effects\"","\"unknown\":true,\"when\":{\"hp\":9},\"effects\"")})
            {
                using var interruptSource=JsonDocument.Parse(invalid); interruptFailed=false;
                try { FlowProgram<World,Drawing>.Compile(interruptSource.RootElement,new BatchBindings()); } catch (ArgumentException) { interruptFailed=true; }
                if (!interruptFailed) throw new Exception("An invalid interrupt reached native execution.");
            }
            Console.WriteLine($"TYPED_FLOW_INTERRUPTS_PASS runtime_bytes={interruptBytes} released_source=1 indexed_conditions=1 exact_cancellation=1 stale_receipts=1 retained_lifecycle=1 failure_retirement=1");
        }
    }
}
