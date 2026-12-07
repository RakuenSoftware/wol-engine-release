using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    // These are authoring templates, not running-effect state. Starting an effect captures
    // its eight banks, as the original engine does; subsequent edits affect later starts.
    private readonly ParticleBank[] _particleBanks = [new(),new(),new(),new(),new(),new(),new(),new()];
    private int _particleBank;
    private string? _particleAttachment;
    private string _particleAnchor = "";
    private ParticleSpace _particleSpace;
    private float _particleHeadingOffset;
    private bool _particleStartOrigin;
    private ParticleEffect?[,] _particleGroups = new ParticleEffect?[0,0];
    private readonly int[] _particleCapacities = new int[8];
    private int[] _freeParticleGroups = [], _particleGroupBanks = [];
    private int _freeParticleCount;
    private readonly Dictionary<(Texture2D Texture,string Blend,bool Linear,ParticleDepth Depth),ShaderMaterial> _particleMaterials = new();
    private readonly Dictionary<(string Blend,bool Linear,bool DepthTest),Shader> _particleShaders = new();
    private static readonly StringName ParticlePicture = "picture";
    private static readonly StringName ParticleDepthBias = "depth_bias";
    public ParticleBank CurrentParticleBank => _particleBanks[_particleBank];
    public int ActiveParticleBanks => ParticleEffects.Count;
    public int ActiveParticleGroups => _particleGroups.GetLength(0)-_freeParticleCount;
    public int PreparedParticleCount { get; private set; }

    private bool _particlesOnDemand;
    /// <summary>Prepares the particle groups. With <paramref name="onDemand"/> the capacities are upper bounds and a
    /// group's sprites are created (or grown) when a start needs them, as a source that allocates each started group.</summary>
    public Error PrepareParticles(ReadOnlySpan<int> bankCapacities,int groups=64,bool onDemand=false)
    {
        if (bankCapacities.Length!=8 || groups<1 || groups>64) return Error.InvalidParameter;
        for (int bank=0;bank<8;bank++) if (bankCapacities[bank]<0 || bankCapacities[bank]>32767) return Error.InvalidParameter;
        if (_particleGroups.GetLength(0)!=0)
        {
            if (groups>_particleGroups.GetLength(0)) return Error.Unconfigured;
            for (int bank=0;bank<8;bank++) if (bankCapacities[bank]>_particleCapacities[bank]) return Error.Unconfigured;
            foreach (var shape in ParticleShapes.Values)
                if (!_particleMaterials.ContainsKey((shape.Texture,"add",shape.Linear,ParticleDepth.Normal)) ||
                    !_particleMaterials.ContainsKey((shape.Texture,"subtract",shape.Linear,ParticleDepth.Normal)) ||
                    !_particleMaterials.ContainsKey((shape.Texture,"mix",shape.Linear,ParticleDepth.Normal))) return Error.FileMissingDependencies;
            return Error.Ok;
        }
        foreach (var shape in ParticleShapes.Values)
        {
            if (shape.Texture==null || shape.Texture.GetWidth()<=0 || !shape.Size.IsFinite() || shape.Size.X<=0) return Error.InvalidData;
            foreach (string blend in new[] { "add","subtract","mix" })
            foreach (var depth in new[] { ParticleDepth.Overlay,ParticleDepth.Forward,ParticleDepth.Normal,ParticleDepth.Backward })
                BuildPictureMaterial(shape.Texture,blend,shape.Linear,depth);
        }
        _particleGroups=new ParticleEffect?[groups,8]; _freeParticleGroups=new int[groups]; _particleGroupBanks=new int[groups]; _freeParticleCount=groups;
        ParticleEffects.EnsureCapacity(groups*8);
        for (int bank=0;bank<8;bank++)
        {
            int count=bankCapacities[bank]; _particleCapacities[bank]=count;
            if (count==0 || onDemand) continue;
            for (int group=0;group<groups;group++)
            {
                var node=new Node3D { Visible=false }; AddChild(node);
                var effect=new ParticleEffect { Node=node,Group=group,Particles=new Particle[count] }; _particleGroups[group,bank]=effect;
                for (int slot=0;slot<count;slot++)
                {
                    var sprite=new Sprite3D { Visible=false,Billboard=BaseMaterial3D.BillboardModeEnum.Enabled };
                    node.AddChild(sprite); _presentation?.PreparePresentationPose(sprite); effect.Particles[slot]=new Particle { Sprite=sprite }; PreparedParticleCount++;
                }
            }
        }
        for (int group=0;group<groups;group++) _freeParticleGroups[group]=groups-group-1;
        _particlesOnDemand=onDemand;
        return Error.Ok;
    }
    /// <summary>
    /// The material the scene draws a picture with: the picture's own texture and the blend of the engine's vocabulary
    /// ("mix", "add" or "subtract"). The scene's own particles draw their pictures with the same materials, so a picture
    /// drawn by the game and a picture drawn by a particle blend alike.
    /// </summary>
    /// <param name="texture">The picture to draw.</param>
    /// <param name="blend">The blend of the engine's vocabulary.</param>
    /// <param name="linear">Whether the picture is sampled smoothly.</param>
    public Material? PictureMaterial(Texture2D texture,string blend,bool linear=false)
    {
        if (texture==null || texture.GetWidth()<=0) return null;
        if (blend is not ("mix" or "add" or "subtract")) return null;
        return BuildPictureMaterial(texture,blend,linear,ParticleDepth.Normal);
    }
    /// <summary>The material a picture is drawn with in a blend and at a depth, made once and kept.</summary>
    private ShaderMaterial BuildPictureMaterial(Texture2D texture,string blend,bool linear,ParticleDepth depth)
    {
        if (_particleMaterials.TryGetValue((texture,blend,linear,depth),out var held)) return held;
        bool depthTest=depth!=ParticleDepth.Overlay;
        if (!_particleShaders.TryGetValue((blend,linear,depthTest),out var shader))
        {
            shader=new Shader { Code=Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial; render_mode unshaded,cull_disabled,depth_draw_never,"+(depthTest?"":"depth_test_disabled,")+(blend=="subtract"?"blend_sub":blend=="mix"?"blend_mix":"blend_add")+"; uniform sampler2D picture:source_color,repeat_disable,"+(linear||blend=="add"?"filter_linear":"filter_nearest")+"; "+(blend=="add"?AdditiveHighlightUniform:"")+"uniform float depth_bias=0.0; instance uniform float colour_peak=1.0; void vertex(){vec3 stretch=vec3(length(MODEL_MATRIX[0].xyz),length(MODEL_MATRIX[1].xyz),length(MODEL_MATRIX[2].xyz));vec3 right=INV_VIEW_MATRIX[0].xyz;vec3 up=INV_VIEW_MATRIX[1].xyz;float turn=atan(dot(MODEL_MATRIX[0].xyz,up),dot(MODEL_MATRIX[0].xyz,right));vec3 rolled=right*cos(turn)+up*sin(turn);vec3 rolledUp=up*cos(turn)-right*sin(turn);MODELVIEW_MATRIX=VIEW_MATRIX*mat4(vec4(rolled*stretch.x,0.0),vec4(rolledUp*stretch.y,0.0),vec4(INV_VIEW_MATRIX[2].xyz*stretch.z,0.0),MODEL_MATRIX[3]);POSITION=PROJECTION_MATRIX*MODELVIEW_MATRIX*vec4(VERTEX,1.0);vec4 anchor=MODELVIEW_MATRIX[3];anchor.z+=depth_bias;vec4 projected=PROJECTION_MATRIX*anchor;POSITION.z=projected.z/projected.w*POSITION.w;} void fragment(){vec4 c=texture(picture,UV);c.rgb=wol_in(c.rgb);c*=COLOR;c.rgb*=colour_peak;"+(blend=="add"?AdditiveHighlightFragment:"ALBEDO=c.rgb;")+"ALPHA=c.a;}") };
            _particleShaders.Add((blend,linear,depthTest),shader);
        }
        var material=new ShaderMaterial { Shader=shader,RenderPriority=depthTest?0:127 };
        if (blend=="add") material.SetShaderParameter(AdditiveHighlightParameter,_additiveHighlightGain);
        material.SetShaderParameter(ParticlePicture,texture);
        material.SetShaderParameter(ParticleDepthBias,depth==ParticleDepth.Forward?1f:depth==ParticleDepth.Backward?-1f:0f);
        _particleMaterials[(texture,blend,linear,depth)]=material;
        return material;
    }
    public Error ResetParticles(string? attachment=null, ParticleSpace space=ParticleSpace.Heading, string anchor="", float headingOffset=0, bool startOrigin=false)
    {
        if (space is not (ParticleSpace.Heading or ParticleSpace.Model or ParticleSpace.Anchor or ParticleSpace.Sprite) || !float.IsFinite(headingOffset) || space==ParticleSpace.Anchor && (attachment==null || anchor=="")) return Error.InvalidParameter;
        if (attachment!=null && !Actors.ContainsKey(attachment)) return Error.DoesNotExist;
        if (space==ParticleSpace.Anchor)
        {
            bool prepared=false;
            foreach (var rig in _rigBanks.Values) if (rig.Actor==attachment && rig.Anchors.ContainsKey(anchor)) { prepared=true; break; }
            if (!prepared) return Error.Unconfigured;
        }
        foreach (var bank in _particleBanks) bank.Reset();
        _particleBank=0; _particleAttachment=attachment; _particleSpace=space; _particleAnchor=anchor;
        _particleHeadingOffset=headingOffset; _particleStartOrigin=startOrigin; return Error.Ok;
    }
    public Error SelectParticleBank(int bank,int count,int delay,int emissionTicks)
    {
        if ((uint)bank>=8 || count<0 || count>_particleCapacities[bank] || delay<0 || emissionTicks<0) return Error.InvalidParameter;
        _particleBank=bank; var config=_particleBanks[bank];
        // Source bank selection overwrites emission controls, speed multiplier and
        // angle. Its position, shape, lifetime, color and physics setup persist.
        config.Count=count; config.Delay=delay; config.EmissionTicks=emissionTicks; config.SpeedScale=1; config.Angle=0;Array.Clear(config.ViewOffsets); return Error.Ok;
    }
    public Error StartParticles(string actor)
    {
        string attachment=_particleAttachment??actor;
        if (!Actors.ContainsKey(actor) || !Actors.TryGetValue(attachment,out var anchor)) return Error.DoesNotExist;
        if (_particleSpace==ParticleSpace.Anchor && (!Rigs.TryGetValue(attachment,out var selected) || !selected.Anchors.ContainsKey(_particleAnchor))) return Error.DoesNotExist;
        int banks=0;
        for (int bank=0;bank<8;bank++)
        {
            var config=_particleBanks[bank];
            if (config.Count==0) continue;
            if (config.Count<0 || config.Count>_particleCapacities[bank] || config.Delay<0 || config.EmissionTicks<0 || config.StartDelay<0 || config.EndDelay<1 || !config.Start.IsFinite() || !config.End.IsFinite() || !config.Gravity.IsFinite() || !config.Size.IsFinite() || !config.SizeDelta.IsFinite() || !config.Color.IsFinite() || !config.ColorDelta.IsFinite() || !float.IsFinite(config.Speed*config.SpeedScale) || !float.IsFinite(config.StartRange) || !float.IsFinite(config.EndRange) || !float.IsFinite(config.Angle) || !float.IsFinite(config.RotationSpeed) || !float.IsFinite(config.Alpha) || !float.IsFinite(config.FadeIn) || !float.IsFinite(config.FadeOut) || config.RangeMode is not ("random" or "circle" or "line")) return Error.InvalidData;
            if ((uint)config.Depth>(uint)ParticleDepth.Backward) return Error.InvalidData;
            if (!ParticleShapes.TryGetValue(config.Shape,out var shape) || !_particleMaterials.ContainsKey((shape.Texture,config.Blend,shape.Linear,config.Depth))) return Error.FileMissingDependencies;
            banks++;
        }
        if (banks==0) return Error.Ok;
        if (_freeParticleCount==0) return Error.OutOfMemory;
        int group=_freeParticleGroups[--_freeParticleCount]; _particleGroupBanks[group]=banks;
        for (int bank=0;bank<8;bank++)
        {
            var config=_particleBanks[bank]; if (config.Count==0) continue;
            var effect=ParticleGroup(group,bank,config.Count); var shape=ParticleShapes[config.Shape];
            effect.Owner=actor; effect.Texture=shape.Texture; effect.Linear=shape.Linear; effect.PixelSize=shape.Size.X/shape.Texture.GetWidth(); effect.Offset=shape.Offset;
            config.ViewOffsets.CopyTo(effect.ViewOffsets,0);effect.Attachment=attachment; effect.Space=_particleSpace; effect.Anchor=_particleAnchor;
            effect.HeadingOffset=_particleHeadingOffset; effect.StartOrigin=_particleStartOrigin;
            effect.Count=config.Count; effect.Age=0; effect.Delay=config.Delay; effect.EmissionTicks=config.EmissionTicks; effect.StartDelay=config.StartDelay; effect.EndDelay=config.EndDelay;
            effect.Blend=config.Blend; effect.RangeMode=config.RangeMode; effect.Prewarm=config.Prewarm; effect.RandomRotation=config.RandomRotation;
            effect.Start=config.Start; effect.End=config.End; effect.Gravity=Geometry.GlobalBasis*config.Gravity; effect.Size=config.Size; effect.SizeDelta=config.SizeDelta; effect.Color=config.Color; effect.ColorDelta=config.ColorDelta;
            effect.StartRange=config.StartRange; effect.EndRange=config.EndRange; effect.Speed=config.Speed*config.SpeedScale; effect.Rotation=config.Angle; effect.RotationSpeed=config.RotationSpeed; effect.Alpha=config.Alpha; effect.FadeIn=config.FadeIn; effect.FadeOut=config.FadeOut;
            effect.Node.GlobalTransform=Transform3D.Identity; effect.Node.Visible=!_particlesSuspended;
            var material=_particleMaterials[(shape.Texture,config.Blend,shape.Linear,config.Depth)];
            for (int slot=0;slot<effect.Count;slot++)
            {
                var particle=effect.Particles[slot]; var sprite=particle.Sprite!;
                particle.Age=-1; particle.Live=false; particle.ResetPose=true; particle.Velocity=Vector3.Zero;
                sprite.Visible=false; sprite.Texture=shape.Texture; sprite.PixelSize=effect.PixelSize; sprite.Offset=shape.Offset/effect.PixelSize;
                sprite.TextureFilter=shape.Linear||config.Blend=="add"?BaseMaterial3D.TextureFilterEnum.Linear:BaseMaterial3D.TextureFilterEnum.Nearest; sprite.MaterialOverride=material;
            }
            ParticleEffects.Add(effect);
        }
        return Error.Ok;
    }
    private ParticleEffect ParticleGroup(int group,int bank,int count)
    {
        var effect=_particleGroups[group,bank];
        if (!_particlesOnDemand) return effect!;
        if (effect==null) { var node=new Node3D { Visible=false }; AddChild(node); effect=_particleGroups[group,bank]=new ParticleEffect { Node=node,Group=group,Particles=[] }; }
        if (effect.Particles.Length>=count) return effect;
        var particles=new Particle[count]; Array.Copy(effect.Particles,particles,effect.Particles.Length);
        for (int slot=effect.Particles.Length;slot<count;slot++)
        {
            var sprite=new Sprite3D { Visible=false,Billboard=BaseMaterial3D.BillboardModeEnum.Enabled };
            effect.Node.AddChild(sprite); _presentation?.PreparePresentationPose(sprite); particles[slot]=new Particle { Sprite=sprite }; PreparedParticleCount++;
        }
        effect.Particles=particles; return effect;
    }
    public void StopParticles(string actor,bool immediate=false)
    {
        for (int index=ParticleEffects.Count-1;index>=0;index--)
        {
            var effect=ParticleEffects[index]; if (effect.Owner!=actor) continue;
            effect.EmissionTicks=0;
            if (immediate) { RetireParticleEffect(effect); ParticleEffects.RemoveAt(index); }
        }
    }
    private void RetireParticleEffect(ParticleEffect effect)
    {
        effect.Age=-1; effect.Node.Visible=false; effect.Owner="";
        for (int slot=0;slot<effect.Count;slot++)
        {
            var particle=effect.Particles[slot]; particle.Live=false; particle.Age=-1; particle.ResetPose=true; particle.Sprite!.Visible=false;
        }
        if (--_particleGroupBanks[effect.Group]==0) _freeParticleGroups[_freeParticleCount++]=effect.Group;
    }
}
