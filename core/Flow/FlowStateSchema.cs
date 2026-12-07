using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Wol.Engine.Flow;

/// <summary>Load-time names for concrete state accessors. Programs retain the bound accessors, never paths or mutable value tables.</summary>
public interface IFlowDependencyBindings
{
    void ObserveEvent(int slot);
    void EndObservation();
}

public class FlowStateSchema<TWorld, TPresentation> : IFlowBindings<TWorld, TPresentation>, IFlowDependencyBindings, IFlowDelayBindings<TWorld> where TWorld : class where TPresentation : struct
{
    private readonly HashSet<string> _eventClocks = new(StringComparer.Ordinal);
    private int[] _clockObservers = [];
    public ReadOnlySpan<int> ClockObservers => _clockObservers;
    private readonly HashSet<string> _readOnly = new(StringComparer.Ordinal);
    private readonly HashSet<string> _addresses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Func<TWorld, long> Read, Action<TWorld, long> Write)> _integers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Func<TWorld, double> Read, Action<TWorld, double> Write)> _numbers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Func<TWorld, bool> Read, Action<TWorld, bool> Write)> _booleans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Func<TWorld, string> Read, Action<TWorld, string> Write)> _text = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IRecordBinding> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Func<TWorld, long, bool> Add, Func<TWorld, long, bool> Remove)> _memberships = new(StringComparer.Ordinal);

    // These are compiler bindings, never containers for live world values.
    private interface IRecordBinding
    {
        Action<TWorld> Set(JsonElement literal);
        Action<TWorld> Copy(IRecordBinding source);
        Predicate<TWorld> Equal(JsonElement literal);
        Predicate<TWorld> Equal(IRecordBinding source);
        void Load(TWorld world, JsonElement literal);
    }
    private sealed class RecordBinding<TValue>(Func<TWorld, TValue> read, Action<TWorld, TValue> write, Func<JsonElement, TValue> parse) : IRecordBinding where TValue : struct, IEquatable<TValue>
    {
        public void Assign(TWorld world, TValue value) => write(world, value);
        public Action<TWorld> Set(JsonElement literal)
        {
            TValue value = parse(literal); var assign = write;
            return world => assign(world, value);
        }
        public Action<TWorld> Copy(IRecordBinding source)
        {
            if (source is not RecordBinding<TValue> typed) throw new ArgumentException("Record assignment requires matching concrete types.");
            var obtain = typed.Read; var assign = write;
            return world => assign(world, obtain(world));
        }
        private Func<TWorld, TValue> Read => read;
        public Predicate<TWorld> Equal(JsonElement literal)
        {
            TValue expected=parse(literal); var obtain=read;
            return world=>obtain(world).Equals(expected);
        }
        public Predicate<TWorld> Equal(IRecordBinding source)
        {
            if (source is not RecordBinding<TValue> typed) throw new ArgumentException("Record comparison requires matching concrete types.");
            var left=read; var right=typed.Read;
            return world=>left(world).Equals(right(world));
        }
        public void Load(TWorld world, JsonElement literal) => write(world, parse(literal));
    }

    private readonly Dictionary<string, (Func<TWorld, int> Count, Func<TWorld, int, long> Read, Action<TWorld, int, long>? Write)> _sequences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<int>> _observers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _readDependencies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private bool _observationStarted;
    private readonly Action<TWorld, int>? _changed;
    private int _observing = -1;
    private bool _sealed;

    public FlowStateSchema(Action<TWorld, int>? changed = null) { _changed = changed; }
    public void ObserveEvent(int slot)
    {
        if (slot < 0 || _observing >= 0 || _sealed) throw new InvalidOperationException("Invalid authoring dependency scope.");
        _observing = slot; _observationStarted = true;
    }
    public void EndObservation() { _observing = -1; }
    public void Seal()
    {
        if (_observing >= 0) throw new InvalidOperationException("A dependency scope is still open.");
        var clocks = new List<int>();
        foreach (string address in _eventClocks) foreach (int slot in _observers[address]) if (!clocks.Contains(slot)) clocks.Add(slot);
        _clockObservers = clocks.ToArray();
        _sealed = true; foreach (var observers in _observers.Values) observers.TrimExcess();
    }
    /// <summary>Release load-time address indexes after programs and initial state have been bound.</summary>
    public void ReleaseAuthoring()
    {
        if (!_sealed || _observing>=0) throw new InvalidOperationException("Finish binding and seal the schema before releasing its authoring indexes.");
        _integers.Clear();_integers.TrimExcess();_numbers.Clear();_numbers.TrimExcess();_booleans.Clear();_booleans.TrimExcess();_text.Clear();_text.TrimExcess();
        _records.Clear();_records.TrimExcess();_memberships.Clear();_memberships.TrimExcess();_sequences.Clear();_sequences.TrimExcess();
        _observers.Clear();_observers.TrimExcess();_readDependencies.Clear();_readDependencies.TrimExcess();_aliases.Clear();_aliases.TrimExcess();
        _eventClocks.Clear();_eventClocks.TrimExcess();_readOnly.Clear();_readOnly.TrimExcess();_addresses.Clear();_addresses.TrimExcess();
    }

    public Action<TWorld, long> Integer(string address, Func<TWorld, long> read, Action<TWorld, long> write)
    {
        ArgumentNullException.ThrowIfNull(read); ArgumentNullException.ThrowIfNull(write);
        if (_sealed || !_addresses.Add(address)) throw new ArgumentException("A state address is sealed or already registered: " + address);
        var observers = new List<int>(); _observers.Add(address, observers); var dispatch = _changed;
        Action<TWorld, long> boundWrite = write;
        if (dispatch != null) boundWrite = (world, value) =>
        {
            var previous = read(world); write(world, value);
            if (read(world) != previous) foreach (int slot in observers) dispatch(world, slot);
        };
        _integers.Add(address, (read, boundWrite));
        return boundWrite;
    }
    public void Number(string address, Func<TWorld, double> read, Action<TWorld, double> write)
    {
        ArgumentNullException.ThrowIfNull(read); ArgumentNullException.ThrowIfNull(write);
        if (_sealed || !_addresses.Add(address)) throw new ArgumentException("A state address is sealed or already registered: " + address);
        var observers = new List<int>(); _observers.Add(address, observers); var dispatch = _changed;
        Action<TWorld, double> boundWrite = write;
        if (dispatch != null) boundWrite = (world, value) =>
        {
            var previous = read(world); write(world, value);
            if (read(world) != previous) foreach (int slot in observers) dispatch(world, slot);
        };
        _numbers.Add(address, (read, boundWrite));
    }
    public Action<TWorld, bool> Boolean(string address, Func<TWorld, bool> read, Action<TWorld, bool> write)
    {
        ArgumentNullException.ThrowIfNull(read); ArgumentNullException.ThrowIfNull(write);
        if (_sealed || !_addresses.Add(address)) throw new ArgumentException("A state address is sealed or already registered: " + address);
        var observers = new List<int>(); _observers.Add(address, observers); var dispatch = _changed;
        Action<TWorld, bool> boundWrite = write;
        if (dispatch != null) boundWrite = (world, value) =>
        {
            var previous = read(world); write(world, value);
            if (read(world) != previous) foreach (int slot in observers) dispatch(world, slot);
        };
        _booleans.Add(address, (read, boundWrite));
        return boundWrite;
    }
    public void Text(string address, Func<TWorld, string> read, Action<TWorld, string> write)
    {
        ArgumentNullException.ThrowIfNull(read); ArgumentNullException.ThrowIfNull(write);
        if (_sealed || !_addresses.Add(address)) throw new ArgumentException("A state address is sealed or already registered: " + address);
        var observers = new List<int>(); _observers.Add(address, observers); var dispatch = _changed;
        Action<TWorld, string> boundWrite = write;
        if (dispatch != null) boundWrite = (world, value) =>
        {
            var previous = read(world); write(world, value);
            if (read(world) != previous) foreach (int slot in observers) dispatch(world, slot);
        };
        _text.Add(address, (read, boundWrite));
    }

    /// <summary>Bind a concrete value on its owner, such as a position or a box style. The parser runs only while loading.</summary>
    public Action<TWorld, TValue> Record<TValue>(string address, Func<TWorld, TValue> read, Action<TWorld, TValue> write, Func<JsonElement, TValue> parse, params string[] components) where TValue : struct, IEquatable<TValue>
    {
        ArgumentNullException.ThrowIfNull(read); ArgumentNullException.ThrowIfNull(write); ArgumentNullException.ThrowIfNull(parse);
        if (_sealed || _observationStarted || _addresses.Contains(address)) throw new ArgumentException("A record binding is sealed, already observed or registered: " + address);
        foreach (string component in components) if (!_addresses.Contains(component)) throw new ArgumentException("A record component has no scalar binding: " + component);
        _addresses.Add(address); var observers = new List<int>(); _observers.Add(address, observers); var dispatch = _changed;
        Action<TWorld, TValue> assign = write;
        if (dispatch != null) assign = (world, value) =>
        {
            TValue previous = read(world); write(world, value);
            if (!read(world).Equals(previous)) foreach (int slot in observers) dispatch(world, slot);
        };
        _records.Add(address, new RecordBinding<TValue>(read, assign, parse));
        foreach (string component in components) { ReadDependency(address, component); ReadDependency(component, address); }
        return assign;
    }

    /// <summary>Bind an ordered view of actual records; no membership array is materialized.</summary>
    public void IntegerSequence(string address, Func<TWorld, int> count, Func<TWorld, int, long> read)
    {
        ArgumentNullException.ThrowIfNull(count); ArgumentNullException.ThrowIfNull(read);
        if (_sealed || !_addresses.Add(address)) throw new ArgumentException("A state sequence is sealed or already registered: " + address);
        _sequences.Add(address, (count, read, null)); _observers.Add(address, new()); _readOnly.Add(address);
    }

    /// <summary>Membership changes act on the sequence's actual owner; no replacement array or record bank is created.</summary>
    public void IntegerMembership(string address, Func<TWorld, long, bool> add, Func<TWorld, long, bool> remove)
    {
        ArgumentNullException.ThrowIfNull(add); ArgumentNullException.ThrowIfNull(remove);
        if (_sealed || _observationStarted || !_sequences.ContainsKey(address) || !_memberships.TryAdd(address, (add, remove))) throw new ArgumentException("Invalid, duplicate or observed membership binding.");
        _readOnly.Remove(address);
    }

    /// <summary>Bind indexed writes directly to the owning records; neither reads nor writes materialize an array view.</summary>
    public void IntegerSequence(string address, Func<TWorld, int> count, Func<TWorld, int, long> read, Action<TWorld, int, long> write)
    {
        ArgumentNullException.ThrowIfNull(count); ArgumentNullException.ThrowIfNull(read); ArgumentNullException.ThrowIfNull(write);
        if (_sealed || !_addresses.Add(address)) throw new ArgumentException("A state sequence is sealed or already registered: " + address);
        var observers = new List<int>(); _observers.Add(address, observers); var dispatch = _changed;
        Action<TWorld, int, long> boundWrite = write;
        if (dispatch != null) boundWrite = (world, index, value) =>
        {
            long previous = read(world, index); write(world, index, value);
            if (read(world, index) != previous) foreach (int slot in observers) dispatch(world, slot);
        };
        _sequences.Add(address, (count, read, boundWrite));
    }

    /// <summary>A constant element address views the existing sequence; it owns neither a value nor a second notification bank.</summary>
    public void IntegerElement(string address, string sequenceAddress, int index)
    {
        if (_sealed || index < 0 || !_sequences.TryGetValue(sequenceAddress, out var sequence) || !_addresses.Add(address)) throw new ArgumentException("Invalid or duplicate indexed element binding.");
        Func<TWorld, long> read = world => index < sequence.Count(world) ? sequence.Read(world, index) : throw new InvalidOperationException("A bound element is outside its owning sequence.");
        Action<TWorld, long> write = (world, value) =>
        {
            if (sequence.Write == null || index >= sequence.Count(world)) throw new InvalidOperationException("A bound element is not writable in its owning sequence.");
            sequence.Write(world, index, value);
        };
        _integers.Add(address, (read, write)); _observers.Add(address, _observers[sequenceAddress]); _aliases.Add(address, sequenceAddress);
        if (sequence.Write == null) _readOnly.Add(address);
    }

    /// <summary>An import alias shares the exact typed accessors and subscriber bank; it owns no value.</summary>
    public void Alias(string address, string target)
    {
        if (_sealed || !_observers.TryGetValue(target, out var observers) || _addresses.Contains(address)) throw new ArgumentException("Invalid or duplicate field alias.");
        _addresses.Add(address); _observers.Add(address, observers); _aliases.Add(address, target);
        if (_integers.TryGetValue(target, out var integer)) _integers.Add(address, integer);
        else if (_numbers.TryGetValue(target, out var number)) _numbers.Add(address, number);
        else if (_booleans.TryGetValue(target, out var boolean)) _booleans.Add(address, boolean);
        else if (_text.TryGetValue(target, out var text)) _text.Add(address, text);
        else if (_records.TryGetValue(target, out var record)) _records.Add(address, record);
        else _sequences.Add(address, _sequences[target]);
        if (_readOnly.Contains(target)) _readOnly.Add(address);
        if (_eventClocks.Contains(target)) _eventClocks.Add(address);
        if (_memberships.TryGetValue(target, out var membership)) _memberships.Add(address, membership);
    }

    /// <summary>A derived view also reads another owner's field. Resolve that dependency to actual subscribers at compile time.</summary>
    public void ReadDependency(string address, string source)
    {
        if (_sealed || _observationStarted || !_addresses.Contains(address) || !_addresses.Contains(source)) throw new ArgumentException("Read dependencies must name declared fields before program compilation.");
        if (!_readDependencies.TryGetValue(address, out var dependencies)) { dependencies = new(); _readDependencies.Add(address, dependencies); }
        if (!dependencies.Contains(source)) dependencies.Add(source);
    }
    private void ObserveField(string address)
    {
        if (_observing < 0 || !_observers.TryGetValue(address, out var observers)) return;
        if (!observers.Contains(_observing)) observers.Add(_observing);
        if (!_readDependencies.ContainsKey(address) && !_aliases.ContainsKey(address)) return;
        // Compiler work only. Programs retain the resulting subscriber lists, never this traversal or its addresses.
        var pending = new Stack<string>(); var seen = new HashSet<string>(StringComparer.Ordinal); pending.Push(address);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current)) continue;
            var subscribers = _observers[current]; if (!subscribers.Contains(_observing)) subscribers.Add(_observing);
            if (_aliases.TryGetValue(current, out var target)) pending.Push(target);
            if (_readDependencies.TryGetValue(current, out var dependencies)) foreach (string source in dependencies) pending.Push(source);
        }
    }

    public void ReadOnlyBoolean(string address,Func<TWorld,bool> read)
    {
        Boolean(address,read,static (_,_)=>throw new InvalidOperationException("A derived boolean view cannot be assigned.")); _readOnly.Add(address);
    }
    public void ReadOnlyText(string address,Func<TWorld,string> read)
    {
        Text(address,read,static (_,_)=>throw new InvalidOperationException("A derived text view cannot be assigned."));_readOnly.Add(address);
    }
    public void ReadOnlyInteger(string address, Func<TWorld, long> read, bool advancesWithEventClock = false)
    {
        Integer(address, read, static (_, _) => throw new InvalidOperationException("A source clock cannot be assigned."));
        _readOnly.Add(address); if (advancesWithEventClock) _eventClocks.Add(address);
    }

    /// <summary>Import a scalar into its actual typed owner. The serialized value is never retained.</summary>
    public void LoadValue(TWorld world, string address, JsonElement value)
    {
        if (_readOnly.Contains(address)) throw new ArgumentException("An imported field is read-only: " + address);
        if (_integers.TryGetValue(address, out var integer))
        {
            if (value.TryGetInt64(out long exact)) { integer.Write(world, exact); return; }
            double number = value.GetDouble();
            if (!double.IsFinite(number) || number != Math.Truncate(number) || number < long.MinValue || number >= 9223372036854775808d) throw new ArgumentException("Invalid imported integer.");
            integer.Write(world, (long)number); return;
        }
        if (_numbers.TryGetValue(address, out var numberField)) { double number = value.GetDouble(); if (!double.IsFinite(number)) throw new ArgumentException("Invalid imported number."); numberField.Write(world, number); return; }
        if (_booleans.TryGetValue(address, out var boolean)) { boolean.Write(world, value.GetBoolean()); return; }
        if (_text.TryGetValue(address, out var text)) { text.Write(world, value.GetString() ?? throw new ArgumentException("Null imported text.")); return; }
        if (_records.TryGetValue(address, out var record)) { record.Load(world, value); return; }
        throw new ArgumentException("No imported state binding: " + address);
    }

    // Address construction is authoring work. Neither it nor these indexes runs in a compiled program.
    protected string Address(JsonElement path)
    {
        var parts = new string[path.GetArrayLength()]; int index = 0;
        foreach (var part in path.EnumerateArray())
        {
            parts[index++] = part.ValueKind == JsonValueKind.String ? part.GetString()! : part.GetInt64().ToString(CultureInfo.InvariantCulture);
            if (parts[index - 1].Contains('/')) throw new ArgumentException("A field path contains an ambiguous component.");
        }
        return string.Join('/', parts);
    }

    protected Func<TWorld, long> IntegerPath(JsonElement path, bool observe = false)
    {
        string address = Address(path);
        if (!_integers.TryGetValue(address, out var field)) throw new ArgumentException("No integer state binding: " + address);
        if (observe) ObserveField(address);
        return field.Read;
    }
    protected Func<TWorld, double> NumberPath(JsonElement path, bool observe = false, string? component = null)
    {
        string address = Address(path) + (component == null ? "" : "/" + component);
        if (observe) ObserveField(address);
        if (_numbers.TryGetValue(address, out var field)) return field.Read;
        if (_integers.TryGetValue(address, out var integer)) return world => integer.Read(world);
        throw new ArgumentException("No numeric state binding: " + address);
    }
    protected Func<TWorld,bool> BooleanPath(JsonElement path,bool observe=false)
    {
        string address=Address(path); if (observe) ObserveField(address);
        return _booleans.TryGetValue(address,out var field) ? field.Read : throw new ArgumentException("No boolean state binding: "+address);
    }
    protected Func<TWorld, string> TextPath(JsonElement path, bool observe = false)
    {
        string address = Address(path); if (observe) ObserveField(address);
        return _text.TryGetValue(address, out var field) ? field.Read : throw new ArgumentException("No text state binding: " + address);
    }
    protected Func<TWorld, long> IntegerLiteral(JsonElement authored)
    {
        long value;
        if (!authored.TryGetInt64(out value))
        {
            double number = authored.GetDouble();
            if (!double.IsFinite(number) || number != Math.Truncate(number) || number < long.MinValue || number >= 9223372036854775808d) throw new ArgumentException("An integer literal is fractional or out of range.");
            value = (long)number;
        }
        return _ => value;
    }
    protected Func<TWorld, double> NumberLiteral(JsonElement authored)
    {
        double value = authored.GetDouble(); if (!double.IsFinite(value)) throw new ArgumentException("A numeric literal is not finite."); return _ => value;
    }
    protected Func<TWorld, long> IntegerValue(JsonElement expression, bool observe = false)
    {
        if (!expression.TryGetProperty("index_path", out var selected)) return expression.TryGetProperty("value_path", out var path) ? IntegerPath(path, observe) : IntegerLiteral(expression.GetProperty("value"));
        string address = Address(expression.GetProperty("value_path"));
        if (!_sequences.TryGetValue(address, out var sequence)) throw new ArgumentException("No indexed integer binding: " + address);
        if (observe) ObserveField(address);
        var index = IntegerPath(selected, observe);
        bool fallback = expression.TryGetProperty("default", out var defaultValue); var defaultRead = fallback ? IntegerLiteral(defaultValue) : null;
        return world =>
        {
            long offset = index(world);
            if (offset < 0 || offset >= sequence.Count(world)) return fallback ? defaultRead!(world) : throw new InvalidOperationException("An indexed read is outside the owning sequence.");
            return sequence.Read(world, (int)offset);
        };
    }
    protected Func<TWorld, double> NumberValue(JsonElement expression, bool observe = false)
    {
        if (expression.TryGetProperty("index_path", out _)) { var read = IntegerValue(expression, observe); return world => read(world); }
        return expression.TryGetProperty("value_path", out var path) ? NumberPath(path, observe) : NumberLiteral(expression.GetProperty("value"));
    }

    /// <summary>Bind the source duration once. Execution reads the actual scalar, never the authored path.</summary>
    public Func<TWorld, long> BindDelay(JsonElement command)
    {
        foreach (var property in command.EnumerateObject()) if (property.Name is not ("type" or "args" or "args_from" or "await")) throw new ArgumentException("Unbound delay property: " + property.Name);
        if (command.GetProperty("type").GetString() != "wait") throw new ArgumentException("A clock binding requires a wait command.");
        var args = command.GetProperty("args");
        foreach (var property in args.EnumerateObject()) if (property.Name is not ("ticks" or "pause_clock")) throw new ArgumentException("Unbound delay argument: " + property.Name);
        if (args.TryGetProperty("pause_clock",out var pause)) _=pause.GetBoolean();
        if (command.TryGetProperty("args_from", out var operands))
        {
            foreach (var property in operands.EnumerateObject()) if (property.Name != "ticks") throw new ArgumentException("Unbound delay operand: " + property.Name);
            if (operands.TryGetProperty("ticks", out var path))
            {
                string address = Address(path);
                if (_integers.TryGetValue(address, out var integer)) return world => { long value = integer.Read(world); if (value < 0) throw new InvalidOperationException("A source wait cannot be negative."); return value; };
                if (_numbers.TryGetValue(address, out var number)) return world => { double value = number.Read(world); if (!double.IsFinite(value) || value < 0 || value != Math.Truncate(value) || value >= 9223372036854775808d) throw new InvalidOperationException("A source wait must contain nonnegative whole ticks."); return (long)value; };
                throw new ArgumentException("No source-clock operand binding: " + address);
            }
        }
        double literal = args.GetProperty("ticks").GetDouble();
        if (!double.IsFinite(literal) || literal < 0 || literal != Math.Truncate(literal) || literal >= 9223372036854775808d) throw new ArgumentException("A source wait must contain nonnegative whole ticks.");
        long ticks = (long)literal; return _ => ticks;
    }

    public virtual Action<TWorld> BindEffect(JsonElement effect)
    {
        string address = Address(effect.GetProperty("path")), operation = effect.GetProperty("op").GetString()!;
        if (operation=="require")
        {
            foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "minimum" or "maximum" or "message")) throw new ArgumentException("Unbound range requirement: "+property.Name);
            var read=NumberPath(effect.GetProperty("path"));
            double minimum=effect.GetProperty("minimum").GetDouble(),maximum=effect.GetProperty("maximum").GetDouble();
            string message=effect.GetProperty("message").GetString()??throw new ArgumentException("A range requirement needs its diagnostic.");
            if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || minimum>maximum || message.Length==0) throw new ArgumentException("Invalid required value range.");
            return world=> { double value=read(world); if (!double.IsFinite(value) || value<minimum || value>maximum) throw new InvalidOperationException(message); };
        }
        if (_readOnly.Contains(address)) throw new ArgumentException("A mutation targets a read-only field: " + address);
        foreach (var property in effect.EnumerateObject())
        {
            bool accepted = property.Name is "op" or "path" || operation switch
            {
                "set" => property.Name == "value",
                "copy" => property.Name is "value_path" or "scale" or "offset" or "rounding" or "bits" or "signed" or "index_path" or "default" or "target_index_path",
                "add" => property.Name is "value" or "minimum" or "maximum",
                "math" => property.Name is "value" or "value_path" or "operator" or "bits" or "signed" or "minimum" or "maximum",
                "wave" => property.Name is "shape" or "phase" or "phase_path" or "amplitude" or "amplitude_path" or "period" or "quantum" or "rounding" or "bits" or "signed",
                "random" => property.Name is "maximum" or "seed_path",
                "angle" => property.Name is "y" or "y_path" or "x" or "x_path" or "table_path" or "bits" or "signed",
                "orbit" => property.Name is "origin_path" or "heading_path" or "pitch_path" or "distance_path",
                "array_fill" => property.Name is "value_path" or "value",
                "array_find" => property.Name is "value_path" or "needle_path" or "value",
                "array_set" => property.Name is "index_path" or "value_path" or "value",
                "array_add" => property.Name is "value_path" or "value" or "unique" or "maximum_count",
                "array_remove" => property.Name is "value_path" or "value",
                _ => false
            };
            if (!accepted) throw new ArgumentException("Unbound mutation property: " + property.Name);
        }
        if (effect.TryGetProperty("default", out _) && !effect.TryGetProperty("index_path", out _)) throw new ArgumentException("A default requires an indexed source read.");
        if (operation is "array_add" or "array_remove")
        {
            if (!_memberships.TryGetValue(address, out var membership)) throw new ArgumentException("A membership mutation has no bound owner.");
            bool adding = operation == "array_add";
            if (adding && (!effect.TryGetProperty("unique", out var unique) || !unique.GetBoolean())) throw new ArgumentException("A membership owner requires unique entries.");
            int maximum = effect.TryGetProperty("maximum_count", out var countLimit) ? countLimit.GetInt32() : int.MaxValue;
            if (maximum < 0) throw new ArgumentException("Invalid membership capacity.");
            var value = IntegerValue(effect); var mutate = adding ? membership.Add : membership.Remove; var count = _sequences[address].Count;
            var observers = _observers[address]; var dispatch = _changed;
            return world =>
            {
                long selected = value(world);
                if (adding && count(world) >= maximum) return;
                if (mutate(world, selected) && dispatch != null) foreach (int slot in observers) dispatch(world, slot);
            };
        }
        if (operation == "wave")
        {
            Func<double, double> shape = effect.GetProperty("shape").GetString() switch { "sine" => Math.Sin, "cosine" => Math.Cos, _ => throw new ArgumentException("Unknown wave shape.") };
            bool phaseBound = effect.TryGetProperty("phase_path", out var phasePath), phaseLiteral = effect.TryGetProperty("phase", out var phaseValue);
            if (phaseBound == phaseLiteral) throw new ArgumentException("A wave needs exactly one phase operand.");
            var phase = phaseBound ? NumberPath(phasePath) : NumberLiteral(phaseValue);
            bool amplitudeBound = effect.TryGetProperty("amplitude_path", out var amplitudePath), amplitudeLiteral = effect.TryGetProperty("amplitude", out var amplitudeValue);
            if (amplitudeBound && amplitudeLiteral) throw new ArgumentException("A wave has duplicate amplitude operands.");
            Func<TWorld, double> amplitude = amplitudeBound ? NumberPath(amplitudePath) : amplitudeLiteral ? NumberLiteral(amplitudeValue) : static _ => 1;
            double period = effect.TryGetProperty("period", out var cycle) ? cycle.GetDouble() : Math.Tau, quantum = effect.TryGetProperty("quantum", out var precision) ? precision.GetDouble() : 0;
            if (!double.IsFinite(period) || period <= 0 || !double.IsFinite(quantum) || quantum < 0) throw new ArgumentException("Invalid wave period or quantization.");
            var assign = BindNumberAssignment(effect);
            return world =>
            {
                double value = phase(world), gain = amplitude(world);
                if (!double.IsFinite(value) || !double.IsFinite(gain)) throw new InvalidOperationException("A wave operand is not finite.");
                double sample = shape((value % period) / period * Math.Tau);
                if (quantum > 0) sample = Math.Round(sample / quantum, MidpointRounding.AwayFromZero) * quantum;
                assign(world, sample * gain);
            };
        }
        if (operation=="orbit")
        {
            var origin=effect.GetProperty("origin_path");
            var originX=NumberPath(origin,component:"x"); var originY=NumberPath(origin,component:"y"); var originZ=NumberPath(origin,component:"z");
            var heading=NumberPath(effect.GetProperty("heading_path")); var pitch=NumberPath(effect.GetProperty("pitch_path")); var distance=NumberPath(effect.GetProperty("distance_path"));
            if (!_records.ContainsKey(address) || !_numbers.TryGetValue(address+"/x",out var targetX) || !_numbers.TryGetValue(address+"/y",out var targetY) || !_numbers.TryGetValue(address+"/z",out var targetZ)) throw new ArgumentException("An orbit needs a concrete three-component position binding.");
            if (_readOnly.Contains(address+"/x") || _readOnly.Contains(address+"/y") || _readOnly.Contains(address+"/z")) throw new ArgumentException("An orbit destination is read-only.");
            return world=>
            {
                double yaw=heading(world),elevation=pitch(world),radius=distance(world);
                double horizontal=Math.Cos(elevation)*radius;
                double x=originX(world)+Math.Sin(yaw)*horizontal,y=originY(world)+Math.Sin(elevation)*radius,z=originZ(world)+Math.Cos(yaw)*horizontal;
                if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) throw new InvalidOperationException("An orbit requires finite coordinates, angles and distance.");
                targetX.Write(world,x); targetY.Write(world,y); targetZ.Write(world,z);
            };
        }
        if (operation=="angle")
        {
            // Table-driven quadrant arctangent (PlayStation ratan2 form): the table holds one octant,
            // indexed by the smaller/larger ratio scaled by 1024; a quarter turn is 0x400 units.
            if (!_integers.TryGetValue(address,out var angleTarget)) throw new ArgumentException("An angle needs an integer result binding: "+address);
            if (!_sequences.TryGetValue(Address(effect.GetProperty("table_path")),out var octant)) throw new ArgumentException("An angle needs an ordered integer octant table.");
            var readY=effect.TryGetProperty("y_path",out var yPath)?IntegerPath(yPath):IntegerLiteral(effect.GetProperty("y"));
            var readX=effect.TryGetProperty("x_path",out var xPath)?IntegerPath(xPath):IntegerLiteral(effect.GetProperty("x"));
            int angleBits=effect.TryGetProperty("bits",out var angleWidth)?angleWidth.GetInt32():16;
            if (angleBits is < 1 or > 32) throw new ArgumentException("Invalid integer width.");
            bool angleSigned=effect.TryGetProperty("signed",out var angleSign) && angleSign.GetBoolean();
            long angleMask=(1L<<angleBits)-1,angleSignBit=1L<<(angleBits-1),angleModulus=1L<<angleBits;
            return world=>
            {
                long y=readY(world),x=readX(world);
                if (y is < int.MinValue or > int.MaxValue || x is < int.MinValue or > int.MaxValue) throw new InvalidOperationException("Angle operands exceed source width.");
                bool negativeX=x<0,negativeY=y<0; if (negativeX) x=-x; if (negativeY) y=-y;
                long result=0;
                if (x!=0 || y!=0)
                {
                    bool shallow=y<x; long small=shallow?y:x,large=shallow?x:y;
                    long index=(small&0x7fe00000)!=0?small/(large>>10):(small<<10)/large;
                    if (index<0 || index>=octant.Count(world)) throw new InvalidOperationException("An angle ratio is outside its octant table.");
                    result=octant.Read(world,(int)index); if (!shallow) result=0x400-result;
                    if (negativeX) result=0x800-result;
                    if (negativeY) result=-result;
                }
                result&=angleMask; if (angleSigned && result>=angleSignBit) result-=angleModulus;
                angleTarget.Write(world,result);
            };
        }
        if (operation=="math")
        {
            Func<TWorld,long> obtain; Action<TWorld,long> assign;
            if (_integers.TryGetValue(address,out var targetInteger)) { obtain=targetInteger.Read; assign=targetInteger.Write; }
            else if (_numbers.TryGetValue(address,out var targetNumber))
            {
                obtain=world=> { double value=targetNumber.Read(world); if (!double.IsFinite(value) || value!=Math.Truncate(value) || value<int.MinValue || value>uint.MaxValue) throw new InvalidOperationException("A source integer operation requires a whole 32-bit operand."); return (long)value; };
                assign=(world,value)=>targetNumber.Write(world,value);
            }
            else throw new ArgumentException("No integer-operation target binding: "+address);
            var right = IntegerValue(effect); string name = effect.GetProperty("operator").GetString()!;
            int opcode = name switch { "add" => 0, "sub" => 1, "mul" => 2, "div" => 3, "bit_and" => 4, "bit_or" => 5, "bit_xor" => 6, "set_bit" => 7, "clear_bit" => 8, "shift_left" => 9, "shift_right" => 10, "mod" => 11, _ => throw new ArgumentException("Unknown integer operation: " + name) };
            int bits = effect.TryGetProperty("bits", out var width) ? width.GetInt32() : 16;
            if (bits is < 1 or > 32) throw new ArgumentException("Invalid integer width.");
            bool signed = effect.TryGetProperty("signed", out var sign) && sign.GetBoolean();
            long minimum = effect.TryGetProperty("minimum", out var min) ? min.GetInt64() : long.MinValue, maximum = effect.TryGetProperty("maximum", out var max) ? max.GetInt64() : long.MaxValue;
            if (minimum > maximum || opcode > 1 && (minimum != long.MinValue || maximum != long.MaxValue)) throw new ArgumentException("Invalid integer arithmetic bounds.");
            long mask = (1L << bits) - 1, signBit = 1L << (bits - 1), modulus = 1L << bits;
            return world =>
            {
                long left = obtain(world), operand = right(world);
                if (left is < int.MinValue or > uint.MaxValue || operand is < int.MinValue or > uint.MaxValue) throw new InvalidOperationException("Integer operands exceed source width.");
                if (opcode is 9 or 10 && operand is < 0 or > 31) throw new InvalidOperationException("Invalid integer shift.");
                long value = opcode switch
                {
                    0 => left + operand, 1 => left - operand, 2 => unchecked((long)((ulong)left * (ulong)operand & uint.MaxValue)), 3 => left / operand,
                    4 => left & operand, 5 => left | operand, 6 => left ^ operand, 7 => left | (1L << ((int)operand & 31)), 8 => left & ~(1L << ((int)operand & 31)),
                    9 => unchecked((long)((ulong)left << (int)operand & uint.MaxValue)), 10 => left >> (int)operand,
                    // A remainder by nothing leaves the left value, as the processor's divide does.
                    _ => operand == 0 ? left : left % operand
                };
                value = Math.Clamp(value, minimum, maximum) & mask; if (signed && value >= signBit) value -= modulus;
                assign(world, value);
            };
        }
        if (_records.TryGetValue(address, out var record))
        {
            foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "value" or "value_path")) throw new ArgumentException("Record assignment has scalar options.");
            if (operation == "set") return record.Set(effect.GetProperty("value"));
            if (operation == "copy" && _records.TryGetValue(Address(effect.GetProperty("value_path")), out var source)) return record.Copy(source);
            throw new ArgumentException("Unbound record mutation: " + operation + " -> " + address);
        }
        if (operation=="array_fill")
        {
            if (!_sequences.TryGetValue(address,out var entries) || entries.Write==null) throw new ArgumentException("A fill requires a mutable ordered owner.");
            var obtain=IntegerValue(effect);
            return world=> { long value=obtain(world); int count=entries.Count(world); for (int index=0;index<count;index++) entries.Write(world,index,value); };
        }
        if (operation == "array_find")
        {
            if (!_integers.TryGetValue(address, out var result)) throw new ArgumentException("An array search needs an integer result binding.");
            string source = Address(effect.GetProperty("value_path")); if (!_sequences.TryGetValue(source, out var entries)) throw new ArgumentException("An array search needs an ordered integer view.");
            var needle = effect.TryGetProperty("needle_path", out var needlePath) ? IntegerPath(needlePath) : IntegerLiteral(effect.GetProperty("value"));
            return world => { long value = needle(world), found = -1; for (int index = 0, count = entries.Count(world); index < count; index++) if (entries.Read(world, index) == value) { found = index; break; } result.Write(world, found); };
        }
        if (operation == "array_set" || effect.TryGetProperty("target_index_path", out _))
        {
            if (!_sequences.TryGetValue(address, out var entries) || entries.Write == null) throw new ArgumentException("An indexed write needs a mutable ordered view.");
            if (operation != "array_set") foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "target_index_path" or "value_path")) throw new ArgumentException("Unbound indexed copy option: " + property.Name);
            var selected = IntegerPath(effect.GetProperty(operation == "array_set" ? "index_path" : "target_index_path"));
            var read = operation == "array_set" ? (effect.TryGetProperty("value_path", out var valuePath) ? IntegerPath(valuePath) : IntegerLiteral(effect.GetProperty("value"))) : IntegerValue(effect);
            return world => { long index = selected(world); if (index < 0 || index >= entries.Count(world)) throw new InvalidOperationException("An indexed write is outside the owning sequence."); entries.Write(world, (int)index, read(world)); };
        }
        if (operation == "random")
        {
            Action<TWorld,long> assign;
            if (_integers.TryGetValue(address,out var result)) assign=result.Write;
            else if (_numbers.TryGetValue(address,out var numberResult)) assign=(world,value)=>numberResult.Write(world,value);
            else throw new ArgumentException("A random draw needs a numeric result binding.");
            string seedAddress = Address(effect.GetProperty("seed_path"));
            if (_readOnly.Contains(seedAddress) || !_integers.TryGetValue(seedAddress, out var seed)) throw new ArgumentException("A random draw needs an owned writable integer seed.");
            long maximum = effect.GetProperty("maximum").GetInt64(); if (maximum is < 0 or > 2147483646) throw new ArgumentException("Invalid random draw maximum.");
            return world => { uint updated = unchecked((uint)seed.Read(world) * 1103515245u + 12345u); seed.Write(world, updated); assign(world, (((long)(updated >> 16) & 32767) * (maximum + 1)) >> 15); };
        }
        if (_booleans.TryGetValue(address, out var boolean))
        {
            foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "value" or "value_path")) throw new ArgumentException("A boolean mutation has numeric options.");
            if (operation == "set") { bool value = effect.GetProperty("value").GetBoolean(); return world => boolean.Write(world, value); }
            if (operation == "copy" && _booleans.TryGetValue(Address(effect.GetProperty("value_path")), out var source)) return world => boolean.Write(world, source.Read(world));
            throw new ArgumentException("A boolean mutation requires a bound set or copy.");
        }
        if (_text.TryGetValue(address, out var text))
        {
            foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "value" or "value_path")) throw new ArgumentException("A text mutation has numeric options.");
            if (operation == "set") { string value = effect.GetProperty("value").GetString()!; return world => text.Write(world, value); }
            if (operation == "copy" && _text.TryGetValue(Address(effect.GetProperty("value_path")), out var source)) return world => text.Write(world, source.Read(world));
            throw new ArgumentException("A text mutation requires a bound set or copy.");
        }
        if (_integers.TryGetValue(address, out var integer))
        {
            if (operation == "set" && effect.GetProperty("value").TryGetInt64(out long literal)) return world => integer.Write(world, literal);
            if (operation == "copy" && !effect.TryGetProperty("scale", out _) && !effect.TryGetProperty("offset", out _) && !effect.TryGetProperty("rounding", out _) && !effect.TryGetProperty("bits", out _) && !effect.TryGetProperty("signed", out _))
            {
                string sourceAddress = Address(effect.GetProperty("value_path"));
                if (_integers.ContainsKey(sourceAddress) || effect.TryGetProperty("index_path", out _)) { var source = IntegerValue(effect); return world => integer.Write(world, source(world)); }
            }
            if (operation == "add" && effect.GetProperty("value").TryGetInt64(out long delta) && (!effect.TryGetProperty("minimum", out var lower) || lower.TryGetInt64(out _)) && (!effect.TryGetProperty("maximum", out var upper) || upper.TryGetInt64(out _)))
            {
                long minimum = effect.TryGetProperty("minimum", out lower) ? lower.GetInt64() : long.MinValue, maximum = effect.TryGetProperty("maximum", out upper) ? upper.GetInt64() : long.MaxValue;
                if (minimum > maximum) throw new ArgumentException("Invalid integer addition bounds.");
                return world => { long value = checked(integer.Read(world) + delta); if (value < minimum || value > maximum) throw new InvalidOperationException("Integer addition exceeds its bounds."); integer.Write(world, value); };
            }
            if (operation is "set" or "copy" or "add")
            {
                var value = NumberValue(effect); var assign = BindNumberAssignment(effect);
                return world => assign(world, value(world));
            }
            throw new ArgumentException("Unbound integer mutation: " + operation);
        }
        if (_numbers.ContainsKey(address) && operation is "set" or "copy" or "add")
        {
            var value = NumberValue(effect); var assign = BindNumberAssignment(effect);
            return world => assign(world, value(world));
        }
        throw new ArgumentException("No compatible mutation binding: " + address);
    }

    /// <summary>Compile numeric assignment once; both world operands and typed presentation results use this same operation.</summary>
    public Action<TWorld, double> BindNumberAssignment(JsonElement effect)
    {
        string address = Address(effect.GetProperty("path"));
        if (_readOnly.Contains(address)) throw new ArgumentException("An assignment targets a read-only field: " + address);
        string operation = effect.GetProperty("op").GetString()!;
        if (operation is not ("copy" or "set" or "add" or "wave")) throw new ArgumentException("Unbound numeric assignment.");
        foreach (var property in effect.EnumerateObject())
            if (property.Name is not ("op" or "path" or "scope" or "value" or "value_path" or "index_path" or "default" or "scale" or "offset" or "rounding" or "bits" or "signed" or "minimum" or "maximum" or "shape" or "phase" or "phase_path" or "amplitude" or "amplitude_path" or "period" or "quantum")) throw new ArgumentException("Unbound assignment option: " + property.Name);
        double scale = effect.TryGetProperty("scale", out var s) ? s.GetDouble() : 1, offset = effect.TryGetProperty("offset", out var o) ? o.GetDouble() : 0;
        double minimum = effect.TryGetProperty("minimum", out var min) ? min.GetDouble() : double.NegativeInfinity, maximum = effect.TryGetProperty("maximum", out var max) ? max.GetDouble() : double.PositiveInfinity;
        int rounding = (effect.TryGetProperty("rounding", out var r) ? r.GetString() : "none") switch { "none" => 0, "floor" => 1, "trunc" => 2, "nearest" => 3, _ => throw new ArgumentException("Unknown numeric rounding mode.") };
        if (double.IsNaN(minimum) || double.IsNaN(maximum) || minimum > maximum || !double.IsFinite(scale) || !double.IsFinite(offset)) throw new ArgumentException("Invalid numeric assignment bounds.");
        if (_integers.TryGetValue(address, out var integer))
        {
            int bits = effect.TryGetProperty("bits", out var width) ? width.GetInt32() : 0;
            if (bits is < 0 or > 32 || bits == 0 && effect.TryGetProperty("bits", out _)) throw new ArgumentException("Invalid integer copy width.");
            bool signed = effect.TryGetProperty("signed", out var sign) && sign.GetBoolean();
            return (world, value) =>
            {
                double number = value * scale + offset; if (operation == "add") number += integer.Read(world);
                number = rounding switch { 1 => Math.Floor(number), 2 => Math.Truncate(number), 3 => Math.Round(number, MidpointRounding.AwayFromZero), _ => number };
                if (!double.IsFinite(number) || number != Math.Truncate(number) || number < minimum || number > maximum || number < long.MinValue || number >= 9223372036854775808d) throw new InvalidOperationException("Integer assignment is fractional, nonfinite or out of bounds.");
                long result = (long)number; if (bits != 0) { result &= (1L << bits) - 1; if (signed && result >= (1L << (bits - 1))) result -= 1L << bits; }
                integer.Write(world, result);
            };
        }
        if (!_numbers.TryGetValue(address, out var numberField)) throw new ArgumentException("No numeric assignment binding: " + address);
        if (effect.TryGetProperty("bits", out _) || effect.TryGetProperty("signed", out _)) throw new ArgumentException("Integer wrapping requires an integer field.");
        return (world, value) =>
        {
            double result = value * scale + offset; if (operation == "add") result += numberField.Read(world);
            result = rounding switch { 1 => Math.Floor(result), 2 => Math.Truncate(result), 3 => Math.Round(result, MidpointRounding.AwayFromZero), _ => result };
            if (!double.IsFinite(result) || result < minimum || result > maximum) throw new InvalidOperationException("Numeric assignment is nonfinite or out of bounds.");
            numberField.Write(world, result);
        };
    }
    /// <summary>Compile named imported result fields to concrete getters; no facts dictionary exists at completion time.</summary>
    public FlowResultEffect<TWorld, TResult> BindResultEffects<TResult>(JsonElement effects, Func<string, Func<TResult, double>> resultFields, Func<string, Func<TResult, bool>>? booleanFields = null) where TResult : struct
    {
        ArgumentNullException.ThrowIfNull(resultFields);
        var bound = new FlowResultEffect<TWorld, TResult>[effects.GetArrayLength()]; int index = 0;
        foreach (var effect in effects.EnumerateArray())
        {
            if (!effect.TryGetProperty("scope",out var scope) || scope.GetString()!="facts")
            {
                var apply=BindEffect(effect); bound[index++]=(TWorld world,in TResult _)=>apply(world); continue;
            }
            if (effect.GetProperty("op").GetString() != "copy") throw new ArgumentException("Unbound presentation result mutation.");
            foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "scope" or "value_path" or "scale" or "offset" or "rounding" or "bits" or "signed")) throw new ArgumentException("Unbound result mutation option: " + property.Name);
            string destination = Address(effect.GetProperty("path"));
            if (_booleans.TryGetValue(destination, out var boolean))
            {
                if (_readOnly.Contains(destination) || booleanFields == null) throw new ArgumentException("No writable boolean result binding: " + destination);
                foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "scope" or "value_path")) throw new ArgumentException("A boolean result has numeric conversion options.");
                var readBoolean = booleanFields(Address(effect.GetProperty("value_path"))); ArgumentNullException.ThrowIfNull(readBoolean);
                bound[index++] = (TWorld world, in TResult result) => boolean.Write(world, readBoolean(result)); continue;
            }
            var read = resultFields(Address(effect.GetProperty("value_path"))); ArgumentNullException.ThrowIfNull(read);
            var write = BindNumberAssignment(effect); bound[index++] = (TWorld world, in TResult result) => write(world, read(result));
        }
        return (TWorld world, in TResult result) => { foreach (var effect in bound) effect(world, result); };
    }

    public FlowResultEffect<TWorld, TResult> BindRecordResultEffects<TResult, TValue>(JsonElement effects, Func<string, Func<TResult, TValue>> resultFields)
        where TResult : struct where TValue : struct, IEquatable<TValue>
    {
        ArgumentNullException.ThrowIfNull(resultFields);
        var bound = new FlowResultEffect<TWorld, TResult>[effects.GetArrayLength()]; int index = 0;
        foreach (var effect in effects.EnumerateArray())
        {
            if (!effect.TryGetProperty("scope",out var scope) || scope.GetString()!="facts")
            {
                var apply=BindEffect(effect); bound[index++]=(TWorld world,in TResult _)=>apply(world); continue;
            }
            foreach (var property in effect.EnumerateObject()) if (property.Name is not ("op" or "path" or "scope" or "value_path")) throw new ArgumentException("A record result has scalar conversion options.");
            if (effect.GetProperty("op").GetString() != "copy" || effect.GetProperty("scope").GetString() != "facts") throw new ArgumentException("Unbound record result mutation.");
            string address = Address(effect.GetProperty("path"));
            if (_readOnly.Contains(address) || !_records.TryGetValue(address, out var record) || record is not RecordBinding<TValue> typed) throw new ArgumentException("No matching writable record result binding: " + address);
            var read = resultFields(Address(effect.GetProperty("value_path"))); ArgumentNullException.ThrowIfNull(read);
            bound[index++] = (TWorld world, in TResult result) => typed.Assign(world, read(result));
        }
        return (TWorld world, in TResult result) => { foreach (var effect in bound) effect(world, result); };
    }

    public virtual Predicate<TWorld> BindCondition(JsonElement condition)
    {
        if (condition.TryGetProperty("all", out _) || condition.TryGetProperty("any", out _) || condition.TryGetProperty("not", out _))
        {
            int count = 0; foreach (var _ in condition.EnumerateObject()) count++; if (count != 1) throw new ArgumentException("A composite condition has unbound siblings.");
        }
        if (condition.TryGetProperty("all", out var all))
        {
            var children = new Predicate<TWorld>[all.GetArrayLength()]; int i = 0; foreach (var child in all.EnumerateArray()) children[i++] = BindCondition(child);
            return world => { foreach (var child in children) if (!child(world)) return false; return true; };
        }
        if (condition.TryGetProperty("any", out var any))
        {
            var children = new Predicate<TWorld>[any.GetArrayLength()]; int i = 0; foreach (var child in any.EnumerateArray()) children[i++] = BindCondition(child);
            return world => { foreach (var child in children) if (child(world)) return true; return false; };
        }
        if (condition.TryGetProperty("not", out var not)) { var child = BindCondition(not); return world => !child(world); }
        if (!condition.EnumerateObject().MoveNext()) return static _ => true;
        foreach (var property in condition.EnumerateObject()) if (property.Name is not ("path" or "op" or "value" or "value_path")) throw new ArgumentException("Unbound condition property: " + property.Name);
        string address = Address(condition.GetProperty("path")), operation = condition.TryGetProperty("op", out var op) ? op.GetString()! : "eq";
        ObserveField(address);
        if (operation == "exists")
        {
            bool present = _addresses.Contains(address), expected = !condition.TryGetProperty("value", out var value) || value.GetBoolean();
            return _ => present == expected;
        }
        if (operation == "contains" && _sequences.TryGetValue(address, out var sequence))
        {
            var needle = IntegerValue(condition, observe: true);
            return world => { long value = needle(world); for (int index = 0, count = sequence.Count(world); index < count; index++) if (sequence.Read(world, index) == value) return true; return false; };
        }
        if (operation == "size_gte" && _sequences.TryGetValue(address, out var sized))
        {
            var expected = IntegerValue(condition, observe: true); return world => sized.Count(world) >= expected(world);
        }
        if (operation == "in" && _integers.TryGetValue(address, out var member))
        {
            if (condition.TryGetProperty("value_path", out var path))
            {
                string sourceAddress = Address(path); var source = _sequences[sourceAddress];
                ObserveField(sourceAddress);
                return world => { long value = member.Read(world); for (int index = 0, count = source.Count(world); index < count; index++) if (source.Read(world, index) == value) return true; return false; };
            }
            var values = condition.GetProperty("value"); var entries = new long[values.GetArrayLength()]; int offset = 0; foreach (var value in values.EnumerateArray()) entries[offset++] = value.GetInt64();
            return world => { long value = member.Read(world); foreach (long entry in entries) if (entry == value) return true; return false; };
        }
        if (_booleans.TryGetValue(address, out var boolean) && operation is "eq" or "ne")
        {
            Func<TWorld, bool> expected;
            if (condition.TryGetProperty("value_path", out var path))
            {
                string operandAddress = Address(path); expected = _booleans[operandAddress].Read;
                ObserveField(operandAddress);
            }
            else { bool value = condition.GetProperty("value").GetBoolean(); expected = _ => value; }
            return world => (boolean.Read(world) == expected(world)) == (operation == "eq");
        }
        if (_text.TryGetValue(address, out var text) && operation is "eq" or "ne")
        {
            Func<TWorld, string> expected;
            if (condition.TryGetProperty("value_path", out var path))
            {
                string operandAddress = Address(path); expected = _text[operandAddress].Read;
                ObserveField(operandAddress);
            }
            else { string value = condition.GetProperty("value").GetString()!; expected = _ => value; }
            return world => string.Equals(text.Read(world), expected(world), StringComparison.Ordinal) == (operation == "eq");
        }
        if (operation is "mask" or "mask_missing" && _integers.TryGetValue(address, out var flags))
        {
            var mask = IntegerValue(condition, observe: true);
            return operation == "mask" ? world => (flags.Read(world) & mask(world)) != 0 : world => (~flags.Read(world) & mask(world)) != 0;
        }
        if (_records.TryGetValue(address,out var record) && operation is "eq" or "ne")
        {
            Predicate<TWorld> equal;
            if (condition.TryGetProperty("value_path",out var path))
            {
                string other=Address(path); ObserveField(other);
                if (!_records.TryGetValue(other,out var source)) throw new ArgumentException("A record comparison needs another concrete record: "+other);
                equal=record.Equal(source);
            }
            else equal=record.Equal(condition.GetProperty("value"));
            return operation=="eq"?equal:world=>!equal(world);
        }
        if (_integers.TryGetValue(address, out var exactInteger))
        {
            bool exactOperand = condition.TryGetProperty("value_path", out var path) ? _integers.ContainsKey(Address(path)) : condition.GetProperty("value").TryGetInt64(out _);
            if (exactOperand)
            {
                var expected = IntegerValue(condition, observe: true);
                return operation switch
                {
                    "eq" => world => exactInteger.Read(world) == expected(world), "ne" => world => exactInteger.Read(world) != expected(world), "lt" => world => exactInteger.Read(world) < expected(world),
                    "lte" => world => exactInteger.Read(world) <= expected(world), "gt" => world => exactInteger.Read(world) > expected(world), "gte" => world => exactInteger.Read(world) >= expected(world),
                    _ => throw new ArgumentException("Unbound integer predicate: " + operation)
                };
            }
        }
        Func<TWorld, double> actual;
        if (_numbers.TryGetValue(address, out var number)) actual = number.Read;
        else if (_integers.TryGetValue(address, out var integer)) actual = world => integer.Read(world);
        else throw new ArgumentException("No numeric predicate binding: " + address);
        var operand = NumberValue(condition, observe: true);
        return operation switch
        {
            "eq" => world => actual(world) == operand(world), "ne" => world => actual(world) != operand(world), "lt" => world => actual(world) < operand(world),
            "lte" => world => actual(world) <= operand(world), "gt" => world => actual(world) > operand(world), "gte" => world => actual(world) >= operand(world),
            _ => throw new ArgumentException("Unbound predicate: " + operation)
        };
    }
}
