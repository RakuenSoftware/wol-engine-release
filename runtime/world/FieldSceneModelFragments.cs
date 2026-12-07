using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly List<ModelFragments> _modelFragments = new();
    /// <summary>Fragment bursts still moving.</summary>
    public IReadOnlyList<ModelFragments> ModelFragmentBursts => _modelFragments;

    /// <summary>
    /// Release an actor's model primitives as fragments (see <see cref="ModelFragmentBurst"/>). The fragments keep the frame
    /// the model has now and its materials, move once per actor tick and outlive the actor; the model itself is unchanged
    /// (hide it separately when it stops drawing). <paramref name="seed"/> starts the fragments' random draws.
    /// </summary>
    public Error ReleaseModelFragments(string actor, ModelFragmentBurst burst, int seed)
    {
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        MeshInstance3D? model = null;
        foreach (var view in _modelViews) if (view.Actor == actor && view.Model && view.View is MeshInstance3D mesh && mesh.Mesh != null) { model = mesh; break; }
        if (model == null) return Error.Unconfigured;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        var fragments = new ModelFragments { Name = "Fragments" }; AddChild(fragments);
        // Fragments break the authored primitives, never a rounded display mesh.
        var result = fragments.Start(burst, SourceMeshOf(model.Mesh!), model.GetActiveMaterial, model.GlobalTransform, seed);
        if (result != Error.Ok) { RemoveChild(fragments); fragments.QueueFree(); return result; }
        _modelFragments.Add(fragments); return Error.Ok;
    }

    private void AdvanceModelFragments()
    {
        for (int index = _modelFragments.Count - 1; index >= 0; index--)
        {
            var fragments = _modelFragments[index];
            if (IsInstanceValid(fragments) && fragments.Advance()) continue;
            if (IsInstanceValid(fragments)) { RemoveChild(fragments); fragments.QueueFree(); }
            _modelFragments.RemoveAt(index);
        }
    }

    private void ClearModelFragments()
    {
        foreach (var fragments in _modelFragments) if (IsInstanceValid(fragments)) { RemoveChild(fragments); fragments.QueueFree(); }
        _modelFragments.Clear();
    }
}
