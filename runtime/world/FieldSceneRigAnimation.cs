using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public partial class FieldScene
{
    /// <summary>Select the live animated root or the actor as the owner of facing.</summary>
    public Error SetRigHeadingFromAnimation(string actor,string anchor,float offset,bool enabled)
    {
        if(!float.IsFinite(offset))return Error.InvalidParameter;
        if(!Rigs.TryGetValue(actor,out var rig) || !rig.Anchors.TryGetValue(anchor,out var node))return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses();_presentationDirty=true;
        if(rig.AnimationOwnsHeading && !enabled)
        {
            var rotation=rig.Rotation;rotation.Y=ActorHeadings.GetValueOrDefault(actor);rig.Rotation=rotation;
            rotation=node.Rotation;rotation.Y=offset;node.Rotation=rotation;
        }
        rig.HeadingNode=node;rig.HeadingOffset=offset;rig.AnimationOwnsHeading=enabled;return Error.Ok;
    }

    public Error PrepareRigRibbon(string actor, int slot, int capacity, out RigRibbon? ribbon)
    {
        ribbon = null;
        if (slot is < 0 or >= 32 || capacity is < 2 or > 1024) return Error.InvalidParameter;
        if (!Rigs.TryGetValue(actor, out var rig)) return Error.DoesNotExist;
        if (slot >= rig.Ribbons.Length) Array.Resize(ref rig.Ribbons, slot + 1);
        if (rig.Ribbons[slot] is not { } prepared)
        {
            prepared = new RigRibbon(); rig.AddChild(prepared); rig.Ribbons[slot] = prepared;
        }
        var result = prepared.Prepare(capacity); if (result == Error.Ok) ribbon = prepared; return result;
    }

    public Error SetRigTerrainFollowing(string actor,bool enabled)
    {
        if(!Rigs.TryGetValue(actor,out var rig))return Error.DoesNotExist;
        if(enabled)
        {
            var grounded=GroundActor(actor);if(grounded!=Error.Ok)return grounded;
        }
        rig.FollowTerrain=enabled;return Error.Ok;
    }

    public Error SetRigVisibility(string actor, bool visible)
    {
        if (!Rigs.TryGetValue(actor,out var rig)) return Error.DoesNotExist;
        rig.Visible = visible; return Error.Ok;
    }

    public Error SetRigPartVisibility(string actor, string name, bool visible)
    {
        if (!Rigs.TryGetValue(actor,out var rig) || !rig.Anchors.TryGetValue(name,out var anchor) || anchor is not GeometryInstance3D part || !IsInstanceValid(part)) return Error.DoesNotExist;
        part.Visible = visible; return Error.Ok;
    }

    /// <summary>Start a second instance of the same installed model from another actor's current transform, heading and node pose.</summary>
    /// <remarks>Used when a source object is duplicated mid-animation, such as a Gear detaching a body part. Part visibility is not copied.</remarks>
    public Error CopyRigPose(string actor, string source)
    {
        if (actor == source || !Rigs.TryGetValue(actor,out var rig) || !Rigs.TryGetValue(source,out var origin) || !Actors.TryGetValue(actor,out var subject) || !Actors.TryGetValue(source,out var sourceActor)) return Error.DoesNotExist;
        if (rig.Bank != origin.Bank || subject.GetParent() != sourceActor.GetParent()) return Error.InvalidData;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        RigPoseTransitions.Remove(actor); RigSequences.Remove(actor); RigRootMotion.Remove(actor);
        FinishRigWaits(actor,null,RigAnimationEnd.Interrupted);
        rig.Sequence.BlendRemaining = 0; rig.Player.Stop(true); rig.NodeTracks.Clear();
        if (!CopyNodePose(rig,origin)) return Error.InvalidData;
        subject.Transform = sourceActor.Transform; ActorHeadings[actor] = ActorHeadings.GetValueOrDefault(source);
        foreach (var child in Actors) if (child.Value == subject || subject.IsAncestorOf(child.Value)) _presentationSnaps.Add(child.Key);
        NotifyRigCompletions(); return Error.Ok;
    }

    private static bool CopyNodePose(Node target, Node source)
    {
        int count = target.GetChildCount();
        if (count != source.GetChildCount() || target is Node3D != source is Node3D) return false;
        if (target is Node3D destination && source is Node3D origin) destination.Transform = origin.Transform;
        for (int index = 0; index < count; index++) if (!CopyNodePose(target.GetChild(index),source.GetChild(index))) return false;
        return true;
    }

    /// <summary>Give one node of the rig a stepped track that overrides the playing clip on that channel.</summary>
    /// <remarks>The track lasts until the rig's next <see cref="PlayRigAnimation"/> (including a stop), a pose copy
    /// onto the rig, or <see cref="ClearRigNodeTracks"/>. A second track on the same node and channel replaces the first.</remarks>
    public Error StartRigNodeTrack(string actor, in RigNodeTrackRequest request)
    {
        if ((uint)request.Channel > (uint)RigNodeChannel.Scale || (uint)request.Curve > (uint)RigNodeCurve.Accelerate || (uint)request.Order > (uint)EulerOrder.Zyx ||
            request.Steps < 1 || request.Period < 1 || !request.Start.IsFinite() || !request.End.IsFinite() || !float.IsFinite(request.Quantum) || request.Quantum < 0) return Error.InvalidData;
        if (!Rigs.TryGetValue(actor,out var rig) || request.Node == null || !rig.Anchors.TryGetValue(request.Node,out var node) || !IsInstanceValid(node)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        RigNodeTrack? track = null;
        foreach (var existing in rig.NodeTracks) if (existing.Node == node && existing.Channel == request.Channel) { track = existing; break; }
        if (track == null) { track = new(); rig.NodeTracks.Add(track); }
        var current = request.Channel switch { RigNodeChannel.Position => node.Position, RigNodeChannel.Scale => node.Scale, _ => node.Basis.Orthonormalized().GetEuler(request.Order) };
        track.Node = node; track.Channel = request.Channel; track.Curve = request.Curve; track.Order = request.Order; track.Steps = request.Steps; track.Period = request.Period;
        track.Quantum = request.Quantum; track.Continue = request.Continue; track.Phase = 0;
        track.Start = request.Start + (request.RelativeStart ? current : Vector3.Zero); track.End = request.End + (request.RelativeEnd ? current : Vector3.Zero);
        track.Current = request.Curve == RigNodeCurve.Accelerate ? new() { Value = current, Rate = track.Start, Change = track.End } : new() { Value = track.Start };
        track.Next = track.Advance(track.Current); track.Apply();
        return Error.Ok;
    }

    /// <summary>Drop every node track of the rig; each node keeps its last value until a clip writes it again.</summary>
    public Error ClearRigNodeTracks(string actor)
    {
        if (!Rigs.TryGetValue(actor,out var rig)) return Error.DoesNotExist;
        rig.NodeTracks.Clear(); return Error.Ok;
    }

    public Error StopRigRootMotion(string actor)
    {
        if (!Rigs.ContainsKey(actor)) return Error.DoesNotExist;
        RigRootMotion.Remove(actor); return Error.Ok;
    }

    public Error PrepareRigAnimation(string actor, RigAnimation request,string? bank=null)
    {
        if (!(bank==null?Rigs.TryGetValue(actor,out var rig):_rigBanks.TryGetValue((actor,bank),out rig))) return Error.DoesNotExist;
        var player=rig.Player;
        if (request.Stop || rig.Animations.Contains(request)) return Error.Ok;
        if (request.Clips.Length == 0 || !float.IsFinite(request.BlendTicks) || request.BlendTicks < 0 || !float.IsFinite(request.StartSeconds) || request.StartSeconds < 0 || (uint)request.RotationOrder>(uint)EulerOrder.Zyx || request.PoseRelative && (!request.PoseTransition || request.BlendTicks<=0 || request.Clips.Length!=1 || request.Loop)) return Error.InvalidData;
        if(request.PoseSteps.Length!=0 && request.PoseSteps.Length!=request.Clips.Length)return Error.InvalidData;
        foreach(var track in request.NodeTracks)if(BindAttachmentAnchor(actor,track.Node,out var tracked)!=Error.Ok || tracked==null)return Error.DoesNotExist;
        foreach(var step in request.PoseSteps)if(!float.IsFinite(step.Ticks) || !float.IsFinite(step.Limit) || step.Ticks<0 || step.Limit<0 || step.Ticks>0 && (step.Target.Length==0 || step.Limit<=0) || (uint)step.Order>(uint)EulerOrder.Zyx)return Error.InvalidData;
        if(request.Loop && request.PoseSteps.Length>0 && request.PoseSteps[^1].Ticks>0)return Error.InvalidData;
        if (request.RootDeltas != null)
        {
            if (request.RootDeltas.Length == 0 || !float.IsFinite(request.RootPeriod) || request.RootPeriod <= 0 || !float.IsFinite(request.RootHeading)) return Error.InvalidData;
            foreach (var delta in request.RootDeltas) if (!delta.IsFinite()) return Error.InvalidData;
        }
        if (request.Names.Length == 0)
        {
            request.Names = new StringName[request.Clips.Length];
            for (int index = 0; index < request.Clips.Length; index++) request.Names[index] = request.Clips[index];
        }
        if (request.Names.Length != request.Clips.Length) return Error.InvalidData;
        if(request.PoseTargets.Length==0 && request.PoseSteps.Length>0)
        {
            request.PoseTargets=new StringName[request.PoseSteps.Length];
            for(int index=0;index<request.PoseSteps.Length;index++)request.PoseTargets[index]=request.PoseSteps[index].Target;
        }
        int count = 0;
        for (int clip = 0; clip < request.Clips.Length+request.PoseSteps.Length; clip++)
        {
            bool target=clip>=request.Clips.Length;int index=target?clip-request.Clips.Length:clip;
            if(target && request.PoseSteps[index].Ticks==0)continue;
            string name = target?request.PoseSteps[index].Target:request.Clips[index];var identity=target?request.PoseTargets[index]:request.Names[index];if (!player.HasAnimation(identity)) return Error.FileMissingDependencies;
            if (!rig.Clips.TryGetValue(identity, out var animation)) { animation = player.GetAnimation(identity); rig.Clips.Add(identity,animation); }
            // Only a request that eases into a pose needs the posed nodes; a skeleton's bone tracks have none to give.
            if (!request.PoseTransition && request.PoseSteps.Length == 0) continue;
            if (!rig.PoseNodes.TryGetValue(name, out var nodes))
            {
                var selected = new HashSet<Node3D>(); var root = player.GetNode(player.RootNode);
                for (int track = 0; track < animation.GetTrackCount(); track++)
                    if (animation.TrackGetType(track) is Animation.TrackType.Position3D or Animation.TrackType.Rotation3D or Animation.TrackType.Scale3D)
                    {
                        using var path = animation.TrackGetPath(track); if (path.GetSubNameCount() != 0) return Error.Unavailable;
                        if (root.GetNodeOrNull<Node3D>(path) is not { } node) return Error.DoesNotExist; selected.Add(node);
                    }
                nodes = new Node3D[selected.Count]; selected.CopyTo(nodes); rig.PoseNodes.Add(name,nodes);
            }
            count = Math.Max(count,nodes.Length);
        }
        var pose = rig.Pose;
        if (pose.Start.Length < count)
        {
            if (RigPoseTransitions.ContainsKey(actor)) return Error.Busy;
            pose.Start = new Transform3D[count]; pose.Target = new Transform3D[count]; pose.Angles = new Vector3[count]; pose.Destination = new Vector3[count];
        }
        rig.Animations.Add(request); return Error.Ok;
    }

    /// <summary>
    /// Plays a prepared request once the running clip reaches its end, which then stops looping; with nothing running
    /// it plays at once. A later play or queue replaces it.
    /// </summary>
    public Error QueueRigAnimation(string actorId, RigAnimation request)
    {
        if (!Rigs.TryGetValue(actorId, out var rig)) return Error.DoesNotExist;
        if (request.Stop || !rig.Animations.Contains(request)) return Error.Unconfigured;
        if (!RigSequences.ContainsKey(actorId) || !rig.Player.IsPlaying()) return PlayRigAnimation(actorId, request);
        rig.Queued = request;
        if (rig.Clips.TryGetValue(rig.Player.CurrentAnimation, out var clip)) clip.LoopMode = Animation.LoopModeEnum.None;
        return Error.Ok;
    }

    /// <summary>Whether an actor's rig is playing toward an end: a sequence still running, other than its last clip looping.</summary>
    public bool IsRigAnimating(string actorId) =>
        RigSequences.TryGetValue(actorId, out var sequence) && !(sequence.Loop && sequence.Next == sequence.Clips.Length) || Rigs.TryGetValue(actorId, out var rig) && rig.Queued != null;

    public Error PlayRigAnimation(string actorId, RigAnimation request, in PresentationReceipt receipt = default, RigCompletion? completed = null)
    {
        if (!Rigs.TryGetValue(actorId,out var rig)) return request.Stop ? Error.DoesNotExist : Error.InvalidData;
        var player=rig.Player;
        if (!request.Stop && !rig.Animations.Contains(request)) return Error.Unconfigured;
        if (completed != null && (!receipt.Awaited || _rigWaitAddresses.ContainsKey(receipt) || request.Loop && !request.Stop)) return Error.InvalidParameter;
        if (completed != null && _rigWaitAddresses.Count + _rigCompletions.Count >= _rigWaits.Length) return Error.OutOfMemory;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        RigPoseTransitions.Remove(actorId); RigSequences.Remove(actorId); rig.Queued = null; rig.NodeTracks.Clear();
        FinishRigWaits(actorId,null,RigAnimationEnd.Interrupted);
        if (request.Stop) { RigRootMotion.Remove(actorId); rig.Sequence.BlendRemaining = 0; player.Stop(true); }
        else
        {
            if (request.RootDeltas != null)
            {
                var motion = rig.Motion; motion.Deltas = request.RootDeltas; motion.Period = request.RootPeriod; motion.Phase = 0; motion.HeadingOffset = request.RootHeading; motion.Loop = request.RootLoop; RigRootMotion[actorId] = motion;
            }
            float blend = request.BlendTicks;
            var sequence = rig.Sequence; sequence.Definition=request;sequence.BlendRemaining = blend; sequence.Clips = request.Names; sequence.Next = 0; sequence.Loop = request.Loop; sequence.BlendTicks = blend; RigSequences[actorId] = sequence;
            AdvanceRigSequence(actorId);
            foreach (var track in request.NodeTracks) { var started = StartRigNodeTrack(actorId, track); if (started != Error.Ok) return started; }
        }
        Error result = Error.Ok;
        if (completed != null) result = WaitForRig(actorId,RigWaitMode.Clip,receipt,completed);
        NotifyRigCompletions(); return result;
    }
}
