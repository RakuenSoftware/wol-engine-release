using System;
using System.Text.Json;
using Godot;

namespace Wol.Engine.World;

public readonly record struct ModelScreenScale(double PixelsPerUnit,Vector2 ReferenceSize,double DepthQuantum=0,double FocalQuantum=0,double InverseQuantum=0,double ScaleQuantum=0)
{
    public bool IsValid => double.IsFinite(PixelsPerUnit) && PixelsPerUnit>0 && PixelsPerUnit<=float.MaxValue && ReferenceSize.IsFinite() && ReferenceSize.X>0 && ReferenceSize.Y>0 && double.IsFinite(DepthQuantum) && DepthQuantum>=0 && DepthQuantum<=float.MaxValue && double.IsFinite(FocalQuantum) && FocalQuantum>=0 && FocalQuantum<=float.MaxValue && double.IsFinite(InverseQuantum) && InverseQuantum>=0 && InverseQuantum<=float.MaxValue && double.IsFinite(ScaleQuantum) && ScaleQuantum>=0 && ScaleQuantum<=float.MaxValue;
    public static ModelScreenScale Load(JsonElement source)
    {
        foreach (var property in source.EnumerateObject()) if (property.Name is not ("actor" or "enabled" or "pixels_per_unit" or "reference_size" or "depth_quantum" or "focal_quantum" or "inverse_quantum" or "scale_quantum")) throw new ArgumentException("Unknown model screen scale property: "+property.Name);
        var size=source.GetProperty("reference_size"); if (size.GetArrayLength()!=2) throw new ArgumentException("A model screen scale needs two reference dimensions.");
        var result=new ModelScreenScale(source.GetProperty("pixels_per_unit").GetDouble(),new(size[0].GetSingle(),size[1].GetSingle()),source.TryGetProperty("depth_quantum",out var depth)?depth.GetDouble():0,source.TryGetProperty("focal_quantum",out var focal)?focal.GetDouble():0,source.TryGetProperty("inverse_quantum",out var inverse)?inverse.GetDouble():0,source.TryGetProperty("scale_quantum",out var scale)?scale.GetDouble():0);
        if (!result.IsValid) throw new ArgumentException("Invalid model screen scale."); return result;
    }
}
