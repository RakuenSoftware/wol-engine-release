using Godot;
using GArray = Godot.Collections.Array;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private static readonly StringName FixedYMirroredMeta = "fixed_y_mirrored";

    /// <summary>A y-axis billboard builds its x axis as up x camera-back, which a mirrored view does not reflect, so its
    /// local +x would draw toward screen left while every other billboard and the rest of the picture follow the mirror.
    /// Under a mirrored view the surfaces of y-axis billboard materials carry their x coordinates negated, which draws
    /// local +x toward screen right as a full billboard does.</summary>
    private void SyncFixedYBillboardMirror()
    {
        foreach (var mesh in ModelMeshes)
        {
            bool mirrored = mesh.HasMeta(FixedYMirroredMeta) && mesh.GetMeta(FixedYMirroredMeta).AsBool();
            if (mirrored == _mirrorView) continue;
            int count = mesh.GetSurfaceCount(); bool billboards = false;
            for (int surface = 0; surface < count; surface++) billboards |= mesh.SurfaceGetMaterial(surface) is BaseMaterial3D { BillboardMode: BaseMaterial3D.BillboardModeEnum.FixedY };
            if (!billboards) { mesh.SetMeta(FixedYMirroredMeta, _mirrorView); continue; }
            var surfaces = new (GArray Arrays, Godot.Collections.Array<GArray> Shapes, Material Material, string Name, Mesh.ArrayFormat Format)[count];
            for (int surface = 0; surface < count; surface++)
            {
                var material = mesh.SurfaceGetMaterial(surface); var arrays = mesh.SurfaceGetArrays(surface); var shapes = mesh.SurfaceGetBlendShapeArrays(surface);
                if (material is BaseMaterial3D { BillboardMode: BaseMaterial3D.BillboardModeEnum.FixedY })
                {
                    NegateX(arrays); foreach (var shape in shapes) NegateX(shape);
                }
                // Custom arrays (light normals) keep their formats.
                var custom = (Mesh.ArrayFormat)((long)mesh.SurfaceGetFormat(surface) & ((1L << ((int)Mesh.ArrayFormat.FormatCustomBits * 4)) - 1) << (int)Mesh.ArrayFormat.FormatCustomBase);
                surfaces[surface] = (arrays, shapes, material, mesh.SurfaceGetName(surface), custom);
            }
            mesh.ClearSurfaces(); _modelSources.Remove(mesh); // rounding reads the mirrored surfaces back
            for (int surface = 0; surface < count; surface++)
            {
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, surfaces[surface].Arrays, surfaces[surface].Shapes, null, surfaces[surface].Format);
                mesh.SurfaceSetMaterial(surface, surfaces[surface].Material); mesh.SurfaceSetName(surface, surfaces[surface].Name);
            }
            mesh.SetMeta(FixedYMirroredMeta, _mirrorView);
        }
    }

    private static void NegateX(GArray arrays)
    {
        foreach (var kind in new[] { Mesh.ArrayType.Vertex, Mesh.ArrayType.Normal })
        {
            if (arrays[(int)kind].VariantType != Variant.Type.PackedVector3Array) continue;
            var values = arrays[(int)kind].AsVector3Array();
            for (int index = 0; index < values.Length; index++) values[index].X = -values[index].X;
            arrays[(int)kind] = values;
        }
    }
}
