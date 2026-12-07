using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<string, ActorDeformationState> _actorDeformations = new();
    public Error PrepareActorDeformation(string actorId, int channels)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (channels is < 1 or > 1024) return Error.InvalidParameter;
        if (_actorDeformations.TryGetValue(actorId, out var existing)) return existing.Channels >= channels ? Error.Ok : Error.InvalidParameter;
        var state = new ActorDeformationState(channels);
        foreach (var view in _modelViews) if (view.Actor == actorId && view.Model && view.View is MeshInstance3D mesh) { state.Bind(mesh); break; }
        _actorDeformations.Add(actorId, state); return Error.Ok;
    }
    public Error SetActorDeformation(string actorId, int channel, float weight)
        => _actorDeformations.TryGetValue(actorId, out var state) ? state.Set(channel, weight) : Error.Unconfigured;
}
