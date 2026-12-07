using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal static class ReactiveContracts
{
    public static void Run()
    {
        var schema = new FlowStateSchema<BoundWorld, int>(static (world, slot) =>
        {
            if (world.Events == null) return;
            world.Notifications++; world.Events.Changed(slot);
        });
        schema.Integer("hp", static world => world.Actor.Hp, static (world, value) => world.Actor.Hp = value);
        schema.Integer("other", static world => world.Other, static (world, value) => world.Other = value);
        schema.Integer("word", static world => world.Word, static (world, value) => world.Word = value);
        schema.Alias("shown/hp", "hp");
        schema.Boolean("enabled", static world => world.Enabled, static (world, value) => world.Enabled = value);
        schema.Number("position", static world => world.Position, static (world, value) => world.Position = value);
        FlowProgram<BoundWorld, int>[] programs = new FlowProgram<BoundWorld, int>[2];
        using (var document = JsonDocument.Parse("""
            [{"auto_start":true,"repeatable":true,"when":{"path":["enabled"],"value":true},"on_end":[{"op":"set","path":["enabled"],"value":false}],"entry":"wait","nodes":{"wait":{"transitions":[{"automatic":true,"when":{"path":["shown","hp"],"op":"gte","value":10},"effects":[{"op":"set","path":["other"],"value":5},{"op":"set","path":["word"],"value":0}],"end":"complete"}]}}},
             {"auto_start":true,"when":{"all":[{"path":["other"],"op":"gte","value":5},{"path":["word"],"op":"mask","value":1}]},"entry":"begin","nodes":{"begin":{"transitions":[{"automatic":true,"effects":[{"op":"add","path":["position"],"value":2}],"end":"complete"}]}}}]
            """))
            for (int slot = 0; slot < programs.Length; slot++) programs[slot] = FlowProgram<BoundWorld, int>.Compile(document.RootElement[slot], schema, waitSignal: slot, observerSlot: slot);
        Action<BoundWorld> low, high, enable, word;
        using (var document = JsonDocument.Parse("""[{"op":"set","path":["hp"],"value":3},{"op":"set","path":["hp"],"value":10},{"op":"set","path":["enabled"],"value":true},{"op":"set","path":["word"],"value":1}]"""))
        {
            low = schema.BindEffect(document.RootElement[0]); high = schema.BindEffect(document.RootElement[1]); enable = schema.BindEffect(document.RootElement[2]); word = schema.BindEffect(document.RootElement[3]);
        }
        schema.Seal();
        bool rejected = false; try { schema.ObserveEvent(0); } catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("Live field subscriptions remained mutable authoring data.");
        var world = new BoundWorld { Word = 1 }; var runtime = new FlowRuntime<BoundWorld, int>(world, programs, new LifePresentation()); world.Events = runtime;
        runtime.Drain(); low(world); enable(world); runtime.Drain();
        if (runtime.Status(0) != FlowStatus.AwaitingSignal || runtime.Status(1) != FlowStatus.Idle || world.Notifications != 2) throw new Exception("Typed writes woke unrelated events or missed their actual dependencies.");
        int prior = world.Notifications; high(world); runtime.Drain();
        if (world.Other != 5 || world.Word != 0 || world.Enabled || world.Position != 0 || world.Notifications != prior + 4) throw new Exception("Lifecycle evaluation observed a partial effect list or dependency publication was duplicated.");
        prior = world.Notifications; high(world); runtime.Drain(); if (world.Notifications != prior) throw new Exception("Writing an unchanged scalar woke a live event.");
        word(world); runtime.Drain(); if (world.Position != 2 || runtime.Status(1) != FlowStatus.Complete) throw new Exception("A dirty lifecycle failed to observe its final typed values.");
        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { low(world); enable(world); runtime.Drain(); high(world); runtime.Drain(); }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0 || world.Position != 2 || world.Enabled || runtime.Status(0) != FlowStatus.Complete) throw new Exception("Dependency-driven execution allocates, restarts a one-shot event or loses its owner.");
        var clockSchema = new FlowStateSchema<BoundWorld, int>(static (state, slot) => state.Events?.Changed(slot));
        clockSchema.ReadOnlyInteger("clock", static state => state.Events?.Tick ?? 0, advancesWithEventClock: true);
        clockSchema.Alias("clock_alias", "clock");
        clockSchema.Boolean("enabled", static state => state.Enabled, static (state, value) => state.Enabled = value);
        FlowProgram<BoundWorld, int> clockProgram;
        using (var document = JsonDocument.Parse("""{"auto_start":true,"when":{"path":["enabled"],"value":true},"entry":"wait","nodes":{"wait":{"transitions":[{"automatic":true,"when":{"all":[{"path":["clock"],"op":"gte","value":3},{"path":["clock_alias"],"op":"gte","value":3}]},"effects":[{"op":"set","path":["enabled"],"value":false}],"end":"complete"}]}}}"""))
            clockProgram = FlowProgram<BoundWorld, int>.Compile(document.RootElement, clockSchema, waitSignal: 5, observerSlot: 0);
        clockSchema.Seal(); if (clockSchema.ClockObservers.Length != 1) throw new Exception("Clock aliases duplicated their actual subscriber.");
        world = new BoundWorld { Enabled = true }; runtime = new(world, new[] { clockProgram }, new LifePresentation(), clockSchema.ClockObservers); world.Events = runtime;
        runtime.Drain(); runtime.AdvanceTick(); runtime.AdvanceTick();
        if (runtime.Status(0) != FlowStatus.AwaitingSignal || !world.Enabled) throw new Exception("A source-clock dependency woke at the wrong tick.");
        runtime.AdvanceTick(); if (world.Enabled || runtime.Status(0) != FlowStatus.Complete) throw new Exception("A clock dependency lost its non-slot signal address.");
        long clockBytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread(); for (int tick = 0; tick < 10000; tick++) runtime.AdvanceTick();
            clockBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (clockBytes != 0 || runtime.Tick != 20003) throw new Exception("Clock notification allocates or duplicated its authoritative tick.");
        Console.WriteLine($"TYPED_FLOW_CLOCK_DEPENDENCIES_PASS runtime_bytes={clockBytes} indexed_observers=1 alias_deduplication=1 exact_ticks=1 explicit_signal=1");
        Console.WriteLine($"TYPED_FLOW_REACTIVE_PASS runtime_bytes={bytes} direct_subscribers=1 unchanged_write_silent=1 atomic_effect_list=1 released_json=1 no_tick_scans=1");
    }
}
