using Godot;
using System;
using System.Text.RegularExpressions;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private Vector2I _affineGrid;
    private readonly System.Collections.Generic.HashSet<MeshInstance3D> _affineViews = new();
    private static readonly StringName AffineParameter = "wol_affine";

    /// <summary>The picture's pixel grid the PlayStation texture addressing works on (<see cref="SetAffineTextures"/>), or zero
    /// (off: textures follow the renderer's perspective-correct interpolation, sampled at each pixel's centre).</summary>
    public Vector2I AffineTextureGrid => _affineGrid;

    /// <summary>
    /// PlayStation texture addressing for the scene's model and screen-polygon materials: the GPU draws a textured polygon
    /// affinely in screen space (no perspective correction) at the console's own resolution, one texel per frame pixel. With a
    /// <paramref name="grid"/> of W x H pixels (the console's frame, spanning the whole picture: normalized device x -1..1 left
    /// to right, y -1..1 down the shown picture) a textured surface's texture coordinate is interpolated linearly on the screen
    /// within each triangle (a quad as its two triangles), taken where that interpolation stands at the centre of the grid
    /// pixel the fragment lies in, and truncated to the texel in texel units (texel u of a texture of size s spans u / s up to
    /// (u + 1) / s; a 1/1024 texel bias keeps exact coordinates on their texel): every fragment of a grid pixel shows the
    /// same texel whatever the picture's resolution. The corners stand on the grid as the GTE puts them: each corner's frame
    /// position (x right, y down) is truncated to whole grid pixels before the triangle is drawn (depth unchanged), so the
    /// triangle and its texture plane are the console's.
    /// It applies to the model views' unshaded standard surfaces, their vertex-lit and depth-cued surfaces (all drawn through
    /// the ordering override, by the depth test where not ordered) and to the screen polygons (<see cref="ShowScreenPolygons"/>);
    /// billboards, multi-pass materials and lit standard materials outside display space keep the renderer's interpolation.
    /// Zero turns it off. InvalidParameter for a negative or one-sided grid.
    /// </summary>
    public Error SetAffineTextures(Vector2I grid)
    {
        if (grid.X < 0 || grid.Y < 0 || (grid.X == 0) != (grid.Y == 0)) return Error.InvalidParameter;
        if (grid == _affineGrid) return Error.Ok;
        _affineGrid = grid;
        PresentOrderingTable();
        foreach (var (_, display) in _screenPolygons) foreach (var (instance, _) in display.Parts) instance.SetInstanceShaderParameter(AffineParameter, AffineValue);
        return Error.Ok;
    }

    /// <summary>The instance value the shaders read: (grid width, grid height, 0, 0); zero is off.</summary>
    private Vector4 AffineValue => new(_affineGrid.X, _affineGrid.Y, 0, 0);

    private static readonly Regex TextureOfUv = new(@"texture\s*\(\s*(\w+)\s*,\s*UV\s*\)", RegexOptions.CultureInvariant);
    private static readonly Regex UvWord = new(@"\bUV\b", RegexOptions.CultureInvariant);
    private static readonly Regex WritesPosition = new(@"\bPOSITION\s*=", RegexOptions.CultureInvariant);

    /// <summary>
    /// A spatial shader's code with the PlayStation texture addressing (<see cref="SetAffineTextures"/>), switched by the instance
    /// uniform wol_affine (grid width, grid height; zero off). The vertex stage ends by handing on its texture coordinate and
    /// clip position multiplied by the clip w, and w itself: the renderer's perspective-correct interpolation of those, divided
    /// by the interpolated w, is the screen-linear (affine) interpolation of the coordinate and of the normalized device
    /// position. The fragment stage moves the affine coordinate to the centre of its grid pixel along its screen
    /// derivatives (solved through the derivatives of the grid position, so any picture orientation and scale holds) and
    /// truncates it to a texel of the sampler that reads UV, read at level 0; every other UV the fragment reads becomes that
    /// coordinate. Off, the code reads as it did. Code without a texture read of UV is returned unchanged.
    /// </summary>
    internal static string WithAffineTextures(string code)
    {
        if (code.Contains("wol_affine_uv", StringComparison.Ordinal)) return code;
        int fragment = code.IndexOf("void fragment()", StringComparison.Ordinal);
        if (fragment >= 0)
        {
            int fragmentOpen = code.IndexOf('{', fragment), fragmentClose = BodyEnd(code, fragmentOpen);
            string body = code.Substring(fragmentOpen + 1, fragmentClose - fragmentOpen - 1);
            var sampled = TextureOfUv.Match(body);
            if (sampled.Success)
            {
                // The grid pixel's centre is the same point whichever way the grid's rows run, so the fragment needs no
                // orientation.
                string prelude = $$"""

                        vec2 wol_uv = UV;
                        {
                            vec2 wol_s = wol_affine_uv.xy / wol_affine_uv.z;
                            vec2 wol_g = (wol_affine_xy / wol_affine_uv.z + 1.0) * 0.5 * wol_affine.xy;
                            vec2 wol_gx = dFdx(wol_g), wol_gy = dFdy(wol_g), wol_sx = dFdx(wol_s), wol_sy = dFdy(wol_s);
                            if (wol_affine.x > 0.0) {
                                float wol_det = wol_gx.x * wol_gy.y - wol_gy.x * wol_gx.y;
                                vec2 wol_to = floor(wol_g) + 0.5 - wol_g;
                                if (wol_det != 0.0) {
                                    vec2 wol_k = vec2(wol_to.x * wol_gy.y - wol_gy.x * wol_to.y, wol_gx.x * wol_to.y - wol_to.x * wol_gx.y) / wol_det;
                                    wol_s += wol_sx * wol_k.x + wol_sy * wol_k.y;
                                }
                                vec2 wol_size = vec2(textureSize({{sampled.Groups[1].Value}}, 0));
                                wol_uv = (floor(wol_s * wol_size + 1.0 / 1024.0) + 0.5) / wol_size;
                            }
                        }

                    """;
                // Each texture read of UV reads the addressed texel at level 0 (no mipmap chosen from the truncated coordinate's
                // steps); off, the read is the shader's own. Every other UV the fragment reads is the addressed coordinate (UV
                // itself when off).
                body = TextureOfUv.Replace(body, read => $"(wol_affine.x > 0.0 ? textureLod({read.Groups[1].Value}, wol_uv, 0.0) : texture({read.Groups[1].Value}, wol_own_uv))");
                body = UvWord.Replace(body, "wol_uv").Replace("wol_own_uv", "UV", StringComparison.Ordinal);
                code = code.Substring(0, fragmentOpen + 1) + prelude + body + code.Substring(fragmentClose);
            }
        }
        // The vertex stage's hand-over, at the end of vertex() (one is added when the shader has none): the corner moved onto the
        // grid as the GTE puts it (its frame position truncated, rows counted down the shown picture: NDC y points down where the
        // projection flips y, Compatibility's render target and Vulkan), then the hand-over.
        int vertex = code.IndexOf("void vertex()", StringComparison.Ordinal);
        string clip = vertex >= 0 && WritesPosition.IsMatch(code.Substring(vertex, BodyEnd(code, code.IndexOf('{', vertex)) - vertex)) ? "POSITION" : "PROJECTION_MATRIX * (MODELVIEW_MATRIX * vec4(VERTEX, 1.0))";
        string handOver = $$"""

                {
                    vec4 wol_clip = {{clip}};
                    if (wol_affine.x > 0.0 && wol_clip.w > 0.0) {
                        float wol_down = PROJECTION_MATRIX[1][1] < 0.0 ? 1.0 : -1.0;
                        vec2 wol_at = (vec2(wol_clip.x, wol_clip.y * wol_down) / wol_clip.w + 1.0) * 0.5 * wol_affine.xy;
                        wol_at = floor(wol_at + 1.0 / 256.0) / wol_affine.xy * 2.0 - 1.0;
                        wol_clip.xy = vec2(wol_at.x, wol_at.y * wol_down) * wol_clip.w;
                    }
                    POSITION = wol_clip;
                    wol_affine_uv = vec4(UV * wol_clip.w, wol_clip.w, 0.0);
                    wol_affine_xy = wol_clip.xy;
                }

            """;
        if (vertex < 0) code += "\nvoid vertex() {" + handOver + "}\n";
        else { int end = BodyEnd(code, code.IndexOf('{', vertex)); code = code.Insert(end, handOver); }
        int renderMode = code.IndexOf("render_mode", StringComparison.Ordinal);
        int at = renderMode >= 0 ? code.IndexOf(';', renderMode) + 1 : code.IndexOf('\n') + 1;
        return code.Insert(at, "\ninstance uniform vec4 wol_affine = vec4(0.0);\nvarying vec4 wol_affine_uv;\nvarying vec2 wol_affine_xy;\n");
    }

    /// <summary>The index of the brace that closes the body opened at <paramref name="open"/>.</summary>
    private static int BodyEnd(string code, int open)
    {
        int depth = 0;
        for (int at = open; at < code.Length; at++)
        {
            if (code[at] == '{') depth++;
            else if (code[at] == '}' && --depth == 0) return at;
        }
        throw new InvalidOperationException("A shader function has no end.");
    }
}
