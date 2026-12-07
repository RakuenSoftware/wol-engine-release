using Godot;
using System.Collections.Generic;

namespace Wol.Engine.World;

/// <summary>
/// First-draw warm-up. Godot compiles a surface's pipelines ahead when the surface enters the scene, but with multisampled
/// 3D (the default display) those ahead-of-time keys do not match the ones the draw asks for, so each new material's first
/// appearance on screen compiles its colour and depth pipelines on the spot (about half a second on a cold cache). The
/// scene therefore draws every new mesh once, sub-pixel in front of the camera, on the frame after it is loaded (a load
/// is behind a held or black picture): the draw-time compilation happens then instead of when the drawing first comes
/// into view. Nothing is visible and nothing of the scene's state changes; the copies are removed after one drawn frame.
/// </summary>
public partial class FieldScene
{
    /// <summary>Scale of a warm-up copy: far below one pixel at its distance, so it rasterizes nothing.</summary>
    public const float WarmUpScale = 1e-5f;
    /// <summary>Distance of the warm-up copies in front of the camera (inside every field camera's depth range).</summary>
    public const float WarmUpDistance = 1f;
    private readonly List<MeshInstance3D> _warmUps = new();
    private readonly HashSet<(ulong Mesh, ulong Material)> _warmed = new();
    private int _warmUpFrames;

    /// <summary>The warm-up copies drawn on the next frame (checks read them).</summary>
    public IReadOnlyList<MeshInstance3D> WarmUpDrawings => _warmUps;

    /// <summary>Queues one sub-pixel draw of every mesh (with its material override) under <paramref name="root"/> not drawn
    /// this way before. Needs the scene's camera.</summary>
    public void WarmUpDrawingsUnder(Node root)
    {
        if (Camera == null || !IsInstanceValid(Camera)) return;
        foreach (var node in root.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (node is not MeshInstance3D source || source.Mesh == null || _warmUps.Contains(source)) continue;
            var key = (source.Mesh.GetInstanceId(), source.MaterialOverride?.GetInstanceId() ?? 0);
            if (!_warmed.Add(key)) continue;
            var copy = new MeshInstance3D
            {
                Name = "WarmUp", Mesh = source.Mesh, MaterialOverride = source.MaterialOverride, MaterialOverlay = source.MaterialOverlay, Layers = source.Layers,
                CastShadow = source.CastShadow, Transparency = source.Transparency, Position = new(0, 0, -WarmUpDistance), Scale = Vector3.One * WarmUpScale,
            };
            for (int surface = 0; surface < source.GetSurfaceOverrideMaterialCount(); surface++) copy.SetSurfaceOverrideMaterial(surface, source.GetSurfaceOverrideMaterial(surface));
            Camera.AddChild(copy); _warmUps.Add(copy);
        }
        if (_warmUps.Count > 0) _warmUpFrames = 2;
    }

    /// <summary>Called each processed frame: the copies stay for the first drawn frame after they were queued.</summary>
    private void StepWarmUp()
    {
        if (_warmUps.Count == 0 || --_warmUpFrames > 0) return;
        foreach (var copy in _warmUps) if (IsInstanceValid(copy)) copy.QueueFree();
        _warmUps.Clear();
    }
}
