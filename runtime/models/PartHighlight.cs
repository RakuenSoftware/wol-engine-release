// SPDX-License-Identifier: AGPL-3.0-only
using Godot;

namespace Wol.Engine.Models;

/// <summary>
/// Additive per-limb/part pulse highlight pass over a skinned Godot <see cref="Node3D"/> rig.
/// Maps each skin bind back to its ancestor bone's part index and drives a shared unshaded spatial shader.
/// </summary>
public static class PartHighlight
{
    private const string ShaderCode =
        "shader_type spatial; render_mode unshaded, blend_add, depth_draw_never, depth_test_disabled, cull_back; " +
        "uniform int bind_limb[64]; uniform int part; uniform float pulse; uniform float flash; varying float lit; " +
        "void vertex() { lit = part < 0 || bind_limb[min(int(BONE_INDICES.x), 63)] == part ? 1.0 : 0.0; } " +
        "void fragment() { ALBEDO = wol_out(wol_encode(vec3(0.15, 0.55, 0.6) * pulse * lit * (1.0 - flash) + vec3(0.95, 0.05, 0.05) * flash)); ALPHA = 1.0; }";

    private static Shader? _shader;

    public static void Clear(Node3D root) => Apply(root, null, 0);

    public static void Apply(Node3D root, int[]? boneLimbs, int part)
    {
        _shader ??= new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions(ShaderCode) };
        foreach (var node in root.FindChildren("*", "MeshInstance3D", true, false))
        {
            var instance = (MeshInstance3D)node;
            if (instance.Mesh == null) continue;
            for (int surface = 0; surface < instance.Mesh.GetSurfaceCount(); surface++)
            {
                if (instance.Mesh.SurfaceGetMaterial(surface) is not BaseMaterial3D material) continue;
                if (boneLimbs == null) { material.NextPass = null; continue; }
                var binds = new int[64];
                var skeleton = instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton);
                if (instance.Skin is { } skin)
                {
                    for (int b = 0; b < skin.GetBindCount() && b < 64; b++)
                    {
                        string name = skin.GetBindName(b).ToString();
                        if (name.Length == 0 && skeleton != null && skin.GetBindBone(b) is >= 0 and var idx && idx < skeleton.GetBoneCount())
                            name = skeleton.GetBoneName(idx);
                        int boneIndex = skeleton?.FindBone(name) ?? -1;
                        while (boneIndex >= 0 && skeleton != null)
                        {
                            string held = skeleton.GetBoneName(boneIndex);
                            if (held.StartsWith('b') && int.TryParse(held[1..], out int bone) && bone < boneLimbs.Length && boneLimbs[bone] != 0)
                            {
                                binds[b] = boneLimbs[bone];
                                break;
                            }
                            boneIndex = skeleton.GetBoneParent(boneIndex);
                        }
                    }
                }
                var pass = material.NextPass as ShaderMaterial ?? new ShaderMaterial { Shader = _shader };
                pass.SetShaderParameter("bind_limb", binds);
                pass.SetShaderParameter("part", part);
                pass.SetShaderParameter("flash", 1.0f);
                material.NextPass = pass;
            }
        }
    }

    public static void Pulse(Node3D root, float pulse, float flash)
    {
        foreach (var node in root.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (((MeshInstance3D)node).Mesh is not { } mesh) continue;
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                if (mesh.SurfaceGetMaterial(surface) is BaseMaterial3D { NextPass: ShaderMaterial pass })
                {
                    pass.SetShaderParameter("pulse", pulse);
                    pass.SetShaderParameter("flash", flash);
                }
            }
        }
    }
}
