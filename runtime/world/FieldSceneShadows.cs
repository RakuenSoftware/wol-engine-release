using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private static readonly StringName ShadowDecalParameter="decal", ShadowStrengthParameter="strength";
    private readonly Dictionary<string,MeshInstance3D> _actorShadows=new();
    /// <summary>The strength each shadow was last given (it stays on the instance), so a placement sends it only when it changed.</summary>
    private readonly Dictionary<MeshInstance3D,float> _shadowStrengths=new();
    private Shader? _shadowShader;
    /// <summary>Whether shadows take their decal's red, times their strength, off the screen's display values (as consoles that blend in them do) rather than subtracting in light.</summary>
    public bool ShadowsSubtractDisplay;
    public Error PrepareActorShadow(string actorId)
    {
        if (!Actors.TryGetValue(actorId,out var actor)) return Error.DoesNotExist;
        if (_actorShadows.ContainsKey(actorId)) return Error.Ok;
        var shadow=actor.GetNodeOrNull<MeshInstance3D>("Shadow");
        if (shadow==null)
        {
            if (ShadowTexture==null) return Error.FileMissingDependencies;
            _shadowShader??=new Shader { Code=ShadowsSubtractDisplay
                ? Wol.Engine.Display.DisplaySpace.WithFunctions("shader_type spatial;render_mode unshaded,depth_draw_never,cull_disabled,shadows_disabled;uniform sampler2D decal:filter_linear;uniform sampler2D screen:hint_screen_texture,filter_nearest;instance uniform float strength=1.0;void fragment(){vec4 d=texture(decal,UV);if(d.a<=0.0)discard;vec3 under=texture(screen,SCREEN_UV).rgb;vec3 shown=wol_display_space?under:wol_encode(under);ALBEDO=wol_out(max(shown-vec3(d.r*strength),vec3(0.0)));}")
                : "shader_type spatial;render_mode unshaded,blend_sub,depth_draw_never,cull_disabled;uniform sampler2D decal:filter_nearest;void fragment(){vec4 c=texture(decal,UV);ALBEDO=c.rgb;ALPHA=c.a;}" };
            var material=new ShaderMaterial { Shader=_shadowShader }; material.SetShaderParameter(ShadowDecalParameter,ShadowTexture);
            shadow=new MeshInstance3D { Name="Shadow",Mesh=new PlaneMesh { Size=ShadowSize },Position=new(0,.005f,0),MaterialOverride=material,Visible=false };
            actor.AddChild(shadow); _modelViews.Add((actorId,shadow,shadow.Basis,false));
        }
        _actorShadows.Add(actorId,shadow); return Error.Ok;
    }
    /// <summary>
    /// Places an actor's shadow where the game puts it (a whole transform in the field, so it may lie tipped on a
    /// slope), at a strength (1 full), shown or not.
    /// </summary>
    public Error PlaceActorShadow(string actorId, Transform3D transform, float strength, bool visible = true)
    {
        if (!_actorShadows.TryGetValue(actorId, out var shadow)) return Error.Unconfigured;
        if (!transform.Origin.IsFinite() || !float.IsFinite(strength)) return Error.InvalidParameter;
        shadow.TopLevel = true; shadow.Visible = visible;
        if (!visible) return Error.Ok;
        shadow.GlobalTransform = transform;
        if (!_shadowStrengths.TryGetValue(shadow, out var given) || given != strength) { shadow.SetInstanceShaderParameter(ShadowStrengthParameter, strength); _shadowStrengths[shadow] = strength; }
        return Error.Ok;
    }
    /// <summary>Lay each shown shadow on the walk surface below its actor, so a raised or airborne body keeps its
    /// shadow on the ground; without a surface below, the shadow stays at the actor's feet.</summary>
    private void PlaceActorShadows()
    {
        foreach (var pair in _actorShadows)
        {
            var shadow=pair.Value; if (shadow.TopLevel || !shadow.Visible || !Actors.TryGetValue(pair.Key,out var actor)) continue;
            int layer=ActorWalkmeshes.GetValueOrDefault(pair.Key); float height=.005f;
            if ((uint)layer<(uint)WalkmeshLayers.Length)
            {
                var surface=SurfacePosition(actor.Position,-1,WalkmeshLayers[layer]);
                float scale=actor.Scale.Y; if (surface.Ok && scale>.000001f) height=(surface.Position.Y-actor.Position.Y)/scale+.005f;
            }
            if (shadow.Position.Y!=height) shadow.Position=new(0,height,0);
        }
    }
    public Error SetActorShadowVisible(string actor,bool visible)
    {
        if (!_actorShadows.TryGetValue(actor,out var shadow)) return Error.Unconfigured;
        shadow.Visible=visible; return Error.Ok;
    }
}
