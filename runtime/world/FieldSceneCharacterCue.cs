using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class FieldScene
{
    public readonly Dictionary<string, string> ActorPresentationOwners = new();
    public readonly Dictionary<string, double> ActorProtectionUntil = new();
    private readonly List<string> _ownedActorQueue = new();
    private static readonly RigAnimation StopRig = new() { Stop = true };

    public Error PrepareActorPresentation(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        _spriteClips.TryAdd(actorId,default);
        if (!_attachmentStates.ContainsKey(actorId)) _attachmentStates.Add(actorId, new() { Actor = actorId });
        ActorAttachments.EnsureCapacity(Actors.Count); _orderedAttachments.EnsureCapacity(Actors.Count);
        if (!_actorTransformStates.ContainsKey(actorId)) _actorTransformStates.Add(actorId, new());
        ActorTransformTracks.EnsureCapacity(Actors.Count); ActorPresentationOwners.EnsureCapacity(Actors.Count);
        ActorProtectionUntil.EnsureCapacity(Actors.Count); _ownedActorQueue.EnsureCapacity(Actors.Count); return Error.Ok;
    }

    public Error ApplyCharacterCue(in CharacterCue cue, string defaultActor = "")
    {
        if ((uint)cue.Kind>(uint)CharacterCueKind.Retire || !cue.Offset.IsFinite() || !float.IsFinite(cue.Radians) || !double.IsFinite(cue.Ticks) || cue.Ticks < 0 ||
            cue.Kind == CharacterCueKind.Style && cue.Style == null || cue.Kind == CharacterCueKind.Rig && cue.Rig == null) return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        string actorId = cue.Actor ?? defaultActor;
        Actors.TryGetValue(actorId, out var actor);
        switch (cue.Kind)
        {
            case CharacterCueKind.Style: return ApplySpriteStyle(actorId, cue.Style!);
            case CharacterCueKind.Rig: return PlayRigAnimation(actorId, cue.Rig!);
            case CharacterCueKind.Offset:
                if (actor == null) return Error.InvalidData;
                var delta = cue.Offset;
                if (cue.Flag && SpriteStates.GetValueOrDefault(actorId)?.MirroredTransform == true) delta.X = -delta.X;
                actor.Position += delta; break;
            case CharacterCueKind.Face:
                return SetActorFacing(actorId,cue.Radians);
            case CharacterCueKind.Turn:
                if (actor == null) return Error.DoesNotExist;
                return SetActorFacing(actorId, ActorHeadings.GetValueOrDefault(actorId) + cue.Radians);
            case CharacterCueKind.Visible:
                if (actor == null) return Error.DoesNotExist;
                if (cue.Flag && !actor.Visible) { _presentationSnaps.Add(actorId); actor.ResetPhysicsInterpolation(); }
                if (cue.Flag && _stoppedVisualActors.Remove(actorId)) AnimationStates.Remove(actorId);
                actor.Visible = cue.Flag; break;
            case CharacterCueKind.Retire:
                foreach (var view in _modelViews) if (view.Actor==actorId && view.View is ModelInstance modeled) modeled.StopMotion();
                if (actor==null) return Error.DoesNotExist;
                actor.Visible=false;_stoppedVisualActors.Add(actorId);ActorTransformTracks.Remove(actorId);ActorMotion.Remove(actorId);ActorHeadingJobs.Remove(actorId);
                AnimationStates.Remove(actorId);FinishActorAnimation(actorId,ActorAnimationEnd.Interrupted);
                if (Rigs.ContainsKey(actorId)) { var stopped=PlayRigAnimation(actorId,StopRig);if (stopped!=Error.Ok) return stopped; }
                _presentationDirty=true;break;
            case CharacterCueKind.TransformTrack:
                string rateActor = cue.RateActor ?? actorId;
                if (actor == null || !TransformTracks.TryGetValue(cue.Target, out var track) || cue.HeadingActor != "" && !Actors.ContainsKey(cue.HeadingActor) || !Actors.ContainsKey(rateActor)) return Error.InvalidData;
                if (!_actorTransformStates.TryGetValue(actorId, out var playback)) return Error.Unconfigured;
                playback.Track = cue.Target; playback.Elapsed = 0; playback.Rate = ActorTimeScales.GetValueOrDefault(rateActor, 1); playback.HeadingActor = cue.HeadingActor;
                ActorTransformTracks[actorId] = playback;
                actor.Scale = Vector3.One * track.Scales[0]; actor.Position = track.Positions[0]; actor.Quaternion = (cue.HeadingActor == "" ? Quaternion.Identity : new Quaternion(Vector3.Up, ActorHeadings.GetValueOrDefault(cue.HeadingActor))) * track.Rotations[0];
                _stoppedVisualActors.Remove(actorId); _presentationSnaps.Add(actorId); actor.ResetPhysicsInterpolation(); break;
            case CharacterCueKind.Owner:
                if (actor == null || !Actors.ContainsKey(cue.Target) || actorId == cue.Target) return Error.InvalidParameter;
                string ancestor = cue.Target;
                while (ActorPresentationOwners.TryGetValue(ancestor, out var parent)) { ancestor = parent; if (ancestor == actorId) return Error.CyclicLink; }
                ActorPresentationOwners[actorId] = cue.Target; break;
            case CharacterCueKind.Protect:
                if (actor == null) return Error.InvalidParameter;
                ActorProtectionUntil[actorId] = ActorPresentationTick + cue.Ticks; break;
            case CharacterCueKind.ClearOwned:
                if (actor == null) return Error.DoesNotExist;
                _ownedActorQueue.Clear(); _ownedActorQueue.Add(actorId);
                for (int index = 0; index < _ownedActorQueue.Count; index++)
                {
                    string owner = _ownedActorQueue[index];
                    foreach (var entry in ActorPresentationOwners)
                    {
                        if (entry.Value != owner || ActorProtectionUntil.GetValueOrDefault(entry.Key) > ActorPresentationTick || !Actors.TryGetValue(entry.Key, out var child)) continue;
                        var result=ApplyCharacterCue(new() { Kind=CharacterCueKind.Retire,Actor=entry.Key });if (result!=Error.Ok) return result;
                        _ownedActorQueue.Add(entry.Key);
                    }
                }
                break;
        }
        return Error.Ok;
    }
}
