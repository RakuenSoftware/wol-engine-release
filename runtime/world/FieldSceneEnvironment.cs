using System;
using Godot;

namespace Wol.Engine.World;

public enum CameraShakePattern : byte { Random, Alternate }
public enum CameraShakeSpace : byte { World, View }
internal sealed class DistanceLightColor
{
    public Color Start=Colors.White,End=Colors.Black;
    public float Range=1,Quantum;
    public Vector3 Origin;
    public Node3D? Target;
    public bool Enabled,LinearColor;
}

public partial class FieldScene
{
    public GeometryTint? GeometryTint { get; private set; }
    /// <summary>Prepare the geometry tint over the first <paramref name="modelCount"/> models' materials and the background
    /// layers. With <paramref name="untextured"/> false, materials without a texture are left out: they keep their colour
    /// whatever the tint (a game whose tint rewrites texture palettes alone).</summary>
    public Error PrepareGeometryTint(int modelCount,bool untextured=true)
    {
        if(GeometryTint!=null || modelCount<0 || modelCount>ModelMeshes.Count)return Error.InvalidParameter;
        var bindings=new System.Collections.Generic.List<(StandardMaterial3D,Color)>();var seen=new System.Collections.Generic.HashSet<StandardMaterial3D>();
        for(int index=0;index<modelCount;index++)for(int surface=0;surface<ModelMeshes[index].GetSurfaceCount();surface++)
            if(ModelMeshes[index].SurfaceGetMaterial(surface) is StandardMaterial3D material)
                for(StandardMaterial3D? pass=material;pass!=null;pass=pass.NextPass as StandardMaterial3D)if((untextured || pass.AlbedoTexture!=null) && seen.Add(pass))bindings.Add((pass,pass.AlbedoColor));
        var backgrounds=new ShaderMaterial[BackgroundLayers.Count];for(int index=0;index<backgrounds.Length;index++)backgrounds[index]=BackgroundLayers[index].Material;
        GeometryTint=new(bindings.ToArray(),backgrounds);return Error.Ok;
    }
    public Error SetGeometryTint(int weight,int ticks)
    {
        if(GeometryTint==null)return Error.Unconfigured;
        return SetGeometryTint(weight,ticks,GeometryTint.Target,GeometryTint.Levels,GeometryTint.PackedBorrow);
    }
    /// <summary>Ramp the geometry tint toward a target (see GeometryTint); levels are the textured palette's channel levels.</summary>
    public Error SetGeometryTint(int weight,int ticks,GeometryTintTarget target,int levels,bool packedBorrow=false)
    {
        if(GeometryTint==null)return Error.Unconfigured;
        if((uint)weight>32 || ticks<0 || levels is <2 or >256 || packedBorrow && (levels&(levels-1))!=0 || !Enum.IsDefined(target))return Error.InvalidParameter;
        GeometryTint.Begin(weight,ticks,ActorPresentationTick,target,levels,packedBorrow);return Error.Ok;
    }
    /// <summary>Give the prepared geometry tint's material colours a per-channel target (or clear it with null).</summary>
    public Error SetGeometryTintOffset(GeometryTintOffset? offset)
    {
        if(GeometryTint==null)return Error.Unconfigured;
        if(offset is { IsValid: false })return Error.InvalidParameter;
        GeometryTint.SetOffset(offset);return Error.Ok;
    }
    /// <summary>Art-directed cap for brief, unshaded additive highlights, relative to SDR white.
    /// Leave at 1 for original presentation. Not intended for tonemapped/lit scenes.</summary>
    public float AdditiveHighlightLimit = 1;
    private float _additiveHighlightGain = 1;
    private static readonly StringName AdditiveHighlightParameter = "additive_highlight_gain";
    private const string AdditiveHighlightUniform = "uniform float additive_highlight_gain=1.0;";
    // Lift only bright texels, preserving black edges, hue, opacity and dim detail.
    private const string AdditiveHighlightFragment = "ALBEDO=c.rgb*(1.0+(additive_highlight_gain-1.0)*smoothstep(0.5,1.0,max(c.r,max(c.g,c.b))));";
    private static readonly StringName BackgroundTopColor="top_color",BackgroundMiddleColor="middle_color",BackgroundBottomColor="bottom_color",BackgroundUpperBandWidth="upper_band_width";
    public Error SetBackgroundPanorama(BackgroundLayer layer,float turns)
    {
        if (layer.Mode!=BackgroundMode.Panorama || layer.View==null || !BackgroundLayers.Contains(layer) || !float.IsFinite(turns)) return Error.InvalidParameter;
        if (ActivePanorama?.View is { } previous) previous.Visible=false;
        ActivePanorama=layer; layer.BaseTurns=turns; layer.Turns=turns; layer.View.Visible=BackdropEnabled; return Error.Ok;
    }
    /// <summary>
    /// Places a panorama by the view's angles: its horizontal offset is the offset's x plus the view's heading in
    /// turns (counted from <paramref name="origin"/> turns, the way <paramref name="sense"/> gives, within a turn) times the
    /// pixels across; its foot stands at the pitch in turns times the pixels down less the offset's y (below its
    /// height). Null pixels place it by its anchor again.
    /// </summary>
    public Error SetBackgroundAngles(BackgroundLayer layer, Vector2? pixelsPerTurn, Vector2 offset, bool hidden = false, float origin = 0, int sense = 1)
    {
        if (!BackgroundLayers.Contains(layer) || pixelsPerTurn is { } pixels && !pixels.IsFinite() || !offset.IsFinite() || !float.IsFinite(origin) || sense is not (1 or -1)) return Error.InvalidParameter;
        layer.AngularPixels = pixelsPerTurn; layer.AngularOffset = offset; layer.AngularHidden = hidden; layer.AngularOrigin = origin; layer.AngularSense = sense; return Error.Ok;
    }
    private static readonly StringName BackgroundPanoramaPicture="panorama";
    /// <summary>Replace a panorama layer's picture and its size in pixels (a picture the game decodes while the scene runs).
    /// The layer keeps its anchor, turns and distance scaling; nothing else changes.</summary>
    public Error SetBackgroundPanoramaPicture(BackgroundLayer layer,Texture2D picture,Vector2 pixelSize)
    {
        if (layer.Mode!=BackgroundMode.Panorama || !BackgroundLayers.Contains(layer) || picture==null || !GodotObject.IsInstanceValid(picture) || !pixelSize.IsFinite() || pixelSize.X<=0 || pixelSize.Y<=0) return Error.InvalidParameter;
        layer.Material.SetShaderParameter(BackgroundPanoramaPicture,picture); layer.Material.SetShaderParameter(BackgroundPixelSize,pixelSize);
        layer.Width=pixelSize.X; layer.PixelHeight=pixelSize.Y; return Error.Ok;
    }
    public Error SetBackgroundAnchor(float distance,float height)
    {
        if (!float.IsFinite(distance) || !float.IsFinite(height)) return Error.InvalidParameter;
        bool configured=false;
        foreach(var layer in BackgroundLayers)
        {
            if(layer.Mode is not (BackgroundMode.Panorama or BackgroundMode.Gradient))continue;
            layer.Distance=Math.Abs(distance);layer.Height=height;
            if(layer.Mode==BackgroundMode.Panorama)layer.Turns=layer.BaseTurns*(distance<0?-1:1);
            configured=true;
        }
        return configured?Error.Ok:Error.Unconfigured;
    }
    public Error SetBackgroundColors(BackgroundLayer layer,Color top,Color middle,Color bottom,float? lowerAnchorScale=null)
    {
        if (layer.Mode!=BackgroundMode.Gradient || layer.View==null || !BackgroundLayers.Contains(layer)) return Error.Unconfigured;
        if (!float.IsFinite(top.R) || !float.IsFinite(top.G) || !float.IsFinite(top.B) || !float.IsFinite(middle.R) || !float.IsFinite(middle.G) || !float.IsFinite(middle.B) || !float.IsFinite(bottom.R) || !float.IsFinite(bottom.G) || !float.IsFinite(bottom.B)) return Error.InvalidParameter;
        if(lowerAnchorScale.HasValue && !float.IsFinite(lowerAnchorScale.Value))return Error.InvalidParameter;
        layer.LowerAnchorScale=lowerAnchorScale;
        layer.Material.SetShaderParameter(BackgroundUpperBandWidth,lowerAnchorScale.HasValue?0f:layer.GradientBandWidth);
        if(!lowerAnchorScale.HasValue)layer.Material.SetShaderParameter(BackgroundBandWidth,layer.GradientBandWidth);
        if (ActiveGradient?.View is { } previous) previous.Visible=false;
        ActiveGradient=layer;
        if(ActivePanorama is {} panorama) {layer.Height=panorama.Height;layer.Distance=panorama.Distance;panorama.View!.Visible=true;}
        layer.Material.SetShaderParameter(BackgroundTopColor,top); layer.Material.SetShaderParameter(BackgroundMiddleColor,middle); layer.Material.SetShaderParameter(BackgroundBottomColor,bottom);
        BackdropEnabled=true; layer.View.Visible=true; return Error.Ok;
    }

    public void PrepareEnvironment()
    {
        if (FieldEnvironment != null) return;
        ScreenBackground = ProjectSettings.GetSetting("rendering/environment/defaults/default_clear_color",Colors.Black).AsColor();
        FieldEnvironment = new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Wol.Engine.Display.DisplaySpace.EnvironmentColor(ScreenBackground) } };
        // Display space (Wol.Engine.Display.DisplaySpace): the 3D picture ends with the decode of its display values.
        Wol.Engine.Display.DisplaySpace.PrepareEnvironment(FieldEnvironment.Environment);
        AddChild(FieldEnvironment);
    }
    private readonly System.Collections.Generic.Dictionary<string,OmniLight3D> _pointLights=new();
    private readonly System.Collections.Generic.Dictionary<string,DistanceLightColor> _distanceLightColors=new();
    public Error PreparePointLight(string actor)
    {
        if(!Actors.TryGetValue(actor,out var owner))return Error.DoesNotExist;
        if(!_pointLights.ContainsKey(actor)) {var light=new OmniLight3D {Name="PointLight",Visible=false};owner.AddChild(light);_pointLights.Add(actor,light);}
        return Error.Ok;
    }
    public Error SetPointLight(string actor,bool enabled,Color color,float radius)
    {
        if(!Actors.TryGetValue(actor,out var owner) || !_pointLights.TryGetValue(actor,out var light))return Error.DoesNotExist;
        if(!float.IsFinite(radius) || radius<0 || !float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B))return Error.InvalidParameter;
        light.LightColor=Wol.Engine.Display.DisplaySpace.EnvironmentColor(color);light.OmniRange=Math.Max(radius,.001f);light.Visible=enabled;owner.Visible=enabled;return Error.Ok;
    }
    public void PrepareDirectionalLight(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (DirectionalLights.ContainsKey(id)) return;
        var light = new DirectionalLight3D(); AddChild(light); DirectionalLights.Add(id, light);
        _distanceLightColors.Add(id,new());
    }
    /// <summary>Drive one light's colour from an actor's distance to an authored origin.</summary>
    public Error SetDirectionalLightDistance(string id,Color? start=null,Color? end=null,float? range=null,Vector3? origin=null,string? actor=null,bool? enabled=null,float? quantum=null,bool linearColor=false)
    {
        if(!_distanceLightColors.TryGetValue(id,out var track))return Error.DoesNotExist;
        if(start is {} first && (!float.IsFinite(first.R) || !float.IsFinite(first.G) || !float.IsFinite(first.B)) || end is {} last && (!float.IsFinite(last.R) || !float.IsFinite(last.G) || !float.IsFinite(last.B)) || range is {} radius && (!float.IsFinite(radius) || radius<=0) || origin is {} point && !point.IsFinite() || quantum is {} precision && (!float.IsFinite(precision) || precision<0))return Error.InvalidParameter;
        Node3D? target=track.Target;
        if(actor!=null && actor!="" && !Actors.TryGetValue(actor,out target))return Error.DoesNotExist;
        if(actor=="")target=null;
        if(start.HasValue)track.Start=start.Value;if(end.HasValue)track.End=end.Value;
        if(range.HasValue)track.Range=range.Value;if(origin.HasValue)track.Origin=origin.Value;
        if(quantum.HasValue)track.Quantum=quantum.Value;
        track.Target=target;if(enabled.HasValue)track.Enabled=enabled.Value;track.LinearColor=linearColor;
        return Error.Ok;
    }
    public Error SetDirectionalLight(string id, Color? color = null, Vector3? direction = null, bool linearColor = false)
    {
        if (color is { } tint && (!float.IsFinite(tint.R) || !float.IsFinite(tint.G) || !float.IsFinite(tint.B) || !float.IsFinite(tint.A)) || direction is { } vector && !vector.IsFinite()) return Error.InvalidParameter;
        if (!DirectionalLights.TryGetValue(id, out var light)) return Error.DoesNotExist;
        if (color is { } value) light.LightColor = Wol.Engine.Display.DisplaySpace.EnvironmentColor(linearColor ? value.LinearToSrgb() : value);
        if (direction is { } facing && !facing.IsZeroApprox()) light.LookAtFromPosition(Vector3.Zero, -facing, Math.Abs(facing.Normalized().Y) > .99f ? Vector3.Forward : Vector3.Up);
        return Error.Ok;
    }
    public Error SetAmbientLight(Color color, bool linearColor = false)
    {
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A)) return Error.InvalidParameter;
        if (FieldEnvironment == null) return Error.Unconfigured;
        var environment = FieldEnvironment.Environment; environment.AmbientLightSource = Godot.Environment.AmbientSource.Color;
        environment.AmbientLightColor = Wol.Engine.Display.DisplaySpace.EnvironmentColor(linearColor ? color.LinearToSrgb() : color); environment.AmbientLightEnergy = 1; return Error.Ok;
    }
    public Error SetDepthFog(Color color, float near, float far,float minimumSpan=0,bool affectBackground=true,float strength=1,float curve=1)
    {
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A) || !float.IsFinite(near) || !float.IsFinite(far) || !float.IsFinite(minimumSpan) || minimumSpan<0 || minimumSpan==0 && far<=near || !(strength>=0 && strength<=1) || !(curve>0) || !float.IsFinite(curve)) return Error.InvalidParameter;
        if (FieldEnvironment == null) return Error.Unconfigured;
        var environment = FieldEnvironment.Environment; environment.FogMode = Godot.Environment.FogModeEnum.Depth; environment.FogEnabled = true;
        environment.FogSkyAffect=affectBackground?1:0;environment.FogLightColor = Wol.Engine.Display.DisplaySpace.EnvironmentColor(color);if(far-near>=minimumSpan){environment.FogDepthBegin = near;environment.FogDepthEnd = far;}environment.FogSunScatter = 0;
        // A depth fog's density is the share of its colour at the far end (Godot's own default, 0.01, all but hides it).
        environment.FogDensity = strength; environment.FogDepthCurve = curve; return Error.Ok;
    }
    public Error ShakeCamera(Vector3 amplitude, int ticks = 1, CameraShakePattern pattern = Wol.Engine.World.CameraShakePattern.Random, int period = 2, CameraShakeSpace space = Wol.Engine.World.CameraShakeSpace.World)
    {
        if (!amplitude.IsFinite() || pattern is not (Wol.Engine.World.CameraShakePattern.Random or Wol.Engine.World.CameraShakePattern.Alternate) || space is not (Wol.Engine.World.CameraShakeSpace.World or Wol.Engine.World.CameraShakeSpace.View)) return Error.InvalidParameter;
        if (CameraShakeAmplitude.IsZeroApprox() && !CameraShakeTrack.Active) CameraShakePhase = 0;
        CameraShakePattern = pattern; CameraShakePeriod = Math.Max(1, period); CameraShakeSpace = space;
        CameraShakeTrack = new(CameraShakeAmplitude, amplitude, PresentationTick, ticks); return Error.Ok;
    }
    /// <summary>
    /// Shakes the eye and target in a wave of <paramref name="cycles"/> over the ticks, by the amplitude under its
    /// envelope, along each point's axes (each -1, 0 or 1). An amplitude of 0 stops it.
    /// </summary>
    public Error ShakeCameraWave(int cycles, float amplitude, Vector3 eyeAxes, Vector3 targetAxes, CameraShakeEnvelope envelope, int ticks)
    {
        if (!float.IsFinite(amplitude) || !eyeAxes.IsFinite() || !targetAxes.IsFinite() || ticks < 0) return Error.InvalidParameter;
        CameraWave = (cycles, amplitude, envelope, eyeAxes, targetAxes, 0, amplitude == 0 ? 0 : ticks);
        return Error.Ok;
    }
    /// <summary>Whether the wave shake is still running.</summary>
    public bool CameraWaving => CameraWave.Tick < CameraWave.Ticks;
    public Error PauseActorClock(int ticks)
    {
        if (ticks < 0) return Error.InvalidParameter;
        _actorPauseTicks = ticks; return Error.Ok;
    }
}
