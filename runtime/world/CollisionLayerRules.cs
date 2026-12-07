using System;

namespace Wol.Engine.World;

/// <summary>Prepared collision policy shared by the actors using this authored configuration.</summary>
public sealed class CollisionLayerRules
{
    private readonly int[] _disabled, _unrestricted;
    public CollisionLayerRules(ReadOnlySpan<int> disabled, ReadOnlySpan<int> unrestricted)
    {
        _disabled = disabled.ToArray(); _unrestricted = unrestricted.ToArray();
        Array.Sort(_disabled); Array.Sort(_unrestricted);
        if (_disabled.Length != 0 && _disabled[0] < 0 || _unrestricted.Length != 0 && _unrestricted[0] < 0) throw new ArgumentException("Collision layer IDs must be nonnegative.");
    }
    public bool Disabled(int layer) => Array.BinarySearch(_disabled, layer) >= 0;
    public bool Unrestricted(int layer) => Array.BinarySearch(_unrestricted, layer) >= 0;
}
