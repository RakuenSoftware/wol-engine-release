using System;
using Godot;

namespace Wol.Engine.World;

/// <summary>A model's actual drawing, material instances and appearance registers.</summary>
public partial class ModelInstance : MeshInstance3D
{
    public SpriteColor Tint { get; private set; } = SpriteColor.White;
    public bool Mirrored { get; private set; }
    public Vector3 Angles { get; internal set; }
    public Vector3 DrawingScale { get; private set; }=Vector3.One;
    public bool ScaleBeforeRotation { get; private set; }=true;
    internal StandardMaterial3D[] AppearanceMaterials = [];
    private Color[] _materialColors = [];
    internal bool AppearancePrepared;
    private SpriteStyle? _motion;
    private int _motionRemaining, _motionPeriod, _motionNext;
    /// <summary>Source steps still pending in the current bounded appearance motion.</summary>
    public int MotionRemaining => _motionRemaining;

    /// <summary>Apply <paramref name="step"/> once per <paramref name="period"/> actor ticks, <paramref name="steps"/> times, starting on the next actor tick.</summary>
    public Error StartMotion(SpriteStyle step, int steps, int period, int actorTick)
    {
        if (!AppearancePrepared || !step.IsValid || steps < 1 || period < 1) return Error.InvalidData;
        _motion=step;_motionRemaining=steps;_motionPeriod=period;_motionNext=checked(actorTick+1);return Error.Ok;
    }
    public void StopMotion() { _motion=null;_motionRemaining=0; }
    internal void AdvanceMotion(int actorTick)
    {
        if (_motionRemaining==0 || actorTick<_motionNext) return;
        if (ApplyStyle(_motion!)!=Error.Ok) throw new InvalidOperationException("Prepared model motion became invalid.");
        _motionRemaining--;_motionNext=checked(actorTick+_motionPeriod);
    }

    private Vector2 _texturePeriod,_textureOffset;
    private Vector2[] _textureMinimum=[],_textureMaximum=[];
    private Vector3[] _textureBase=[],_texturePending=[];
    // Per-vertex wrapping: each surface's source coordinates, its attribute bytes, and where the coordinates sit in them.
    private Vector2[][] _textureSource=[];
    private byte[][] _textureAttributes=[];
    private int[] _textureStride=[],_textureAt=[];
    private bool[] _textureVertexWrap=[],_textureRewrite=[];
    public Vector2 TextureOffset=>_textureOffset;

    /// <summary>
    /// Make the texture coordinates of this instance's mesh periodic with <paramref name="period"/> (one texture page), for
    /// <see cref="TranslateTextureCoordinates"/>. The mesh is taken as this instance's own: when a translation carries a
    /// surface across a page seam, its vertex coordinates are rewritten in place.
    /// </summary>
    public Error PrepareTextureCoordinates(Vector2 period)
    {
        if(!AppearancePrepared || !period.IsFinite() || period.X<=0 || period.Y<=0 || _texturePeriod!=Vector2.Zero)return Error.InvalidParameter;
        int count=Mesh.GetSurfaceCount();_textureMinimum=new Vector2[count];_textureMaximum=new Vector2[count];_textureBase=new Vector3[count];_texturePending=new Vector3[count];
        _textureSource=new Vector2[count][];_textureAttributes=new byte[count][];_textureStride=new int[count];_textureAt=new int[count];_textureVertexWrap=new bool[count];_textureRewrite=new bool[count];
        for(int surface=0;surface<count;surface++)
        {
            using var arrays=Mesh.SurfaceGetArrays(surface);var coordinates=arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var low=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var high=-low;
            foreach(var uv in coordinates){if(!uv.IsFinite())return Error.InvalidData;low=low.Min(uv);high=high.Max(uv);}
            if(coordinates.Length==0 || high.X-low.X>=period.X || high.Y-low.Y>=period.Y)return Error.Unavailable;
            _textureMinimum[surface]=low;_textureMaximum[surface]=high;_textureBase[surface]=AppearanceMaterials[surface].Uv1Offset;_textureSource[surface]=coordinates;
            // Vertex rewriting needs the coordinates as plain floats in an ArrayMesh's attribute stream; without that a
            // seam stays refused (TranslateTextureCoordinates).
            if(Mesh is not ArrayMesh own || (own.SurfaceGetFormat(surface)&Mesh.ArrayFormat.FlagCompressAttributes)!=0)continue;
            var format=(RenderingServer.ArrayFormat)(long)own.SurfaceGetFormat(surface);
            int stride=(int)RenderingServer.MeshSurfaceGetFormatAttributeStride(format,coordinates.Length),at=(int)RenderingServer.MeshSurfaceGetFormatOffset(format,coordinates.Length,(int)Mesh.ArrayType.TexUV);
            using var stored=RenderingServer.MeshGetSurface(own.GetRid(),surface);var attributes=stored["attribute_data"].AsByteArray();
            if(stride<8 || at<0 || at+8>stride || attributes.Length!=stride*coordinates.Length)continue;
            _textureAttributes[surface]=attributes;_textureStride[surface]=stride;_textureAt[surface]=at;
        }
        _texturePeriod=period;return Error.Ok;
    }

    /// <summary>
    /// Translate each prepared texture page in place. A surface that stays within one page moves by its material's UV
    /// offset; one carried across a page seam has each vertex's coordinates wrapped into the page on their own, as the
    /// PlayStation wraps a primitive's u/v bytes, so a primitive across the seam draws as the console draws it (never by
    /// fragment wrapping or a stretched tile).
    /// </summary>
    public Error TranslateTextureCoordinates(Vector2 delta)
    {
        if(_texturePeriod==Vector2.Zero)return Error.Unconfigured;
        if(!delta.IsFinite())return Error.InvalidParameter;
        var offset=(_textureOffset+delta).PosMod(_texturePeriod);
        for(int surface=0;surface<_textureMinimum.Length;surface++)
        {
            var low=(_textureMinimum[surface]+offset)/_texturePeriod;var high=(_textureMaximum[surface]+offset)/_texturePeriod;
            var wrap=new Vector2(Mathf.Floor(low.X),Mathf.Floor(low.Y));
            _textureRewrite[surface]=_textureVertexWrap[surface] || wrap.X!=Mathf.Floor(high.X) || wrap.Y!=Mathf.Floor(high.Y);
            if(_textureRewrite[surface]){if(_textureAttributes[surface]==null)return Error.Unavailable;continue;}
            var shift=offset-wrap*_texturePeriod;_texturePending[surface]=_textureBase[surface]+new Vector3(shift.X,shift.Y,0);
        }
        _textureOffset=offset;
        for(int surface=0;surface<_texturePending.Length;surface++)
        {
            if(!_textureRewrite[surface]){AppearanceMaterials[surface].Uv1Offset=_texturePending[surface];continue;}
            // Once rewritten, the surface keeps per-vertex coordinates (exact at every offset) and its material's own offset.
            _textureVertexWrap[surface]=true;AppearanceMaterials[surface].Uv1Offset=_textureBase[surface];
            var source=_textureSource[surface];var attributes=_textureAttributes[surface];int stride=_textureStride[surface],at=_textureAt[surface];
            for(int vertex=0;vertex<source.Length;vertex++)
            {
                var uv=(source[vertex]+offset).PosMod(_texturePeriod);var place=attributes.AsSpan(vertex*stride+at);
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(place,uv.X);System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(place[4..],uv.Y);
            }
            ((ArrayMesh)Mesh).SurfaceUpdateAttributeRegion(surface,0,new ReadOnlySpan<byte>(attributes));
        }
        return Error.Ok;
    }

    /// <summary>Whether each surface of the model is hidden, and the material it drew with before it was hidden.</summary>
    private bool[] _surfaceHidden = [];
    private Material?[] _surfaceMaterials = [];

    /// <summary>
    /// Shows one surface of the model, or hides it. A hidden surface is drawn with a material that shows nothing, so
    /// it takes no light and casts no shadow; the material it drew with is kept and put back when it is shown again.
    /// </summary>
    /// <param name="surface">The surface of the model.</param>
    /// <param name="visible">Whether the surface is shown.</param>
    public Error SetSurfaceVisible(int surface, bool visible)
    {
        int count = Mesh?.GetSurfaceCount() ?? 0;
        if (surface < 0 || surface >= count) return Error.DoesNotExist;
        if (_surfaceHidden.Length != count) { _surfaceHidden = new bool[count]; _surfaceMaterials = new Material?[count]; }
        if (_surfaceHidden[surface] == !visible) return Error.Ok;
        if (visible)
        {
            _surfaceHidden[surface] = false;
            SetSurfaceOverrideMaterial(surface, _surfaceMaterials[surface]);
            _surfaceMaterials[surface] = null;
        }
        else
        {
            _surfaceHidden[surface] = true;
            _surfaceMaterials[surface] = GetSurfaceOverrideMaterial(surface);
            SetSurfaceOverrideMaterial(surface, HiddenSurface);
        }
        return Error.Ok;
    }

    /// <summary>The material a hidden surface is drawn with: it shows nothing, so the surface is not drawn at all.</summary>
    private static StandardMaterial3D HiddenSurface { get; } = new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
        AlphaScissorThreshold = .5f,
        AlbedoColor = new(1, 1, 1, 0),
    };

    internal Error PrepareAppearance()
    {
        if (AppearancePrepared) return Error.Ok;
        int count = Mesh?.GetSurfaceCount() ?? 0;
        for (int index = 0; index < count; index++)
            if (GetActiveMaterial(index) is not StandardMaterial3D) return Error.Unavailable;
        AppearanceMaterials = new StandardMaterial3D[count]; _materialColors = new Color[count];
        for (int index = 0; index < count; index++)
        {
            var material = (StandardMaterial3D)GetActiveMaterial(index).Duplicate();
            SetSurfaceOverrideMaterial(index, material); AppearanceMaterials[index] = material; _materialColors[index] = material.AlbedoColor;
        }
        RotationOrder = EulerOrder.Xyz; Angles = Rotation; DrawingScale=Scale; AppearancePrepared = true; return Error.Ok;
    }

    public Error ApplyStyle(SpriteStyle style, bool? sourceMirror = null, Vector3? sourceScale = null, Vector3? sourceAngles = null)
    {
        if (!AppearancePrepared) return Error.Unconfigured;
        if (!style.IsValid || style.AlignVelocity || style.FacingFromHeading) return Error.InvalidData;
        bool mirrored = sourceMirror ?? style.TransformMirror ?? Mirrored;
        float sign = style.MirrorAngle && mirrored ? -1 : 1;
        Vector3 scale = sourceScale ?? DrawingScale, angles = sourceAngles ?? Angles;
        if (style.Scale is { } uniform) scale = Vector3.One * uniform;
        scale += new Vector3(style.ScaleXDelta ?? 0, style.ScaleYDelta ?? 0, style.ScaleZDelta ?? 0);
        angles.X = (style.AngleX is { } x ? x * sign : angles.X) + (style.AngleXDelta ?? 0) * sign;
        angles.Y = (style.AngleY is { } y ? y * sign : angles.Y) + (style.AngleYDelta ?? 0) * sign;
        angles.Z = (style.Angle is { } z ? z * sign : angles.Z) + (style.AngleDelta ?? 0) * sign;
        var tint = style.Color ?? Tint;
        double red = style.Red ?? tint.Red, green = style.Green ?? tint.Green, blue = style.Blue ?? tint.Blue, alpha = style.Opacity ?? tint.Alpha;
        if (style.ColorDelta is { } delta)
        {
            red = Math.Clamp(red + delta.Red, style.Minimum, style.Maximum); green = Math.Clamp(green + delta.Green, style.Minimum, style.Maximum);
            blue = Math.Clamp(blue + delta.Blue, style.Minimum, style.Maximum); alpha = Math.Clamp(alpha + delta.Alpha, style.Minimum, style.Maximum);
        }
        if (!scale.IsFinite() || !angles.IsFinite() || !float.IsFinite((float)red) || !float.IsFinite((float)green) || !float.IsFinite((float)blue) || !float.IsFinite((float)alpha)) return Error.InvalidData;
        Mirrored = mirrored; DrawingScale=scale; Angles = angles; ScaleBeforeRotation=style.ScaleBeforeRotation??ScaleBeforeRotation;
        var rotation=Basis.FromEuler(angles,EulerOrder.Xyz);Basis=ScaleBeforeRotation?rotation.ScaledLocal(scale):rotation.Scaled(scale);Tint = new(red, green, blue, alpha);
        // Geometry-only steps (scale/rotation motion) leave the material instances untouched.
        if (style.Color.HasValue || style.ColorDelta.HasValue || style.Red.HasValue || style.Green.HasValue || style.Blue.HasValue || style.Opacity.HasValue || style.Blend!=null)
        for (int index = 0; index < AppearanceMaterials.Length; index++)
        {
            var material = AppearanceMaterials[index]; material.AlbedoColor = _materialColors[index] * Tint.Drawing;
            if (style.Blend is { } blend)
            {
                material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                material.DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled;
                material.BlendMode = blend switch { "add" => BaseMaterial3D.BlendModeEnum.Add, "subtract" => BaseMaterial3D.BlendModeEnum.Sub, _ => BaseMaterial3D.BlendModeEnum.Mix };
            }
        }
        return Error.Ok;
    }
}
