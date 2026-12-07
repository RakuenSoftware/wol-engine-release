using System;
using Godot;
using Wol.Engine.Ui;

/// <summary>The scene-independent polygon canvas: a valid list is shown in its order, malformed polygons (wrong corner count,
/// mismatched texture coordinates or colours, non-finite values, unknown blend) and a non-positive virtual size are refused
/// without replacing what is shown, virtual pixels scale to the control's rectangle, and the virtual-pixel sampler (one sample
/// per virtual pixel, as a GPU at the virtual resolution) draws each blend when turned on; with it, a triangle covers whole
/// virtual pixels by their integer points (top-left rule). A list draws as one canvas item per run of the same blend, each
/// item's draw index its place in the list (the renderer sorts child items by draw index with an unstable sort, so equal
/// indices could reorder a subtracted fill over the text drawn after it).
/// Run headless: res://scripts/presentation_contracts.tscn -- --screen-polygon-canvas-only; use an isolated display for
/// the full presentation scene's rendering checks.</summary>
public static class ScreenPolygonCanvasContracts
{
    public static void Run()
    {
        var canvas = new ScreenPolygonCanvas { Size = new Vector2(960, 672) };
        Vector2[] corners = [new(0, 0), new(16, 0), new(0, 16), new(16, 16)], uv = [Vector2.Zero, Vector2.Right, Vector2.Down, Vector2.One];
        Color[] colours = [Colors.White, Colors.White, Colors.White, Colors.White];
        var quad = new CanvasPolygon(null, corners, uv, colours);
        if (canvas.Show([quad, quad with { Blend = CanvasItemMaterial.BlendModeEnum.Sub }], new(320, 224)) != Error.Ok || canvas.Count != 2) throw new InvalidOperationException("A valid polygon list was refused.");
        int refused = 0;
        foreach (var bad in new[] { quad with { Corners = [Vector2.Zero, Vector2.One] }, quad with { Uv = [Vector2.Zero] }, quad with { Colors = [Colors.White] }, quad with { Blend = CanvasItemMaterial.BlendModeEnum.Mul }, quad with { Corners = [new(float.NaN, 0), Vector2.One, Vector2.Zero, Vector2.One] } })
            if (canvas.Show([quad, bad], new(320, 224)) == Error.InvalidData && canvas.Count == 2) refused++;
        if (refused != 5 || canvas.Show([quad], Vector2.Zero) != Error.InvalidParameter || canvas.Count != 2) throw new InvalidOperationException($"Malformed polygons replaced the shown list ({refused} of 5 refused).");
        if (canvas.ToControl(new Vector2(160, 112)) != new Vector2(480, 336)) throw new InvalidOperationException("Virtual pixels do not scale to the control.");
        // Off: plain canvas-item materials of each blend. On: the virtual-pixel sampler of the same blend, one sample per
        // virtual pixel at its integer corner, texels by truncation in texel units.
        if (canvas.MaterialFor(CanvasItemMaterial.BlendModeEnum.Add) is not CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.Add }) throw new InvalidOperationException("The default canvas does not draw through canvas-item materials.");
        canvas.SamplesVirtualPixels = true; int sampled = 0;
        foreach (var (blend, mode) in new[] { (CanvasItemMaterial.BlendModeEnum.Mix, "blend_mix"), (CanvasItemMaterial.BlendModeEnum.Add, "blend_add"), (CanvasItemMaterial.BlendModeEnum.Sub, "blend_sub") })
            if (canvas.MaterialFor(blend) is ShaderMaterial { Shader: { } shader } && shader.Code.Contains("render_mode " + mode + ";") && shader.Code.Contains("floor(virtual_position)") && shader.Code.Contains("floor(uv*vec2(size)")) sampled++;
        if (sampled != 3) throw new InvalidOperationException($"The virtual-pixel sampler is missing for {3 - sampled} blends.");
        canvas.SamplesVirtualPixels = false;
        if (canvas.MaterialFor(CanvasItemMaterial.BlendModeEnum.Mix) is not CanvasItemMaterial) throw new InvalidOperationException("Turning the sampler off kept it.");
        // Alternating blends make one run each (mix, subtract, mix, subtract, mix): five canvas items, created in list order.
        var sub = quad with { Blend = CanvasItemMaterial.BlendModeEnum.Sub };
        if (canvas.Show([quad, sub, sub, quad, sub, quad, quad], new(320, 224)) != Error.Ok) throw new InvalidOperationException("The alternating list was refused.");
        canvas._Draw();
        if (canvas.Runs != 5) throw new InvalidOperationException($"Alternating blends drew as {canvas.Runs} runs, not 5.");
        canvas._ExitTree(); canvas.Free();
        // A consumer may retire its textures after Show but before the deferred canvas draw. The expired textured
        // polygon must disappear, not become an untextured fill or split the surviving polygons' blend run.
        var lifetime = new ScreenPolygonCanvas { Size = new Vector2(960, 672) };
        using var pixels = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); pixels.Fill(Colors.White);
        var expired = ImageTexture.CreateFromImage(pixels);
        var retiring = quad with { Texture = expired, Blend = CanvasItemMaterial.BlendModeEnum.Sub };
        if (lifetime.Show([quad, retiring, quad], new(320, 224)) != Error.Ok) throw new InvalidOperationException("A live textured polygon was refused.");
        expired.Dispose();
        lifetime._Draw();
        if (lifetime.Runs != 1 || lifetime.Count != 3) throw new InvalidOperationException("An expired texture became a fill or changed the surviving blend order.");
        lifetime.SamplesVirtualPixels = true; lifetime._Draw();
        if (lifetime.Runs != 1) throw new InvalidOperationException("The virtual-pixel sampler kept an expired textured run.");
        if (lifetime.Show([quad, retiring], new(320, 224)) != Error.InvalidData || lifetime.Count != 3) throw new InvalidOperationException("An already-disposed texture replaced the accepted list.");
        if (lifetime.Show([quad], new(320, 224)) != Error.Ok) throw new InvalidOperationException("Retiring a texture prevented a later valid frame.");
        lifetime._Draw(); lifetime._ExitTree(); lifetime.Free();
        // Coverage by integer points: a 16 x 16 quad's two triangles cover its 256 pixels once each (the shared diagonal goes
        // to one side), a neighbouring quad none of them; a sloped edge takes the pixels whose integer point is inside, whole;
        // a point on a top or left edge is inside, on a bottom or right edge outside; a triangle without area covers nothing.
        int Count(Vector2 a, Vector2 b, Vector2 c) { int n = 0; foreach (var (_, x0, x1) in ScreenPolygonCanvas.Spans(a, b, c)) n += x1 - x0 + 1; return n; }
        int quadPixels = Count(corners[0], corners[1], corners[2]) + Count(corners[1], corners[3], corners[2]);
        int shared = 0;
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) if (ScreenPolygonCanvas.Covers(corners[0], corners[1], corners[2], x, y) && ScreenPolygonCanvas.Covers(corners[1], corners[3], corners[2], x, y)) shared++;
        bool neighbour = false;
        for (int y = 0; y < 17; y++) for (int x = 0; x < 33; x++) if (ScreenPolygonCanvas.Covers(new(16, 0), new(32, 0), new(16, 16), x, y) && (ScreenPolygonCanvas.Covers(corners[0], corners[1], corners[2], x, y) || ScreenPolygonCanvas.Covers(corners[1], corners[3], corners[2], x, y))) neighbour = true;
        // (0,0)-(8,0)-(0,4): rows 0..3 cover x <= 8 - 2y exclusive of the sloped right edge: 8, 6, 4, 2 pixels.
        int sloped = Count(new(0, 0), new(8, 0), new(0, 4));
        bool edges = ScreenPolygonCanvas.Covers(new(0, 0), new(8, 0), new(0, 4), 0, 0) && !ScreenPolygonCanvas.Covers(new(0, 0), new(8, 0), new(0, 4), 8, 0) && !ScreenPolygonCanvas.Covers(new(0, 0), new(8, 0), new(0, 4), 0, 4);
        if (quadPixels != 256 || shared != 0 || neighbour || sloped != 20 || !edges || Count(new(0, 0), new(8, 8), new(16, 16)) != 0)
            throw new InvalidOperationException($"Virtual-pixel coverage differs from the integer-point rule (quad {quadPixels}, shared {shared}, neighbour {neighbour}, sloped {sloped}, edges {edges}).");
        GD.Print("WOL_SCREEN_POLYGON_CANVAS_CONTRACTS_PASS shown=2 refused=5 scaled=1 sampled=3 covered=256 sloped=20 runs=5 expired_between_show_draw=1 disposed_show_refused=1");
    }
}
