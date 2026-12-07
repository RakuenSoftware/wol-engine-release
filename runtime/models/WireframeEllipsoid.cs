// SPDX-License-Identifier: AGPL-3.0-only
using Godot;

namespace Wol.Engine.Models;

/// <summary>
/// Reusable depth-tested wireframe ellipsoid <see cref="MeshInstance3D"/> (meridians + parallels) for
/// targeting/range spheres in 3D field scenes.
/// </summary>
public sealed class WireframeEllipsoid
{
    private MeshInstance3D? _node;

    public bool Visible => _node is { Visible: true };

    public void Hide()
    {
        if (_node != null) _node.Visible = false;
    }

    public void Show(Node parent, Transform3D space, Vector3 centre, float yawRadians, Vector3 radii, Color colour, int meridians = 4, int steps = 32)
    {
        if (_node == null)
        {
            _node = new MeshInstance3D
            {
                Name = "WireframeEllipsoid",
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = colour,
                    RenderPriority = 100,
                },
            };
            parent.AddChild(_node);
        }
        var mesh = new ImmediateMesh();
        var turn = new Basis(Vector3.Up, yawRadians);
        Vector3 Point(float lon, float lat) =>
            space * (centre + turn * new Vector3(radii.X * Mathf.Cos(lat) * Mathf.Cos(lon), radii.Y * Mathf.Sin(lat), radii.Z * Mathf.Cos(lat) * Mathf.Sin(lon)));

        mesh.SurfaceBegin(Mesh.PrimitiveType.Lines);
        for (int m = 0; m < meridians; m++)
        {
            float lon = m * Mathf.Pi / meridians;
            for (int i = 0; i < steps; i++)
            {
                mesh.SurfaceAddVertex(Point(lon, i * Mathf.Tau / steps));
                mesh.SurfaceAddVertex(Point(lon, (i + 1) * Mathf.Tau / steps));
            }
        }
        for (int p = -2; p <= 2; p++)
        {
            float lat = p * Mathf.Pi / 6f;
            for (int i = 0; i < steps; i++)
            {
                mesh.SurfaceAddVertex(Point(i * Mathf.Tau / steps, lat));
                mesh.SurfaceAddVertex(Point((i + 1) * Mathf.Tau / steps, lat));
            }
        }
        mesh.SurfaceEnd();
        _node.Mesh = mesh;
        _node.Visible = true;
    }

    public void Dispose()
    {
        _node?.QueueFree();
        _node = null;
    }
}
