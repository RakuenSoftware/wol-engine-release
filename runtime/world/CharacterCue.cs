using Godot;
using System;
using System.Collections.Generic;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public enum CharacterCueKind : byte { Style, Rig, Offset, Turn, Face, Visible, Owner, Protect, ClearOwned, TransformTrack, Retire }
public readonly record struct AnimationCue(int Tick, string Name, CharacterCue? Command);

public struct CharacterCue
{
    public CharacterCue() { }
    public CharacterCueKind Kind;
    public string? Actor;
    public string Target = "", HeadingActor = "";
    public string? RateActor;
    public Vector3 Offset;
    public float Radians;
    public double Ticks;
    public bool Flag;
    public SpriteStyle? Style;
    public RigAnimation? Rig;

    public static Error Load(GDictionary command, out CharacterCue cue)
    {
        cue = new();
        if (command.ContainsKey("id") || command.ContainsKey("await") || command.GetValueOrDefault("args").VariantType != Variant.Type.Dictionary) return Error.InvalidData;
        using var args = command["args"].AsGodotDictionary();
        return Load(command.GetValueOrDefault("type", "").AsString(), args, out cue);
    }
    public static Error Load(string type, GDictionary args, out CharacterCue cue)
    {
        cue = new();
        if (args.TryGetValue("actor", out var actor)) cue.Actor = actor.AsString();
        switch (type)
        {
            case "sprite.style": cue.Kind = CharacterCueKind.Style; return SpriteStyle.Load(args, out cue.Style);
            case "rig.animation": cue.Kind = CharacterCueKind.Rig; return RigAnimation.Load(args, false, out cue.Rig);
            case "rig.stop": cue.Kind = CharacterCueKind.Rig; return RigAnimation.Load(args, true, out cue.Rig);
            case "actor.visible": cue.Kind = CharacterCueKind.Visible; cue.Flag = args["visible"].AsBool(); break;
            case "actor.face": cue.Kind=CharacterCueKind.Face;cue.Radians=args["radians"].AsSingle();if(!float.IsFinite(cue.Radians))return Error.InvalidData;break;
            case "actor.turn": cue.Kind = CharacterCueKind.Turn; cue.Radians = args["radians"].AsSingle(); if (!float.IsFinite(cue.Radians)) return Error.InvalidData; break;
            case "actor.owner": cue.Kind = CharacterCueKind.Owner; cue.Target = args.GetValueOrDefault("owner", "").AsString(); break;
            case "actor.protect":
                cue.Kind = CharacterCueKind.Protect;
                var ticks = args.GetValueOrDefault("ticks"); if (ticks.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !double.IsFinite(ticks.AsDouble()) || ticks.AsDouble() < 0) return Error.InvalidParameter;
                cue.Ticks = ticks.AsDouble(); break;
            case "actor.retire": cue.Kind=CharacterCueKind.Retire;break;
            case "actor.clear_owned": cue.Kind = CharacterCueKind.ClearOwned; break;
            case "actor.offset":
                cue.Kind = CharacterCueKind.Offset;
                if (args.GetValueOrDefault("offset").VariantType != Variant.Type.Dictionary) return Error.InvalidData;
                using (var offset = args["offset"].AsGodotDictionary()) cue.Offset = new(offset["x"].AsSingle(), offset["y"].AsSingle(), offset["z"].AsSingle());
                if (!cue.Offset.IsFinite()) return Error.InvalidData; cue.Flag = args.GetValueOrDefault("mirror_x", false).AsBool(); break;
            case "actor.transform_track":
                cue.Kind = CharacterCueKind.TransformTrack; cue.Target = args.GetValueOrDefault("track", "").AsString(); cue.HeadingActor = args.GetValueOrDefault("heading_actor", "").AsString();
                if (args.TryGetValue("rate_actor", out var rateActor)) cue.RateActor = rateActor.AsString(); break;
            default: return Error.Unavailable;
        }
        return Error.Ok;
    }
}
