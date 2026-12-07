using Godot;
using System;
using System.Text.Json;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public sealed class SpriteStyle
{
    public Vector2? Pivot;
    public int? PivotFromDrawingAnchor;
    public string? FacingFromActor, ScaleFromActor, AngleFromActor, Blend;
    /// <summary>Take the drawing order from this actor every rendered frame (see FieldScene.SetSpriteDepthSource); empty restores the sprite's own.</summary>
    public string? DepthFromActor;
    /// <summary>Draw a line from the actor to this actor in place of the sprite (see SpritePresentationState.MotionLineTarget); empty removes it.</summary>
    public string? MotionLineToActor;
    /// <summary>While set, every frame that has layer pictures draws them, as the samples of a layered animation do.</summary>
    public bool? DrawLayers;
    public bool FacingFromHeading, MirrorAngle, AlignVelocity, AlignVelocity3D;
    public bool? WorldSpace,ScaleBeforeRotation;
    public int? RepeatX, RenderPriority;
    public float? StripSpeed,StripQuantum,MotionLineSeconds,MotionLineReferenceHeight,MotionLineQuantum;
    public bool? TransformMirror, TintBypass;
    public SpriteColor? Color, ColorDelta;
    public double? Red, Green, Blue, Opacity;
    /// <summary>Secondary tint channels: the colour of a drawing's lower clip part and of its secondary-tint layers.</summary>
    public double? SecondRed, SecondGreen, SecondBlue;
    public double Minimum, Maximum = 1;
    public float? Scale, ScaleXDelta, ScaleYDelta, ScaleZDelta, Angle, AngleDelta, AngleX, AngleXDelta, AngleY, AngleYDelta;

    public bool IsValid
    {
        get
        {
            if(StripQuantum is { } stripQuantum && (!float.IsFinite(stripQuantum) || stripQuantum<0))return false;
            if(MotionLineQuantum is { } quantum && (!float.IsFinite(quantum) || quantum<0))return false;
            if(MotionLineSeconds is { } duration && (!float.IsFinite(duration) || duration<0) || MotionLineReferenceHeight is { } height && (!float.IsFinite(height) || height<=0))return false;
            if (RepeatX is < 1 or > 64 || RenderPriority is < -128 or > 127 || StripSpeed is { } speed && !float.IsFinite(speed)) return false;
            if (Blend != null && Blend is not ("mix" or "add" or "subtract") || !double.IsFinite(Minimum) || !double.IsFinite(Maximum) || Minimum > Maximum) return false;
            if (Blue is { } valueBlue && (!double.IsFinite(valueBlue) || !float.IsFinite((float)valueBlue))) return false;
            if (Green is { } valueGreen && (!double.IsFinite(valueGreen) || !float.IsFinite((float)valueGreen))) return false;
            if (Opacity is { } valueOpacity && (!double.IsFinite(valueOpacity) || !float.IsFinite((float)valueOpacity))) return false;
            if (Red is { } valueRed && (!double.IsFinite(valueRed) || !float.IsFinite((float)valueRed))) return false;
            if (!FiniteChannel(SecondRed) || !FiniteChannel(SecondGreen) || !FiniteChannel(SecondBlue)) return false;
            if (Angle is { } valueAngle && !float.IsFinite(valueAngle)) return false;
            if (AngleDelta is { } valueAngleDelta && !float.IsFinite(valueAngleDelta)) return false;
            if (AngleX is { } valueAngleX && !float.IsFinite(valueAngleX)) return false;
            if (AngleXDelta is { } valueAngleXDelta && !float.IsFinite(valueAngleXDelta)) return false;
            if (AngleY is { } valueAngleY && !float.IsFinite(valueAngleY)) return false;
            if (AngleYDelta is { } valueAngleYDelta && !float.IsFinite(valueAngleYDelta)) return false;
            if (Scale is { } valueScale && !float.IsFinite(valueScale)) return false;
            if (ScaleXDelta is { } valueScaleXDelta && !float.IsFinite(valueScaleXDelta)) return false;
            if (ScaleYDelta is { } valueScaleYDelta && !float.IsFinite(valueScaleYDelta)) return false;
            if (ScaleZDelta is { } valueScaleZDelta && !float.IsFinite(valueScaleZDelta)) return false;
            if (Color is { } valueColor && (!double.IsFinite(valueColor.Red) || !double.IsFinite(valueColor.Green) || !double.IsFinite(valueColor.Blue) || !double.IsFinite(valueColor.Alpha))) return false;
            if(Pivot is { } pivot && !pivot.IsFinite() || PivotFromDrawingAnchor is <0)return false;
            if (ColorDelta is { } valueColorDelta && (!double.IsFinite(valueColorDelta.Red) || !double.IsFinite(valueColorDelta.Green) || !double.IsFinite(valueColorDelta.Blue) || !double.IsFinite(valueColorDelta.Alpha))) return false;
            return true;
        }
    }

    private static bool FiniteChannel(double? value) => value is not { } channel || double.IsFinite(channel) && float.IsFinite((float)channel);

    /// <summary>Integer arguments may arrive as whole floating-point numbers (Godot containers re-serialized as JSON).</summary>
    private static int Whole(JsonElement value)
    {
        if (value.TryGetInt32(out int integer)) return integer;
        double number = value.GetDouble();
        if (number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue) throw new FormatException("A sprite style integer is not whole.");
        return (int)number;
    }

    public static SpriteStyle Load(JsonElement args)
    {
        var style=new SpriteStyle();
        foreach (var property in args.EnumerateObject())
        {
            var value=property.Value;
            switch (property.Name)
            {
                case "actor": break;
                case "motion_line_quantum":style.MotionLineQuantum=value.GetSingle();break;
                case "motion_line_seconds":style.MotionLineSeconds=value.GetSingle();break;
                case "motion_line_reference_height":style.MotionLineReferenceHeight=value.GetSingle();break;
                case "scale_before_rotation":style.ScaleBeforeRotation=value.GetBoolean();break;
                case "world_space":style.WorldSpace=value.GetBoolean();break;
                case "repeat_x":style.RepeatX=Whole(value);break;
                case "strip_quantum":style.StripQuantum=value.GetSingle();break;
                case "strip_speed":style.StripSpeed=value.GetSingle();break;
                case "render_priority":style.RenderPriority=Whole(value);break;
                case "align_velocity_3d":style.AlignVelocity3D=value.GetBoolean();break;
                case "pivot":if(value.GetArrayLength()!=2)throw new ArgumentException("A sprite pivot needs two coordinates.");style.Pivot=new(value[0].GetSingle(),value[1].GetSingle());break;
                case "pivot_from_drawing_anchor":style.PivotFromDrawingAnchor=Whole(value);break;
                case "tint_bypass":style.TintBypass=value.GetBoolean();break;
                case "facing_from_actor": style.FacingFromActor=value.GetString(); break;
                case "scale_from_actor": style.ScaleFromActor=value.GetString(); break;
                case "angle_from_actor": style.AngleFromActor=value.GetString(); break;
                case "depth_from_actor": style.DepthFromActor=value.GetString(); break;
                case "motion_line_to_actor": style.MotionLineToActor=value.GetString(); break;
                case "draw_layers": style.DrawLayers=value.GetBoolean(); break;
                case "blend": style.Blend=value.GetString(); break;
                case "facing_from_heading": style.FacingFromHeading=value.GetBoolean(); break;
                case "mirror_angle": style.MirrorAngle=value.GetBoolean(); break;
                case "align_velocity": style.AlignVelocity=value.GetBoolean(); break;
                case "transform_mirror": style.TransformMirror=value.GetBoolean(); break;
                case "red": style.Red=value.GetDouble(); break;
                case "green": style.Green=value.GetDouble(); break;
                case "blue": style.Blue=value.GetDouble(); break;
                case "second_red": style.SecondRed=value.GetDouble(); break;
                case "second_green": style.SecondGreen=value.GetDouble(); break;
                case "second_blue": style.SecondBlue=value.GetDouble(); break;
                case "opacity": style.Opacity=value.GetDouble(); break;
                case "scale": style.Scale=value.GetSingle(); break;
                case "scale_x_delta": style.ScaleXDelta=value.GetSingle(); break;
                case "scale_y_delta": style.ScaleYDelta=value.GetSingle(); break;
                case "scale_z_delta": style.ScaleZDelta=value.GetSingle(); break;
                case "angle": style.Angle=value.GetSingle(); break;
                case "angle_delta": style.AngleDelta=value.GetSingle(); break;
                case "angle_x": style.AngleX=value.GetSingle(); break;
                case "angle_x_delta": style.AngleXDelta=value.GetSingle(); break;
                case "angle_y": style.AngleY=value.GetSingle(); break;
                case "angle_y_delta": style.AngleYDelta=value.GetSingle(); break;
                case "color":
                    if (value.GetArrayLength()!=4) throw new ArgumentException("A sprite color needs four channels.");
                    style.Color=new(value[0].GetDouble(),value[1].GetDouble(),value[2].GetDouble(),value[3].GetDouble()); break;
                case "color_delta":
                    if (value.GetArrayLength()!=3) throw new ArgumentException("A sprite color delta needs three channels.");
                    style.ColorDelta=new(value[0].GetDouble(),value[1].GetDouble(),value[2].GetDouble(),0); break;
                case "color_bounds":
                    if (value.GetArrayLength()!=2) throw new ArgumentException("Sprite color bounds need two values.");
                    style.Minimum=value[0].GetDouble(); style.Maximum=value[1].GetDouble(); break;
                default: throw new ArgumentException("Unbound sprite style argument: "+property.Name);
            }
        }
        if (!style.IsValid) throw new ArgumentException("Invalid sprite style parameters.");
        return style;
    }

    /// <summary>Godot containers are accepted only while importing character-bank cue data.</summary>
    public static Error Load(GDictionary args,out SpriteStyle style)
    {
        style=null!;
        try { using var document=JsonDocument.Parse(Json.Stringify(args,fullPrecision:true)); style=Load(document.RootElement); return Error.Ok; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException or OverflowException) { return Error.InvalidData; }
    }
}
