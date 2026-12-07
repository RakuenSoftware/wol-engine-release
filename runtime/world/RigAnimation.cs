using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public readonly record struct RigPoseStep(string Target,float Ticks,float Limit,bool Relative,EulerOrder Order);

public sealed class RigAnimation
{
    public string[] Clips = [];
    internal StringName[] Names = [];
    public RigPoseStep[] PoseSteps=[];
    /// <summary>Stepped node tracks the plan starts when it plays (after the actor's earlier tracks are cleared).</summary>
    public RigNodeTrackRequest[] NodeTracks=[];
    internal StringName[] PoseTargets=[];
    public bool Stop, Loop, PoseTransition,PoseRelative;
    public float BlendTicks;
    /// <summary>How far into its first clip the request starts, in seconds of the clip.</summary>
    public float StartSeconds;
    public EulerOrder RotationOrder = EulerOrder.Xyz;
    public Vector3[]? RootDeltas;
    public float RootPeriod, RootHeading;
    public bool RootLoop;
    public static RigAnimation Load(JsonElement args, bool stop = false)
    {
        foreach (var property in args.EnumerateObject())
            if (!(property.Name == "actor" || !stop && property.Name is "clips" or "loop" or "blend_ticks" or "start_seconds" or "pose_transition" or "pose_relative" or "pose_steps" or "rotation_order" or "root_motion" or "node_tracks")) throw new ArgumentException("Unbound rig animation argument: " + property.Name);
        var request = new RigAnimation { Stop = stop }; if (stop) return request;
        var clips = args.GetProperty("clips"); request.Clips = new string[clips.GetArrayLength()];
        for (int index = 0; index < request.Clips.Length; index++) request.Clips[index] = clips[index].GetString() ?? throw new ArgumentException("A rig clip cannot be null.");
        request.Loop = args.TryGetProperty("loop", out var value) && value.GetBoolean();
        request.BlendTicks = args.TryGetProperty("blend_ticks", out value) ? value.GetSingle() : 0;
        request.StartSeconds = args.TryGetProperty("start_seconds", out value) ? value.GetSingle() : 0;
        request.PoseTransition = args.TryGetProperty("pose_transition", out value) && value.GetBoolean();
        request.PoseRelative = args.TryGetProperty("pose_relative",out value) && value.GetBoolean();
        request.RotationOrder = !args.TryGetProperty("rotation_order", out value) ? EulerOrder.Xyz : value.GetString() switch { "xyz" => EulerOrder.Xyz, "yxz" => EulerOrder.Yxz, _ => throw new ArgumentException("Invalid rig Euler order.") };
        if(args.TryGetProperty("pose_steps",out var steps))
        {
            request.PoseSteps=new RigPoseStep[steps.GetArrayLength()];int index=0;
            foreach(var step in steps.EnumerateArray())
            {
                foreach(var property in step.EnumerateObject())if(property.Name is not ("target" or "ticks" or "limit" or "relative" or "rotation_order"))throw new ArgumentException("Unbound rig pose step argument.");
                float ticks=step.TryGetProperty("ticks",out var time)?time.GetSingle():0;
                var order=!step.TryGetProperty("rotation_order",out var rotation)?EulerOrder.Xyz:rotation.GetString() switch {"xyz"=>EulerOrder.Xyz,"yxz"=>EulerOrder.Yxz,_=>throw new ArgumentException("Invalid pose step Euler order.")};
                request.PoseSteps[index++]=new(step.TryGetProperty("target",out var target)?target.GetString()!:"",ticks,step.TryGetProperty("limit",out time)?time.GetSingle():ticks,step.TryGetProperty("relative",out var relative) && relative.GetBoolean(),order);
            }
        }
        if (args.TryGetProperty("node_tracks", out var tracks))
        {
            request.NodeTracks = new RigNodeTrackRequest[tracks.GetArrayLength()]; int index = 0;
            foreach (var track in tracks.EnumerateArray()) request.NodeTracks[index++] = LoadNodeTrack(track);
        }
        if (args.TryGetProperty("root_motion", out var root))
        {
            foreach (var property in root.EnumerateObject()) if (property.Name is not ("deltas" or "ticks_per_sample" or "heading_offset" or "loop")) throw new ArgumentException("Unbound rig root-motion property: " + property.Name);
            var points = root.GetProperty("deltas"); request.RootDeltas = new Vector3[points.GetArrayLength()];
            for (int sample = 0; sample < request.RootDeltas.Length; sample++)
            {
                var point = points[sample]; if (point.GetArrayLength() != 3) throw new ArgumentException("Root motion needs three coordinates.");
                request.RootDeltas[sample] = new(point[0].GetSingle(),point[1].GetSingle(),point[2].GetSingle());
            }
            request.RootPeriod = root.TryGetProperty("ticks_per_sample",out value) ? value.GetSingle() : 1;
            request.RootHeading = root.TryGetProperty("heading_offset",out value) ? value.GetSingle() : 0;
            request.RootLoop = root.TryGetProperty("loop",out value) && value.GetBoolean();
        }
        return request;
    }

    /// <summary>One stepped node track: node, channel, curve, start, end, steps and the optional clock and flags.</summary>
    public static RigNodeTrackRequest LoadNodeTrack(JsonElement track)
    {
        foreach (var property in track.EnumerateObject())
            if (property.Name is not ("node" or "channel" or "curve" or "start" or "end" or "steps" or "period" or "relative_start" or "relative_end" or "continue" or "rotation_order" or "quantum")) throw new ArgumentException("Unbound rig node track argument: " + property.Name);
        static Vector3 Triple(JsonElement value) => value.GetArrayLength() == 3 ? new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle()) : throw new ArgumentException("A rig node track value needs three components.");
        var request = new RigNodeTrackRequest(track.GetProperty("node").GetString() ?? throw new ArgumentException("A rig node track needs a node."),
            track.GetProperty("channel").GetString() switch { "rotation" => RigNodeChannel.Rotation, "position" => RigNodeChannel.Position, "scale" => RigNodeChannel.Scale, _ => throw new ArgumentException("Invalid rig node track channel.") },
            track.GetProperty("curve").GetString() switch { "linear" => RigNodeCurve.Linear, "approach" => RigNodeCurve.Approach, "accelerate" => RigNodeCurve.Accelerate, _ => throw new ArgumentException("Invalid rig node track curve.") },
            Triple(track.GetProperty("start")), Triple(track.GetProperty("end")), track.GetProperty("steps").GetInt32(), track.TryGetProperty("period", out var period) ? period.GetInt32() : 1,
            track.TryGetProperty("relative_start", out var flag) && flag.GetBoolean(), track.TryGetProperty("relative_end", out flag) && flag.GetBoolean(), track.TryGetProperty("continue", out flag) && flag.GetBoolean(),
            !track.TryGetProperty("rotation_order", out var order) ? EulerOrder.Xyz : order.GetString() switch { "xyz" => EulerOrder.Xyz, "yxz" => EulerOrder.Yxz, _ => throw new ArgumentException("Invalid rig node track Euler order.") },
            track.TryGetProperty("quantum", out var quantum) ? quantum.GetSingle() : 0);
        if (request.Steps < 1 || request.Period < 1 || !request.Start.IsFinite() || !request.End.IsFinite() || !float.IsFinite(request.Quantum) || request.Quantum < 0) throw new ArgumentException("Invalid rig node track length, clock, value or unit.");
        return request;
    }

    public static Error Load(GDictionary args, bool stop, out RigAnimation request)
    {
        request = new() { Stop = stop };
        if (stop) return Error.Ok;
        if (args.GetValueOrDefault("clips").VariantType != Variant.Type.Array) return Error.InvalidData;
        using var clips = args["clips"].AsGodotArray(); if (clips.Count == 0) return Error.InvalidData;
        request.Clips = new string[clips.Count]; for (int index = 0; index < clips.Count; index++) request.Clips[index] = clips[index].AsString();
        request.Loop = args.GetValueOrDefault("loop", false).AsBool(); request.BlendTicks = Math.Max(0, args.GetValueOrDefault("blend_ticks", 0).AsSingle());
        request.StartSeconds = Math.Max(0, args.GetValueOrDefault("start_seconds", 0).AsSingle());
        request.PoseTransition = args.GetValueOrDefault("pose_transition", false).AsBool();
        request.PoseRelative = args.GetValueOrDefault("pose_relative",false).AsBool();
        string order = args.GetValueOrDefault("rotation_order", "xyz").AsString(); if (order is not ("xyz" or "yxz")) return Error.InvalidData;
        request.RotationOrder = order == "xyz" ? EulerOrder.Xyz : EulerOrder.Yxz;
        if(args.TryGetValue("pose_steps",out var steps))
        {
            using var rows=steps.AsGodotArray();request.PoseSteps=new RigPoseStep[rows.Count];int index=0;
            foreach(var row in rows)
            {
                using var step=row.AsGodotDictionary();float ticks=step.GetValueOrDefault("ticks",0).AsSingle();string rotation=step.GetValueOrDefault("rotation_order","xyz").AsString();
                if(rotation is not ("xyz" or "yxz"))return Error.InvalidData;
                request.PoseSteps[index++]=new(step.GetValueOrDefault("target", "").AsString(),ticks,step.GetValueOrDefault("limit",ticks).AsSingle(),step.GetValueOrDefault("relative",false).AsBool(),rotation=="xyz"?EulerOrder.Xyz:EulerOrder.Yxz);
            }
        }
        if (args.TryGetValue("root_motion", out var root))
        {
            if (root.VariantType != Variant.Type.Dictionary) return Error.InvalidData;
            using var motion = root.AsGodotDictionary();
            if (motion.GetValueOrDefault("deltas").VariantType != Variant.Type.Array || motion.GetValueOrDefault("loop", false).VariantType != Variant.Type.Bool) return Error.InvalidData;
            using var source = motion["deltas"].AsGodotArray(); if (source.Count == 0) return Error.InvalidData;
            var period = motion.GetValueOrDefault("ticks_per_sample", 1); var heading = motion.GetValueOrDefault("heading_offset", 0.0);
            if (period.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !float.IsFinite(period.AsSingle()) || period.AsSingle() <= 0 || heading.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !float.IsFinite(heading.AsSingle())) return Error.InvalidData;
            request.RootPeriod = period.AsSingle(); request.RootHeading = heading.AsSingle(); request.RootLoop = motion.GetValueOrDefault("loop", false).AsBool();
            request.RootDeltas = new Vector3[source.Count];
            for (int sample = 0; sample < source.Count; sample++)
            {
                if (source[sample].VariantType != Variant.Type.Array) return Error.InvalidData;
                using var point = source[sample].AsGodotArray(); if (point.Count != 3) return Error.InvalidData;
                foreach (var coordinate in point) if (coordinate.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !float.IsFinite(coordinate.AsSingle())) return Error.InvalidData;
                request.RootDeltas[sample] = new(point[0].AsSingle(), point[1].AsSingle(), point[2].AsSingle());
            }
        }
        return Error.Ok;
    }
}
