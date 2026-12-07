using System.Collections.Generic;
using Godot;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private static readonly StringName RigLightBackParameter = "wol_light_back", RigTintParameter = "wol_tint";
    private static readonly StringName[] RigLightDirectionParameters = { "wol_light_direction0", "wol_light_direction1", "wol_light_direction2" };
    private static readonly StringName RigLightColour1Parameter = "wol_light_colour1", RigLightColour2Parameter = "wol_light_colour2";
    private static readonly StringName ActorSpecularParameter = "wol_specular";

    /// <summary>Each actor's share of its highlights (SetActorSpecular), which the ordering's copies read each frame.</summary>
    private readonly Dictionary<string, float> _actorSpecular = new();

    /// <summary>
    /// How much of its specular light each vertex-lit surface the actor draws shows (1 all, 0 none), per drawn instance:
    /// a console may fade a model's highlights as it shrinks on the screen. Drawings the actor is given afterwards take it
    /// when it is set again. DoesNotExist for an unknown actor, InvalidParameter for a strength that is not finite or is
    /// negative.
    /// </summary>
    public Error SetActorSpecular(string actor, float strength)
    {
        if (!float.IsFinite(strength) || strength < 0f) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actor, out var node)) return Error.DoesNotExist;
        _actorSpecular[actor] = strength;
        foreach (var child in node.FindChildren("*", "GeometryInstance3D", true, false))
            ((GeometryInstance3D)child).SetInstanceShaderParameter(ActorSpecularParameter, strength);
        // A rig draws through banks of its own, apart from the actor's node.
        foreach (var bank in _rigBanks)
        {
            if (bank.Key.Actor != actor) continue;
            foreach (var child in bank.Value.FindChildren("*", "GeometryInstance3D", true, false))
                ((GeometryInstance3D)child).SetInstanceShaderParameter(ActorSpecularParameter, strength);
        }
        return Error.Ok;
    }

    /// <summary>
    /// One rig's own light on its vertex-lit surfaces (<see cref="SetVertexLight"/>), per drawn instance so two rigs sharing a
    /// model keep theirs: <paramref name="tint"/> multiplies each texel's colour before the shade (white: unchanged), and
    /// <paramref name="back"/> replaces the light's back colour in the shade (null: the light's own). Set on every mesh
    /// instance of every bank of the actor; surfaces drawn without the vertex light are not changed. DoesNotExist for an actor
    /// without a rig, InvalidParameter for a colour that is not finite.
    /// </summary>
    public Error SetRigLight(string actor, Color tint, Vector3? back)
    {
        if (!float.IsFinite(tint.R) || !float.IsFinite(tint.G) || !float.IsFinite(tint.B) || back is { } b && !b.IsFinite()) return Error.InvalidParameter;
        bool found = false;
        foreach (var bank in _rigBanks)
        {
            if (bank.Key.Actor != actor) continue;
            found = true;
            foreach (var node in bank.Value.FindChildren("*", "GeometryInstance3D", true, false))
            {
                var view = (GeometryInstance3D)node;
                view.SetInstanceShaderParameter(RigTintParameter, new Vector3(tint.R, tint.G, tint.B));
                view.SetInstanceShaderParameter(RigLightBackParameter, back is { } value ? new Vector4(value.X, value.Y, value.Z, 1) : Vector4.Zero);
            }
        }
        return found ? Error.Ok : Error.DoesNotExist;
    }

    /// <summary>
    /// One actor's own vertex light (<see cref="SetVertexLight"/>): its back colour, directions and colours replace the
    /// scene's on every vertex-lit surface drawn under the actor, per drawn instance so two actors sharing a model keep
    /// theirs; the scene's steps and limit still apply. Null gives the actor the scene's light again. The light's back
    /// colour takes the place of <see cref="SetRigLight"/>'s back. Drawings the actor is given afterwards take it when it
    /// is set again. DoesNotExist for an unknown actor, InvalidParameter for a light that is not valid.
    /// </summary>
    public Error SetActorVertexLight(string actor, VertexLight? light)
    {
        if (light != null && !light.IsValid) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actor, out var node)) return Error.DoesNotExist;
        foreach (var child in node.FindChildren("*", "GeometryInstance3D", true, false))
        {
            var view = (GeometryInstance3D)child;
            if (light == null)
            {
                view.SetInstanceShaderParameter(RigLightBackParameter, Vector4.Zero);
                view.SetInstanceShaderParameter(RigLightDirectionParameters[0], Vector4.Zero);
                continue;
            }
            view.SetInstanceShaderParameter(RigLightBackParameter, new Vector4(light.Back.X, light.Back.Y, light.Back.Z, 1));
            Vector3 Direction(int index) => index < light.Directions.Length ? light.Directions[index] : Vector3.Zero;
            Vector3 Colour(int index) => index < light.Colours.Length ? light.Colours[index] : Vector3.Zero;
            // Packed as the shader reads them (OwnLightUniforms): the first direction's w marks the actor's own light, the
            // first colour rides in the w of the second and third directions and of the second colour.
            Vector3 d0 = Direction(0), d1 = Direction(1), d2 = Direction(2), c0 = Colour(0), c1 = Colour(1);
            view.SetInstanceShaderParameter(RigLightDirectionParameters[0], new Vector4(d0.X, d0.Y, d0.Z, 1));
            view.SetInstanceShaderParameter(RigLightDirectionParameters[1], new Vector4(d1.X, d1.Y, d1.Z, c0.X));
            view.SetInstanceShaderParameter(RigLightDirectionParameters[2], new Vector4(d2.X, d2.Y, d2.Z, c0.Y));
            view.SetInstanceShaderParameter(RigLightColour1Parameter, new Vector4(c1.X, c1.Y, c1.Z, c0.Z));
            view.SetInstanceShaderParameter(RigLightColour2Parameter, Colour(2));
        }
        return Error.Ok;
    }
}
