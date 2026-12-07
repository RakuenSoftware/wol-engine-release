// SPDX-License-Identifier: AGPL-3.0-only
using Godot;

namespace Wol.Engine.Models;

/// <summary>
/// Post-animation <see cref="SkeletonModifier3D"/> rotating a single bone around its local Y axis
/// (e.g. head-tracking yaw in 4096ths of a turn).
/// </summary>
public partial class BoneYawModifier : SkeletonModifier3D
{
    public int Bone = -1;
    /// <summary>The turn, in 4096ths of a turn.</summary>
    public float Yaw;

    public override void _ProcessModificationWithDelta(double delta)
    {
        var skeleton = GetSkeleton();
        if (skeleton == null || Bone < 0 || Bone >= skeleton.GetBoneCount() || Yaw == 0) return;
        skeleton.SetBonePoseRotation(Bone, skeleton.GetBonePoseRotation(Bone) * new Quaternion(Vector3.Up, Yaw * Mathf.Tau / 4096f));
    }
}
