using Godot;
using System;
using System.Collections.Generic;
using System.Buffers.Binary;

namespace Wol.Engine.World;

public sealed class SpritePresentationState(FieldScene scene, string actor, AnimatedSprite3D sprite)
{
    public void FrameChanged() => scene.CharacterFrameChanged(actor);
    public void AnimationChanged()
    {
        if (!SelectingClip) { using var selected = sprite.Animation; Clip = selected.ToString(); }
        scene.CharacterFrameChanged(actor);
    }
    private static readonly StringName StripPhaseParameter="strip_phase";
    public string LastMarker = "";
    public bool DirectionMirror, SelectingClip;
    public bool TintBypass,WorldSpace,ScaleBeforeRotation;
    public int RepeatX=1,RenderPriority;
    public Vector3 StripOrigin;
    public double StripTravel;
    public float StripSpeed,StripWidth,StripCenter,StripQuantum;
    public void AdvanceStrip(double hz)
    {
        if(RepeatX==1)return;
        scene.Actors[actor].Position=StripOrigin;
        StripTravel-=StripSpeed/hz;
        if(Material!=null && StripWidth>0)Material.SetShaderParameter(StripPhaseParameter,StripQuantum>0?(float)(Math.Truncate(StripTravel/StripQuantum)%Math.Max(1,Math.Round(StripWidth/StripQuantum)))*StripQuantum:(float)(StripTravel%StripWidth));
    }

    public bool Visible=true;
    /// <summary>The game draws the picture itself (<see cref="FieldScene.SetCharacterScreenDrawn"/>): the node stays hidden.</summary>
    public bool ScreenDrawn;
    public ArrayMesh? MotionLineMesh;
    public MeshInstance3D? MotionLineDrawing;
    public StandardMaterial3D[] MotionLineMaterials=[];
    private byte[] _lineVertices=[];
    public float MotionLineSeconds,MotionLineReferenceHeight,MotionLineQuantum;
    /// <summary>When set, the line runs from this actor to that actor's position instead of back along the velocity.</summary>
    public string? MotionLineTarget;
    /// <summary>Draw the layer pictures of every frame that has them (see SpriteStyle.DrawLayers).</summary>
    public bool DrawLayers;
    /// <summary>A line replaces the sprite's own drawing.</summary>
    public bool MotionLineActive => MotionLineSeconds!=0 || MotionLineTarget!=null;
    public void PrepareMotionLine()
    {
        if(MotionLineMesh!=null)return;
        MotionLineMesh=new();_lineVertices=new byte[48];
        using var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new Vector3[4];arrays[(int)Mesh.ArrayType.Index]=new int[]{0,1,2,2,1,3};
        MotionLineMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,flags:Mesh.ArrayFormat.FlagUseDynamicUpdate);
        MotionLineDrawing=new(){Mesh=MotionLineMesh,Visible=false};scene.Geometry.AddChild(MotionLineDrawing);
        MotionLineDrawing.TopLevel=true;MotionLineDrawing.GlobalTransform=Transform3D.Identity;
        MotionLineMaterials=new StandardMaterial3D[3];
        for(int index=0;index<3;index++)MotionLineMaterials[index]=new(){ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,CullMode=BaseMaterial3D.CullModeEnum.Disabled,Transparency=BaseMaterial3D.TransparencyEnum.Alpha,DepthDrawMode=BaseMaterial3D.DepthDrawModeEnum.Disabled,BlendMode=index==1?BaseMaterial3D.BlendModeEnum.Add:index==2?BaseMaterial3D.BlendModeEnum.Sub:BaseMaterial3D.BlendModeEnum.Mix};
    }
    public void AdvanceMotionLine()
    {
        if(MotionLineDrawing==null)return;
        MotionLineDrawing.Visible=false;
        if(!MotionLineActive || !Visible || !scene.Actors[actor].Visible)return;
        var start=scene.Actors[actor].GlobalPosition;Vector3 end;
        if(MotionLineTarget!=null){if(!scene.Actors.TryGetValue(MotionLineTarget,out var target))return;end=target.GlobalPosition;}
        else
        {
            if(!scene.ActorMotion.TryGetValue(actor,out var motion))return;
            var velocity=motion.Local?motion.Velocity.Rotated(Vector3.Up,scene.ActorHeadings.GetValueOrDefault(actor)+motion.HeadingOffset):motion.Velocity;
            end=start-velocity*MotionLineSeconds;
        }
        if(MotionLineQuantum>0)for(int axis=0;axis<3;axis++){start[axis]=Mathf.Floor(start[axis]/MotionLineQuantum)*MotionLineQuantum;end[axis]=Mathf.Floor(end[axis]/MotionLineQuantum)*MotionLineQuantum;}
        var edge=end-start;float depth=-scene.Camera.ToLocal(start).Z;if(edge.LengthSquared()<.00000001f || depth<=scene.Camera.Near)return;
        float reference=MotionLineReferenceHeight>0?MotionLineReferenceHeight:scene.Camera.GetViewport().GetVisibleRect().Size.Y;
        float halfWidth=scene.Camera.Projection==Camera3D.ProjectionType.Perspective?depth/(scene.Camera.GetCameraProjection().Y.Y*reference):scene.Camera.Size/(2*reference);
        var side=edge.Cross(scene.Camera.GlobalPosition-start).Normalized()*halfWidth;
        for(int index=0;index<4;index++)
        {
            var point=(index>=2?end:start)+(index%2==0?side:-side);
            for(int axis=0;axis<3;axis++)BinaryPrimitives.WriteSingleLittleEndian(_lineVertices.AsSpan(index*12+axis*4,4),point[axis]);
        }
        MotionLineMesh!.SurfaceUpdateVertexRegion(0,0,_lineVertices);
        var material=MotionLineMaterials[Blend=="add"?1:Blend=="subtract"?2:0];material.AlbedoColor=scene.SpriteTints[actor].Value.Drawing;
        MotionLineDrawing.MaterialOverride=material;MotionLineDrawing.Visible=true;
        var low=start.Min(end)-side.Abs();var high=start.Max(end)+side.Abs();MotionLineDrawing.CustomAabb=new(low,high-low+Vector3.One*.0001f);
    }
    public string Clip = "";
    public string? IdleAnimation;
    public bool? TransformMirror;
    public string Blend = "mix";
    public float Angle;
    public float PresentedHeading;
    public Vector2 Tilt, Pivot;
    public Vector3 Scale=sprite.Scale;
    public ShaderMaterial? Material;
    public bool MirroredTransform => TransformMirror ?? DirectionMirror;
}
