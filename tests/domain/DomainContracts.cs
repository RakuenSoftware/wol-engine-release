using System;
using System.Collections.Generic;
using Wol.Engine.Combat;
using Wol.Engine.Party;

namespace Wol.Engine.DomainContracts;

internal sealed class Member(int id, int hp)
{
    public int Id { get; } = id;
    public int Hp = hp;
}

internal sealed class World(Member actor)
{
    public Member Actor { get; } = actor;
    public int Calls;
}

internal enum Kind : byte { Change, Sequence, Fail }
internal readonly record struct Command(Kind Kind, Member? Target = null, int Amount = 0, CommandStep<World, Command>[]? Steps = null);

internal sealed class Rules : ICombatRules<World, Command>
{
    public CommandResult Execute(World world, in Command command, CommandExecutor<World, Command> executor)
    {
        if (command.Kind == Kind.Sequence) return executor.ExecuteSteps(world, command.Steps);
        if (command.Kind == Kind.Fail) return new(false, "deliberate failure");
        world.Calls++;
        command.Target!.Hp += command.Amount;
        return CommandResult.Success;
    }
}

internal static class DomainContracts
{
    public static void Main()
    {
        var fei = new Member(0, 10); var citan = new Member(2, 20);
        var roster = new Roster<int, Member>(2, static actor => actor.Id);
        roster.AddInactive(fei); roster.AddInactive(citan);
        int[] both = [0, 2], reverse = [2, 0], alone = [0];
        roster.SetActive(both);
        if (!ReferenceEquals(roster.Active[0], fei) || !ReferenceEquals(roster.Active[1], citan) || roster.Inactive.Count != 0) throw new Exception("Activation copied a member.");
        roster.SetActive(alone); citan.Hp = 7;
        if (!ReferenceEquals(roster.Get(2), citan) || roster.Inactive[0].Hp != 7) throw new Exception("Inactive state has another owner.");
        bool rejected = false; try { roster.SetActive(new[] { 0, 0 }); } catch (ArgumentException) { rejected = true; }
        if (!rejected || roster.Active.Count != 1 || !ReferenceEquals(roster.Active[0], fei)) throw new Exception("Invalid selection changed the party.");
        rejected = false; try { roster.AddInactive(new Member(0, 999)); } catch (InvalidOperationException) { rejected = true; }
        if (!rejected || roster.Get(0).Hp != 10) throw new Exception("Duplicate identity replaced live state.");
        for (int i = 0; i < 32; i++) { roster.SetActive(both); roster.SetActive(reverse); }
        long allocation = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { roster.SetActive(both); roster.SetActive(reverse); }
        long rosterBytes = GC.GetAllocatedBytesForCurrentThread() - allocation;
        if (rosterBytes != 0 || !ReferenceEquals(roster.Active[0], citan) || citan.Hp != 7) throw new Exception("Party changes allocate or detach records.");

        var world = new World(fei); var executor = new CommandExecutor<World, Command>(new Rules());
        CommandStep<World, Command>[] steps = [new(new(Kind.Change, fei, -2)), new(new(Kind.Change, fei, 3), static state => state.Actor.Hp == 8), new(new(Kind.Change, fei, 999), static state => state.Actor.Hp == 8)];
        var sequence = new Command(Kind.Sequence, Steps: steps);
        executor.Stage(in sequence); executor.CommitPending();
        if (!executor.Execute(world).Succeeded || fei.Hp != 11 || world.Calls != 2 || executor.Execute(world).Succeeded) throw new Exception("Order, live conditions or exactly-once execution changed.");
        executor.Finish();
        var change = new Command(Kind.Change, fei, -1);
        executor.Stage(in change); if (!executor.InterruptPending()) throw new Exception("Pending command cannot be interrupted."); executor.CommitPending();
        if (!executor.Execute(world).Succeeded || fei.Hp != 11) throw new Exception("A cancelled command ran."); executor.Finish();
        for (int i = 0; i < 32; i++) executor.ExecuteImmediate(world, in change);
        allocation = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) if (!executor.ExecuteImmediate(world, in change).Succeeded) throw new Exception("Immediate operation failed.");
        long commandBytes = GC.GetAllocatedBytesForCurrentThread() - allocation;
        if (commandBytes != 0) throw new Exception("Immediate combat allocates.");
        var recursive = new CommandStep<World, Command>[1]; recursive[0] = new(new(Kind.Sequence, Steps: recursive));
        if (executor.ExecuteSteps(world, recursive).Succeeded) throw new Exception("Recursive composition has no bound.");
        var failure = new Command(Kind.Fail); executor.Stage(failure); executor.CommitPending();
        if (executor.Execute(world).Succeeded || executor.Phase != CommandPhase.Failed) throw new Exception("Command failure was lost.");
        executor.Finish();
        rejected = false; try { executor.Finish(); } catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("A failed command finished twice.");
        executor.Stage(change); executor.CommitPending(); if (!executor.Execute(world).Succeeded) throw new Exception("Failed command retained execution ownership."); executor.Finish();
        int priorHp = fei.Hp, priorCalls = world.Calls;
        var failingSteps = new Command(Kind.Sequence, Steps: new CommandStep<World, Command>[] { new(new(Kind.Change, fei, 1)), new(new(Kind.Fail)), new(new(Kind.Change, fei, 999)) });
        executor.Stage(failingSteps); executor.CommitPending();
        if (executor.Execute(world).Succeeded || fei.Hp != priorHp + 1 || world.Calls != priorCalls + 1) throw new Exception("Failure copied, rolled back or continued the live world.");
        executor.Finish();
        rejected = false; try { _ = executor.CurrentCommand; } catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("A finished invocation retained its actor/scene references.");

        var firstPlan = new List<Command> { change, new(Kind.Change, citan, -3) }; var produced = firstPlan;
        var playback = new CommandSequence<Command>(); playback.Begin(ref firstPlan);
        if (firstPlan.Count != 0 || ReferenceEquals(produced, firstPlan) || !playback.Advance() || !ReferenceEquals(playback.Current.Target, fei)) throw new Exception("Plan ownership transfer failed.");
        if (playback.Advance() || playback.Acknowledge(playback.Requested + 1) || !playback.Acknowledge(playback.Requested) || playback.Acknowledge(playback.Requested)) throw new Exception("Playback receipt ownership failed.");
        if (!playback.Advance() || !ReferenceEquals(playback.Current.Target, citan) || !ReferenceEquals(playback.Planned(0).Target, fei) || !ReferenceEquals(playback.Planned(1).Target, citan) || !playback.Acknowledge(playback.Requested) || playback.Advance() || playback.Phase != SequencePhase.Complete) throw new Exception("Ordered playback did not complete.");
        rejected=false;try { playback.Planned(0); } catch (InvalidOperationException) { rejected=true; }
        if (!rejected) throw new Exception("A completed plan was readable ahead.");
        firstPlan.Add(change); playback.Begin(ref firstPlan);
        if (!ReferenceEquals(firstPlan, produced)) throw new Exception("Completed plan storage was not returned to its producer.");
        playback.AppendPrepared(new(Kind.Change,citan,-1));
        if (playback.Count!=2 || !playback.Advance()) throw new Exception("A calculated final operation was not appended to the owned plan.");
        rejected=false;try { playback.AppendPrepared(change); } catch (InvalidOperationException) { rejected=true; }
        if (!rejected || playback.Count!=2 || !playback.Acknowledge(playback.Requested) || !playback.Advance() || !ReferenceEquals(playback.Current.Target,citan) || !playback.Acknowledge(playback.Requested) || playback.Advance()) throw new Exception("Appending an operation violated preparation or playback ownership.");
        Console.WriteLine($"TYPED_DOMAIN_CONTRACTS_PASS roster_bytes={rosterBytes} command_bytes={commandBytes} canonical_members=1 ordered_rules=1 cancellation=1 bounded_composition=1 owned_playback=1");
        FlowContracts.Run();
        StateSchemaContracts.Run();
        SynchronousCommandContracts.Run();
        IndexedStateContracts.Run();
        BatchContracts.Run();
        TimedBatchContracts.Run();
        ResultContracts.Run();
        SuspensionContracts.Run();
        LifecycleContracts.Run();
        ReactiveContracts.Run();
        CameraContracts.Run();
        SurfaceContracts.Run();
        InstructionBudgetContracts.Run();
    }
}
