using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Wol.Engine.DomainContracts;

internal sealed class BoundWorld
{
    public BoundPoint First, Second;
    public readonly BoundActor Actor = new();
    public long Word, Other;
    public readonly long[] Timers=new long[32];
    public double Position;
    public double Pitch;
    public BoundVector Space;
    public bool Enabled;
    public string Name = "Fei";
    public FlowRuntime<BoundWorld, int>? Events;
    public int Notifications;
}
internal readonly record struct BoundPoint(double X, double Y);
internal readonly record struct BoundVector(double X, double Y, double Z);
internal readonly record struct BoundAnswer(int Choice, bool Interrupted);
internal sealed class BoundActor { public long Hp = 100; }
internal static class StateSchemaContracts
{
    public static void Run()
    {
        var schema = new FlowStateSchema<BoundWorld, int>();
        schema.Integer("actor/hp", static world => world.Actor.Hp, static (world, value) => world.Actor.Hp = value);
        schema.ReadOnlyInteger("clock", static _ => 7);
        schema.ReadOnlyText("actor_identity",static world=>world.Name);
        schema.Integer("word", static world => world.Word, static (world, value) => world.Word = value);
        schema.Integer("other", static world => world.Other, static (world, value) => world.Other = value);
        schema.Number("position", static world => world.Position, static (world, value) => world.Position = value);
        schema.Boolean("enabled", static world => world.Enabled, static (world, value) => world.Enabled = value);
        schema.Text("name", static world => world.Name, static (world, value) => world.Name = value);
        Action<BoundWorld> require;
        using (var source=JsonDocument.Parse("""{"op":"require","path":["word"],"minimum":0,"maximum":2,"message":"resource outside installed table"}""")) require=schema.BindEffect(source.RootElement);
        var requiredWorld=new BoundWorld();
        for (int value=0;value<3;value++) { requiredWorld.Word=value; require(requiredWorld); }
        foreach (int value in new[] {-1,3})
        {
            requiredWorld.Word=value; bool rangeRejected=false;
            try { require(requiredWorld); } catch (InvalidOperationException error) { rangeRejected=error.Message=="resource outside installed table"; }
            if (!rangeRejected || requiredWorld.Word!=value) throw new Exception("A required resource range accepted an invalid index or changed its operand.");
        }
        requiredWorld.Word=1; long requireBefore=GC.GetAllocatedBytesForCurrentThread();
        for (int iteration=0;iteration<10000;iteration++) require(requiredWorld);
        long requireBytes=GC.GetAllocatedBytesForCurrentThread()-requireBefore;
        if (requireBytes!=0) throw new Exception("A bound resource range walks paths or allocates at execution.");
        Console.WriteLine("TYPED_REQUIRED_RANGE_PASS runtime_bytes=0 evaluations=10000 inclusive_bounds=1 invalid_unchanged=1 released_json=1");
        schema.IntegerSequence("timers",static state=>state.Timers.Length,static (state,index)=>state.Timers[index],static (state,index,value)=>state.Timers[index]=value);
        Action<BoundWorld> fill;
        using (var source=JsonDocument.Parse("""{"op":"array_fill","path":["timers"],"value":65535}""")) fill=schema.BindEffect(source.RootElement);
        var timerOwner=requiredWorld.Timers; fill(requiredWorld);
        foreach (long timer in timerOwner) if (timer!=65535) throw new Exception("A native array fill missed an original timer slot.");
        long fillBefore=GC.GetAllocatedBytesForCurrentThread(); for (int repeat=0;repeat<1024;repeat++) fill(requiredWorld);
        if (GC.GetAllocatedBytesForCurrentThread()!=fillBefore || !ReferenceEquals(timerOwner,requiredWorld.Timers)) throw new Exception("Timer initialization allocates or replaces its actual owner.");
        Console.WriteLine("TYPED_ARRAY_FILL_PASS runtime_bytes=0 slots=32 repeat=1024 same_owner=1 released_json=1");
        Action<BoundWorld>[] effects; Predicate<BoundWorld> condition;
        using (var document = JsonDocument.Parse("""
            {"effects":[
              {"op":"math","path":["word"],"operator":"add","value":1,"bits":16,"signed":false},
              {"op":"math","path":["word"],"operator":"sub","value":1,"bits":16,"signed":true},
              {"op":"copy","path":["other"],"value_path":["word"]},
              {"op":"copy","path":["position"],"value_path":["actor","hp"],"scale":0.5,"offset":0.25},
              {"op":"add","path":["actor","hp"],"value":-3,"minimum":0},
              {"op":"set","path":["enabled"],"value":true},
              {"op":"set","path":["name"],"value":"Fei"}],
             "when":{"all":[{"path":["enabled"],"value":true},{"path":["name"],"value":"Fei"},{"path":["actor","hp"],"op":"gte","value":1},{"not":{"path":["word"],"value":1}}]}}
            """))
        {
            var authored = document.RootElement.GetProperty("effects"); effects = new Action<BoundWorld>[authored.GetArrayLength()];
            int index = 0; foreach (var effect in authored.EnumerateArray()) effects[index++] = schema.BindEffect(effect);
            condition = schema.BindCondition(document.RootElement.GetProperty("when"));
        }
        var world = new BoundWorld { Word = 65535 };
        foreach (var effect in effects) effect(world);
        if (world.Word != -1 || world.Other != -1 || world.Actor.Hp != 97 || world.Position != 50.25 || !condition(world)) throw new Exception("Compiled accessors did not update actual typed fields after JSON release.");
        world.Word = 1; if (condition(world)) throw new Exception("A compiled composite predicate lost its negation."); world.Word = -1;
        for (int iteration = 0; iteration < 32; iteration++) { world.Actor.Hp = 100; foreach (var effect in effects) effect(world); condition(world); }
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 10000; iteration++) { world.Actor.Hp = 100; foreach (var effect in effects) effect(world); if (!condition(world)) throw new Exception("Typed predicate changed during reuse."); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (bytes != 0 || world.Actor.Hp != 97) throw new Exception("Typed field bindings allocate or copied their actor.");
        string[] rejected = [
            """{"op":"set","path":["missing"],"value":1}""",
            """{"op":"set","path":["clock"],"value":1}""",
            """{"op":"set","path":["actor_identity"],"value":"other"}""",
            """{"op":"set","path":["word"],"value":1,"index_path":["other"]}""",
            """{"op":"set","path":["word"],"value":1,"operator":"mul"}""",
            """{"op":"copy","path":["word"],"value_path":["other"],"bits":0}""",
            """{"op":"math","path":["word"],"operator":"mul","value":2,"minimum":0}""",
            """{"op":"math","path":["word"],"operator":"add","value":1,"bits":33}"""
        ];
        foreach (string authored in rejected)
        {
            using var document = JsonDocument.Parse(authored); bool refused = false;
            try { schema.BindEffect(document.RootElement); } catch (ArgumentException) { refused = true; }
            if (!refused) throw new Exception("Unbound mutation behavior was silently discarded.");
        }
        using (var document = JsonDocument.Parse("""{"op":"copy","path":["word"],"value_path":["actor","hp"],"scale":0.5}"""))
        {
            var fractional = schema.BindEffect(document.RootElement); world.Word = 7; world.Actor.Hp = 3;
            bool refused = false; try { fractional(world); } catch (InvalidOperationException) { refused = true; }
            if (!refused || world.Word != 7) throw new Exception("A fractional assignment changed its target.");
        }
        using (var document = JsonDocument.Parse("""[{"op":"copy","path":["word"],"value_path":["other"]},{"path":["word"],"value":9223372036854775807},{"path":["word"],"value":9223372036854775806},{"op":"math","path":["word"],"operator":"add","value":1.0,"bits":16,"signed":false}]"""))
        {
            world.Other = long.MaxValue; schema.BindEffect(document.RootElement[0])(world);
            if (world.Word != long.MaxValue || !schema.BindCondition(document.RootElement[1])(world) || schema.BindCondition(document.RootElement[2])(world)) throw new Exception("Exact integer bindings rounded through double precision.");
            world.Word = 65535; schema.BindEffect(document.RootElement[3])(world); if (world.Word != 0) throw new Exception("An integral JSON float lost source-word arithmetic.");
        }
        Console.WriteLine($"TYPED_STATE_BINDINGS_PASS runtime_bytes={bytes} released_json=1 actual_actor=1 source_word_wrapping=1 rejected_unbound_fields=1");
        {
            FlowResultEffect<BoundWorld, BoundAnswer> result;
            using (var source = JsonDocument.Parse("""[{"op":"copy","scope":"facts","path":["word"],"value_path":["choice"]},{"op":"add","path":["word"],"value":10},{"op":"copy","path":["other"],"value_path":["word"]},{"op":"copy","scope":"facts","path":["enabled"],"value_path":["interrupted"]}]"""))
                result = schema.BindResultEffects<BoundAnswer>(source.RootElement,
                    static name => name == "choice" ? static answer => answer.Choice : throw new ArgumentException("Unknown numeric result."),
                    static name => name == "interrupted" ? static answer => answer.Interrupted : throw new ArgumentException("Unknown boolean result."));
            var answer = new BoundAnswer(3, true); result(world, answer);
            if (world.Word != 13 || world.Other!=13 || !world.Enabled) throw new Exception("A typed result lost its members or reordered interleaved world effects.");
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) result(world, answer);
            long resultBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (resultBytes != 0) throw new Exception("Mixed typed result delivery allocates.");
            Console.WriteLine($"TYPED_MIXED_RESULT_BINDINGS_PASS runtime_bytes={resultBytes} actual_boolean=1 actual_integer=1 released_json=1");
        }
        {
            var spatial=new FlowStateSchema<BoundWorld,int>();
            spatial.Integer("seed",static state=>state.Word,static (state,value)=>state.Word=value);
            spatial.Integer("radius",static state=>state.Other,static (state,value)=>state.Other=value);
            spatial.Number("heading",static state=>state.Position,static (state,value)=>state.Position=value);
            spatial.Number("pitch",static state=>state.Pitch,static (state,value)=>state.Pitch=value);
            spatial.Number("space/x",static state=>state.Space.X,static (state,value)=>state.Space=state.Space with { X=value });
            spatial.Number("space/y",static state=>state.Space.Y,static (state,value)=>state.Space=state.Space with { Y=value });
            spatial.Number("space/z",static state=>state.Space.Z,static (state,value)=>state.Space=state.Space with { Z=value });
            spatial.Record("space",static state=>state.Space,static (state,value)=>state.Space=value,static value=>new BoundVector(value.GetProperty("x").GetDouble(),value.GetProperty("y").GetDouble(),value.GetProperty("z").GetDouble()),"space/x","space/y","space/z");
            Action<BoundWorld> draw,mask,orbit;
            using (var document=JsonDocument.Parse("""[{"op":"random","path":["heading"],"seed_path":["seed"],"maximum":32767},{"op":"math","path":["heading"],"operator":"bit_and","value":4095,"bits":32},{"op":"orbit","path":["space"],"origin_path":["space"],"heading_path":["heading"],"pitch_path":["pitch"],"distance_path":["radius"]}]"""))
            { draw=spatial.BindEffect(document.RootElement[0]); mask=spatial.BindEffect(document.RootElement[1]); orbit=spatial.BindEffect(document.RootElement[2]); }
            var state=new BoundWorld { Word=1 }; draw(state);
            if (state.Word!=1103527590 || state.Position!=16838) throw new Exception("A numeric effect operand changed the original integer RNG sample.");
            mask(state); if (state.Position!=454) throw new Exception("An angular source operand lost its integer mask.");
            foreach (double invalid in new[]{.5,double.NaN,double.PositiveInfinity,4294967296d})
            {
                state.Position=invalid; bool refused=false; try { mask(state); } catch (InvalidOperationException) { refused=true; }
                if (!refused || !state.Position.Equals(invalid)) throw new Exception("A fractional or overflowing angular operand mutated before rejection.");
            }
            foreach (var sample in new[]{(Yaw:0d,Pitch:0d,Expected:new BoundVector(1,2,8)),(Yaw:Math.PI/2,Pitch:0d,Expected:new BoundVector(6,2,3)),(Yaw:0d,Pitch:Math.PI/2,Expected:new BoundVector(1,7,3))})
            {
                state.Space=new(1,2,3); state.Position=sample.Yaw; state.Pitch=sample.Pitch; state.Other=5; orbit(state);
                if (Math.Abs(state.Space.X-sample.Expected.X)>1e-10 || Math.Abs(state.Space.Y-sample.Expected.Y)>1e-10 || Math.Abs(state.Space.Z-sample.Expected.Z)>1e-10) throw new Exception("The source orbit lost its coordinate axes or reused an already-written origin component.");
            }
            state.Space=new(1,2,3); state.Position=double.NaN;
            bool invalidOrbit=false; try { orbit(state); } catch (InvalidOperationException) { invalidOrbit=true; }
            if (!invalidOrbit || state.Space!=new BoundVector(1,2,3)) throw new Exception("An invalid orbit partially wrote its concrete vector.");
            for (int warm=0;warm<64;warm++) { state.Word=1; draw(state); mask(state); orbit(state); }
            long beforeSpatial=GC.GetAllocatedBytesForCurrentThread();
            for (int repeat=0;repeat<10000;repeat++) { state.Word=1; draw(state); mask(state); orbit(state); }
            long spatialBytes=GC.GetAllocatedBytesForCurrentThread()-beforeSpatial;
            if (spatialBytes!=0) throw new Exception("Typed effect geometry allocates during random draws, masks or orbit updates.");
            Console.WriteLine($"TYPED_EFFECT_GEOMETRY_PASS runtime_bytes={spatialBytes} released_json=1 source_rng=1 integer_mask=1 orbit_axes=1 aliased_origin=1 invalid_before_mutation=1");
        }
        {
            var records = new FlowStateSchema<BoundWorld, int>(static (state, _) => state.Notifications++);
            records.Number("first/x", static state => state.First.X, static (state, value) => state.First = state.First with { X = value });
            records.Number("first/y", static state => state.First.Y, static (state, value) => state.First = state.First with { Y = value });
            records.Record("first", static state => state.First, static (state, value) => state.First = value,
                static source => new BoundPoint(source.GetProperty("x").GetDouble(), source.GetProperty("y").GetDouble()), "first/x", "first/y");
            records.Number("second/x", static state => state.Second.X, static (state, value) => state.Second = state.Second with { X = value });
            records.Number("second/y", static state => state.Second.Y, static (state, value) => state.Second = state.Second with { Y = value });
            var writeSecond = records.Record("second", static state => state.Second, static (state, value) => state.Second = value,
                static source => new BoundPoint(source.GetProperty("x").GetDouble(), source.GetProperty("y").GetDouble()), "second/x", "second/y");
            records.Alias("second_alias", "second");
            records.Record("scalar_record", static state => state.Word, static (state, value) => state.Word = value, static source => source.GetInt64());
            foreach (string invalid in new[] {
                """{"op":"copy","path":["scalar_record"],"value_path":["first"]}""",
                """{"op":"copy","path":["second"],"value_path":["first"],"scale":2}""",
                """{"op":"copy","path":["second"],"value_path":["missing"]}""" })
            {
                using var source = JsonDocument.Parse(invalid); bool refused = false;
                try { records.BindEffect(source.RootElement); } catch (ArgumentException) { refused = true; }
                if (!refused) throw new Exception("An incompatible record mutation was accepted.");
            }
            Action<BoundWorld> set, copy, component; Predicate<BoundWorld> selected, sameRecord, differentRecord, literalRecord;
            using (var source = JsonDocument.Parse("""[{"op":"set","path":["first"],"value":{"x":7,"y":9}},{"op":"copy","path":["second_alias"],"value_path":["first"]},{"op":"set","path":["second","x"],"value":5},{"path":["second","x"],"value":7}]"""))
            {
                set = records.BindEffect(source.RootElement[0]); copy = records.BindEffect(source.RootElement[1]); component = records.BindEffect(source.RootElement[2]);
                records.ObserveEvent(0); selected = records.BindCondition(source.RootElement[3]); records.EndObservation();
            }
            using (var source=JsonDocument.Parse("""[{"path":["second_alias"],"value_path":["first"]},{"path":["second"],"op":"ne","value_path":["first"]},{"path":["second"],"value":{"x":7,"y":9}}]"""))
            {
                sameRecord=records.BindCondition(source.RootElement[0]); differentRecord=records.BindCondition(source.RootElement[1]); literalRecord=records.BindCondition(source.RootElement[2]);
            }
            foreach (string invalid in new[]{"""{"path":["second"],"value_path":["scalar_record"]}""","""{"path":["second"],"value_path":["second","x"]}"""})
            {
                using var source=JsonDocument.Parse(invalid); bool refused=false;
                try { records.BindCondition(source.RootElement); } catch (ArgumentException) { refused=true; }
                if (!refused) throw new Exception("An incompatible record predicate was accepted.");
            }
            records.Seal(); var state = new BoundWorld(); set(state); copy(state);
            if (!sameRecord(state) || differentRecord(state) || !literalRecord(state)) throw new Exception("Concrete record predicates lost equality, inversion or a released literal.");
            if (!selected(state) || state.Second != new BoundPoint(7, 9) || state.Notifications != 1) throw new Exception("Whole-record writes did not notify component observers.");
            copy(state); if (state.Notifications != 1) throw new Exception("An unchanged record published a change.");
            component(state); if (selected(state) || state.Second.Y != 9 || state.Notifications != 2) throw new Exception("Component assignment diverged from its owning record.");
            if (sameRecord(state) || !differentRecord(state) || literalRecord(state)) throw new Exception("Record predicates retained a stale position.");
            for (int iteration = 0; iteration < 32; iteration++) { set(state); copy(state); component(state); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++)
            {
                set(state); copy(state);
                if (!sameRecord(state) || differentRecord(state) || !literalRecord(state)) throw new Exception("Record predicates lost a current value.");
                component(state);
            }
            long recordBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (recordBytes != 0 || state.First != new BoundPoint(7, 9) || state.Second != new BoundPoint(5, 9)) throw new Exception("Compiled record assignment allocates or retained a second state model.");
            Console.WriteLine($"TYPED_RECORD_BINDINGS_PASS runtime_bytes={recordBytes} released_json=1 actual_struct=1 component_observers=1 unchanged_silent=1");
            FlowResultEffect<BoundWorld, BoundPoint> recordResult;
            using (var source = JsonDocument.Parse("""[{"op":"copy","scope":"facts","path":["second_alias"],"value_path":["point"]}]"""))
                recordResult = records.BindRecordResultEffects<BoundPoint, BoundPoint>(source.RootElement,
                    static name => name == "point" ? static point => point : throw new ArgumentException("Unbound record result."));
            foreach (string invalid in new[] {
                """[{"op":"copy","scope":"facts","path":["scalar_record"],"value_path":["point"]}]""",
                """[{"op":"copy","scope":"facts","path":["second"],"value_path":["point"],"bits":16}]""",
                """[{"op":"copy","scope":"facts","path":["second"],"value_path":["missing"]}]""" })
            {
                using var source = JsonDocument.Parse(invalid); bool recordRejected = false;
                try { records.BindRecordResultEffects<BoundPoint, BoundPoint>(source.RootElement, static name => name == "point" ? static point => point : throw new ArgumentException("Unbound record result.")); }
                catch (ArgumentException) { recordRejected = true; }
                if (!recordRejected) throw new Exception("An incompatible typed record result was accepted.");
            }
            var captured = new BoundPoint(7, 9); int notifications = state.Notifications;
            recordResult(state, captured); recordResult(state, captured);
            if (state.Second != captured || state.Notifications != notifications + 1) throw new Exception("Record completion lost component notifications or published an unchanged value.");
            writeSecond(state, new(3, 9));
            if (state.Second != new BoundPoint(3, 9) || state.Notifications != notifications + 2) throw new Exception("A native owner write bypassed its bound record observers.");
            for (int warm = 0; warm < 32; warm++) { recordResult(state, captured); writeSecond(state, new(3, 9)); }
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 10000; iteration++) { recordResult(state, captured); writeSecond(state, new(3, 9)); }
            long recordResultBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (recordResultBytes != 0) throw new Exception("Typed record completion allocates.");
            Console.WriteLine($"TYPED_RECORD_RESULT_PASS runtime_bytes={recordResultBytes} released_json=1 native_owner_write=1 component_observers=1 typed_alias=1 rejected_incompatible=1");
        }
        {
            // Synthetic octant (table[i]=i/2) so each expected angle is derivable by hand; no retail data.
            var octant = new long[1025]; for (int index = 0; index < octant.Length; index++) octant[index] = index / 2;
            var shortOctant = new long[10];
            var angles = new FlowStateSchema<BoundWorld, int>();
            angles.Integer("y", static state => state.Word, static (state, value) => state.Word = value);
            angles.Integer("x", static state => state.Other, static (state, value) => state.Other = value);
            angles.Integer("result", static state => state.Actor.Hp, static (state, value) => state.Actor.Hp = value);
            angles.IntegerSequence("octant", _ => octant.Length, (_, index) => octant[index]);
            angles.IntegerSequence("short_octant", _ => shortOctant.Length, (_, index) => shortOctant[index]);
            Action<BoundWorld> angle, literal, undersized;
            using (var source = JsonDocument.Parse("""
                [{"op":"angle","path":["result"],"y_path":["y"],"x_path":["x"],"table_path":["octant"],"bits":16,"signed":true},
                 {"op":"angle","path":["result"],"y":-1,"x":-2,"table_path":["octant"],"bits":16,"signed":false},
                 {"op":"angle","path":["result"],"y_path":["y"],"x_path":["x"],"table_path":["short_octant"]}]
                """))
            { angle = angles.BindEffect(source.RootElement[0]); literal = angles.BindEffect(source.RootElement[1]); undersized = angles.BindEffect(source.RootElement[2]); }
            var angleState = new BoundWorld();
            foreach (var sample in new (long Y, long X, long Angle)[] {
                (0, 0, 0), (0, 5, 0), (5, 0, 1024), (1, 2, 256), (2, 1, 768), (3, 3, 512),
                (1, -2, 1792), (-1, 2, -256), (-1, -2, -1792), (0, -7, 2048), (-5, 0, -1024),
                (0x300000, 0x600000, 256), (0x600000, 0x300000, 768) })
            {
                angleState.Word = sample.Y; angleState.Other = sample.X; angle(angleState);
                if (angleState.Actor.Hp != sample.Angle) throw new Exception($"The octant arctangent lost a quadrant, octant or ratio branch: {sample}.");
            }
            literal(angleState); if (angleState.Actor.Hp != 65536 - 1792) throw new Exception("An unsigned angle did not wrap to its source width.");
            angleState.Actor.Hp = 77; angleState.Word = 1; angleState.Other = 2; bool rejectedTable = false;
            try { undersized(angleState); } catch (InvalidOperationException) { rejectedTable = true; }
            if (!rejectedTable || angleState.Actor.Hp != 77) throw new Exception("An undersized octant table partially changed its destination.");
            for (int warm = 0; warm < 64; warm++) { angleState.Word = warm; angleState.Other = 31 - warm; angle(angleState); }
            long angleBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int y = -256; y < 256; y++) for (int x = -64; x < 64; x++) { angleState.Word = y; angleState.Other = x; angle(angleState); }
            long angleBytes = GC.GetAllocatedBytesForCurrentThread() - angleBefore;
            if (angleBytes != 0) throw new Exception("Compiled octant arctangent allocates.");
            Console.WriteLine($"TYPED_ANGLE_PASS runtime_bytes={angleBytes} quadrants=4 octants=2 large_ratio=1 width=1 undersized_rejected=1");
        }
        {
            var waves = new FlowStateSchema<BoundWorld, int>();
            waves.Integer("phase", static state => state.Word, static (state, value) => state.Word = value);
            waves.Integer("amplitude", static state => state.Other, static (state, value) => state.Other = value);
            waves.Integer("result", static state => state.Actor.Hp, static (state, value) => state.Actor.Hp = value);
            waves.Number("nonfinite", static state => state.Position, static (state, value) => state.Position = value);
            Action<BoundWorld> sine, cosine, nonfinite;
            using (var source = JsonDocument.Parse("""
                [{"op":"wave","path":["result"],"shape":"sine","phase_path":["phase"],"amplitude_path":["amplitude"],"period":4096,"quantum":0.000244140625,"rounding":"floor"},
                 {"op":"wave","path":["result"],"shape":"cosine","phase_path":["phase"],"amplitude_path":["amplitude"],"period":4096,"quantum":0.000244140625,"rounding":"floor"},
                 {"op":"wave","path":["result"],"shape":"sine","phase_path":["nonfinite"],"rounding":"floor"}]
                """))
            { sine = waves.BindEffect(source.RootElement[0]); cosine = waves.BindEffect(source.RootElement[1]); nonfinite = waves.BindEffect(source.RootElement[2]); }
            var waveState = new BoundWorld();
            // Independent integer samples from the source Q12 sine/cosine table and signed arithmetic shift.
            foreach (var sample in new (long Phase, long Gain, long Sin, long Cos)[] {
                (0, 17, 0, 17), (1024, 17, 17, 0), (2048, 17, 0, -17), (3072, 17, -17, 0),
                (1, 32767, 47, 32767), (3, 32767, 151, 32767), (3, -32768, -152, -32768),
                (11, 32767, 551, 32759), (512, 17, 12, 12), (512, -17, -13, -13),
                (-1, 32767, -48, 32767), (4097, 32767, 47, 32767), (32767, -32768, 48, -32768) })
            {
                waveState.Word = sample.Phase; waveState.Other = sample.Gain; sine(waveState);
                if (waveState.Actor.Hp != sample.Sin) throw new Exception("Quantized sine lost a source table value or signed floor.");
                cosine(waveState); if (waveState.Actor.Hp != sample.Cos) throw new Exception("Quantized cosine lost a source table value or phase wrapping.");
            }
            waveState.Actor.Hp = 77; waveState.Position = double.NaN; bool rejectedWave = false;
            try { nonfinite(waveState); } catch (InvalidOperationException) { rejectedWave = true; }
            if (!rejectedWave || waveState.Actor.Hp != 77) throw new Exception("A nonfinite wave partially changed its destination.");
            waveState.Other = 32767;
            for (int warm = 0; warm < 64; warm++) { waveState.Word = warm; sine(waveState); cosine(waveState); }
            long waveBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int phase = -4096; phase < 65536; phase++) { waveState.Word = phase; sine(waveState); cosine(waveState); }
            long waveBytes = GC.GetAllocatedBytesForCurrentThread() - waveBefore;
            if (waveBytes != 0) throw new Exception("Compiled periodic arithmetic allocates.");
            Console.WriteLine($"TYPED_WAVE_PASS runtime_bytes={waveBytes} evaluations=139264 source_q12=1 signed_floor=1 phase_wrap=1 released_json=1 invalid_before_mutation=1");
        }
    }
}
