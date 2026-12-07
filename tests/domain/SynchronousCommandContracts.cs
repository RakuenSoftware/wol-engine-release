using System;
using System.Text.Json;
using Wol.Engine.Combat;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal static class SynchronousCommandContracts
{
    public static void Run()
    {
        var world=new BoundWorld();var actor=world.Actor;var bindings=new FlowStateSchema<BoundWorld,int>();
        bindings.Integer("counter",static state=>state.Word,static(state,value)=>state.Word=value);
        bindings.Integer("hp",static state=>state.Actor.Hp,static(state,value)=>state.Actor.Hp=value);
        bindings.Integer("finished",static state=>state.Other,static(state,value)=>state.Other=value);
        Func<BoundWorld,CommandResult> decision,infinite,ineligible;
        using (var source=JsonDocument.Parse("""
            {"id":"source-decision","entry":"loop","enter":[{"op":"set","path":["counter"],"value":0}],
             "on_end":[{"op":"add","path":["finished"],"value":7}],"nodes":{"loop":{"transitions":[
              {"automatic":true,"when":{"path":["counter"],"op":"lt","value":3},"effects":[{"op":"add","path":["hp"],"value":1},{"op":"add","path":["counter"],"value":1}],"to":"loop"},
              {"automatic":true,"end":"complete"}]}}}
            """)) decision=CommandExecutor<BoundWorld,int>.CompileSynchronous(source.RootElement,bindings);
        using (var source=JsonDocument.Parse("""
            {"id":"bad-cycle","entry":"loop","on_end":[{"op":"add","path":["finished"],"value":9}],"nodes":{"loop":{"transitions":[{"automatic":true,"effects":[{"op":"add","path":["hp"],"value":1}],"to":"loop"}]}}}
            """)) infinite=CommandExecutor<BoundWorld,int>.CompileSynchronous(source.RootElement,bindings);
        using (var source=JsonDocument.Parse("""
            {"id":"not-eligible","when":{"path":["counter"],"value":99},"entry":"done","enter":[{"op":"set","path":["hp"],"value":0}],"nodes":{"done":{"transitions":[{"automatic":true,"end":"complete"}]}}}
            """)) ineligible=CommandExecutor<BoundWorld,int>.CompileSynchronous(source.RootElement,bindings);
        bool rejected=false;
        using (var source=JsonDocument.Parse("""{"id":"asynchronous","entry":"wait","nodes":{"wait":{"transitions":[{"automatic":true,"commands":[],"end":"complete"}]}}}"""))
            try { CommandExecutor<BoundWorld,int>.CompileSynchronous(source.RootElement,bindings); } catch (ArgumentException) { rejected=true; }
        if (!rejected) throw new Exception("A synchronous decision retained an asynchronous presentation path.");
        bindings.Seal();bindings.ReleaseAuthoring();
        if (!decision(world).Succeeded || world.Word!=3 || world.Actor.Hp!=103 || world.Other!=7 || !ReferenceEquals(actor,world.Actor)) throw new Exception("Compiled decisions lost clause order, loop conditions, lifecycle effects or their actual owner.");
        long beforeHp=world.Actor.Hp,beforeFinished=world.Other;
        if (infinite(world).Succeeded || world.Actor.Hp!=beforeHp+CommandExecutor<BoundWorld,int>.MaximumSteps || world.Other!=beforeFinished) throw new Exception("A compiled cycle escaped its budget, rolled back its actual writes or ran a successful ending.");
        beforeHp=world.Actor.Hp;
        if (ineligible(world).Succeeded || world.Actor.Hp!=beforeHp) throw new Exception("An ineligible decision applied entry mutations.");
        long bytes=0;
        for (int stage=0;stage<2;stage++)
        {
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<10000;repeat++) if (!decision(world).Succeeded) throw new Exception("A prepared native decision failed.");
            bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        }
        if (bytes!=0 || !ReferenceEquals(actor,world.Actor) || world.Word!=3) throw new Exception("Compiled synchronous execution allocates or replaces its world: "+bytes);
        Console.WriteLine($"TYPED_SYNCHRONOUS_COMMAND_PASS runtime_bytes={bytes} repeat=10000 native_code=1 released_json=1 no_runtime_node_tables=1 ordered_clauses=1 source_loop=1 bounded_cycle=1 no_rollback=1 entry_guard=1 actual_actor=1 rejected_async=1");
    }
}
