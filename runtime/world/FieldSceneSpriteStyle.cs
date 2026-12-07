using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public readonly record struct ActorAppearance(bool Mirrored,bool DirectionMirror,Vector3 Scale,Vector3 Angles);

public partial class FieldScene
{
    private static readonly StringName SpriteTintMeta = "tint", SpriteTintBypassMeta="tint_bypass", SpriteScaleSignParameter="scale_sign", SpritePivotParameter="pivot", SpriteAngleParameter = "angle", SpriteTiltParameter = "tilt";
    private static readonly StringName SpriteClipSideParameter="clip_side", SpriteClipHeightParameter="clip_height", SpriteClipFrameParameter="clip_frame", SpriteStripWidthParameter="strip_width", SpriteStripCenterParameter="strip_center", SpriteScaleBeforeRotationParameter="scale_before_rotation", SpriteWorldSpaceParameter="world_space", SpriteRepeatXParameter="repeat_x";
    private readonly Dictionary<string,(int Side,float Height)> _spriteClips=new();
    private static readonly SpriteStyle ClippedSpriteStyle=new();
    private static readonly string[] SpriteBlendNames=["mix","add","subtract"];
    /// <summary>Read the current drawing's appearance, whether its body is a sprite, model or rig.</summary>
    public bool TryGetActorAppearance(string actor,out ActorAppearance appearance)
    {
        appearance=default;
        if(!Actors.TryGetValue(actor,out var body))return false;
        if(CharacterSprites.TryGetValue(actor,out var sprite) && SpriteStates.TryGetValue(actor,out var state))
            appearance=new(state.MirroredTransform,state.DirectionMirror,state.Scale,new(state.Tilt.X,state.Tilt.Y,state.Angle));
        else
        {
            appearance=new(false,false,body.Scale,body.Rotation);
            foreach(var view in _modelViews)if(view.Actor==actor && view.Model && view.View is ModelInstance model)
            {appearance=new(model.Mirrored,model.Mirrored,model.AppearancePrepared?model.DrawingScale:model.Scale,model.Angles);break;}
        }
        return true;
    }

    public Error PrepareSpriteStyles(string actorId) => PrepareSpriteStyles(actorId, null);

    /// <summary>The actor's blend materials; with <paramref name="anchorBias"/> they draw the whole picture at the origin's
    /// depth plus that bias (the drawing's <see cref="CharacterAsset.AnchorDepthBias"/>), so a style keeps the drawing's
    /// depth rule.</summary>
    public Error PrepareSpriteStyles(string actorId, float? anchorBias)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        SpriteTints.EnsureCapacity(Actors.Count); ActorSpriteMirrors.EnsureCapacity(Actors.Count);
        ActorHeadings.EnsureCapacity(Actors.Count); ActorTimeScales.EnsureCapacity(Actors.Count); _stoppedVisualActors.EnsureCapacity(Actors.Count); _presentationSnaps.EnsureCapacity(Actors.Count);
        ActorForcedAnimations.EnsureCapacity(Actors.Count);
        if (!SpriteTints.ContainsKey(actorId)) SpriteTints.Add(actorId,new());
        foreach (string blend in SpriteBlendNames)
        {
            string shaderKey = anchorBias.HasValue ? SpriteAnchoredShaderKeys[blend] : blend;
            if (!SpriteShaders.TryGetValue(shaderKey, out var shader))
            {
                SpriteShaders[shaderKey] = shader = new Shader { Code = SpriteShaderCode(blend,false,anchorBias.HasValue) };
            }
            if (!_spriteMaterials.TryGetValue((actorId,blend), out var material))
            {
                material = new ShaderMaterial { Shader=shader };
                if (blend == "add") material.SetShaderParameter(AdditiveHighlightParameter, _additiveHighlightGain);
                _spriteMaterials.Add((actorId,blend), material);
            }
            else if (material.Shader != shader) material.Shader = shader;
            if (anchorBias is { } bias) material.SetShaderParameter(SpriteAnchorDepthBiasParameter, bias);
        }
        return Error.Ok;
    }

    /// <summary>The sprite drawing shader for a blend; a layer variant draws at its own depth point (see SpriteDrawingLayer); an
    /// anchored variant draws the whole picture at its origin's view depth moved toward the camera by anchor_depth_bias
    /// (a drawing with <see cref="CharacterAsset.AnchorDepthBias"/>).</summary>
    private static string SpriteShaderCode(string blend,bool layer,bool anchored=false)
    {
        string mode = blend == "add" ? "blend_add" : blend == "subtract" ? "blend_sub" : "blend_mix";
        return Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial;render_mode unshaded,cull_disabled,depth_draw_never," + mode + ";uniform sampler2D picture:source_color,repeat_disable," + (blend == "add" ? "filter_linear;" : "filter_nearest;") + "" + (blend == "add" ? AdditiveHighlightUniform : "") + "uniform int clip_side=0;uniform float clip_height=0.0;uniform vec2 clip_frame=vec2(0.0);uniform vec4 tint:source_color=vec4(1.0);uniform vec4 second_tint:source_color=vec4(1.0);uniform bool tint_bypass=false;uniform vec2 pivot=vec2(0.0);uniform vec3 scale_sign=vec3(1.0);uniform bool world_space=false;uniform bool scale_before_rotation=false;uniform float repeat_x=1.0;uniform float strip_width=0.0;uniform float strip_center=0.0;uniform float strip_phase=0.0;uniform float angle=0.0;uniform vec2 tilt=vec2(0.0);" + (layer ? "uniform vec3 depth_anchor=vec3(0.0);uniform float depth_bias=0.0;" : anchored ? "uniform float anchor_depth_bias=0.0;" : "") + "void vertex(){VERTEX.x=(VERTEX.x-strip_center)*repeat_x+strip_center+(repeat_x/2.0-1.0)*strip_width+strip_phase;UV.x*=repeat_x;vec3 stretch=vec3(length(MODEL_MATRIX[0].xyz),length(MODEL_MATRIX[1].xyz),length(MODEL_MATRIX[2].xyz));VERTEX.xy-=pivot;if(scale_before_rotation){VERTEX*=stretch*scale_sign;}VERTEX.xy=mat2(vec2(cos(angle),sin(angle)),vec2(-sin(angle),cos(angle)))*VERTEX.xy;VERTEX.xz=vec2(cos(tilt.y)*VERTEX.x+sin(tilt.y)*VERTEX.z,-sin(tilt.y)*VERTEX.x+cos(tilt.y)*VERTEX.z);VERTEX.yz=mat2(vec2(cos(tilt.x),sin(tilt.x)),vec2(-sin(tilt.x),cos(tilt.x)))*VERTEX.yz;VERTEX.xy+=pivot*(scale_before_rotation?stretch.xy:vec2(1.0));if(!scale_before_rotation)VERTEX*=scale_sign;if(scale_before_rotation){MODELVIEW_MATRIX=VIEW_MATRIX*mat4((world_space?MODEL_MATRIX[0]/max(stretch.x,0.000001):INV_VIEW_MATRIX[0]),(world_space?MODEL_MATRIX[1]/max(stretch.y,0.000001):INV_VIEW_MATRIX[1]),(world_space?MODEL_MATRIX[2]/max(stretch.z,0.000001):INV_VIEW_MATRIX[2]),MODEL_MATRIX[3]);}else if(!world_space)MODELVIEW_MATRIX=VIEW_MATRIX*mat4(INV_VIEW_MATRIX[0]*length(MODEL_MATRIX[0].xyz),INV_VIEW_MATRIX[1]*length(MODEL_MATRIX[1].xyz),INV_VIEW_MATRIX[2]*length(MODEL_MATRIX[2].xyz),MODEL_MATRIX[3]);" + (layer ? "vec4 depth_point=VIEW_MATRIX*vec4((MODEL_MATRIX*vec4(depth_anchor,1.0)).xyz,1.0);depth_point.z+=depth_bias;vec4 depth_clip=PROJECTION_MATRIX*depth_point;POSITION=PROJECTION_MATRIX*MODELVIEW_MATRIX*vec4(VERTEX,1.0);POSITION.z=depth_clip.z/depth_clip.w*POSITION.w;" : anchored ? "vec4 anchor_point=VIEW_MATRIX*vec4(MODEL_MATRIX[3].xyz,1.0);anchor_point.z+=anchor_depth_bias;vec4 anchor_clip=PROJECTION_MATRIX*anchor_point;POSITION=PROJECTION_MATRIX*MODELVIEW_MATRIX*vec4(VERTEX,1.0);POSITION.z=anchor_clip.z/anchor_clip.w*POSITION.w;" : "") + "}void fragment(){float source_y=clip_frame.x+UV.y*clip_frame.y;if((clip_side==1 && source_y>clip_height)||(clip_side>=2 && source_y<clip_height))discard;vec4 c=texture(picture,vec2(repeat_x>1.0?fract(UV.x):UV.x,UV.y));c.rgb=wol_in(c.rgb);c*=vec4(tint_bypass?vec3(1.0):wol_in(clip_side>=2?second_tint.rgb:tint.rgb),tint.a);" + (blend == "add" ? AdditiveHighlightFragment : "ALBEDO=c.rgb;") + "ALPHA=c.a;}");
    }

    /// <summary>Clip a drawing above or below a horizontal ordinate in its original image coordinates.</summary>
    public Error SetSpriteClip(string actor,int side,float height)
    {
        if(!float.IsFinite(height) || (uint)side>2)return Error.InvalidParameter;
        if(!_spriteClips.ContainsKey(actor))return Error.DoesNotExist;
        _spriteClips[actor]=(side,height);if(!CharacterSprites.ContainsKey(actor))return Error.Ok;
        var result=ApplySpriteStyle(actor,ClippedSpriteStyle);if(result==Error.Ok)CharacterFrameChanged(actor);return result;
    }

    public Error SetSpriteVisualScale(string actor,float value)
    {
        if (!float.IsFinite(value)) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actor)) return Error.DoesNotExist;
        if (!CharacterSprites.TryGetValue(actor,out var sprite)) return Error.Ok;
        if(!SpriteStates.TryGetValue(actor,out var state))return Error.Unconfigured;
        _presentation?.RestorePresentationPoses(); _presentationDirty=true;state.Scale=Vector3.One*value;sprite.Scale=state.Scale.Abs();
        state.Material?.SetShaderParameter(SpriteScaleSignParameter,new Vector3(Math.Sign(state.Scale.X),Math.Sign(state.Scale.Y),Math.Sign(state.Scale.Z)));return Error.Ok;
    }

    public Error ApplySpriteStyle(string actorId, SpriteStyle style)
    {
        if (!style.IsValid) return Error.InvalidData;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        if (!CharacterSprites.TryGetValue(actorId, out var sprite)) return Error.DoesNotExist;
        if (!SpriteStates.TryGetValue(actorId, out var presentation)) { presentation = new(this, actorId, sprite); SpriteStates.Add(actorId, presentation); }
        ActorAppearance? facingSource=null,scaleSource=null,angleSource=null;
        if (style.FacingFromActor is { } facingId)
        {
            if(!TryGetActorAppearance(facingId,out var source))return Error.DoesNotExist;facingSource=source;
        }
        if (style.ScaleFromActor is { } scaleId)
        {
            if(!TryGetActorAppearance(scaleId,out var source))return Error.DoesNotExist;scaleSource=source;
        }
        if (style.AngleFromActor is { } angleId)
        {
            if(!TryGetActorAppearance(angleId,out var source))return Error.DoesNotExist;angleSource=source;
        }
        if (facingSource is { } sourceState)
        {
            bool mirrored = sourceState.DirectionMirror; ActorSpriteMirrors[actorId] = mirrored;
            presentation.DirectionMirror = mirrored; presentation.TransformMirror = sourceState.Mirrored; CharacterFrameChanged(actorId);
        }
        if (style.FacingFromHeading) { ActorSpriteMirrors.Remove(actorId); UpdateCharacterDirection(actorId, false); }
        if (style.TransformMirror is { } transformMirror) presentation.TransformMirror = transformMirror;
        if(style.ScaleBeforeRotation is { } scaleBeforeRotation)presentation.ScaleBeforeRotation=scaleBeforeRotation;
        if(style.WorldSpace is { } worldSpace)presentation.WorldSpace=worldSpace;
        if(style.RepeatX is { } repeat)
        {
            presentation.RepeatX=repeat;presentation.StripOrigin=Actors[actorId].Position;presentation.StripTravel=0;
        }
        if(style.StripQuantum is { } stripQuantum)presentation.StripQuantum=stripQuantum;
        if(style.StripSpeed is { } stripSpeed)presentation.StripSpeed=stripSpeed;
        if(style.MotionLineSeconds is { } lineSeconds){presentation.MotionLineSeconds=lineSeconds;SetCharacterVisibility(actorId,presentation.Visible);}
        if(style.MotionLineToActor is { } lineTarget)
        {
            if(lineTarget.Length!=0 && (lineTarget==actorId || !Actors.ContainsKey(lineTarget)))return Error.DoesNotExist;
            presentation.MotionLineTarget=lineTarget.Length==0?null:lineTarget;presentation.PrepareMotionLine();SetCharacterVisibility(actorId,presentation.Visible);
        }
        if(style.MotionLineQuantum is { } quantum)presentation.MotionLineQuantum=quantum;
        if(style.MotionLineReferenceHeight is { } referenceHeight)presentation.MotionLineReferenceHeight=referenceHeight;
        string blend = style.Blend ?? presentation.Blend;
        if (blend is not ("mix" or "add" or "subtract")) return Error.InvalidData;
        bool materialChanged = presentation.Material == null || sprite.MaterialOverride != presentation.Material || presentation.Blend != blend;
        if (!_spriteMaterials.TryGetValue((actorId,blend),out var preparedMaterial)) return Error.Unconfigured;
        if (materialChanged) { sprite.MaterialOverride=preparedMaterial; presentation.Material=preparedMaterial; presentation.Blend=blend; }
        var material = (ShaderMaterial)sprite.MaterialOverride;
        if(style.RenderPriority is { } priority)presentation.RenderPriority=priority;
        if(materialChanged || style.RenderPriority.HasValue)material.RenderPriority=presentation.RenderPriority;
        if(materialChanged || style.ScaleBeforeRotation.HasValue)material.SetShaderParameter(SpriteScaleBeforeRotationParameter,presentation.ScaleBeforeRotation);
        if(materialChanged || style.WorldSpace.HasValue)material.SetShaderParameter(SpriteWorldSpaceParameter,presentation.WorldSpace);
        if(materialChanged || style.RepeatX.HasValue)
        {
            material.SetShaderParameter(SpriteRepeatXParameter,(float)presentation.RepeatX);
            CharacterFrameChanged(actorId);
        }
        if(style.TintBypass is { } bypass)presentation.TintBypass=bypass;
        if(materialChanged || style.TintBypass.HasValue)material.SetShaderParameter(SpriteTintBypassMeta,presentation.TintBypass);
        if (materialChanged || style.Color.HasValue || style.ColorDelta.HasValue || style.Red.HasValue || style.Green.HasValue || style.Blue.HasValue || style.Opacity.HasValue)
        {
            if (!SpriteTints.TryGetValue(actorId, out var state)) { state = new(); SpriteTints.Add(actorId, state); }
            var current = style.Color ?? state.Value;
            double red = style.Red ?? current.Red, green = style.Green ?? current.Green, blue = style.Blue ?? current.Blue, alpha = style.Opacity ?? current.Alpha;
            if (style.ColorDelta is { } delta)
            {
                red = Math.Clamp(red + delta.Red, style.Minimum, style.Maximum);
                green = Math.Clamp(green + delta.Green, style.Minimum, style.Maximum);
                blue = Math.Clamp(blue + delta.Blue, style.Minimum, style.Maximum);
            }
            state.Value = new(red, green, blue, alpha); material.SetShaderParameter(SpriteTintMeta, state.Value.Drawing);
        }
        if (materialChanged || style.SecondRed.HasValue || style.SecondGreen.HasValue || style.SecondBlue.HasValue)
        {
            if (!SpriteTints.TryGetValue(actorId, out var state)) { state = new(); SpriteTints.Add(actorId, state); }
            var second = state.Second; state.Second = new(style.SecondRed ?? second.Red, style.SecondGreen ?? second.Green, style.SecondBlue ?? second.Blue, 1);
            material.SetShaderParameter(SpriteSecondTintParameter, state.Second.Drawing);
        }
        if (materialChanged) RenderingServer.MaterialSetParam(material.GetRid(), SpritePictureParameter, sprite.SpriteFrames.GetFrameTexture(CharacterClips[actorId][SpriteStates[actorId].Clip].Name, sprite.Frame).GetRid());
        var visualScale=scaleSource?.Scale??presentation.Scale;
        if(style.Scale is { } scale)visualScale=Vector3.One*scale;
        visualScale+=new Vector3(style.ScaleXDelta??0,style.ScaleYDelta??0,style.ScaleZDelta??0);
        presentation.Scale=visualScale;sprite.Scale=visualScale.Abs();
        material.SetShaderParameter(SpriteScaleSignParameter,new Vector3(Math.Sign(visualScale.X),Math.Sign(visualScale.Y),Math.Sign(visualScale.Z)));
        if (materialChanged || angleSource != null || style.Angle.HasValue || style.AngleDelta.HasValue || style.AngleX.HasValue || style.AngleXDelta.HasValue || style.AngleY.HasValue || style.AngleYDelta.HasValue)
        {
            var source=angleSource?.Angles??new Vector3(presentation.Tilt.X,presentation.Tilt.Y,presentation.Angle);
            float angle=source.Z;var tilt=new Vector2(source.X,source.Y);
            float mirror = style.MirrorAngle && presentation.MirroredTransform ? -1 : 1;
            angle = (style.Angle.HasValue ? style.Angle.Value * mirror : angle) + (style.AngleDelta ?? 0) * mirror;
            tilt.X = (style.AngleX.HasValue ? style.AngleX.Value * mirror : tilt.X) + (style.AngleXDelta ?? 0) * mirror;
            tilt.Y = (style.AngleY.HasValue ? style.AngleY.Value * mirror : tilt.Y) + (style.AngleYDelta ?? 0) * mirror;
            presentation.Angle = angle; presentation.Tilt = tilt; material.SetShaderParameter(SpriteAngleParameter, angle); material.SetShaderParameter(SpriteTiltParameter, tilt);
        }
        if(style.PivotFromDrawingAnchor is { } anchorIndex)
        {
            if(!TryGetDrawingAnchor(actorId,anchorIndex,out var anchorOffset))return Error.DoesNotExist;
            presentation.Pivot=new(presentation.Scale.X==0?0:anchorOffset.X/presentation.Scale.X,presentation.Scale.Y==0?0:anchorOffset.Y/presentation.Scale.Y);
        }
        if(style.Pivot is { } pivot)presentation.Pivot=pivot;
        if(materialChanged || style.Pivot.HasValue || style.PivotFromDrawingAnchor.HasValue)material.SetShaderParameter(SpritePivotParameter,presentation.Pivot);
        if(style.AlignVelocity3D)
        {
            var velocity=ActorMotion.GetValueOrDefault(actorId)?.Velocity??Vector3.Zero;
            presentation.Angle=Mathf.Atan2(velocity.Y,new Vector2(velocity.X,velocity.Z).Length());
            presentation.Tilt=new(0,-Mathf.Atan2(velocity.Z,velocity.X));
            material.SetShaderParameter(SpriteAngleParameter,presentation.Angle);material.SetShaderParameter(SpriteTiltParameter,presentation.Tilt);
        }
        if (style.AlignVelocity)
        {
            var velocity = ActorMotion.GetValueOrDefault(actorId)?.Velocity ?? Vector3.Zero;
            float angle = Mathf.Atan2(velocity.Y, velocity.X); presentation.Angle = angle; material.SetShaderParameter(SpriteAngleParameter, angle);
        }
        if(style.DepthFromActor is { } depthSource && SetSpriteDepthSource(actorId,depthSource) is var depthResult && depthResult!=Error.Ok)return depthResult;
        if(style.DrawLayers is { } drawLayers)presentation.DrawLayers=drawLayers;
        RefreshSpriteLayers(actorId);
        return Error.Ok;
    }

    private static readonly StringName SpriteAnchorDepthBiasParameter="anchor_depth_bias";
    private static readonly Dictionary<string,string> SpriteAnchoredShaderKeys = new() { ["mix"]="mix.anchor", ["add"]="add.anchor", ["subtract"]="subtract.anchor" };
    private static readonly StringName SpriteSecondTintParameter="second_tint", SpriteDepthAnchorParameter="depth_anchor", SpriteLayerDepthBiasParameter="depth_bias";
    private static readonly StringName[] SpriteLayerSharedParameters=["scale_sign","pivot","angle","tilt","world_space","scale_before_rotation","repeat_x","strip_width","strip_center","strip_phase","tint_bypass"];
    private ImageTexture? _blankSpritePicture;
    private static readonly Dictionary<string, List<string>> SpriteLayerKeys = new();
    /// <summary>The material key of a layer pass, interned so redrawing a layered frame allocates nothing.</summary>
    private static string SpriteLayerKey(string blend, int index)
    {
        if (!SpriteLayerKeys.TryGetValue(blend, out var keys)) SpriteLayerKeys.Add(blend, keys = new());
        while (keys.Count <= index) keys.Add(blend + ".layer." + keys.Count);
        return keys[index];
    }

    /// <summary>Draw the current sample's layers when its animation is layered: the sprite's own pass draws nothing and
    /// each layer is a following pass with its picture, tint and depth point; the first layer is drawn last (on top).
    /// A layered drawing ignores the sprite clip.</summary>
    private void RefreshSpriteLayers(string id)
    {
        if (!CharacterSprites.TryGetValue(id, out var sprite) || !SpriteStates.TryGetValue(id, out var presentation)) return;
        var main = sprite.MaterialOverride as ShaderMaterial;
        SpriteDrawingLayer[]? layers = null;
        if (CharacterDefinitions.TryGetValue(id, out var definition) && definition.Animations.TryGetValue(presentation.Clip, out var sequence) && sprite.Frame < sequence.Length && (sequence[sprite.Frame].Layered || presentation.DrawLayers && sequence[sprite.Frame].Drawing.Layers is { Length: >0 }))
            layers = sequence[sprite.Frame].Drawing.Layers;
        foreach (string blend in SpriteBlendNames) if (_spriteMaterials.TryGetValue((id, blend), out var other) && (other != main || layers == null)) other.NextPass = null;
        if (layers == null || main == null) return;
        _blankSpritePicture ??= ImageTexture.CreateFromImage(Image.CreateEmpty(1, 1, false, Image.Format.Rgba8));
        RenderingServer.MaterialSetParam(main.GetRid(), SpritePictureParameter, _blankSpritePicture.GetRid());
        var tint = SpriteTints.TryGetValue(id, out var tints) ? tints : new SpriteTint();
        Material? following = null;
        for (int index = 0; index < layers.Length; index++)
        {
            var layer = layers[index]; string key = SpriteLayerKey(presentation.Blend, index);
            if (!_spriteMaterials.TryGetValue((id, key), out var material))
            {
                string shader = presentation.Blend + ".layer";
                if (!SpriteShaders.ContainsKey(shader)) SpriteShaders[shader] = new Shader { Code = SpriteShaderCode(presentation.Blend, true) };
                material = new ShaderMaterial { Shader = SpriteShaders[shader] }; _spriteMaterials.Add((id, key), material);
            }
            foreach (var parameter in SpriteLayerSharedParameters) material.SetShaderParameter(parameter, main.GetShaderParameter(parameter));
            if (presentation.Blend == "add") material.SetShaderParameter(AdditiveHighlightParameter, main.GetShaderParameter(AdditiveHighlightParameter));
            var color = layer.SecondaryTint ? tint.Second with { Alpha = tint.Value.Alpha } : tint.Value;
            material.SetShaderParameter(SpriteTintMeta, color.Drawing); material.SetShaderParameter(SpriteClipSideParameter, 0);
            material.SetShaderParameter(SpriteDepthAnchorParameter, layer.DepthAnchor); material.SetShaderParameter(SpriteLayerDepthBiasParameter, layer.DepthBias);
            RenderingServer.MaterialSetParam(material.GetRid(), SpritePictureParameter, layer.Picture.GetRid());
            material.RenderPriority = main.RenderPriority; material.NextPass = following; following = material;
        }
        main.NextPass = following;
    }
}
