using System;
using System.Buffers.Binary;
using Godot;

namespace Wol.Engine.World;

/// <summary>A bounded strip of moving anchor samples. Storage and GPU surfaces are prepared before playback.</summary>
public sealed partial class RigRibbon : Node3D
{
    private sealed class Segment
    {
        internal readonly ArrayMesh Mesh = new();
        internal readonly MeshInstance3D Drawing = new();
        internal readonly byte[] Vertices = new byte[48];
        internal int Age = -1, Lifetime, Period, ColorFractionBits;
        internal Vector3I FixedColor, ColorStep;
        internal Color InitialColor, EndColor;
        internal Vector3 A, B, C, D;
    }
    private Segment[] _segments = [];
    private Node3D? _anchor;
    private Vector3 _start, _end, _previousStart, _previousEnd;
    private Color _initialColor, _endColor;
    private int _period = 1, _interval, _lifetime, _samples, _current = -1, _colorFractionBits = -1, _fadePeriod = 1;
    private bool _emitting, _previous, _screenSpace;
    private Camera3D? _camera;
    private ShaderMaterial? _material, _screenMaterial;
    public bool Emitting => _emitting;
    /// <summary>Samples are frozen in the camera frame they were taken in and drawn over the scene (no depth test).</summary>
    public bool ScreenSpace => _screenSpace;
    public int LiveSegments { get; private set; }

    public Error Prepare(int capacity)
    {
        if (capacity is < 2 or > 1024 || _emitting || LiveSegments != 0) return Error.InvalidParameter;
        if (capacity <= _segments.Length) return Error.Ok;
        _material ??= new ShaderMaterial { Shader = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial; render_mode unshaded, cull_disabled, blend_add, depth_draw_never; instance uniform vec4 tint : source_color = vec4(1.0); void fragment() { ALBEDO = wol_in(tint.rgb); ALPHA = tint.a; }") } };
        _screenMaterial ??= new ShaderMaterial { Shader = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial; render_mode unshaded, cull_disabled, blend_add, depth_draw_never, depth_test_disabled; instance uniform vec4 tint : source_color = vec4(1.0); void fragment() { ALBEDO = wol_in(tint.rgb); ALPHA = tint.a; }") } };
        int previous = _segments.Length; Array.Resize(ref _segments, capacity);
        for (int index = previous; index < capacity; index++)
        {
            var segment = new Segment();
            using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[4]; arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2, 2, 1, 3 };
            segment.Mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, flags: Mesh.ArrayFormat.FlagUseDynamicUpdate);
            segment.Drawing.Mesh = segment.Mesh; segment.Drawing.MaterialOverride = _material; segment.Drawing.Visible = false;
            AddChild(segment.Drawing); _segments[index] = segment;
        }
        TopLevel = true; GlobalTransform = Transform3D.Identity;
        return Error.Ok;
    }

    /// <param name="screenSpace">Each sample keeps the screen position it had when it was taken: the strip is stored in
    /// the active camera's frame and follows later camera motion, and draws over the scene. A ribbon holds one mode at a
    /// time; switching while segments of the other mode still fade is rejected.</param>
    public Error Start(Node3D anchor, Vector3 start, Vector3 end, Color initialColor, Color endColor, int interval, int lifetime, int period, int colorFractionBits = -1, int fadePeriod = 0, bool screenSpace = false)
    {
        if (screenSpace != _screenSpace && LiveSegments != 0) return Error.Busy;
        var camera = screenSpace ? GetViewport()?.GetCamera3D() : null;
        if (screenSpace && camera == null) return Error.Unconfigured;
        int agingPeriod = fadePeriod == 0 ? period : fadePeriod;
        if (!IsInstanceValid(anchor) || !start.IsFinite() || !end.IsFinite() || !float.IsFinite(initialColor.R) || !float.IsFinite(initialColor.G) || !float.IsFinite(initialColor.B) || !float.IsFinite(initialColor.A) || !float.IsFinite(endColor.R) || !float.IsFinite(endColor.G) || !float.IsFinite(endColor.B) || !float.IsFinite(endColor.A) ||
            colorFractionBits is < -1 or > 16 || interval < 1 || interval > lifetime || lifetime < 1 || period < 1 || agingPeriod < 1 || fadePeriod < 0 || 1 + ((long)lifetime * agingPeriod + period - 1) / period > _segments.Length) return Error.InvalidData;
        if (colorFractionBits >= 0 && (initialColor.R < 0 || initialColor.R > 1 || initialColor.G < 0 || initialColor.G > 1 || initialColor.B < 0 || initialColor.B > 1 || endColor.R < 0 || endColor.R > 1 || endColor.G < 0 || endColor.G > 1 || endColor.B < 0 || endColor.B > 1)) return Error.InvalidData;
        _colorFractionBits = colorFractionBits; _fadePeriod = agingPeriod;
        _anchor = anchor; _start = start; _end = end; _initialColor = initialColor; _endColor = endColor;
        _interval = interval; _lifetime = lifetime; _period = period; _samples = 0; _current = -1; _previous = false; _emitting = true;
        if (screenSpace != _screenSpace) foreach (var segment in _segments) segment.Drawing.MaterialOverride = screenSpace ? _screenMaterial : _material;
        _screenSpace = screenSpace; _camera = camera; if (!screenSpace) GlobalTransform = Transform3D.Identity;
        return Error.Ok;
    }
    public void Stop() { _emitting = false; _current = -1; _previous = false; }
    public void Clear()
    {
        Stop(); LiveSegments = 0;
        foreach (var segment in _segments) { segment.Age = -1; segment.Drawing.Visible = false; }
    }
    public void Advance(int actorTick)
    {
        LiveSegments = 0;
        // Screen-space samples live in the camera frame; carrying the strip with the camera keeps their screen positions.
        if (_screenSpace)
        {
            if (!IsInstanceValid(_camera) || !_camera!.IsInsideTree()) _camera = GetViewport()?.GetCamera3D();
            if (_camera != null) GlobalTransform = _camera.GlobalTransform;
        }
        foreach (var segment in _segments)
        {
            if (segment.Age < 0) continue;
            if (segment.Age >= segment.Lifetime) { segment.Age = -1; segment.Drawing.Visible = false; continue; }
            var color = segment.InitialColor.Lerp(segment.EndColor, (float)segment.Age / segment.Lifetime);
            if (segment.ColorFractionBits >= 0)
            {
                Vector3I channels = (segment.FixedColor - segment.ColorStep * segment.Age) / (1 << segment.ColorFractionBits);
                color = new(channels.X / 255f, channels.Y / 255f, channels.Z / 255f, color.A);
            }
            segment.Drawing.SetInstanceShaderParameter(TintParameter, color);
            if (actorTick % segment.Period == 0) segment.Age++;
            LiveSegments++;
        }
        if (actorTick % _period != 0 || !_emitting || !IsInstanceValid(_anchor)) return;
        Vector3 start = _anchor!.ToGlobal(_start), end = _anchor.ToGlobal(_end);
        if (_screenSpace) { if (_camera == null) return; var view = _camera.GlobalTransform.AffineInverse(); start = view * start; end = view * end; }
        if (!_previous) { _previousStart = start; _previousEnd = end; _previous = true; return; }
        if (_current < 0 || _samples >= _interval)
        {
            int free = -1;
            for (int index = 0; index < _segments.Length; index++) if (_segments[index].Age < 0) { free = index; break; }
            if (free < 0) throw new InvalidOperationException("Prepared ribbon capacity was exhausted.");
            _current = free; _samples = 0;
            var born = _segments[free]; born.Age = actorTick % _fadePeriod == 0 ? 1 : 0; born.Lifetime = _lifetime; born.Period = _fadePeriod; born.InitialColor = _initialColor; born.EndColor = _endColor;
            born.ColorFractionBits = _colorFractionBits;
            if (_colorFractionBits >= 0)
            {
                int scale = 255 * (1 << _colorFractionBits);
                born.FixedColor = QuantizeColor(_initialColor, scale);
                born.ColorStep = (born.FixedColor - QuantizeColor(_endColor, scale)) / _lifetime;
            }
            born.A = _previousStart; born.C = _previousEnd; born.Drawing.SetInstanceShaderParameter(TintParameter, _initialColor); born.Drawing.Visible = true; LiveSegments++;
        }
        var current = _segments[_current]; current.B = start; current.D = end; _samples++;
        WriteVertex(current.Vertices, 0, current.A); WriteVertex(current.Vertices, 12, current.B);
        WriteVertex(current.Vertices, 24, current.C); WriteVertex(current.Vertices, 36, current.D);
        current.Mesh.SurfaceUpdateVertexRegion(0, 0, current.Vertices);
        Vector3 low = current.A.Min(current.B).Min(current.C).Min(current.D), high = current.A.Max(current.B).Max(current.C).Max(current.D);
        current.Drawing.CustomAabb = new(low, high - low + Vector3.One * .0001f);
        _previousStart = start; _previousEnd = end;
    }
    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        foreach (var segment in _segments) segment.Mesh.Dispose();
        if (_material != null) { _material.Shader?.Dispose(); _material.Dispose(); }
        if (_screenMaterial != null) { _screenMaterial.Shader?.Dispose(); _screenMaterial.Dispose(); }
    }
    private static Vector3I QuantizeColor(Color color, int scale) => new((int)MathF.Round(color.R * scale), (int)MathF.Round(color.G * scale), (int)MathF.Round(color.B * scale));
    private static readonly StringName TintParameter = "tint";
    private static void WriteVertex(byte[] bytes, int offset, Vector3 vertex)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset, 4), vertex.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 4, 4), vertex.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 8, 4), vertex.Z);
    }
}
