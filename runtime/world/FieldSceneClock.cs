using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public partial class FieldScene
{
    // Fixed native dictionary keys retain one owner across source ticks.

    private static readonly Variant PresentationKey_flip_x = "flip_x";
    private static readonly Variant PresentationKey_flip_y = "flip_y";
    private static readonly StringName BackgroundTilt="tilt",BackgroundPhase="phase",BackgroundHorizon="horizon",BackgroundHorizontalOffset="horizontal_offset",BackgroundBandWidth="band_width",BackgroundPixelSize="pixel_size";







    public bool PartyFollowImmediate { get; private set; }
    public void SetPartyFollowMode(bool immediate)
    {
        PartyFollowImmediate=immediate;
        if(!immediate){_trailActor="";_trailCursor=_trailCount=0;}
    }

    public void AdvancePresentation()
    {
        _presentation?.RestorePresentationPoses();
        ulong cpuStarted = CpuTimings == null ? 0 : Time.GetTicksUsec(); long cpuAllocated = CpuTimings == null ? 0 : GC.GetAllocatedBytesForCurrentThread(), phaseAllocated = cpuAllocated;
        if (CameraOrbitControlEnabled)
        {
            if (InputMap.HasAction(CameraLeftAction) && Input.IsActionPressed(CameraLeftAction)) OrbitCameraFromInput(-1);
            else if (InputMap.HasAction(CameraRightAction) && Input.IsActionPressed(CameraRightAction)) OrbitCameraFromInput(1);
        }
        PresentationTick++;
        if (_flipbooks.Count != 0) AdvanceFlipbooks();
        _echo?.Step();
        _filter?.Step();
        if (_dialogueShapes.Count != 0) AdvanceDialogueShapes();
        if (_picturesFront != null) AdvanceScreenPictures();
        ShowDome();
        bool advanceActors = _actorPauseTicks == 0;
        if (advanceActors) ActorPresentationTick++; else _actorPauseTicks--;
        GeometryTint?.Advance(ActorPresentationTick);
        SyncVertexLitMaterials();
        if (advanceActors && EventControlledInput && PlayerId!="" && ControlEnabled && !ActorJobs.ContainsKey(PlayerId))
        {
            bool available=_controlPending && (!DialoguesHoldPlayer || Dialogues.Count==0);
            var axis=available?_controlAxis:Vector2.Zero;
            MoveActor(new(axis.X,0,axis.Y),1/PresentationHz,jump:available && _controlJump,cameraRelative:true,speedScale:available?_controlSpeed:1,locomotion:available?_controlAnimation:null);
        }
        if(advanceActors)PushBodies();
        if(advanceActors && PlayerId!="" && Actors.TryGetValue(PlayerId,out var trailLeader))
        {
            var point=new ActorTrailPoint(trailLeader.Position,ActorHeadings.GetValueOrDefault(PlayerId),ActorWalkmeshes.GetValueOrDefault(PlayerId),ActorForcedAnimations.GetValueOrDefault(PlayerId,_controlAnimation??"walk"),ActorPhysics.GetValueOrDefault(PlayerId)?.Jump.Active??false);
            if(_trailActor!=PlayerId)
            {
                _trailActor=PlayerId;_trailCursor=0;_trailCount=1;_playerTrail[0]=point;
            }
            else if((ControlEnabled || PartyFollowImmediate) && (PartyFollowImmediate || _playerTrail[_trailCursor].Position.DistanceSquaredTo(point.Position)>.00000001f))
            {
                _trailCursor=(_trailCursor+1)%_playerTrail.Length;_playerTrail[_trailCursor]=point;_trailCount=Math.Min(_playerTrail.Length,_trailCount+1);
            }
            foreach(var follower in ActorPhysics)
            {
                string id=follower.Key;var body=follower.Value;
                if(id==PlayerId || !body.FollowPlayer || ActorJobs.ContainsKey(id) || !Actors.TryGetValue(id,out var actor) || !actor.Visible)continue;
                int spacing=Math.Clamp(body.FollowSpacing,0,_playerTrail.Length-1),offset=PartyFollowImmediate?0:Math.Min(spacing,_trailCount-1);
                var step=_playerTrail[(_trailCursor-offset+_playerTrail.Length)%_playerTrail.Length];
                bool walking=actor.Position.DistanceSquaredTo(step.Position)>.00000001f;
                actor.Position=step.Position;ActorWalkmeshes[id]=step.Layer;ActorHeadings[id]=step.Heading;body.Jump.Active=step.Jumping;
                if(step.Jumping)ActorForcedAnimations[id]=step.Animation;else ActorForcedAnimations.Remove(id);
                UpdateCharacterDirection(id,walking,locomotion:step.Animation);
            }
        }
        _controlPending=_controlJump=false;
        foreach (var animation in MaterialAnimations)
        {
            int period = animation.Period; var offsets = animation.Offsets; int index = (PresentationTick / period + animation.Phase) % offsets.Length;
            var offset = offsets[index]; var material = animation.Material; material.Uv1Offset = new(offset.X, offset.Y, 0);
            if (animation.Next is { } next)
            {
                float ratio = (float)PresentationTick / period % 1; var color = material.AlbedoColor; color.A = animation.Opacity * (1 - ratio); material.AlbedoColor = color;
                color = next.AlbedoColor; color.A = animation.Opacity * ratio; next.AlbedoColor = color;
                var following = offsets[(index + 1) % offsets.Length]; next.Uv1Offset = new(following.X, following.Y, 0);
            }
        }
        foreach(var animation in _textureStrips.Values)
        {
            if(!animation.Active)continue;
            for(int strip=0;strip<animation.Accumulators.Length;strip++)animation.Accumulators[strip]=unchecked((short)(animation.Accumulators[strip]+animation.Velocities[strip]));
            foreach(var drawing in animation.Drawings)
            {
                var surface=drawing.Surface;int canvasWidth=surface.Canvas.GetWidth();byte[] pixels=surface.Pixels;
                foreach(var span in drawing.Spans)
                {
                    int offset=(ushort)(animation.Accumulators[span.Strip]>>animation.Shift)%animation.Width*span.PixelsPerWord;
                    int width=animation.Width*span.PixelsPerWord,x=(span.Source.X+offset)%width;
                    int source=(span.Source.Y*drawing.SourceWidth+x)*4,destination=(span.Destination.Position.Y*canvasWidth+span.Destination.Position.X)*4;
                    if(span.Repeat)for(int pixel=0;pixel<span.Destination.Size.X;pixel++)drawing.Source.AsSpan(source,4).CopyTo(pixels.AsSpan(destination+pixel*4,4));
                    else
                    {
                        int first=Math.Min(span.Destination.Size.X,width-x);
                        drawing.Source.AsSpan(source,first*4).CopyTo(pixels.AsSpan(destination,first*4));
                        if(first<span.Destination.Size.X)drawing.Source.AsSpan(span.Source.Y*drawing.SourceWidth*4,(span.Destination.Size.X-first)*4).CopyTo(pixels.AsSpan(destination+first*4,(span.Destination.Size.X-first)*4));
                    }
                }
                surface.Dirty=true;
            }
        }
        // A texture several animations write is uploaded once, after all of them.
        foreach(var surface in _textureStripSurfaces.Values)if(surface.Dirty)PresentTextureStripSurface(surface);
        if (advanceActors)
        {
            foreach (var entry in ActorTransformTracks)
            {
                string id = entry.Key; var playback = entry.Value; var track = TransformTracks[playback.Track];
                double elapsed = playback.Elapsed + playback.Rate * track.Hz / PresentationHz; int last = track.Positions.Length - 1;
                bool complete = track.LoopFrom < 0 && elapsed >= last;
                if (elapsed >= last) elapsed = track.LoopFrom >= 0 && last > track.LoopFrom ? track.LoopFrom + (elapsed - track.LoopFrom) % (last - track.LoopFrom) : last;
                int first = (int)Math.Floor(elapsed), next = Math.Min(first + 1, last); float fraction = (float)(elapsed - first);
                var actor = Actors[id]; actor.Position = track.Positions[first].Lerp(track.Positions[next], fraction);
                actor.Quaternion = (playback.HeadingActor == "" ? Quaternion.Identity : new Quaternion(Vector3.Up, ActorHeadings.GetValueOrDefault(playback.HeadingActor))) * track.Rotations[first].Slerp(track.Rotations[next], fraction);
                actor.Scale = Vector3.One * Mathf.Lerp(track.Scales[first], track.Scales[next], fraction);
                playback.Elapsed = elapsed;
                if (complete) { ActorTransformTracks.Remove(id); if (track.Hide) actor.Visible = false; }
            }
            foreach (var entry in ActorHeadingJobs)
            {
                string id = entry.Key; var turn = entry.Value;
                if (turn.Tracking)
                {
                    string target = turn.Target; var point = target != "" ? Actors[target].Position : turn.Position; var offset = point - Actors[id].Position; float heading = Mathf.Atan2(offset.X, offset.Z) + turn.HeadingOffset;
                    double speed = turn.Rate + turn.DistanceRate * (offset.Length() + turn.Bias + turn.Elapsed * turn.Growth) / Math.Max(.00001, turn.InitialDistance + turn.Bias);
                    ActorHeadings[id] = Mathf.RotateToward(ActorHeadings.GetValueOrDefault(id), heading, (float)(Math.Max(0, speed) / PresentationHz));
                    turn.Elapsed = turn.Elapsed + 1 / PresentationHz; turn.Settled = Math.Abs(Mathf.Wrap(heading - ActorHeadings[id], -Mathf.Pi, Mathf.Pi)) < .00001f; UpdateCharacterDirection(id, false); continue;
                }
                float ratio = Math.Min(1, (float)(ActorPresentationTick - turn.Tick) / turn.Ticks); ActorHeadings[id] = Mathf.Wrap(Mathf.Lerp(turn.Start, turn.End, ratio), -Mathf.Pi, Mathf.Pi);
                UpdateCharacterDirection(id, false); if (ratio >= 1) ActorHeadingJobs.Remove(id);
            }
            foreach (var entry in ActorMotion)
            {
                AdvanceActorMotion(entry.Key, 1);
                var motion = entry.Value;
                motion.AngularVelocity += motion.AngularAcceleration / (float)PresentationHz;
                Actors[entry.Key].Rotation += motion.AngularVelocity / (float)PresentationHz;
            }
            foreach (var drawing in SpriteStates.Values) drawing.AdvanceStrip(PresentationHz);
            foreach (var entry in RigRootMotion)
            {
                string id = entry.Key; var track = entry.Value; float remaining = Math.Max(0, ActorTimeScales.GetValueOrDefault(id, 1)); var deltas = track.Deltas;
                while (remaining > .000001f)
                {
                    float phase = track.Phase, period = track.Period; int index = (int)Math.Floor(phase / period);
                    if (index >= deltas.Length) { if (track.Loop) { phase = 0; index = 0; } else { RigRootMotion.Remove(id); break; } }
                    float portion = Math.Min(remaining, (index + 1) * period - phase); var delta = deltas[index] * (portion / period);
                    Actors[id].Position += delta.Rotated(Vector3.Up, Rigs[id].Rotation.Y + track.HeadingOffset); track.Phase = phase + portion; remaining -= portion;
                }
            }
            if (CpuTimings != null) { ulong now = Time.GetTicksUsec(); long nowAllocated = GC.GetAllocatedBytesForCurrentThread(); CpuTimings.MotionBytes = CpuTimings.MotionBytes + nowAllocated - phaseAllocated; phaseAllocated = nowAllocated; CpuTimings.MotionUsec = CpuTimings.MotionUsec + (long)(now - cpuStarted); cpuStarted = now; }
            foreach (var view in _modelViews)
                if (view.View is ModelInstance modeled) modeled.AdvanceMotion(ActorPresentationTick);
            AdvanceModelFragments();
            foreach(var turn in ActorTurnRates)if(SpriteStates.TryGetValue(turn.Key,out var drawing))
            {
                float heading=ActorPhysics.TryGetValue(turn.Key,out var physics) && physics.FixedFacing is { } locked?locked:ActorHeadings.GetValueOrDefault(turn.Key);
                float presented=Mathf.RotateToward(drawing.PresentedHeading,heading,turn.Value);
                if(presented==drawing.PresentedHeading)continue;
                drawing.PresentedHeading=presented;string clip=AnimationStates.TryGetValue(turn.Key,out var timeline)?timeline.Clip:drawing.Clip;
                UpdateCharacterDirection(turn.Key,clip.StartsWith("walk.",StringComparison.Ordinal)||clip.StartsWith("run.",StringComparison.Ordinal),locomotion:clip.StartsWith("run.",StringComparison.Ordinal)?"run":null);
            }
            foreach (var entry in Rigs)
            {
                string id = entry.Key;
                if(entry.Value.FollowTerrain && (uint)ActorWalkmeshes.GetValueOrDefault(id)<WalkmeshLayers.Length)
                {
                    var actor=Actors[id];var surface=SurfacePosition(actor.Position,-1,WalkmeshLayers[ActorWalkmeshes.GetValueOrDefault(id)]);
                    if(surface.Ok) { var position=actor.Position;position.Y=surface.Position.Y;actor.Position=position; }
                }
                if (!entry.Value.AnimationOwnsHeading && ActorTurnRates.TryGetValue(id, out float rate)) { var rotation = Rigs[id].Rotation; rotation.Y = Mathf.RotateToward(rotation.Y, ActorHeadings.GetValueOrDefault(id), rate); Rigs[id].Rotation = rotation; }
                float scale = ActorTimeScales.GetValueOrDefault(id, 1); var playback = entry.Value.Sequence;
                float blend = playback.BlendRemaining; playback.BlendRemaining = Math.Max(0,blend-scale);
                if (blend > 0 && blend <= scale) FinishRigWaits(id,RigWaitMode.Blend,RigAnimationEnd.Finished);
                if (RigPoseTransitions.TryGetValue(id, out var pose))
                {
                    pose.Elapsed = Math.Min(pose.Limit, pose.Elapsed + scale); float ratio = Math.Min(1,pose.Elapsed / pose.Duration);
                    for (int index = 0; index < pose.Nodes.Length; index++)
                    {
                        if (ratio >= 1) { pose.Nodes[index].Transform = pose.Target[index]; continue; }
                        var start = pose.Angles[index]; var target = pose.Destination[index];
                        var angles = new Vector3(Mathf.LerpAngle(start.X, target.X, ratio), Mathf.LerpAngle(start.Y, target.Y, ratio), Mathf.LerpAngle(start.Z, target.Z, ratio));
                        var basis = Basis.FromEuler(angles, pose.Order); var localScale = pose.Start[index].Basis.Scale.Lerp(pose.Target[index].Basis.Scale, ratio); basis.X *= localScale.X; basis.Y *= localScale.Y; basis.Z *= localScale.Z;
                        pose.Nodes[index].Transform = new Transform3D(basis, pose.Start[index].Origin.Lerp(pose.Target[index].Origin, ratio));
                    }
                    if (pose.Elapsed>=pose.Limit)
                    {
                        RigPoseTransitions.Remove(id);
                        if(pose.ResumeClip)entry.Value.Player.Play();else{entry.Value.Player.Stop(true);AdvanceRigSequence(id);}
                    }
                }
                else
                {
                    entry.Value.Player.Advance(scale / PresentationHz);
                    if (RigSequences.ContainsKey(id) && !entry.Value.Player.IsPlaying()) AdvanceRigSequence(id);
                }
                var nodeTracks = entry.Value.NodeTracks;
                for (int index = 0; index < nodeTracks.Count; index++)
                {
                    var track = nodeTracks[index]; track.Phase += scale;
                    while (track.Phase >= track.Period) { track.Phase -= track.Period; track.Current = track.Next; track.Next = track.Advance(track.Current); }
                    track.Apply();
                }
                if(entry.Value.HeadingNode is { } headingNode)
                {
                    if(entry.Value.AnimationOwnsHeading)ActorHeadings[id]=entry.Value.Rotation.Y+headingNode.Rotation.Y-entry.Value.HeadingOffset;
                    else {var rotation=headingNode.Rotation;rotation.Y=entry.Value.HeadingOffset;headingNode.Rotation=rotation;}
                }
            }
            foreach (var entry in Rigs)
                foreach (var ribbon in entry.Value.Ribbons) ribbon?.Advance(ActorPresentationTick);
            foreach(var entry in _distanceLightColors)
            {
                var track=entry.Value;if(!track.Enabled || !IsInstanceValid(track.Target))continue;
                var position=track.Target!.Position;var origin=track.Origin;
                if(track.Quantum>0)for(int axis=0;axis<3;axis++) {position[axis]=Mathf.Floor(position[axis]/track.Quantum)*track.Quantum;origin[axis]=Mathf.Floor(origin[axis]/track.Quantum)*track.Quantum;}
                var color=track.Start.Lerp(track.End,Math.Clamp(position.DistanceTo(origin)/track.Range,0,1));
                DirectionalLights[entry.Key].LightColor=track.LinearColor?color.LinearToSrgb():color;
            }
            AdvanceActorConditions();
            PlaceActorShadows();
            NotifyRigCompletions();
            foreach (var attachment in _orderedAttachments)
            {
                if (!IsInstanceValid(attachment.Anchor)) continue;
                var point = Geometry.ToLocal(attachment.Anchor.ToGlobal(attachment.Offset)); var position = Actors[attachment.Actor].Position;
                if(attachment.PositionActor!="")point+=Actors[attachment.PositionActor].Position-Geometry.ToLocal(attachment.Anchor.GlobalPosition);
                if(attachment.TargetDrawingAnchor>=0 && TryGetDrawingAnchor(attachment.Target,attachment.TargetDrawingAnchor,out var targetOffset))point+=targetOffset;
                if(attachment.SubjectDrawingAnchor>=0 && TryGetDrawingAnchor(attachment.Actor,attachment.SubjectDrawingAnchor,out var subjectOffset))point-=subjectOffset;
                for (int axis = 0; axis < 3; axis++) if ((attachment.Axes & (PositionAxes)(1 << axis)) != 0) position[axis] = point[axis];
                Actors[attachment.Actor].Position = position;
            }
        }
        if (ScreenWarp != null && ScreenWarp.Visible)
        {
            if (WarpJob.Active)
            {
                float ratio = Math.Min(1, (float)(PresentationTick - WarpJob.Tick) / WarpJob.Ticks);
                WarpAmplitude = WarpJob.AmplitudeStart.Lerp(WarpJob.AmplitudeEnd, ratio); WarpFrequency = WarpJob.FrequencyStart.Lerp(WarpJob.FrequencyEnd, ratio); WarpSpeed = WarpJob.SpeedStart.Lerp(WarpJob.SpeedEnd, ratio);
                if (ratio >= 1 && (!WarpJob.Stop || PresentationTick - WarpJob.Tick > WarpJob.Ticks)) { if (WarpJob.Stop) ScreenWarp.Visible = false; WarpJob = default; }
            }
            WarpPhase = new(Mathf.PosMod(WarpPhase.X+WarpSpeed.X,Mathf.Tau),Mathf.PosMod(WarpPhase.Y+WarpSpeed.Y,Mathf.Tau)); var material = (ShaderMaterial)ScreenWarp.Material; material.SetShaderParameter(WarpAmplitudeParameter, WarpAmplitude); material.SetShaderParameter(WarpFrequencyParameter, WarpFrequency); material.SetShaderParameter(WarpPhaseParameter, WarpPhase); material.SetShaderParameter(WarpSizeParameter, GetViewport().GetVisibleRect().Size);
        }
        if (ScreenWarp == null || !ScreenWarp.Visible) FinishScreenDistortionWaits();
        if (CpuTimings != null) { ulong now = Time.GetTicksUsec(); long nowAllocated = GC.GetAllocatedBytesForCurrentThread(); CpuTimings.RigsBytes = CpuTimings.RigsBytes + nowAllocated - phaseAllocated; phaseAllocated = nowAllocated; CpuTimings.RigsUsec = CpuTimings.RigsUsec + (long)(now - cpuStarted); cpuStarted = now; }
        if (advanceActors)
        {
            for (int effectIndex = 0; effectIndex < (_particlesSuspended ? 0 : ParticleEffects.Count); effectIndex++)
            {
                var effect = ParticleEffects[effectIndex];
                if (effect.Age < 0) { ParticleEffects.RemoveAt(effectIndex--); continue; }
                effect.Age++; if (effect.Age <= effect.Delay) continue; bool active = false; int spawnWait=0;
                for (int slot = 0; slot < effect.Count; slot++)
                {
                    var particle = effect.Particles[slot]; var sprite = particle.Sprite!;
                    if (!particle.Live)
                    {
                        if (effect.EmissionTicks == 0) continue;
                        if (!Actors.TryGetValue(effect.Attachment, out var emitter)) continue;
                        Transform3D emissionFrame;
                        if (effect.Space==ParticleSpace.Anchor)
                        {
                            if (!Rigs.TryGetValue(effect.Attachment,out var rig) || !rig.Anchors.TryGetValue(effect.Anchor,out var anchor)) continue;
                            emissionFrame=anchor.GlobalTransform;
                        }
                        else if (effect.Space==ParticleSpace.Model)
                        {
                            if (!TryGetActorModelTransform(effect.Attachment,out emissionFrame)) continue;
                        }
                        else emissionFrame=new(Geometry.GlobalBasis*new Basis(Vector3.Up, ActorHeadings.GetValueOrDefault(effect.Attachment)+effect.HeadingOffset), emitter.GlobalPosition);
                        if (effect.StartOrigin) emissionFrame.Origin=emissionFrame*effect.Start;
                        particle.Live = true; particle.ResetPose = true;
                        bool prewarm=effect.Prewarm && effect.Age==1;
                        int age=prewarm?effect.EndDelay*slot/effect.Count:0; particle.Age=age;
                        // The source accumulates delay only for particles born on this
                        // tick. It includes the first particle and restarts each tick.
                        particle.WaitTicks=prewarm?0:effect.StartDelay+spawnWait; spawnWait+=effect.StartDelay;
                        float spin = effect.RandomRotation ? NextParticleRandom() * Mathf.Tau : effect.Rotation, startRange = effect.StartRange, endRange = effect.EndRange;
                        if (effect.RangeMode != "circle") startRange *= NextParticleRandom();
                        float angle = NextParticleRandom() * Mathf.Tau; endRange *= NextParticleRandom();
                        var start = effect.Start + new Vector3(Mathf.Sin(angle), 0, effect.RangeMode == "line" ? 0 : Mathf.Cos(angle)) * startRange;
                        var view=CameraTarget-CameraEye;
                        int viewIndex=Mathf.PosMod(Mathf.FloorToInt((ActorHeadings.GetValueOrDefault(effect.Attachment)-Mathf.Atan2(view.X,view.Z))*4/Mathf.Pi+.000001f),8);
                        var viewOffset=effect.ViewOffsets[viewIndex];start+=new Vector3(viewOffset.X,0,viewOffset.Y);
                        var end = effect.End + new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * endRange;
                        float drawingScale=effect.Space==ParticleSpace.Sprite?emitter.Scale.X:1;particle.DrawingScale=drawingScale;
                        var velocity = (emissionFrame.Basis*(end - start)).Normalized() * effect.Speed*drawingScale; particle.Velocity = velocity;
                        var position=emissionFrame*start;
                        if(effect.Space==ParticleSpace.Sprite)
                        {
                            var planar=start;planar.Y=0;
                            position=emissionFrame.Origin+((emissionFrame.Basis*planar)+Camera.GlobalBasis.Y*start.Y)*drawingScale;
                        }
                        sprite.Position = position + velocity * Math.Max(0, age); var rotation = sprite.Rotation; rotation.Z = spin; sprite.Rotation = rotation;
                    }
                    active = true;
                    if (particle.WaitTicks>0) { particle.WaitTicks--; sprite.Visible=false; continue; }
                    int currentAge=++particle.Age; sprite.Visible=currentAge<effect.EndDelay;
                    particle.Velocity += effect.Gravity*particle.DrawingScale; sprite.Position += particle.Velocity;
                    sprite.Scale = new(Math.Max(.0001f, effect.Size.X + currentAge * effect.SizeDelta.X)*particle.DrawingScale*particle.DrawingScale, Math.Max(.0001f, effect.Size.Y + currentAge * effect.SizeDelta.Y)*particle.DrawingScale*particle.DrawingScale, 1);
                    var currentRotation = sprite.Rotation; currentRotation.Z += effect.RotationSpeed; sprite.Rotation = currentRotation;
                    float opacity = effect.Alpha;
                    if (effect.FadeIn > 0) opacity *= Math.Clamp(currentAge / effect.FadeIn, 0, 1); if (effect.FadeOut > 0) opacity *= Math.Clamp((effect.EndDelay - currentAge) / effect.FadeOut, 0, 1);
                    sprite.Modulate = new(Math.Clamp(effect.Color.X + currentAge * effect.ColorDelta.X, 0, 2), Math.Clamp(effect.Color.Y + currentAge * effect.ColorDelta.Y, 0, 2), Math.Clamp(effect.Color.Z + currentAge * effect.ColorDelta.Z, 0, 2), opacity);
                    if (currentAge >= effect.EndDelay) { particle.Age = -1; particle.Live = false; sprite.Visible = false; }
                }
                if (effect.EmissionTicks > 0 && effect.EmissionTicks != 32767) effect.EmissionTicks--;
                if (!active && effect.EmissionTicks == 0) { RetireParticleEffect(effect); ParticleEffects.RemoveAt(effectIndex--); }
            }
            if (CpuTimings != null) { ulong now = Time.GetTicksUsec(); long nowAllocated = GC.GetAllocatedBytesForCurrentThread(); CpuTimings.ParticlesBytes = CpuTimings.ParticlesBytes + nowAllocated - phaseAllocated; phaseAllocated = nowAllocated; CpuTimings.ParticlesUsec = CpuTimings.ParticlesUsec + (long)(now - cpuStarted); cpuStarted = now; }
            foreach (var entry in CharacterSprites)
            {
                var result = AdvanceCharacterAnimation(entry.Key, 1 / PresentationHz);
                if (result != Error.Ok) PresentationFailed?.Invoke("Character timeline " + entry.Key + ": " + result);
            }
            NotifyAnimationCompletions();
            if (CpuTimings != null) { ulong now = Time.GetTicksUsec(); long nowAllocated = GC.GetAllocatedBytesForCurrentThread(); CpuTimings.CharactersBytes = CpuTimings.CharactersBytes + nowAllocated - phaseAllocated; phaseAllocated = nowAllocated; CpuTimings.CharactersUsec = CpuTimings.CharactersUsec + (long)(now - cpuStarted); cpuStarted = now; }
        }
        int activeCameraChannels = 0;
        for (int i = 0; i < CameraTracks.Length; i++) if (CameraTracks[i].Active) activeCameraChannels |= 1 << i;
        for (int i = 0; i < CameraTracks.Length; i++)
        {
            if ((activeCameraChannels & (1 << i)) == 0) continue;
            ref var job = ref CameraTracks[i]; bool completed;
            switch ((CameraPart)i)
            {
                case CameraPart.Eye: case CameraPart.Target:
                {
                    bool eye = i == (int)CameraPart.Eye; bool responds = eye ? EyeResponse.Enabled : TargetResponse.Enabled;
                    ref var point = ref eye ? ref (responds ? ref _cameraEyeGoal : ref CameraEye) : ref (responds ? ref _cameraTargetGoal : ref CameraTarget);
                    var before = point;
                    if (job.FollowsStaged) job.Retarget(CameraPoints[i].End);
                    if (job.Kind == CameraTrackKind.Motion) completed = job.Advance(ref point, PresentationTick, PresentationHz);
                    else completed = job.Advance(ref point, PresentationTick, eye ? CameraTarget : CameraEye, job.Path.Anchor is { } anchor && IsInstanceValid(anchor) && anchor.IsInsideTree() ? ToLocal(anchor.GlobalPosition) + job.Path.Offset
                        : !string.IsNullOrEmpty(job.Path.Actor) && Actors.TryGetValue(job.Path.Actor, out var followed) ? followed.Position + job.Path.Offset : point);
                    // A point with momentum eases from the drift its last move left onto its new path.
                    ref var momentum = ref CameraMomentum[i];
                    if (momentum.On && momentum.Carrying)
                    {
                        momentum.From += momentum.Step;
                        point = momentum.From + (point - momentum.From) * new CameraEase(CameraEaseShape.Out).Apply(job.Progress(PresentationTick));
                    }
                    if (completed && momentum.On) momentum = (true, true, point, point - before);
                    _cameraPoseDirty = true;
                    break;
                }
                case CameraPart.Roll: completed = job.Advance(ref CameraRoll, PresentationTick); CameraViewRotation = new Quaternion(Vector3.Back, CameraRoll); _cameraPoseDirty = true; break;
                case CameraPart.Orbit: completed = job.Advance(ref OrbitHeading, PresentationTick); break;
                case CameraPart.Pitch: completed = job.Advance(ref OrbitPitch, PresentationTick); break;
                case CameraPart.Focal: float focal = Camera.Fov; completed = job.Advance(ref focal, PresentationTick); Camera.Fov = focal; break;
                case CameraPart.Projection: float projection=1/Mathf.Tan(Mathf.DegToRad(Camera.Fov)/2);completed=job.Advance(ref projection,PresentationTick);Camera.Fov=Mathf.RadToDeg(2*Mathf.Atan(1/projection));break;
                default: completed = job.Advance(ref CameraScale, PresentationTick); break;
            }
            if (i >= (int)CameraPart.Scale && i <= (int)CameraPart.Pitch) CameraOffset = new Vector3(Mathf.Sin(OrbitHeading) * Mathf.Cos(OrbitPitch), Mathf.Sin(OrbitPitch), Mathf.Cos(OrbitHeading) * Mathf.Cos(OrbitPitch)) * CameraDistance * CameraScale;
            if (completed && job.Receipt is { } cameraReceipt)
            {
                var callback = job.Completed; job.Receipt = null; job.Completed = null;
                _cameraTrackWaits.Remove(cameraReceipt); callback?.Invoke(cameraReceipt, false);
            }
        }
        if (EyeResponse.Enabled || EventControlledInput)
        {
            if (!CameraScriptMode && PlayerId != "") UpdateFollowCamera(1);
            if (CameraScriptMode && !CameraFrame.Active && CameraFit == null)
            {
                EyeResponse.Advance(ref CameraEye, _cameraEyeGoal); TargetResponse.Advance(ref CameraTarget, _cameraTargetGoal);
            }
        }
        if (CameraFrame.Active)
        {
            for (int channel = 0; channel < CameraFrame.Tracks.Length; channel++)
                CameraFrame.Tracks[channel].Advance(ref CameraFrame.Channel((CameraChannel)channel), PresentationTick, CameraFrame.HoldChannelsOnce);
            CameraFrame.HoldChannelsOnce=false;
            for (int component = 0; component < CameraFrame.Bindings.Length; component++)
            {
                ref var binding = ref CameraFrame.Bindings[component]; if (!binding.Active) continue;
                var point = !string.IsNullOrEmpty(binding.Actor) ? Actors[binding.Actor].Position : binding.Position;
                if (!string.IsNullOrEmpty(binding.Other)) point = (point + Actors[binding.Other].Position) * .5f; point.Y += binding.Height;
                if ((CameraPart)component == CameraPart.Target)
                {
                    float heading = CameraFrame.TargetHeading, distance = CameraFrame.TargetDistance;
                    point += new Vector3(-Mathf.Sin(heading) * distance, CameraFrame.TargetHeight, -Mathf.Cos(heading) * distance);
                }
                else
                {
                    float heading = CameraFrame.Heading, pitch = CameraFrame.Pitch, distance = CameraFrame.Distance;
                    point += new Vector3(-Mathf.Sin(heading) * Mathf.Cos(pitch) * distance, Mathf.Sin(pitch) * distance + CameraFrame.EyeHeight, -Mathf.Cos(heading) * Mathf.Cos(pitch) * distance);
                }
                if (binding.Curve == CameraCurve.Approach)
                {
                    if ((PresentationTick - binding.Tick - 1) % binding.Period == 0)
                    {
                        var delta = (point - binding.Current) / Math.Max(1, binding.Duration / binding.Period); for (int axis = 0; axis < 3; axis++) delta[axis] = (int)(delta[axis] * 64) / 64f;
                        binding.Settled = delta.IsZeroApprox(); binding.Step = delta / binding.Period;
                        if (binding.Settled) binding.Current = point;
                    }
                    if (!binding.Settled) binding.Current += binding.Step;
                    if (binding.Duration / binding.Period <= 1 && (PresentationTick - binding.Tick) % binding.Period == 0) binding.Settled = true;
                }
                else { float progress = Math.Min(1, (float)(PresentationTick - binding.Tick) / binding.Duration); binding.Current = binding.Start.Lerp(point, progress); binding.Settled = progress >= 1; }
                if ((CameraPart)component == CameraPart.Eye) CameraEye = binding.Current; else CameraTarget = binding.Current;
            }
        }
        if (CameraFit != null)
        {
            var selected = CameraFit.Actors; var low = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity); var high = -low; int count = 0;
            bool visibleOnly = CameraFit.VisibleOnly;
            for (int index=0;index<selected.Length;index++)
            {
                if (!CameraFit.Includes(index)) continue;string value=selected[index];
                if (!Actors.TryGetValue(value, out var node) || !IsInstanceValid(node) || visibleOnly && !node.Visible) continue;
                var point = ToLocal(node.GlobalPosition); low = low.Min(point); high = high.Max(point); count++;
            }
            if (count > 0)
            {
                var center = (low + high) * .5f; float elevation = CameraFit.Elevation, azimuth = CameraFit.Azimuth;
                var direction = new Vector3(Mathf.Sin(azimuth) * Mathf.Cos(elevation), Mathf.Sin(elevation), -Mathf.Cos(azimuth) * Mathf.Cos(elevation));
                float reference = CameraFit.ReferenceDistance, screenQuantum = CameraFit.ProjectionQuantum, front = 0;
                for (int index=0;index<selected.Length;index++) if (CameraFit.Includes(index) && Actors.TryGetValue(selected[index], out var node) && IsInstanceValid(node) && (!visibleOnly || node.Visible)) front = Math.Max(front, (ToLocal(node.GlobalPosition) - center).Dot(direction));
                reference = Math.Max(reference, front + Math.Max(Camera.Near * 2, .0001f));
                var view = new Transform3D(Basis.LookingAt(-direction, Vector3.Up), center + direction * reference).AffineInverse();
                var referenceSize = CameraFit.ReferenceSize;
                bool keepWidth = Camera.KeepAspect == Camera3D.KeepAspectEnum.Width;
                // Godot's frustum size stays vertical regardless of KeepAspect.
                var projection = Camera.Projection == Camera3D.ProjectionType.Frustum
                    ? Projection.CreateFrustumAspect(Camera.Size, referenceSize.Aspect(), Camera.FrustumOffset, Camera.Near, Camera.Far, false)
                    : Projection.CreatePerspective(Camera.Fov, referenceSize.Aspect(), Camera.Near, Camera.Far, keepWidth);
                var axisClip = projection * new Vector4(0, 0, -reference, 1); var axis = new Vector2(axisClip.X / axisClip.W, axisClip.Y / axisClip.W);
                float distance = Math.Max(CameraFit.MinimumDistance, front + Camera.Near * 2);
                for (int index=0;index<selected.Length;index++)
                {
                    if (!CameraFit.Includes(index)) continue;string value=selected[index];
                    if (!Actors.TryGetValue(value, out var node) || !IsInstanceValid(node) || visibleOnly && !node.Visible) continue;
                    var origin = ToLocal(node.GlobalPosition);float height=GetRigDrawingHeight(value);
                    for(int sample=0;sample<(height>0?2:1);sample++)
                    {
                        var point = view * (origin+Vector3.Up*(sample*height)); var clip = projection * new Vector4(point.X, point.Y, point.Z, 1);
                        if (clip.W <= .000001f) continue;
                        var projected = (new Vector2(clip.X / clip.W, clip.Y / clip.W) - axis) * referenceSize * .5f;
                        if (screenQuantum > 0) projected = new(Mathf.Floor(projected.X / screenQuantum) * screenQuantum, Mathf.Floor(projected.Y / screenQuantum) * screenQuantum);
                        distance = Math.Max(distance, reference + point.Z + projected.Length() * -point.Z / CameraFit.Radius);
                    }
                }
                CameraFitEyeGoal = center + direction * distance; CameraFitTargetGoal = center;
            }
            if (count > 0 || CameraFit.AllowEmpty)
            {
                float response = CameraFit.Response, quantum = CameraFit.Quantum;
                var eyeStep = (CameraFitEyeGoal - CameraEye) * response; var targetStep = (CameraFitTargetGoal - CameraTarget) * response;
                if (quantum > 0)
                {
                    eyeStep = new(Mathf.Floor(eyeStep.X / quantum) * quantum, Mathf.Floor(eyeStep.Y / quantum) * quantum, Mathf.Floor(eyeStep.Z / quantum) * quantum);
                    targetStep = new(Mathf.Floor(targetStep.X / quantum) * quantum, Mathf.Floor(targetStep.Y / quantum) * quantum, Mathf.Floor(targetStep.Z / quantum) * quantum);
                }
                bool snap = CameraFit.Snap; CameraEye = snap || eyeStep == Vector3.Zero ? CameraFitEyeGoal : CameraEye + eyeStep; CameraTarget = snap || targetStep == Vector3.Zero ? CameraFitTargetGoal : CameraTarget + targetStep;
                if (snap) { CameraFit.Snap = false; CameraCutPending = true; }
            }
        }
        if (CameraFrame.Active || CameraFit != null) { _cameraEyeGoal = CameraEye; _cameraTargetGoal = CameraTarget; }
        CameraShakeTrack.Advance(ref CameraShakeAmplitude, PresentationTick, PresentationHz);
        if (CameraShakePattern == Wol.Engine.World.CameraShakePattern.Alternate) { CameraShakePhase++; CameraShakeOffset = CameraShakeAmplitude * (CameraShakePhase / CameraShakePeriod % 2 == 0 ? 1 : -1); }
        else CameraShakeOffset = CameraShakeAmplitude * new Vector3(ParticleRandom.RandfRange(-1, 1), ParticleRandom.RandfRange(-1, 1), ParticleRandom.RandfRange(-1, 1));
        if (CameraShakeSpace == Wol.Engine.World.CameraShakeSpace.View) CameraShakeOffset = Camera.GlobalBasis * CameraShakeOffset;
        if (CameraNudge != Vector3.Zero) CameraShakeOffset += Camera.GlobalBasis * new Vector3(CameraNudge.X, CameraNudge.Y, -CameraNudge.Z);
        CameraShakeTargetOffset = CameraShakeOffset;
        if (CameraWave.Tick < CameraWave.Ticks)
        {
            float t = CameraWave.Tick / (float)CameraWave.Ticks;
            float envelope = CameraWave.Envelope switch { CameraShakeEnvelope.Fall => Mathf.Cos(t * Mathf.Pi / 2), CameraShakeEnvelope.Swell => Mathf.Sin(t * Mathf.Pi), CameraShakeEnvelope.Rise => Mathf.Sin(t * Mathf.Pi / 2), _ => 1 };
            float wave = Mathf.Sin(CameraWave.Cycles * Mathf.Tau * t) * CameraWave.Amplitude * envelope;
            CameraShakeOffset += CameraWave.Eye * wave; CameraShakeTargetOffset += CameraWave.Target * wave;
            CameraWave.Tick++; _cameraPoseDirty = true;
        }
        foreach (var layer in BackgroundLayers)
        {
            if (layer.Mode == BackgroundMode.Plane)
            {
                if (layer.PitchTilt is { } curve)
                {
                    var direction = CameraTarget - CameraEye; float pitch = Mathf.Atan2(direction.Y, new Vector2(direction.X, direction.Z).Length()); layer.Material.SetShaderParameter(BackgroundTilt, curve.Sample(pitch));
                }
                layer.Material.SetShaderParameter(BackgroundPhase, new Vector2((float)(PresentationTick / PresentationHz * layer.UvVelocity.X % 1), (float)(PresentationTick / PresentationHz * layer.UvVelocity.Y % 1))); continue;
            }
            if (layer.AngularPixels is { } turnPixels)
            {
                var view = -Camera.GlobalBasis.Z; float level = new Vector2(view.X, view.Z).Length();
                if (level < 1e-6f || layer.AngularHidden) { layer.Material.SetShaderParameter(BackgroundHorizon, -100000f); continue; }
                float pitchTurns = Mathf.Atan2(view.Y, level) / Mathf.Tau, headingTurns = Mathf.PosMod(layer.AngularSense * (Mathf.Atan2(view.X, view.Z) / Mathf.Tau - layer.AngularOrigin), 1);
                layer.Material.SetShaderParameter(BackgroundHorizon, pitchTurns * turnPixels.Y - layer.AngularOffset.Y + layer.PixelHeight);
                layer.Material.SetShaderParameter(BackgroundHorizontalOffset, layer.AngularOffset.X + headingTurns * turnPixels.X);
                continue;
            }
            var forward = new Vector3(CameraTarget.X - CameraEye.X, 0, CameraTarget.Z - CameraEye.Z).Normalized(); var anchor = CameraTarget + forward * layer.Distance; anchor.Y = layer.Height;
            if (Math.Abs(Camera.ToLocal(anchor).Z)<.000001f) continue;
            var projected = Camera.UnprojectPosition(anchor); var viewSize = GetViewport().GetVisibleRect().Size;
            layer.Material.SetShaderParameter(BackgroundHorizon, projected.Y * layer.ReferenceSize.Y / viewSize.Y);
            if(layer.Mode==BackgroundMode.Gradient && layer.LowerAnchorScale is {} lowerScale)
            {
                var lower=CameraTarget+forward*(layer.Distance*lowerScale);lower.Y=layer.Height*lowerScale;
                if(Math.Abs(Camera.ToLocal(lower).Z)>.000001f)layer.Material.SetShaderParameter(BackgroundBandWidth,Math.Clamp((Camera.UnprojectPosition(lower).Y-projected.Y)*layer.ReferenceSize.Y/viewSize.Y,.0001f,240f));
            }
            if (layer.Mode != BackgroundMode.Gradient)
            {
                float scale=1;
                if(layer.DistanceScaleStep>0)
                {
                    float distance=CameraEye.DistanceTo(CameraTarget);
                    if(layer.DistanceScaleQuantum>0)distance=Mathf.Floor(distance/layer.DistanceScaleQuantum)*layer.DistanceScaleQuantum;
                    float level=Math.Clamp(MathF.Truncate((distance-layer.DistanceScaleOffset)/layer.DistanceScaleStep),0,layer.DistanceScaleLevels);
                    scale=layer.DistanceScaleLevels/(layer.DistanceScaleLevels+level);
                    layer.Material.SetShaderParameter(BackgroundPixelSize,new Vector2(layer.Width,layer.PixelHeight)*scale);
                }
                float width=layer.Width*scale;
                layer.Material.SetShaderParameter(BackgroundHorizontalOffset, Mathf.PosMod(Mathf.Atan2(forward.X, forward.Z), Mathf.Tau) / Mathf.Tau * width * layer.Turns - (layer.ReferenceSize.X - width) / 2);
            }
        }
        if (CameraCutPending) Camera.ResetPhysicsInterpolation();
        AdvanceCameraWaits(advanceActors);
        if (CpuTimings != null) { ulong now = Time.GetTicksUsec(); long nowAllocated = GC.GetAllocatedBytesForCurrentThread(); CpuTimings.CameraBytes = CpuTimings.CameraBytes + nowAllocated - phaseAllocated; phaseAllocated = nowAllocated; CpuTimings.CameraUsec = CpuTimings.CameraUsec + (long)(now - cpuStarted); cpuStarted = now; }
        if (advanceActors)
        {
            if (ActorJobs.Count!=0) foreach (var actor in Actors)
            {
                string id=actor.Key;
                if (!ActorJobs.TryGetValue(id,out var job) || job.Tick>=ActorPresentationTick) continue;
                if (job.Approach)
                {
                    var approachPosition = actor.Value.Position; var previous = job.PreviousPosition;
                    if (job.PositionQuantum > 0)
                    {
                        approachPosition = (approachPosition / job.PositionQuantum).Floor() * job.PositionQuantum;
                        previous = (previous / job.PositionQuantum).Floor() * job.PositionQuantum;
                    }
                    var remaining = job.End - approachPosition; remaining.Y = 0;
                    if (remaining.Length() <= job.StopRadius) { FinishActorTravel(job, ActorTravelEnd.Arrived); continue; }
                    job.BlockedTicks = approachPosition == previous ? job.BlockedTicks + 1 : 0;
                    if (job.BlockedTicks >= job.BlockedLimit) { FinishActorTravel(job, ActorTravelEnd.Blocked); continue; }
                    job.PreviousPosition = actor.Value.Position;
                    var direction = job.End - actor.Value.Position; direction.Y = 0;
                    float baseSpeed = id == PlayerId ? MovementSpeed : ActorSpeeds.GetValueOrDefault(id, DefaultActorSpeed) * ActorTimeScales.GetValueOrDefault(id, 1);
                    MoveActor(direction.Normalized(), 1 / PresentationHz, id, speedScale: job.Speed / Math.Max(.01f, baseSpeed));
                    continue;
                }
                if (job.Follow != null)
                {
                    string follow = job.Follow!; var direction = Actors[follow].Position - Actors[id].Position; direction.Y = 0;
                    float radius = (ActorBounds.TryGetValue(id, out var ownBounds) ? (ownBounds.Radius ?? .25f) : .25f) + (ActorBounds.TryGetValue(follow, out var followBounds) ? (followBounds.Radius ?? .25f) : .25f), distance = direction.Length();
                    bool finished = distance <= radius || job.Ticks >= 0 && ActorPresentationTick - job.Tick >= job.Ticks;
                    if (finished) FinishActorTravel(job, ActorTravelEnd.Arrived);
                    else
                    {
                        var followPosition = Actors[id].Position + direction.Normalized() * Math.Min(Math.Max(0, distance - radius), ActorSpeeds.GetValueOrDefault(id, DefaultActorSpeed) / (float)PresentationHz);
                        ActorPhysics.TryGetValue(id, out var physics);
                        if (WalkmeshLayers.Length > 0 && (physics == null || physics.Elevation && physics.Walkmesh))
                        {
                            var surface = SurfacePosition(followPosition, -1, WalkmeshLayers[ActorWalkmeshes.GetValueOrDefault(id)]);
                            if (surface.Ok) followPosition = surface.Position; else followPosition = Actors[id].Position;
                        }
                        Actors[id].Position = followPosition; ActorHeadings[id] = Mathf.Atan2(direction.X, direction.Z); UpdateCharacterDirection(id, true);
                    }
                    continue;
                }
                float ratio = Math.Min(1, (float)(ActorPresentationTick - job.Tick) / job.Ticks); var position = job.Start.Lerp(job.End, ratio);
                if (job.FollowSurface)
                {
                    var layer = WalkmeshLayers[ActorWalkmeshes.GetValueOrDefault(id)];
                    var surface = SurfacePosition(position, job.Triangle, layer);
                    if (surface.Ok) { position = surface.Position; job.Triangle = surface.Triangle; }
                    else position = Actors[id].Position;
                }
                position.Y += job.Arc * 4 * ratio * (1 - ratio); Actors[id].Position = position;
                if (ratio >= 1) FinishActorTravel(job, ActorTravelEnd.Arrived);
            }
            if (_walks.Count != 0 || _activityWaits.Count != 0 || _routes.Count != 0 || _shapes.Count != 0 || _cameraStillWaits.Count != 0 || _fadeWaits.Count != 0 || _pictureWaits.Count != 0) AdvanceCommands();
            if (ActorRotations.Count!=0) foreach (var actor in Actors)
            {
                string id=actor.Key;
                if (!ActorRotations.TryGetValue(id,out var job) || job.Tick>=ActorPresentationTick) continue;
                float ratio = Math.Min(1, (float)(ActorPresentationTick - job.Tick) / job.Ticks); var rotation = Actors[id].Rotation; rotation.Y = Mathf.Lerp(job.Start, job.End, ratio); Actors[id].Rotation = rotation;
                if (ratio >= 1) FinishActorRotation(id, job, ActorRotationEnd.Finished);
            }
        }
        AdvanceScreenFade();
        if (EffectJob.Active)
        {
            ScreenEffect.Color = EffectJob.Advance(EffectJob.ActorClock ? ActorPresentationTick : PresentationTick);
            if(!EffectJob.Active && _releaseColorEffectWhenZero && EffectJob.End.R==0 && EffectJob.End.G==0 && EffectJob.End.B==0){ScreenEffect.Color=new Color(0,0,0,0);HasColorEffect=false;}
        }
        if (InputPrompt != null && InputPrompt.Visible) { var color = InputPrompt.Modulate; color.A = .75f + .25f * Mathf.Sin(PresentationTick * Mathf.Tau / 90); InputPrompt.Modulate = color; }
        if (CpuTimings != null) { ulong now = Time.GetTicksUsec(); long nowAllocated = GC.GetAllocatedBytesForCurrentThread(); CpuTimings.JobsBytes = CpuTimings.JobsBytes + nowAllocated - phaseAllocated; phaseAllocated = nowAllocated; CpuTimings.JobsUsec = CpuTimings.JobsUsec + (long)(now - cpuStarted); cpuStarted = now; }
        _advancingDialogues=true;
        try
        {
            foreach (var entry in Dialogues)
            {
                string actorId=entry.Key; var dialogue=entry.Value;
                if (dialogue.Pause > 0) { dialogue.Pause--; continue; }
                var label = dialogue.Label; var page = dialogue.Current;
                if (dialogue.AwaitingConfirm) continue;
                if (!dialogue.ConfirmSettling && dialogue.HasRevealWork) dialogue.AdvanceReveal();
                else if (!dialogue.ConfirmSettling && page.ConfirmWindow is { } timing)
                {
                    if (dialogue.ConfirmRemaining < 0) dialogue.ConfirmRemaining = timing.Ticks;
                    else if (--dialogue.ConfirmRemaining == 0) { dialogue.ChoiceOverride = timing.TimeoutChoice; CloseDialogue(actorId); }
                }
                else if (dialogue.AutoClose > 0 && dialogue.Page == dialogue.Pages.Length - 1)
                {
                    if (--dialogue.AutoClose == 0) CloseDialogue(actorId);
                }
            }
            foreach (var dialogue in Dialogues.Values) dialogue.UpdateChoice();
        }
        finally { _advancingDialogues=false; }
        NotifyDialogueCompletions();
        foreach(var drawing in SpriteStates.Values)drawing.AdvanceMotionLine();
        AdvanceSpriteRibbons(advanceActors);
        _cameraPoseDirty=true;
        CommitPresentationFrame();
        if (CpuTimings != null) { CpuTimings.DialogueBytes = CpuTimings.DialogueBytes + GC.GetAllocatedBytesForCurrentThread() - phaseAllocated; CpuTimings.DialogueUsec = CpuTimings.DialogueUsec + (long)(Time.GetTicksUsec() - cpuStarted); CpuTimings.AllocatedBytes = CpuTimings.AllocatedBytes + GC.GetAllocatedBytesForCurrentThread() - cpuAllocated; CpuTimings.Ticks = CpuTimings.Ticks + 1; }
    }
}
