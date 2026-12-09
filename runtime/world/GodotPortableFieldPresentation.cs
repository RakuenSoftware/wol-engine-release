// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Wol.Engine.Flow;
using Wol.Engine.Imaging;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;
using NumVector2 = System.Numerics.Vector2;
using NumVector3 = System.Numerics.Vector3;
using NumVector4 = System.Numerics.Vector4;
using NumMatrix4x4 = System.Numerics.Matrix4x4;

namespace Wol.Engine.World;

/// <summary>
/// Godot host adapter implementing <see cref="IPortableFieldPresentation"/> over <see cref="IFieldPresentation"/>,
/// translating typed portable scene documents and <see cref="System.Numerics"/> vectors into Godot scene nodes so
/// portable gameplay libraries need zero Godot references.
/// </summary>
public sealed class GodotPortableFieldPresentation : IPortableFieldPresentation
{
    private readonly IFieldPresentation _inner;
    private readonly FieldScene? _field;
    private readonly Dictionary<string, Skeleton3D> _skeletons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Sprite3D>> _billboards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture2D> _effectTextures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImageTexture> _fieldTextures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openDialogues = new(StringComparer.Ordinal);
    private readonly Dictionary<int, OmniLight3D> _pointLights = new();
    private readonly Dictionary<string, OmniLight3D> _effectLights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MeshInstance3D> _shadows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Models.WireframeEllipsoid> _ellipsoids = new(StringComparer.Ordinal);
    private readonly List<(Label3D Label, int Frames, float Rise)> _floatingTexts = new();
    private readonly Dictionary<string, Models.RigNearProjector> _nearProjectors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Transform3D> _savedSkeletonSpaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Node3D? Weapon, Node3D? Shield)> _equipment = new(StringComparer.Ordinal);
    private readonly Models.RoomNearFaceCuller _roomFaces = new();
    private GodotAssetBackend? _modelsBackend;
    private DirectionalLight3D? _characterLight;

    public GodotPortableFieldPresentation(IFieldPresentation inner)
    {
        _inner = inner;
        _field = inner as FieldScene;
    }

    public IFieldPresentation Inner => _inner;
    public int LoadedModels => _inner.LoadedModels;
    public int WalkmeshLayerCount => _inner.WalkmeshLayers.Length;
    public string PlayerId { get => _inner.PlayerId; set => _inner.PlayerId = value; }
    public int PlayerTriangle => _inner.PlayerTriangle;
    public bool ControlEnabled { get => _inner.ControlEnabled; set => _inner.ControlEnabled = value; }
    public bool CameraScriptMode { get => _inner.CameraScriptMode; set => _inner.CameraScriptMode = value; }
    public bool MirrorView { get => _inner.MirrorView; set => _inner.MirrorView = value; }

    public NumVector3 CameraEye
    {
        get => FromGodot(_inner.CameraEye);
        set => _inner.CameraEye = ToGodot(value);
    }

    public NumVector3 CameraTarget
    {
        get => FromGodot(_inner.CameraTarget);
        set => _inner.CameraTarget = ToGodot(value);
    }

    public NumVector3 CameraGlobalPosition => FromGodot(_inner.Camera.GlobalPosition);

    public bool HasActor(string actorId) => _inner.Actors.ContainsKey(actorId);

    public NumVector3 ActorPosition(string actorId) =>
        _inner.Actors.TryGetValue(actorId, out var node) ? FromGodot(node.Position) : default;

    public bool ActorVisible(string actorId) =>
        _inner.Actors.TryGetValue(actorId, out var node) && node.Visible;

    public NumMatrix4x4 ActorWorldMatrix(string actorId)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var node)) return NumMatrix4x4.Identity;
        var t = node.GlobalTransform;
        return new NumMatrix4x4(
            t.Basis.X.X, t.Basis.X.Y, t.Basis.X.Z, 0f,
            t.Basis.Y.X, t.Basis.Y.Y, t.Basis.Y.Z, 0f,
            t.Basis.Z.X, t.Basis.Z.Y, t.Basis.Z.Z, 0f,
            t.Origin.X, t.Origin.Y, t.Origin.Z, 1f);
    }

    public bool LoadField(PortableFieldDocument document, IReadOnlyDictionary<string, RasterImage> textures)
    {
        using var gTextures = BuildTextures(textures);
        var models = new GArray();
        foreach (var model in document.Models) models.Add(BuildModel(model));

        var objects = new GArray();
        foreach (var obj in document.Objects)
        {
            var item = new GDictionary
            {
                ["id"] = obj.Id,
                ["model"] = obj.ModelIndex,
                ["position"] = new GArray { obj.Position.X, obj.Position.Y, obj.Position.Z },
                ["rotation_radians"] = new GArray { obj.RotationRadians.X, obj.RotationRadians.Y, obj.RotationRadians.Z },
                ["scale"] = new GArray { obj.Scale.X, obj.Scale.Y, obj.Scale.Z },
                ["visible"] = obj.Visible,
            };
            if (obj.Flags != 0) item["flags"] = obj.Flags;
            if (obj.Sprite) item["sprite"] = true;
            if (obj.Grounded) item["grounded"] = true;
            if (obj.SurfaceOffset != 0f) item["surface_offset"] = obj.SurfaceOffset;
            if (obj.DepthMode is { } dm) item["depth_mode"] = dm;
            objects.Add(item);
        }

        var walkmeshes = new GArray();
        foreach (var layer in document.Walkmeshes)
        {
            var vertices = new GArray();
            foreach (var v in layer.Vertices) vertices.Add(new GArray { v.X, v.Y, v.Z });
            var triangles = new GArray();
            foreach (var tri in layer.Triangles)
            {
                var td = new GDictionary
                {
                    ["vertices"] = new GArray { tri.A, tri.B, tri.C },
                    ["neighbours"] = new GArray { tri.NeighbourA, tri.NeighbourB, tri.NeighbourC },
                    ["walkable"] = tri.Walkable,
                    ["material_index"] = tri.MaterialIndex,
                };
                if (tri.MaterialFlags != 0) td["material"] = tri.MaterialFlags;
                if (tri.BlockedClasses != 0) td["blocked_classes"] = tri.BlockedClasses;
                if (tri.JumpBlockedClasses != 0) td["jump_blocked_classes"] = tri.JumpBlockedClasses;
                if (tri.JumpUphill) td["jump_uphill"] = true;
                if (tri.Flags != 0) td["flags"] = tri.Flags;
                triangles.Add(td);
            }
            var wl = new GDictionary { ["vertices"] = vertices, ["triangles"] = triangles };
            if (layer.UnwalkableBlocks) wl["unwalkable_blocks"] = true;
            walkmeshes.Add(wl);
        }

        using var scene = new GDictionary
        {
            ["schema"] = 1,
            ["models"] = models,
            ["objects"] = objects,
            ["walkmeshes"] = walkmeshes,
        };
        if (document.FieldId is { } fid) scene["field"] = fid;
        if (document.Entrances.Count > 0)
        {
            var entries = new GArray();
            foreach (var e in document.Entrances)
                entries.Add(new GDictionary { ["position"] = new GArray { e.Position.X, e.Position.Y, e.Position.Z }, ["layer"] = e.Layer, ["camera"] = e.Camera, ["facing"] = e.Facing });
            scene["entries"] = entries;
        }
        if (document.PresentationHz is { } hz) scene["presentation_hz"] = hz;
        if (document.MovementClasses is { } mc)
        {
            var mcd = new GDictionary();
            foreach (var (k, v) in mc) mcd[k] = v;
            scene["movement_classes"] = mcd;
        }
        if (document.MovementLayers is { } ml)
        {
            var mla = new GArray();
            foreach (int layerIdx in ml) mla.Add(layerIdx);
            scene["movement_layers"] = mla;
        }
        if (document.ActorSpeed is { } spd) scene["actor_speed"] = spd;
        if (document.Lighting is { } lgt)
        {
            var lArr = new GArray();
            foreach (var l in lgt.Lights)
                lArr.Add(new GDictionary { ["color_space"] = l.ColorSpace, ["id"] = l.Id, ["direction"] = new GArray { l.Direction.X, l.Direction.Y, l.Direction.Z }, ["color"] = new GArray { l.Color.X, l.Color.Y, l.Color.Z } });
            scene["lighting"] = new GDictionary
            {
                ["color_space"] = lgt.ColorSpace,
                ["ambient"] = new GArray { lgt.Ambient.X, lgt.Ambient.Y, lgt.Ambient.Z },
                ["lights"] = lArr,
            };
        }
        if (document.Shadow is { } sh)
            scene["shadow"] = new GDictionary { ["texture"] = sh.TextureName, ["size"] = new GArray { sh.Size.X, sh.Size.Y } };
        if (document.Compass is { } cp)
        {
            scene["compass"] = new GDictionary
            {
                ["center"] = new GArray { cp.Center.X, cp.Center.Y },
                ["projection"] = cp.Projection,
                ["distance"] = cp.Distance,
                ["dial_radius"] = cp.DialRadius,
                ["letter_radius"] = cp.LetterRadius,
                ["letter_size"] = new GArray { cp.LetterSize.X, cp.LetterSize.Y },
                ["pointer_half_width"] = cp.PointerHalfWidth,
                ["pointer_length"] = cp.PointerLength,
                ["shadow_radius"] = cp.ShadowRadius,
                ["turn_step"] = cp.TurnStep,
                ["startup_ticks"] = cp.StartupTicks,
                ["dial"] = cp.DialTexture,
                ["letters"] = cp.LettersTexture,
                ["pointer"] = cp.PointerTexture,
                ["shadow"] = cp.ShadowTexture,
            };
        }
        if (document.BackgroundLayers is { Count: > 0 } bgs)
        {
            var bgArr = new GArray();
            foreach (var bg in bgs)
            {
                var d = new GDictionary
                {
                    ["mode"] = bg.Mode,
                    ["enabled"] = bg.Enabled,
                    ["reference_size"] = new GArray { bg.ReferenceSize.X, bg.ReferenceSize.Y },
                    ["distance"] = bg.Distance,
                    ["height"] = bg.Height,
                    ["priority"] = bg.Priority,
                };
                if (bg.Resource != null) d["resource"] = bg.Resource;
                if (bg.Texture != null) d["texture"] = bg.Texture;
                if (bg.Mode == "panorama")
                {
                    d["pixel_size"] = new GArray { bg.PixelSize.X, bg.PixelSize.Y };
                    d["turns"] = bg.Turns;
                }
                if (bg.FillBackground is { } fb) d["fill_background"] = fb;
                if (bg.Colors is { Count: > 0 } cols)
                {
                    var ca = new GArray();
                    foreach (var c in cols) ca.Add(new GArray { c.X, c.Y, c.Z });
                    d["colors"] = ca;
                }
                if (bg.BandWidth is { } bw) d["band_width"] = bw;
                if (bg.LowerAnchorScale is { } las) d["lower_anchor_scale"] = las;
                if (bg.CameraHeightScale is { } chs) d["camera_height_scale"] = chs;
                if (bg.WorldPeriod is { } wp) d["world_period"] = wp;
                if (bg.UvVelocity is { } uv) d["uv_velocity"] = new GArray { uv.X, uv.Y };
                if (bg.PitchTiltCurve is { Count: > 0 } curve)
                {
                    var ca = new GArray();
                    foreach (var pt in curve) ca.Add(new GArray { pt.X, pt.Y });
                    d["pitch_tilt_curve"] = ca;
                }
                if (bg.DistanceScaleOffset is { } dso && bg.DistanceScaleStep is { } dss)
                    d["distance_scale"] = new GDictionary { ["offset"] = dso, ["step"] = dss, ["levels"] = bg.DistanceScaleLevels, ["quantum"] = bg.DistanceScaleQuantum };
                bgArr.Add(d);
            }
            scene["background_layers"] = bgArr;
        }
        if (document.InitialCameraEye is { } eye && document.InitialCameraTarget is { } tgt)
            scene["camera"] = new GDictionary { ["eye"] = new GArray { eye.X, eye.Y, eye.Z }, ["target"] = new GArray { tgt.X, tgt.Y, tgt.Z } };
        if (document.EnvironmentModelCount is { } emc) scene["environment_model_count"] = emc;
        if (document.SourceArchiveSha256 != null) scene["source"] = new GDictionary { ["archive_sha256"] = document.SourceArchiveSha256 };
        var texNames = new GDictionary();
        foreach (var name in textures.Keys) texNames[name] = name;
        scene["textures"] = texNames;
        return _inner.LoadField(scene, gTextures) == Error.Ok;
    }

    public bool LoadModels(IReadOnlyList<PortableModel> models, IReadOnlyDictionary<string, RasterImage> textures)
    {
        using var gTextures = BuildTextures(textures);
        var gModels = new GArray();
        foreach (var model in models) gModels.Add(BuildModel(model));
        return _inner.LoadModels(gModels, gTextures) == Error.Ok;
    }

    public void PrepareEnvironment() => _inner.PrepareEnvironment();

    public bool AddActor(string actorId, int model, NumVector3 position, NumMatrix4x4? basis = null)
    {
        Basis? gBasis = null;
        if (basis is { } m)
        {
            gBasis = new Basis(
                new Vector3(m.M11, m.M12, m.M13),
                new Vector3(m.M21, m.M22, m.M23),
                new Vector3(m.M31, m.M32, m.M33));
        }
        return _inner.AddActor(actorId, model, ToGodot(position), gBasis) == Error.Ok;
    }

    public bool SetActorTransform(string actorId, NumVector3 position, NumVector3 rotationDegrees, NumVector3 scale)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var node)) return false;
        node.Position = ToGodot(position);
        node.RotationDegrees = ToGodot(rotationDegrees);
        node.Scale = ToGodot(scale);
        return true;
    }

    public bool SetActorBasisTransform(string actorId, NumVector3 position, NumMatrix4x4 basis)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var node)) return false;
        node.Position = ToGodot(position);
        node.Basis = new Basis(
            new Vector3(basis.M11, basis.M12, basis.M13),
            new Vector3(basis.M21, basis.M22, basis.M23),
            new Vector3(basis.M31, basis.M32, basis.M33));
        return true;
    }

    public bool SetActorVisible(string actorId, bool visible) => _inner.SetActorVisible(actorId, visible) == Error.Ok;
    public bool SetActorSurfaceVisible(string actorId, int surface, bool visible) => _inner.SetActorSurfaceVisible(actorId, surface, visible) == Error.Ok;

    public bool AttachPlayer(string id, int layerIndex = -1, bool requireSurface = true)
    {
        var layers = _inner.WalkmeshLayers;
        if (layers.Length == 0) return false;
        int idx = layerIndex >= 0 && layerIndex < layers.Length ? layerIndex : 0;
        return _inner.AttachPlayer(id, layers[idx], idx, requireSurface) == Error.Ok;
    }

    public PortableSurfaceHit SurfacePosition(NumVector3 point, int startTriangle = -1, int layerIndex = -1)
    {
        WalkSurface? layer = layerIndex >= 0 && layerIndex < _inner.WalkmeshLayers.Length ? _inner.WalkmeshLayers[layerIndex] : null;
        var hit = _inner.SurfacePosition(ToGodot(point), startTriangle, layer);
        return hit.Ok ? new PortableSurfaceHit(true, FromGodot(hit.Position), hit.Triangle) : PortableSurfaceHit.Missing;
    }

    public bool FollowCamera(string actor, float ticks = 0) => _inner.FollowCamera(actor, ticks) == Error.Ok;

    public bool SetCameraGeometry(float distance, float verticalFov, float azimuth, float pitchDegrees, float spriteNear = 0) =>
        _inner.SetCameraGeometry(distance, verticalFov, azimuth, pitchDegrees, spriteNear) == Error.Ok;

    public bool SetCameraFocusHeight(float? height)
    {
        if (height is { } h && !float.IsFinite(h)) return false;
        _inner.CameraFocusHeight = height; return true;
    }

    public bool SetDepthOfField(PortableDepthOfField? field) =>
        _inner.SetDepthOfField(field is { } f ? f.FarDistance : 0, field?.FarTransition ?? 0, field?.NearDistance ?? 0, field?.NearTransition ?? 0, field?.Amount ?? 0) == Error.Ok;

    public bool SetCameraLimits(NumVector2 minimum, NumVector2 maximum) =>
        _inner.SetCameraLimits(new Vector2(minimum.X, minimum.Y), new Vector2(maximum.X, maximum.Y)) == Error.Ok;

    public void SetCameraPerspective(float fovDegrees, float near, float far)
    {
        var cam = _inner.Camera;
        cam.Fov = Mathf.Clamp(fovDegrees, 1f, 179f);
        cam.Near = near;
        cam.Far = far;
        cam.Current = true;
        ApplyLensShift();
    }

    /// <summary>The projection's centre as <see cref="SetCameraLensShift"/> moved it, in halves of the view.</summary>
    private Vector2 _lensShift;

    public bool SetCameraLensShift(NumVector2 shift)
    {
        if (!float.IsFinite(shift.X) || !float.IsFinite(shift.Y) || (_field == null && shift != NumVector2.Zero)) return false;
        _lensShift = new Vector2(shift.X, shift.Y);
        ApplyLensShift();
        return true;
    }

    /// <summary>
    /// Draws the camera's perspective about its centre, or, with the centre moved, as the same perspective's frustum
    /// (as high on its near plane as the field of view gives) whose projection origin the field scene moves.
    /// </summary>
    private void ApplyLensShift()
    {
        var cam = _inner.Camera;
        if (_lensShift == Vector2.Zero || _field == null)
        {
            cam.Projection = Camera3D.ProjectionType.Perspective;
            return;
        }
        var view = cam.GetViewport()?.GetVisibleRect().Size ?? Vector2.Zero;
        float aspect = view.Y > 0f ? view.X / view.Y : 4f / 3f;
        cam.KeepAspect = Camera3D.KeepAspectEnum.Height;
        cam.SetFrustum(2f * cam.Near * Mathf.Tan(Mathf.DegToRad(cam.Fov) / 2f), Vector2.Zero, cam.Near, cam.Far);
        // The origin is moved in near-plane heights, and the other way: the frustum's window slides left for the
        // centre to fall right of the middle.
        _field.SetCameraFrustumOffset(new Vector2(-_lensShift.X * aspect / 2f, _lensShift.Y / 2f));
    }

    public void SetCameraTransform(NumVector3 eye, NumVector3 target, NumVector3 up)
    {
        var cam = _inner.Camera;
        var gEye = ToGodot(eye);
        var gTarget = ToGodot(target);
        var gUp = ToGodot(up);
        if (gEye.DistanceSquaredTo(gTarget) < 1e-6f)
        {
            cam.Position = gEye;
            return;
        }
        cam.LookAtFromPosition(gEye, gTarget, gUp.LengthSquared() > 1e-6f ? gUp.Normalized() : Vector3.Up);
    }

    public bool SetAmbientLight(Rgba32 color, bool linearColor = false) =>
        _inner.SetAmbientLight(ToGodot(color), linearColor) == Error.Ok;

    public void PrepareDirectionalLight(string id) => _inner.PrepareDirectionalLight(id);

    public bool SetDirectionalLight(string id, Rgba32? color = null, NumVector3? direction = null, bool linearColor = false) =>
        _inner.SetDirectionalLight(id, color is { } c ? ToGodot(c) : null, direction is { } d ? ToGodot(d) : null, linearColor) == Error.Ok;

    public bool SetDepthFog(Rgba32 color, float near, float far, float minimumSpan = 0, bool affectBackground = true, float strength = 1, float curve = 1) =>
        _inner.SetDepthFog(ToGodot(color), near, far, minimumSpan, affectBackground, strength, curve) == Error.Ok;

    public bool SetDisplayFog(Rgba32 color, float near, float far, float nearDensity, float farDensity) =>
        _inner.SetDisplayFog(ToGodot(color), near, far, nearDensity, farDensity) == Error.Ok;

    public void SetDialogueBox(string channelId, PortableDialogueBox box)
    {
        var style = DialogueStyle.Default with
        {
            Position = box.Position is { } pos ? new Vector2(pos.X, pos.Y) : DialogueStyle.Default.Position,
            Size = box.Size is { } sz ? new Vector2(sz.X, sz.Y) : DialogueStyle.Default.Size,
            ShowPortrait = box.ShowPortrait,
            Wrap = box.Wrap,
        };
        if (_openDialogues.Add(channelId))
            _inner.OpenDialogue(channelId, new DialogueMessage(" "), style);
        Vector2? marker = box.Marker is { } m ? new Vector2(m.X, m.Y) : null;
        _inner.SetDialogueView(channelId, new DialogueView(box.Text, new Rect2(style.Position, style.Size), Colors.White, box.HighlightLine, Marker: marker,
            Fill: box.Fill is { } fill ? ToGodot(fill) : null, Edge: box.Edge is { } edge ? ToGodot(edge) : null, DisplayBlend: box.DisplayBlend, Lines: box.Lines is { } lines ? ToGodot(lines) : null,
            TextPadding: box.TextPadding is { } padding ? new Vector2(padding.X, padding.Y) : null, FontSize: box.FontSize, LineHeight: box.LineHeight,
            MarkerAfterText: box.MarkerAfterText, MarkerTint: box.MarkerTint is { } markerTint ? ToGodot(markerTint) : null, MarkerSize: box.MarkerSize is { } markerSize ? new Vector2(markerSize.X, markerSize.Y) : null));
    }

    public void CloseDialogue(string actorId, bool removed = false)
    {
        _openDialogues.Remove(actorId);
        _inner.CloseDialogue(actorId, removed);
    }

    public bool BindActorRig(string actorId, IReadOnlyList<PortableBoneRest> bones)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var actorNode)) return false;
        if (_skeletons.TryGetValue(actorId, out var existing) && GodotObject.IsInstanceValid(existing))
        {
            existing.GetParent()?.RemoveChild(existing);
            existing.QueueFree();
        }
        var skeleton = new Skeleton3D { Name = "PortableSkeleton" };
        actorNode.AddChild(skeleton);
        var skin = new Skin();
        for (int i = 0; i < bones.Count; i++)
        {
            var b = bones[i];
            skeleton.AddBone(b.Name);
            skeleton.SetBoneParent(i, b.Parent);
            var rest = ToGodotTransform(b.LocalRest);
            skeleton.SetBoneRest(i, rest);
            skeleton.SetBonePose(i, rest);
            skin.AddBind(i, ToGodotTransform(b.InverseBind));
        }
        _skeletons[actorId] = skeleton;
        return _inner.SetActorSkin(actorId, skin, skeleton.GetPath()) == Error.Ok;
    }

    public bool SetActorRigPose(string actorId, ReadOnlySpan<PortableBonePose> poses)
    {
        if (!_skeletons.TryGetValue(actorId, out var skeleton) || !GodotObject.IsInstanceValid(skeleton)) return false;
        _field?.BeginSourceChange();
        int count = Math.Min(poses.Length, skeleton.GetBoneCount());
        for (int i = 0; i < count; i++)
        {
            var pose = poses[i];
            skeleton.SetBonePosePosition(i, ToGodot(pose.Position));
            skeleton.SetBonePoseRotation(i, new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W));
            skeleton.SetBonePoseScale(i, ToGodot(pose.Scale));
        }
        return true;
    }

    public void SetEffectBillboards(string groupId, IReadOnlyList<PortableBillboard> billboards, Func<string, RasterImage?> textureLoader)
    {
        if (!_billboards.TryGetValue(groupId, out var pool))
        {
            pool = new List<Sprite3D>();
            _billboards[groupId] = pool;
        }
        Camera3D? camera = _inner.Camera;
        int used = 0;
        for (int i = 0; i < billboards.Count; i++)
        {
            var b = billboards[i];
            if (!_effectTextures.TryGetValue(b.TextureName, out var texture))
            {
                var img = textureLoader(b.TextureName);
                if (img == null) continue;
                using var godotImage = Image.CreateFromData(img.Width, img.Height, false, Image.Format.Rgba8, img.Pixels);
                texture = ImageTexture.CreateFromImage(godotImage);
                _effectTextures[b.TextureName] = texture;
            }
            var material = _inner.PictureMaterial(texture, b.Blend);
            if (material == null) continue;
            Sprite3D node;
            if (used < pool.Count)
            {
                node = pool[used];
            }
            else
            {
                node = new Sprite3D { Visible = true };
                _inner.Node.AddChild(node);
                pool.Add(node);
            }
            node.Visible = true;
            node.Texture = texture;
            node.PixelSize = b.PixelSize;
            node.MaterialOverride = material;
            // A console multiplies a texel by a colour past full (the PS2's 128 is 1.0, and 255 nearly twice it), and
            // a sprite's modulate is a vertex colour, which Godot holds at 1: the colour goes over divided by its
            // brightest channel, and the picture's shader multiplies that back (colour_peak). Effect 2606's wash cycles
            // (240, 128, 128) to (128, 240, 128): held at 1, the tint was grey.
            float peak = MathF.Max(1f, MathF.Max(b.Colour.X, MathF.Max(b.Colour.Y, b.Colour.Z)));
            node.Modulate = new Color(b.Colour.X / peak, b.Colour.Y / peak, b.Colour.Z / peak, b.Colour.W);
            node.SetInstanceShaderParameter("colour_peak", peak);
            var scale = ToGodot(b.Scale);
            Basis basis;
            if (camera == null)
            {
                basis = Basis.Identity.Scaled(scale);
            }
            else
            {
                Basis view = camera.GlobalTransform.Basis;
                float angle = Mathf.DegToRad(b.TurnDegrees);
                Vector3 right = view.X, up = view.Y;
                basis = new Basis(
                    (right * Mathf.Cos(angle) + up * Mathf.Sin(angle)) * scale.X,
                    (-right * Mathf.Sin(angle) + up * Mathf.Cos(angle)) * scale.Y,
                    view.Z);
            }
            node.GlobalTransform = new Transform3D(basis, ToGodot(b.WorldPosition));
            used++;
        }
        for (int i = used; i < pool.Count; i++) pool[i].Visible = false;
    }

    public bool SetFireSmoke(string id, PortableFireSmoke? effect) =>
        _inner.SetFireSmoke(id, effect is { } e
            ? new FireSmoke(ToGodot(e.Position), e.Width, e.Height, ToGodot(e.Fire), ToGodot(e.Smoke), e.FireLevel, e.SmokeLevel, e.Seed)
            : null) == Error.Ok;

    public bool SetAtmosphere(PortableAtmosphere? atmosphere) =>
        _inner.SetAtmosphere(atmosphere is { } a
            ? new Atmosphere(ToGodot(a.SkyHigh), ToGodot(a.SkyLow), ToGodot(a.SkySmoke), ToGodot(a.Haze), a.HazeNear, a.HazeFar, a.HazeLimit, a.FireLight, a.FireReach, a.Shimmer, a.Sharpen, a.SkyHorizon, new Vector2(a.SkyCentre.X, a.SkyCentre.Y), a.SkyInner, a.SkyOuter, a.SkyCeiling, a.Shadows, a.BackdropRadius, a.BackdropHeight)
            : null) == Error.Ok;

    public void ClearEffectBillboards(string groupId)
    {
        if (!_billboards.TryGetValue(groupId, out var pool)) return;
        foreach (var node in pool) node.Visible = false;
    }

    // Model textures loaded from now on, and model pictures registered, are sampled as pixel art.
    private bool _pixelArtModels;

    public bool SetShadowCasters(IReadOnlyList<string> actorIds)
    {
        if (actorIds == null) return false;
        _inner.SetShadowCasters(actorIds);
        return true;
    }

    public bool SetPixelArtModels(bool enabled)
    {
        _pixelArtModels = enabled;
        return true;
    }

    private GDictionary BuildTextures(IReadOnlyDictionary<string, RasterImage> textures)
    {
        var dict = new GDictionary();
        foreach (var (name, img) in textures)
        {
            using var godotImage = Image.CreateFromData(img.Width, img.Height, false, Image.Format.Rgba8, img.Pixels);
            var tex = ImageTexture.CreateFromImage(godotImage);
            if (_pixelArtModels) FieldScene.MarkPixelArt(tex);
            _fieldTextures[name] = tex;
            dict[name] = tex;
        }
        return dict;
    }

    private static GDictionary BuildModel(PortableModel model)
    {
        if (model.Blocks is { Count: > 0 } blocks)
        {
            var gBlocks = new GArray();
            foreach (var block in blocks)
            {
                var groups = new GArray();
                foreach (var surface in block.Surfaces) groups.Add(BuildSurface(model.TexturePrefix, surface));
                gBlocks.Add(new GDictionary { ["groups"] = groups, ["flags"] = block.Flags });
            }
            return new GDictionary { ["blocks"] = gBlocks };
        }
        var defaultGroups = new GArray();
        foreach (var surface in model.Surfaces) defaultGroups.Add(BuildSurface(model.TexturePrefix, surface));
        return new GDictionary { ["blocks"] = new GArray { new GDictionary { ["groups"] = defaultGroups } } };
    }

    private static GDictionary BuildSurface(string texturePrefix, PortableSurface surface)
    {
        var vertices = new float[surface.Positions.Length * 3];
        var uv = new float[surface.Uvs.Length * 2];
        float[] colors;
        for (int i = 0; i < surface.Positions.Length; i++)
        {
            vertices[i * 3] = surface.Positions[i].X;
            vertices[i * 3 + 1] = surface.Positions[i].Y;
            vertices[i * 3 + 2] = surface.Positions[i].Z;
        }
        for (int i = 0; i < surface.Uvs.Length; i++)
        {
            uv[i * 2] = surface.Uvs[i].X;
            uv[i * 2 + 1] = surface.Uvs[i].Y;
        }
        // A mesh holds its vertex colours in eight bits a channel, which stop at 1: colours brighter than that (the PS2's
        // run to twice a texel) are held divided by the surface's brightest, which its material multiplies back. Only
        // surfaces drawn without a vertex light or an ordering table, whose shaders read the colour on its own.
        float peak = 1f;
        if (surface.FloatColours is { Length: > 0 } fc)
        {
            if (surface.LightNormals == null && surface.OrderCorners == null)
                foreach (var c in fc) peak = MathF.Max(peak, MathF.Max(c.X, MathF.Max(c.Y, c.Z)));
            colors = new float[fc.Length * 4];
            for (int i = 0; i < fc.Length; i++)
            {
                colors[i * 4] = fc[i].X / peak;
                colors[i * 4 + 1] = fc[i].Y / peak;
                colors[i * 4 + 2] = fc[i].Z / peak;
                colors[i * 4 + 3] = fc[i].W;
            }
        }
        else
        {
            colors = new float[surface.Colours.Length * 4];
            for (int i = 0; i < surface.Colours.Length; i++)
            {
                colors[i * 4] = surface.Colours[i].Red / 255f;
                colors[i * 4 + 1] = surface.Colours[i].Green / 255f;
                colors[i * 4 + 2] = surface.Colours[i].Blue / 255f;
                colors[i * 4 + 3] = surface.Colours[i].Alpha / 255f;
            }
        }
        var doc = new GDictionary
        {
            ["texture"] = surface.TextureName.Length == 0 ? "" : texturePrefix + surface.TextureName,
            ["blend"] = surface.Blend,
            ["opacity"] = surface.Opacity,
            ["unshaded"] = surface.Unlit || surface.Unshaded,
            ["vertices"] = vertices,
            ["uv"] = uv,
            ["colors"] = colors,
        };
        if (surface.Cull != null) doc["cull"] = surface.Cull;
        if (peak > 1f) doc["colour_peak"] = peak;
        if (surface.DisplayColours) doc["vertex_color_srgb"] = true;
        if (surface.SoftEdge is { } edge) doc["soft_edge"] = edge;
        if (!surface.Mipmapped) doc["mipmaps"] = false;
        if (!surface.Fogged) doc["fog"] = false;
        if (surface.Normals.Length > 0 && surface.Normals.Length == surface.Positions.Length)
        {
            var normals = new float[surface.Normals.Length * 3];
            for (int i = 0; i < surface.Normals.Length; i++)
            {
                var n = surface.Normals[i];
                if (!float.IsFinite(n.X) || !float.IsFinite(n.Y) || !float.IsFinite(n.Z) || n.LengthSquared() == 0f)
                {
                    int tri = (i / 3) * 3;
                    if (tri + 2 < surface.Positions.Length)
                    {
                        var face = NumVector3.Cross(surface.Positions[tri + 1] - surface.Positions[tri], surface.Positions[tri + 2] - surface.Positions[tri]);
                        n = float.IsFinite(face.X) && float.IsFinite(face.Y) && float.IsFinite(face.Z) && face.LengthSquared() > 0f
                            ? NumVector3.Normalize(face)
                            : NumVector3.UnitY;
                    }
                    else n = NumVector3.UnitY;
                }
                normals[i * 3] = n.X;
                normals[i * 3 + 1] = n.Y;
                normals[i * 3 + 2] = n.Z;
            }
            doc["normals"] = normals;
        }
        if (surface.LightNormals is { Length: > 0 } ln && ln.Length == surface.Positions.Length)
        {
            var fln = new float[ln.Length * 3];
            for (int i = 0; i < ln.Length; i++) { fln[i * 3] = ln[i].X; fln[i * 3 + 1] = ln[i].Y; fln[i * 3 + 2] = ln[i].Z; }
            doc["light_normals"] = fln;
        }
        if (surface.LightDiffuse is { } diffuse) doc["light_diffuse"] = new float[] { diffuse.X, diffuse.Y, diffuse.Z };
        if (surface.LightSpecular is { } specular) doc["light_specular"] = new float[] { specular.X, specular.Y, specular.Z, surface.LightSpecularPower, surface.LightSpecularOwn ? 1f : 0f };
        if (surface.ReflectionWindow is { } window && surface.ReflectionStrength > 0f)
            doc["light_reflection"] = new float[] { window.X, window.Y, window.Z, window.W, surface.ReflectionStrength };
        if (surface.LightSet != null) doc["light_set"] = surface.LightSet;
        if (surface.DepthCue) doc["depth_cue"] = true;
        if (surface.OrderCorners is { Length: > 0 } oc) doc["order_corners"] = oc;
        if (surface.Billboard != null) doc["billboard"] = surface.Billboard;
        if (surface.Morphs is { Count: > 0 } morphs)
        {
            var ma = new GArray();
            foreach (var morph in morphs)
            {
                var pts = new GArray();
                foreach (var p in morph) pts.Add(new GArray { p.X, p.Y, p.Z });
                ma.Add(pts);
            }
            doc["morphs"] = ma;
        }
        if (surface.Environment is { } env)
        {
            var en = new float[env.Normals.Length * 3];
            for (int i = 0; i < env.Normals.Length; i++) { en[i * 3] = env.Normals[i].X; en[i * 3 + 1] = env.Normals[i].Y; en[i * 3 + 2] = env.Normals[i].Z; }
            doc["environment"] = new GDictionary { ["normals"] = en, ["origin"] = env.Origin, ["size"] = env.Size, ["texels"] = new GArray { env.TexelWidth, env.TexelHeight } };
        }
        if (surface.Bones.Length > 0)
        {
            doc["bones"] = surface.Bones;
            doc["weights"] = surface.Weights;
        }
        return doc;
    }


    public void SetPointLight(int index, NumVector3 position, NumVector3 color, float range = 40f, float attenuation = 1f)
    {
        if (!GodotObject.IsInstanceValid(_inner.Node)) return;
        if (!_pointLights.TryGetValue(index, out var node) || !GodotObject.IsInstanceValid(node) || node.GetParent() != _inner.Node)
        {
            node = new OmniLight3D { Name = $"PointLight{index}", OmniRange = range, OmniAttenuation = attenuation };
            _inner.Node.AddChild(node);
            _pointLights[index] = node;
        }
        node.OmniRange = range;
        node.OmniAttenuation = attenuation;
        node.Position = ToGodot(position);
        node.LightColor = new Color(color.X, color.Y, color.Z);
    }

    public void ClearPointLights()
    {
        foreach (var node in _pointLights.Values)
            if (GodotObject.IsInstanceValid(node)) node.QueueFree();
        _pointLights.Clear();
    }

    public void SetActorShadow(string actorId, NumVector3 position, bool visible, float radius = 0.42f, float alpha = 0.35f)
    {
        if (!GodotObject.IsInstanceValid(_inner.Node)) return;
        if (!_shadows.TryGetValue(actorId, out var shadow) || !GodotObject.IsInstanceValid(shadow) || shadow.GetParent() != _inner.Node)
        {
            var mat = new StandardMaterial3D
            {
                AlbedoColor = new Color(0f, 0f, 0f, alpha),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            };
            shadow = new MeshInstance3D
            {
                Name = $"Shadow_{actorId}",
                Mesh = new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = 0.01f, RadialSegments = 12 },
                MaterialOverride = mat,
            };
            _inner.Node.AddChild(shadow);
            _shadows[actorId] = shadow;
        }
        shadow.Position = ToGodot(position);
        shadow.Visible = visible;
    }

    public void ClearActorShadows()
    {
        foreach (var shadow in _shadows.Values)
            if (GodotObject.IsInstanceValid(shadow)) shadow.QueueFree();
        _shadows.Clear();
    }

    public float PresentationHz
    {
        get => (float)(_field?.PresentationHz ?? 60.0);
        set { if (_field != null) _field.PresentationHz = value; }
    }

    public bool PhysicsProcessing
    {
        get => _field?.IsPhysicsProcessing() ?? false;
        set { _field?.SetPhysicsProcess(value); }
    }

    public void AdvancePresentation()
    {
        if (_field != null)
        {
            if (_characterLight == null || !GodotObject.IsInstanceValid(_characterLight) || !_characterLight.IsInsideTree())
                _characterLight = Models.CharacterQuality.Light(_field.Geometry);
            Models.CharacterQuality.Follow(_characterLight, _field.Camera, _field.FieldEnvironment);
        }
        _field?.AdvancePresentation();
    }
    public void CommitPresentationFrame() => _field?.CommitPresentationFrame();

    public bool SetAffineTextures(int gridX, int gridY) => _field != null && _field.SetAffineTextures(new Vector2I(gridX, gridY)) == Error.Ok;
    public bool SetColourDepth(int bits) => _field != null && _field.SetColourDepth(bits) == Error.Ok;
    public bool SetOrderingTable(PortableOrderingTable? table) =>
        _field != null && _field.SetOrderingTable(table is { } t
            ? new OrderingTable(t.DepthPerUnit, t.Weight3, t.Weight4, t.ExtremeWeight, t.OrderPerEntry, t.EntryDepth,
                new Rect2(t.ScreenRect.X, t.ScreenRect.Y, t.ScreenRect.Z, t.ScreenRect.W),
                t.Lateral, t.CullBackFaces, t.LastEntry,
                new Rect2(t.TouchRect.X, t.TouchRect.Y, t.TouchRect.Z, t.TouchRect.W))
            : null) == Error.Ok;
    public bool SetModelDepthCue(PortableModelDepthCue? cue) =>
        _field != null && _field.SetModelDepthCue(cue is { } c
            ? new ModelDepthCue(new Color(c.Near.X, c.Near.Y, c.Near.Z), new Color(c.Far.X, c.Far.Y, c.Far.Z), c.Bias, c.Scale)
            : null) == Error.Ok;

    public bool SetVertexLight(PortableVertexLight? light, string set = "")
    {
        if (_field == null) return false;
        if (light == null) return _field.SetVertexLight(null, set) == Error.Ok;
        var dirs = new Vector3[light.Directions.Count];
        for (int i = 0; i < dirs.Length; i++) dirs[i] = ToGodot(light.Directions[i]);
        var cols = new Vector3[light.Colours.Count];
        for (int i = 0; i < cols.Length; i++) cols[i] = ToGodot(light.Colours[i]);
        return _field.SetVertexLight(new VertexLight(ToGodot(light.Ambient), dirs, cols, light.NormalStep, light.ShadeStep, light.Limit, light.ColourLimit), set) == Error.Ok;
    }

    public bool SetModelVertexColours(string actorId, IReadOnlyList<System.Numerics.Vector4[]?>? colours, bool unshaded = false)
    {
        if (_field == null) return false;
        if (colours == null) return _field.SetModelVertexColours(actorId, null, unshaded) == Error.Ok;
        var list = new List<Color[]?>(colours.Count);
        foreach (var arr in colours)
        {
            if (arr == null) { list.Add(null); continue; }
            var c = new Color[arr.Length];
            for (int i = 0; i < arr.Length; i++) c[i] = new Color(arr[i].X, arr[i].Y, arr[i].Z, arr[i].W);
            list.Add(c);
        }
        return _field.SetModelVertexColours(actorId, list, unshaded) == Error.Ok;
    }

    public bool SetGeometryTint(int weight, int ticks) => _field != null && _field.SetGeometryTint(weight, ticks) == Error.Ok;
    public bool PrepareGeometryTint(int modelCount, bool untextured = true) =>
        _field != null && _field.PrepareGeometryTint(modelCount, untextured) == Error.Ok;
    public bool SetGeometryTint(int weight, int ticks, PortableGeometryTintTarget target, int levels, bool packedBorrow = false) =>
        _field != null && _field.SetGeometryTint(weight, ticks, (GeometryTintTarget)target, levels, packedBorrow) == Error.Ok;
    public RasterImage? CaptureScreen(int width, int height)
    {
        if (_field == null || width <= 0 || height <= 0) return null;
        using var image = _field.CaptureScreenFrame();
        if (image == null) return null;
        if (image.GetWidth() != width || image.GetHeight() != height) image.Resize(width, height, Image.Interpolation.Bilinear);
        return new RasterImage(width, height, RasterFormat.Rgba8, image.GetData());
    }

    public void UpdateTexture(string textureName, RasterImage image)
    {
        if (_fieldTextures.TryGetValue(textureName, out var tex))
        {
            using var img = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Pixels);
            tex.Update(img);
        }
    }

    public bool SetActorPosition(string actorId, NumVector3 position, bool relative = false) =>
        _field != null && _field.SetActorPosition(actorId, ToGodot(position), relative) == Error.Ok;
    public bool SetActorScale(string actorId, NumVector3 scale) =>
        _field != null && _field.SetActorScale(actorId, ToGodot(scale)) == Error.Ok;
    public bool SetActorModelRotation(string actorId, int axis, float radians) =>
        _field != null && _field.SetActorModelRotation(actorId, (Vector3.Axis)axis, radians) == Error.Ok;
    public bool SetActorAnimation(string actorId, string animation, bool defaultForIdle = false) =>
        _field != null && _field.SetActorAnimation(actorId, animation, defaultForIdle) == Error.Ok;
    public bool SetActorControlInput(string actorId, NumVector2 axis, bool jump = false, float speedScale = 1f, string? locomotion = null) =>
        _field != null && _field.SetActorControlInput(actorId, new Vector2(axis.X, axis.Y), jump, speedScale, locomotion) == Error.Ok;
    public bool SetActorPhysics(string actorId, PortableActorPhysics p) =>
        _field != null && _field.SetActorPhysics(actorId, p.Ground, p.Elevation, p.Walkmesh, p.Collision, p.MovementClass, p.Restitution) == Error.Ok;
    public bool SetActorSpeed(string actorId, float speed) =>
        _field != null && _field.SetActorSpeed(actorId, speed) == Error.Ok;
    public bool SetActorLight(string actorId, Rgba32 light) =>
        _field != null && _field.SetActorLight(actorId, ToGodot(light)) == Error.Ok;

    public bool SetActorColour(string actorId, NumVector4 colour) =>
        _field != null && _field.SetActorColour(actorId, new Color(colour.X, colour.Y, colour.Z, colour.W)) == Error.Ok;
    public bool SetFieldLight(Rgba32 light, IEnumerable<string>? keepLit = null) =>
        _field != null && _field.SetFieldLight(ToGodot(light), keepLit) == Error.Ok;
    public bool ParentActor(string actorId, string parentId, string anchorName = "") =>
        _field != null && _field.ParentActor(actorId, parentId, anchorName) == Error.Ok;
    public bool SetActorCameraSpace(string actorId, bool enabled) =>
        _field != null && _field.SetActorCameraSpace(actorId, enabled) == Error.Ok;

    public bool SetCharacter(string actorId, PortableCharacterBank bank, IReadOnlyDictionary<string, RasterImage> images, bool preservePresentation = false)
    {
        if (_field == null) return false;
        var frames = new Dictionary<string, object?>(bank.Frames.Count);
        var frameIdToIndex = new Dictionary<string, int>(bank.Frames.Count, StringComparer.Ordinal);
        var frameByIndex = new PortableCharacterFrame[bank.Frames.Count];
        var imgTextures = new Dictionary<string, Texture2D>(images.Count, StringComparer.Ordinal);
        foreach (var (name, img) in images)
        {
            using var gi = Image.CreateFromData(img.Width, img.Height, false, Image.Format.Rgba8, img.Pixels);
            var tex = ImageTexture.CreateFromImage(gi);
            _fieldTextures[name] = tex;
            imgTextures[name] = tex;
        }
        var texMap = new Dictionary<string, Texture2D>(bank.Frames.Count, StringComparer.Ordinal);
        for (int i = 0; i < bank.Frames.Count; i++)
        {
            var f = bank.Frames[i];
            string key = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            frameIdToIndex[f.Id] = i;
            frameByIndex[i] = f;
            var fd = new Dictionary<string, object?>
            {
                ["offset"] = new List<object?> { (double)f.Origin.X, (double)f.Origin.Y },
                ["size"] = new List<object?> { (double)f.Size.X, (double)f.Size.Y },
            };
            if (f.Anchors is { Count: > 0 } anchors)
            {
                var aa = new List<object?>(anchors.Count);
                foreach (var a in anchors) aa.Add(new List<object?> { (double)a.X, (double)a.Y });
                fd["anchors"] = aa;
            }
            frames[key] = fd;
            if (imgTextures.TryGetValue(f.ImageName, out var tex))
                texMap[key] = tex;
        }
        var anims = new Dictionary<string, object?>(bank.Clips.Count, StringComparer.Ordinal);
        var loops = new Dictionary<string, object?>(bank.Clips.Count, StringComparer.Ordinal);
        var loopStarts = new Dictionary<string, object?>(StringComparer.Ordinal);
        var instantAnims = new List<object?>();
        foreach (var c in bank.Clips)
        {
            var samples = new List<object?>(c.Frames.Count);
            int totalDuration = 0;
            for (int s = 0; s < c.Frames.Count; s++)
            {
                if (!frameIdToIndex.TryGetValue(c.Frames[s], out int idx)) continue;
                var f = frameByIndex[idx];
                int ticks = s < c.Durations.Count ? Math.Max(1, c.Durations[s]) : 1;
                totalDuration += ticks;
                var sample = new Dictionary<string, object?>
                {
                    ["frame"] = (long)idx,
                    ["ticks"] = (long)ticks,
                };
                if (f.FlipH) sample["flip_x"] = true;
                if (f.FlipV) sample["flip_y"] = true;
                samples.Add(sample);
            }
            if (samples.Count == 0) continue;
            if (c.Views <= 1)
            {
                for (int dir = 0; dir < 5; dir++)
                {
                    string dname = c.Name + "." + dir.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    anims[dname] = samples;
                    loops[dname] = c.Loop;
                    if (c.LoopFrom > 0 && c.LoopFrom < totalDuration)
                        loopStarts[dname] = (long)c.LoopFrom;
                    if (c.Instant)
                        instantAnims.Add(dname);
                }
            }
            else
            {
                anims[c.Name] = samples;
                loops[c.Name] = c.Loop;
                if (c.LoopFrom > 0 && c.LoopFrom < totalDuration)
                    loopStarts[c.Name] = (long)c.LoopFrom;
                if (c.Instant)
                    instantAnims.Add(c.Name);
            }
        }
        var def = new Dictionary<string, object?>
        {
            ["schema"] = 1L,
            ["pixel_size"] = (double)bank.PixelSize,
            ["animation_hz"] = (double)bank.AnimationHz,
            ["ground_origin"] = bank.GroundOrigin,
            ["camera_facing"] = bank.CameraFacing,
            ["frames"] = frames,
            ["animations"] = anims,
            ["loops"] = loops,
            ["loop_starts"] = loopStarts,
            ["instant_animations"] = instantAnims,
        };
        if (bank.AnchorDepthBias is { } adb) def["anchor_depth_bias"] = (double)adb;
        var loadErr = CharacterAsset.Load(def, texMap, _field.PresentationHz, out var asset, bank.Prefix);
        if (loadErr != Error.Ok) { asset.Dispose(); return false; }
        return _field.SetCharacter(actorId, asset, preservePresentation) == Error.Ok;
    }

    public bool SetCharacterVisibility(string actorId, bool visible) =>
        _field != null && _field.SetCharacterVisibility(actorId, visible) == Error.Ok;
    public bool SetCharacterScreenDrawn(string actorId, bool screenDrawn) =>
        _field != null && _field.SetCharacterScreenDrawn(actorId, screenDrawn) == Error.Ok;

    public bool ApplySpriteStyle(string actorId, PortableSpriteStyle s)
    {
        if (_field == null) return false;
        var style = new SpriteStyle
        {
            Blend = s.Blend,
            Scale = s.Scale,
            Angle = s.Angle,
            AngleX = s.AngleX,
            AngleY = s.AngleY,
            Pivot = s.Pivot is { } p ? new Vector2(p.X, p.Y) : null,
            TransformMirror = s.TransformMirror,
            TintBypass = s.TintBypass,
            WorldSpace = s.WorldSpace,
            ScaleBeforeRotation = s.ScaleBeforeRotation,
            RepeatX = s.RepeatX,
            RenderPriority = s.RenderPriority,
            DrawLayers = s.DrawLayers,
            FacingFromHeading = s.FacingFromHeading,
            FacingFromActor = s.FacingFromActor,
            DepthFromActor = s.DepthFromActor,
            MotionLineToActor = s.MotionLineToActor,
        };
        if (s.Tint is { } t)
        {
            style.Red = t.X;
            style.Green = t.Y;
            style.Blue = t.Z;
            style.Opacity = t.W;
        }
        if (s.SecondTint is { } st)
        {
            style.SecondRed = st.X;
            style.SecondGreen = st.Y;
            style.SecondBlue = st.Z;
        }
        return _field.ApplySpriteStyle(actorId, style) == Error.Ok;
    }

    public bool SetSpriteClip(string actorId, int side, float height) =>
        _field != null && _field.SetSpriteClip(actorId, side, height) == Error.Ok;

    public PortablePresentedDrawing? GetPresentedActorDrawing(string actorId)
    {
        if (_field?.GetPresentedActorDrawing(actorId) is not { } d) return null;
        var sz = d.Size ?? Vector2.Zero;
        return new PortablePresentedDrawing(d.Id, sz.X, sz.Y, new NumVector2(d.Offset.X, d.Offset.Y), 1);
    }

    public bool TryGetDrawingAnchor(string actorId, int index, out NumVector3 offset)
    {
        if (_field != null && _field.TryGetDrawingAnchor(actorId, index, out var g))
        {
            offset = FromGodot(g);
            return true;
        }
        offset = default;
        return false;
    }

    public void UpdateCharacterDirection(string actorId, bool walking, float? requestedHeading = null, string? locomotion = null) =>
        _field?.UpdateCharacterDirection(actorId, walking, requestedHeading, locomotion);

    public bool SetModelOrder(string actorId, PortableModelOrder order, NumVector2? layer = null) =>
        _field != null && _field.SetModelOrder(actorId, (ModelOrder)order, layer is { } l ? new Vector2(l.X, l.Y) : null) == Error.Ok;

    public bool SetModelScreenBound(string actorId, PortableModelScreenBound? bound) =>
        _field != null && _field.SetModelScreenBound(actorId, bound is { } b
            ? new ModelScreenBound(ToGodot(b.Centre), b.HalfSize, new Vector2(b.Margin.X, b.Margin.Y), b.NearestDepth)
            : null) == Error.Ok;

    public bool SetRigLight(string actorId, Rgba32 tint, NumVector3? back = null) =>
        _field != null && _field.SetRigLight(actorId, ToGodot(tint), back is { } b ? ToGodot(b) : null) == Error.Ok;

    public bool SetActorSpecular(string actorId, float strength) =>
        _field != null && _field.SetActorSpecular(actorId, strength) == Error.Ok;

    public bool SetActorVertexLight(string actorId, PortableVertexLight? light)
    {
        if (_field == null) return false;
        if (light == null) return _field.SetActorVertexLight(actorId, null) == Error.Ok;
        var dirs = new Vector3[light.Directions.Count];
        for (int i = 0; i < dirs.Length; i++) dirs[i] = ToGodot(light.Directions[i]);
        var cols = new Vector3[light.Colours.Count];
        for (int i = 0; i < cols.Length; i++) cols[i] = ToGodot(light.Colours[i]);
        return _field.SetActorVertexLight(actorId, new VertexLight(ToGodot(light.Ambient), dirs, cols, light.NormalStep, light.ShadeStep, light.Limit, light.ColourLimit)) == Error.Ok;
    }

    public float GetRigDrawingHeight(string actorId) => _field?.GetRigDrawingHeight(actorId) ?? 0f;

    public bool SetGeometryTintOffset(PortableGeometryTintOffset? offset) =>
        _field != null && _field.SetGeometryTintOffset(offset is { } o
            ? new GeometryTintOffset((GeometryTintBase)o.Base, o.Red, o.Green, o.Blue, o.Unit, o.Ceiling)
            : null) == Error.Ok;

    public bool SetCameraView(NumVector3 eye, NumVector3 target) =>
        _field != null && _field.SetCameraView(ToGodot(eye), ToGodot(target)) == Error.Ok;
    public bool SetCameraOrbitControl(bool enabled, float step = MathF.PI / 4f, int ticks = 8) =>
        _field != null && _field.SetCameraOrbitControl(enabled, step, ticks) == Error.Ok;
    public bool SnapCamera(CameraPart component, NumVector3 destination) =>
        _field != null && _field.SnapCamera(component, ToGodot(destination)) == Error.Ok;

    private BackgroundLayer? FindBackgroundLayer(string resourceId)
    {
        if (_field == null) return null;
        foreach (var layer in _field.BackgroundLayers)
            if (string.Equals(layer.Resource, resourceId, StringComparison.Ordinal))
                return layer;
        return null;
    }

    public bool SetBackgroundLayerEnabled(string resourceId, bool enabled)
    {
        var layer = FindBackgroundLayer(resourceId);
        if (layer?.View == null) return false;
        layer.View.Visible = enabled;
        return true;
    }

    public bool SetBackgroundColors(string resourceId, NumVector3 top, NumVector3 middle, NumVector3 bottom, float? lowerAnchorScale = null)
    {
        var layer = FindBackgroundLayer(resourceId);
        if (layer == null || _field == null) return false;
        return _field.SetBackgroundColors(layer, new Color(top.X, top.Y, top.Z), new Color(middle.X, middle.Y, middle.Z), new Color(bottom.X, bottom.Y, bottom.Z), lowerAnchorScale) == Error.Ok;
    }

    public bool SetBackgroundPanorama(string resourceId, float turns)
    {
        var layer = FindBackgroundLayer(resourceId);
        return layer != null && _field != null && _field.SetBackgroundPanorama(layer, turns) == Error.Ok;
    }

    public bool SetBackgroundPanoramaPicture(string resourceId, RasterImage image, NumVector2 pixelSize)
    {
        var layer = FindBackgroundLayer(resourceId);
        if (layer == null || _field == null) return false;
        using var gi = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Pixels);
        var tex = ImageTexture.CreateFromImage(gi);
        return _field.SetBackgroundPanoramaPicture(layer, tex, new Vector2(pixelSize.X, pixelSize.Y)) == Error.Ok;
    }

    public bool SetBackgroundAnchor(float distance, float height) =>
        _field != null && _field.SetBackgroundAnchor(distance, height) == Error.Ok;

    public NumVector2 ProjectToScreen(NumVector3 worldPosition)
    {
        var p = _inner.Camera.UnprojectPosition(ToGodot(worldPosition));
        return new NumVector2(p.X, p.Y);
    }
    public bool IsBehindCamera(NumVector3 worldPosition) => _inner.Camera.IsPositionBehind(ToGodot(worldPosition));

    public bool SetScreenBackground(Rgba32 color) => _field != null && _field.SetScreenBackground(ToGodot(color)) == Error.Ok;
    public void FadeScreen(bool fadeIn, int ticks) => _field?.FadeScreen(fadeIn, ticks);
    public void SetScreenFade(ScreenFadeMode mode, float level, float ratePerTick) => _field?.SetScreenFade(mode, level, ratePerTick);
    public bool SetScreenColorEffect(Rgba32 color, int ticks, PortableScreenBlend blend = PortableScreenBlend.Mix, bool actorClock = false, float gain = 1f, bool releaseWhenZero = false)
    {
        if (_field == null) return false;
        var gBlend = blend switch
        {
            PortableScreenBlend.Add => CanvasItemMaterial.BlendModeEnum.Add,
            PortableScreenBlend.Subtract => CanvasItemMaterial.BlendModeEnum.Sub,
            _ => CanvasItemMaterial.BlendModeEnum.Mix,
        };
        return _field.SetScreenColorEffect(ToGodot(color), ticks, gBlend, actorClock, gain, releaseWhenZero) == Error.Ok;
    }
    public bool SetScreenDistortion(PortableScreenDistortion d) =>
        _field != null && _field.SetScreenDistortion(new Vector2I(d.GridX, d.GridY), new Vector2(d.Amplitude.X, d.Amplitude.Y), new Vector2(d.Frequency.X, d.Frequency.Y), new Vector2(d.Speed.X, d.Speed.Y), d.Ticks) == Error.Ok;
    public bool SetScreenTwist(NumVector2 frame, float turn, float gain, bool held, float trail = 0f) =>
        _field != null && _field.SetScreenTwist(new Vector2(frame.X, frame.Y), turn, gain, held, trail) == Error.Ok;
    public void StopScreenTwist() => _field?.StopScreenTwist();
    public bool SetScreenHold(float opacity) => _field != null && _field.SetScreenHold(opacity) == Error.Ok;
    public void StopScreenHold() => _field?.StopScreenHold();
    public bool StopScreenDistortion(int ticks = 0, bool release = false) =>
        _field != null && _field.StopScreenDistortion(ticks, release) == Error.Ok;
    public bool SetScreenPrompt(string text, bool visible = true)
    {
        if (_field == null) return false;
        _field.SetScreenPrompt(text, visible);
        return true;
    }

    public void OpenDialogue(string actorId, string text, PortableDialogueStyle style)
    {
        if (_field == null) return;
        _openDialogues.Add(actorId);
        var gs = DialogueStyle.Default with
        {
            Position = new Vector2(style.Position.X, style.Position.Y),
            Size = new Vector2(style.Size.X, style.Size.Y),
            ShowPortrait = style.ShowPortrait,
            Wrap = style.Wrap,
        };
        _inner.OpenDialogue(actorId, new DialogueMessage(text), gs);
    }

    public void AdvanceDialogue() => _field?.AdvanceDialogue();

    public bool ShowScreenQuads(string key, IReadOnlyList<PortableScreenQuad> quads, IReadOnlyDictionary<string, RasterImage>? textures = null, NumVector2? screenPosition = null, string actorId = "")
    {
        if (_field == null) return false;
        var list = new List<FieldScene.ScreenQuad>(quads.Count);
        foreach (var q in quads)
        {
            Texture2D? tex = ResolveScreenTexture(q.TextureName, textures);
            if (tex != null && q.UvRect is { } uv) tex = ScreenTextureRegion(tex, uv);
            var tint = q.Tint is { } t ? new Color(t.X, t.Y, t.Z, t.W) : Colors.White;
            CanvasItemMaterial.BlendModeEnum? blend = q.Blend switch
            {
                "add" => CanvasItemMaterial.BlendModeEnum.Add,
                "subtract" => CanvasItemMaterial.BlendModeEnum.Sub,
                _ => CanvasItemMaterial.BlendModeEnum.Mix,
            };
            list.Add(new FieldScene.ScreenQuad(tex, new Vector2(q.Position.X, q.Position.Y), new Vector2(q.Size.X, q.Size.Y), tint, q.FlipH, q.FlipV, blend, q.Blend == "display", q.RotationRadians, q.Smooth));
        }
        return _field.ShowScreenQuads(key, list, screenPosition is { } sp ? new Vector2(sp.X, sp.Y) : null, actorId) == Error.Ok;
    }

    public bool ShowScreenPolygons(string key, IReadOnlyList<PortableScreenPolygon> polygons, IReadOnlyDictionary<string, RasterImage>? textures = null)
    {
        if (_field == null) return false;
        var list = new List<ScreenPolygon>(polygons.Count);
        foreach (var p in polygons)
        {
            Texture2D? tex = string.IsNullOrEmpty(p.TextureName) ? null : ResolveScreenTexture(p.TextureName, textures);
            var corners = new Vector2[p.Points.Length];
            for (int i = 0; i < p.Points.Length; i++) corners[i] = new Vector2(p.Points[i].X, p.Points[i].Y);
            var uvs = new Vector2[p.Points.Length];
            if (p.Uvs != null)
                for (int i = 0; i < Math.Min(p.Uvs.Length, uvs.Length); i++) uvs[i] = new Vector2(p.Uvs[i].X, p.Uvs[i].Y);
            var colors = new Color[p.Colours.Length];
            for (int i = 0; i < p.Colours.Length; i++) colors[i] = new Color(p.Colours[i].X, p.Colours[i].Y, p.Colours[i].Z, p.Colours[i].W);
            var blend = p.Blend switch
            {
                "add" => CanvasItemMaterial.BlendModeEnum.Add,
                "subtract" => CanvasItemMaterial.BlendModeEnum.Sub,
                _ => CanvasItemMaterial.BlendModeEnum.Mix,
            };
            list.Add(new ScreenPolygon(tex, corners, uvs, colors, p.Depth > 0f ? p.Depth : 1f, blend, p.Smooth));
        }
        return _field.ShowScreenPolygons(key, list) == Error.Ok;
    }

    /// <summary>The part of <paramref name="texture"/> a quad's <see cref="PortableScreenQuad.UvRect"/> names (left, top, width,
    /// height, each a fraction of the texture), made once for each texture and part.</summary>
    private Texture2D ScreenTextureRegion(Texture2D texture, NumVector4 uv)
    {
        var key = (texture, uv);
        if (_screenRegions.TryGetValue(key, out var region)) return region;
        var size = texture.GetSize();
        region = new AtlasTexture { Atlas = texture, Region = new Rect2(uv.X * size.X, uv.Y * size.Y, uv.Z * size.X, uv.W * size.Y) };
        _screenRegions[key] = region;
        return region;
    }

    private readonly Dictionary<(Texture2D Texture, NumVector4 Uv), AtlasTexture> _screenRegions = new();

    /// <summary>
    /// The camera views (<see cref="ShowCameraView"/>) by name: each a viewport sharing the scene's world, its camera,
    /// the render layer its actors are put on (its own, which its camera alone sees) and the actors it shows.
    /// </summary>
    private readonly Dictionary<string, (SubViewport View, Camera3D Camera, uint Layer, List<string> Actors)> _cameraViews = new(StringComparer.Ordinal);

    /// <summary>The render layers camera views take, one each: layers 16 to 20.</summary>
    private static readonly uint[] CameraViewLayers = { 1u << 19, 1u << 18, 1u << 17, 1u << 16, 1u << 15 };

    public bool ShowCameraView(string name, IReadOnlyList<string> actorIds, NumVector3 eye, NumVector3 target, NumVector3 up, float fovDegrees, float near, float far, NumVector2 pixels)
    {
        if (_field == null || string.IsNullOrEmpty(name) || !float.IsFinite(fovDegrees) || fovDegrees <= 0f || fovDegrees >= 180f || !(near > 0f) || !(far > near)
            || !(pixels.X >= 1f) || !(pixels.Y >= 1f) || eye == target) return false;
        if (!_cameraViews.TryGetValue(name, out var view))
        {
            uint layer = CameraViewLayers.FirstOrDefault(free => _cameraViews.Values.All(other => other.Layer != free));
            if (layer == 0) return false;
            var viewport = new SubViewport { Name = "CameraView", TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always, UseHdr2D = _inner.Camera.GetViewport().UseHdr2D };
            var camera = new Camera3D { CullMask = layer, KeepAspect = Camera3D.KeepAspectEnum.Height, Current = true };
            viewport.AddChild(camera);
            _field.AddChild(viewport);
            view = (viewport, camera, layer, new List<string>());
            _cameraViews[name] = view;
        }
        view.View.World3D = _inner.Camera.GetViewport().World3D;
        view.View.Size = new Vector2I((int)pixels.X, (int)pixels.Y);
        var from = new Vector3(eye.X, eye.Y, eye.Z);
        var to = new Vector3(target.X, target.Y, target.Z);
        var above = new Vector3(up.X, up.Y, up.Z);
        if ((to - from).Cross(above).LengthSquared() < 1e-12f) above = Mathf.Abs((to - from).Normalized().Y) < 0.99f ? Vector3.Up : Vector3.Back;
        view.Camera.LookAtFromPosition(from, to, above);
        view.Camera.Fov = fovDegrees; view.Camera.Near = near; view.Camera.Far = far;
        // Its actors are put on its layer (and taken off it when it leaves them), keeping the scene's own layers.
        foreach (string left in view.Actors.Where(id => !actorIds.Contains(id)).ToList()) { SetCameraViewLayer(left, view.Layer, false); view.Actors.Remove(left); }
        foreach (string id in actorIds)
            if (_field.Actors.ContainsKey(id))
            {
                SetCameraViewLayer(id, view.Layer, true);
                if (!view.Actors.Contains(id)) view.Actors.Add(id);
            }
        return true;
    }

    public void HideCameraView(string name)
    {
        if (!_cameraViews.Remove(name, out var view)) return;
        foreach (string id in view.Actors) SetCameraViewLayer(id, view.Layer, false);
        view.View.QueueFree();
    }

    private void SetCameraViewLayer(string actorId, uint layer, bool shown)
    {
        if (_field == null || !_field.Actors.TryGetValue(actorId, out var actor)) return;
        var pending = new Stack<Node>();
        pending.Push(actor);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is VisualInstance3D visual) visual.Layers = shown ? visual.Layers | layer : visual.Layers & ~layer;
            foreach (var child in node.GetChildren()) pending.Push(child);
        }
    }

    private Texture2D? ResolveScreenTexture(string name, IReadOnlyDictionary<string, RasterImage>? textures)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (_cameraViews.TryGetValue(name, out var cameraView)) return cameraView.View.GetTexture();
        if (textures != null && textures.TryGetValue(name, out var img))
        {
            using var gi = Image.CreateFromData(img.Width, img.Height, false, Image.Format.Rgba8, img.Pixels);
            var tex = ImageTexture.CreateFromImage(gi);
            _fieldTextures[name] = tex;
            return tex;
        }
        if (_fieldTextures.TryGetValue(name, out var existing)) return existing;
        if (_effectTextures.TryGetValue(name, out var eff)) return eff;
        return null;
    }

    public void HideScreenQuads(string key) => _field?.HideScreenQuads(key);
    public void HideScreenPolygons(string key) => _field?.HideScreenPolygons(key);

    public void DrawLines(string key, ReadOnlySpan<PortableLine> lines, bool additive = true, uint layerMask = 1)
    {
        if (_inner is not FieldScene scene) return;
        var converted = new FieldLine[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            converted[i] = new FieldLine(ToGodot(l.Start), ToGodot(l.End), ToGodot(l.StartColour), ToGodot(l.EndColour));
        }
        scene.DrawLines(key, converted, additive, layerMask);
    }

    public void RegisterTexture(string id, RasterImage image)
    {
        using var img = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Pixels);
        _effectTextures[id] = ImageTexture.CreateFromImage(img);
    }

    public void RegisterModelTexture(string id, RasterImage image)
    {
        using var img = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Pixels);
        var texture = ImageTexture.CreateFromImage(img);
        _effectTextures[id] = texture;
        if (_pixelArtModels) FieldScene.MarkPixelArt(texture);
    }

    public void RegisterTexture(string id, Texture2D texture) => _effectTextures[id] = texture;

    public void DrawTriangles(string key, ReadOnlySpan<PortableTriangle> triangles, uint layerMask = 1, float emissionBoost = 0f)
    {
        if (_inner is not FieldScene scene) return;
        var converted = new FieldTriangle[triangles.Length];
        for (int i = 0; i < triangles.Length; i++)
        {
            var t = triangles[i];
            Texture2D? tex = t.TextureId != null && _effectTextures.TryGetValue(t.TextureId, out var known) ? known : null;
            var blend = t.Blend switch
            {
                PortableFieldBlend.Add => FieldBlend.Add,
                PortableFieldBlend.Subtract => FieldBlend.Subtract,
                _ => FieldBlend.Mix,
            };
            converted[i] = new FieldTriangle(
                tex, blend,
                ToGodot(t.A), ToGodot(t.B), ToGodot(t.C),
                new Vector2(t.UvA.X, t.UvA.Y), new Vector2(t.UvB.X, t.UvB.Y), new Vector2(t.UvC.X, t.UvC.Y),
                new Color(t.ColourA.X, t.ColourA.Y, t.ColourA.Z, t.ColourA.W),
                new Color(t.ColourB.X, t.ColourB.Y, t.ColourB.Z, t.ColourB.W),
                new Color(t.ColourC.X, t.ColourC.Y, t.ColourC.Z, t.ColourC.W),
                t.Pull, t.DepthTest);
        }
        scene.DrawTriangles(key, converted, layerMask, emissionBoost);
    }

    public void RemoveTriangles(string key)
    {
        if (_inner is FieldScene scene) scene.RemoveTriangles(key);
        RemoveEffectLight(key);
    }

    public PortableCameraView? GetCameraView()
    {
        var cam = _inner.Camera;
        if (cam == null || !cam.IsInsideTree()) return null;
        var gt = cam.GlobalTransform;
        var inv = gt.AffineInverse();
        return new PortableCameraView(
            FromGodot(cam.GlobalPosition),
            FromGodot(gt.Basis.X),
            FromGodot(gt.Basis.Y),
            FromGodot(gt.Basis.Z),
            FromGodotTransform(inv),
            FromGodotTransform(gt),
            cam.Fov,
            cam.Near);
    }

    public float EffectEmissionBoost => Display.FieldLighting.EffectBoost(_inner.Node);

    public void SetEffectLight(string key, NumVector3 position, NumVector3 color, int sprites, float range)
    {
        if (!Display.FieldLighting.Enhanced)
        {
            if (_effectLights.TryGetValue(key, out var existing) && GodotObject.IsInstanceValid(existing))
                existing.Visible = false;
            return;
        }
        if (!GodotObject.IsInstanceValid(_inner.Node)) return;
        if (!_effectLights.TryGetValue(key, out var light) || !GodotObject.IsInstanceValid(light))
        {
            light = new OmniLight3D { Name = $"EffectGlow_{key}", OmniRange = range, OmniAttenuation = 1.5f, ShadowEnabled = false, LightSpecular = 0 };
            _inner.Node.AddChild(light);
            light.TopLevel = true;
            _effectLights[key] = light;
        }
        Display.FieldLighting.Cast(light, ToGodot(position), new Color(color.X, color.Y, color.Z, 0f), sprites);
    }

    public void RemoveEffectLight(string key)
    {
        if (_effectLights.Remove(key, out var light) && GodotObject.IsInstanceValid(light))
            light.QueueFree();
    }

    public bool PresentCommand(PresentationReceipt receipt, FieldCommand command, Action<PresentationReceipt> onComplete) =>
        _inner is FieldScene scene && scene.Present(receipt, command, onComplete) == Error.Ok;

    public void SetScreenBlank(bool blank)
    {
        if (_inner is FieldScene scene) scene.SetScreenBlank(blank);
    }

    public float ScreenFadeLevel => _inner is FieldScene scene ? scene.ScreenFadeLevel : 0f;

    public NumVector2? UnprojectPosition(NumVector3 worldPoint)
    {
        var cam = _inner.Camera;
        if (cam == null || !cam.IsInsideTree()) return null;
        var gp = ToGodot(worldPoint);
        if (cam.IsPositionBehind(gp)) return null;
        var p = cam.UnprojectPosition(gp);
        return new NumVector2(p.X, p.Y);
    }

    public void SetActorPartHighlight(string actorId, int[]? boneLimbs, int part)
    {
        if (_inner.Actors.TryGetValue(actorId, out var node) && GodotObject.IsInstanceValid(node))
            Models.PartHighlight.Apply(node, boneLimbs, part);
    }

    public void PulseActorPartHighlight(string actorId, float pulse, float flash)
    {
        if (_inner.Actors.TryGetValue(actorId, out var node) && GodotObject.IsInstanceValid(node))
            Models.PartHighlight.Pulse(node, pulse, flash);
    }

    public void ShowRangeEllipsoid(string key, NumMatrix4x4 space, NumVector3 centre, float yawRadians, NumVector3 radii, Rgba32 color, int meridians = 4, int steps = 32)
    {
        if (!GodotObject.IsInstanceValid(_inner.Node)) return;
        if (!_ellipsoids.TryGetValue(key, out var ellipsoid))
            _ellipsoids[key] = ellipsoid = new Models.WireframeEllipsoid();
        ellipsoid.Show(_inner.Node, ToGodotTransform(space), ToGodot(centre), yawRadians, ToGodot(radii), ToGodot(color), meridians, steps);
    }

    public void HideRangeEllipsoid(string key)
    {
        if (_ellipsoids.TryGetValue(key, out var ellipsoid))
            ellipsoid.Hide();
    }

    public void ShowFloatingText(string text, NumVector3 worldPosition, Rgba32 color, int frames, float pixelSize = 0.008f, int fontSize = 36, float risePerFrame = 0.015f)
    {
        if (!GodotObject.IsInstanceValid(_inner.Node)) return;
        var label = new Label3D
        {
            Text = text,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            PixelSize = pixelSize,
            FontSize = fontSize,
            OutlineSize = 8,
            Modulate = ToGodot(color),
            Position = ToGodot(worldPosition),
        };
        _inner.Node.AddChild(label);
        _floatingTexts.Add((label, frames, risePerFrame));
    }

    public void StepFloatingTexts()
    {
        for (int i = _floatingTexts.Count - 1; i >= 0; i--)
        {
            var (label, frames, rise) = _floatingTexts[i];
            if (--frames <= 0 || !GodotObject.IsInstanceValid(label))
            {
                if (GodotObject.IsInstanceValid(label)) label.QueueFree();
                _floatingTexts.RemoveAt(i);
                continue;
            }
            label.Position += new Vector3(0, rise, 0);
            _floatingTexts[i] = (label, frames, rise);
        }
    }

    public void ClearFloatingTexts()
    {
        foreach (var (label, _, _) in _floatingTexts)
            if (GodotObject.IsInstanceValid(label)) label.QueueFree();
        _floatingTexts.Clear();
    }

    private Skeleton3D? FindSkeleton(string actorId)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var node) || !GodotObject.IsInstanceValid(node)) return null;
        if (_skeletons.TryGetValue(actorId, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
        if (node.FindChildren("*", "Skeleton3D", true, false) is { Count: > 0 } list)
        {
            var sk = (Skeleton3D)list[0];
            _skeletons[actorId] = sk;
            return sk;
        }
        return null;
    }

    private AnimationPlayer? FindAnimationPlayer(string actorId)
    {
        if (_field != null && _field.Rigs.TryGetValue(actorId, out var rig) && rig.Player != null && GodotObject.IsInstanceValid(rig.Player))
            return rig.Player;
        if (!_inner.Actors.TryGetValue(actorId, out var node) || !GodotObject.IsInstanceValid(node)) return null;
        return node.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } list ? (AnimationPlayer)list[0] : null;
    }

    public float ActorHeading(string actorId) =>
        _inner is FieldScene scene && scene.ActorHeadings.TryGetValue(actorId, out float heading) ? heading : 0f;

    public void SetActorHeading(string actorId, float radians)
    {
        if (_inner is FieldScene scene && scene.Actors.ContainsKey(actorId))
            scene.UpdateCharacterDirection(actorId, false, radians);
    }

    public bool TryGetActorShape(string actorId, out NumVector3 angles, out NumVector3 scale, out int swayCount)
    {
        if (_inner is FieldScene scene && scene.TryGetActorShape(actorId, out var shape))
        {
            angles = FromGodot(shape.Angles);
            scale = FromGodot(shape.Scale);
            swayCount = shape.SwayCount;
            return true;
        }
        angles = NumVector3.Zero;
        scale = NumVector3.One;
        swayCount = 0;
        return false;
    }

    public void ApplyActorBody(string actorId)
    {
        if (_inner is not FieldScene scene || !scene.Actors.TryGetValue(actorId, out var node) || !GodotObject.IsInstanceValid(node)) return;
        node.Basis = Basis.Identity;
        if (scene.TryGetActorShape(actorId, out var shape)) scene.SetActorBody(actorId, shape.Body);
    }

    public ActorActivity ActorActivity(string actorId) =>
        _inner is FieldScene scene && scene.Actors.ContainsKey(actorId) ? scene.Activity(actorId) : World.ActorActivity.None;

    public string ActorCurrentAnimation(string actorId) =>
        FindAnimationPlayer(actorId)?.CurrentAnimation ?? "";

    public double ActorAnimationPosition(string actorId)
    {
        var player = FindAnimationPlayer(actorId);
        return player != null && !string.IsNullOrEmpty(player.CurrentAnimation) ? player.CurrentAnimationPosition : 0.0;
    }

    public double ActorAnimationLength(string actorId, string? clip = null)
    {
        var player = FindAnimationPlayer(actorId);
        if (player == null) return 0.0;
        if (clip != null) return player.HasAnimation(clip) ? player.GetAnimation(clip).Length : 0.0;
        return player.CurrentAnimationLength;
    }

    public bool HasActorAnimation(string actorId, string clip) =>
        FindAnimationPlayer(actorId)?.HasAnimation(clip) == true;

    public void SetActorAnimationSpeed(string actorId, float speedScale)
    {
        if (FindAnimationPlayer(actorId) is { } player) player.SpeedScale = speedScale;
    }

    public NumMatrix4x4? ActorBoneGlobalTransform(string actorId, string boneName)
    {
        var skeleton = FindSkeleton(actorId);
        if (skeleton == null) return null;
        int index = skeleton.FindBone(boneName);
        if (index < 0) return null;
        return FromGodotTransform(skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(index));
    }

    public NumMatrix4x4? ActorWeaponBoneGlobalTransform(string actorId, string boneName)
    {
        var skeleton = FindSkeleton(actorId);
        if (skeleton?.GetNodeOrNull<Node3D>("Weapon") is not { } mount || mount.GetChildCount() == 0) return null;
        if (mount.GetChild(0) is not Node3D model) return null;
        foreach (var found in model.FindChildren("*", "Skeleton3D", true, false))
        {
            var rig = (Skeleton3D)found;
            int index = rig.FindBone(boneName);
            if (index >= 0) return FromGodotTransform(rig.GlobalTransform * rig.GetBoneGlobalPose(index));
        }
        return FromGodotTransform(model.GlobalTransform);
    }

    public bool AttachActorToBone(string actorId, string parentActorId, string boneName, NumMatrix4x4 localTransform)
    {
        var parentSkel = FindSkeleton(parentActorId);
        if (parentSkel == null) return false;
        int held = parentSkel.FindBone(boneName);
        if (held < 0) return false;
        var ownSkel = FindSkeleton(actorId);
        var player = FindAnimationPlayer(actorId);
        if (ownSkel != null && !_savedSkeletonSpaces.ContainsKey(actorId))
            _savedSkeletonSpaces[actorId] = ownSkel.Transform;
        if (player?.AssignedAnimation == "rest" && ownSkel != null)
        {
            player.Stop(true);
            ownSkel.ResetBonePose(0);
            if (ownSkel.GetBoneCount() > 1) ownSkel.ResetBonePose(1);
        }
        var bone = parentSkel.GlobalTransform * parentSkel.GetBoneGlobalPose(held);
        if (ownSkel != null) ownSkel.GlobalTransform = bone * ToGodotTransform(localTransform);
        return true;
    }

    public void DetachActorFromBone(string actorId)
    {
        if (!_savedSkeletonSpaces.Remove(actorId, out var saved)) return;
        if (FindSkeleton(actorId) is { } skel) skel.Transform = saved;
        if (FindAnimationPlayer(actorId) is { } player && player.AssignedAnimation == "rest") { player.Play("rest"); player.Advance(0); }
    }

    public float ActorWeaponReach(string actorId)
    {
        var skeleton = FindSkeleton(actorId);
        if (skeleton?.GetNodeOrNull<Node3D>("Weapon") is not { } mount || mount.GetChildCount() == 0 || mount.GetChild(0) is not Node3D model) return 0f;
        float reach = 0f;
        foreach (var found in model.FindChildren("*", "MeshInstance3D", true, false))
            if (((MeshInstance3D)found).Mesh is { } mesh) reach = Math.Max(reach, Math.Max(-mesh.GetAabb().Position.X, mesh.GetAabb().End.X));
        return reach;
    }

    public void SetActorWeaponGlow(string actorId, int grey)
    {
        var skeleton = FindSkeleton(actorId);
        if (skeleton?.GetNodeOrNull<Node3D>("Weapon") is not { } mount) return;
        foreach (var found in mount.FindChildren("*", "MeshInstance3D", true, false))
        {
            var instance = (MeshInstance3D)found;
            if (instance.Mesh == null) continue;
            for (int surface = 0; surface < instance.Mesh.GetSurfaceCount(); surface++)
            {
                if (grey == 0 || instance.Mesh.SurfaceGetMaterial(surface) is not StandardMaterial3D made) { instance.SetSurfaceOverrideMaterial(surface, null); continue; }
                var flat = (StandardMaterial3D)made.Duplicate();
                flat.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
                flat.VertexColorUseAsAlbedo = false;
                flat.AlbedoColor = new Color(grey / 128f, grey / 128f, grey / 128f, made.AlbedoColor.A);
                instance.SetSurfaceOverrideMaterial(surface, flat);
            }
        }
    }

    public void ProjectActorNear(string actorId, float projection, float far, float unitsPerMetre, Func<NumVector3, float, float, float, (NumVector2 Screen, NumVector3 Drawn)> project, Func<NumVector2, NumVector2, NumVector2, bool> gpuDrops)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var node) || !GodotObject.IsInstanceValid(node)) return;
        var cam = _inner.Camera;
        if (cam == null || FindSkeleton(actorId) == null) return;
        if (!_nearProjectors.TryGetValue(actorId, out var projector))
            _nearProjectors[actorId] = projector = new Models.RigNearProjector();
        projector.Update(node, cam, projection, far, unitsPerMetre, (v, p, l, n) => project(v, p, l, n), (a, b, c) => gpuDrops(a, b, c));
    }

    public bool SpawnGltfActor(string actorId, string gltfPath)
    {
        if (_inner is not FieldScene scene) return false;
        var doc = new GltfDocument();
        var state = new GltfState();
        if (doc.AppendFromFile(gltfPath, state) != Error.Ok) return false;
        if (doc.GenerateScene(state) is not Node3D rig) return false;
        if (scene.Actors.ContainsKey(actorId)) scene.RemoveActor(actorId);
        var node = new Node3D { Name = "Actor_" + actorId.Replace(':', '_') };
        scene.Geometry.AddChild(node);
        scene.Actors[actorId] = node;
        if (scene.PrepareRigBank(actorId, "base", rig) != Error.Ok) return false;
        return scene.ActivateRig(scene.RigBanks[(actorId, "base")]) == Error.Ok;
    }

    public bool SpawnCompiledModel(string actorId, string cacheKey, byte[] artifact, int headBone = -1)
    {
        if (_inner is not FieldScene scene) return false;
        _modelsBackend ??= new GodotAssetBackend();
        var rig = _modelsBackend.InstantiateModel(cacheKey, artifact);
        if (scene.Actors.ContainsKey(actorId)) scene.RemoveActor(actorId);
        var node = new Node3D { Name = "Actor_" + actorId.Replace(':', '_') };
        scene.Geometry.AddChild(node);
        scene.Actors[actorId] = node;
        if (scene.PrepareRigBank(actorId, "base", rig) != Error.Ok) return false;
        if (scene.ActivateRig(scene.RigBanks[(actorId, "base")]) != Error.Ok) return false;
        Models.CharacterQuality.Apply(node, headBone);
        return true;
    }

    public bool AddCompiledAnimationClips(string actorId, IReadOnlyList<(string Clip, Models.RigClip Animation)> clips)
    {
        var player = FindAnimationPlayer(actorId);
        var skeleton = FindSkeleton(actorId);
        if (player == null || skeleton == null) return false;
        RiggedModel3D.InstallClips(player, skeleton, clips);
        return true;
    }

    public void LoadScreenPictures(IReadOnlyList<(RasterImage Image, Rgba32? Fill)> layers)
    {
        if (_inner is not FieldScene scene) return;
        var built = new (Texture2D Texture, Color? Fill)[layers.Count];
        for (int i = 0; i < layers.Count; i++)
        {
            var src = layers[i].Image;
            using var img = Image.CreateFromData(src.Width, src.Height, false, Image.Format.Rgba8, src.Pixels);
            var tex = ImageTexture.CreateFromImage(img);
            Color? fill = layers[i].Fill is { } f ? new Color(f.Red / 255f, f.Green / 255f, f.Blue / 255f, f.Alpha / 255f) : null;
            built[i] = (tex, fill);
        }
        scene.LoadScreenPictures(built);
    }

    public void SetScreenPicturesOverMask(uint mask)
    {
        if (_inner is FieldScene scene) scene.ScreenPicturesOverMask = mask;
    }

    public void CarryScreenPicturesFrom(IPortableFieldPresentation previous)
    {
        if (_inner is FieldScene scene && previous is GodotPortableFieldPresentation prev && prev._inner is FieldScene prevScene)
            scene.CarryScreenPictures(prevScene);
    }

    public bool AddActorAnimationSet(string actorId, string gltfPath)
    {
        var player = FindAnimationPlayer(actorId);
        if (player == null) return false;
        var doc = new GltfDocument();
        var state = new GltfState();
        if (doc.AppendFromFile(gltfPath, state) != Error.Ok) return false;
        if (doc.GenerateScene(state) is not Node3D donor) return false;
        try
        {
            if (donor.FindChildren("*", "AnimationPlayer", true, false) is not { Count: > 0 } players) return false;
            var source = (AnimationPlayer)players[0];
            var lib = player.HasAnimationLibrary("") ? player.GetAnimationLibrary("") : new AnimationLibrary();
            if (!player.HasAnimationLibrary("")) player.AddAnimationLibrary("", lib);
            foreach (string name in source.GetAnimationList())
                if (!lib.HasAnimation(name)) lib.AddAnimation(name, source.GetAnimation(name));
            return true;
        }
        finally
        {
            donor.Free();
        }
    }

    public bool RemoveActor(string actorId)
    {
        ClearActorEquipment(actorId);
        _skeletons.Remove(actorId);
        _nearProjectors.Remove(actorId);
        _savedSkeletonSpaces.Remove(actorId);
        if (_inner is FieldScene scene && scene.Actors.TryGetValue(actorId, out var node))
        {
            scene.RemoveActor(actorId);
            if (GodotObject.IsInstanceValid(node)) node.QueueFree();
            return true;
        }
        return false;
    }

    public bool AttachActorEquipment(string actorId, string boneName, string gltfPath, bool shield, NumMatrix4x4 localTransform)
    {
        _equipment.TryGetValue(actorId, out var armed);
        var prev = shield ? armed.Shield : armed.Weapon;
        prev?.GetParent()?.QueueFree();
        armed = shield ? (armed.Weapon, null) : (null, armed.Shield);
        _equipment[actorId] = armed;
        if (string.IsNullOrEmpty(gltfPath)) return true;
        var skeleton = FindSkeleton(actorId);
        if (skeleton == null) return false;
        int index = skeleton.FindBone(boneName);
        if (index < 0) return false;
        var doc = new GltfDocument();
        var state = new GltfState();
        if (doc.AppendFromFile(gltfPath, state) != Error.Ok) return false;
        if (doc.GenerateScene(state) is not Node3D model) return false;
        var mount = new BoneAttachment3D { Name = shield ? "Shield" : "Weapon", BoneName = skeleton.GetBoneName(index) };
        skeleton.AddChild(mount);
        model.Transform = ToGodotTransform(localTransform);
        mount.AddChild(model);
        _equipment[actorId] = shield ? (armed.Weapon, model) : (model, armed.Shield);
        return true;
    }

    public bool AttachCompiledEquipment(string actorId, int boneIndex, string cacheKey, byte[] artifact, bool shield, NumMatrix4x4 localTransform, bool visible = true)
    {
        _equipment.TryGetValue(actorId, out var armed);
        var prev = shield ? armed.Shield : armed.Weapon;
        prev?.GetParent()?.QueueFree();
        armed = shield ? (armed.Weapon, null) : (null, armed.Shield);
        _equipment[actorId] = armed;
        if (string.IsNullOrEmpty(cacheKey) || artifact.Length == 0 || boneIndex < 0) return true;
        var skeleton = FindSkeleton(actorId);
        if (skeleton == null || boneIndex >= skeleton.GetBoneCount()) return false;
        _modelsBackend ??= new GodotAssetBackend();
        var model = _modelsBackend.InstantiateModel(cacheKey, artifact);
        Models.CharacterQuality.Apply(model);
        var mount = new BoneAttachment3D { Name = shield ? "Shield" : "Weapon", BoneName = skeleton.GetBoneName(boneIndex) };
        skeleton.AddChild(mount);
        model.Transform = ToGodotTransform(localTransform);
        model.Visible = visible;
        mount.AddChild(model);
        _equipment[actorId] = shield ? (armed.Weapon, model) : (model, armed.Shield);
        return true;
    }

    public void SetActorEquipmentVisible(string actorId, bool weaponVisible, bool shieldVisible)
    {
        if (!_equipment.TryGetValue(actorId, out var armed)) return;
        if (armed.Weapon != null && GodotObject.IsInstanceValid(armed.Weapon)) armed.Weapon.Visible = weaponVisible;
        if (armed.Shield != null && GodotObject.IsInstanceValid(armed.Shield)) armed.Shield.Visible = shieldVisible;
    }

    public void ClearActorEquipment(string actorId) => _equipment.Remove(actorId);

    public void SetActorTint(string actorId, NumVector3 color, bool tinted)
    {
        if (!_inner.Actors.TryGetValue(actorId, out var node) || !GodotObject.IsInstanceValid(node)) return;
        var tint = new Color(color.X, color.Y, color.Z);
        foreach (var child in node.FindChildren("*", "MeshInstance3D", true, false))
        {
            var mesh = (MeshInstance3D)child;
            if (mesh.Mesh == null) continue;
            for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
                if (mesh.Mesh.SurfaceGetMaterial(surface) is BaseMaterial3D material)
                    material.AlbedoColor = tinted ? tint : Colors.White;
        }
    }

    public void SetActorLight(string actorId, NumVector3 color)
    {
        if (_field != null) _field.SetActorLight(actorId, new Color(color.X, color.Y, color.Z));
        else SetActorTint(actorId, color, true);
    }

    public void PlaceSlopedActorShadow(string actorId, NumMatrix4x4 worldTransform, float alpha, bool visible)
    {
        if (_inner is FieldScene scene)
            scene.PlaceActorShadow(actorId, ToGodotTransform(worldTransform), alpha, visible);
    }

    public void SetRoomDim(bool dim, IEnumerable<string>? excludeActors = null)
    {
        if (_inner is FieldScene scene)
            scene.SetFieldLight(dim ? new Color(0.25f, 0.27f, 0.53f) : Colors.White, excludeActors);
    }

    public void SetFieldNearCut(float pixelCut)
    {
        if (_inner is FieldScene scene) scene.SetFieldNearCut(pixelCut);
    }

    public void SetModelOrder(string actorId, bool depthOrder)
    {
        if (_inner is FieldScene scene) scene.SetModelOrder(actorId, depthOrder ? ModelOrder.Depth : ModelOrder.Farthest);
    }

    public void SetRoomNearFaces(IReadOnlyList<(string ActorId, int[][] Faces)> roomFaces)
    {
        _roomFaces.Clear();
        for (int i = 0; i < roomFaces.Count; i++)
        {
            var (actorId, faces) = roomFaces[i];
            if (!_inner.Actors.TryGetValue(actorId, out var node) || node.GetChildCount() == 0) continue;
            if (node.GetChild(0) is MeshInstance3D view && view.Mesh is ArrayMesh mesh && mesh.GetBlendShapeCount() == 0)
                _roomFaces.Register(view, mesh, faces);
        }
    }

    public void UpdateRoomNearFaces(float projection, float far, float near, float unitsPerMetre, bool firstPerson, Func<NumVector3, float, float, float, (NumVector2 Screen, NumVector3 Drawn)> project, Func<NumVector2, NumVector2, NumVector2, bool> gpuDrops)
    {
        if (_inner.Camera is not { } cam) return;
        _roomFaces.Update(cam, projection, far, near, unitsPerMetre, firstPerson, (v, p, l, n) => project(v, p, l, n), (a, b, c) => gpuDrops(a, b, c));
    }

    public void ClearScreenPictures() { if (_inner is FieldScene scene) scene.ClearScreenPictures(); }
    public void StopCameraPoints() { if (_inner is FieldScene scene) scene.StopCameraPoints(); }
    public void SetCameraAnchor(string actorId) { if (_inner is FieldScene scene) scene.SetCameraAnchor(actorId); }
    public string CameraAnchor => _inner is FieldScene scene ? scene.CameraAnchor : "";
    public void ResetPhysicsInterpolation() { if (_inner is FieldScene scene) scene.ResetPhysicsInterpolation(); }

    public bool SetOrderingTable(float unitScale, float nearBias, float farBias, float actorBias, int subdivisions, float nearClip, float lastEntry)
    {
        if (_inner is not FieldScene scene) return false;
        var table = new OrderingTable(unitScale, nearBias, farBias, actorBias, subdivisions, nearClip, new Rect2(-1048576, -1048576, 2097152, 2097152), float.MaxValue, LastEntry: (int)lastEntry);
        if (scene.OrderingTable != table) scene.SetOrderingTable(table);
        return true;
    }

    private static Vector3 ToGodot(NumVector3 v) => new(v.X, v.Y, v.Z);
    private static NumVector3 FromGodot(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Color ToGodot(Rgba32 c) => new(c.Red / 255f, c.Green / 255f, c.Blue / 255f, c.Alpha / 255f);

    private static Transform3D ToGodotTransform(NumMatrix4x4 m) => new(
        new Basis(
            new Vector3(m.M11, m.M12, m.M13),
            new Vector3(m.M21, m.M22, m.M23),
            new Vector3(m.M31, m.M32, m.M33)),
        new Vector3(m.M41, m.M42, m.M43));

    private static NumMatrix4x4 FromGodotTransform(Transform3D t) => new(
        t.Basis.X.X, t.Basis.X.Y, t.Basis.X.Z, 0f,
        t.Basis.Y.X, t.Basis.Y.Y, t.Basis.Y.Z, 0f,
        t.Basis.Z.X, t.Basis.Z.Y, t.Basis.Z.Z, 0f,
        t.Origin.X, t.Origin.Y, t.Origin.Z, 1f);
}
