using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public sealed class CharacterAsset : IDisposable
{
    public readonly CharacterDefinition Definition = new();
    public readonly SpriteFrames Frames = new();
    public readonly Dictionary<string, (int[] Ends, float[] Motion, AnimationCue[] Markers, int Views, StringName Name, bool Instant, int LoopFrom)> Clips = new();
    public readonly Dictionary<string, string[]> Directions = new();
    public string Prefix = "";
    public float? AnchorDepthBias;
    private readonly HashSet<CharacterAsset> _sources = new();
    private bool _disposed;

    /// <summary>Bind this bank's rig cues to the installed native clips before its timeline uses them.</summary>
    public Error BindRigCues(FieldScene scene, string defaultActor)
    {
        foreach (var clip in Clips) foreach (var marker in clip.Value.Markers)
        {
            if (marker.Command is not { Kind: CharacterCueKind.Rig, Rig: { } request } cue) continue;
            string actor = cue.Actor ?? defaultActor;
            // A bank may be installed before its rig. Rig preparation retries installed banks at that import boundary.
            if (!scene.Rigs.ContainsKey(actor)) continue;
            var error = scene.PrepareRigAnimation(actor,request); if (error != Error.Ok) return error;
        }
        return Error.Ok;
    }

    public bool Contains(CharacterAsset bank) => ReferenceEquals(this, bank) || _sources.Contains(bank);

    /// <summary>Compose immutable drawing banks once; actor state and animation clocks are never copied.</summary>
    public CharacterAsset Compose(CharacterAsset? overlay = null, string? excludeAnimations = null)
    {
        if (_disposed || overlay?._disposed == true) throw new ObjectDisposedException(nameof(CharacterAsset));
        if (overlay == null && excludeAnimations == null || overlay != null && (overlay.Prefix.Length == 0 || excludeAnimations != null)) throw new ArgumentException("Choose a prefixed overlay or an excluded animation prefix.");
        var combined = new CharacterAsset { AnchorDepthBias = overlay?.AnchorDepthBias ?? AnchorDepthBias };
        combined.Frames.RemoveAnimation("default");
        var definition = combined.Definition; var original = Definition;
        definition.ViewAxis = original.ViewAxis; definition.MirrorPositive = original.MirrorPositive;
        definition.GroundOrigin = original.GroundOrigin; definition.CameraFacing = original.CameraFacing;
        definition.PixelSize = original.PixelSize; definition.AnimationHz = original.AnimationHz; definition.Jump = original.Jump;
        CharacterAsset[] banks = overlay == null ? [this] : [this, overlay];
        foreach (var bank in banks)
        {
            foreach (var direction in bank.Directions) combined.Directions[direction.Key] = direction.Value;
            if (excludeAnimations == null) { combined._sources.Add(bank); combined._sources.UnionWith(bank._sources); }
            foreach (var item in bank.Definition.Frames) if (excludeAnimations == null || !item.Key.StartsWith(excludeAnimations, StringComparison.Ordinal)) definition.Frames[item.Key] = item.Value;
            foreach (var item in bank.Definition.Animations) if (excludeAnimations == null || !item.Key.StartsWith(excludeAnimations, StringComparison.Ordinal)) definition.Animations[item.Key] = item.Value;
            foreach (var item in bank.Definition.Physics) definition.Physics[item.Key] = item.Value;
            foreach (var item in bank.Definition.HoldCompletion) definition.HoldCompletion[item.Key] = item.Value;
            foreach (var item in bank.Clips)
            {
                if (excludeAnimations != null && item.Key.StartsWith(excludeAnimations, StringComparison.Ordinal)) continue;
                var clip = item.Value; var sourceName = clip.Name;
                if (combined.Clips.Remove(item.Key, out var previous)) { combined.Frames.RemoveAnimation(previous.Name); previous.Name.Dispose(); }
                clip.Name = new StringName(item.Key); combined.Clips.Add(item.Key, clip);
                combined.Frames.AddAnimation(clip.Name);
                combined.Frames.SetAnimationSpeed(clip.Name, bank.Frames.GetAnimationSpeed(sourceName));
                combined.Frames.SetAnimationLoopMode(clip.Name, bank.Frames.GetAnimationLoopMode(sourceName));
                for (int frame = 0; frame < bank.Frames.GetFrameCount(sourceName); frame++)
                    combined.Frames.AddFrame(clip.Name, bank.Frames.GetFrameTexture(sourceName, frame), bank.Frames.GetFrameDuration(sourceName, frame));
            }
        }
        return combined;
    }

    /// <summary>The authored drawing bank as Godot containers (installed content): converted to the plain tree once and read
    /// by the one loader (<see cref="Load(IReadOnlyDictionary{string, object}, IReadOnlyDictionary{string, Texture2D}, double, out CharacterAsset, string)"/>).</summary>
    public static Error Load(GDictionary definition, GDictionary images, double hz, out CharacterAsset asset, string prefix = "")
    {
        Dictionary<string, object?> plain; var pictures = new Dictionary<string, Texture2D>();
        try { plain = (Dictionary<string, object?>)Plain(definition)!; }
        catch (ArgumentException) { asset = new() { Prefix = prefix }; return Error.InvalidData; }
        foreach (var entry in images) if (entry.Value.AsGodotObject() is Texture2D texture) pictures[entry.Key.AsString()] = texture;
        return Load(plain, pictures, hz, out asset, prefix);
    }

    /// <summary>A Godot container tree as plain values: dictionaries (string keys), lists, long, double, bool, string and objects.</summary>
    public static object? Plain(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Nil: return null;
            case Variant.Type.Bool: return value.AsBool();
            case Variant.Type.Int: return value.AsInt64();
            case Variant.Type.Float: return value.AsDouble();
            case Variant.Type.String: case Variant.Type.StringName: return value.AsString();
            case Variant.Type.Object: return value.AsGodotObject();
            case Variant.Type.Dictionary:
            {
                using var source = value.AsGodotDictionary(); var result = new Dictionary<string, object?>(source.Count);
                foreach (var entry in source) result[entry.Key.AsString()] = Plain(entry.Value);
                return result;
            }
            case Variant.Type.Array:
            {
                using var source = value.AsGodotArray(); var result = new List<object?>(source.Count);
                foreach (var item in source) result.Add(Plain(item));
                return result;
            }
            case Variant.Type.PackedInt32Array: case Variant.Type.PackedInt64Array: { var result = new List<object?>(); foreach (long item in value.AsInt64Array()) result.Add(item); return result; }
            case Variant.Type.PackedFloat32Array: case Variant.Type.PackedFloat64Array: { var result = new List<object?>(); foreach (double item in value.AsFloat64Array()) result.Add(item); return result; }
            case Variant.Type.PackedStringArray: { var result = new List<object?>(); foreach (string item in value.AsStringArray()) result.Add(item); return result; }
            default: throw new ArgumentException($"A drawing bank holds an unsupported {value.VariantType} value.");
        }
    }

    /// <summary>A plain tree (<see cref="Plain"/>) as Godot containers (the cue loaders read those).</summary>
    public static Variant ToGodot(object? value) => value switch
    {
        null => default,
        bool flag => flag, int number => number, long number => number, float number => number, double number => number, string text => text,
        GodotObject item => item,
        IReadOnlyDictionary<string, object?> map => ToGodotDictionary(map),
        IDictionary<string, object?> map => ToGodotDictionary(new Dictionary<string, object?>(map)),
        System.Collections.IEnumerable list => ToGodotArray(list),
        _ => throw new ArgumentException($"A drawing bank holds an unsupported {value.GetType().Name} value."),
    };
    private static GDictionary ToGodotDictionary(IReadOnlyDictionary<string, object?> map) { var result = new GDictionary(); foreach (var (key, item) in map) result[key] = ToGodot(item); return result; }
    private static GArray ToGodotArray(System.Collections.IEnumerable list) { var result = new GArray(); foreach (var item in list) result.Add(ToGodot(item)); return result; }

    private static bool IsNumber(object? value) => value is int or long or float or double;
    private static double Number(object? value, double fallback = 0) => value switch { int n => n, long n => n, float n => n, double n => n, bool flag => flag ? 1 : 0, null => fallback, _ => 0 };
    private static int Integer(object? value, int fallback = 0) => value == null ? fallback : (int)Math.Truncate(Number(value));
    private static bool Flag(object? value, bool fallback = false) => value switch { bool flag => flag, null => fallback, _ => Number(value) != 0 };
    private static string Text(object? value, string fallback = "") => value switch { string text => text, null => fallback, _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "" };
    private static object? Get(IReadOnlyDictionary<string, object?> map, string key) => map.TryGetValue(key, out var value) ? value : null;
    private static readonly IReadOnlyDictionary<string, object?> NoEntries = new Dictionary<string, object?>();
    private static readonly IReadOnlyList<object?> NoItems = Array.Empty<object?>();
    private static IReadOnlyDictionary<string, object?> Map(object? value) => value as IReadOnlyDictionary<string, object?> ?? NoEntries;
    private static IReadOnlyList<object?> List(object? value) => value as IReadOnlyList<object?> ?? NoItems;

    /// <summary>
    /// The drawing bank loader over the plain tree a decoder builds (dictionaries with string keys, lists, numbers, strings,
    /// booleans; Godot-free) and its pictures: no Godot container is made or read, so a bank of thousands of held clips
    /// loads without marshalling each value. The same schema as the Godot-container overload, which converts and calls this.
    /// </summary>
    public static Error Load(IReadOnlyDictionary<string, object?> definition, IReadOnlyDictionary<string, Texture2D> images, double hz, out CharacterAsset asset, string prefix = "")
    {
        asset = new() { Prefix = prefix };
        if (Integer(Get(definition, "schema")) != 1) return Error.InvalidData;
        string viewAxis = Text(Get(definition, "view_axis"), "camera");
        if (viewAxis is not ("camera" or "x" or "z" or "world")) return Error.InvalidData;
        var authoredCountsValue = Get(definition, "view_counts");
        if (authoredCountsValue is not (null or IReadOnlyDictionary<string, object?>)) return Error.InvalidData;
        var authoredCounts = Map(authoredCountsValue);
        foreach (var count in authoredCounts) if (!IsNumber(count.Value) || Number(count.Value) is not (2 or 4 or 8)) return Error.InvalidData;
        var merged = asset.Definition; var frames = asset.Frames; frames.RemoveAnimation("default");
        merged.PixelSize = (float)Number(Get(definition, "pixel_size"), .03125);
        merged.ViewAxis = viewAxis;
        merged.MirrorPositive = Flag(Get(definition, "mirror_positive"), true);
        merged.GroundOrigin = Flag(Get(definition, "ground_origin"));
        merged.CameraFacing = Flag(Get(definition, "camera_facing"));
        var jump = Map(Get(Map(Get(definition, "locomotion")), "jump"));
        merged.Jump = jump.Count == 0 ? null : new(Text(Get(jump, "animation")), Number(Get(jump, "takeoff_ticks")), Number(Get(jump, "velocity_per_tick")), Number(Get(jump, "gravity_per_tick")), jump.TryGetValue("hz", out var jumpHz) ? Number(jumpHz) : null);
        merged.AnimationHz = Number(Get(definition, "animation_hz"), hz);
        foreach (var entry in Map(Get(definition, "physics")))
        {
            var physics = Map(entry.Value);
            merged.Physics[prefix + entry.Key] = new(Number(Get(physics, "gravity_per_tick")), physics.TryGetValue("hz", out var physicsHz) ? Number(physicsHz) : null);
        }
        // Optional drawing layers: "drawing_layers" lists each layer's tint ("primary"/"secondary"), depth anchor and depth
        // bias; a frame names one picture per layer ("layers", image keys FRAME.layer.N on its frame's canvas), and
        // the samples of every animation in "layered_animations" draw those pictures instead of the frame picture.
        var layerSpecs = new List<(bool Secondary, Vector3 Anchor, float Bias)>();
        foreach (var item in List(Get(definition, "drawing_layers")))
        {
            if (item is not IReadOnlyDictionary<string, object?> layer) return Error.InvalidData;
            string tint = Text(Get(layer, "tint"), "primary");
            var anchor = layer.TryGetValue("depth_anchor", out var authoredAnchor) ? List(authoredAnchor) : new object?[] { 0L, 0L, 0L };
            float layerBias = (float)Number(Get(layer, "depth_bias"));
            if (tint is not ("primary" or "secondary") || anchor.Count != 3 || !float.IsFinite(layerBias)) return Error.InvalidData;
            var point = new Vector3((float)Number(anchor[0]), (float)Number(anchor[1]), (float)Number(anchor[2])); if (!point.IsFinite()) return Error.InvalidData;
            layerSpecs.Add((tint == "secondary", point, layerBias));
        }
        if (Get(definition, "frames") is not IReadOnlyDictionary<string, object?> frameTable) return Error.InvalidData;
        foreach (var entry in frameTable)
        {
            var frame = Map(entry.Value); var offset = List(Get(frame, "offset"));
            if (offset.Count < 2) return Error.InvalidData;
            var size = Get(frame, "size") as IReadOnlyList<object?>;
            Vector2[]? anchors = null;
            if (frame.TryGetValue("anchors", out var authoredAnchors))
            {
                var points = List(authoredAnchors); anchors = new Vector2[points.Count];
                for (int index = 0; index < anchors.Length; index++) { var point = List(points[index]); if (point.Count != 2) throw new ArgumentException("Drawing anchors need two coordinates."); anchors[index] = new((float)Number(point[0]), (float)Number(point[1])); if (!anchors[index].IsFinite()) throw new ArgumentException("Drawing anchor is not finite."); }
            }
            float anchorQuantum = frame.TryGetValue("anchor_quantum", out var precision) ? (float)Number(precision) : 0;
            if (!float.IsFinite(anchorQuantum) || anchorQuantum < 0) throw new ArgumentException("Invalid drawing anchor precision.");
            string frameId = prefix + entry.Key;
            SpriteDrawingLayer[]? drawingLayers = null;
            if (frame.TryGetValue("layers", out var authoredPictures))
            {
                var pictures = List(authoredPictures);
                if (pictures.Count != layerSpecs.Count || pictures.Count == 0 || !images.TryGetValue(entry.Key, out var framePicture)) return Error.InvalidData;
                drawingLayers = new SpriteDrawingLayer[pictures.Count];
                for (int index = 0; index < drawingLayers.Length; index++)
                {
                    if (!images.TryGetValue(entry.Key + ".layer." + index, out var picture)) return Error.FileMissingDependencies;
                    if (picture.GetSize() != framePicture.GetSize()) return Error.InvalidData;
                    drawingLayers[index] = new(picture, layerSpecs[index].Secondary, layerSpecs[index].Anchor, layerSpecs[index].Bias);
                }
            }
            merged.Frames[frameId] = new(frameId, new((float)Number(offset[0]), (float)Number(offset[1])), size == null ? null : new Vector2((float)Number(size[0]), (float)Number(size[1])), frame.TryGetValue("source_extent", out var extent) ? Integer(extent) : null, frame.TryGetValue("source_height", out var height) ? Integer(height) : null, Text(Get(frame, "asset")), anchors, anchorQuantum, drawingLayers);
        }
        var completions = Map(Get(definition, "completion")); var loopTable = Map(Get(definition, "loops")); var motionTable = Map(Get(definition, "motions"));
        var eventTable = Map(Get(definition, "events")); var loopStarts = Map(Get(definition, "loop_starts"));
        var instantNames = new HashSet<string>(); var layeredNames = new HashSet<string>();
        foreach (var item in List(Get(definition, "instant_animations"))) if (item is string name) instantNames.Add(name);
        foreach (var item in List(Get(definition, "layered_animations"))) if (item is string name) layeredNames.Add(name);
        if (Get(definition, "animations") is not IReadOnlyDictionary<string, object?> animationTable) return Error.InvalidData;
        foreach (var animation in animationTable)
        {
            string name = animation.Key, clip = prefix + name;
            string completion = completions.TryGetValue(name, out var completed) ? Text(completed) : "release";
            if (completion is not ("hold" or "release")) return Error.InvalidData;
            merged.HoldCompletion[clip] = completion == "hold";
            bool instant = instantNames.Contains(name);
            bool layered = layeredNames.Contains(name);
            var clipName = new StringName(clip);   // the clip's one native name (its calls and Clips[clip].Name)
            if (frames.HasAnimation(clipName)) frames.RemoveAnimation(clipName);
            frames.AddAnimation(clipName); frames.SetAnimationSpeed(clipName, hz);
            frames.SetAnimationLoopMode(clipName, (loopTable.TryGetValue(name, out var looped) ? Flag(looped) : name.StartsWith("walk", StringComparison.Ordinal)) ? SpriteFrames.LoopMode.Linear : SpriteFrames.LoopMode.None);
            var samples = List(animation.Value);
            var sequence = new CharacterSample[samples.Count];
            var ends = new int[samples.Count]; int duration = 0;
            for (int index = 0; index < samples.Count; index++)
            {
                var frame = Map(samples[index]); string key = Integer(Get(frame, "frame")).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!images.TryGetValue(key, out var image)) return Error.FileMissingDependencies;
                float? scale = null;
                if (frame.TryGetValue("scale", out var drawingScale))
                {
                    if (!IsNumber(drawingScale) || !float.IsFinite((float)Number(drawingScale)) || Number(drawingScale) <= 0) return Error.InvalidData;
                    scale = (float)Number(drawingScale);
                }
                var ticksValue = Get(frame, "ticks");
                frames.AddFrame(clipName, image, (float)Number(ticksValue));
                if (!merged.Frames.TryGetValue(prefix + key, out var drawn)) return Error.InvalidData;
                if (layered && drawn.Layers == null) return Error.InvalidData;
                sequence[index] = new(drawn, Flag(Get(frame, "flip_x")), Flag(Get(frame, "flip_y")), scale, layered);
                duration += Integer(ticksValue); ends[index] = duration;
            }
            merged.Animations[clip] = sequence;
            var motions = motionTable.TryGetValue(name, out var motionValue) ? List(motionValue) : NoItems; var motionSamples = new float[motions.Count];
            for (int index = 0; index < motions.Count; index++) motionSamples[index] = (float)Number(motions[index]);
            var markers = eventTable.TryGetValue(name, out var markerValue) ? List(markerValue) : NoItems; var eventSamples = new AnimationCue[markers.Count];
            for (int index = 0; index < markers.Count; index++)
            {
                if (markers[index] is not IReadOnlyDictionary<string, object?> marker) return Error.InvalidData;
                int tick = marker.TryGetValue("tick", out var tickValue) ? Integer(tickValue) : -1; if (tick < 0 || tick > duration || index > 0 && tick < eventSamples[index - 1].Tick) return Error.InvalidData;
                string type = Text(Get(marker, "type"), "marker"); CharacterCue? command = null; string markerName = "";
                if (type == "command")
                {
                    if (Get(marker, "command") is not IReadOnlyDictionary<string, object?> authoredCommand) return Error.InvalidData;
                    using var authored = ToGodotDictionary(authoredCommand);
                    var compiled = CharacterCue.Load(authored, out var parsedCommand); command = parsedCommand; if (compiled != Error.Ok) return compiled == Error.Unavailable ? Error.InvalidData : compiled;
                }
                else if (type == "marker") markerName = Text(Get(marker, "name"));
                else return Error.InvalidData;
                eventSamples[index] = new(tick, markerName, command);
            }
            int loopFrom = loopStarts.TryGetValue(name, out var loopStart) ? Integer(loopStart) : 0;
            if (loopFrom < 0 || loopFrom >= duration) return Error.InvalidData;
            string viewStem = name.Contains('.') ? name[..name.LastIndexOf('.')] : name;
            asset.Clips[clip] = (ends, motionSamples, eventSamples, authoredCounts.TryGetValue(viewStem, out var views) ? Integer(views) : 8, clipName, instant, loopFrom);
            foreach (string stem in new[] { clip, clip.Contains('.') ? clip[..clip.LastIndexOf('.')] : clip })
                if (!asset.Directions.ContainsKey(stem))
                {
                    var directions = new string[5];
                    for (int direction = 0; direction < directions.Length; direction++) directions[direction] = stem + "." + direction;
                    asset.Directions.Add(stem, directions);
                }
        }
        if (definition.TryGetValue("anchor_depth_bias", out var bias) && bias != null) asset.AnchorDepthBias = (float)Number(bias);
        return Error.Ok;
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        foreach (var clip in Clips.Values)
        {
            clip.Name.Dispose();
        }
        Frames.Dispose();
    }
}
