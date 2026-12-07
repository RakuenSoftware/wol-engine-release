using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public delegate void ScreenDistortionCompletion(in PresentationReceipt receipt);

public partial class FieldScene
{
    private static readonly StringName WarpOffsetParameter="offset", WarpAmplitudeParameter="amplitude", WarpFrequencyParameter="frequency", WarpPhaseParameter="phase", WarpSizeParameter="display_size", WarpQuantumParameter="quantum", WarpPinnedParameter="pinned";
    private readonly Dictionary<Vector2I,ArrayMesh> _distortionMeshes=new();
    private struct DistortionWait
    {
        public PresentationReceipt Receipt;
        public ScreenDistortionCompletion Completed;
        public int Previous,Next;
    }
    private DistortionWait[] _distortionWaits=[];
    private int[] _freeDistortionWaits=[];
    private int _freeDistortionWaitCount,_distortionWaitHead=-1,_distortionWaitTail=-1;
    private readonly Dictionary<PresentationReceipt,int> _distortionWaitAddresses=new();
    private readonly Queue<(PresentationReceipt Receipt,ScreenDistortionCompletion Completed)> _distortionCompletions=new();
    private bool _notifyingDistortion;
    public int ScreenDistortionWaitCount=>_distortionWaitAddresses.Count;

    public void PrepareScreenDistortionWaits(int capacity)
    {
        if (capacity is <1 or >16384) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (_distortionWaits.Length>=capacity) return;
        if (_distortionWaitAddresses.Count!=0 || _distortionCompletions.Count!=0 || _notifyingDistortion) throw new InvalidOperationException("Prepare distortion receipts before starting events.");
        _distortionWaits=new DistortionWait[capacity]; _freeDistortionWaits=new int[capacity]; _freeDistortionWaitCount=capacity;
        for (int slot=0;slot<capacity;slot++) _freeDistortionWaits[slot]=capacity-slot-1;
        _distortionWaitAddresses.EnsureCapacity(capacity); _distortionCompletions.EnsureCapacity(capacity);
    }
    public Error PrepareScreenDistortion(Vector2I grid)
    {
        if (grid.X is <1 or >128 || grid.Y is <1 or >128) return Error.InvalidParameter;
        if (ScreenLayer==null) CreateScreenLayer();
        if (_distortionMeshes.ContainsKey(grid)) return Error.Ok;
        var vertices=new Vector3[(grid.X+1)*(grid.Y+1)]; var uv=new Vector2[vertices.Length]; var indices=new int[grid.X*grid.Y*6];
        for (int y=0;y<=grid.Y;y++) for (int x=0;x<=grid.X;x++)
        {
            int index=y*(grid.X+1)+x; var point=new Vector2((float)x/grid.X,(float)y/grid.Y); vertices[index]=new(point.X,point.Y,0); uv[index]=point;
        }
        for (int y=0;y<grid.Y;y++) for (int x=0;x<grid.X;x++)
        {
            int a=y*(grid.X+1)+x,index=(y*grid.X+x)*6;
            indices[index]=a; indices[index+1]=a+1; indices[index+2]=a+grid.X+1;
            indices[index+3]=a+1; indices[index+4]=a+grid.X+2; indices[index+5]=a+grid.X+1;
        }
        using var arrays=new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=vertices; arrays[(int)Mesh.ArrayType.TexUV]=uv; arrays[(int)Mesh.ArrayType.Index]=indices;
        var mesh=new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays); _distortionMeshes.Add(grid,mesh); return Error.Ok;
    }
    /// <summary>
    /// The screen twist's shader. Its grid is 64 by 64 cells on a square as wide as the frame and centred on it, the whole
    /// picture laid across the square (so, untwisted, a frame narrower than it is tall stretches). Each grid point moves
    /// toward the centre by half the cells it lies from the middle column (in y) or row (in x), the border keeping its
    /// edge, and then turns about the centre by the twist times its ring (the cells between it and the nearest edge)
    /// over 8; the picture's colour is multiplied by the gain. With a trail, the picture is the display as last shown
    /// outside the trail's rectangle, centred on the frame, so what the twist showed is twisted again there, as it was
    /// shown (the gain brightens only the picture).
    /// </summary>
    private const string ScreenTwistShader = "shader_type canvas_item;render_mode unshaded;"
        + "uniform sampler2D live:hint_screen_texture,repeat_disable,filter_linear;uniform sampler2D held:repeat_disable,filter_linear;uniform sampler2D shown:repeat_disable,filter_linear;"
        + "uniform vec2 trail;uniform bool holding;uniform vec2 frame=vec2(512.0,448.0);uniform vec2 display_size;uniform float turn;uniform float gain=1.0;varying vec2 source;"
        + "void vertex(){vec2 cell=round(UV*64.0);source=cell/64.0;float step=frame.x/64.0;vec2 point=cell*step-frame.x*0.5;"
        + "if(cell.x>0.0&&cell.x<64.0)point.x+=(cell.x<32.0?1.0:-1.0)*floor(abs(cell.y-32.0)*0.5)*step/8.0;"
        + "if(cell.y>0.0&&cell.y<64.0)point.y+=(cell.y<32.0?1.0:-1.0)*floor(abs(cell.x-32.0)*0.5)*step/8.0;"
        + "float ring=min(min(cell.x,64.0-cell.x),min(cell.y,64.0-cell.y));float angle=turn*ring*0.125;"
        + "point=vec2(point.x*cos(angle)-point.y*sin(angle),point.x*sin(angle)+point.y*cos(angle));"
        + "VERTEX=(point+frame*0.5)/frame*display_size;}"
        + "void fragment(){vec2 at=abs(source-0.5)*frame;"
        + "COLOR=vec4(trail.x>0.0&&!all(lessThan(at,trail*0.5))?texture(shown,source).rgb"
        + ":clamp((holding?texture(held,source):texture(live,source)).rgb*gain,0.0,1.0),1.0);}";
    private static readonly StringName TwistHoldingParameter="holding", TwistHeldParameter="held", TwistFrameParameter="frame", TwistTurnParameter="turn", TwistGainParameter="gain", TwistShownParameter="shown", TwistTrailParameter="trail";
    private Texture2Drd? _twistHeld;
    private Rid _twistHeldRd;
    private Texture2Drd? _twistShown;
    private Rid _twistShownRd;

    /// <summary>
    /// Shows the screen twist (the encounter swirl): the frame drawn through a 64 by 64 grid whose rings turn about the
    /// centre, more toward the middle, by <paramref name="turn"/> radians times their ring over 8 (clockwise on screen),
    /// brightened by <paramref name="gain"/> (1 as it is, saturating at white). <paramref name="frame"/> is the source
    /// frame's size in its own pixels, in which the grid's cells and turns are laid out. Held, it twists a copy of the
    /// display taken when it was first held (the picture before whatever is drawn next); otherwise it twists the frame as
    /// it is drawn. With a <paramref name="trail"/> (a square that wide in the frame's pixels, cut to the frame, centred
    /// on it; none at 0), it twists the display as last shown outside that square instead, so the twist trails its
    /// earlier frames there while the picture grows in from the middle (the encounter swirl's unwinding). It lies over the field and under the screen layer's other pictures, and stays
    /// until <see cref="StopScreenTwist"/>. A held copy or a trail needs a rendering device.
    /// </summary>
    public Error SetScreenTwist(Vector2 frame, float turn, float gain, bool held, float trail = 0f)
    {
        if (!frame.IsFinite() || frame.X <= 0 || frame.Y <= 0 || !float.IsFinite(turn) || !float.IsFinite(gain) || gain < 0
            || !float.IsFinite(trail) || trail < 0) return Error.InvalidParameter;
        if (ScreenLayer==null) CreateScreenLayer();
        var grid=new Vector2I(64,64);
        if (PrepareScreenDistortion(grid) is var prepared && prepared!=Error.Ok) return prepared;
        var material=(ShaderMaterial)ScreenTwist.Material;
        if (held && _twistHeld==null)
        {
            var device=RenderingServer.GetRenderingDevice();
            var shown=device==null ? default : RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid());
            if (device==null || !shown.IsValid) return Error.Unavailable;
            var format=device.TextureGetFormat(shown);
            _twistHeldRd=device.TextureCreate(new RDTextureFormat { Width=format.Width, Height=format.Height, Format=format.Format, TextureType=RenderingDevice.TextureType.Type2D,
                UsageBits=RenderingDevice.TextureUsageBits.SamplingBit|RenderingDevice.TextureUsageBits.CanCopyToBit }, new RDTextureView());
            device.TextureCopy(shown,_twistHeldRd,Vector3.Zero,Vector3.Zero,new Vector3(format.Width,format.Height,1),0,0,0,0);
            _twistHeld=new Texture2Drd { TextureRdRid=_twistHeldRd };
            material.SetShaderParameter(TwistHeldParameter,_twistHeld);
        }
        else if (!held) ReleaseTwistHeld();
        if (trail > 0)
        {
            // The display as last shown: the viewport's texture before this frame is drawn into it.
            var device=RenderingServer.GetRenderingDevice();
            var shown=device==null ? default : RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid());
            if (device==null || !shown.IsValid) return Error.Unavailable;
            var format=device.TextureGetFormat(shown);
            if (_twistShown!=null && (device.TextureGetFormat(_twistShownRd) is var kept) && (kept.Width!=format.Width || kept.Height!=format.Height || kept.Format!=format.Format)) ReleaseTwistShown();
            if (_twistShown==null)
            {
                _twistShownRd=device.TextureCreate(new RDTextureFormat { Width=format.Width, Height=format.Height, Format=format.Format, TextureType=RenderingDevice.TextureType.Type2D,
                    UsageBits=RenderingDevice.TextureUsageBits.SamplingBit|RenderingDevice.TextureUsageBits.CanCopyToBit }, new RDTextureView());
                _twistShown=new Texture2Drd { TextureRdRid=_twistShownRd };
                material.SetShaderParameter(TwistShownParameter,_twistShown);
            }
            device.TextureCopy(shown,_twistShownRd,Vector3.Zero,Vector3.Zero,new Vector3(format.Width,format.Height,1),0,0,0,0);
        }
        else ReleaseTwistShown();
        material.SetShaderParameter(TwistTrailParameter,new Vector2(Mathf.Min(trail,frame.X),Mathf.Min(trail,frame.Y)));
        material.SetShaderParameter(TwistHoldingParameter,held);
        material.SetShaderParameter(TwistFrameParameter,frame); material.SetShaderParameter(TwistTurnParameter,turn); material.SetShaderParameter(TwistGainParameter,gain);
        material.SetShaderParameter(WarpSizeParameter,GetViewport().GetVisibleRect().Size);
        ScreenTwist.Mesh=_distortionMeshes[grid]; ScreenTwist.Visible=true; return Error.Ok;
    }
    /// <summary>Takes the screen twist away and lets its held copy go.</summary>
    public void StopScreenTwist()
    {
        if (ScreenTwist!=null) ScreenTwist.Visible=false;
        ReleaseTwistHeld();
        ReleaseTwistShown();
    }
    public bool ScreenTwistShown => ScreenTwist is { Visible: true };

    /// <summary>The held picture: the copy, drawn over the display at the opacity.</summary>
    private const string ScreenHoldShader = "shader_type canvas_item;render_mode unshaded;uniform sampler2D held:repeat_disable,filter_linear;uniform float opacity;"
        + "void fragment(){COLOR=vec4(texture(held,SCREEN_UV).rgb,opacity);}";
    private static readonly StringName HoldOpacityParameter="opacity";
    private Texture2Drd? _holdCopy;
    private Rid _holdCopyRd;

    /// <summary>
    /// Shows the held picture: a copy of the display as last shown (the viewport's texture before this frame is drawn
    /// into it), taken when it is first held, drawn over the field at <paramref name="opacity"/> (0 to 1). A scene made to
    /// replace another holds on its first frame, so the copy is the picture the last scene left; lowering the opacity a
    /// tick at a time dissolves it into the new one. It lies over the screen twist, the screen layer's pictures and the
    /// dialogue, under the screen fade alone, and stays until <see cref="StopScreenHold"/>. It needs a rendering device.
    /// </summary>
    public Error SetScreenHold(float opacity)
    {
        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1) return Error.InvalidParameter;
        if (ScreenLayer==null) CreateScreenLayer();
        var material=(ShaderMaterial)ScreenHold.Material;
        if (_holdCopy==null)
        {
            var device=RenderingServer.GetRenderingDevice();
            var shown=device==null ? default : RenderingServer.TextureGetRdTexture(GetViewport().GetTexture().GetRid());
            if (device==null || !shown.IsValid) return Error.Unavailable;
            var format=device.TextureGetFormat(shown);
            _holdCopyRd=device.TextureCreate(new RDTextureFormat { Width=format.Width, Height=format.Height, Format=format.Format, TextureType=RenderingDevice.TextureType.Type2D,
                UsageBits=RenderingDevice.TextureUsageBits.SamplingBit|RenderingDevice.TextureUsageBits.CanCopyToBit }, new RDTextureView());
            device.TextureCopy(shown,_holdCopyRd,Vector3.Zero,Vector3.Zero,new Vector3(format.Width,format.Height,1),0,0,0,0);
            _holdCopy=new Texture2Drd { TextureRdRid=_holdCopyRd };
            material.SetShaderParameter(TwistHeldParameter,_holdCopy);
        }
        material.SetShaderParameter(HoldOpacityParameter,opacity);
        ScreenHold.Visible=true; return Error.Ok;
    }
    /// <summary>Takes the held picture away and lets its copy go.</summary>
    public void StopScreenHold()
    {
        if (ScreenHold!=null) { ScreenHold.Visible=false; ((ShaderMaterial)ScreenHold.Material).SetShaderParameter(TwistHeldParameter,default); }
        _holdCopy=null;
        if (_holdCopyRd.IsValid) RenderingServer.GetRenderingDevice()?.FreeRid(_holdCopyRd);
        _holdCopyRd=default;
    }
    public bool ScreenHoldShown => ScreenHold is { Visible: true };
    private void ReleaseTwistHeld()
    {
        if (_twistHeld==null) return;
        ((ShaderMaterial)ScreenTwist.Material).SetShaderParameter(TwistHeldParameter,default);
        _twistHeld=null;
        if (_twistHeldRd.IsValid) RenderingServer.GetRenderingDevice()?.FreeRid(_twistHeldRd);
        _twistHeldRd=default;
    }
    private void ReleaseTwistShown()
    {
        if (_twistShown==null) return;
        ((ShaderMaterial)ScreenTwist.Material).SetShaderParameter(TwistShownParameter,default);
        ((ShaderMaterial)ScreenTwist.Material).SetShaderParameter(TwistTrailParameter,Vector2.Zero);
        _twistShown=null;
        if (_twistShownRd.IsValid) RenderingServer.GetRenderingDevice()?.FreeRid(_twistShownRd);
        _twistShownRd=default;
    }
    public Error SetScreenDistortion(Vector2I grid,Vector2 amplitude,Vector2 frequency,Vector2 speed,int ticks)
    {
        if (!amplitude.IsFinite() || !frequency.IsFinite() || !speed.IsFinite() || ticks<0) return Error.InvalidParameter;
        if (!_distortionMeshes.TryGetValue(grid,out var mesh)) return Error.Unconfigured;
        ScreenWarp.Mesh=mesh; ScreenWarp.Visible=true;
        WarpJob=new() { Active=true,AmplitudeStart=WarpAmplitude,FrequencyStart=WarpFrequency,SpeedStart=WarpSpeed,
            AmplitudeEnd=amplitude,FrequencyEnd=frequency,SpeedEnd=speed,Tick=PresentationTick,Ticks=Math.Max(1,ticks) };
        return Error.Ok;
    }
    /// <summary>The distorted picture's whole displacement (fractions of the display, x right, y down; zero by default): every
    /// grid vertex moves by it besides the waves, so the picture stands shifted while the area it leaves keeps the undistorted
    /// frame. Kept until set again.</summary>
    public Error SetScreenDistortionOffset(Vector2 offset)
    {
        if (!offset.IsFinite()) return Error.InvalidParameter;
        if (ScreenLayer==null) CreateScreenLayer();
        ((ShaderMaterial)ScreenWarp.Material).SetShaderParameter(WarpOffsetParameter, offset); return Error.Ok;
    }
    /// <summary>Whole-pixel waves: each wave displacement is floored to a multiple of <paramref name="quantum"/> (fractions of
    /// the display per source pixel, x and y; 0 keeps that axis continuous) and the picture is sampled at whole texels (x
    /// quantum above 0); with <paramref name="pinned"/> the grid's border (left, right, top and bottom edges) takes no wave
    /// (the offset still moves it), so the distorted picture always covers the whole display. Kept until set again; (0, 0) and false restore the continuous wave.</summary>
    public Error SetScreenDistortionQuantum(Vector2 quantum, bool pinned)
    {
        if (!quantum.IsFinite() || quantum.X < 0 || quantum.Y < 0) return Error.InvalidParameter;
        if (ScreenLayer==null) CreateScreenLayer();
        var material=(ShaderMaterial)ScreenWarp.Material; material.SetShaderParameter(WarpQuantumParameter, quantum); material.SetShaderParameter(WarpPinnedParameter, pinned); return Error.Ok;
    }
    public (Vector2 Quantum, bool Pinned) ScreenDistortionQuantum => ScreenWarp?.Material is ShaderMaterial material ? (material.GetShaderParameter(WarpQuantumParameter).AsVector2(), material.GetShaderParameter(WarpPinnedParameter).AsBool()) : (Vector2.Zero, false);
    public Vector2 ScreenDistortionOffset => ScreenWarp?.Material is ShaderMaterial material ? material.GetShaderParameter(WarpOffsetParameter).AsVector2() : Vector2.Zero;
    /// <summary>Sets the distortion's wave phases (radians, x then y) at once; the speeds keep advancing them each tick.
    /// A caller whose source keeps its own phase words starts or resynchronises the wave with them.</summary>
    public Error SetScreenDistortionPhase(Vector2 phase)
    {
        if (!phase.IsFinite()) return Error.InvalidParameter;
        WarpPhase=new(Mathf.PosMod(phase.X,Mathf.Tau),Mathf.PosMod(phase.Y,Mathf.Tau)); return Error.Ok;
    }
    /// <summary>The wave as its caller computes it each frame: amplitude, frequency and phase (radians) take these values at
    /// once, the speed is zero and a running move ends (the next SetScreenDistortion or this call changes them again). The
    /// grid must be prepared; the distortion shows.</summary>
    public Error SetScreenDistortionWave(Vector2I grid,Vector2 amplitude,Vector2 frequency,Vector2 phase)
    {
        if (!amplitude.IsFinite() || !frequency.IsFinite() || !phase.IsFinite()) return Error.InvalidParameter;
        if (!_distortionMeshes.TryGetValue(grid,out var mesh)) return Error.Unconfigured;
        ScreenWarp.Mesh=mesh; ScreenWarp.Visible=true; WarpJob=default;
        WarpAmplitude=amplitude; WarpFrequency=frequency; WarpSpeed=Vector2.Zero;
        WarpPhase=new(Mathf.PosMod(phase.X,Mathf.Tau),Mathf.PosMod(phase.Y,Mathf.Tau)); return Error.Ok;
    }
    public Error StopScreenDistortion(int ticks=0,bool release=false)
    {
        if (ticks<0 || release && ticks>0) return Error.InvalidParameter;
        if (ScreenWarp==null) return Error.Ok;
        if (ticks==0)
        {
            ScreenWarp.Visible=false; WarpJob=default;
            if (release) ScreenWarp.Mesh=null;
            FinishScreenDistortionWaits();
        }
        else WarpJob=new() { Active=true,AmplitudeStart=WarpAmplitude,FrequencyStart=WarpFrequency,SpeedStart=WarpSpeed,Tick=PresentationTick,Ticks=ticks,Stop=true };
        return Error.Ok;
    }
    public Error WaitForScreenDistortion(in PresentationReceipt receipt,ScreenDistortionCompletion completed)
    {
        if (!receipt.Awaited || completed==null || _distortionWaitAddresses.ContainsKey(receipt)) return Error.InvalidParameter;
        if (_distortionWaitAddresses.Count+_distortionCompletions.Count>=_distortionWaits.Length) return Error.OutOfMemory;
        if (ScreenWarp==null || !ScreenWarp.Visible) { completed(receipt); return Error.Ok; }
        int slot=_freeDistortionWaits[--_freeDistortionWaitCount];
        _distortionWaits[slot]=new() { Receipt=receipt,Completed=completed,Previous=_distortionWaitTail,Next=-1 };
        if (_distortionWaitTail>=0) _distortionWaits[_distortionWaitTail].Next=slot; else _distortionWaitHead=slot;
        _distortionWaitTail=slot; _distortionWaitAddresses.Add(receipt,slot); return Error.Ok;
    }
    public bool CancelScreenDistortionWait(in PresentationReceipt receipt)
    {
        if (!_distortionWaitAddresses.Remove(receipt,out int slot)) return false;
        ref var wait=ref _distortionWaits[slot];
        if (wait.Previous>=0) _distortionWaits[wait.Previous].Next=wait.Next; else _distortionWaitHead=wait.Next;
        if (wait.Next>=0) _distortionWaits[wait.Next].Previous=wait.Previous; else _distortionWaitTail=wait.Previous;
        wait=default; _freeDistortionWaits[_freeDistortionWaitCount++]=slot; return true;
    }
    private void FinishScreenDistortionWaits()
    {
        if (_distortionWaitHead<0 && _distortionCompletions.Count==0) return;
        while (_distortionWaitHead>=0)
        {
            var wait=_distortionWaits[_distortionWaitHead]; CancelScreenDistortionWait(wait.Receipt); _distortionCompletions.Enqueue((wait.Receipt,wait.Completed));
        }
        if (_notifyingDistortion) return; _notifyingDistortion=true;
        try { while (_distortionCompletions.TryDequeue(out var item)) item.Completed(item.Receipt); }
        finally { _notifyingDistortion=false; }
    }
}
