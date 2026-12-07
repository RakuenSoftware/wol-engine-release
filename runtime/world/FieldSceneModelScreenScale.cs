using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    public Error SetModelScreenScale(string actor,in ModelScreenScale settings)
    {
        if (!settings.IsValid) return Error.InvalidData;
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        if (_presentation==null) return Error.Unavailable;
        Node3D? model=null;
        foreach (var view in _modelViews) if (view.Actor==actor && view.Model) { model=view.View; break; }
        if (model==null) return Error.DoesNotExist;
        var pose=ModelScreenScales.TryGetValue(actor,out var existing)?existing.Pose:model.Transform;
        ModelScreenScales[actor]=(settings.PixelsPerUnit,settings.ReferenceSize,settings.DepthQuantum,settings.FocalQuantum,settings.InverseQuantum,settings.ScaleQuantum,pose,model);
        return Error.Ok;
    }
    public Error ClearModelScreenScale(string actor)
    {
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        if (ModelScreenScales.Remove(actor,out var previous)) previous.View.Transform=previous.Pose;
        return Error.Ok;
    }
}
