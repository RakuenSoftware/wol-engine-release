using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class ModelInstance
{
    private Mesh? _vertexColourSource;
    private ArrayMesh? _vertexColourMesh;
    private byte[][] _vertexAttributes = [], _sourceVertexAttributes = [];
    private int[] _vertexStrides = [], _vertexColourOffsets = [], _vertexCounts = [];
    private StandardMaterial3D?[] _vertexColourMaterials = [];

    /// <summary>Restore the source mesh before another owning mesh operation replaces this private drawing.</summary>
    internal void ResetVertexColours()
    {
        if (_vertexColourMesh == null) return;
        if (Mesh == _vertexColourMesh) Mesh = _vertexColourSource;
        _vertexColourMesh.Dispose(); _vertexColourMesh = null; _vertexColourSource = null;
        foreach (var material in _vertexColourMaterials) material?.Dispose();
        _vertexColourMaterials = [];
        _vertexAttributes = _sourceVertexAttributes = []; _vertexStrides = _vertexColourOffsets = _vertexCounts = [];
    }

    internal ArrayMesh? VertexColourMesh => _vertexColourMesh;
    internal Mesh? VertexColourSource => _vertexColourSource;
    internal IReadOnlyList<StandardMaterial3D?> VertexColourMaterials => _vertexColourMaterials;

    internal Error SetVertexColours(IReadOnlyList<Color[]?> colours, bool unshaded, Func<Material, StandardMaterial3D?> vertexLitSource, Action beforeChange)
    {
        if (AppearancePrepared) return Error.Busy;
        if (Mesh is not ArrayMesh current || colours.Count != current.GetSurfaceCount()) return Error.InvalidData;
        bool fresh = _vertexColourMesh == null;
        for (int surface = 0; surface < colours.Count; surface++)
        {
            if (colours[surface] is not { } row) continue;
            int count;
            if (fresh) { using var arrays = current.SurfaceGetArrays(surface); count = arrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array().Length; }
            else count = _vertexCounts[surface];
            var material = (_vertexColourSource ?? current).SurfaceGetMaterial(surface);
            bool supported = material is StandardMaterial3D;
            if (!supported && material is ShaderMaterial shader) supported = vertexLitSource(shader) != null;
            if (row.Length != count || !supported) return Error.InvalidData;
            foreach (var colour in row)
                if (!float.IsFinite(colour.R) || !float.IsFinite(colour.G) || !float.IsFinite(colour.B) || !float.IsFinite(colour.A) || colour.R < 0 || colour.R > 1 || colour.G < 0 || colour.G > 1 || colour.B < 0 || colour.B > 1 || colour.A < 0 || colour.A > 1) return Error.InvalidParameter;
        }
        if (fresh)
        {
            int count = current.GetSurfaceCount();
            var attributes = new byte[count][]; var strides = new int[count]; var offsets = new int[count]; var counts = new int[count];
            for (int surface = 0; surface < count; surface++)
            {
                using var arrays = current.SurfaceGetArrays(surface); counts[surface] = arrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array().Length;
                var format = (RenderingServer.ArrayFormat)current.SurfaceGetFormat(surface);
                if ((format & RenderingServer.ArrayFormat.FormatColor) == 0) return Error.Unavailable;
                strides[surface] = checked((int)RenderingServer.MeshSurfaceGetFormatAttributeStride(format, counts[surface]));
                offsets[surface] = checked((int)RenderingServer.MeshSurfaceGetFormatOffset(format, counts[surface], (int)Godot.Mesh.ArrayType.Color));
                using var data = RenderingServer.MeshGetSurface(current.GetRid(), surface); attributes[surface] = data["attribute_data"].AsByteArray();
                if (strides[surface] < 4 || offsets[surface] + 4 > strides[surface] || attributes[surface].Length != counts[surface] * strides[surface]) return Error.Unavailable;
            }
            beforeChange(); _vertexColourSource = current; _vertexColourMesh = (ArrayMesh)current.Duplicate();
            _sourceVertexAttributes = attributes; _vertexAttributes = new byte[count][]; _vertexStrides = strides; _vertexColourOffsets = offsets; _vertexCounts = counts;
            _vertexColourMaterials = new StandardMaterial3D?[count];
            for (int surface = 0; surface < count; surface++)
            {
                _vertexAttributes[surface] = (byte[])attributes[surface].Clone();
                if (current.SurfaceGetMaterial(surface) is StandardMaterial3D standard)
                {
                    _vertexColourMaterials[surface] = (StandardMaterial3D)standard.Duplicate();
                    _vertexColourMesh.SurfaceSetMaterial(surface, _vertexColourMaterials[surface]);
                }
            }
            Mesh = _vertexColourMesh;
        }
        bool invalidated = fresh;
        for (int surface = 0; surface < colours.Count; surface++)
        {
            var bytes = _vertexAttributes[surface]; bool changed = false;
            for (int vertex = 0; vertex < _vertexCounts[surface]; vertex++)
            {
                int at = vertex * _vertexStrides[surface] + _vertexColourOffsets[surface];
                for (int channel = 0; channel < 4; channel++)
                {
                    byte value = colours[surface] is { } row ? (byte)Math.Clamp((int)Math.Round(row[vertex][channel] * 255), 0, 255) : _sourceVertexAttributes[surface][at + channel];
                    if (bytes[at + channel] == value) continue;
                    bytes[at + channel] = value; changed = true;
                }
            }
            // Vertex lighting owns the source shader and its authored standard material. A packet-colour drawing
            // uses a private unshaded copy of that standard; the source shader (and light registrations) stay intact.
            Material? material = _vertexColourSource!.SurfaceGetMaterial(surface);
            var sourceStandard = material as StandardMaterial3D;
            if (colours[surface] != null && unshaded)
            {
                if (_vertexColourMaterials[surface] == null)
                {
                    var standard = sourceStandard;
                    standard ??= vertexLitSource(material);
                    _vertexColourMaterials[surface] = (StandardMaterial3D)standard!.Duplicate();
                    _vertexColourMaterials[surface]!.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
                }
                material = _vertexColourMaterials[surface];
            }
            else if (sourceStandard != null)
            {
                _vertexColourMaterials[surface] ??= (StandardMaterial3D)sourceStandard.Duplicate();
                material = _vertexColourMaterials[surface];
            }
            bool shadingChanged = material is StandardMaterial3D drawing && drawing.ShadingMode !=
                (colours[surface] != null && unshaded ? BaseMaterial3D.ShadingModeEnum.Unshaded : sourceStandard!.ShadingMode);
            // A row's colours are display values, whatever the source's own are held as; a restored row is the source's again.
            bool display = colours[surface] != null || (sourceStandard ?? vertexLitSource(_vertexColourSource!.SurfaceGetMaterial(surface)!))?.VertexColorIsSrgb == true;
            bool spaceChanged = material is StandardMaterial3D held && held.VertexColorIsSrgb != display;
            bool materialChanged = _vertexColourMesh!.SurfaceGetMaterial(surface) != material;
            if (!changed && !materialChanged && !shadingChanged && !spaceChanged) continue;
            if (!invalidated) { beforeChange(); invalidated = true; }
            if (shadingChanged) ((StandardMaterial3D)material!).ShadingMode = colours[surface] != null && unshaded ? BaseMaterial3D.ShadingModeEnum.Unshaded : sourceStandard!.ShadingMode;
            if (spaceChanged) ((StandardMaterial3D)material!).VertexColorIsSrgb = display;
            if (materialChanged) _vertexColourMesh.SurfaceSetMaterial(surface, material);
            if (changed) _vertexColourMesh.SurfaceUpdateAttributeRegion(surface, 0, bytes);
        }
        return Error.Ok;
    }
}
