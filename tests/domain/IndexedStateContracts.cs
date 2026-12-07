using System;
using System.Text.Json;
using Wol.Engine.Flow;
using Wol.Engine.Party;

namespace Wol.Engine.DomainContracts;

internal sealed class MembershipWorld
{
    public readonly Roster<int, Member> Roster = new(2, static member => member.Id);
    public int Changes;
}

internal sealed class IndexedWorld
{
    public readonly Member[] Members = [new(0, 10), new(1, 20), new(2, 10)];
    public long Index, Value, Found, Seed;
    public int Changes;
}
internal static class IndexedStateContracts
{
    public static void Run()
    {
        {
            var state = new MembershipWorld(); state.Roster.AddInactive(new(0, 50)); state.Roster.AddInactive(new(1, 60)); state.Roster.AddInactive(new(2, 70)); state.Roster.SetActive(new[] { 0 });
            var retained = state.Roster.Get(1); var membership = new FlowStateSchema<MembershipWorld, int>(static (owner, _) => owner.Changes++);
            membership.IntegerSequence("party", static owner => owner.Roster.Active.Count, static (owner, index) => owner.Roster.Active[index].Id);
            membership.IntegerMembership("party", static (owner, id) => owner.Roster.Activate(checked((int)id)), static (owner, id) => owner.Roster.Deactivate(checked((int)id)));
            membership.Alias("active_members", "party");
            Action<MembershipWorld> join, leave, fullJoin; Predicate<MembershipWorld> present, full;
            using (var source = JsonDocument.Parse("""[{"op":"array_add","path":["active_members"],"value":1,"unique":true,"maximum_count":2},{"op":"array_remove","path":["party"],"value":1},{"op":"array_add","path":["party"],"value":2,"unique":true,"maximum_count":2},{"path":["party"],"op":"contains","value":1},{"path":["active_members"],"op":"size_gte","value":2}]"""))
            {
                join = membership.BindEffect(source.RootElement[0]); leave = membership.BindEffect(source.RootElement[1]); fullJoin = membership.BindEffect(source.RootElement[2]);
                membership.ObserveEvent(0); present = membership.BindCondition(source.RootElement[3]); membership.EndObservation();
                membership.ObserveEvent(1); full = membership.BindCondition(source.RootElement[4]); membership.EndObservation(); membership.Seal();
            }
            join(state); join(state); fullJoin(state);
            if (!present(state) || !full(state) || state.Changes != 2 || !ReferenceEquals(state.Roster.Active[1], retained) || state.Roster.Get(2).Hp != 70) throw new Exception("Typed membership changed full-party state, copied a record or published unchanged writes.");
            leave(state); leave(state);
            if (present(state) || full(state) || state.Changes != 4 || !ReferenceEquals(state.Roster.Get(1), retained)) throw new Exception("Membership removal lost the actual inactive record or its notifications.");
            for (int warm = 0; warm < 64; warm++) { join(state); leave(state); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { join(state); leave(state); }
            long membershipBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (membershipBytes != 0 || state.Roster.Active.Count != 1 || retained.Hp != 60) throw new Exception("Compiled membership allocates or rebuilds its record bank.");
            Console.WriteLine($"TYPED_MEMBERSHIP_BINDINGS_PASS runtime_bytes={membershipBytes} actual_roster=1 alias_observers=1 capacity=1 unchanged_silent=1");
        }
        var world = new IndexedWorld(); var first = world.Members[0];
        var schema = new FlowStateSchema<IndexedWorld, int>(static (state, _) => state.Changes++);
        schema.Integer("index", static state => state.Index, static (state, value) => state.Index = value);
        schema.Integer("value", static state => state.Value, static (state, value) => state.Value = value);
        schema.Integer("found", static state => state.Found, static (state, value) => state.Found = value);
        schema.Integer("seed", static state => state.Seed, static (state, value) => state.Seed = value);
        schema.IntegerSequence("members", static state => state.Members.Length, static (state, index) => state.Members[index].Hp, static (state, index, value) => state.Members[index].Hp = checked((int)value));
        schema.Alias("active_stats", "members");
        schema.IntegerElement("first_stat", "members", 0);
        schema.ReadOnlyInteger("first_exists", static state => state.Members[0].Hp > 0 ? 1 : 0);
        schema.ReadDependency("first_exists", "first_stat"); schema.Alias("exists_alias", "first_exists");
        Action<IndexedWorld> search, write, copy, copyWithDefault, random; Predicate<IndexedWorld> hasValue, exists;
        using (var source = JsonDocument.Parse("""
            [{"op":"array_find","path":["found"],"value_path":["members"],"needle_path":["value"]},
             {"op":"array_set","path":["active_stats"],"index_path":["index"],"value_path":["value"]},
             {"op":"copy","path":["value"],"value_path":["members"],"index_path":["index"]},
             {"op":"copy","path":["found"],"value_path":["members"],"index_path":["index"],"default":-1},
             {"op":"random","path":["value"],"seed_path":["seed"],"maximum":32767},
             {"path":["members"],"op":"contains","value":30}]
            """))
        {
            search = schema.BindEffect(source.RootElement[0]); write = schema.BindEffect(source.RootElement[1]); copy = schema.BindEffect(source.RootElement[2]); copyWithDefault = schema.BindEffect(source.RootElement[3]); random = schema.BindEffect(source.RootElement[4]);
            schema.ObserveEvent(0); hasValue = schema.BindCondition(source.RootElement[5]); schema.EndObservation();
            using var dependent = JsonDocument.Parse("""{"path":["exists_alias"],"value":1}"""); schema.ObserveEvent(1); exists = schema.BindCondition(dependent.RootElement); schema.EndObservation(); schema.Seal();
        }
        world.Value = 10; search(world); if (world.Found != 0) throw new Exception("An indexed search did not preserve original ordering.");
        world.Value = 99; search(world); if (world.Found != -1) throw new Exception("An absent value did not produce the source sentinel.");
        world.Index = 0; world.Value = 30; write(world);
        if (!ReferenceEquals(first, world.Members[0]) || first.Hp != 30 || world.Changes != 2 || !hasValue(world) || !exists(world)) throw new Exception("An indexed write copied its records or failed to notify the original view's subscriber.");
        write(world); if (world.Changes != 2) throw new Exception("An unchanged indexed write invalidated its subscribers.");
        world.Index = 1; copy(world); if (world.Value != 20) throw new Exception("An indexed read did not address the actual member.");
        world.Index = 3; copyWithDefault(world); if (world.Found != -1) throw new Exception("An indexed read lost its authored default.");
        bool refused = false; try { write(world); } catch (InvalidOperationException) { refused = true; }
        if (!refused || first.Hp != 30) throw new Exception("An out-of-bounds indexed write changed its owner.");
        world.Index = 0; world.Seed = 0;
        long[] expected = [0, 21468, 9988, 22117]; foreach (long draw in expected) { random(world); if (world.Value != draw) throw new Exception("The source random draw changed its seed sequence."); }
        long bytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { random(world); world.Value = 30; write(world); search(world); copy(world); hasValue(world); }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        if (bytes != 0 || !ReferenceEquals(first, world.Members[0])) throw new Exception("Indexed bindings allocated or replaced the actual records.");
        Console.WriteLine($"TYPED_INDEXED_STATE_PASS runtime_bytes={bytes} actual_records=1 ordered_search=1 bound_index=1 alias_subscribers=1 unchanged_silent=1 original_rng=1 derived_view_dependencies=1 released_json=1");
    }
}
