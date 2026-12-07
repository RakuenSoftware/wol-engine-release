using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<string, ActorAttachment> _attachmentStates = new();
    private readonly List<ActorAttachment> _orderedAttachments = new();
    private readonly HashSet<string> _cameraSpaceActors = new();
    private readonly Stack<string> _attachmentPending = new();
    private readonly HashSet<string> _attachmentVisited = new();

    /// <summary>Compose an actor's local transform with another actor's complete transform.</summary>
    public Error ParentActor(string actor,string parent,string anchorName="")
    {
        if(!Actors.TryGetValue(actor,out var subject))return Error.DoesNotExist;
        Node3D root=Geometry;
        if(parent!="" && !Actors.TryGetValue(parent,out root!))return Error.DoesNotExist;
        if(anchorName!="")
        {
            if(!Rigs.TryGetValue(parent,out var rig) || !rig.Anchors.TryGetValue(anchorName,out var anchor))return Error.DoesNotExist;
            root=anchor;
        }
        if(subject==root || subject.IsAncestorOf(root))return Error.CyclicLink;
        _presentation?.RestorePresentationPoses();
        if(subject.GetParent()!=root)subject.Reparent(root,false);
        foreach(var child in Actors)if(child.Value==subject || subject.IsAncestorOf(child.Value))_presentationSnaps.Add(child.Key);
        _presentationDirty=true;return Error.Ok;
    }

    /// <summary>Express an actor in the active camera's frame, or return it to the field, keeping its current world placement.</summary>
    /// <remarks>Local position, motion and attachments then follow the camera, as for objects drawn without the world-to-view transform.</remarks>
    public Error SetActorCameraSpace(string actor,bool enabled)
    {
        if(!Actors.TryGetValue(actor,out var subject) || Camera==null)return Error.DoesNotExist;
        Node3D root=enabled?Camera:Geometry;
        if(_cameraSpaceActors.Contains(actor)==enabled)return Error.Ok;
        if(subject==root || subject.IsAncestorOf(root))return Error.CyclicLink;
        if(enabled && ActorAttachments.ContainsKey(actor))DetachActor(actor);
        _presentation?.RestorePresentationPoses();
        subject.Reparent(root,true);if(enabled)_cameraSpaceActors.Add(actor);else _cameraSpaceActors.Remove(actor);
        foreach(var child in Actors)if(child.Value==subject || subject.IsAncestorOf(child.Value))_presentationSnaps.Add(child.Key);
        _presentationDirty=true;return Error.Ok;
    }

    /// <summary>Resolve the installed rig's actual anchor once while binding content.</summary>
    public Error BindAttachmentAnchor(string target, string name, out Node3D? anchor)
    {
        anchor = null;
        if (!Actors.TryGetValue(target, out var actor)) return Error.DoesNotExist;
        if (name == "") { anchor = actor; return Error.Ok; }
        foreach (var bank in _rigBanks)
        {
            if (bank.Key.Actor!=target) continue;
            if (!bank.Value.Anchors.TryGetValue(name,out var node))
            {
                if (bank.Value.FindChild(name,true,false) is not Node3D found) continue;
                node=found; bank.Value.Anchors.Add(name,node);
            }
            if (anchor==null || Rigs.TryGetValue(target,out var selected) && selected==bank.Value) anchor=node;
        }
        return anchor==null?Error.DoesNotExist:Error.Ok;
    }

    public Error AttachActor(string actor, string target, Vector3 offset = default, PositionAxes axes = PositionAxes.Xyz,
        bool follow = true, bool inheritHeading = false, float quantum = 0, AttachmentRounding rounding = default, Node3D? anchor = null, string anchorName = "", int targetDrawingAnchor=-1,int subjectDrawingAnchor=-1,string positionActor="")
    {
        if (targetDrawingAnchor < -1 || subjectDrawingAnchor < -1) return Error.InvalidParameter;
        if (!offset.IsFinite() || !float.IsFinite(quantum) || quantum < 0 || quantum > 0 && follow ||
            (axes & ~PositionAxes.Xyz) != 0 || rounding.X is not (PositionRounding.Floor or PositionRounding.Ceiling or PositionRounding.Nearest) || rounding.Y is not (PositionRounding.Floor or PositionRounding.Ceiling or PositionRounding.Nearest) || rounding.Z is not (PositionRounding.Floor or PositionRounding.Ceiling or PositionRounding.Nearest)) return Error.InvalidData;
        if (!Actors.TryGetValue(actor, out var subject) || !Actors.TryGetValue(target, out var root) || actor == target) return Error.InvalidData;
        if(positionActor!="" && !Actors.ContainsKey(positionActor))return Error.DoesNotExist;
        if (!_attachmentStates.TryGetValue(actor, out var state)) return Error.Unconfigured;
        var pending=_attachmentPending;var visited=_attachmentVisited;pending.Clear();visited.Clear();pending.Push(target);if(positionActor!="")pending.Push(positionActor);
        while(pending.TryPop(out string? ancestor))
        {
            if(ancestor==actor)return Error.CyclicLink;
            if(!visited.Add(ancestor) || !ActorAttachments.TryGetValue(ancestor,out var parent))continue;
            pending.Push(parent.Target);if(parent.PositionActor!="")pending.Push(parent.PositionActor);
        }
        if (anchorName!="")
        {
            if (!Rigs.TryGetValue(target,out var selected) || !selected.Anchors.TryGetValue(anchorName,out var selectedAnchor)) return Error.DoesNotExist;
            anchor=selectedAnchor;
        }
        anchor ??= root;
        if (!IsInstanceValid(anchor) || anchor != root && !root.IsAncestorOf(anchor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        var point = Geometry.ToLocal(anchor.ToGlobal(offset)); var position = subject.Position;
        if(positionActor!="")point+=Actors[positionActor].Position-Geometry.ToLocal(anchor.GlobalPosition);
        if(targetDrawingAnchor>=0) {if(!TryGetDrawingAnchor(target,targetDrawingAnchor,out var targetOffset))return Error.DoesNotExist;point+=targetOffset;}
        if(subjectDrawingAnchor>=0) {if(!TryGetDrawingAnchor(actor,subjectDrawingAnchor,out var subjectOffset))return Error.DoesNotExist;point-=subjectOffset;}

        if (quantum > 0)
        {
            var origin = positionActor!=""?Actors[positionActor].Position:Geometry.ToLocal(anchor.GlobalPosition);
            for (int axis = 0; axis < 3; axis++)
            {
                float units = origin[axis] / quantum;
                var mode = axis == 0 ? rounding.X : axis == 1 ? rounding.Y : rounding.Z;
                point[axis] += (mode == PositionRounding.Ceiling ? Mathf.Ceil(units) : mode == PositionRounding.Nearest ? Mathf.Round(units) : Mathf.Floor(units)) * quantum - origin[axis];
            }
        }
        // A camera-space subject receives the field point in the camera's frame.
        if (_cameraSpaceActors.Contains(actor))
        {
            if (axes != PositionAxes.Xyz || follow) return Error.InvalidData;
            point = Camera.ToLocal(Geometry.ToGlobal(point));
        }
        for (int axis = 0; axis < 3; axis++) if ((axes & (PositionAxes)(1 << axis)) != 0) position[axis] = point[axis];
        subject.Position = position;
        if (inheritHeading) { ActorHeadings[actor] = ActorHeadings.GetValueOrDefault(target); UpdateCharacterDirection(actor, false); }
        if (!follow) return DetachActor(actor);
        state.Target = target; state.PositionActor=positionActor; state.Anchor = anchor; state.AnchorName=anchorName; state.Offset = offset; state.Axes = axes; state.TargetDrawingAnchor=targetDrawingAnchor;state.SubjectDrawingAnchor=subjectDrawingAnchor;
        if (!ActorAttachments.ContainsKey(actor)) { ActorAttachments.Add(actor, state); _orderedAttachments.Add(state); }
        // Rebuild the traversal order only when a relationship changes. Ticks visit each owner once.
        for(int pass=0;pass<_orderedAttachments.Count;pass++)
        {
            bool changed=false;
            foreach (var binding in _orderedAttachments)
            {
                int depth=ActorAttachments.TryGetValue(binding.Target,out var basisParent)?basisParent.Depth+1:0;
                if(binding.PositionActor!="" && ActorAttachments.TryGetValue(binding.PositionActor,out var positionParent))depth=Math.Max(depth,positionParent.Depth+1);
                changed|=binding.Depth!=depth;binding.Depth=depth;
            }
            if(!changed)break;
        }
        for (int i = 1; i < _orderedAttachments.Count; i++)
        {
            var binding = _orderedAttachments[i]; int slot = i;
            while (slot > 0 && _orderedAttachments[slot - 1].Depth > binding.Depth) { _orderedAttachments[slot] = _orderedAttachments[slot - 1]; slot--; }
            _orderedAttachments[slot] = binding;
        }
        return Error.Ok;
    }

    public Error DetachActor(string actor)
    {
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        if (ActorAttachments.Remove(actor, out var state))
        {
            for (int index=0;index<_orderedAttachments.Count;index++) if (ReferenceEquals(_orderedAttachments[index],state)) { _orderedAttachments.RemoveAt(index); break; }
            state.Target = ""; state.AnchorName=""; state.PositionActor=""; state.Anchor = null!;
        }
        return Error.Ok;
    }
}
