using System;
using Godot;

namespace Wol.Engine.World;

/// <summary>An actor's deformation channels, retained when its model is replaced.</summary>
public sealed class ActorDeformationState(int channels)
{
    private readonly float[] _weights = channels > 0 ? new float[channels] : throw new ArgumentOutOfRangeException(nameof(channels));
    private MeshInstance3D? _view;
    private int _visibleChannels;
    public int Channels => _weights.Length;
    public void Bind(MeshInstance3D? view)
    {
        _view = view; _visibleChannels = view?.Mesh is ArrayMesh mesh ? mesh.GetBlendShapeCount() : 0;
        for (int index = 0; index < Math.Min(_visibleChannels, _weights.Length); index++) view!.SetBlendShapeValue(index, _weights[index]);
    }
    public Error Set(int channel, float value)
    {
        if ((uint)channel >= _weights.Length || !float.IsFinite(value)) return Error.InvalidParameter;
        // A model without deformation data has no such source operation.
        if (_visibleChannels == 0) return Error.Ok;
        float weight = Math.Clamp(value, 0, 1); _weights[channel] = weight;
        if (channel < _visibleChannels) _view!.SetBlendShapeValue(channel, weight);
        return Error.Ok;
    }
}
