using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

/// <summary>How a model's primitives are placed in an ordering table: by the scene's depth test per pixel (<see cref="Depth"/>),
/// or each primitive at one entry from its corners' depths: their weighted sum (<see cref="Average"/>), the farthest corner
/// (<see cref="Farthest"/>) or the nearest (<see cref="Nearest"/>).</summary>
public enum ModelOrder { Depth, Average, Farthest, Nearest }

/// <summary>
/// A hardware ordering table as fixed-depth placement. Each corner's depth is its view depth (engine units along the view
/// axis) times <see cref="DepthPerUnit"/>, floored and kept to 0..65535 (the table's own depth units). A primitive's order value
/// is floor(sum x <see cref="Weight3"/>) of a triangle's three depths or floor(sum x <see cref="Weight4"/>) of a quad's four
/// (average), or floor(max x <see cref="ExtremeWeight"/>) / floor(min x <see cref="ExtremeWeight"/>) (farthest / nearest);
/// its entry is floor(order / <see cref="OrderPerEntry"/>), and the whole primitive stands at the view depth
/// entry x <see cref="EntryDepth"/>, so a primitive of a nearer entry covers one of a farther entry wherever they overlap, as
/// the table draws far entries first. A screen polygon filed at entry e after the models (drawn first within the entry) stands
/// at (e + 1/2) x <see cref="EntryDepth"/>.
/// A primitive the table's hardware would refuse is not drawn: one with a corner whose depth is below 0 or above 65535 (table
/// units), whose view x or y times <see cref="DepthPerUnit"/> exceeds <see cref="Lateral"/> in magnitude, or whose projected
/// point (normalized device coordinates, y up the shown picture whichever way the projection flips y) lies outside
/// <see cref="Screen"/>; with <see cref="CullBackFaces"/>, also one whose first three corners' NCLIP on the shown picture (x
/// right, y down: (x1 - x0)(y2 - y0) - (x2 - x0)(y1 - y0)) is not positive; and one whose entry is past
/// <see cref="LastEntry"/> (the table is drawn from that entry on: the entries past it are never linked). With a
/// <see cref="Touch"/> area (normalized device coordinates, y DOWN the shown picture: x from Touch.Position.X up to but not
/// including End.X, y likewise), a primitive is drawn only when some corner's x and some corner's y (not necessarily the same
/// corner's) fall inside it: a large primitive whose corners all lie beyond the area across one axis is refused even where it
/// covers the screen. A zero-size area tests nothing.
/// </summary>
public readonly record struct OrderingTable(float DepthPerUnit, float Weight3, float Weight4, float ExtremeWeight, float OrderPerEntry, float EntryDepth, Rect2 Screen, float Lateral, bool CullBackFaces = false, float LastEntry = float.MaxValue, Rect2 Touch = default)
{
    public bool IsValid => LastEntry >= 0 && (Touch.Size == Vector2.Zero || Touch.Size.X > 0 && Touch.Size.Y > 0 && Touch.Position.IsFinite() && Touch.Size.IsFinite()) && Screen.Size.X > 0 && Screen.Size.Y > 0 && Screen.Position.IsFinite() && Screen.Size.IsFinite() && float.IsFinite(Lateral) && Lateral > 0 && float.IsFinite(DepthPerUnit) && DepthPerUnit > 0 && float.IsFinite(Weight3) && Weight3 > 0 && float.IsFinite(Weight4) && Weight4 > 0
        && float.IsFinite(ExtremeWeight) && ExtremeWeight > 0 && float.IsFinite(OrderPerEntry) && OrderPerEntry >= 1 && float.IsFinite(EntryDepth) && EntryDepth > 0;
}

/// <summary>A model's screen bound (<see cref="FieldScene.SetModelScreenBound"/>): centre in model space, half size in view
/// units (negative: the test corners trade places), margin beyond the screen in normalized device units (x, y), and the
/// nearest view depth the projection takes.</summary>
public readonly record struct ModelScreenBound(Vector3 Centre, float HalfSize, Vector2 Margin, float NearestDepth);

public partial class FieldScene
{
    private OrderingTable? _orderingTable;
    private readonly Dictionary<string, ModelOrder> _modelOrders = new();
    private readonly Dictionary<string, Vector2> _modelLayers = new();
    private static readonly StringName OrderRuleParameter = "wol_order_rule", OrderTableParameter = "wol_order_table", OrderEntryParameter = "wol_order_entry", OrderScreenParameter = "wol_order_screen", OrderLimitsParameter = "wol_order_limits", OrderBoundParameter = "wol_order_bound", OrderFrameParameter = "wol_order_frame", OrderTouchParameter = "wol_order_touch";

    /// <summary>The instance uniforms and the vertex code that places a primitive at its ordering-table entry: corners in
    /// CUSTOM1..3 (c0.xyz c1.x | c1.yz c2.xy | c2.z c3.xyz; a triangle's c3 equals its c2). Appended to a spatial shader's
    /// vertex(); it rewrites POSITION with the vertex's own projection and the entry's depth. Rule 0 leaves the shader as it was.</summary>
    internal const string OrderUniforms = "instance uniform float wol_order_rule = 0.0;\ninstance uniform vec4 wol_order_table = vec4(1.0);\ninstance uniform vec4 wol_order_entry = vec4(1.0, 1.0, 0.0, 1.0);\ninstance uniform vec4 wol_order_screen = vec4(-1.0, 1.0, -1.0, 1.0);\ninstance uniform vec4 wol_order_limits = vec4(32767.0, 0.0, 3.0e38, 1.0);\n#define wol_order_lateral wol_order_limits.x\n#define wol_cull wol_order_limits.y\n#define wol_order_last wol_order_limits.z\ninstance uniform vec4 wol_order_bound = vec4(0.0);\ninstance uniform vec4 wol_order_frame = vec4(0.0);\ninstance uniform vec4 wol_order_touch = vec4(0.0);\n";

    /// <summary>
    /// wol_shown(v): the albedo that shows the display value v exactly where the output is sRGB (OUTPUT_IS_SRGB, the
    /// Compatibility renderer). That renderer converts every spatial albedo with its approximations: x(x(0.305306011x +
    /// 0.682171111) + 0.012522878) to linear, then max(1.055 y^(1/2.4) - 0.055, 0) back, which loses the dark end (a 5-bit
    /// texel of 1 shows 2 / 255 instead of 8, 2 shows 12 instead of 16). wol_shown inverts both: y = ((v + 0.055) / 1.055)^2.4,
    /// then the cubic solved by Newton's method (its slope is positive for x &gt;= 0).
    /// </summary>
    internal const string DisplayFunction = """
        vec3 wol_shown(vec3 v) {
            vec3 y = pow((clamp(v, 0.0, 1.0) + vec3(0.055)) / 1.055, vec3(2.4));
            vec3 x = pow(y, vec3(1.0 / 2.2));
            for (int i = 0; i < 5; i++) {
                vec3 f = x * (x * (x * 0.305306011 + 0.682171111) + 0.012522878) - y;
                vec3 d = x * (x * 0.915918033 + 1.364342222) + 0.012522878;
                x = max(x - f / d, vec3(0.0));
            }
            return x;
        }

        """;
    internal const string OrderVertex = """

        // Writing POSITION anywhere makes the renderer take it for every vertex (its default is vec4(1.0), nothing drawn):
        // rule 0 places the vertex as the renderer itself would.
        POSITION = PROJECTION_MATRIX * (MODELVIEW_MATRIX * vec4(VERTEX, 1.0));
        if (wol_order_rule > 0.5) {
            vec3 wol_c0 = CUSTOM1.xyz, wol_c1 = vec3(CUSTOM1.w, CUSTOM2.xy), wol_c2 = vec3(CUSTOM2.zw, CUSTOM3.x), wol_c3 = CUSTOM3.yzw;
            bool wol_tri = all(equal(wol_c2, wol_c3));
            vec4 wol_v0 = MODELVIEW_MATRIX * vec4(wol_c0, 1.0), wol_v1 = MODELVIEW_MATRIX * vec4(wol_c1, 1.0), wol_v2 = MODELVIEW_MATRIX * vec4(wol_c2, 1.0), wol_v3 = MODELVIEW_MATRIX * vec4(wol_c3, 1.0);
            mat4 wol_z = mat4(wol_v0, wol_v1, wol_v2, wol_v3);
            bool wol_refused = false, wol_touch_x = false, wol_touch_y = false;
            vec2 wol_ndc[4];
            // NDC y points down the shown picture where the projection flips y (PROJECTION_MATRIX[1][1] < 0: Compatibility's
            // render target, Vulkan's clip space), up otherwise. The corners are kept as (x, screen-down y); the screen rectangle
            // is y up, the winding test screen-down.
            float wol_down = PROJECTION_MATRIX[1][1] < 0.0 ? 1.0 : -1.0;
            for (int wol_i = 0; wol_i < 4; wol_i++) {
                vec4 wol_v = wol_z[wol_i];
                float wol_sz = -wol_v.z * wol_order_table.x;
                if (wol_sz < 0.0 || wol_sz > 65535.0 || abs(wol_v.x * wol_order_table.x) > wol_order_lateral || abs(wol_v.y * wol_order_table.x) > wol_order_lateral) { wol_refused = true; break; }
                vec4 wol_p = PROJECTION_MATRIX * wol_v;
                vec2 wol_n = wol_p.xy / wol_p.w; wol_n.y *= wol_down;
                wol_ndc[wol_i] = wol_n;
                if (wol_p.w <= 0.0 || wol_n.x < wol_order_screen.x || wol_n.x > wol_order_screen.y || -wol_n.y < wol_order_screen.z || -wol_n.y > wol_order_screen.w) { wol_refused = true; break; }
                // The touch area (x0, x1, y0, y1; screen-down y): some corner's x and some corner's y must fall inside it.
                if (wol_n.x >= wol_order_touch.x && wol_n.x < wol_order_touch.y) wol_touch_x = true;
                if (wol_n.y >= wol_order_touch.z && wol_n.y < wol_order_touch.w) wol_touch_y = true;
            }
            if (!wol_refused && wol_order_touch.x < wol_order_touch.y && !(wol_touch_x && wol_touch_y)) wol_refused = true;
            // Back faces: NCLIP of the first three corners on the shown picture (x right, y down) not positive.
            if (!wol_refused && wol_order_lateral > 0.0 && wol_order_screen.x < wol_order_screen.y) {
                vec2 wol_d1 = wol_ndc[1] - wol_ndc[0], wol_d2 = wol_ndc[2] - wol_ndc[0];
                if (wol_order_rule > 0.5 && wol_cull > 0.5 && wol_d1.x * wol_d2.y - wol_d2.x * wol_d1.y <= 0.0) wol_refused = true;
            }
            float wol_s0 = floor(-wol_v0.z * wol_order_table.x), wol_s1 = floor(-wol_v1.z * wol_order_table.x), wol_s2 = floor(-wol_v2.z * wol_order_table.x), wol_s3 = floor(-wol_v3.z * wol_order_table.x);
            if (wol_tri) wol_s3 = wol_s2;
            float wol_order;
            if (wol_order_rule < 1.5) wol_order = wol_tri ? floor((wol_s0 + wol_s1 + wol_s2) * wol_order_table.y) : floor((wol_s0 + wol_s1 + wol_s2 + wol_s3) * wol_order_table.z);
            else if (wol_order_rule < 2.5) wol_order = floor(max(max(wol_s0, wol_s1), max(wol_s2, wol_s3)) * wol_order_table.w);
            else wol_order = floor(min(min(wol_s0, wol_s1), min(wol_s2, wol_s3)) * wol_order_table.w);
            if (floor(wol_order / wol_order_entry.x) > wol_order_last) wol_refused = true;
            // Within an entry the table draws the primitive linked last first, so an earlier primitive of the surface stands nearer.
            float wol_depth = (wol_order_entry.z + (max(floor(wol_order / wol_order_entry.x), 0.0) + min(float(VERTEX_ID / 3) * 0.0005, 0.45)) * wol_order_entry.w) * wol_order_entry.y;
            vec4 wol_at = PROJECTION_MATRIX * vec4(0.0, 0.0, -max(wol_depth, 1e-4), 1.0);
            POSITION = PROJECTION_MATRIX * (MODELVIEW_MATRIX * vec4(VERTEX, 1.0));
            POSITION.z = wol_at.z / wol_at.w * POSITION.w;
            // The model's screen bound (frame.z 1 when set): the corners A = centre + (-h, +h) and B = centre + (h, -h) (view
            // axes, y up; h the half size) at the centre's view depth (no nearer than frame.w) projected; drawn only while A's x
            // and screen-down y lie before the far screen edges and B's beyond the near ones, each widened by the margin. For
            // h > 0 that is "the square meets the screen"; for h < 0 (A and B trade places) "the square lies within it".
            // Screen-down y is -NDC y, or NDC y where the projection flips y (Compatibility's render target).
            if (wol_order_frame.z > 0.5) {
                vec4 wol_b = MODELVIEW_MATRIX * vec4(wol_order_bound.xyz, 1.0);
                float wol_bz = -max(-wol_b.z, wol_order_frame.w);
                vec4 wol_a = PROJECTION_MATRIX * vec4(wol_b.x - wol_order_bound.w, wol_b.y + wol_order_bound.w, wol_bz, 1.0), wol_e = PROJECTION_MATRIX * vec4(wol_b.x + wol_order_bound.w, wol_b.y - wol_order_bound.w, wol_bz, 1.0);
                vec2 wol_na = wol_a.xy / wol_a.w, wol_ne = wol_e.xy / wol_e.w;
                if (!(wol_na.x < 1.0 + wol_order_frame.x && wol_ne.x > -1.0 - wol_order_frame.x && wol_down * wol_na.y < 1.0 + wol_order_frame.y && wol_down * wol_ne.y > -1.0 - wol_order_frame.y)) wol_refused = true;
            }
            if (wol_refused) POSITION = vec4(2.0, 2.0, 2.0, 1.0);
        }

        """;

    /// <summary>The ordering table the models with a rule other than <see cref="ModelOrder.Depth"/> are placed in, or null (every
    /// model by the depth test). InvalidParameter for an invalid table.</summary>
    public Error SetOrderingTable(OrderingTable? table)
    {
        if (table is { IsValid: false }) return Error.InvalidParameter;
        _orderingTable = table; PresentOrderingTable(); return Error.Ok;
    }

    public OrderingTable? OrderingTable => _orderingTable;

    /// <summary>Place an actor's model primitives by <paramref name="order"/> while an ordering table is set; with a
    /// <paramref name="layer"/> (base, scale) its entry e stands at entry base + e x scale instead (a table linked whole into
    /// one entry of another: base that entry, scale small enough to keep its own order inside it). Only a model whose
    /// groups carried "order_corners" can be ordered (its surfaces have the corners); DoesNotExist for an actor without a model
    /// view, Unavailable for a model without corners.</summary>
    public Error SetModelOrder(string actor, ModelOrder order, Vector2? layer = null)
    {
        if (!Enum.IsDefined(order) || layer is { } l && (!l.IsFinite() || l.Y <= 0)) return Error.InvalidParameter;
        bool found = false;
        foreach (var entry in _modelViews)
        {
            if (entry.Actor != actor || !entry.Model || entry.View is not MeshInstance3D view) continue;
            found = true;
            if (order != ModelOrder.Depth && !HasOrderCorners(view.Mesh)) return Error.Unavailable;
        }
        if (!found) return Error.DoesNotExist;
        if (order == ModelOrder.Depth) _modelOrders.Remove(actor); else _modelOrders[actor] = order;
        if (layer is { } placed && order != ModelOrder.Depth) _modelLayers[actor] = placed; else _modelLayers.Remove(actor);
        PresentOrderingTable(); return Error.Ok;
    }

    private readonly Dictionary<string, ModelScreenBound> _modelBounds = new();

    /// <summary>A screen test for an ordered actor's model, made each drawn frame on the model's current place: the corners
    /// A = centre + (-h, +h) and B = centre + (h, -h) (view x and y, y up; h = <see cref="ModelScreenBound.HalfSize"/> in view
    /// units) around the view position of <see cref="ModelScreenBound.Centre"/> (model space), at that point's view depth but
    /// no nearer than <see cref="ModelScreenBound.NearestDepth"/>, are projected; the model is drawn only while A's x is left
    /// of the screen's right edge, B's x right of its left edge, A's y (downwards) above its bottom edge and B's below its top
    /// edge, each edge moved out by <see cref="ModelScreenBound.Margin"/> (normalized device units). For h &gt; 0 that keeps a
    /// square that meets the screen; for h &lt; 0 (the corners trade places) only one that lies within it.
    /// Null removes it. It applies only while the model is ordered (<see cref="SetModelOrder"/> with a rule other than
    /// <see cref="ModelOrder.Depth"/> and a table set). InvalidParameter for non-finite values or a negative margin or
    /// depth; DoesNotExist for an actor without a model view.</summary>
    public Error SetModelScreenBound(string actor, ModelScreenBound? bound)
    {
        if (bound is { } b && (!b.Centre.IsFinite() || !float.IsFinite(b.HalfSize) || !b.Margin.IsFinite() || b.Margin.X < 0 || b.Margin.Y < 0 || !float.IsFinite(b.NearestDepth) || b.NearestDepth < 0)) return Error.InvalidParameter;
        bool found = false;
        foreach (var entry in _modelViews) if (entry.Actor == actor && entry.Model && entry.View is MeshInstance3D) { found = true; break; }
        if (!found) return Error.DoesNotExist;
        if (bound is { } placed) _modelBounds[actor] = placed; else _modelBounds.Remove(actor);
        PresentOrderingTable(); return Error.Ok;
    }

    public ModelScreenBound? ModelScreenBoundOf(string actor) => _modelBounds.TryGetValue(actor, out var bound) ? bound : null;

    public ModelOrder ModelOrderOf(string actor) => _modelOrders.GetValueOrDefault(actor);
    public Vector2 ModelLayerOf(string actor) => _modelLayers.TryGetValue(actor, out var layer) ? layer : new Vector2(0, 1);

    private static bool HasOrderCorners(Mesh? mesh)
    {
        if (mesh is not ArrayMesh arrays || arrays.GetSurfaceCount() == 0) return false;
        for (int surface = 0; surface < arrays.GetSurfaceCount(); surface++)
            if ((arrays.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FormatCustom3) == 0) return false;
        return true;
    }

    /// <summary>The render state an override shader is made for from a standard material, its enums kept to the values the
    /// shader tells apart (a blend mode only while alpha blended, Mix for any other; Disabled cull, OpaqueOnly depth draw and
    /// Nearest filter for any other; the cut AlphaScissor, Alpha or Disabled; the billboard mode as set, its keep-scale only
    /// while billboarded).</summary>
    private readonly record struct OrderedVariant(BaseMaterial3D.BlendModeEnum Blend, BaseMaterial3D.CullModeEnum Cull, BaseMaterial3D.DepthDrawModeEnum Depth, BaseMaterial3D.TextureFilterEnum Filter, bool Repeat, BaseMaterial3D.TransparencyEnum Cut, bool Lit, BaseMaterial3D.BillboardModeEnum Billboard, bool BillboardKeepScale, VertexColour Colour, bool PixelArt = false);

    /// <summary>How an override takes the vertex colour, as its standard material does: not at all, as the display value
    /// it is stored as (sRGB vertex colour), or as a linear value made a display value.</summary>
    private enum VertexColour : byte { None, Display, Linear }

    /// <summary>The standard material's values an override was last given.</summary>
    private readonly record struct OrderedValues(int Priority, Color Albedo, Texture2D? Texture, Vector3 Uv1Scale, Vector3 Uv1Offset, float Scissor, float Roughness, float Metallic, float Specular);

    private sealed class OrderBinding
    {
        public required Material Source;
        public required ShaderMaterial Ordered;
        public required Material? Override;
        public required Mesh Mesh;
        /// <summary>The vertex light's material the override copies (a shaded source), and its change count when last copied.</summary>
        public VertexLitMaterial? Lit;
        public int LitChanges = -1;
        public OrderedVariant? Variant;
        public OrderedValues? Applied;
    }
    private readonly Dictionary<(MeshInstance3D View, int Surface), OrderBinding> _orderBindings = new();
    private readonly HashSet<MeshInstance3D> _orderedViews = new();
    private static readonly Dictionary<OrderedVariant, Shader> OrderedShaders = new();
    private static readonly StringName AlbedoParameter = "albedo", TexturedParameter = "textured", TextureParameter = "texture_albedo", Uv1ScaleParameter = "uv1_scale", Uv1OffsetParameter = "uv1_offset",
        ScissorParameter = "alpha_scissor_threshold", RoughnessParameter = "roughness", MetallicParameter = "metallic", SpecularParameter = "specular";

    /// <summary>The instance uniforms a view was last given (null: never given), so a presented frame sends only what changed.</summary>
    private sealed class OrderedInstance
    {
        public Vector4? Affine, Table, Entry, Screen, Touch, Bound, Frame;
        public Vector4? Limits;
        public float? Rule;
    }
    private readonly Dictionary<MeshInstance3D, OrderedInstance> _orderedInstances = new();

    /// <summary>Each presented frame: every model view's rule and the table go to its instance uniforms (rule 0 when the table
    /// is unset or its mesh lost the corners, a replaced or rounded mesh). An ordered view's surfaces whose active material is an
    /// unshaded standard material without billboard or next pass draw an override shader material made from it (texture,
    /// filter, albedo, vertex colour, UV offset and scale, cull, blend, depth draw, alpha cut: the standard material's own
    /// unshaded formula), which follows its state every frame; the depth cue's and the vertex light's materials carry the
    /// ordering code themselves. Display space also replaces unshaded full and y-axis billboard materials, preserving their
    /// camera-facing transform, own depth test and texture interpolation. Other surfaces keep the depth test.</summary>
    private void PresentOrderingTable()
    {
        // Display space (DisplaySpace): every model's unshaded standard surfaces draw the override (rule 0 by the depth test where
        // not ordered), which multiplies display values as the console does; the standard material would multiply linear ones.
        bool display = Wol.Engine.Display.DisplaySpace.Active;
        // The PlayStation texture addressing (FieldSceneAffineTextures) is drawn by the override too: with a grid every model
        // view's surfaces draw it, by the depth test (rule 0) where not ordered.
        bool affine = _affineGrid != Vector2I.Zero;
        if (!display && !affine && _modelOrders.Count == 0 && _orderBindings.Count == 0 && _orderedViews.Count == 0 && _affineViews.Count == 0) return;
        if (display) PresentDisplayViews();
        var table = _orderingTable; var affineValue = AffineValue;
        foreach (var entry in _modelViews)
        {
            if (!entry.Model || entry.View is not MeshInstance3D view || !IsInstanceValid(view)) continue;
            var order = table != null ? _modelOrders.GetValueOrDefault(entry.Actor) : ModelOrder.Depth;
            if (order != ModelOrder.Depth && !HasOrderCorners(view.Mesh)) order = ModelOrder.Depth;
            // Each instance uniform is sent only when it differs from what the view was last given (they stay on the instance).
            if (!_orderedInstances.TryGetValue(view, out var given)) _orderedInstances[view] = given = new();
            if (given.Affine != affineValue) { view.SetInstanceShaderParameter(AffineParameter, affineValue); given.Affine = affineValue; }
            if (order == ModelOrder.Depth)
            {
                bool wasOrdered = _orderedViews.Remove(view), wasAffine = affine ? !_affineViews.Add(view) : _affineViews.Remove(view);
                if (wasOrdered && given.Rule != 0f) { view.SetInstanceShaderParameter(OrderRuleParameter, 0f); given.Rule = 0f; }
                if (!display && !affine) { if (wasOrdered || wasAffine) ReleaseOrdering(view); continue; }
                // The rule given explicitly: an instance whose uniforms were never set does not read their defaults.
                if (given.Rule != 0f) { view.SetInstanceShaderParameter(OrderRuleParameter, 0f); given.Rule = 0f; }
                // The limits' w is the actor's share of its highlights (SetActorSpecular), which the depth test's copy reads too.
                var depthLimits = new Vector4(32767f, 0f, 3.0e38f, _actorSpecular.GetValueOrDefault(entry.Actor, 1f));
                if (given.Limits != depthLimits) { view.SetInstanceShaderParameter(OrderLimitsParameter, depthLimits); given.Limits = depthLimits; }
                BindOrderedSurfaces(view);
                continue;
            }
            _affineViews.Remove(view);
            var t = table!.Value;
            float rule = (float)order, lateral = t.Lateral, cull = t.CullBackFaces ? 1f : 0f, last = Math.Min(t.LastEntry, 3.0e38f);
            var layer = _modelLayers.TryGetValue(entry.Actor, out var placedLayer) ? placedLayer : new Vector2(0, 1);
            bool bounded = _modelBounds.TryGetValue(entry.Actor, out var bound);
            Vector4 weights = new(t.DepthPerUnit, t.Weight3, t.Weight4, t.ExtremeWeight), entries = new(t.OrderPerEntry, t.EntryDepth, layer.X, layer.Y), screen = new(t.Screen.Position.X, t.Screen.End.X, t.Screen.Position.Y, t.Screen.End.Y),
                touch = new(t.Touch.Position.X, t.Touch.End.X, t.Touch.Position.Y, t.Touch.End.Y), boundValue = new(bound.Centre.X, bound.Centre.Y, bound.Centre.Z, bound.HalfSize), frame = new(bound.Margin.X, bound.Margin.Y, bounded ? 1 : 0, bound.NearestDepth);
            if (given.Rule != rule) { view.SetInstanceShaderParameter(OrderRuleParameter, rule); given.Rule = rule; }
            if (given.Table != weights) { view.SetInstanceShaderParameter(OrderTableParameter, weights); given.Table = weights; }
            if (given.Entry != entries) { view.SetInstanceShaderParameter(OrderEntryParameter, entries); given.Entry = entries; }
            if (given.Screen != screen) { view.SetInstanceShaderParameter(OrderScreenParameter, screen); given.Screen = screen; }
            // Lateral reach, back-face culling, last entry and the actor's share of its highlights (SetActorSpecular) share one
            // uniform, so a vertex-lit copy has room for an actor's own light (Godot allows 16 instance uniforms per shader).
            var limits = new Vector4(lateral, cull, last, _actorSpecular.GetValueOrDefault(entry.Actor, 1f));
            if (given.Limits != limits) { view.SetInstanceShaderParameter(OrderLimitsParameter, limits); given.Limits = limits; }
            if (given.Touch != touch) { view.SetInstanceShaderParameter(OrderTouchParameter, touch); given.Touch = touch; }
            if (given.Bound != boundValue) { view.SetInstanceShaderParameter(OrderBoundParameter, boundValue); given.Bound = boundValue; }
            if (given.Frame != frame) { view.SetInstanceShaderParameter(OrderFrameParameter, frame); given.Frame = frame; }
            _orderedViews.Add(view);
            BindOrderedSurfaces(view);
        }
    }

    private readonly HashSet<MeshInstance3D> _displayViews = new();
    private bool _watchingDisplayViews;

    public override void _ExitTree()
    {
        if (_watchingDisplayViews) GetTree().NodeAdded -= WatchDisplayView;
        _watchingDisplayViews = false;
        _displayViews.Clear();
        StopScreenTwist();
        StopScreenHold();
    }

    /// <summary>Display space: every other mesh view in the scene (rigs, terrain, ribbons, motion lines) draws its unshaded
    /// standard materials through the override as well, by the depth test (rule 0). Views are collected as they enter the tree.</summary>
    private void PresentDisplayViews()
    {
        if (!IsInsideTree()) return;
        if (!_watchingDisplayViews)
        {
            _watchingDisplayViews = true; GetTree().NodeAdded += WatchDisplayView;
            foreach (var node in FindChildren("*", "MeshInstance3D", true, false)) if (node is MeshInstance3D found) _displayViews.Add(found);
        }
        HashSet<MeshInstance3D>? models = null;
        foreach (var entry in _modelViews) if (entry.Model && entry.View is MeshInstance3D modelView) (models ??= new()).Add(modelView);
        _displayViews.RemoveWhere(view => { bool gone = !IsInstanceValid(view) || !IsAncestorOf(view); if (gone) _orderedInstances.Remove(view); return gone; });
        foreach (var view in _displayViews)
        {
            if (models != null && models.Contains(view)) continue;
            if (!_orderedInstances.TryGetValue(view, out var given)) _orderedInstances[view] = given = new();
            if (given.Rule != 0f) { view.SetInstanceShaderParameter(OrderRuleParameter, 0f); given.Rule = 0f; }
            // Not a model view: the renderer's own texture interpolation (as under Compatibility, where it draws its own material).
            if (given.Affine != Vector4.Zero) { view.SetInstanceShaderParameter(AffineParameter, Vector4.Zero); given.Affine = Vector4.Zero; }
            BindOrderedSurfaces(view);
        }
    }

    private void WatchDisplayView(Node node) { if (node is MeshInstance3D view && IsAncestorOf(view)) _displayViews.Add(view); }

    /// <summary>A display-space view whose material override (which replaces every surface's material) is an unshaded standard
    /// material draws an override made from it instead, synchronized with it.</summary>
    private void BindDisplayOverride(MeshInstance3D view)
    {
        var key = (view, -1); var current = view.MaterialOverride;
        if (_orderBindings.TryGetValue(key, out var binding) && current != binding.Ordered) { _orderBindings.Remove(key); binding = null; }
        if (binding == null)
        {
            if (!IsDisplayable(current) && !IsLitStandard(current)) return;
            binding = new() { Source = current!, Ordered = new ShaderMaterial(), Override = null, Mesh = view.Mesh! };
            _orderBindings[key] = binding; view.MaterialOverride = binding.Ordered;
        }
        SyncOrderedMaterial(binding);
    }

    private static bool IsDisplayable(Material? material) => material is StandardMaterial3D plain && plain.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded && plain.NextPass == null
        && (plain.BillboardMode == BaseMaterial3D.BillboardModeEnum.Disabled || Wol.Engine.Display.DisplaySpace.Active && plain.BillboardMode is BaseMaterial3D.BillboardModeEnum.Enabled or BaseMaterial3D.BillboardModeEnum.FixedY);

    /// <summary>A view's surfaces with an unshaded standard material or a vertex-lit one draw an override made from it (made
    /// again when the surface's material changed), synchronized with its source.</summary>
    private void BindOrderedSurfaces(MeshInstance3D view)
    {
        {
            if (view.Mesh == null) return;
            if (view.MaterialOverride != null && Wol.Engine.Display.DisplaySpace.Active) { BindDisplayOverride(view); return; }
            var mesh = view.Mesh; int count = mesh.GetSurfaceCount();
            for (int surface = 0; surface < count; surface++)
            {
                var key = (view, surface); var current = view.GetSurfaceOverrideMaterial(surface);
                if (_depthCueBindings.TryGetValue(key, out var cued) && current == cued.Cue) continue;
                if (_orderBindings.TryGetValue(key, out var binding) && (binding.Mesh != mesh || current != binding.Ordered)) { _orderBindings.Remove(key); binding = null; }
                // The material it was made from is no longer the surface's (a vertex light set or cleared): made again.
                if (binding != null && (binding.Override ?? mesh.SurfaceGetMaterial(surface)) != binding.Source)
                {
                    view.SetSurfaceOverrideMaterial(surface, binding.Override); current = binding.Override; _orderBindings.Remove(key); binding = null;
                }
                if (binding == null)
                {
                    var active = current ?? mesh.SurfaceGetMaterial(surface);
                    // An unshaded standard material, or the vertex light's material of a lit surface (FieldSceneVertexLight).
                    bool standard = IsDisplayable(active);
                    VertexLitMaterial? lit = null;
                    if (active is ShaderMaterial shaded) foreach (var candidate in _vertexLitMaterials.Values) if (candidate.Material == shaded) { lit = candidate; break; }
                    // Display space: a lit standard material too (its lit override variant, IsLitStandard).
                    if (!standard && lit == null && !(Wol.Engine.Display.DisplaySpace.Active && IsLitStandard(active))) continue;
                    var source = active!;
                    binding = new() { Source = source, Ordered = new ShaderMaterial(), Override = current, Mesh = mesh, Lit = lit };
                    _orderBindings[key] = binding; view.SetSurfaceOverrideMaterial(surface, binding.Ordered);
                }
                SyncOrderedMaterial(binding);
            }
        }
    }

    /// <summary>Put a view's ordered surfaces back on the materials they had (all views when null).</summary>
    private void ReleaseOrdering(MeshInstance3D? view)
    {
        List<(MeshInstance3D, int)>? released = null;
        foreach (var (key, binding) in _orderBindings)
        {
            if (view != null && key.View != view) continue;
            if (key.Surface < 0) { if (IsInstanceValid(key.View) && key.View.MaterialOverride == binding.Ordered) key.View.MaterialOverride = binding.Source; }
            else if (IsInstanceValid(key.View) && key.View.Mesh == binding.Mesh && key.Surface < key.View.GetSurfaceOverrideMaterialCount() && key.View.GetSurfaceOverrideMaterial(key.Surface) == binding.Ordered)
                key.View.SetSurfaceOverrideMaterial(key.Surface, binding.Override);
            (released ??= new()).Add(key);
        }
        if (released != null) foreach (var key in released) _orderBindings.Remove(key);
    }

    /// <summary>The standard material an ordered override was made from, and the override it replaced (the depth cue binds
    /// through it).</summary>
    private bool OrderedSource(MeshInstance3D view, int surface, Material? current, out Material source, out Material? replaced)
    {
        if (current != null && _orderBindings.TryGetValue((view, surface), out var binding) && binding.Ordered == current) { source = binding.Source; replaced = binding.Override; return true; }
        source = null!; replaced = null; return false;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Shader, OrderedCopy> OrderedCopies = new();

    /// <summary>A shader material's shader with the ordering code, and the names of the source's uniforms it copies.</summary>
    private sealed record OrderedCopy(Shader Shader, StringName[] Uniforms);

    /// <summary>Display space: a lit standard material (the renderer's own lighting) draws the override in its lit variant
    /// (same lighting model and parameters, the albedo the display-value product), lit by the environment's light given as
    /// display values (<see cref="Wol.Engine.Display.DisplaySpace.EnvironmentColor"/>): the lit product is then made of display
    /// values, which for the sRGB curve (close to a power law) is the display value of the linear product the standard
    /// material makes.</summary>
    private static bool IsLitStandard(Material? material) => material is StandardMaterial3D plain && plain.ShadingMode != BaseMaterial3D.ShadingModeEnum.Unshaded && plain.BillboardMode == BaseMaterial3D.BillboardModeEnum.Disabled && plain.NextPass == null;

    /// <summary>The override follows its source: the vertex light's material whenever its parameters changed, a standard
    /// material's render state (its shader variant) and values wherever they differ from those it was last given.</summary>
    private static void SyncOrderedMaterial(OrderBinding binding)
    {
        if (binding.Lit is { } lit)
        {
            // A shader material (the vertex light's): the same code with the ordering code, and its parameters copied.
            var copy = binding.Ordered;
            if (binding.LitChanges == lit.Changes) return;
            var shaded = lit.Material;
            if (!OrderedCopies.TryGetValue(shaded.Shader, out var known))
            {
                var uniforms = shaded.Shader.GetShaderUniformList(); var names = new StringName[uniforms.Count];
                for (int index = 0; index < names.Length; index++) names[index] = uniforms[index].AsGodotDictionary()["name"].AsStringName();
                known = new OrderedCopy(new Shader { Code = WithOrdering(VertexLightShader(lit.Source, actorSpecular: false).Code) }, names); OrderedCopies.Add(shaded.Shader, known);
            }
            if (copy.Shader != known.Shader) copy.Shader = known.Shader;
            copy.RenderPriority = shaded.RenderPriority;
            foreach (var name in known.Uniforms) copy.SetShaderParameter(name, shaded.GetShaderParameter(name));
            binding.LitChanges = lit.Changes;
            return;
        }
        var standard = (StandardMaterial3D)binding.Source; var material = binding.Ordered;
        var transparency = standard.Transparency;
        bool blended = transparency == BaseMaterial3D.TransparencyEnum.Alpha, scissor = transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor;
        bool soft = transparency == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
        var variant = new OrderedVariant(
            !blended ? BaseMaterial3D.BlendModeEnum.Mix : standard.BlendMode is BaseMaterial3D.BlendModeEnum.Add or BaseMaterial3D.BlendModeEnum.Sub or BaseMaterial3D.BlendModeEnum.Mul ? standard.BlendMode : BaseMaterial3D.BlendModeEnum.Mix,
            standard.CullMode is BaseMaterial3D.CullModeEnum.Back or BaseMaterial3D.CullModeEnum.Front ? standard.CullMode : BaseMaterial3D.CullModeEnum.Disabled,
            standard.DepthDrawMode is BaseMaterial3D.DepthDrawModeEnum.Disabled or BaseMaterial3D.DepthDrawModeEnum.Always ? standard.DepthDrawMode : BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly,
            standard.TextureFilter is BaseMaterial3D.TextureFilterEnum.Linear or BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps or BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps
                or BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic or BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic ? standard.TextureFilter : BaseMaterial3D.TextureFilterEnum.Nearest,
            standard.TextureRepeat,
            scissor ? BaseMaterial3D.TransparencyEnum.AlphaScissor : soft ? BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass : blended ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled,
            standard.ShadingMode != BaseMaterial3D.ShadingModeEnum.Unshaded,
            standard.BillboardMode,
            standard.BillboardMode != BaseMaterial3D.BillboardModeEnum.Disabled && standard.BillboardKeepScale,
            !standard.VertexColorUseAsAlbedo ? VertexColour.None : standard.VertexColorIsSrgb ? VertexColour.Display : VertexColour.Linear,
            PixelArtTextures.Marked(standard.AlbedoTexture));
        if (variant != binding.Variant)
        {
            if (!OrderedShaders.TryGetValue(variant, out var shader))
            {
                string blend = variant.Blend switch { BaseMaterial3D.BlendModeEnum.Add => "add", BaseMaterial3D.BlendModeEnum.Sub => "sub", BaseMaterial3D.BlendModeEnum.Mul => "mul", _ => "mix" };
                string cull = variant.Cull switch { BaseMaterial3D.CullModeEnum.Back => "back", BaseMaterial3D.CullModeEnum.Front => "front", _ => "disabled" };
                string depth = variant.Depth switch { BaseMaterial3D.DepthDrawModeEnum.Disabled => "never", BaseMaterial3D.DepthDrawModeEnum.Always => "always", _ => "opaque" };
                string filter = variant.Filter switch
                {
                    BaseMaterial3D.TextureFilterEnum.Linear => "filter_linear", BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps => "filter_linear_mipmap",
                    BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps => "filter_nearest_mipmap", BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic => "filter_linear_mipmap_anisotropic",
                    BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic => "filter_nearest_mipmap_anisotropic", _ => "filter_nearest",
                };
                string repeat = variant.Repeat ? "repeat_enable" : "repeat_disable";
                // A soft edge (FieldScene's soft_edge): solid where the texel reaches the reference, which the depth pass
                // keeps (it keeps an alpha of 1 alone), blended below it.
                string alpha = variant.Cut == BaseMaterial3D.TransparencyEnum.Disabled ? "" : "ALPHA = albedo.a * albedo_tex.a;" + (variant.Cut == BaseMaterial3D.TransparencyEnum.AlphaScissor ? " ALPHA_SCISSOR_THRESHOLD = alpha_scissor_threshold;"
                    : variant.Cut == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass ? " ALPHA = ALPHA >= alpha_scissor_threshold ? 1.0 : ALPHA;" : "");
                string prepass = variant.Cut == BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass ? ", depth_prepass_alpha" : "";
                bool billboard = variant.Billboard != BaseMaterial3D.BillboardModeEnum.Disabled;
                string cameraFacing = variant.Billboard switch
                {
                    BaseMaterial3D.BillboardModeEnum.Enabled => "MODELVIEW_MATRIX = VIEW_MATRIX * mat4(MAIN_CAM_INV_VIEW_MATRIX[0], MAIN_CAM_INV_VIEW_MATRIX[1], MAIN_CAM_INV_VIEW_MATRIX[2], MODEL_MATRIX[3]);",
                    BaseMaterial3D.BillboardModeEnum.FixedY => "MODELVIEW_MATRIX = VIEW_MATRIX * mat4(vec4(normalize(cross(vec3(0.0, 1.0, 0.0), MAIN_CAM_INV_VIEW_MATRIX[2].xyz)), 0.0), vec4(0.0, 1.0, 0.0, 0.0), vec4(normalize(cross(MAIN_CAM_INV_VIEW_MATRIX[0].xyz, vec3(0.0, 1.0, 0.0))), 0.0), MODEL_MATRIX[3]);",
                    _ => "",
                };
                // Keep the standard material's camera-facing transform and optional model scale. These surfaces retain
                // their own depth test and texture interpolation; only their display-value material formula is replaced.
                if (variant.BillboardKeepScale) cameraFacing += "MODELVIEW_MATRIX *= mat4(vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0), vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0), vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0), vec4(0.0, 0.0, 0.0, 1.0));";
                if (billboard) cameraFacing += "MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);";
                string code = $$"""
                        shader_type spatial;
                        render_mode {{(variant.Lit ? "" : "unshaded, ")}}blend_{{blend}}, cull_{{cull}}, depth_draw_{{depth}}{{prepass}};
                        {{(billboard ? DisplayFunction : "")}}
                        uniform vec4 albedo = vec4(1.0);
                        uniform sampler2D texture_albedo : {{filter}}, {{repeat}};
                        uniform bool textured = false;
                        uniform vec3 uv1_scale = vec3(1.0);
                        uniform vec3 uv1_offset = vec3(0.0);
                        uniform float alpha_scissor_threshold = 0.5;
                        uniform float roughness = 1.0;
                        uniform float metallic = 0.0;
                        uniform float specular = 0.5;
                        {{(variant.PixelArt ? PixelArtSampling : "")}}
                        void vertex() {
                            {{cameraFacing}}
                            UV = UV * uv1_scale.xy + uv1_offset.xy;
                        }
                        void fragment() {
                            vec4 albedo_tex = textured ? {{(variant.PixelArt ? "wol_pixel_art(texture_albedo, UV)" : "texture(texture_albedo, UV)")}} : vec4(1.0);
                            {{variant.Colour switch { VertexColour.None => "", VertexColour.Display => "albedo_tex *= COLOR;", _ => "albedo_tex *= vec4(wol_encode(COLOR.rgb), COLOR.a);" }}}
                            // Display values throughout (texture and colour as stored): the product is the colour shown,
                            // handed to the output space exactly (wol_shown), as it is (display space) or decoded to linear.
                            vec3 shown = min(albedo.rgb * albedo_tex.rgb, vec3(1.0));
                            ALBEDO = OUTPUT_IS_SRGB ? wol_shown(shown) : wol_out(shown);
                            {{(variant.Lit ? "ROUGHNESS = roughness; METALLIC = metallic; SPECULAR = specular;" : "")}}
                            {{alpha}}
                        }
                        """;
                OrderedShaders[variant] = shader = new Shader { Code = billboard ? Wol.Engine.Display.DisplaySpace.WithFunctions(code) : WithOrdering(code) };
            }
            // A new shader: every value is given again.
            material.Shader = shader; binding.Variant = variant; binding.Applied = null;
        }
        var values = new OrderedValues(standard.RenderPriority, standard.AlbedoColor, standard.AlbedoTexture, standard.Uv1Scale, standard.Uv1Offset, standard.AlphaScissorThreshold, standard.Roughness, standard.Metallic, standard.MetallicSpecular);
        if (binding.Applied is { } given && given == values) return;
        bool all = binding.Applied == null; var was = binding.Applied.GetValueOrDefault();
        if (all || was.Priority != values.Priority) material.RenderPriority = values.Priority;
        // As a vector: the renderer gives a 3D material's colour parameters as linear light, and the override takes the
        // material's colour as the display value it is stored as.
        if (all || was.Albedo != values.Albedo) material.SetShaderParameter(AlbedoParameter, new Vector4(values.Albedo.R, values.Albedo.G, values.Albedo.B, values.Albedo.A));
        if (all || (was.Texture != null) != (values.Texture != null)) material.SetShaderParameter(TexturedParameter, values.Texture != null);
        if (values.Texture != null && (all || was.Texture != values.Texture)) material.SetShaderParameter(TextureParameter, values.Texture);
        if (all || was.Uv1Scale != values.Uv1Scale) material.SetShaderParameter(Uv1ScaleParameter, values.Uv1Scale);
        if (all || was.Uv1Offset != values.Uv1Offset) material.SetShaderParameter(Uv1OffsetParameter, values.Uv1Offset);
        if (all || was.Scissor != values.Scissor) material.SetShaderParameter(ScissorParameter, values.Scissor);
        if (all || was.Roughness != values.Roughness) material.SetShaderParameter(RoughnessParameter, values.Roughness);
        if (all || was.Metallic != values.Metallic) material.SetShaderParameter(MetallicParameter, values.Metallic);
        if (all || was.Specular != values.Specular) material.SetShaderParameter(SpecularParameter, values.Specular);
        binding.Applied = values;
    }

    /// <summary>A spatial shader's code with the ordering uniforms after its render_mode (or first line) and the ordering code
    /// at the end of its vertex() (a vertex() is added when it has none), then the PlayStation texture addressing
    /// (<see cref="WithAffineTextures"/>), switched per instance.</summary>
    internal static string WithOrdering(string code) => WithAffineTextures(WithOrderingCode(code));

    private static string WithOrderingCode(string code)
    {
        int line = code.IndexOf('\n');
        int renderMode = code.IndexOf("render_mode", StringComparison.Ordinal);
        int insertUniforms = renderMode >= 0 ? code.IndexOf(';', renderMode) + 1 : line + 1;
        // The display function too, unless the shader already has it (the vertex light's).
        code = code.Insert(insertUniforms, "\n" + OrderUniforms + (code.Contains("vec3 wol_shown(", StringComparison.Ordinal) ? "" : DisplayFunction));
        code = Wol.Engine.Display.DisplaySpace.WithFunctions(code);
        int vertex = code.IndexOf("void vertex()", StringComparison.Ordinal);
        if (vertex < 0) return code + "\nvoid vertex() {" + OrderVertex + "}\n";
        return code.Insert(BodyEnd(code, code.IndexOf('{', vertex)), OrderVertex);
    }
}
