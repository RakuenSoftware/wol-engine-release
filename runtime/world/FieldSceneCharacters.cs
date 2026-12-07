using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public partial class FieldScene
{
    /// <summary>Exchange two prepared character banks while retaining actor addresses and positions.</summary>
    public Error ExchangeCharacterBanks(string first,string second)
    {
        if(!_assignedCharacterAssets.TryGetValue(first,out var a) || !_assignedCharacterAssets.TryGetValue(second,out var b))return Error.DoesNotExist;
        var result=SetCharacter(first,b);return result==Error.Ok?SetCharacter(second,a):result;
    }

    /// <summary>Select a character drawing independently of another presentation on the same actor.</summary>
    public Error SetCharacterVisibility(string actor,bool visible)
    {
        if(!CharacterSprites.TryGetValue(actor,out var sprite) || !SpriteStates.TryGetValue(actor,out var state))return Error.DoesNotExist;
        state.Visible=visible;sprite.Visible=SpriteShown(actor,state);_presentationDirty=true;return Error.Ok;
    }

    /// <summary>Whether a character's sprite node draws: its wish (<see cref="SpritePresentationState.Visible"/>), no motion
    /// line in its place, beyond the sprite near clip, and not drawn on screen by its game instead.</summary>
    private bool SpriteShown(string actor,SpritePresentationState state)=>state.Visible && !state.ScreenDrawn && !state.MotionLineActive && (SpriteNearClip<=0 || -Camera.ToLocal(Actors[actor].GlobalPosition).Z>SpriteNearClip);

    /// <summary>The game draws this character's picture itself (for example as screen polygons): its sprite node stays
    /// hidden whatever its visibility wish, while the actor, its shadow, clips, styles and animation state stay as they
    /// are; clearing it shows the node again as the wish says.</summary>
    public Error SetCharacterScreenDrawn(string actor,bool screenDrawn)
    {
        if(!CharacterSprites.TryGetValue(actor,out var sprite) || !SpriteStates.TryGetValue(actor,out var state))return Error.DoesNotExist;
        if(state.ScreenDrawn==screenDrawn)return Error.Ok;
        state.ScreenDrawn=screenDrawn;sprite.Visible=SpriteShown(actor,state);_presentationDirty=true;return Error.Ok;
    }
    private static readonly StringName SpriteDepthBiasParameter = "depth_bias";
    private static readonly StringName SpritePictureParameter = "picture";
    public Error SetCharacter(string id, GDictionary definition, GDictionary images, string prefix = "")
    {
        if (!Actors.ContainsKey(id)) return Error.InvalidData;
        var result = CharacterAsset.Load(definition, images, PresentationHz, out var asset, prefix);
        if (result != Error.Ok) { asset.Dispose(); return result; }
        return SetCharacter(id, asset);
    }

    /// <summary>Retire a bank after every actor has been rebound. Refuses a bank still used by an assigned,
    /// composed or filtered drawing. Input picture ownership stays with its caller.</summary>
    public Error RetireCharacterAsset(CharacterAsset asset)
    {
        if (!CharacterAssets.Contains(asset)) return Error.DoesNotExist;
        foreach (var current in _assignedCharacterAssets.Values) if (current.Contains(asset)) return Error.Busy;
        foreach (var entry in _composedCharacterAssets)
            if (entry.Key.Base.Contains(asset) || entry.Key.Overlay.Contains(asset) || entry.Value.Contains(asset)) return Error.Busy;
        foreach (var entry in _filteredCharacterAssets)
            if (entry.Key.Base.Contains(asset) || entry.Value.Contains(asset)) return Error.Busy;
        CharacterAssets.Remove(asset); SharedCharacterFrames.Remove(asset.Frames); asset.Dispose();
        return Error.Ok;
    }

    public Error SetCharacter(string id, CharacterAsset asset, bool preservePresentation = false)
    {
        if (!Actors.ContainsKey(id)) return Error.InvalidData;
        var materials=PrepareSpriteStyles(id, asset.AnchorDepthBias); if (materials!=Error.Ok) return materials;
        var rigCues = asset.BindRigCues(this,id); if (rigCues != Error.Ok) return rigCues;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        // All installed actors may animate at the first authored hit. Reserve
        // their identity indexes while loading, before pooled effects wake.
        AnimationStates.EnsureCapacity(Actors.Count);ActorForcedAnimations.EnsureCapacity(Actors.Count);
        CharacterAssets.Add(asset); string prefix = asset.Prefix;
        if (prefix.Length != 0 && _assignedCharacterAssets.TryGetValue(id, out var currentBank))
        {
            if (currentBank.Contains(asset)) asset = currentBank;
            else
            {
                var key = (currentBank, asset);
                if (!_composedCharacterAssets.TryGetValue(key, out var prepared))
                { prepared = currentBank.Compose(asset); _composedCharacterAssets.Add(key, prepared); CharacterAssets.Add(prepared); }
                asset = prepared;
            }
        }
        SharedCharacterFrames.Add(asset.Frames); var source = asset.Definition;
        CharacterSprites.TryGetValue(id, out var sprite);
        CharacterDefinition merged;
        if (sprite == null)
        {
            sprite = new AnimatedSprite3D { Name = "Sprite", SpriteFrames = asset.Frames }; Actors[id].AddChild(sprite);
            merged = new() { Frames = source.Frames, Animations = source.Animations, Physics = source.Physics, HoldCompletion = source.HoldCompletion };
            CharacterClips[id] = asset.Clips;
            var presentation = new SpritePresentationState(this, id, sprite) { PresentedHeading=ActorHeadings.GetValueOrDefault(id) }; SpriteStates[id] = presentation;
            sprite.FrameChanged += presentation.FrameChanged; sprite.AnimationChanged += presentation.AnimationChanged;
        }
        else
        {
            merged = CharacterDefinitions[id];
            merged.Frames = source.Frames; merged.Animations = source.Animations;
            merged.Physics = source.Physics; merged.HoldCompletion = source.HoldCompletion; CharacterClips[id] = asset.Clips;
            var presentation = SpriteStates[id]; presentation.SelectingClip = true;
            try { if (sprite.SpriteFrames != asset.Frames) sprite.SpriteFrames = asset.Frames; } finally { presentation.SelectingClip = false; }
        }
        if (prefix == "" && !preservePresentation || !CharacterDefinitions.ContainsKey(id))
        {
            merged.ViewAxis = source.ViewAxis; merged.MirrorPositive = source.MirrorPositive;
            merged.GroundOrigin = source.GroundOrigin; merged.CameraFacing = source.CameraFacing;
            merged.PixelSize = source.PixelSize; merged.AnimationHz = source.AnimationHz; merged.Jump = source.Jump;
            CharacterDrawingScales[id] = 1; CharacterRates[id] = merged.AnimationHz;
        }
        CharacterDefinitions[id] = merged; CharacterSprites[id] = sprite; _assignedCharacterAssets[id] = asset;
        if (!preservePresentation)
        {
            sprite.Billboard = BaseMaterial3D.BillboardModeEnum.Enabled;
            sprite.PixelSize = asset.Definition.PixelSize;
            sprite.TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest;
            sprite.AlphaCut = SpriteBase3D.AlphaCutMode.Discard;
            if (asset.AnchorDepthBias.HasValue)
            {
                if (!SpriteShaders.ContainsKey("anchor"))
                    SpriteShaders["anchor"] = new Shader { Code = Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial;render_mode unshaded,cull_disabled;uniform sampler2D picture:source_color,filter_nearest;uniform float depth_bias=0.0;void vertex(){MODELVIEW_MATRIX=VIEW_MATRIX*mat4(INV_VIEW_MATRIX[0]*length(MODEL_MATRIX[0].xyz),INV_VIEW_MATRIX[1]*length(MODEL_MATRIX[1].xyz),INV_VIEW_MATRIX[2]*length(MODEL_MATRIX[2].xyz),MODEL_MATRIX[3]);POSITION=PROJECTION_MATRIX*MODELVIEW_MATRIX*vec4(VERTEX,1.0);vec4 anchor=VIEW_MATRIX*MODEL_MATRIX[3];anchor.z+=depth_bias;vec4 projected=PROJECTION_MATRIX*anchor;POSITION.z=projected.z/projected.w*POSITION.w;}void fragment(){vec4 c=texture(picture,UV);c.rgb=wol_in(c.rgb);c*=COLOR;if(c.a<0.5){discard;}ALBEDO=c.rgb;}") };
                if (!_spriteMaterials.TryGetValue((id, "anchor"), out var material)) { material = new ShaderMaterial { Shader = SpriteShaders["anchor"] }; _spriteMaterials.Add((id, "anchor"), material); }
                material.SetShaderParameter(SpriteDepthBiasParameter, asset.AnchorDepthBias.Value); sprite.MaterialOverride = material;
            }
        }
        sprite.SpeedScale = 0;
        if (prefix == "" && !preservePresentation)
        {
            SpriteStates[id].Visible=true;
            SpriteStates[id].IdleAnimation=null;
            AnimationStates.Remove(id); var presentation = SpriteStates[id]; presentation.Clip = "idle.4"; presentation.SelectingClip = true;
            try { sprite.Play(CharacterClips[id].TryGetValue("idle.4", out var idle) ? idle.Name : "idle.4"); } finally { presentation.SelectingClip = false; }
        }
        if (!ActorBounds.ContainsKey(id)) ActorBounds.Add(id, new());
        _presentation?.PreparePresentationPose(sprite);
        CharacterFrameChanged(id);
        if(_spriteClips.GetValueOrDefault(id).Side!=0){var clipped=ApplySpriteStyle(id,ClippedSpriteStyle);if(clipped!=Error.Ok)return clipped;}
        return AdvanceCharacterAnimation(id, 0);
    }

    /// <summary>Advance a converted character timeline and its presentation cues on the source clock.</summary>
    /// <summary>Compile sprite blend pipelines during scene preparation, without advancing source clocks.</summary>
    public async System.Threading.Tasks.Task<Error> PrepareSpriteMaterials(IEnumerable<string> actorIds)
    {
        if (DisplayServer.GetName() == "headless") return Error.Ok;
        var drawings = new List<(string Id, Node3D Actor, AnimatedSprite3D Sprite, Vector3 Position, bool Visible, bool SpriteVisible, Material? Material, string Blend, SpriteColor Tint)>();
        foreach (string id in actorIds)
        {
            if (!Actors.TryGetValue(id, out var actor) || !CharacterSprites.TryGetValue(id, out var sprite)) return Error.DoesNotExist;
            drawings.Add((id, actor, sprite, actor.Position, actor.Visible, sprite.Visible, sprite.MaterialOverride, SpriteStates[id].Blend, SpriteTints.GetValueOrDefault(id)?.Value ?? SpriteColor.White));
        }
        try
        {
            foreach (string blend in new[] { "mix", "add", "subtract" })
            {
                foreach (var drawing in drawings)
                {
                    drawing.Actor.Position = CameraTarget; drawing.Actor.Visible = true; drawing.Sprite.Visible = true;
                    var error = ApplySpriteStyle(drawing.Id, new() { Blend = blend, Color = new SpriteColor(0, 0, 0, 0) }); if (error != Error.Ok) return error;
                }
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!IsInstanceValid(this) || !IsInsideTree()) return Error.Unavailable;
            }
            return Error.Ok;
        }
        finally
        {
            foreach (var drawing in drawings)
            {
                if (IsInstanceValid(drawing.Actor) && IsInstanceValid(drawing.Sprite))
                {
                    if (IsInstanceValid(this) && Actors.ContainsKey(drawing.Id)) ApplySpriteStyle(drawing.Id, new() { Blend = drawing.Blend, Color = drawing.Tint });
                    drawing.Actor.Position = drawing.Position; drawing.Actor.Visible = drawing.Visible; drawing.Sprite.Visible = drawing.SpriteVisible; drawing.Sprite.MaterialOverride = drawing.Material;
                }
            }
        }
    }

    public Error AdvanceCharacterAnimation(string id, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || !CharacterSprites.TryGetValue(id, out var sprite)) return Error.InvalidParameter;
        if (_stoppedVisualActors.Contains(id)) return Error.Ok;
        bool starting = !AnimationStates.TryGetValue(id, out var state);
        string clip;
        if (starting) clip = SpriteStates[id].Clip;
        else clip = state.Clip;
        if (!CharacterClips.TryGetValue(id, out var clips) || !clips.TryGetValue(clip, out var sequence) || sequence.Ends.Length == 0) return Error.InvalidData;
        if (starting) state = (clip, 0, false);
        if (state.Done) return Error.Ok;
        if (starting)
        {
            AnimationStates[id] = state;SpriteStates[id].LastMarker="";
            foreach (var marker in sequence.Markers) if (marker.Tick == 0)
            {
                if (marker.Command is { } command) { var result = ApplyCharacterCue(command, id); if (result != Error.Ok) return result; }
                else {SpriteStates[id].LastMarker=marker.Name;AnimationMarker?.Invoke(id, marker.Name);}
            }
        }
        // A cue can turn its actor and select another directional sheet.
        // Keep that selection together with the source phase; publishing the
        // pre-cue clip would detach the clock from the visible animation.
        if (AnimationStates.TryGetValue(id, out var initialFacing) && initialFacing.Clip != state.Clip)
        {
            state.Clip = initialFacing.Clip;
            if (!clips.TryGetValue(state.Clip, out sequence) || sequence.Ends.Length == 0) return Error.InvalidData;
        }
        if (sequence.Instant) { state.Done = true; AnimationStates[id] = state; sprite.Frame = 0; FinishActorAnimation(id, ActorAnimationEnd.Finished); return Error.Ok; }
        if (seconds == 0) { if (starting) sprite.Frame = 0; return Error.Ok; }
        bool loops = sprite.SpriteFrames.GetAnimationLoopMode(sequence.Name) != SpriteFrames.LoopMode.None;
        if (sequence.Ends.Length == 1 && loops && sequence.Markers.Length == 0 && sequence.Motion.Length == 0) { var position = sprite.Position; position.Y = 0; sprite.Position = position; return Error.Ok; }
        int duration = sequence.Ends[^1], previous = (int)state.Elapsed;
        double elapsed = state.Elapsed + seconds * ActorTimeScales.GetValueOrDefault(id, 1) * CharacterRates.GetValueOrDefault(id, PresentationHz);
        double markerElapsed=elapsed;int markerPrevious=previous;
        while(true)
        {
            int end=(int)Math.Min(duration,markerElapsed);
            foreach(var marker in sequence.Markers)if(marker.Tick>markerPrevious && marker.Tick<=end)
            {
                if(marker.Command is { } command){var result=ApplyCharacterCue(command,id);if(result!=Error.Ok)return result;}
                else {SpriteStates[id].LastMarker=marker.Name;AnimationMarker?.Invoke(id,marker.Name);}
            }
            if(!loops || markerElapsed<duration)break;
            markerElapsed=sequence.LoopFrom+markerElapsed-duration;markerPrevious=sequence.LoopFrom-1;
        }
        if (AnimationStates.TryGetValue(id, out var facing) && facing.Clip != state.Clip)
        {
            state.Clip = facing.Clip;
            if (!clips.TryGetValue(state.Clip, out sequence) || sequence.Ends.Length == 0) return Error.InvalidData;
            duration = sequence.Ends[^1]; loops = sprite.SpriteFrames.GetAnimationLoopMode(sequence.Name) != SpriteFrames.LoopMode.None;
        }
        if (elapsed >= duration) { if (loops) elapsed = sequence.LoopFrom+(elapsed-sequence.LoopFrom)%(duration-sequence.LoopFrom); else { elapsed = duration - .0001; state.Done = true; } }
        state.Elapsed = elapsed; AnimationStates[id] = state;
        int frame = Array.BinarySearch(sequence.Ends, (int)elapsed + 1); if (frame < 0) frame = ~frame; else while (frame > 0 && sequence.Ends[frame - 1] == sequence.Ends[frame]) frame--; if (frame < sequence.Ends.Length) sprite.Frame = frame;
        var spritePosition = sprite.Position; spritePosition.Y = sequence.Motion.Length > 0 && (id != PlayerId || !PlayerJump.Active) ? sequence.Motion[Math.Min((int)elapsed, sequence.Motion.Length - 1)] : 0; sprite.Position = spritePosition;
        if (state.Done) FinishActorAnimation(id, ActorAnimationEnd.Finished);
        return Error.Ok;
    }

    /// <summary>Read an anchor in the live drawing, in scene units along the drawing X/Y axes.</summary>
    public bool TryGetDrawingAnchor(string actor,int index,out Vector3 offset)
    {
        offset=default;
        if(index<0)return false;
        for(int depth=0;depth<Actors.Count;depth++)
        {
            if(!Actors.TryGetValue(actor,out var body))return false;
            if(!body.Visible && ActorAttachments.TryGetValue(actor,out var attachment)) {actor=attachment.Target;continue;}
            if(!CharacterSprites.TryGetValue(actor,out var sprite) || !CurrentCharacterFrames.TryGetValue(actor,out var drawing))return false;
            if(drawing.Anchors==null) return true;
            if((uint)index>=drawing.Anchors.Length)return false;
            var point=drawing.Anchors[index];var scale=SpriteStates[actor].Scale;
            offset=new(point.X*scale.X*(SpriteStates[actor].MirroredTransform?-1:1),point.Y*scale.Y,0);
            float quantum=drawing.AnchorQuantum;
            if(quantum>0)offset=new((float)Math.Truncate(offset.X/quantum)*quantum,(float)Math.Truncate(offset.Y/quantum)*quantum,0);
            return true;
        }
        return false;
    }

    /// <summary>Resolve a hidden logical actor's drawing through its active presentation attachment.</summary>
    public CharacterDrawing? GetPresentedActorDrawing(string actor)
    {
        for (int depth=0;depth<Actors.Count;depth++)
        {
            if (!Actors.TryGetValue(actor,out var body)) return null;
            if (body.Visible || !ActorAttachments.TryGetValue(actor,out var attachment)) return CurrentCharacterFrames.GetValueOrDefault(actor);
            actor=attachment.Target;
        }
        return null;
    }

    /// <summary>The current visible model bank's live drawing height, in scene units.</summary>
    public float GetRigDrawingHeight(string actor) => Rigs.TryGetValue(actor,out var rig) && rig.Visible ? rig.CurrentDrawingHeight : 0;

    public void CharacterFrameChanged(string id)
    {
        CurrentCharacterFrames.Remove(id);
        var sprite = CharacterSprites[id]; var definition = CharacterDefinitions[id];
        string clip = SpriteStates[id].Clip;
        if (AnimationStates.TryGetValue(id, out var state) && state.Clip != clip) AnimationStates.Remove(id);
        if (!definition.Animations.TryGetValue(clip, out var sequence) || sprite.Frame >= sequence.Length) { RefreshSpriteLayers(id); return; }
        var sample = sequence[sprite.Frame]; var drawing = sample.Drawing;
        CurrentCharacterFrames[id] = drawing;
        sprite.FlipH = SpriteStates[id].DirectionMirror != sample.FlipX; sprite.FlipV = sample.FlipY;
        var texture = sprite.SpriteFrames.GetFrameTexture(CharacterClips[id][clip].Name, sprite.Frame);
        float ratio = drawing.Size is { } size ? texture.GetWidth() / size.X : 1;
        if (sample.Scale is { } scale) CharacterDrawingScales[id] = scale;
        sprite.PixelSize = definition.PixelSize * CharacterDrawingScales.GetValueOrDefault(id, 1) / ratio;
        float vertical = drawing.Offset.Y;
        if (definition.GroundOrigin) vertical = Math.Max(vertical, (drawing.Size?.Y ?? texture.GetHeight()) / 2);
        float horizontal = drawing.Offset.X; sprite.Offset = new Vector2(sprite.FlipH ? -horizontal : horizontal, sprite.FlipV ? -vertical : vertical) * ratio;
        float sourceHeight=drawing.Size?.Y??texture.GetHeight();
        foreach(string blend in SpriteBlendNames)if(_spriteMaterials.TryGetValue((id,blend),out var clipped))
        {
            clipped.SetShaderParameter(SpriteClipSideParameter,_spriteClips.GetValueOrDefault(id).Side);clipped.SetShaderParameter(SpriteClipHeightParameter,_spriteClips.GetValueOrDefault(id).Height);
            clipped.SetShaderParameter(SpriteClipFrameParameter,sprite.FlipV?new Vector2(drawing.Offset.Y+sourceHeight/2,-sourceHeight):new Vector2(-drawing.Offset.Y-sourceHeight/2,sourceHeight));
        }
        if (sprite.MaterialOverride is ShaderMaterial material)
        {
            RenderingServer.MaterialSetParam(material.GetRid(), SpritePictureParameter, texture.GetRid());
            var presentation=SpriteStates[id];presentation.StripWidth=texture.GetWidth()*sprite.PixelSize;presentation.StripCenter=sprite.Offset.X*sprite.PixelSize;
            material.SetShaderParameter(SpriteStripWidthParameter,presentation.RepeatX>1?presentation.StripWidth:0);
            material.SetShaderParameter(SpriteStripCenterParameter,presentation.StripCenter);
            sprite.ExtraCullMargin=presentation.RepeatX>1?presentation.RepeatX*presentation.StripWidth*presentation.Scale.Length():0;
        }
        RefreshSpriteLayers(id);
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        EndCurvedModelRounding();
        ParticleRandom.Dispose();
        _orderBindings.Clear();
        _screenWhiteTexture?.Dispose(); _screenWhiteTexture=null;
        foreach (var material in _screenBlendMaterials.Values) material.Dispose();
        _screenBlendMaterials.Clear();
        // These shaders and per-actor materials are owned by this scene.
        // Retire their managed handles with its other drawing resources.
        foreach(var material in _spriteMaterials.Values)material.Dispose();
        foreach(var shader in SpriteShaders.Values)shader.Dispose();
        _spriteMaterials.Clear();SpriteShaders.Clear();_blankSpritePicture?.Dispose();_blankSpritePicture=null;
        foreach(var drawing in SpriteStates.Values){drawing.MotionLineMesh?.Dispose();foreach(var material in drawing.MotionLineMaterials)material.Dispose();}
        CurrentCharacterFrames.Clear();
        SpriteTints.Clear(); SpriteStates.Clear();
        CameraFrame.Reset(); CameraFit = null; Array.Clear(CameraTracks); _cameraTrackWaits.Clear();
        _cameraWaits.Clear(); _cameraWaitAddresses.Clear(); _cameraWaitCompletions.Clear();
        Array.Clear(_actorConditions); _actorConditionAddresses.Clear(); _actorConditionCompletions.Clear();
        _actorConditions = []; _freeActorConditions = []; _freeActorConditionCount = _actorConditionCount = 0; _actorConditionHead = _actorConditionTail = -1;
        _actorTransformStates.Clear(); ActorTransformTracks.Clear();
        _attachmentStates.Clear(); ActorAttachments.Clear(); _orderedAttachments.Clear();
        Array.Clear(_rigWaits); _rigWaits = []; _freeRigWaits = []; _freeRigWaitCount = 0;
        _rigWaitAddresses.Clear(); _rigCompletions.Clear();
        Array.Clear(_distortionWaits); _distortionWaits=[]; _freeDistortionWaits=[]; _freeDistortionWaitCount=0; _distortionWaitHead=_distortionWaitTail=-1;
        _distortionWaitAddresses.Clear(); _distortionCompletions.Clear(); _distortionMeshes.Clear();
        RigPoseTransitions.Clear(); RigSequences.Clear(); RigRootMotion.Clear(); Rigs.Clear(); _rigBanks.Clear();
        _actorDeformations.Clear(); _actorShadows.Clear(); _shadowStrengths.Clear(); _spriteClips.Clear();
        foreach (var rounded in _roundedModels.Values) rounded.Mesh.Dispose(); _roundedModels.Clear(); ClearModelFragments();
        foreach(var surface in _textureStripSurfaces.Values){surface.Texture.Dispose();surface.Canvas.Dispose();}
        _textureStripSurfaces.Clear();TextureStripFilter=null;_textureStrips.Clear();_texturePatches.Clear(); ActivePanorama=ActiveGradient=null; BackdropEnabled=false;
        ParticleEffects.Clear(); _particleGroups=new ParticleEffect?[0,0]; _freeParticleGroups=[]; _particleGroupBanks=[]; _freeParticleCount=0; _particlesOnDemand=false;
        foreach (var material in _particleMaterials.Values) material.Dispose();
        foreach (var shader in _particleShaders.Values) shader.Dispose();
        _particleMaterials.Clear(); _particleShaders.Clear(); ParticleShapes.Clear();
        ActorMotion.Clear();
        _actorMotionStates.Clear();
        foreach (var asset in CharacterAssets) asset.Dispose();
        CharacterAssets.Clear(); SharedCharacterFrames.Clear(); CharacterClips.Clear(); CharacterDefinitions.Clear(); _assignedCharacterAssets.Clear(); _composedCharacterAssets.Clear(); _filteredCharacterAssets.Clear();
    }

    public Error AttachPlayer(string id, WalkSurface layer, int layerIndex = -1, bool requireSurface = true)
    {
        if (!Actors.ContainsKey(id)) return Error.DoesNotExist;
        if (layerIndex >= 0)
        {
            if (layerIndex >= WalkmeshLayers.Length) return Error.InvalidData;
            layer = WalkmeshLayers[layerIndex]; ActorWalkmeshes[id] = layerIndex;
        }
        var movement=PrepareActorMovement(id); if (movement!=Error.Ok) return movement;
        PlayerId = id; WalkLayer = layer;
        var located = SurfacePosition(Actors[id].Position);
        // Scripted initializers can bind control before placing the actor on
        // the walkmesh. Keep that authored position until their placement runs.
        if (!located.Ok) { PlayerTriangle=-1; return requireSurface?Error.InvalidData:Error.Ok; }
        Actors[id].Position = located.Position; PlayerTriangle = located.Triangle; return Error.Ok;
    }

    public void UpdateCharacterDirection(string id, bool walking, float? requestedHeading = null,string? locomotion=null)
    {
        _presentation?.RestorePresentationPoses();
        if (!Actors.TryGetValue(id, out var actor)) return;
        if (requestedHeading.HasValue) ActorHeadings[id] = requestedHeading.Value;
        float heading = ActorPhysics.TryGetValue(id,out var body) && body.FixedFacing is { } lockedFacing?lockedFacing:ActorHeadings.GetValueOrDefault(id);
        if (Rigs.TryGetValue(id, out var rig) && !rig.AnimationOwnsHeading && !ActorTurnRates.ContainsKey(id)) { var rotation = rig.Rotation; rotation.Y = heading; rig.Rotation = rotation; }
        if (!CharacterSprites.TryGetValue(id, out var sprite)) return;
        if(ActorTurnRates.ContainsKey(id))heading=SpriteStates[id].PresentedHeading;
        else SpriteStates[id].PresentedHeading=heading;
        var toward = new Vector3(Mathf.Sin(heading), 0, Mathf.Cos(heading));
        float angle = Mathf.Atan2(toward.Dot(Camera.Basis.X), toward.Dot(Camera.Basis.Z)); int bucket = (int)Mathf.Round(angle / Mathf.Pi * 4);
        string viewAxis = CharacterDefinitions[id].ViewAxis;
        string stem = ActorForcedAnimations.GetValueOrDefault(id, walking ? locomotion??"walk" : "idle");
        if(stem=="idle" && SpriteStates[id].IdleAnimation=="")return;
        if(stem=="idle" && SpriteStates[id].IdleAnimation is {Length:>0} idleAnimation)stem=idleAnimation;
        if (stem=="run" && !(CharacterClips.TryGetValue(id,out var available) && available.ContainsKey("run.0")) && !sprite.SpriteFrames.HasAnimation("run.0")) stem="walk";
        if (!_assignedCharacterAssets[id].Directions.TryGetValue(stem, out var directionNames))
        {
            PresentationFailed?.Invoke("The installed character bank has no prepared animation directions: " + stem);
            return;
        }
        if(viewAxis=="world")
        {
            int views = CharacterClips.TryGetValue(id, out var clips) && clips.TryGetValue(directionNames[0], out var viewClip) ? viewClip.Views : 8;
            if (views == 2) bucket = toward.X < -.000001f ? -2 : 2;
            else if (views == 4) { int sector = Mathf.PosMod((int)Math.Floor((heading + Mathf.Pi / 4) / (Mathf.Pi / 2)), 4); bucket = sector == 0 ? 4 : sector == 1 ? 2 : sector == 2 ? 0 : -2; }
            else bucket = 4 - Mathf.PosMod((int)Math.Floor((heading + Mathf.Pi / 8) / (Mathf.Pi / 4)), 8);
        }
        else if(viewAxis!="camera")bucket=(viewAxis=="x"?toward.X:toward.Z)<-.000001f?-2:2;
        // A world-referenced view keeps its art basis in scene coordinates; a mirrored view swaps its sides on screen.
        if (MirrorView && viewAxis != "camera" && Math.Abs(bucket) is > 0 and < 4) bucket = -bucket;
        string animation = directionNames[4 - Math.Abs(bucket)];
        bool mirror = ActorSpriteMirrors.TryGetValue(id, out bool mirrored) ? mirrored : CharacterDefinitions[id].MirrorPositive ? bucket > 0 : bucket < 0;
        bool refresh = SpriteStates[id].DirectionMirror != mirror; if (refresh) SpriteStates[id].DirectionMirror = mirror;
        if (id == PlayerId) FacingDirection = 4 - Math.Abs(bucket);
        string currentClip;
        if (AnimationStates.TryGetValue(id, out var activeTimeline)) currentClip = activeTimeline.Clip;
        else currentClip = SpriteStates[id].Clip;
        bool hasClip = CharacterClips.TryGetValue(id, out var namedClips) && namedClips.TryGetValue(animation, out var namedClip);
        if (currentClip != animation && (hasClip || sprite.SpriteFrames.HasAnimation(animation)))
        {
            refresh = true; string previous = currentClip; var timeline = AnimationStates.GetValueOrDefault(id);
            bool keepPhase = timeline.Clip == previous && previous.AsSpan(0, Math.Max(0, previous.LastIndexOf('.'))).SequenceEqual(animation.AsSpan(0, Math.Max(0, animation.LastIndexOf('.'))));
            var presentation = SpriteStates[id]; presentation.Clip = animation; presentation.SelectingClip = true;
            try { if (hasClip) sprite.Play(namedClips![animation].Name); else sprite.Play(animation); } finally { presentation.SelectingClip = false; }
            currentClip = animation;
            if (keepPhase)
            {
                timeline.Clip = animation; AnimationStates[id] = timeline;
                var ends = CharacterClips[id][animation].Ends; int frame = Array.BinarySearch(ends, (int)timeline.Elapsed + 1); if (frame < 0) frame = ~frame; else while (frame > 0 && ends[frame - 1] == ends[frame]) frame--; if (frame < ends.Length) sprite.Frame = frame;
            }
        }
        if (refresh) CharacterFrameChanged(id);
        if (!AnimationStates.TryGetValue(id, out var current) || current.Clip != currentClip)
        {
            var result = AdvanceCharacterAnimation(id, 0); if (result != Error.Ok) PresentationFailed?.Invoke("Character timeline " + id + ": " + result);
        }
    }
}
