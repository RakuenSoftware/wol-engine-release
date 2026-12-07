using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

/// <summary>What a geometry tint moves each colour toward as its weight rises: black (a darkening multiply), the
/// colour's own grey, the mean of its red, green and blue (a desaturation), or the colour itself (no visible change
/// while the weight clock still runs, so a later target continues from the current weight).</summary>
public enum GeometryTintTarget : byte { Black, Grey, Own }

/// <summary>The colour a geometry tint offset moves each material colour channel toward, before its offset: the channel
/// itself, half of it, a quarter of it (each truncated), the mean of the colour's three channels (truncated), or black
/// (black takes no offset).</summary>
public enum GeometryTintBase : byte { Own, Half, Quarter, Mean, Black }

/// <summary>A per-channel target: t = base(c) + offset (offsets in integer colour units, where <see cref="Unit"/> units are
/// the colour 1.0). While set it replaces the tint target for untextured material colours and gradient background bands:
/// each channel becomes clamp(t + trunc((c - t) * (32 - weight) / 32), 0, <see cref="Ceiling"/>) (<see cref="Apply"/>).
/// Textured materials keep their material colour; each texel instead moves in the tint's channel levels
/// (<see cref="GeometryTint.Retarget"/>) with the offsets scaled from 0..Ceiling to those levels (offset * levels /
/// (Ceiling + 1), truncated). Textured background layers keep the target's handling.</summary>
public readonly record struct GeometryTintOffset(GeometryTintBase Base,int Red,int Green,int Blue,int Unit=255,int Ceiling=255)
{
    public bool IsValid=>Unit>0 && Ceiling>=0 && Enum.IsDefined(Base);
    /// <summary>One channel of an integer colour <paramref name="red"/>/<paramref name="green"/>/<paramref name="blue"/>
    /// (selected by <paramref name="channel"/> 0..2) kept by <paramref name="keep"/> / 32.</summary>
    public int Apply(int red,int green,int blue,int channel,int keep)=>new PortableGeometryTintOffset((int)Base,Red,Green,Blue,Unit,Ceiling).Apply(red,green,blue,channel,keep);
}

/// <summary>A prepared geometry palette and its integer tint clock. Actors and UI keep their own materials. Each colour
/// c becomes t + (c - t) * (32 - weight) / 32 for its target t. Toward black the material colours are scaled; toward
/// grey every texel of a textured material is transformed on its own in a private copy of the texture (so other users
/// of the texture keep it), in integer channel levels (see Desaturate), and background colours in 8-bit integers with
/// the step truncated toward zero (see DesaturateColor: gradient band colours on the CPU, textured layers per texel in
/// their shader). Untextured materials keep their colour.</summary>
public sealed class GeometryTint((StandardMaterial3D Material,Color Color)[] materials,ShaderMaterial[] backgrounds)
{
    private static readonly StringName BackgroundGainParameter="geometry_tint_gain",BackgroundGreyParameter="geometry_tint_grey";
    private static readonly StringName[] GradientParameters=["top_color","middle_color","bottom_color"];
    private readonly Color[]?[] _gradients=Array.ConvertAll(backgrounds,material=>material.Shader?.Code.Contains("uniform vec4 top_color",StringComparison.Ordinal)==true?Array.ConvertAll(GradientParameters,name=>material.GetShaderParameter(name).AsColor()):null);
    public int Weight { get; private set; }
    /// <summary>The per-channel target material colours take while set (see GeometryTintOffset); null = the target's.</summary>
    public GeometryTintOffset? Offset { get; private set; }
    /// <summary>Set or clear the material colours' per-channel target; applies at the current weight.</summary>
    public void SetOffset(GeometryTintOffset? offset){Offset=offset;_appliedWeight=-1;Apply();}
    public GeometryTintTarget Target { get; private set; }
    public bool Active { get; private set; }
    private int _start,_end,_tick,_ticks,_appliedWeight=-1;
    private GeometryTintTarget _appliedTarget;
    private sealed class TexturePalette { public Texture2D Original=null!; public ImageTexture Working=null!; public Image Picture=null!; public byte[] Source=[],Scratch=[]; }
    private Dictionary<Texture2D,TexturePalette>? _palettes;
    private (StandardMaterial3D Material,TexturePalette Palette)[] _textured=[];

    /// <summary>Channel levels of the textured palette the grey target works in (256 for 8-bit channels).</summary>
    public int Levels { get; private set; }=256;
    /// <summary>Texel levels are packed fields, red lowest: a negative step is masked to its field, and the borrow sets
    /// the lowest bit of the next field (green after red, blue after green). See Desaturate.</summary>
    public bool PackedBorrow { get; private set; }
    public void Begin(int weight,int ticks,int now) => Begin(weight,ticks,now,Target,Levels,PackedBorrow);
    /// <summary>Ramp from the current weight to this one over the ticks; the target applies at once (one tint clock).</summary>
    public void Begin(int weight,int ticks,int now,GeometryTintTarget target,int levels,bool packedBorrow=false)
    {
        if(levels is <2 or >256 || packedBorrow && (levels & (levels-1))!=0)throw new ArgumentOutOfRangeException(nameof(levels));
        if(levels!=Levels || packedBorrow!=PackedBorrow)_appliedWeight=-1;
        _start=Weight;_end=weight;_ticks=ticks;_tick=now;Target=target;Levels=levels;PackedBorrow=packedBorrow;Active=true;Advance(now);
    }
    public void Advance(int now)
    {
        if(!Active)return;
        int remaining=Math.Max(0,_ticks-(now-_tick+1));
        int fraction=_ticks==0?0:checked((int)((long)remaining*32/_ticks));
        Weight=_end-(_end-_start)*fraction/32;Active=remaining>0;
        Apply();
    }

    private void Apply()
    {
        if(Weight==_appliedWeight && Target==_appliedTarget)return;
        _appliedWeight=Weight;_appliedTarget=Target;
        float gain=Target==GeometryTintTarget.Own?1:1-Weight/32f;
        bool grey=Target==GeometryTintTarget.Grey,texels=(grey || Offset!=null) && Weight!=0;
        if(texels)PreparePalettes();
        foreach(var entry in materials)
        {
            if(Offset is { } offset)
            {
                if(entry.Material.AlbedoTexture!=null){entry.Material.AlbedoColor=entry.Color;continue;}
                entry.Material.AlbedoColor=OffsetColor(entry.Color,offset,32-Weight) with { A=entry.Material.AlbedoColor.A };
                continue;
            }
            float scale=grey?1:gain;
            entry.Material.AlbedoColor=new(entry.Color.R*scale,entry.Color.G*scale,entry.Color.B*scale,entry.Material.AlbedoColor.A);
        }
        foreach(var (material,palette) in _textured)material.AlbedoTexture=texels?palette.Working:palette.Original;
        if(texels && _palettes!=null)foreach(var palette in _palettes.Values)Retarget(palette,32-Weight,Levels,PackedBorrow,Offset);
        for(int index=0;index<backgrounds.Length;index++)
        {
            var background=backgrounds[index];
            if(_gradients[index] is { } bands)
            {
                for(int band=0;band<3;band++)background.SetShaderParameter(GradientParameters[band],Offset is { } offset?OffsetColor(bands[band],offset,32-Weight):grey?DesaturateColor(bands[band],32-Weight):bands[band]);
                background.SetShaderParameter(BackgroundGainParameter,grey || Offset!=null?1f:gain);background.SetShaderParameter(BackgroundGreyParameter,false);
            }
            else{background.SetShaderParameter(BackgroundGainParameter,gain);background.SetShaderParameter(BackgroundGreyParameter,grey);}
        }
    }

    private void PreparePalettes()
    {
        if(_palettes!=null)return;
        _palettes=new();var textured=new List<(StandardMaterial3D,TexturePalette)>();
        foreach(var (material,_) in materials)
        {
            if(material.AlbedoTexture is not { } texture)continue;
            if(!_palettes.TryGetValue(texture,out var palette))
            {
                var picture=texture.GetImage();if(picture==null)continue;
                if(picture.IsCompressed())picture.Decompress();
                if(picture.GetFormat()!=Image.Format.Rgba8)picture.Convert(Image.Format.Rgba8);
                var source=picture.GetData();
                palette=new(){Original=texture,Picture=picture,Source=source,Scratch=(byte[])source.Clone(),Working=ImageTexture.CreateFromImage(picture)};
                _palettes.Add(texture,palette);
            }
            textured.Add((material,palette));
        }
        _textured=textured.ToArray();
    }

    /// <summary>Per texel toward its grey: <see cref="Retarget"/> with the mean base and no offsets.</summary>
    public static void Desaturate(ReadOnlySpan<byte> source,Span<byte> target,int keep,int levels=256,bool packedBorrow=false)=>Retarget(source,target,keep,levels,packedBorrow,GeometryTintBase.Mean,0,0,0);

    /// <summary>Per texel: each channel c (0..255) is read as level q = round(c * (levels - 1) / 255); the target is
    /// t = clamp(base(q) + offset, 0, levels - 1) per channel (base: q, floor(q / 2), floor(q / 4), floor((qr + qg + qb) / 3),
    /// or 0 for black, which takes no offset; offsets in levels); the level becomes t + floor((q - t) * keep / 32) and is
    /// written back as floor(level * 255 / (levels - 1)). With packed borrow (levels a power of two, the channels packed
    /// red lowest in a signed 16-bit word of log2(levels)-bit fields) a target is formed at its field and read back as a
    /// signed 16-bit value before the clamp (with 32 levels a blue target of 32..63 reads negative and becomes 0, one of
    /// -64..-33 wraps up by 64), and a negative step is masked to the field (t + (step mod levels), kept within the field)
    /// and sets the lowest bit of the next field: the red borrow sets green's, the green borrow blue's; a black-base texel
    /// whose fields all come out 0 takes red level 1 (the packed word never becomes the transparent 0). Fully transparent
    /// texels and alpha are unchanged.</summary>
    public static void Retarget(ReadOnlySpan<byte> source,Span<byte> target,int keep,int levels,bool packedBorrow,GeometryTintBase baseColor,int red,int green,int blue)
    {
        if(source.Length!=target.Length || source.Length%4!=0 || (uint)keep>32 || levels is <2 or >256 || packedBorrow && (levels&(levels-1))!=0 || !Enum.IsDefined(baseColor))throw new ArgumentException("Invalid texel tint input.");
        int top=levels-1,bits=System.Numerics.BitOperations.Log2((uint)levels);Span<int> level=stackalloc int[3];Span<int> offsets=stackalloc int[3];
        offsets[0]=red;offsets[1]=green;offsets[2]=blue;
        for(int index=0;index<source.Length;index+=4)
        {
            target[index+3]=source[index+3];
            if(source[index+3]==0){target[index]=source[index];target[index+1]=source[index+1];target[index+2]=source[index+2];continue;}
            for(int channel=0;channel<3;channel++)level[channel]=(source[index+channel]*top+127)/255;
            int mean=(level[0]+level[1]+level[2])/3;bool borrow=false;
            for(int channel=0;channel<3;channel++)
            {
                int q=level[channel],goal=baseColor switch
                {
                    GeometryTintBase.Own=>q+offsets[channel],
                    GeometryTintBase.Half=>(q>>1)+offsets[channel],
                    GeometryTintBase.Quarter=>(q>>2)+offsets[channel],
                    GeometryTintBase.Mean=>mean+offsets[channel],
                    _=>0,
                };
                if(packedBorrow){short word=(short)(goal<<(channel*bits));goal=word<0?0:Math.Min(word>>(channel*bits),top);}
                else goal=Math.Clamp(goal,0,top);
                int step=(int)Math.Floor((q-goal)*keep/32.0),result;
                if(packedBorrow){result=(goal+(step&top))&top;if(borrow)result|=1;borrow=step<0;}
                else result=goal+step;
                target[index+channel]=(byte)(result*255/top);
            }
            if(packedBorrow && baseColor==GeometryTintBase.Black && target[index]==0 && target[index+1]==0 && target[index+2]==0)target[index]=(byte)(255/top);
        }
    }

    /// <summary>A colour (0..1 channels) toward an offset target in the offset's units (<see cref="GeometryTintOffset.Apply"/>).</summary>
    public static Color OffsetColor(Color color,GeometryTintOffset offset,int keep)
    {
        int unit=offset.Unit,red=(int)Math.Round(color.R*unit),green=(int)Math.Round(color.G*unit),blue=(int)Math.Round(color.B*unit);
        return new(offset.Apply(red,green,blue,0,keep)/(float)unit,offset.Apply(red,green,blue,1,keep)/(float)unit,offset.Apply(red,green,blue,2,keep)/(float)unit,color.A);
    }

    /// <summary>An 8-bit colour toward its grey: g = (r + g + b) / 3, c' = g + trunc((c - g) * keep / 32).</summary>
    public static Color DesaturateColor(Color color,int keep)
    {
        int red=(int)Math.Round(Math.Clamp(color.R,0,1)*255),green=(int)Math.Round(Math.Clamp(color.G,0,1)*255),blue=(int)Math.Round(Math.Clamp(color.B,0,1)*255);
        int grey=(red+green+blue)/3;
        int Channel(int value)=>grey+(value-grey)*keep/32;
        return new(Channel(red)/255f,Channel(green)/255f,Channel(blue)/255f,color.A);
    }

    private static void Retarget(TexturePalette palette,int keep,int levels,bool packedBorrow,GeometryTintOffset? offset)
    {
        if(offset is { } o)Retarget(palette.Source,palette.Scratch,keep,levels,packedBorrow,o.Base,o.Red*levels/(o.Ceiling+1),o.Green*levels/(o.Ceiling+1),o.Blue*levels/(o.Ceiling+1));
        else Desaturate(palette.Source,palette.Scratch,keep,levels,packedBorrow);
        palette.Picture.SetData(palette.Picture.GetWidth(),palette.Picture.GetHeight(),palette.Picture.HasMipmaps(),Image.Format.Rgba8,palette.Scratch);
        palette.Working.Update(palette.Picture);
    }
}
