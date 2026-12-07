using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal readonly record struct Impact(Member Actor, int Amount);
internal sealed class MenuWorld { public int AcceptedResult, ScriptReturn, Handoffs, Fallbacks; }
internal readonly record struct MenuInstruction(int Kind, FlowResultEffect<MenuWorld, BoundAnswer>? Result = null);
internal sealed class MenuBindings : FlowStateSchema<MenuWorld, MenuInstruction>, IFlowCompletionBindings<MenuWorld, MenuInstruction>
{
    public MenuBindings() { Integer("return", static state => state.ScriptReturn, static (state, value) => state.ScriptReturn = checked((int)value)); }
    public override Predicate<MenuWorld> BindCondition(JsonElement condition)
    {
        if (condition.TryGetProperty("scope", out var scope))
        {
            foreach (var property in condition.EnumerateObject()) if (property.Name is not ("scope" or "path" or "value")) throw new ArgumentException("Unknown menu result condition.");
            if (scope.GetString() != "facts" || Address(condition.GetProperty("path")) != "menu_result") throw new ArgumentException("Unknown result member.");
            int expected = condition.GetProperty("value").GetInt32(); return state => state.AcceptedResult == expected;
        }
        return base.BindCondition(condition);
    }
    public Func<MenuWorld, MenuInstruction> BindPresentation(JsonElement command)
    {
        int kind = command.GetProperty("type").GetString() switch { "handoff" => 1, "fallback" => 2, _ => throw new ArgumentException("Unbound menu instruction.") };
        var instruction = new MenuInstruction(kind); return _ => instruction;
    }
    public Func<MenuWorld, MenuInstruction> BindPresentation(JsonElement command, JsonElement effects)
    {
        if (command.GetProperty("type").GetString() != "menu" || !command.GetProperty("await").GetBoolean()) throw new ArgumentException("Unbound menu result producer.");
        var apply = BindResultEffects<BoundAnswer>(effects, static name => name == "menu_result" ? static answer => answer.Choice : throw new ArgumentException("Unknown menu answer."));
        var instruction = new MenuInstruction(0, apply); return _ => instruction;
    }
}
internal sealed class MenuPresentation : IFlowPresentation<MenuInstruction>
{
    public FlowRuntime<MenuWorld, MenuInstruction> Runtime = null!;
    public PresentationReceipt Receipt;
    public FlowResultEffect<MenuWorld, BoundAnswer>? Apply;
    public void Present(in PresentationReceipt receipt, in MenuInstruction command)
    {
        if (command.Kind == 0) { Receipt = receipt; Apply = command.Result; }
        else if (command.Kind == 1) Runtime.World.Handoffs++;
        else Runtime.World.Fallbacks++;
    }
    public void Cancel(in PresentationReceipt receipt) { }
    public void Choose(int selection)
    {
        Runtime.World.AcceptedResult = selection;
        if (!Runtime.Complete(Receipt, new BoundAnswer(selection, false), Apply!)) throw new Exception("Menu result lost its owner.");
    }
}
internal static class ResultContracts
{
    public static void Run()
    {
        var world = new World(new Member(0, 100)); var sink = new BatchPresentation();
        var program = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] {
            new(static state => new Drawing(state.Actor, 0)), new(static state => { state.Calls++; }), new(FlowOperation.End) });
        var runtime = new FlowRuntime<World, Drawing>(world, new[] { program }, sink); sink.Runtime = runtime;
        FlowResultEffect<World, Impact> apply = static (World state, in Impact impact) =>
        {
            if (!ReferenceEquals(state.Actor, impact.Actor)) throw new Exception("A typed result copied its actor.");
            impact.Actor.Hp -= impact.Amount;
        };
        runtime.Start(0); runtime.Drain(); var receipt = sink.Receipts[0]; var impact = new Impact(world.Actor, 3);
        if (runtime.Complete(receipt with { Runtime = receipt.Runtime + 1 }, impact, apply) || world.Actor.Hp != 100) throw new Exception("A foreign typed result wrote to the world.");
        if (!runtime.Complete(receipt, impact, apply) || runtime.Complete(receipt, impact, apply) || world.Actor.Hp != 97) throw new Exception("A typed result was lost or applied twice.");
        runtime.Drain(); if (world.Calls != 1) throw new Exception("A typed result did not continue its event.");
        runtime.Start(0); runtime.Drain(); var cancelled = sink.Receipts[0]; runtime.Cancel(0);
        runtime.Start(0); runtime.Drain();
        if (runtime.Complete(cancelled, impact, apply) || world.Actor.Hp != 97) throw new Exception("A restarted cursor accepted a stale result mutation.");
        runtime.Cancel(0);
        FlowResultEffect<World, Impact> reentrant = (World state, in Impact value) =>
        {
            if (runtime.Complete(sink.Receipts[0], value, apply) || runtime.Complete(sink.Receipts[0])) throw new Exception("A result binding completed its own receipt recursively.");
            bool refused = false; try { runtime.Drain(); } catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new Exception("A result binding re-entered event execution.");
            state.Actor.Hp -= value.Amount;
        };
        runtime.Start(0); runtime.Drain(); runtime.Complete(sink.Receipts[0], impact, reentrant); runtime.Drain();
        if (world.Actor.Hp != 94 || world.Calls != 2) throw new Exception("Reentrancy protection lost the actual result.");
        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { world.Actor.Hp = 100; runtime.Start(0); runtime.Drain(); runtime.Complete(sink.Receipts[0], impact, apply); runtime.Drain(); }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0 || world.Actor.Hp != 97) throw new Exception("Typed result delivery allocates or replaces actual state.");
        var failingProgram = new FlowProgram<World, Drawing>(new FlowInstruction<World, Drawing>[] {
            new(new FlowPresentationBatch<World, Drawing>(new FlowPresentationBinding<World, Drawing>[] { new(static state => new Drawing(state.Actor, 0), true), new(static state => new Drawing(state.Actor, 1), true) })), new(FlowOperation.End) }, lifecycle: new() { End = static (state, _) => state.Calls++ });
        var failing = new FlowRuntime<World, Drawing>(world, new[] { failingProgram }, sink); sink.Runtime = failing; int ends = world.Calls, cancellations = sink.Cancellations;
        failing.Start(0); failing.Drain(); bool failed = false;
        try { failing.Complete(sink.Receipts[0], impact, static (World state, in Impact value) => { state.Actor.Hp--; throw new InvalidOperationException("Deliberate result binding failure."); }); }
        catch (InvalidOperationException) { failed = true; }
        if (!failed || world.Actor.Hp != 96 || world.Calls != ends + 1 || sink.Cancellations != cancellations + 2 || failing.Status(0) != FlowStatus.Faulted || failing.Complete(sink.Receipts[1], impact, apply)) throw new Exception("A failed typed result rolled back writes, leaked sibling receipts or repeated lifecycle cleanup.");
        Console.WriteLine($"TYPED_FLOW_RESULT_PASS runtime_bytes={bytes} actual_record=1 stale_before_mutation=1 duplicate_rejected=1 no_reentry=1 failed_retirement=1 no_rollback=1");
        {
            const string source = """{"id":"menu","start_action":"menu","repeatable":true,"entry":"open","nodes":{"open":{"transitions":[{"automatic":true,"commands":[{"type":"menu","args":{},"await":true}],"to":"answer"}]},"answer":{"transitions":[{"action":"event.complete","when":{"all":[{"scope":"facts","path":["command_id"],"value_path":["_event_pending","menu"]},{"scope":"facts","path":["menu_result"],"value":0}]},"effects":[{"op":"copy","scope":"facts","path":["return"],"value_path":["menu_result"]}],"commands":[{"type":"handoff","args":{}}],"end":"new_game"},{"action":"event.complete","when":{"scope":"facts","path":["command_id"],"value_path":["_event_pending","menu"]},"effects":[{"op":"copy","scope":"facts","path":["return"],"value_path":["menu_result"]}],"commands":[{"type":"fallback","args":{}}],"end":"idle"}]}}}""";
            var bindings = new MenuBindings(); FlowProgram<MenuWorld, MenuInstruction> menu;
            using (var document = JsonDocument.Parse(source)) menu = FlowProgram<MenuWorld, MenuInstruction>.Compile(document.RootElement, bindings);
            bindings.Seal(); var menuWorld = new MenuWorld(); var menuSink = new MenuPresentation(); var menus = new FlowRuntime<MenuWorld, MenuInstruction>(menuWorld, new[] { menu }, menuSink); menuSink.Runtime = menus;
            menus.StartAction("menu"); menus.Drain(); menuSink.Choose(0); menuWorld.ScriptReturn = 99; menus.Drain();
            if (menuWorld.Handoffs != 1 || menuWorld.Fallbacks != 0 || menus.Status(0) != FlowStatus.Complete) throw new Exception("New Game used mutable script storage instead of its accepted menu result.");
            menus.StartAction("menu"); menus.Drain(); menuSink.Choose(1); menus.Drain();
            if (menuWorld.ScriptReturn != 1 || menuWorld.Handoffs != 1 || menuWorld.Fallbacks != 1) throw new Exception("Idle menu completion used the New Game branch.");
            for (int warm = 0; warm < 64; warm++) { menus.StartAction("menu"); menus.Drain(); menuSink.Choose(warm & 1); menus.Drain(); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { menus.StartAction("menu"); menus.Drain(); menuSink.Choose(iteration & 1); menus.Drain(); }
            long branchBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (branchBytes != 0 || menuWorld.Handoffs != 5033 || menuWorld.Fallbacks != 5033) throw new Exception("Typed result branches allocate, repeat assignments or lose the fallback.");
            int lastAssignment = source.LastIndexOf("\"effects\":", StringComparison.Ordinal);
            string mismatched = source[..lastAssignment] + source[lastAssignment..].Replace("\"path\":[\"return\"]", "\"path\":[\"missing\"]");
            bool refused = false;
            try { using var invalid = JsonDocument.Parse(mismatched); FlowProgram<MenuWorld, MenuInstruction>.Compile(invalid.RootElement, new MenuBindings()); }
            catch (ArgumentException) { refused = true; }
            if (!refused) throw new Exception("Branches with incompatible result assignments were accepted.");
            Console.WriteLine($"TYPED_FLOW_RESULT_BRANCH_PASS runtime_bytes={branchBytes} accepted_result=1 new_game=1 idle_fallback=1 released_source=1");
        }
    }
}
