using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Wol.Engine.Party;

/// <summary>Owns active and inactive members. Party changes move the same records between banks.</summary>
public sealed class Roster<TId, TMember>
    where TId : notnull
    where TMember : class
{
    private readonly Func<TMember, TId> _identify;
    private readonly EqualityComparer<TId> _identities = EqualityComparer<TId>.Default;
    private readonly List<TMember> _active, _inactive;

    public int Capacity { get; }
    public IReadOnlyList<TMember> Active => _active;
    public IReadOnlyList<TMember> Inactive => _inactive;

    public Roster(int capacity, Func<TMember, TId> identify)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _identify = identify ?? throw new ArgumentNullException(nameof(identify));
        Capacity = capacity;
        _active = new(capacity);
        _inactive = new();
    }

    public void AddInactive(TMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var id = _identify(member);
        if (id == null) throw new ArgumentException("A roster member needs an identity.", nameof(member));
        foreach (var existing in _active) if (_identities.Equals(_identify(existing), id)) throw new InvalidOperationException("Roster identity already exists.");
        foreach (var existing in _inactive) if (_identities.Equals(_identify(existing), id)) throw new InvalidOperationException("Roster identity already exists.");
        _inactive.EnsureCapacity(_active.Count + _inactive.Count + 1);
        _inactive.Add(member);
    }

    public TMember Get(TId id)
    {
        if (TryGet(id, out var member)) return member;
        throw new KeyNotFoundException("Unknown roster member.");
    }

    public bool TryGet(TId id, [NotNullWhen(true)] out TMember? member)
    {
        foreach (var candidate in _active) if (_identities.Equals(_identify(candidate), id)) { member = candidate; return true; }
        foreach (var candidate in _inactive) if (_identities.Equals(_identify(candidate), id)) { member = candidate; return true; }
        member = null; return false;
    }

    public void SetActive(ReadOnlySpan<TId> identities)
    {
        if (identities.Length > Capacity) throw new ArgumentException("The party exceeds its capacity.", nameof(identities));
        // Validate before moving any record. No candidate roster or stat snapshot is built.
        for (int index = 0; index < identities.Length; index++)
        {
            _ = Get(identities[index]);
            for (int previous = 0; previous < index; previous++)
                if (_identities.Equals(identities[previous], identities[index])) throw new ArgumentException("A party cannot contain a member twice.", nameof(identities));
        }
        foreach (var member in _active) _inactive.Add(member);
        _active.Clear();
        foreach (var id in identities)
            for (int index = 0; index < _inactive.Count; index++)
                if (_identities.Equals(_identify(_inactive[index]), id))
                {
                    var member = _inactive[index]; _inactive.RemoveAt(index); _active.Add(member); break;
                }
    }

    public bool Activate(TId id)
    {
        foreach (var member in _active) if (_identities.Equals(_identify(member), id)) return false;
        for (int index = 0; index < _inactive.Count; index++)
            if (_identities.Equals(_identify(_inactive[index]), id))
            {
                if (_active.Count == Capacity) throw new InvalidOperationException("The active roster is full.");
                var member = _inactive[index]; _inactive.RemoveAt(index); _active.Add(member); return true;
            }
        throw new KeyNotFoundException("Unknown roster member.");
    }

    public bool Deactivate(TId id)
    {
        for (int index = 0; index < _active.Count; index++)
            if (_identities.Equals(_identify(_active[index]), id))
            {
                var member = _active[index]; _active.RemoveAt(index); _inactive.Add(member); return true;
            }
        _ = Get(id); return false;
    }
}
