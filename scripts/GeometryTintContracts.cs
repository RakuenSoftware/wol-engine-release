using System;
using Godot;
using Wol.Engine.World;

/// <summary>Geometry tint targets: toward black the material colour scales; toward grey each texel of a textured
/// material moves toward the mean of its own channels in integer channel levels, in a private texture copy, while
/// untextured materials keep their colour and the original texture stays untouched. Rendered (texture contents are read back); skipped headless by its caller.</summary>
public static class GeometryTintContracts
{
    /// <summary>Backgrounds toward grey: a textured (panorama) layer per texel in 8-bit integers in its shader, a
    /// gradient's band colours on the CPU. Rendered.</summary>
    public static async System.Threading.Tasks.Task RunBackgrounds(Node host)
    {
        var viewport = new SubViewport { Size = new(64, 64), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; host.AddChild(viewport);
        try
        {
            var field = new FieldScene(); viewport.AddChild(field); field.SetPhysicsProcess(false);
            using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8); image.Fill(new Color(1, 0, 1)); var sky = ImageTexture.CreateFromImage(image);
            using var document = Json.ParseString("""{"schema":1,"models":[],"objects":[],"walkmeshes":[],"background_layers":[{"mode":"panorama","texture":"sky","reference_size":[64,64],"pixel_size":[64,64],"distance":64,"height":0,"fill_background":true},{"mode":"gradient","reference_size":[64,64],"distance":64,"height":0,"horizon":200,"colors":[[1,0,0],[0,0,1],[0,1,0]],"priority":-127}]}""").AsGodotDictionary();
            using var textures = new Godot.Collections.Dictionary { ["sky"] = sky };
            if (field.LoadField(document, textures) != Error.Ok || field.PrepareGeometryTint(0) != Error.Ok) throw new InvalidOperationException("Cannot load the background fixture.");
            field.Camera.Current = true;
            if (field.SetGeometryTint(16, 0, GeometryTintTarget.Grey, 256) != Error.Ok) throw new InvalidOperationException("Cannot tint the backgrounds.");
            var gradient = field.BackgroundLayers[1].Material; var top = gradient.GetShaderParameter("top_color").AsColor();
            if (Math.Round(top.R * 255) != 170 || Math.Round(top.G * 255) != 43 || (bool)gradient.GetShaderParameter("geometry_tint_grey")) throw new InvalidOperationException("A gradient band colour was not transformed on the CPU: " + top);
            // Draw only the panorama: (255,0,255) keeping half has grey 170 -> (213,85,213).
            field.BackgroundLayers[1].Material.SetShaderParameter("geometry_tint_gain", 1f); gradient.RenderPriority = -128; field.BackgroundLayers[0].Material.RenderPriority = 0;
            await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame); await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var drawn = viewport.GetTexture().GetImage(); var pixel = drawn.GetPixel(32, 32);
            if (Math.Abs(pixel.R8 - 213) > 1 || Math.Abs(pixel.G8 - 85) > 1 || Math.Abs(pixel.B8 - 213) > 1) throw new InvalidOperationException("A textured background was not desaturated in bytes: " + pixel);
            if (field.SetGeometryTint(0, 0, GeometryTintTarget.Grey, 256) != Error.Ok || Math.Round(gradient.GetShaderParameter("top_color").AsColor().G * 255) != 0) throw new InvalidOperationException("A cleared tint kept the gradient colours.");
            GD.Print("WOL_GEOMETRY_TINT_BACKGROUND_CONTRACTS_PASS textured_bytes=1 gradient_bands=1 restored=1");
        }
        finally { viewport.QueueFree(); }
    }

    /// <summary>A per-channel target with offsets (GeometryTintOffset): integer arithmetic per base, the clamp, black
    /// ignoring offsets, untextured material colours following the weight in the colour's units while textured ones keep
    /// theirs, texels in packed levels (the 16-bit target read, the borrow, black kept from the transparent word, the grey
    /// target as the mean base), invalid offsets rejected, and a cleared offset restoring the target's colours. Headless.</summary>
    public static void RunOffsets(Node host)
    {
        // (200, 100, 30) with offsets (+16, -8, 0), keeping 16/32: own -> t = (216, 92, 30) -> (208, 96, 30); half -> t = (116, 42, 15)
        // -> (158, 71, 22); quarter -> t = (66, 17, 7) -> (133, 58, 18); mean 110 -> t = (126, 102, 110) -> (163, 101, 70); black -> (100, 50, 15).
        (int, int, int) Of(GeometryTintBase b) { var o = new GeometryTintOffset(b, 16, -8, 0); return (o.Apply(200, 100, 30, 0, 16), o.Apply(200, 100, 30, 1, 16), o.Apply(200, 100, 30, 2, 16)); }
        if (Of(GeometryTintBase.Own) != (208, 96, 30) || Of(GeometryTintBase.Half) != (158, 71, 22) || Of(GeometryTintBase.Quarter) != (133, 58, 18) || Of(GeometryTintBase.Mean) != (163, 101, 70) || Of(GeometryTintBase.Black) != (100, 50, 15))
            throw new InvalidOperationException($"Offset targets differ: {Of(GeometryTintBase.Own)} {Of(GeometryTintBase.Half)} {Of(GeometryTintBase.Quarter)} {Of(GeometryTintBase.Mean)} {Of(GeometryTintBase.Black)}");
        // The clamp: (250 + 64) kept 0 -> 255; (5 - 64) kept 0 -> 0; a ceiling below 255 caps.
        var bright = new GeometryTintOffset(GeometryTintBase.Own, 64, -64, 0, 128, 255);
        if (bright.Apply(250, 5, 0, 0, 0) != 255 || bright.Apply(250, 5, 0, 1, 0) != 0 || new GeometryTintOffset(GeometryTintBase.Own, 64, 0, 0, 128, 200).Apply(180, 0, 0, 0, 0) != 200) throw new InvalidOperationException("Offset clamps differ.");
        // Truncation toward zero of the kept difference: t = 10 + 3 = 13 from 10 keeping 1/32: 13 + trunc(-3 / 32) = 13.
        if (new GeometryTintOffset(GeometryTintBase.Own, 3, 0, 0).Apply(10, 0, 0, 0, 1) != 13) throw new InvalidOperationException("The kept step is not truncated toward zero.");
        // Texels in 32 packed levels (retail cases of a 15-bit palette transform): (11, 27, 9) toward its mean 15 with red -6,
        // keeping 17/32 -> t = (9, 15, 15) -> (10, 21, 11); (0, 1, 0) toward a quarter with blue +26 keeping 0 -> (0, 0, 26);
        // (1, 0, 0) toward itself with (+7, -30, -35) keeping 24 -> t = (8, 0, 29) (blue -35 wraps in the 16-bit word) ->
        // red 8 - 6 = 2 (borrow), green 0 | 1, blue 29 - 22 masked = 7 -> (2, 1, 7); black keeping 1/32 of (1, 0, 0) -> 0, kept
        // from the transparent word as (1, 0, 0).
        byte E(int level) => (byte)(level * 255 / 31);
        (int, int, int) Texel(int r, int g, int b, int keep, GeometryTintBase baseColor, int or, int og, int ob)
        {
            byte[] source = [E(r), E(g), E(b), 255]; var result = new byte[4];
            GeometryTint.Retarget(source, result, keep, 32, true, baseColor, or, og, ob);
            return ((result[0] * 31 + 127) / 255, (result[1] * 31 + 127) / 255, (result[2] * 31 + 127) / 255);
        }
        if (Texel(11, 27, 9, 17, GeometryTintBase.Mean, -6, 0, 0) != (10, 21, 11) || Texel(0, 1, 0, 0, GeometryTintBase.Quarter, 0, 0, 26) != (0, 0, 26)
            || Texel(1, 0, 0, 24, GeometryTintBase.Own, 7, -30, -35) != (2, 1, 7) || Texel(1, 0, 0, 1, GeometryTintBase.Black, -6, 27, -7) != (1, 0, 0))
            throw new InvalidOperationException($"Texel offset targets differ: {Texel(11, 27, 9, 17, GeometryTintBase.Mean, -6, 0, 0)} {Texel(0, 1, 0, 0, GeometryTintBase.Quarter, 0, 0, 26)} {Texel(1, 0, 0, 24, GeometryTintBase.Own, 7, -30, -35)} {Texel(1, 0, 0, 1, GeometryTintBase.Black, -6, 27, -7)}");
        byte[] grey = [E(31), 0, 0, 255], viaMean = new byte[4], viaGrey = new byte[4];
        GeometryTint.Retarget(grey, viaMean, 16, 32, true, GeometryTintBase.Mean, 0, 0, 0); GeometryTint.Desaturate(grey, viaGrey, 16, 32, true);
        if (!viaMean.AsSpan().SequenceEqual(viaGrey)) throw new InvalidOperationException("The grey target is not the mean base without offsets.");
        // Materials: a colour (128, 64, 32)/128 (unit 128) half with offset (+8, +8, +8) at weight 32 (keep 0) -> (72, 40, 24)/128;
        // a textured material keeps its colour (its texels take the offset).
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            var material = new StandardMaterial3D { AlbedoColor = new Color(1, .5f, .25f) };
            using (var document = Json.ParseString("{\"schema\":1,\"models\":[],\"objects\":[],\"walkmeshes\":[]}").AsGodotDictionary())
            using (var textures = new Godot.Collections.Dictionary())
                if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("Cannot load the offset fixture.");
            using var picture = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); picture.SetPixel(0, 0, new Color(1, 0, 0));
            var textured = new StandardMaterial3D { AlbedoColor = new Color(.5f, .5f, .5f), AlbedoTexture = ImageTexture.CreateFromImage(picture) };
            var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, new BoxMesh().GetMeshArrays()); mesh.SurfaceSetMaterial(0, material);
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, new BoxMesh().GetMeshArrays()); mesh.SurfaceSetMaterial(1, textured);
            field.ModelMeshes.Add(mesh);
            if (field.PrepareGeometryTint(1) != Error.Ok) throw new InvalidOperationException("Cannot prepare the offset fixture's tint.");
            if (field.SetGeometryTintOffset(new GeometryTintOffset(GeometryTintBase.Half, 8, 8, 8, 0)) != Error.InvalidParameter) throw new InvalidOperationException("An offset with no unit was accepted.");
            if (field.SetGeometryTintOffset(new GeometryTintOffset(GeometryTintBase.Half, 8, 8, 8, 128)) != Error.Ok || field.SetGeometryTint(32, 0) != Error.Ok) throw new InvalidOperationException("Cannot set the tint offset.");
            var tinted = TintedColor(field);
            if (Math.Round(tinted.R * 128) != 72 || Math.Round(tinted.G * 128) != 40 || Math.Round(tinted.B * 128) != 24) throw new InvalidOperationException("A material colour did not take its offset target: " + tinted);
            if (textured.AlbedoColor != new Color(.5f, .5f, .5f)) throw new InvalidOperationException("A textured material's colour took the offset: " + textured.AlbedoColor);
            if (field.SetGeometryTintOffset(null) != Error.Ok || TintedColor(field).R != 0) throw new InvalidOperationException("A cleared offset did not return to the target's colour (black at full weight).");
        }
        finally { field.QueueFree(); }
        // Prepared without untextured materials: an untextured material keeps its colour under an offset and toward black,
        // while a textured one is still tinted (its texels).
        var palettesOnly = new FieldScene(); host.AddChild(palettesOnly); palettesOnly.SetPhysicsProcess(false);
        try
        {
            using (var document = Json.ParseString("{\"schema\":1,\"models\":[],\"objects\":[],\"walkmeshes\":[]}").AsGodotDictionary())
            using (var textures = new Godot.Collections.Dictionary())
                if (palettesOnly.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("Cannot load the untextured fixture.");
            var plain = new StandardMaterial3D { AlbedoColor = new Color(1, .5f, .25f) };
            var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, new BoxMesh().GetMeshArrays()); mesh.SurfaceSetMaterial(0, plain);
            palettesOnly.ModelMeshes.Add(mesh);
            if (palettesOnly.PrepareGeometryTint(1, untextured: false) != Error.Ok) throw new InvalidOperationException("Cannot prepare a palettes-only tint.");
            if (palettesOnly.SetGeometryTintOffset(new GeometryTintOffset(GeometryTintBase.Half, 8, 8, 8, 128)) != Error.Ok || palettesOnly.SetGeometryTint(32, 0) != Error.Ok
                || plain.AlbedoColor != new Color(1, .5f, .25f)) throw new InvalidOperationException("An untextured material left out of the tint took the offset: " + plain.AlbedoColor);
            if (palettesOnly.SetGeometryTintOffset(null) != Error.Ok || palettesOnly.SetGeometryTint(32, 0, GeometryTintTarget.Black, 256) != Error.Ok || plain.AlbedoColor != new Color(1, .5f, .25f))
                throw new InvalidOperationException("An untextured material left out of the tint went toward black: " + plain.AlbedoColor);
        }
        finally { palettesOnly.QueueFree(); }
        GD.Print("WOL_GEOMETRY_TINT_OFFSET_CONTRACTS_PASS bases=5 clamp=1 truncation=1 materials=1 textured_kept=1 texels=4 grey_is_mean=1 rejected=1 cleared=1 untextured_left_out=1");
    }

    private static Color TintedColor(FieldScene field)
    {
        foreach (var model in field.ModelMeshes)
            for (int surface = 0; surface < model.GetSurfaceCount(); surface++)
                if (model.SurfaceGetMaterial(surface) is StandardMaterial3D material) return material.AlbedoColor;
        throw new InvalidOperationException("The offset fixture has no material.");
    }

    public static void Run(Node host)
    {
        // Per-texel arithmetic in 32 levels (8-bit values are level * 255 / 31): (31,0,0) keeps half -> grey 10,
        // 10 + 21 / 2 = 20, 10 - 5 = 5; (0,2,2) has grey 1 and a red step of floor(-0.5) = -1 -> (0,1,1); keep 0 -> grey.
        byte E(int level) => (byte)(level * 255 / 31);
        byte[] source = [E(31), 0, 0, 255, 0, E(2), E(2), 255, E(31), 0, 0, 0];
        var target = new byte[source.Length];
        GeometryTint.Desaturate(source, target, 16, 32);
        if (!target.AsSpan().SequenceEqual(new byte[] { E(20), E(5), E(5), 255, 0, E(1), E(1), 255, E(31), 0, 0, 0 })) throw new InvalidOperationException("Desaturation levels differ: " + string.Join(",", target));
        GeometryTint.Desaturate(source, target, 0, 32);
        if (target[0] != E(10) || target[1] != E(10) || target[2] != E(10)) throw new InvalidOperationException("A full desaturation is not the grey.");
        GeometryTint.Desaturate(source, target, 32, 256);
        if (!target.AsSpan().SequenceEqual(source)) throw new InvalidOperationException("A kept colour changed.");
        // Packed borrow: (0,4,8) keeping half has grey 4 and a red step of -2; red's borrow sets green's lowest bit -> (2,5,6).
        byte[] packed = [0, E(4), E(8), 255]; var packedResult = new byte[4];
        GeometryTint.Desaturate(packed, packedResult, 16, 32, true);
        if (!packedResult.AsSpan().SequenceEqual(new byte[] { E(2), E(5), E(6), 255 })) throw new InvalidOperationException("A packed borrow differs: " + string.Join(",", packedResult));
        GeometryTint.Desaturate(packed, packedResult, 16, 32, false);
        if (packedResult[1] != E(4)) throw new InvalidOperationException("An unpacked step borrowed.");
        // Background colours: 8-bit, step truncated toward zero: (0,1,2) keeping half -> grey 1, (1,1,1); (255,0,0) -> (170,43,43).
        var background = GeometryTint.DesaturateColor(new Color(1, 0, 0), 16);
        if (Math.Round(background.R * 255) != 170 || Math.Round(background.G * 255) != 43 || Math.Round(background.B * 255) != 43) throw new InvalidOperationException("A background colour differs: " + background);
        using var picture = Image.CreateEmpty(2, 1, false, Image.Format.Rgba8); picture.SetPixel(0, 0, new Color(1, 0, 0)); picture.SetPixel(1, 0, new Color(0, 0, 1, 0));
        var texture = ImageTexture.CreateFromImage(picture);
        var textured = new StandardMaterial3D { AlbedoTexture = texture }; var plain = new StandardMaterial3D { AlbedoColor = new Color(1, .5f, .25f) };
        var tint = new GeometryTint([(textured, Colors.White), (plain, plain.AlbedoColor)], []);
        tint.Begin(32, 0, 0, GeometryTintTarget.Grey, 256);
        if (textured.AlbedoTexture == texture || plain.AlbedoColor != new Color(1, .5f, .25f)) throw new InvalidOperationException("A grey tint did not use a private texture or changed an untextured colour.");
        using (var drawn = textured.AlbedoTexture.GetImage())
        {
            var red = drawn.GetPixel(0, 0); var clear = drawn.GetPixel(1, 0);
            if (Math.Abs(red.R - 85 / 255f) > .002f || Math.Abs(red.G - red.R) > .002f || Math.Abs(red.B - red.R) > .002f || clear.A != 0 || clear.B != 1) throw new InvalidOperationException($"Grey texels differ: {red} {clear}.");
        }
        using (var original = texture.GetImage()) if (original.GetPixel(0, 0) != new Color(1, 0, 0)) throw new InvalidOperationException("The shared texture changed.");
        // Ramp back over 4 ticks: half way the weight is 16; at the end the original texture returns.
        tint.Begin(0, 4, 10, GeometryTintTarget.Grey, 256); tint.Advance(11);
        if (tint.Weight != 16) throw new InvalidOperationException("The grey ramp lost its integer clock: " + tint.Weight);
        tint.Advance(13); if (tint.Weight != 0 || textured.AlbedoTexture != texture) throw new InvalidOperationException("A cleared grey tint kept its private texture.");
        // The target switches at once and keeps the weight: toward black scales the material colours instead.
        tint.Begin(16, 0, 20, GeometryTintTarget.Black, 256);
        if (textured.AlbedoTexture != texture || plain.AlbedoColor != new Color(.5f, .25f, .125f)) throw new InvalidOperationException("A black tint did not scale the colours.");
        // Toward the colour itself nothing changes, but the weight keeps its clock for the next target.
        tint.Begin(0, 8, 30, GeometryTintTarget.Own, 256);
        if (textured.AlbedoTexture != texture || plain.AlbedoColor != new Color(1, .5f, .25f) || tint.Weight != 14) throw new InvalidOperationException("A tint toward the colour itself changed the colours or lost the clock: " + tint.Weight);
        GD.Print("WOL_GEOMETRY_TINT_GREY_CONTRACTS_PASS levels=1 floor_step=1 private_texture=1 untextured_kept=1 ramp=1 black=1 own=1 packed_borrow=1 background_bytes=1");
    }
}
