using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

/// <summary>Native field presentation. Consumers supply converted content and event commands.</summary>
public partial class FieldScene : Node3D, IFieldPresentation
{
    /// <summary>
    /// The number of surfaces a mesh holds, as the renderer counts them. A surface past it is dropped by the renderer
    /// without a word, so a model with more surfaces than this is refused rather than drawn short.
    /// </summary>
    private const int MaxMeshSurfaces = (int)RenderingServer.MaxMeshSurfaces;

    public delegate void PresentationFailedEventHandler(string detail);
    public delegate void InteractionRequestedEventHandler(string actor, bool contact);
    public delegate void AnimationMarkerEventHandler(string actor, string marker);
    public event PresentationFailedEventHandler? PresentationFailed;
    public event InteractionRequestedEventHandler? InteractionRequested;
    public event AnimationMarkerEventHandler? AnimationMarker;
    public readonly Dictionary<string, Node3D> Actors = new();
    public double PresentationHz = 60;
    public float DefaultActorSpeed = 2.34375f;
    public MovementClassSet MovementClasses;
    public Camera3D Camera = null!;
    public bool CameraCutPending = true;
    public float SpriteNearClip;
    public readonly List<BackgroundLayer> BackgroundLayers = new();
    public NavigationRegion3D Navigation = null!;
    public Node3D Geometry = null!;
    public Aabb Bounds;
    public bool HasBounds;
    public readonly List<StandardMaterial3D> Materials = new();
    public readonly List<ArrayMesh> ModelMeshes = new();
    public readonly List<MaterialAnimation> MaterialAnimations = new();
    private BaseMaterial3D.TextureFilterEnum _textureFilter = BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic;
    public BaseMaterial3D.TextureFilterEnum TextureFilter
    {
        get => _textureFilter;
        set { _textureFilter = value; foreach (var material in Materials) material.TextureFilter = FilterOf(material); }
    }

    private const string PixelArtMeta = "wol_pixel_art";
    /// <summary>Marks <paramref name="texture"/> as painted pixel art: the screen polygons and ordered models drawn with it
    /// sample it as pixel art (<see cref="PixelArtSampling"/>).</summary>
    public static void MarkPixelArt(Texture2D texture) => texture.SetMeta(PixelArtMeta, true);
    /// <summary>Whether <paramref name="texture"/> is marked as pixel art.</summary>
    public static bool IsPixelArt(Texture2D? texture) => texture != null && texture.HasMeta(PixelArtMeta);

    /// <summary>
    /// A panorama under a modern atmosphere (<see cref="SetAtmosphere"/>): its picture is sampled smoothly (a cubic
    /// B-spline over its texels) and drawn over the sky behind it as land seen against the sky: a point shows where the
    /// picture is bright at it or above it (within about half its height, a little either side, as displayed), so the
    /// dark land and the shapes standing under its glow stay while the dark the console filled above them opens onto the
    /// sky, and it fades out over the eighth of its height nearest its top.
    /// </summary>
    internal const string PanoramaSoftEdges = """
        vec4 wol_panorama_at(sampler2D picture, vec2 uv, vec2 size) { return texture(picture, vec2(uv.x, clamp(uv.y, 0.5 / size.y, 1.0 - 0.5 / size.y))); }
        vec4 wol_panorama_cubic(sampler2D picture, vec2 uv, vec2 size) {
            vec2 st = uv * size - 0.5, i = floor(st), f = st - i;
            vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w3 = f * f * f / 6.0;
            vec2 w1 = (3.0 * f * f * f - 6.0 * f * f + 4.0) / 6.0, w2 = 1.0 - w0 - w1 - w3;
            vec2 g0 = w0 + w1, g1 = w2 + w3;
            vec2 p0 = (i + 0.5 - 1.0 + w1 / g0) / size, p1 = (i + 0.5 + 1.0 + w3 / g1) / size;
            return g0.y * (g0.x * wol_panorama_at(picture, p0, size) + g1.x * wol_panorama_at(picture, vec2(p1.x, p0.y), size))
                + g1.y * (g0.x * wol_panorama_at(picture, vec2(p0.x, p1.y), size) + g1.x * wol_panorama_at(picture, p1, size));
        }
        vec4 wol_panorama_soft(sampler2D picture, vec2 uv, vec2 size) {
            vec4 colour = wol_panorama_cubic(picture, uv, size);
            // The brightest the picture shows (as displayed) at or above this point, a little either side: the land and
            // the shapes standing under the flames stay, the dark above them opens onto the sky.
            float glow = 0.0;
            for (int j = 0; j <= 11; j++) for (int i = -2; i <= 2; i++) {
                vec2 at = uv + vec2(float(i) * 0.02 * size.y, -float(j) * 0.04 * size.y) / size;
                if (at.y < 0.0) continue;
                vec3 s = sqrt(max(wol_panorama_at(picture, at, size).rgb, vec3(0.0)));
                glow = max(glow, max(s.r, max(s.g, s.b)) * (1.0 - float(j) * 0.04));
            }
            float edge = smoothstep(0.0, 0.125, uv.y);
            return vec4(colour.rgb, smoothstep(0.12, 0.4, glow) * edge);
        }

        """;

    /// <summary>
    /// Pixel-art sampling (a texture marked with <see cref="MarkPixelArt"/>, drawn by a screen polygon or an ordered
    /// model): each staircase a boundary between two colours steps along is redrawn as the straight line through it, at any
    /// slope, anti-aliased at the screen's resolution (morphological anti-aliasing in the texture's own texels). Across the
    /// texel edge nearest the point (one across rows, one across columns) where the colours differ, the edge is followed
    /// both ways, up to <c>WOL_PA_REACH</c> texels, while the texels on each side keep to their side (nearer its colour than
    /// the other's, within <c>WOL_PA_LOOSE</c>: shading along the edge does not end it). Where both ends step by one texel in
    /// opposite ways (a staircase), the contour is the line between the middles of the two steps and the point takes the
    /// other colour beyond it; a run ending any other way (a block's corner, a third colour) keeps its edge. Every texel
    /// edge is blended across one screen pixel. Colours no channel of which differs by more than one step of the console's
    /// 5-bit channels (<c>WOL_PA_SAME</c>) are one colour. The PlayStation's affine addressing does not apply.
    /// </summary>
    internal const string PixelArtSampling = """
        const int WOL_PA_REACH = 8;
        const float WOL_PA_SAME = 0.045, WOL_PA_LOOSE = 0.3;
        float wol_pa_d(vec4 a, vec4 b) { vec4 d = abs(a - b); return max(max(d.r, d.g), max(d.b, d.a)); }
        vec4 wol_pa_at(sampler2D picture, ivec2 c, ivec2 size) { return texelFetch(picture, clamp(c, ivec2(0), size - 1), 0); }
        // Whether x keeps to the side of colour own against colour other.
        bool wol_pa_side(vec4 x, vec4 own, vec4 other) { float d = wol_pa_d(x, own); return d < wol_pa_d(x, other) && d <= WOL_PA_LOOSE; }
        // At a run's end q: -1/2 where p's side steps one texel across the edge, +1/2 where a's side steps one texel into
        // p's row, else 0.
        float wol_pa_turn(sampler2D picture, ivec2 size, ivec2 q, ivec2 dir, vec4 p, vec4 a) {
            if (wol_pa_side(wol_pa_at(picture, q + dir, size), p, a) && wol_pa_side(wol_pa_at(picture, q + 2 * dir, size), a, p)) return -0.5;
            if (wol_pa_side(wol_pa_at(picture, q, size), a, p) && wol_pa_side(wol_pa_at(picture, q - dir, size), p, a)) return 0.5;
            return 0.0;
        }
        // How far (texels) the point lies on its texel's side of the contour along the edge between texel c (colour p) and
        // its neighbour across dir (colour a): pos is the point's place along the edge from the texel's start, into its
        // distance from the edge into the texel.
        float wol_pa_edge(sampler2D picture, ivec2 size, ivec2 c, ivec2 dir, ivec2 along, vec4 p, vec4 a, float pos, float into) {
            int before = 0, after = 0;
            for (int k = 1; k <= WOL_PA_REACH; k++) {
                ivec2 q = c - along * k;
                if (!wol_pa_side(wol_pa_at(picture, q, size), p, a) || !wol_pa_side(wol_pa_at(picture, q + dir, size), a, p)) break;
                before = k;
            }
            for (int k = 1; k <= WOL_PA_REACH; k++) {
                ivec2 q = c + along * k;
                if (!wol_pa_side(wol_pa_at(picture, q, size), p, a) || !wol_pa_side(wol_pa_at(picture, q + dir, size), a, p)) break;
                after = k;
            }
            float hb = wol_pa_turn(picture, size, c - along * (before + 1), dir, p, a);
            float ha = wol_pa_turn(picture, size, c + along * (after + 1), dir, p, a);
            if (hb * ha >= 0.0) return into;
            float x0 = -float(before), x1 = float(after) + 1.0;
            return into - mix(hb, ha, (pos - x0) / (x1 - x0));
        }
        vec4 wol_pixel_art(sampler2D picture, vec2 uv) {
            ivec2 size = textureSize(picture, 0);
            vec2 t = uv * vec2(size);
            vec2 at = floor(t), f = t - at;
            ivec2 c = ivec2(at);
            // One screen pixel in texels, along each axis.
            vec2 w = max(fwidth(t), vec2(1e-4));
            vec4 p = wol_pa_at(picture, c, size);
            vec4 colour = p;
            // The edge across rows nearest the point, then the one across columns.
            ivec2 dv = f.y < 0.5 ? ivec2(0, -1) : ivec2(0, 1);
            vec4 nv = wol_pa_at(picture, c + dv, size);
            float iv = min(f.y, 1.0 - f.y);
            float sv = wol_pa_d(nv, p) <= WOL_PA_SAME ? iv : wol_pa_edge(picture, size, c, dv, ivec2(1, 0), p, nv, f.x, iv);
            colour = mix(nv, colour, clamp(0.5 + sv / w.y, 0.0, 1.0));
            ivec2 dh = f.x < 0.5 ? ivec2(-1, 0) : ivec2(1, 0);
            vec4 nh = wol_pa_at(picture, c + dh, size);
            float ih = min(f.x, 1.0 - f.x);
            float sh = wol_pa_d(nh, p) <= WOL_PA_SAME ? ih : wol_pa_edge(picture, size, c, dh, ivec2(0, 1), p, nh, f.y, ih);
            colour = mix(nh, colour, clamp(0.5 + sh / w.x, 0.0, 1.0));
            return colour;
        }

        """;

    /// <summary>The surfaces drawn from their texture's own level only, which keep the scene's filter without mipmaps.</summary>
    private readonly HashSet<StandardMaterial3D> _levelOnlyMaterials = new();
    private BaseMaterial3D.TextureFilterEnum FilterOf(StandardMaterial3D material) => !_levelOnlyMaterials.Contains(material) ? _textureFilter : _textureFilter switch
    {
        BaseMaterial3D.TextureFilterEnum.Linear or BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps or BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic => BaseMaterial3D.TextureFilterEnum.Linear,
        _ => BaseMaterial3D.TextureFilterEnum.Nearest,
    };
    public override void _EnterTree() => AddToGroup("wol_fields");

    /// <summary>Background layer shaders by program text (immutable; shared by every scene's layers).</summary>
    private static readonly Dictionary<string, Shader> BackgroundShaders = new(StringComparer.Ordinal);

    public Error LoadField(GDictionary document, GDictionary textures)
    {
        _presentation = GetNodeOrNull<SceneManager>("/root/SceneManager"); _presentation?.RestorePresentationPoses();
        if (_dialogueWaitAddresses.Count != 0 || _completedDialogues.Count != 0) return Error.Busy;
        if (document.GetValueOrDefault("schema", 0).AsInt32() != 1 || document.GetValueOrDefault("models").VariantType != Variant.Type.Array || document.GetValueOrDefault("objects").VariantType != Variant.Type.Array || document.GetValueOrDefault("walkmeshes").VariantType != Variant.Type.Array) return Error.InvalidData;
        // Display space draws every 3D picture through the field environment's decode (DisplaySpace.PrepareEnvironment).
        if (Wol.Engine.Display.DisplaySpace.Active) PrepareEnvironment();
        PresentationHz = document.GetValueOrDefault("presentation_hz", 60).AsDouble();
        if (!double.IsFinite(PresentationHz) || PresentationHz <= 0) return Error.InvalidData;
        if (document.TryGetValue("shadow",out var shadowValue))
        {
            using var shadow=shadowValue.AsGodotDictionary(); using var size=shadow["size"].AsGodotArray();
            if (size.Count!=2 || !textures.TryGetValue(shadow["texture"],out var image) || image.AsGodotObject() is not Texture2D texture) return Error.InvalidData;
            var dimensions=new Vector2(size[0].AsSingle(),size[1].AsSingle());
            if (!dimensions.IsFinite() || dimensions.X<=0 || dimensions.Y<=0) return Error.InvalidData;
            ShadowTexture=texture; ShadowSize=dimensions;
        }
        if (document.TryGetValue("particle_shapes",out var shapeValues))
        {
            using var shapes=shapeValues.AsGodotDictionary();
            foreach (var entry in shapes)
            {
                using var shape=entry.Value.AsGodotDictionary(); using var size=shape["size"].AsGodotArray(); using var offset=shape["offset"].AsGodotArray();
                if (size.Count!=2 || offset.Count!=2 || !textures.TryGetValue(shape["texture"],out var image) || image.AsGodotObject() is not Texture2D texture) return Error.InvalidData;
                var dimensions=new Vector2(size[0].AsSingle(),size[1].AsSingle()); var origin=new Vector2(offset[0].AsSingle(),offset[1].AsSingle());
                if (!dimensions.IsFinite() || dimensions.X<=0 || dimensions.Y<=0 || !origin.IsFinite()) return Error.InvalidData;
                ParticleShapes.Add(entry.Key.AsString(),new(texture,dimensions,origin,shape.GetValueOrDefault("filter","").AsString()=="linear"));
            }
        }
        DefaultActorSpeed = document.GetValueOrDefault("actor_speed", 2.34375).AsSingle();
        using (var classes = document.GetValueOrDefault("movement_classes", new GDictionary()).AsGodotDictionary())
            MovementClasses = new(classes.GetValueOrDefault("player", 0).AsInt32(), classes.GetValueOrDefault("actor", 0).AsInt32());
        using (var layers = document["walkmeshes"].AsGodotArray())
        {
            WalkmeshLayers = new WalkSurface[layers.Count];
            for (int i = 0; i < layers.Count; i++) { using var sourceLayer = layers[i].AsGodotDictionary(); WalkmeshLayers[i] = WalkSurface.Load(sourceLayer); }
        }
        if (document.TryGetValue("movement_layers", out var movementLayers))
        {
            if (movementLayers.VariantType != Variant.Type.Array) return Error.InvalidData;
            var indices = new List<int>();
            foreach (var value in movementLayers.AsGodotArray())
            {
                if (value.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !double.IsFinite(value.AsDouble()) || value.AsDouble() < 0 || value.AsDouble() >= WalkmeshLayers.Length || Math.Truncate(value.AsDouble()) != value.AsDouble()) return Error.InvalidData;
                indices.Add(value.AsInt32());
            }
            MovementLayers = indices.ToArray();
        }
        Geometry = new Node3D { Name = "Geometry" }; AddChild(Geometry);
        var modelResult = LoadModels(document["models"].AsGodotArray(), textures); if (modelResult != Error.Ok) return modelResult;
        var flipbooks = LoadFlipbooks(document, textures); if (flipbooks != Error.Ok) return flipbooks;
        var dome = LoadDome(document); if (dome != Error.Ok) return dome;
        SyncFixedYBillboardMirror();
        var meshes = ModelMeshes;
        foreach (var value in document["objects"].AsGodotArray())
        {
            var item = value.AsGodotDictionary(); var point = item["position"].AsGodotArray();
            string id = item["id"].AsInt32().ToString(); var actor = new Node3D { Name = "Actor" + id, Position = new(point[0].AsSingle(), point[1].AsSingle(), point[2].AsSingle()) };
            if (item.ContainsKey("rotation_radians")) { var angles = item["rotation_radians"].AsGodotArray(); actor.Rotation = new(angles[0].AsSingle(), angles[1].AsSingle(), angles[2].AsSingle()); }
            Geometry.AddChild(actor); Actors[id] = actor;
            if (item.GetValueOrDefault("sprite", false).AsBool()) continue;
            int model = item["model"].AsInt32(); if (model == -1) continue;
            if (model < 0 || model >= meshes.Count) return Error.InvalidData;
            var instance = new ModelInstance { Mesh = meshes[model], Position = new(0, item.GetValueOrDefault("surface_offset", 0.0).AsSingle(), 0) };
            actor.AddChild(instance); _modelViews.Add((id, instance, instance.Basis, true)); var transformed = actor.Transform * instance.Transform * instance.Mesh.GetAabb();
            if(item.TryGetValue("texture_uv_period",out var uvPeriod))
            {
                using var period=uvPeriod.AsGodotArray();if(period.Count!=2)return Error.InvalidData;
                // Scrolled coordinates may be rewritten per vertex at a page seam, so this view draws its own copy of the model.
                instance.Mesh=(Mesh)instance.Mesh.Duplicate();
                var prepared=PrepareModelStyle(id,out _);if(prepared!=Error.Ok)return prepared;
                prepared=instance.PrepareTextureCoordinates(new(period[0].AsSingle(),period[1].AsSingle()));if(prepared!=Error.Ok)return prepared;
            }
            Bounds = HasBounds ? Bounds.Merge(transformed) : transformed; HasBounds = true;
        }
        foreach (string actorId in Actors.Keys) PrepareActorPresentation(actorId);
        // The shared display preference decides rounded model display for every scene (fields, maps, arenas).
        if (GetNodeOrNull<Display.DisplaySettings>("/root/DisplaySettings") is { } display)
        {
            _roundCurvedModels = display.RoundGeometry;
            // A scene that is built after the preference was set takes the filter it asks for: the setting reaches
            // the scenes that exist when it is changed, and a scene that comes later has to ask for itself.
            TextureFilter = display.SmoothField ? BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic : BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic;
        }
        if (_roundCurvedModels) BeginCurvedModelRounding(); // shown when the background pass completes (within the load's hold)
        if (WalkmeshLayers.Length > 0)
        {
            var layer = WalkmeshLayers[0]; var vertices = layer.Vertices;
            using var navMesh = new NavigationMesh(); navMesh.SetVertices(vertices); var faces = new List<Vector3>();
            foreach (ref readonly var triangle in layer.Triangles.AsSpan())
            {
                if (!triangle.Walkable) continue;
                foreach (int index in triangle.Vertices) faces.Add(vertices[index]);
                navMesh.AddPolygon(triangle.Vertices);
            }
            Navigation = new NavigationRegion3D { NavigationMesh = navMesh }; AddChild(Navigation);
            using var collisionShape = new ConcavePolygonShape3D { Data = faces.ToArray() };
            var body = new StaticBody3D(); var collision = new CollisionShape3D { Shape = collisionShape }; body.AddChild(collision); AddChild(body);
        }
        foreach (var value in document["objects"].AsGodotArray())
        {
            var item = value.AsGodotDictionary(); if (!item.GetValueOrDefault("grounded", false).AsBool() || WalkmeshLayers.Length == 0) continue;
            var actor = Actors[item["id"].AsInt32().ToString()]; var surface = SurfacePosition(actor.Position, -1, WalkmeshLayers[0]);
            if (surface.Ok) actor.Position = surface.Position;
        }
        foreach(var value in document.GetValueOrDefault("screen_drawings",new GArray()).AsGodotArray())
        {
            using var source=value.AsGodotDictionary();using var imported=source["drawings"].AsGodotArray();
            string key=source["id"].AsString();var drawings=new List<ScreenQuad>(imported.Count);
            foreach(var entry in imported)
            {
                using var quad=entry.AsGodotDictionary();using var offset=quad["offset"].AsGodotArray();using var size=quad["size"].AsGodotArray();
                if(offset.Count!=2 || size.Count!=2 || !textures.TryGetValue(quad["texture"],out var image) || image.AsGodotObject() is not Texture2D texture)return Error.InvalidData;
                var blend=quad.GetValueOrDefault("blend","mix").AsString() switch {"mix"=>CanvasItemMaterial.BlendModeEnum.Mix,"add"=>CanvasItemMaterial.BlendModeEnum.Add,"subtract"=>CanvasItemMaterial.BlendModeEnum.Sub,_=>(CanvasItemMaterial.BlendModeEnum)(-1)};
                drawings.Add(new(texture,new(offset[0].AsSingle(),offset[1].AsSingle()),new(size[0].AsSingle(),size[1].AsSingle()),Colors.White,quad.GetValueOrDefault("flip_x",false).AsBool(),quad.GetValueOrDefault("flip_y",false).AsBool(),blend));
            }
            var prepared=ShowScreenQuads(key,drawings,Vector2.Zero);if(prepared!=Error.Ok)return prepared;
            HideScreenQuads(key);
        }
        Camera = new Camera3D { Current = true }; AddChild(Camera);
        foreach (var value in document.GetValueOrDefault("background_layers", new GArray()).AsGodotArray())
        {
            var layer = value.AsGodotDictionary(); string mode = layer.GetValueOrDefault("mode", "panorama").AsString();
            if(mode is not ("panorama" or "gradient" or "plane"))return Error.InvalidData;
            foreach(string key in new[]{"height",mode=="plane"?"camera_height_scale":"distance"})
            {
                var number=layer.GetValueOrDefault(key,0);if(number.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(number.AsSingle()))return Error.InvalidData;
            }
            if(mode!="plane")
            {
                var reference=layer.GetValueOrDefault("reference_size");if(reference.VariantType!=Variant.Type.Array||reference.AsGodotArray().Count!=2)return Error.InvalidData;
                foreach(var number in reference.AsGodotArray())if(number.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(number.AsSingle())||number.AsSingle()<=0)return Error.InvalidData;
            }
            if(mode!="panorama"&&!layer.ContainsKey("height"))return Error.InvalidData;
            Texture2D? texture=null;
            if(mode!="gradient" && (texture=textures.GetValueOrDefault(layer.GetValueOrDefault("texture", "")).AsGodotObject() as Texture2D)==null)return Error.FileMissingDependencies;
            const string vertex="shader_type spatial; render_mode unshaded,depth_draw_never,cull_disabled,fog_disabled; void vertex(){POSITION=vec4(VERTEX.xy,CLIP_SPACE_FAR,1.0);}";
            string code;
            if(mode=="plane")code=vertex+"uniform sampler2D picture:source_color,filter_nearest,repeat_enable;uniform float height;uniform float camera_height_scale;uniform float world_period;uniform vec2 phase;uniform float tilt=0.0;void fragment(){vec4 ray=INV_PROJECTION_MATRIX*vec4(SCREEN_UV.x*2.0-1.0,SCREEN_UV.y*2.0-1.0,1.0,1.0);vec3 direction=(INV_VIEW_MATRIX*vec4(ray.xyz/ray.w,0.0)).xyz;vec3 eye=INV_VIEW_MATRIX[3].xyz;vec2 forward=normalize(-INV_VIEW_MATRIX[2].xz);vec3 normal=vec3(forward.x*sin(tilt),cos(tilt),forward.y*sin(tilt));float denominator=dot(direction,normal);float distance=(height+eye.y*camera_height_scale-eye.y)*normal.y/denominator;vec4 color=vec4(0.0);if(abs(denominator)>0.000001&&distance>0.0){vec2 uv=(eye.xz+direction.xz*distance)/world_period+phase;color=texture(picture,uv);}ALBEDO=wol_in(color.rgb);ALPHA=color.a;}";
            else if(mode=="gradient")code=vertex+"uniform vec4 top_color:source_color;uniform vec4 middle_color:source_color;uniform vec4 bottom_color:source_color;uniform vec2 reference_size;uniform float horizon;uniform float band_width;uniform float upper_band_width=64.0;void fragment(){float y=SCREEN_UV.y*reference_size.y;ALBEDO=y<horizon?mix(wol_in(top_color.rgb),wol_in(middle_color.rgb),clamp((y-horizon+upper_band_width)/max(upper_band_width,0.0001),0.0,1.0)):mix(wol_in(middle_color.rgb),wol_in(bottom_color.rgb),clamp((y-horizon)/band_width,0.0,1.0));}";
            else code=vertex+"uniform sampler2D panorama:source_color,filter_linear,repeat_enable;uniform bool fill_background=false;uniform bool soft_edges=false;uniform bool ring_drawn=false;uniform vec2 reference_size;uniform vec2 pixel_size;uniform float horizontal_offset;uniform float horizon;"+PanoramaSoftEdges+"void fragment(){vec2 pixel=SCREEN_UV*reference_size;float y=(pixel.y-horizon+pixel_size.y)/pixel_size.y;vec4 color=vec4(0.0);vec2 uv=vec2((pixel.x+horizontal_offset)/pixel_size.x,clamp(y,0.5/pixel_size.y,1.0-0.5/pixel_size.y));if(soft_edges){if(y>=0.0&&y<=1.0)color=wol_panorama_soft(panorama,uv,pixel_size);}else if(fill_background||(y>=0.0&&y<=1.0))color=texture(panorama,uv);ALBEDO=wol_in(color.rgb);ALPHA=ring_drawn?0.0:fill_background&&!soft_edges?1.0:color.a;}";
            if(mode=="plane")code=code.Replace("render_mode unshaded,","render_mode blend_add,unshaded,");
            // The tint works on the colour as drawn (the display value: the compatibility renderer's and display space's albedo is
            // that value, a linear output's is its decode, so it is encoded first and decoded after; a gain of one half halves the
            // displayed bytes); toward grey it uses 8-bit integers, the step truncated toward zero.
            code=code.Replace("void fragment(){","uniform float geometry_tint_gain=1.0;uniform bool geometry_tint_grey=false;void fragment(){");int fragmentEnd=code.LastIndexOf('}');code=code.Insert(fragmentEnd,"bool wol_linear=!OUTPUT_IS_SRGB&&!wol_display_space;vec3 wol_drawn=wol_linear?wol_encode(ALBEDO):ALBEDO;if(geometry_tint_grey){ivec3 level=ivec3(round(clamp(wol_drawn,0.0,1.0)*255.0));int grey=(level.r+level.g+level.b)/3;int keep=int(round(geometry_tint_gain*32.0));ivec3 offset=level-ivec3(grey);ivec3 tinted=ivec3(grey)+ivec3(sign(vec3(offset)))*((abs(offset)*keep)/32);wol_drawn=vec3(tinted)/255.0;}else wol_drawn*=geometry_tint_gain;ALBEDO=wol_linear?wol_decode(wol_drawn):wol_drawn;");
            code=Wol.Engine.Display.DisplaySpace.WithFunctions(code);
            // One shader per distinct layer program for the whole run: a field's layers reuse the compiled shader of an earlier load.
            if(!BackgroundShaders.TryGetValue(code,out var shader))BackgroundShaders.Add(code,shader=new Shader{Code=code});
            var material=new ShaderMaterial { Shader=shader,RenderPriority=layer.GetValueOrDefault("priority",-128).AsInt32() };
            if(mode=="plane")
            {
                var periodValue=layer.GetValueOrDefault("world_period");if(periodValue.VariantType is not (Variant.Type.Int or Variant.Type.Float))return Error.InvalidData;double period=periodValue.AsDouble();var velocity=layer.GetValueOrDefault("uv_velocity");
                if(!double.IsFinite(period)||period<=0||velocity.VariantType!=Variant.Type.Array||velocity.AsGodotArray().Count!=2)return Error.InvalidData;
                foreach(var number in velocity.AsGodotArray())if(number.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(number.AsSingle()))return Error.InvalidData;
                material.SetShaderParameter("picture",texture!);material.SetShaderParameter("height",layer["height"]);material.SetShaderParameter("camera_height_scale",layer.GetValueOrDefault("camera_height_scale",0));material.SetShaderParameter("world_period",period);material.SetShaderParameter("phase",Vector2.Zero);
            }
            else
            {
                var reference=layer["reference_size"].AsGodotArray();material.SetShaderParameter("reference_size",new Vector2(reference[0].AsSingle(),reference[1].AsSingle()));
                if(mode=="gradient")
                {
                    var colorValues=layer.GetValueOrDefault("colors");if(colorValues.VariantType!=Variant.Type.Array||colorValues.AsGodotArray().Count!=3)return Error.InvalidData;var colors=colorValues.AsGodotArray();
                    for(int band=0;band<3;band++){if(colors[band].VariantType!=Variant.Type.Array||colors[band].AsGodotArray().Count!=3)return Error.InvalidData;var color=colors[band].AsGodotArray();foreach(var number in color)if(number.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(number.AsSingle()))return Error.InvalidData;material.SetShaderParameter(new[]{"top_color","middle_color","bottom_color"}[band],new Color(color[0].AsSingle(),color[1].AsSingle(),color[2].AsSingle()));}
                    float width=layer.GetValueOrDefault("band_width",64).AsSingle();if(!float.IsFinite(width)||width<=0)return Error.InvalidData;material.SetShaderParameter("band_width",width);
                }
                else
                {
                    var size=layer["pixel_size"].AsGodotArray();material.SetShaderParameter("pixel_size",new Vector2(size[0].AsSingle(),size[1].AsSingle()));material.SetShaderParameter("panorama",texture!);material.SetShaderParameter("fill_background",layer.GetValueOrDefault("fill_background",false));
                }
            }
            var runtimeLayer = new BackgroundLayer { Material = material, Mode = mode == "plane" ? BackgroundMode.Plane : mode == "gradient" ? BackgroundMode.Gradient : BackgroundMode.Panorama };
            if(mode=="gradient") {runtimeLayer.GradientBandWidth=layer.GetValueOrDefault("band_width",64).AsSingle();material.SetShaderParameter("upper_band_width",runtimeLayer.GradientBandWidth);}
            if (mode == "plane") { using var velocity = layer["uv_velocity"].AsGodotArray(); runtimeLayer.UvVelocity = new(velocity[0].AsSingle(), velocity[1].AsSingle()); }
            else
            {
                using var reference = layer["reference_size"].AsGodotArray(); using var pixels = layer.GetValueOrDefault("pixel_size", reference).AsGodotArray();
                runtimeLayer.ReferenceSize = new(reference[0].AsSingle(), reference[1].AsSingle()); runtimeLayer.Width = pixels[0].AsSingle();runtimeLayer.PixelHeight=pixels[1].AsSingle();
                runtimeLayer.Distance = layer["distance"].AsSingle(); runtimeLayer.Height = layer["height"].AsSingle(); runtimeLayer.Turns = layer.GetValueOrDefault("turns", 0).AsSingle();
                if(layer.TryGetValue("distance_scale",out var scaling))
                {
                    if(mode!="panorama" || scaling.VariantType!=Variant.Type.Dictionary)return Error.InvalidData;
                    using var settings=scaling.AsGodotDictionary();
                    foreach(string key in new[]{"offset","step","levels","quantum"}){var number=settings.GetValueOrDefault(key);if(number.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(number.AsSingle()))return Error.InvalidData;}
                    runtimeLayer.DistanceScaleOffset=settings["offset"].AsSingle();runtimeLayer.DistanceScaleStep=settings["step"].AsSingle();runtimeLayer.DistanceScaleLevels=settings["levels"].AsSingle();runtimeLayer.DistanceScaleQuantum=settings["quantum"].AsSingle();
                    if(runtimeLayer.DistanceScaleStep<=0 || runtimeLayer.DistanceScaleLevels<=0 || runtimeLayer.DistanceScaleQuantum<0)return Error.InvalidData;
                }
                if(layer.TryGetValue("lower_anchor_scale",out var lower))
                {
                    if(mode!="gradient" || lower.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(lower.AsSingle()))return Error.InvalidData;
                    runtimeLayer.LowerAnchorScale=lower.AsSingle();material.SetShaderParameter("upper_band_width",0f);
                }
            }
            if(mode=="plane" && layer.TryGetValue("pitch_tilt_curve",out var points))
            {
                if(points.VariantType!=Variant.Type.Array||points.AsGodotArray().Count<2)return Error.InvalidData;
                var curve=new Curve{MinDomain=-Mathf.Pi/2,MaxDomain=Mathf.Pi/2,MinValue=-Mathf.Pi,MaxValue=Mathf.Pi};float previous=float.NegativeInfinity;
                foreach(var point in points.AsGodotArray())
                {
                    if(point.VariantType!=Variant.Type.Array||point.AsGodotArray().Count!=2)return Error.InvalidData;
                    var pair=point.AsGodotArray();foreach(var number in pair)if(number.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!float.IsFinite(number.AsSingle()))return Error.InvalidData;
                    float pitch=pair[0].AsSingle(),tilt=pair[1].AsSingle();if(pitch<=previous||pitch<curve.MinDomain||pitch>curve.MaxDomain||tilt<curve.MinValue||tilt>curve.MaxValue)return Error.InvalidData;
                    curve.AddPoint(new(pitch,tilt),leftMode:Curve.TangentMode.Linear,rightMode:Curve.TangentMode.Linear);previous=pitch;
                }
                runtimeLayer.PitchTilt = curve;
            }
            runtimeLayer.Resource=layer.GetValueOrDefault("resource", "").AsString(); runtimeLayer.BaseTurns=runtimeLayer.Turns;
            var backdrop = new MeshInstance3D { Visible=layer.GetValueOrDefault("enabled",true).AsBool(), Mesh = new QuadMesh { Size = new(2, 2) }, CustomAabb = new Aabb(new(-100000, -100000, -100000), new(200000, 200000, 200000)) };
            backdrop.MaterialOverride=material;runtimeLayer.View=backdrop;Camera.AddChild(backdrop);BackgroundLayers.Add(runtimeLayer);
        }
        _presentation?.PreparePresentationPose(Camera);
        foreach (var view in _modelViews) _presentation?.PreparePresentationPose(view.View);
        if (document.TryGetValue("texture_patches",out var patchSource))
        {
            using var patches=patchSource.AsGodotDictionary();
            foreach (var patch in patches)
            {
                using var replacements=patch.Value.AsGodotDictionary(); var resources=new Dictionary<string,Texture2D>();
                foreach (var replacement in replacements)
                {
                    if (!textures.TryGetValue(replacement.Value,out var resource) || resource.AsGodotObject() is not Texture2D image) return Error.FileMissingDependencies;
                    resources.Add(replacement.Key.AsString(),image);
                }
                var prepared=PrepareTexturePatch(patch.Key.AsString(),resources); if (prepared!=Error.Ok) return prepared;
            }
        }
        if(document.TryGetValue("texture_strips",out var stripSource))
        {
            using var animations=stripSource.AsGodotDictionary();
            foreach(var entry in animations)
            {
                using var source=entry.Value.AsGodotDictionary();int width=source["width_words"].AsInt32(),count=source["strips"].AsInt32(),shift=source["shift"].AsInt32(),velocity=source["velocity"].AsInt32();
                if(width<1 || count is <1 or >256 || shift is <0 or >15 || velocity is <-128 or >127)return Error.InvalidData;
                using var rows=source["drawings"].AsGodotArray();var drawings=new TextureStripDrawing[rows.Count];int next=0;
                foreach(var row in rows)
                {
                    using var item=row.AsGodotDictionary();string target=item["texture"].AsString(),origin=item["source"].AsString();
                    if(!textures.TryGetValue(target,out var targetResource) || targetResource.AsGodotObject() is not Texture2D targetTexture || !textures.TryGetValue(origin,out var sourceResource) || sourceResource.AsGodotObject() is not Texture2D sourceTexture)return Error.InvalidData;
                    var image=sourceTexture.GetImage();
                    if(image.IsCompressed() && image.Decompress()!=Error.Ok)return Error.InvalidData;
                    image.Convert(Image.Format.Rgba8);image.ClearMipmaps();
                    // Animations that write into one texture draw into the same pixels.
                    if(!_textureStripSurfaces.TryGetValue(target,out var surface))
                    {
                        var drawn=targetTexture.GetImage();
                        if(drawn.IsCompressed() && drawn.Decompress()!=Error.Ok)return Error.InvalidData;
                        drawn.Convert(Image.Format.Rgba8);drawn.ClearMipmaps();
                        surface=new(){Id=target,Texture=ImageTexture.CreateFromImage(drawn),Canvas=drawn,Pixels=drawn.GetData()};_textureStripSurfaces.Add(target,surface);
                        foreach(var material in Materials)if(_materialTextures.TryGetValue(material,out var identity) && identity==target)material.AlbedoTexture=surface.Texture;
                    }
                    var canvas=surface.Canvas;
                    using var spanSource=item["spans"].AsGodotArray();var spans=new TextureStripSpan[spanSource.Count];int index=0;
                    foreach(var value in spanSource)
                    {
                        using var span=value.AsGodotArray();if(span.Count!=8)return Error.InvalidData;
                        int strip=span[0].AsInt32(),x=span[1].AsInt32(),y=span[2].AsInt32(),length=span[3].AsInt32(),sx=span[4].AsInt32(),sy=span[5].AsInt32(),packing=span[6].AsInt32();bool repeat=span[7].AsBool();
                        if((uint)strip>=count || x<0 || y<0 || length<1 || x+length>canvas.GetWidth() || y>=canvas.GetHeight() || packing is not (1 or 2 or 4) || image.GetWidth()!=width*packing || sx<0 || sx>=image.GetWidth() || sy<0 || sy>=image.GetHeight() || !repeat && length>image.GetWidth())return Error.InvalidData;
                        spans[index++]=new(strip,new(x,y,length,1),new(sx,sy),packing,repeat);
                    }
                    drawings[next++]=new(surface,image.GetData(),image.GetWidth(),spans);image.Dispose();
                }
                if(!_textureStrips.TryAdd(entry.Key.AsString(),new(width,shift,(sbyte)velocity,new short[count],new sbyte[count],drawings)))return Error.InvalidData;
            }
        }
        WarmUpDrawingsUnder(Geometry); // the first drawn frame compiles every model's pipelines (FieldScenePipelineWarmUp)
        ResetPhysicsInterpolation(); _presentationDirty = true; return Error.Ok;
    }

    /// <summary>Load reusable native model resources without creating another field or camera.</summary>
    public Error LoadModels(GArray models, GDictionary textures)
    {
        foreach (var modelValue in models)
        {
            var model = modelValue.AsGodotDictionary(); var mesh = new ArrayMesh(); int shapeCount = 0; var sources = new List<SurfaceSource>();
            foreach (var blockValue in model["blocks"].AsGodotArray())
                foreach (var groupValue in blockValue.AsGodotDictionary()["groups"].AsGodotArray())
                    shapeCount = Math.Max(shapeCount, groupValue.AsGodotDictionary().GetValueOrDefault("morphs", new GArray()).AsGodotArray().Count);
            mesh.BlendShapeMode = Mesh.BlendShapeMode.Relative;
            for (int shape = 0; shape < shapeCount; shape++) mesh.AddBlendShape(shape.ToString());
            foreach (var blockValue in model["blocks"].AsGodotArray())
                foreach (var groupValue in blockValue.AsGodotDictionary()["groups"].AsGodotArray())
                {
                    var group = groupValue.AsGodotDictionary(); var vertexValue = group["vertices"];
                    // A group's lists are per vertex ([x, y, z] each) or flat (x, y, z, ...; u, v, ...; r, g, b, a, ...), which
                    // convert in one piece. A packed list is read as it is (never widened into a variant array first).
                    bool packed = vertexValue.VariantType is Variant.Type.PackedFloat32Array or Variant.Type.PackedFloat64Array or Variant.Type.PackedInt32Array or Variant.Type.PackedInt64Array;
                    float[]? packedVertices = packed ? vertexValue.AsFloat32Array() : null;
                    var sourceVertices = packed ? null : vertexValue.AsGodotArray();
                    int listed = packed ? packedVertices!.Length : sourceVertices!.Count;
                    if (listed == 0) continue;
                    bool flat = packed || sourceVertices![0].VariantType is Variant.Type.Float or Variant.Type.Int;
                    var vertices = new Vector3[flat ? listed / 3 : listed]; var uv = new Vector2[vertices.Length]; var colors = new Color[vertices.Length];
                    if (flat)
                    {
                        float[] p = packedVertices ?? vertexValue.AsFloat32Array(), t = group["uv"].AsFloat32Array(), c = group["colors"].AsFloat32Array();
                        if (p.Length != vertices.Length * 3 || t.Length != vertices.Length * 2 || c.Length != vertices.Length * 4) return Error.InvalidData;
                        for (int i = 0; i < vertices.Length; i++) { vertices[i] = new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]); uv[i] = new(t[i * 2], t[i * 2 + 1]); colors[i] = new(c[i * 4], c[i * 4 + 1], c[i * 4 + 2], c[i * 4 + 3]); }
                    }
                    else
                    {
                        var sourceUv = group["uv"].AsGodotArray(); var sourceColors = group["colors"].AsGodotArray();
                        for (int i = 0; i < vertices.Length; i++)
                        {
                            var point = sourceVertices![i].AsGodotArray(); vertices[i] = new(point[0].AsSingle(), point[1].AsSingle(), point[2].AsSingle());
                            var coord = sourceUv[i].AsGodotArray(); uv[i] = new(coord[0].AsSingle(), coord[1].AsSingle());
                            var color = sourceColors[i].AsGodotArray(); colors[i] = new(color[0].AsSingle(), color[1].AsSingle(), color[2].AsSingle(), color[3].AsSingle());
                        }
                    }
                    var normals = new Vector3[vertices.Length];
                    // A group that carries its own normals uses them (per vertex or flat x, y, z); without them the
                    // normals are the faces' own, taken from the winding.
                    if (group.ContainsKey("normals"))
                    {
                        var normalValue = group["normals"];
                        bool packedNormals = normalValue.VariantType is Variant.Type.PackedFloat32Array or Variant.Type.PackedFloat64Array or Variant.Type.PackedInt32Array or Variant.Type.PackedInt64Array;
                        var sourceNormals = packedNormals ? null : normalValue.AsGodotArray();
                        bool flatNormals = packedNormals || (sourceNormals!.Count > 0 && sourceNormals[0].VariantType is Variant.Type.Float or Variant.Type.Int);
                        if (flatNormals)
                        {
                            float[] n = normalValue.AsFloat32Array();
                            if (n.Length != vertices.Length * 3) return Error.InvalidData;
                            for (int i = 0; i < vertices.Length; i++)
                            {
                                var normal = new Vector3(n[i * 3], n[i * 3 + 1], n[i * 3 + 2]);
                                if (!normal.IsFinite() || normal.LengthSquared() == 0) return Error.InvalidData;
                                normals[i] = normal.Normalized();
                            }
                        }
                        else
                        {
                            if (sourceNormals!.Count != vertices.Length) return Error.InvalidData;
                            for (int i = 0; i < vertices.Length; i++)
                            {
                                var item = sourceNormals[i].AsGodotArray();
                                if (item.Count != 3) return Error.InvalidData;
                                var normal = new Vector3(item[0].AsSingle(), item[1].AsSingle(), item[2].AsSingle());
                                if (!normal.IsFinite() || normal.LengthSquared() == 0) return Error.InvalidData;
                                normals[i] = normal.Normalized();
                            }
                        }
                    }
                    else
                        for (int i = 0; i < vertices.Length; i += 3)
                        {
                            var normal = (vertices[i + 1] - vertices[i]).Cross(vertices[i + 2] - vertices[i]).Normalized();
                            for (int corner = 0; corner < 3; corner++) normals[i + corner] = normal;
                        }
                    var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
                    arrays[(int)Mesh.ArrayType.Vertex] = vertices; arrays[(int)Mesh.ArrayType.TexUV] = uv;
                    arrays[(int)Mesh.ArrayType.Color] = colors; arrays[(int)Mesh.ArrayType.Normal] = normals;
                    // A skinned model carries the bones its vertices follow and the weights they carry them with: four
                    // of each to a vertex, the bones naming the skin's binds.
                    if (group.ContainsKey("bones"))
                    {
                        if (!group.ContainsKey("weights")) return Error.InvalidData;
                        int[] bones = group["bones"].AsInt32Array(); float[] weights = group["weights"].AsFloat32Array();
                        if (bones.Length != vertices.Length * 4 || weights.Length != vertices.Length * 4) return Error.InvalidData;
                        foreach (int bone in bones) if (bone < 0) return Error.InvalidData;
                        foreach (float weight in weights) if (!float.IsFinite(weight)) return Error.InvalidData;
                        arrays[(int)Mesh.ArrayType.Bones] = bones; arrays[(int)Mesh.ArrayType.Weights] = weights;
                    }
                    var shapes = new Godot.Collections.Array<GArray>();
                    var morphs = group.GetValueOrDefault("morphs", new GArray()).AsGodotArray();
                    for (int shape = 0; shape < shapeCount; shape++)
                    {
                        var values = new GArray(); values.Resize((int)Mesh.ArrayType.Max); var offsets = new Vector3[vertices.Length];
                        if (shape < morphs.Count)
                        {
                            var morph = morphs[shape].AsGodotArray();
                            for (int i = 0; i < vertices.Length; i++) { var point = morph[i].AsGodotArray(); offsets[i] = new(point[0].AsSingle(), point[1].AsSingle(), point[2].AsSingle()); }
                        }
                        values[(int)Mesh.ArrayType.Vertex] = offsets; values[(int)Mesh.ArrayType.Normal] = new Vector3[vertices.Length]; shapes.Add(values);
                    }
                    // Light normals (a vertex light's, lengths kept) ride in CUSTOM0 as three floats per vertex.
                    bool lightNormals = group.ContainsKey("light_normals");
                    if (lightNormals)
                    {
                        float[] n = group["light_normals"].AsFloat32Array();
                        if (n.Length != vertices.Length * 3) return Error.InvalidData;
                        foreach (float value in n) if (!float.IsFinite(value)) return Error.InvalidData;
                        arrays[(int)Mesh.ArrayType.Custom0] = n;
                    }
                    // Ordering-table corners (FieldSceneOrderingTable): the corners of each vertex's source primitive, twelve floats
                    // per vertex in model space (a triangle repeats its third corner), ride in CUSTOM1..3 as four floats each.
                    bool orderCorners = group.ContainsKey("order_corners");
                    if (orderCorners)
                    {
                        float[] o = group["order_corners"].AsFloat32Array();
                        if (o.Length != vertices.Length * 12) return Error.InvalidData;
                        foreach (float value in o) if (!float.IsFinite(value)) return Error.InvalidData;
                        var parts = new[] { new float[vertices.Length * 4], new float[vertices.Length * 4], new float[vertices.Length * 4] };
                        for (int i = 0; i < vertices.Length; i++) for (int k = 0; k < 12; k++) parts[k / 4][i * 4 + k % 4] = o[i * 12 + k];
                        arrays[(int)Mesh.ArrayType.Custom1] = parts[0]; arrays[(int)Mesh.ArrayType.Custom2] = parts[1]; arrays[(int)Mesh.ArrayType.Custom3] = parts[2];
                    }
                    long format = lightNormals ? (long)Mesh.ArrayCustomFormat.RgbFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift : 0;
                    if (orderCorners) format |= (long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift | (long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom2Shift | (long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom3Shift;
                    // A mesh holds a limited number of surfaces (the renderer's own limit), and a surface past it is
                    // dropped by the renderer without a word: the model is refused here instead of drawn short.
                    if (mesh.GetSurfaceCount() >= MaxMeshSurfaces) return Error.InvalidData;
                    mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, shapes, null, (Mesh.ArrayFormat)format);
                    sources.Add(new(vertices, uv, colors, null, false, lightNormals ? arrays[(int)Mesh.ArrayType.Custom0].AsFloat32Array() : null, orderCorners ? group["order_corners"].AsFloat32Array() : null));
                    string texture = group["texture"].AsString();
                    var material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 1, CullMode = group.GetValueOrDefault("cull", "none").AsString() switch { "back" => BaseMaterial3D.CullModeEnum.Back, "front" => BaseMaterial3D.CullModeEnum.Front, _ => BaseMaterial3D.CullModeEnum.Disabled } };
                    _materialTextures.Add(material, texture);
                    if (group.GetValueOrDefault("unshaded", false).AsBool()) material.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
                    if (!group.GetValueOrDefault("fog", true).AsBool()) material.DisableFog = true;
                    // Vertex colours given in display values, and a gain on them (2 for consoles whose 0x80 is a texel as it is).
                    if (group.GetValueOrDefault("vertex_color_srgb", false).AsBool()) material.VertexColorIsSrgb = true;
                    string billboard = group.GetValueOrDefault("billboard", "none").AsString();
                    if (billboard is "y" or "full") material.BillboardMode = billboard == "y" ? BaseMaterial3D.BillboardModeEnum.FixedY : BaseMaterial3D.BillboardModeEnum.Enabled;
                    if (texture != "")
                    {
                        if (textures.GetValueOrDefault(texture).AsGodotObject() is not Texture2D picture) return Error.FileMissingDependencies;
                        material.AlbedoTexture = picture; material.TextureRepeat = false; material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                        material.AlphaScissorThreshold = .5f;
                        if (!group.GetValueOrDefault("mipmaps", true).AsBool()) _levelOnlyMaterials.Add(material);
                        material.TextureFilter = FilterOf(material);
                    }
                    string blend = group.GetValueOrDefault("blend", "opaque").AsString();
                    if (blend is not ("opaque" or "mix" or "add" or "subtract")) return Error.InvalidData;
                    // A soft edge: the texels reaching the reference are drawn solid with their depth (the depth pass
                    // keeps those alone), the rest blended over them; the reference rides in the scissor threshold.
                    if (texture != "" && blend == "opaque" && group.TryGetValue("soft_edge", out var softEdge))
                    {
                        float edge = softEdge.AsSingle();
                        if (!(edge > 0f && edge <= 1f)) return Error.InvalidData;
                        material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                        material.AlphaScissorThreshold = edge;
                    }
                    if (blend != "opaque")
                    {
                        material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                        material.BlendMode = blend switch { "add" => BaseMaterial3D.BlendModeEnum.Add, "subtract" => BaseMaterial3D.BlendModeEnum.Sub, _ => BaseMaterial3D.BlendModeEnum.Mix };
                        material.AlbedoColor = new(1, 1, 1, Math.Clamp(group.GetValueOrDefault("opacity", 1.0).AsSingle(), 0, 1));
                        material.DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled;
                    }
                    float gain = group.GetValueOrDefault("colour_gain", 1.0).AsSingle();
                    if (gain != 1) material.AlbedoColor = new Color(gain, gain, gain, material.AlbedoColor.A);
                    // Vertex colours held divided by their brightest (past the 1 a mesh's colour stops at): the material
                    // multiplies it back, given as the value its albedo decodes to that light.
                    float peak = group.GetValueOrDefault("colour_peak", 1.0).AsSingle();
                    if (!float.IsFinite(peak) || peak < 1) return Error.InvalidData;
                    if (peak > 1)
                    {
                        // The colours were divided by their peak in the values they are given in: display values take it back as
                        // a display value, linear ones as the light it stands for (the albedo is a display value).
                        var back = material.VertexColorIsSrgb ? new Color(peak, peak, peak) : new Color(peak, peak, peak).LinearToSrgb();
                        material.AlbedoColor = new Color(material.AlbedoColor.R * back.R, material.AlbedoColor.G * back.G, material.AlbedoColor.B * back.B, material.AlbedoColor.A);
                    }
                    if (group.ContainsKey("uv_animation"))
                    {
                        var animation = group["uv_animation"].AsGodotDictionary();
                        if (animation.GetValueOrDefault("offsets").VariantType != Variant.Type.Array || animation["offsets"].AsGodotArray().Count == 0 || animation.GetValueOrDefault("ticks_per_frame", 0).AsInt32() < 1) return Error.InvalidData;
                        foreach (var offset in animation["offsets"].AsGodotArray()) if (offset.VariantType != Variant.Type.Array || offset.AsGodotArray().Count != 2) return Error.InvalidData;
                        string interpolation = animation.GetValueOrDefault("interpolation", "step").AsString();
                        if (interpolation is not ("step" or "linear") || interpolation == "linear" && blend != "add") return Error.InvalidData;
                        StandardMaterial3D? next = null;
                        if (interpolation == "linear") { next = (StandardMaterial3D)material.Duplicate(); material.NextPass = next; }
                        using var sourceOffsets = animation["offsets"].AsGodotArray(); var offsets = new Vector2[sourceOffsets.Count];
                        for (int index = 0; index < offsets.Length; index++) { using var offset = sourceOffsets[index].AsGodotArray(); offsets[index] = new(offset[0].AsSingle(), offset[1].AsSingle()); }
                        MaterialAnimations.Add(new() { Material = material, Next = next, Opacity = material.AlbedoColor.A, Offsets = offsets, Period = animation["ticks_per_frame"].AsInt32(), Phase = animation.GetValueOrDefault("phase", 0).AsInt32() });
                    }
                    Materials.Add(material);
                    if (material.NextPass is StandardMaterial3D nextPass) { Materials.Add(nextPass); if (_levelOnlyMaterials.Contains(material)) _levelOnlyMaterials.Add(nextPass); }
                    if (group.GetValueOrDefault("depth_cue", false).AsBool()) MarkDepthCued(material);
                    mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, material);
                    if (lightNormals && group.TryGetValue("light_diffuse", out var diffuse) && diffuse.AsFloat32Array() is { Length: 3 } share)
                        _lightDiffuse[material] = new Vector3(share[0], share[1], share[2]);
                    if (lightNormals && group.TryGetValue("light_specular", out var specular) && specular.AsFloat32Array() is { Length: >= 3 and <= 5 } shine)
                    {
                        float power = shine.Length >= 4 ? shine[3] : 2f;
                        if (!float.IsFinite(power) || power < 1f) return Error.InvalidData;
                        _lightSpecular[material] = new Vector3(shine[0], shine[1], shine[2]);
                        _lightSpecularPower[material] = power;
                        if (shine.Length == 5 && shine[4] != 0f) _lightSpecularOwn.Add(material);
                    }
                    if (lightNormals && group.TryGetValue("light_reflection", out var reflection) && reflection.AsFloat32Array() is { Length: 5 } reflects)
                    {
                        foreach (float value in reflects) if (!float.IsFinite(value) || value < 0) return Error.InvalidData;
                        _lightReflection[material] = (new Vector4(reflects[0], reflects[1], reflects[2], reflects[3]), reflects[4]);
                    }
                    if (lightNormals) RegisterLightNormals(mesh, mesh.GetSurfaceCount() - 1, material, group.GetValueOrDefault("light_set", "").AsString());
                }
            if (shapeCount == 0) _modelSources.AddOrUpdate(mesh, sources.ToArray()); // rounding reads these, not the server's copy
            ModelMeshes.Add(mesh);
        }
        return Error.Ok;
    }

    /// <summary>Register authored transforms once; playback stores only a source-clock cursor per actor.</summary>
    public Error SetTransformTrack(string name, GDictionary definition)
    {
        if (name == "" || definition.GetValueOrDefault("positions").VariantType != Variant.Type.Array || definition.GetValueOrDefault("rotations").VariantType != Variant.Type.Array) return Error.InvalidData;
        var positions = definition["positions"].AsGodotArray(); var rotations = definition["rotations"].AsGodotArray();
        if (positions.Count == 0 || rotations.Count != positions.Count) return Error.InvalidData;
        double hz = definition.GetValueOrDefault("hz", PresentationHz).AsDouble(); int loopFrom = definition.GetValueOrDefault("loop_from", -1).AsInt32();
        if (!double.IsFinite(hz) || hz <= 0 || loopFrom < -1 || loopFrom >= positions.Count || definition.GetValueOrDefault("hide_on_end", false).VariantType != Variant.Type.Bool) return Error.InvalidData;
        var scales = definition.GetValueOrDefault("scales", new GArray()).AsGodotArray();
        if (scales.Count != 0 && scales.Count != positions.Count) return Error.InvalidData;
        var points = new Vector3[positions.Count]; var angles = new Quaternion[rotations.Count]; var sizes = new float[positions.Count];
        for (int index = 0; index < points.Length; index++)
        {
            if (positions[index].VariantType != Variant.Type.Array || rotations[index].VariantType != Variant.Type.Array || positions[index].AsGodotArray().Count != 3 || rotations[index].AsGodotArray().Count != 4) return Error.InvalidData;
            var point = positions[index].AsGodotArray(); var angle = rotations[index].AsGodotArray();
            foreach (var value in point) if (value.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !float.IsFinite(value.AsSingle())) return Error.InvalidData;
            foreach (var value in angle) if (value.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !float.IsFinite(value.AsSingle())) return Error.InvalidData;
            sizes[index] = scales.Count == 0 ? 1 : scales[index].AsSingle();
            if (!float.IsFinite(sizes[index]) || sizes[index] <= 0) return Error.InvalidData;
            points[index] = new(point[0].AsSingle(), point[1].AsSingle(), point[2].AsSingle());
            var rotation = new Quaternion(angle[0].AsSingle(), angle[1].AsSingle(), angle[2].AsSingle(), angle[3].AsSingle());
            if (rotation.LengthSquared() < .000001f) return Error.InvalidData; angles[index] = rotation.Normalized();
        }
        TransformTracks[name] = (points, angles, sizes, hz, loopFrom, definition.GetValueOrDefault("hide_on_end", false).AsBool()); return Error.Ok;
    }

    /// <summary>Replace the mesh an actor's model draws (for example one rebuilt to sample other pictures) while its
    /// appearance is not yet prepared. Busy once its appearance is prepared; DoesNotExist without a model. The mesh must
    /// carry a StandardMaterial3D per surface (as LoadModels builds them). The replacement is its own source: model
    /// rounding, which swaps only views that draw a loaded model mesh or its rounded form, leaves it as given.</summary>
    public Error ReplaceModelMesh(string actor, Mesh mesh)
    {
        if (mesh == null || !GodotObject.IsInstanceValid(mesh)) return Error.InvalidParameter;
        foreach (var view in _modelViews)
            if (view.Actor == actor && view.Model && view.View is ModelInstance found)
            {
                if (found.AppearancePrepared) return Error.Busy;
                ReleaseDepthCue(found); ReleaseOrdering(found);
                ClearModelVertexColours(found); found.Mesh = mesh; return Error.Ok;
            }
        return Error.DoesNotExist;
    }
    /// <summary>Set an actor's per-vertex display colours in place, privately to this model instance. One row per surface;
    /// a null row keeps that source surface, and a null collection restores the source mesh. Colours are finite RGBA in
    /// [0,1]. Optional unshaded rows display their packet colours directly, including surfaces on the scene's vertex light;
    /// their source lighting remains intact and is restored for null rows or shaded colours. Geometry/UV/order attributes are preserved;
    /// ordering and depth-cue bindings are rebuilt after a change. Like ReplaceModelMesh, this private drawing is not
    /// subsequently replaced by source-model rounding. Changes are Busy after appearance preparation; restoring an untouched model is a no-op.</summary>
    public Error SetModelVertexColours(string actor, IReadOnlyList<Color[]?>? colours, bool unshaded = false)
    {
        foreach (var view in _modelViews)
            if (view.Actor == actor && view.Model && view.View is ModelInstance model)
            {
                if (colours == null && model.VertexColourMesh == null) return Error.Ok;
                if (model.AppearancePrepared) return Error.Busy;
                if (colours == null) { ClearModelVertexColours(model); return Error.Ok; }
                var result = model.SetVertexColours(colours, unshaded, VertexLitSource, () => { ReleaseDepthCue(model); ReleaseOrdering(model); });
                if (result == Error.Ok)
                    for (int surface = 0; surface < model.VertexColourMaterials.Count; surface++)
                    {
                        if (model.VertexColourMaterials[surface] is not { } copy) continue;
                        var material = model.VertexColourSource!.SurfaceGetMaterial(surface);
                        var source = material as StandardMaterial3D;
                        source ??= VertexLitSource(material);
                        if (source != null && _depthCueMaterials.Contains(source)) _depthCueMaterials.Add(copy);
                    }
                return result;
            }
        return Error.DoesNotExist;
    }

    private void ClearModelVertexColours(ModelInstance model)
    {
        if (model.VertexColourMesh == null) return;
        ReleaseDepthCue(model); ReleaseOrdering(model);
        foreach (var material in model.VertexColourMaterials)
            if (material != null) _depthCueMaterials.Remove(material);
        model.ResetVertexColours();
    }

    public Error PrepareModelStyle(string actor, out ModelInstance? model)
    {
        model = null;
        if (!Actors.TryGetValue(actor, out var owner)) return Error.DoesNotExist;
        foreach (var view in _modelViews)
            if (view.Actor == actor && view.Model && view.View is ModelInstance found) { model = found; break; }
        if (model == null)
        {
            model = new ModelInstance { Name = "Model" }; owner.AddChild(model);
            _modelViews.Add((actor, model, model.Basis, true)); _presentation?.PreparePresentationPose(model);
        }
        bool prepared = model.AppearancePrepared;
        if (!prepared) { ReleaseDepthCue(model); ReleaseOrdering(model); }
        var sources = new Material?[model.Mesh?.GetSurfaceCount() ?? 0]; for (int surface = 0; surface < sources.Length; surface++) sources[surface] = model.GetActiveMaterial(surface);
        var result = model.PrepareAppearance();
        if (result == Error.Ok && !prepared) { foreach (var material in model.AppearanceMaterials) Materials.Add(material); InheritDepthCue(sources, model.AppearanceMaterials); }
        return result;
    }
    public Error ApplyModelStyle(ModelInstance model, SpriteStyle style)
    {
        if (!IsInstanceValid(model)) return Error.DoesNotExist;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        bool? mirror=null;Vector3? scale=null,angles=null;
        if(style.FacingFromActor is { } facing)
        {if(!TryGetActorAppearance(facing,out var source))return Error.DoesNotExist;mirror=source.Mirrored;}
        if(style.ScaleFromActor is { } scaled)
        {if(!TryGetActorAppearance(scaled,out var source))return Error.DoesNotExist;scale=source.Scale;}
        if(style.AngleFromActor is { } angled)
        {if(!TryGetActorAppearance(angled,out var source))return Error.DoesNotExist;angles=source.Angles;}
        return model.ApplyStyle(style,mirror,scale,angles);
    }

    public Error SetModel(string id, int model)
    {
        if (!Actors.TryGetValue(id, out var actor) || model < 0 || model >= ModelMeshes.Count) return Error.InvalidData;
        PrepareActorPresentation(id);
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        for (int index = _modelViews.Count - 1; index >= 0; index--)
        {
            var view = _modelViews[index]; if (view.Actor != id || !view.Model) continue;
            if (view.View is MeshInstance3D oldView) { ReleaseOrdering(oldView); _orderedInstances.Remove(oldView); }
            if (view.View is ModelInstance oldModel) ClearModelVertexColours(oldModel);
            view.View.GetParent().RemoveChild(view.View); view.View.QueueFree(); _modelViews.RemoveAt(index);
        }
        var mesh = new ModelInstance { Name = "Model", Mesh = _roundedModels.TryGetValue(model,out var rounded) ? rounded.Mesh : ModelMeshes[model] }; actor.AddChild(mesh);
        if (ModelScreenScales.TryGetValue(id, out var scale)) { scale.Pose = mesh.Transform; scale.View = mesh; ModelScreenScales[id] = scale; }
        _modelViews.Add((id, mesh, mesh.Basis, true));
        _presentation?.PreparePresentationPose(mesh);
        if (_actorDeformations.TryGetValue(id, out var deformation)) deformation.Bind(mesh);
        _presentationSnaps.Add(id); actor.ResetPhysicsInterpolation(); return Error.Ok;
    }

    /// <summary>
    /// Removes an actor, its registered descendants and everything the field keeps for them: its node, rig, character, motion, physics, dialogue,
    /// particles and presentation state. Waits on the actor complete, so no flow waits on an actor that is gone.
    /// Actors attached to it keep their last position. Following, framing and player control of it end.
    /// </summary>
    public Error RemoveActor(string id)
    {
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        if (!Actors.TryGetValue(id, out var node)) return Error.DoesNotExist;
        DetachActor(id); _pointLights.Remove(id); Actors.Remove(id); _actorColours.Remove(id); _actorSpecular.Remove(id);
        foreach (var child in Actors)
            if (Actors.ContainsKey(child.Key) && node.IsAncestorOf(child.Value)) RemoveActor(child.Key);
        if (ActorJobs.TryGetValue(id,out var ownTravel)) FinishActorTravel(ownTravel,ActorTravelEnd.Removed);
        foreach (var actor in Actors)
            if (ActorJobs.TryGetValue(actor.Key,out var travel) && travel.Follow==id) FinishActorTravel(travel,ActorTravelEnd.Removed);
        FinishRigWaits(id,null,RigAnimationEnd.Removed);
        RemoveActorConditions(id);
        FinishActorAnimation(id, ActorAnimationEnd.Removed); _animationWaits.Remove(id); NotifyAnimationCompletions();
        if (ActorRotations.TryGetValue(id, out var rotation)) FinishActorRotation(id, rotation, ActorRotationEnd.Removed);
        CloseDialogue(id, removed: true); DialogueAnswers.Remove(id); _dialogueWaits.Remove(id); _dialogueChoiceStates.Remove(id);
        if (_dialogueViews.Remove(id, out var dialogueView)) dialogueView.Panel.QueueFree();
        foreach (var bank in _rigBanks)
            if (bank.Key.Actor==id)
            {
                foreach (var material in bank.Value.Materials) Materials.Remove(material);
                _rigBanks.Remove(bank.Key);
            }
        Rigs.Remove(id); RigSequences.Remove(id); RigRootMotion.Remove(id); RigPoseTransitions.Remove(id);
        ActorTransformTracks.Remove(id); _actorTransformStates.Remove(id); ModelScreenScales.Remove(id); _stoppedVisualActors.Remove(id); ActorCollisionSurfaces.Remove(id); ActorCarrySurfaces.Remove(id); if (PlayerSupport == id) PlayerSupport = "";
        foreach (var entry in _spriteMaterials) if (entry.Key.Actor == id) _spriteMaterials.Remove(entry.Key);
        CharacterDrawingScales.Remove(id); SpriteTints.Remove(id); SpriteStates.Remove(id); ActorSpriteMirrors.Remove(id); ActorInteractionAngles.Remove(id);
        _actorTravelStates.Remove(id);
        _assignedCharacterAssets.Remove(id);
        CurrentCharacterFrames.Remove(id);
        CharacterDefinitions.Remove(id); CharacterRates.Remove(id); CharacterSprites.Remove(id); AnimationStates.Remove(id); ActorForcedAnimations.Remove(id);
        CharacterClips.Remove(id);
        _cameraSpaceActors.Remove(id); ActorBounds.Remove(id); ActorHeadings.Remove(id); ActorSpeeds.Remove(id); ActorTimeScales.Remove(id); ActorTurnRates.Remove(id); ActorWalkmeshes.Remove(id);
        ActorPhysics.Remove(id); ActorCollisionLayers.Remove(id); ActorSteering.Remove(id); ActorInteractionOffsets.Remove(id); ActorInteractions.Remove(id);
        ActorPresentationOwners.Remove(id); ActorProtectionUntil.Remove(id);
        foreach (var owner in ActorPresentationOwners) if (owner.Value == id) ActorPresentationOwners.Remove(owner.Key);
        _spriteClips.Remove(id); _spriteDepthSources.Remove(id); if (_actorShadows.Remove(id, out var removedShadow)) _shadowStrengths.Remove(removedShadow); _actorDeformations.Remove(id); ActorZones.Remove(id); ActorRotations.Remove(id); _closedDoorHeadings.Remove(id); ActorMotion.Remove(id); _actorMotionStates.Remove(id); ActorHeadingJobs.Remove(id); _actorHeadingStates.Remove(id); ActorBodies.Remove(id); _walks.Remove(id); _routes.Remove(id); _shapes.Remove(id);
        foreach (var key in _commandClips.Keys) if (key.Actor == id) _commandClips.Remove(key); _attachmentStates.Remove(id); InteractionTargets.Remove(id);
        for (int index = _orderedAttachments.Count - 1; index >= 0; index--) if (_orderedAttachments[index].Target == id || _orderedAttachments[index].PositionActor==id) DetachActor(_orderedAttachments[index].Actor);
        foreach (var other in ActorHeadingJobs) if (other.Value.Target == id) ActorHeadingJobs.Remove(other.Key);
        for (int channel = 0; channel < CameraFrame.Bindings.Length; channel++)
        {
            ref var binding = ref CameraFrame.Bindings[channel];
            if (binding.Active && (binding.Actor == id || binding.Other == id)) binding = default;
        }
        StopParticles(id, true);
        for (int view=_modelViews.Count-1;view>=0;view--) if (_modelViews[view].Actor==id) { if (_modelViews[view].View is MeshInstance3D oldView) { ReleaseOrdering(oldView); _orderedInstances.Remove(oldView); } if (_modelViews[view].View is ModelInstance model) ClearModelVertexColours(model); _modelViews.RemoveAt(view); }
        _presentationSnaps.Remove(id);
        if (CameraFollowId == id) CameraFollowId = "";
        if (PlayerId == id) { PlayerId = ""; ControlEnabled = false; PlayerTriangle = -1; _controlPending=_controlJump=false; PlayerSupport = ""; }
        node.QueueFree(); NotifyActorConditions(); NotifyRigCompletions();
        return Error.Ok;
    }

    public Error PrepareRigBank(string actor,string bank,Node3D scene,IReadOnlyDictionary<string,RigAnimation>? programs=null)
    {
        if (!Actors.TryGetValue(actor,out var owner) || string.IsNullOrEmpty(bank) || scene==null || scene.GetParent()!=null || _rigBanks.ContainsKey((actor,bank))) return Error.InvalidData;
        var players=scene.FindChildren("*","AnimationPlayer",true,false);
        if (players.Count!=1) return Error.InvalidData;
        var rig=new RigInstance { Actor=actor,Bank=bank,Name="Rig",Visible=false,Player=(AnimationPlayer)players[0] };
        if (programs!=null) rig.Programs=programs;
        owner.AddChild(rig); rig.AddChild(scene); rig.Player.CallbackModeProcess=AnimationMixer.AnimationCallbackModeProcess.Manual;
        rig.Model=scene; rig.ModelRest=scene.Transform;
        if (ActorBodies.TryGetValue(actor,out var body)) scene.Transform=new Transform3D(body,Vector3.Zero)*rig.ModelRest;
        foreach (var installed in _rigBanks)
            if (installed.Key.Actor==actor) foreach (var name in installed.Value.Anchors.Keys)
                if (!rig.Anchors.ContainsKey(name) && rig.FindChild(name,true,false) is Node3D anchor) rig.Anchors.Add(name,anchor);
        _rigBanks.Add((actor,bank),rig); Rigs.TryAdd(actor,rig);
        PrepareRigWaits(32); RigSequences.EnsureCapacity(Actors.Count); RigRootMotion.EnsureCapacity(Actors.Count); RigPoseTransitions.EnsureCapacity(Actors.Count); _presentationSnaps.EnsureCapacity(Actors.Count);
        foreach (var node in scene.FindChildren("*","MeshInstance3D",true,false))
        {
            var mesh=(MeshInstance3D)node;
            for (int surface=0;surface<mesh.Mesh.GetSurfaceCount();surface++)
                if (mesh.Mesh.SurfaceGetMaterial(surface) is StandardMaterial3D material) { material.TextureFilter=TextureFilter; Materials.Add(material); rig.Materials.Add(material); }
        }
        foreach (var program in rig.Programs.Values)
        {
            var prepared=PrepareRigAnimation(actor,program,bank); if (prepared!=Error.Ok) return prepared;
        }
        foreach (var assigned in _assignedCharacterAssets) { var cues=assigned.Value.BindRigCues(this,assigned.Key); if (cues!=Error.Ok) return cues; }
        _presentation?.PreparePresentationPose(rig);
        WarmUpDrawingsUnder(scene); // drawn once now, not when the rig first comes into view (FieldScenePipelineWarmUp)
        rig.ResetPhysicsInterpolation(); return Error.Ok;
    }
    public Error ActivateRig(RigInstance rig)
    {
        if (!IsInstanceValid(rig) || !_rigBanks.TryGetValue((rig.Actor,rig.Bank),out var installed) || installed!=rig || !Actors.ContainsKey(rig.Actor)) return Error.DoesNotExist;
        foreach (var attachment in _orderedAttachments)
            if (attachment.Target==rig.Actor && attachment.AnchorName!="" && !rig.Anchors.ContainsKey(attachment.AnchorName)) return Error.FileMissingDependencies;
        _presentation?.RestorePresentationPoses(); _presentationDirty=true;
        _selectingRig=true;
        try
        {
            if (Rigs.TryGetValue(rig.Actor,out var previous) && previous!=rig)
            {
                var stopped=PlayRigAnimation(rig.Actor,StopRig); if (stopped!=Error.Ok) return stopped;
                previous.Visible=false;
            }
            Rigs[rig.Actor]=rig; rig.Visible=true;
            foreach (var attachment in _orderedAttachments)
                if (attachment.Target==rig.Actor && attachment.AnchorName!="") attachment.Anchor=rig.Anchors[attachment.AnchorName];
            var rotation=rig.Rotation; rotation.Y=ActorHeadings.GetValueOrDefault(rig.Actor); rig.Rotation=rotation;
            _presentationSnaps.Add(rig.Actor);
        }
        finally { _selectingRig=false; }
        NotifyRigCompletions(); return Error.Ok;
    }

    private void AdvanceRigSequence(string id)
    {
        if (!RigSequences.TryGetValue(id, out var sequence)) return;
        if (sequence.Next == sequence.Clips.Length)
        {
            RigSequences.Remove(id); FinishRigWaits(id,RigWaitMode.Clip,RigAnimationEnd.Finished);
            if (Rigs[id].Queued is { } queued) PlayRigAnimation(id, queued);
            return;
        }
        int stage=sequence.Next;var clip = sequence.Clips[sequence.Next++];var rig=Rigs[id];var player = rig.Player;var definition=sequence.Definition!;
        Rigs[id].Clips[clip].LoopMode = sequence.Next == sequence.Clips.Length && sequence.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
        bool steps=definition.PoseSteps.Length>0;
        var transition=steps?definition.PoseSteps[stage]:new RigPoseStep(definition.Clips[stage],stage==0 && definition.PoseTransition?definition.BlendTicks:0,definition.BlendTicks,definition.PoseRelative,definition.RotationOrder);
        if(transition.Ticks>0)
        {
            var pose=rig.Pose;pose.Nodes=rig.PoseNodes[transition.Target];pose.Duration=transition.Ticks;pose.Limit=transition.Limit;pose.Elapsed=0;pose.Order=transition.Order;pose.Relative=transition.Relative;pose.ResumeClip=!steps && !pose.Relative;
            for(int index=0;index<pose.Nodes.Length;index++){pose.Start[index]=pose.Nodes[index].Transform;pose.Angles[index]=pose.Nodes[index].Basis.Orthonormalized().GetEuler(pose.Order);}
            player.Play(steps?definition.PoseTargets[stage]:clip,0);player.Advance(0);player.Pause();
            for(int index=0;index<pose.Nodes.Length;index++)
            {
                var node=pose.Nodes[index];var destination=node.Basis.Orthonormalized().GetEuler(pose.Order);
                if(pose.Relative){destination+=pose.Angles[index];var basis=Basis.FromEuler(destination,pose.Order);var scale=node.Basis.Scale;basis.X*=scale.X;basis.Y*=scale.Y;basis.Z*=scale.Z;node.Transform=new(basis,node.Position);}
                pose.Target[index]=node.Transform;pose.Destination[index]=destination;node.Transform=pose.Start[index];
            }
            sequence.BlendTicks=0;sequence.BlendRemaining=pose.Limit;RigPoseTransitions[id]=pose;return;
        }
        player.Play(clip, sequence.BlendTicks / PresentationHz); sequence.BlendTicks = 0;
        // The new clip's pose shows at once, rather than the old clip's until the next advance.
        if (stage == 0 && definition.StartSeconds > 0) player.Seek(Math.Min(player.CurrentAnimationLength, definition.StartSeconds), true);
        else player.Advance(0);
    }
}
