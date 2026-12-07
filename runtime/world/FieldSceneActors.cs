using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public readonly record struct ActorFacing(float Radians, int Sector);
public enum ActorAimKind : byte { Point, Actor, MotionDestination }
public readonly record struct ActorAim(ActorAimKind Kind, Vector3 Position = default, string Target = "");
public readonly record struct ActorAimMotion(double? Rate = null, int Ticks = 0, double DistanceRate = 0, double DistanceGrowth = 0, double DistanceBias = 0, bool Away = false);

public partial class FieldScene
{
    /// <summary>
    /// Adds an actor the game places after the scene is loaded: a node of its own, drawn with a model the scene has
    /// already loaded. A script that places its actors as it runs uses this to put them in the scene. An actor with no
    /// model of its own (-1) is drawn by a rig the game attaches to it.
    /// </summary>
    /// <param name="actorId">The actor's name, which the scene knows it by.</param>
    /// <param name="model">The model the actor is drawn with, as <see cref="ModelMeshes"/> holds it; -1 for an actor a rig draws.</param>
    /// <param name="position">Where the actor stands.</param>
    /// <param name="body">The actor's own rotation, when it does not stand straight.</param>
    public Error AddActor(string actorId, int model, Vector3 position, Basis? body = null)
    {
        if (actorId.Length == 0 || Actors.ContainsKey(actorId)) return Error.InvalidData;
        if (model < -1 || model >= ModelMeshes.Count) return Error.InvalidData;
        if (!position.IsFinite()) return Error.InvalidParameter;
        var actor = new Node3D { Name = "Actor" + actorId, Position = position };
        if (body is { } rotation) actor.Basis = rotation;
        Geometry.AddChild(actor); Actors[actorId] = actor;
        if (model >= 0)
        {
            var instance = new ModelInstance { Name = "Model", Mesh = ModelMeshes[model] };
            actor.AddChild(instance); _modelViews.Add((actorId, instance, instance.Basis, true));
            var transformed = actor.Transform * instance.Transform * instance.Mesh.GetAabb();
            Bounds = HasBounds ? Bounds.Merge(transformed) : transformed; HasBounds = true;
        }
        PrepareActorPresentation(actorId);
        _presentation?.PreparePresentationPose(actor);
        return Error.Ok;
    }

    public Error PrepareActorAim(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!_actorHeadingStates.ContainsKey(actorId)) _actorHeadingStates.Add(actorId, new());
        ActorHeadingJobs.EnsureCapacity(Actors.Count); ActorHeadings.EnsureCapacity(Actors.Count); return Error.Ok;
    }

    public Error PrepareActorMovement(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!ActorPhysics.ContainsKey(actorId)) ActorPhysics.Add(actorId, new());
        if (!ActorSteering.ContainsKey(actorId)) ActorSteering.Add(actorId, new());
        ActorSpeeds.EnsureCapacity(Actors.Count); ActorTurnRates.EnsureCapacity(Actors.Count); ActorHeadings.EnsureCapacity(Actors.Count);
        ActorInteractionOffsets.EnsureCapacity(Actors.Count); ActorZones.EnsureCapacity(Actors.Count);
        return Error.Ok;
    }

    public Error SetActorPhysics(string actorId, bool? ground = null, bool? elevation = null, bool? walkmesh = null,
        bool? collision = null, int? movementClass = null, float? restitution = null)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (restitution is { } bounce && (!float.IsFinite(bounce) || bounce is < 0 or > 1) || movementClass is < 0) return Error.InvalidParameter;
        if (!ActorPhysics.TryGetValue(actorId, out var state)) { state = new(); ActorPhysics.Add(actorId, state); }
        if (ground.HasValue) state.Ground = ground.Value;
        if (elevation.HasValue) state.Elevation = elevation.Value;
        if (walkmesh.HasValue) state.Walkmesh = walkmesh.Value;
        if (collision.HasValue) state.Collision = collision.Value;
        if (movementClass.HasValue) state.MovementClass = movementClass.Value;
        if (restitution.HasValue) state.Restitution = restitution.Value;
        return Error.Ok;
    }

    public Error SetActorSpeed(string actorId, float speed)
    {
        if (!float.IsFinite(speed)) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        ActorSpeeds[actorId] = Math.Max(.01f, speed); return Error.Ok;
    }

    public Error SetActorTurnRate(string actorId, float radiansPerTick)
    {
        if (!float.IsFinite(radiansPerTick) || radiansPerTick < 0) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        ActorTurnRates[actorId] = radiansPerTick; return Error.Ok;
    }

    public Error SetActorInteractionOffset(string actorId, Vector3 direction, float distance)
    {
        if (!direction.IsFinite() || !float.IsFinite(distance)) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses();
        var offset = actor.Basis * direction * distance;
        if (!offset.IsFinite()) return Error.InvalidParameter;
        ActorInteractionOffsets[actorId] = offset; return Error.Ok;
    }

    /// <summary>The installed polygon is immutable for this field's lifetime and shared by its command.</summary>
    public Error SetActorMovementZone(string actorId, PolygonRegion polygon)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (polygon == null || polygon.PlaneHeight != null) return Error.InvalidParameter;
        ActorZones[actorId] = polygon; return Error.Ok;
    }

    public Error SteerActor(string actorId, int period, float turnRadians, float turnProbability, bool stopWhenStraight)
    {
        if (period < 1 || !float.IsFinite(turnRadians) || !float.IsFinite(turnProbability) || turnProbability is < 0 or > 1) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!ActorSteering.TryGetValue(actorId, out var steering)) { steering = new(); ActorSteering.Add(actorId, steering); }
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        if (++steering.Calls % period == 0)
        {
            if (ParticleRandom.Randf() < turnProbability)
            {
                ActorHeadings[actorId] = ActorHeadings.GetValueOrDefault(actorId) + turnRadians * (ParticleRandom.Randi() % 2 != 0 ? -1 : 1);
                steering.Walking = true;
            }
            else if (stopWhenStraight) steering.Walking = false;
        }
        if (steering.Walking)
        {
            float heading = ActorHeadings.GetValueOrDefault(actorId);
            MoveActor(new(Mathf.Sin(heading), 0, Mathf.Cos(heading)), 1 / PresentationHz, actorId);
        }
        UpdateCharacterDirection(actorId, steering.Walking); return Error.Ok;
    }

    public Error SetActorCollisionLayers(string actorId, CollisionLayerRules rules)
    {
        if (rules == null) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        ActorCollisionLayers[actorId] = rules; return Error.Ok;
    }
    /// <summary>
    /// Lights an actor: every material on it takes its own colour (as it was when first lit) times the light, so a
    /// light of white leaves it as made.
    /// </summary>
    public Error SetActorLight(string actorId, Color light)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (!float.IsFinite(light.R) || !float.IsFinite(light.G) || !float.IsFinite(light.B)) return Error.InvalidParameter;
        foreach (var node in actor.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mesh = ((MeshInstance3D)node).Mesh;
            if (mesh == null) continue;
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                if (mesh.SurfaceGetMaterial(surface) is not StandardMaterial3D material) continue;
                if (!_litMaterials.TryGetValue(material, out var own)) _litMaterials.Add(material, own = material.AlbedoColor);
                material.AlbedoColor = new Color(own.R * light.R, own.G * light.G, own.B * light.B, own.A);
            }
        }
        return Error.Ok;
    }
    private readonly Dictionary<StandardMaterial3D, Color> _litMaterials = new();

    /// <summary>
    /// Multiplies the actor's surfaces by <paramref name="colour"/>, alpha included, each surface through a copy of its
    /// material that the actor alone draws (made the first time, and kept until the actor is removed). A surface whose
    /// material is not a standard one takes the colour's red, green and blue as its tint ("wol_tint"); one lit by a vertex
    /// light (SetVertexLight) also fades by the colour's alpha while it is below 1, drawn through its own copy of its lit
    /// material (which takes the lit material's light and the alpha each time): its nearest side alone, blended.
    /// </summary>
    public Error SetActorColour(string actorId, Color colour)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (!float.IsFinite(colour.R) || !float.IsFinite(colour.G) || !float.IsFinite(colour.B) || !float.IsFinite(colour.A)) return Error.InvalidParameter;
        if (!_actorColours.TryGetValue(actorId, out var own))
        {
            own = new();
            foreach (var node in actor.FindChildren("*", "MeshInstance3D", true, false))
            {
                var instance = (MeshInstance3D)node;
                if (instance.Mesh == null) continue;
                for (int surface = 0; surface < instance.Mesh.GetSurfaceCount(); surface++)
                {
                    var material = instance.GetActiveMaterial(surface);
                    if (material is StandardMaterial3D standard)
                    {
                        // The actor's colour is its own: a field light (SetFieldLight) tints the field's materials, not
                        // it, so its copy starts from the colour the model was made with.
                        var copy = (StandardMaterial3D)standard.Duplicate();
                        instance.SetSurfaceOverrideMaterial(surface, copy);
                        own.Add((instance, surface, copy, _litMaterials.TryGetValue(standard, out var made) ? made : standard.AlbedoColor, standard.Transparency, null));
                    }
                    else own.Add((instance, surface, null, Colors.White, BaseMaterial3D.TransparencyEnum.Disabled, null));
                }
            }
            _actorColours[actorId] = own;
        }
        for (int index = 0; index < own.Count; index++)
        {
            var (instance, surface, copy, albedo, transparency, faded) = own[index];
            if (copy == null)
            {
                instance.SetInstanceShaderParameter(RigTintParameter, new Vector3(colour.R, colour.G, colour.B));
                if (colour.A < 1f && instance.Mesh?.SurfaceGetMaterial(surface) is ShaderMaterial lit && VertexLitSource(lit) is { } source)
                {
                    // Drawn after the scene's other translucent surfaces (screen polygons among them), which the opaque
                    // surface it stands in for hid where it lay over them: first its depth alone (drawn with no alpha),
                    // then its colour where it is the nearest, so the model shows only its near side as it fades.
                    if (faded == null)
                    {
                        var shader = VertexLightShader(source, fading: true);
                        faded = new ShaderMaterial { Shader = shader, RenderPriority = (int)Material.RenderPriorityMax - 1 };
                        faded.NextPass = new ShaderMaterial { Shader = shader, RenderPriority = (int)Material.RenderPriorityMax };
                    }
                    var shown = (ShaderMaterial)faded.NextPass;
                    foreach (var uniform in lit.Shader.GetShaderUniformList())
                    {
                        string name = (string)uniform.AsGodotDictionary()["name"];
                        var value = lit.GetShaderParameter(name);
                        faded.SetShaderParameter(name, value); shown.SetShaderParameter(name, value);
                    }
                    faded.SetShaderParameter(VertexLightAlpha, 0f);
                    shown.SetShaderParameter(VertexLightAlpha, colour.A);
                    if (instance.GetSurfaceOverrideMaterial(surface) != faded) instance.SetSurfaceOverrideMaterial(surface, faded);
                }
                else if (faded != null && instance.GetSurfaceOverrideMaterial(surface) == faded) instance.SetSurfaceOverrideMaterial(surface, null);
                own[index] = (instance, surface, copy, albedo, transparency, faded);
                continue;
            }
            copy.AlbedoColor = new Color(albedo.R * colour.R, albedo.G * colour.G, albedo.B * colour.B, albedo.A * colour.A);
            // A surface cut by its texture's alpha fades as an opaque one does: blended by its texels' alpha times the
            // colour's, not cut where that product falls under the threshold, which would take it all away at once
            // halfway through its fade.
            bool fades = colour.A < 1f && transparency is BaseMaterial3D.TransparencyEnum.Disabled
                or BaseMaterial3D.TransparencyEnum.AlphaScissor or BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
            copy.Transparency = fades ? BaseMaterial3D.TransparencyEnum.Alpha : transparency;
            // An opaque surface fading is drawn as a vertex-lit one is: after the other translucent surfaces, writing its depth.
            // A cut one writes none, so that where its texels are clear it hides nothing drawn after it.
            var made = instance.Mesh?.SurfaceGetMaterial(surface) as BaseMaterial3D;
            copy.RenderPriority = fades ? (int)Material.RenderPriorityMax : made?.RenderPriority ?? 0;
            copy.DepthDrawMode = !fades ? made?.DepthDrawMode ?? BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly
                : transparency == BaseMaterial3D.TransparencyEnum.Disabled ? BaseMaterial3D.DepthDrawModeEnum.Always : BaseMaterial3D.DepthDrawModeEnum.Disabled;
        }
        return Error.Ok;
    }
    /// <summary>The surfaces each actor coloured by <see cref="SetActorColour"/> draws: its own copy of the material (null
    /// for one that is not standard), the colour and transparency the copy was made with, and the copy of a vertex-lit
    /// surface's material it draws while it fades (its depth, then its colour as the next pass).</summary>
    private readonly Dictionary<string, List<(MeshInstance3D Instance, int Surface, StandardMaterial3D? Copy, Color Albedo, BaseMaterial3D.TransparencyEnum Transparency, ShaderMaterial? Faded)>> _actorColours = new();

    /// <summary>Leaves out the room's models nearer the eye than the distance, pixel by pixel (none at 0); the rigs are kept.</summary>
    public void SetFieldNearCut(float distance)
    {
        var rigs = new HashSet<StandardMaterial3D>();
        foreach (var rig in Rigs.Values) rigs.UnionWith(rig.Materials);
        foreach (var material in Materials)
        {
            if (rigs.Contains(material)) continue;
            material.DistanceFadeMode = distance > 0 ? BaseMaterial3D.DistanceFadeModeEnum.PixelDither : BaseMaterial3D.DistanceFadeModeEnum.Disabled;
            material.DistanceFadeMinDistance = distance;
            material.DistanceFadeMaxDistance = distance + 0.001f;
        }
    }

    /// <summary>
    /// Lights the field itself: every material of the room's models takes its own colour (as when first lit) times the
    /// light, except the rigs' and those of the actors named, which stay as they are lit.
    /// </summary>
    public Error SetFieldLight(Color light, IEnumerable<string>? keepLit = null)
    {
        if (!float.IsFinite(light.R) || !float.IsFinite(light.G) || !float.IsFinite(light.B)) return Error.InvalidParameter;
        var kept = new HashSet<StandardMaterial3D>();
        foreach (var rig in Rigs.Values) kept.UnionWith(rig.Materials);
        if (keepLit != null)
            foreach (string id in keepLit)
                if (Actors.TryGetValue(id, out var actor))
                    foreach (var node in actor.FindChildren("*", "MeshInstance3D", true, false))
                        if (((MeshInstance3D)node).Mesh is { } mesh)
                            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                                // A surface lit per vertex wears its lit copy (SetVertexLight); its own material is the copy's source.
                                if (mesh.SurfaceGetMaterial(surface) is StandardMaterial3D material) kept.Add(material);
                                else if (mesh.SurfaceGetMaterial(surface) is ShaderMaterial lit && VertexLitSource(lit) is { } source) kept.Add(source);
        foreach (var material in Materials)
        {
            if (kept.Contains(material)) continue;
            if (!_litMaterials.TryGetValue(material, out var own)) _litMaterials.Add(material, own = material.AlbedoColor);
            material.AlbedoColor = new Color(own.R * light.R, own.G * light.G, own.B * light.B, own.A);
        }
        return Error.Ok;
    }

    /// <summary>Shows or hides an actor: its model, rig or whatever stands on it.</summary>
    public Error SetActorVisible(string actorId, bool visible)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (actor.Visible != visible) { actor.Visible = visible; _presentationDirty = true; }
        return Error.Ok;
    }

    /// <summary>
    /// Binds an actor's model to a skeleton, so that the model's vertices follow the skeleton's bones. The model keeps
    /// its own place: the skin carries the pose the vertices were made for, and the skeleton the bones move them by.
    /// </summary>
    /// <param name="actorId">The actor's name.</param>
    /// <param name="skin">The skin that binds the model's vertices to the skeleton's bones.</param>
    /// <param name="skeleton">The path from the actor's model to the skeleton that moves it.</param>
    public Error SetActorSkin(string actorId, Skin skin, NodePath skeleton)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        foreach (Node child in actor.GetChildren())
            if (child is MeshInstance3D view)
            {
                // The path is kept from the mesh to its skeleton, so the actor can move to another parent (camera space)
                // and still be posed.
                view.Skin = skin;
                view.Skeleton = view.GetNodeOrNull(skeleton) is { } target ? view.GetPathTo(target) : skeleton;
                return Error.Ok;
            }
        return Error.DoesNotExist;
    }

    /// <summary>
    /// Shows one surface of an actor's model, or hides it. The surface is the model's own, as the game built it: the
    /// game names the surface it wants hidden, and the engine hides it as the engine draws it.
    /// </summary>
    /// <param name="actorId">The actor's name.</param>
    /// <param name="surface">The surface of the actor's model.</param>
    /// <param name="visible">Whether the surface is shown.</param>
    public Error SetActorSurfaceVisible(string actorId, int surface, bool visible)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        foreach (var view in _modelViews)
            if (view.Actor == actorId && view.Model && view.View is ModelInstance model) return model.SetSurfaceVisible(surface, visible);
        return Error.DoesNotExist;
    }

    public Error RotateActor(string actorId, Vector3.Axis axis, float radians, bool relative = true)
    {
        if (axis is not (Vector3.Axis.X or Vector3.Axis.Y or Vector3.Axis.Z) || !float.IsFinite(radians)) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        var rotation = actor.Rotation; rotation[(int)axis] = (relative ? rotation[(int)axis] : 0) + radians; actor.Rotation = rotation; return Error.Ok;
    }
    public Error SetActorModelRotation(string actorId, Vector3.Axis axis, float radians)
    {
        if (axis is not (Vector3.Axis.X or Vector3.Axis.Y or Vector3.Axis.Z) || !float.IsFinite(radians)) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        var rotation = new Basis(axis == Vector3.Axis.X ? Vector3.Right : axis == Vector3.Axis.Y ? Vector3.Up : Vector3.Back, radians);
        bool found = false;
        foreach (var view in _modelViews)
            if (view.Actor == actorId && view.Model)
            {
                view.View.Basis = view.BindBasis * rotation; found = true;
                if (ModelScreenScales.TryGetValue(actorId, out var scale)) { scale.Pose = new(view.View.Basis, scale.Pose.Origin); ModelScreenScales[actorId] = scale; }
            }
        return found ? Error.Ok : Error.DoesNotExist;
    }
    public bool TryGetActorModelRotation(string actorId, out Vector3 rotation)
    {
        rotation = default;
        if (!Actors.TryGetValue(actorId, out var actor)) return false;
        _presentation?.RestorePresentationPoses();
        foreach (var view in _modelViews)
            if (view.Actor == actorId && view.Model)
            {
                rotation = (actor.Basis * view.BindBasis.Inverse() * view.View.Basis).Orthonormalized().GetEuler();
                return true;
            }
        rotation = actor.Rotation; return true;
    }
    public bool TryGetActorModelTransform(string actorId, out Transform3D transform)
    {
        transform = default;
        if (!Actors.TryGetValue(actorId, out var actor)) return false;
        _presentation?.RestorePresentationPoses();
        foreach (var view in _modelViews)
            if (view.Actor == actorId && view.Model) { transform = view.View.GlobalTransform; return true; }
        transform = actor.GlobalTransform; return true;
    }
    public Error AimActor(string actorId, in ActorAim aim, in ActorAimMotion motion = default)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if (aim.Kind is not (ActorAimKind.Point or ActorAimKind.Actor or ActorAimKind.MotionDestination) || !aim.Position.IsFinite() || motion.Ticks < 0 ||
            motion.Rate.HasValue && (!double.IsFinite(motion.Rate.Value) || motion.Rate.Value < 0) ||
            !double.IsFinite(motion.DistanceRate) || !double.IsFinite(motion.DistanceGrowth) || !double.IsFinite(motion.DistanceBias)) return Error.InvalidParameter;
        Vector3 point = aim.Position; Node3D? targetActor = null;
        if (aim.Kind == ActorAimKind.Actor)
        {
            if (!Actors.TryGetValue(aim.Target, out var target)) return Error.DoesNotExist;
            targetActor = target;
        }
        else if (aim.Kind == ActorAimKind.MotionDestination)
        {
            if (!ActorMotion.TryGetValue(actorId, out var capturedMotion) || !capturedMotion.Destination.HasValue) return Error.InvalidData;
            point = capturedMotion.Destination.Value;
        }
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        if (targetActor != null) point = targetActor.Position;
        var offset = point - actor.Position;
        if (new Vector2(offset.X, offset.Z).IsZeroApprox()) return Error.Ok;
        float heading = Mathf.Atan2(offset.X, offset.Z) + (motion.Away ? Mathf.Pi : 0);
        if (motion.Rate.HasValue || motion.Ticks > 0)
        {
            if (!_actorHeadingStates.TryGetValue(actorId, out var state)) return Error.Unconfigured;
            if (motion.Rate.HasValue) state.Track(aim.Kind == ActorAimKind.Actor ? aim.Target : "", point, motion.Rate.Value, motion.DistanceRate, motion.DistanceGrowth, motion.DistanceBias, motion.Away ? Mathf.Pi : 0, offset.Length());
            else
            {
                float start = ActorHeadings.GetValueOrDefault(actorId);
                state.Interpolate(start, start + Mathf.Wrap(heading - start, -Mathf.Pi, Mathf.Pi), ActorPresentationTick, motion.Ticks);
            }
            ActorHeadingJobs[actorId] = state;
        }
        else { ActorHeadingJobs.Remove(actorId); UpdateCharacterDirection(actorId, false, heading); }
        return Error.Ok;
    }

    /// <summary>
    /// Turns an actor to a heading over <paramref name="ticks"/> presentation ticks, evenly: the shorter way when
    /// <paramref name="direction"/> is 0, otherwise the way it gives (1 increasing, -1 decreasing the heading), however
    /// far that is. With no ticks the actor faces it at once. <see cref="WaitForActorMotion"/> sees the turn while it lasts.
    /// </summary>
    public Error TurnActor(string actorId, float radians, int ticks, int direction = 0)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!float.IsFinite(radians) || ticks < 0 || direction is < -1 or > 1) return Error.InvalidParameter;
        if (!_actorHeadingStates.TryGetValue(actorId, out var state)) return Error.Unconfigured;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        float start = ActorHeadings.GetValueOrDefault(actorId), delta = Mathf.PosMod(radians - start, Mathf.Tau);
        if (direction < 0 || direction == 0 && delta > Mathf.Pi) delta -= Mathf.Tau;
        if (ticks == 0 || delta == 0) { ActorHeadingJobs.Remove(actorId); UpdateCharacterDirection(actorId, false, Mathf.Wrap(radians, -Mathf.Pi, Mathf.Pi)); return Error.Ok; }
        state.Interpolate(start, start + delta, ActorPresentationTick, ticks);
        ActorHeadingJobs[actorId] = state;
        return Error.Ok;
    }
    public Error SetActorBounds(string actorId, ActorBoundsShape? shape = null, float? width = null, float? depth = null, float? height = null, float? radius = null)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (shape.HasValue && shape.Value is not (ActorBoundsShape.Capsule or ActorBoundsShape.Box) ||
            width.HasValue && (!float.IsFinite(width.Value) || width.Value < 0) ||
            depth.HasValue && (!float.IsFinite(depth.Value) || depth.Value < 0) ||
            height.HasValue && (!float.IsFinite(height.Value) || height.Value < 0) ||
            radius.HasValue && (!float.IsFinite(radius.Value) || radius.Value < 0)) return Error.InvalidParameter;
        if (!ActorBounds.TryGetValue(actorId, out var volume)) { volume = new(); ActorBounds.Add(actorId, volume); }
        if (shape.HasValue) volume.Shape = shape.Value;
        if (width.HasValue) volume.Width = width.Value;
        if (depth.HasValue) volume.Depth = depth.Value;
        if (height.HasValue) volume.Height = height.Value;
        if (radius.HasValue) volume.Radius = radius.Value;
        return Error.Ok;
    }
    public Error SetActorInteraction(string actorId, bool? enabled = null, float? facingRadians = null)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (facingRadians.HasValue && (!float.IsFinite(facingRadians.Value) || facingRadians.Value < 0 || facingRadians.Value > Mathf.Pi)) return Error.InvalidParameter;
        if (enabled.HasValue) ActorInteractions[actorId] = enabled.Value;
        if (facingRadians.HasValue) ActorInteractionAngles[actorId] = facingRadians.Value;
        return Error.Ok;
    }
    public void SetControlEnabled(bool enabled)
    {
        _presentation?.RestorePresentationPoses(); _presentationDirty = true; ControlEnabled = enabled;
        if (!enabled)
        {
            _controlPending = _controlJump = false;
            if (ActorPhysics.TryGetValue(PlayerId, out var body) && body.Jump.Active)
            {
                if (ActorForcedAnimations.GetValueOrDefault(PlayerId, "") == body.Jump.Animation) ActorForcedAnimations.Remove(PlayerId);
                body.Jump = default;
            }
        }
        if (enabled && PlayerId != "") { var surface = SurfacePosition(Actors[PlayerId].Position); if (surface.Ok) PlayerTriangle = surface.Triangle; }
    }
    public Error SetActorPosition(string actorId, Vector3 position,bool relative=false)
    {
        if (!position.IsFinite()) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses();
        if(relative)position+=actor.Position;
        if(!position.IsFinite())return Error.InvalidParameter;
        _presentationDirty = true; actor.Position = position;
        _presentationSnaps.Add(actorId); actor.ResetPhysicsInterpolation();
        if (ActorJobs.TryGetValue(actorId, out var travel)) FinishActorTravel(travel, ActorTravelEnd.Interrupted);
        return Error.Ok;
    }
    public Error SetActorPosition(string actorId, Vector3 anchor, float radius, float epsilon)
    {
        if (!anchor.IsFinite() || !float.IsFinite(radius) || !float.IsFinite(epsilon)) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); var offset = actor.Position - anchor;
        return SetActorPosition(actorId, anchor + offset * radius / Math.Max(.000001f, offset.Length() + epsilon));
    }
    public Error GroundActor(string actorId)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        int layer = ActorWalkmeshes.GetValueOrDefault(actorId); if (layer < 0 || layer >= WalkmeshLayers.Length) return Error.InvalidData;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        var surface = SurfacePosition(actor.Position, -1, WalkmeshLayers[layer]); if (surface.Ok) actor.Position = surface.Position; return Error.Ok;
    }
    public Error SetActorWalkmesh(string actorId, int layer,bool requireSurface=true)
    {
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        if ((uint)layer >= WalkmeshLayers.Length) return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses();
        var selected = WalkmeshLayers[layer]; var surface = SurfacePosition(actor.Position, -1, selected);
        if (actorId == PlayerId && !surface.Ok && requireSurface) return Error.InvalidData;
        ActorWalkmeshes[actorId] = layer;
        if (surface.Ok) actor.Position = surface.Position;
        if (actorId == PlayerId) { WalkLayer = selected; PlayerTriangle = surface.Triangle; }
        _presentationDirty = true; return Error.Ok;
    }
    public bool TryGetActorFacing(string actorId, out ActorFacing facing)
    {
        facing = default; if (!Actors.ContainsKey(actorId)) return false;
        if(CpuTimings!=null)CpuTimings.FacingQueries++;
        float radians = ActorHeadings.GetValueOrDefault(actorId); facing = new(radians, Mathf.PosMod((int)Mathf.Round(radians * 4 / Mathf.Pi), 8)); return true;
    }
    public Error SetActorFacingLock(string actorId,bool locked)
    {
        if (!Actors.ContainsKey(actorId) || !ActorPhysics.TryGetValue(actorId,out var body)) return Error.DoesNotExist;
        body.FixedFacing=locked?ActorHeadings.GetValueOrDefault(actorId):null;
        UpdateCharacterDirection(actorId,false); _presentationDirty=true; return Error.Ok;
    }
    public Error SetActorFacing(string actorId, float radians, bool relativeCamera = false)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        if (!float.IsFinite(radians)) return Error.InvalidParameter;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        if (relativeCamera) radians += Mathf.Atan2(Camera.Basis.Z.X, Camera.Basis.Z.Z);
        UpdateCharacterDirection(actorId, false, radians); return Error.Ok;
    }
    public Error SetActorAnimation(string actorId, string animation, bool defaultForIdle=false)
    {
        if (!CharacterSprites.ContainsKey(actorId)) return Error.DoesNotExist;
        if(defaultForIdle)
        {
            if(animation!="" && !_assignedCharacterAssets[actorId].Directions.ContainsKey(animation))return Error.Unavailable;
            SpriteStates[actorId].IdleAnimation=animation;return Error.Ok;
        }
        if(animation=="idle" && SpriteStates[actorId].IdleAnimation=="")return Error.Ok;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        ActorForcedAnimations[actorId] = animation; AnimationStates.Remove(actorId); UpdateCharacterDirection(actorId, false);
        return CharacterClips[actorId].ContainsKey(SpriteStates[actorId].Clip) ? Error.Ok : Error.Unavailable;
    }
    public Error RemoveActorAnimationBank(string actorId, string prefix)
    {
        if (!_assignedCharacterAssets.TryGetValue(actorId, out var bank)) return Error.DoesNotExist;
        bool contains = false; foreach (var clip in bank.Clips.Keys) if (clip.StartsWith(prefix, StringComparison.Ordinal)) { contains = true; break; }
        if (!contains) return ReleaseActorAnimation(actorId);
        var key = (bank, prefix);
        if (!_filteredCharacterAssets.TryGetValue(key, out var filtered))
        {
            filtered = bank.Compose(excludeAnimations: prefix); _filteredCharacterAssets.Add(key, filtered); CharacterAssets.Add(filtered);
        }
        ReleaseActorAnimation(actorId);
        return SetCharacter(actorId, filtered, preservePresentation: true);
    }
    /// <summary>
    /// Turns and scales an actor's rig models about their own origin, under its heading: a tilt, a lean, a stretch
    /// along one axis. Identity restores them as installed. Banks installed later take it too.
    /// </summary>
    public Error SetActorBody(string actorId, Basis body)
    {
        if (!body.X.IsFinite() || !body.Y.IsFinite() || !body.Z.IsFinite()) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        if (body.IsEqualApprox(Basis.Identity)) ActorBodies.Remove(actorId); else ActorBodies[actorId] = body;
        foreach (var installed in _rigBanks)
            if (installed.Key.Actor == actorId) installed.Value.Model.Transform = new Transform3D(body, Vector3.Zero) * installed.Value.ModelRest;
        return Error.Ok;
    }
    public Error SetActorScale(string actorId, float value)
    {
        if (!float.IsFinite(value)) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true; actor.Scale = Vector3.One * value; return Error.Ok;
    }
    /// <summary>Scale an actor's model independently on each axis, as source model matrices allow.</summary>
    public Error SetActorScale(string actorId, Vector3 value)
    {
        if (!value.IsFinite()) return Error.InvalidParameter;
        if (!Actors.TryGetValue(actorId, out var actor)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true; actor.Scale = value; return Error.Ok;
    }
    public Error SetActorTimeScale(string actorId, float value)
    {
        if (!float.IsFinite(value)) return Error.InvalidParameter;
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        ActorTimeScales[actorId] = Math.Max(.001f, value); return Error.Ok;
    }
    public Error ReleaseActorAnimation(string actorId)
    {
        if (!Actors.ContainsKey(actorId)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true; ActorForcedAnimations.Remove(actorId); UpdateCharacterDirection(actorId, false); return Error.Ok;
    }
}
