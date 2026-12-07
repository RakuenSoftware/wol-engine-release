using System;
using Godot;
using GArray = Godot.Collections.Array;

namespace Wol.Engine.World;

/// <summary>
/// How a model's primitives fly apart. Every value is fixed point in source units: a fragment's position is its centre
/// shifted left 16, its velocity is its launch direction (4096 = one) times a launch speed (16 fraction bits), its angles
/// grow by its angle velocities, and the gravity is added to every Y velocity once per tick. Speeds and angle velocities
/// come from tables indexed by a random draw of 0..255 (four draws per fragment: speed, then X, Y and Z angle velocity).
/// </summary>
public sealed class ModelFragmentBurst
{
    /// <summary>Per mesh surface, per surface vertex: the fragment the vertex belongs to.</summary>
    public required int[][] Surfaces { get; init; }
    /// <summary>Each fragment's centre in source units; its vertices keep their offset from it.</summary>
    public required Vector3I[] Centres { get; init; }
    /// <summary>Each fragment's launch direction, 4096 = one.</summary>
    public required Vector3I[] Directions { get; init; }
    /// <summary>Mesh units per source unit on each axis (a negative axis is mirrored).</summary>
    public required Vector3 Unit { get; init; }
    /// <summary>Radians per source angle unit on each axis; the rotation composes X, then Y, then Z (EulerOrder.Xyz).</summary>
    public required Vector3 AngleScale { get; init; }
    /// <summary>Added to each fragment's Y velocity every tick (16 fraction bits).</summary>
    public int Gravity { get; init; }
    /// <summary>Ticks the fragments move after their first drawing; they are removed on the tick after the last.</summary>
    public int Lifetime { get; init; }
    /// <summary>Launch speed per random draw (16 fraction bits).</summary>
    public required int[] Speeds { get; init; }
    /// <summary>Angle velocity per random draw.</summary>
    public required int[] Spins { get; init; }

    public bool IsValid => Surfaces is { Length: > 0 } && Centres is { Length: > 0 } && Directions != null && Directions.Length == Centres.Length &&
        Unit.IsFinite() && AngleScale.IsFinite() && Lifetime >= 0 && Speeds is { Length: 256 } && Spins is { Length: 256 } &&
        Array.TrueForAll(Surfaces, surface => surface != null && Array.TrueForAll(surface, fragment => (uint)fragment < (uint)Centres.Length));
}

/// <summary>A model's primitives moving apart in the frame the model had when they were released.</summary>
public sealed partial class ModelFragments : MeshInstance3D
{
    private ModelFragmentBurst _burst = null!;
    private Vector3[][] _offsets = [], _normals = [];
    private Vector2[][] _uv = [];
    private Color[][] _colors = [];
    private Material?[] _materials = [];
    private long[] _x = [], _y = [], _z = [], _vx = [], _vy = [], _vz = [];
    private int[] _ax = [], _ay = [], _az = [], _sx = [], _sy = [], _sz = [];
    private int _remaining;
    private uint _random;
    public int Remaining => _remaining;

    /// <summary>Generic C library rand(): the next 15-bit value of the multiplicative sequence.</summary>
    private int Draw() { _random = unchecked(_random * 1103515245u + 12345u); return (int)((_random >> 16) & 0x7fff) & 255; }

    /// <summary>A 12-bit fixed-point direction times a 32-bit magnitude, as the high (bits 15+) and low halves are applied:
    /// direction * (magnitude &gt;&gt; 15) * 8 + (direction * (magnitude &amp; 7fffh) &gt;&gt; 12).</summary>
    internal static long Apply(int direction, int magnitude) => (long)direction * (magnitude >> 15) * 8 + (((long)direction * (magnitude & 0x7fff)) >> 12);

    internal Error Start(ModelFragmentBurst burst, Mesh source, Func<int, Material?> material, Transform3D frame, int seed)
    {
        if (!burst.IsValid || source.GetSurfaceCount() != burst.Surfaces.Length || !frame.IsFinite()) return Error.InvalidData;
        int count = burst.Centres.Length, surfaces = burst.Surfaces.Length;
        _offsets = new Vector3[surfaces][]; _normals = new Vector3[surfaces][]; _uv = new Vector2[surfaces][]; _colors = new Color[surfaces][]; _materials = new Material?[surfaces];
        for (int surface = 0; surface < surfaces; surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(); var fragments = burst.Surfaces[surface];
            if (vertices.Length != fragments.Length || arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil) return Error.InvalidData;
            _offsets[surface] = new Vector3[vertices.Length];
            for (int index = 0; index < vertices.Length; index++) _offsets[surface][index] = vertices[index] - (Vector3)burst.Centres[fragments[index]] * burst.Unit;
            _normals[surface] = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            _uv[surface] = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            _colors[surface] = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
            if (_normals[surface].Length != vertices.Length || _uv[surface].Length != vertices.Length || _colors[surface].Length != vertices.Length) return Error.InvalidData;
            _materials[surface] = material(surface);
        }
        _burst = burst; _random = unchecked((uint)seed); _remaining = burst.Lifetime;
        _x = new long[count]; _y = new long[count]; _z = new long[count]; _vx = new long[count]; _vy = new long[count]; _vz = new long[count];
        _ax = new int[count]; _ay = new int[count]; _az = new int[count]; _sx = new int[count]; _sy = new int[count]; _sz = new int[count];
        for (int fragment = 0; fragment < count; fragment++)
        {
            var centre = burst.Centres[fragment]; var direction = burst.Directions[fragment];
            _x[fragment] = (long)centre.X << 16; _y[fragment] = (long)centre.Y << 16; _z[fragment] = (long)centre.Z << 16;
            int speed = burst.Speeds[Draw()];
            _vx[fragment] = Apply(direction.X, speed); _vy[fragment] = Apply(direction.Y, speed); _vz[fragment] = Apply(direction.Z, speed);
            _sx[fragment] = burst.Spins[Draw()]; _sy[fragment] = burst.Spins[Draw()]; _sz[fragment] = burst.Spins[Draw()];
        }
        TopLevel = true; GlobalTransform = frame; Mesh = new ArrayMesh(); Present();
        return Error.Ok;
    }

    /// <summary>One tick: positions, angles and Y velocities step. False once the lifetime has run out.</summary>
    public bool Advance()
    {
        for (int fragment = 0; fragment < _x.Length; fragment++)
        {
            _x[fragment] += _vx[fragment]; _y[fragment] += _vy[fragment]; _z[fragment] += _vz[fragment];
            _ax[fragment] += _sx[fragment]; _ay[fragment] += _sy[fragment]; _az[fragment] += _sz[fragment];
            _vy[fragment] += _burst.Gravity;
        }
        if (--_remaining < 0) return false;
        Present(); return true;
    }

    /// <summary>The source position of a fragment, whole units (position &gt;&gt; 16).</summary>
    public Vector3I FragmentPosition(int fragment) => new((int)(_x[fragment] >> 16), (int)(_y[fragment] >> 16), (int)(_z[fragment] >> 16));
    public Vector3I FragmentAngles(int fragment) => new(_ax[fragment], _ay[fragment], _az[fragment]);

    private void Present()
    {
        var mesh = (ArrayMesh)Mesh; mesh.ClearSurfaces();
        var places = new Vector3[_x.Length]; var bases = new Basis[_x.Length];
        for (int fragment = 0; fragment < _x.Length; fragment++)
        {
            places[fragment] = (Vector3)FragmentPosition(fragment) * _burst.Unit;
            bases[fragment] = Basis.FromEuler(new Vector3(_ax[fragment] * _burst.AngleScale.X, _ay[fragment] * _burst.AngleScale.Y, _az[fragment] * _burst.AngleScale.Z), EulerOrder.Xyz);
        }
        for (int surface = 0; surface < _offsets.Length; surface++)
        {
            var fragments = _burst.Surfaces[surface]; var offsets = _offsets[surface];
            var vertices = new Vector3[offsets.Length]; var normals = new Vector3[offsets.Length];
            for (int index = 0; index < offsets.Length; index++)
            {
                int fragment = fragments[index];
                vertices[index] = places[fragment] + bases[fragment] * offsets[index]; normals[index] = bases[fragment] * _normals[surface][index];
            }
            var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = vertices; arrays[(int)Mesh.ArrayType.Normal] = normals;
            arrays[(int)Mesh.ArrayType.TexUV] = _uv[surface]; arrays[(int)Mesh.ArrayType.Color] = _colors[surface];
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            if (_materials[surface] != null) mesh.SurfaceSetMaterial(surface, _materials[surface]);
        }
    }
}
