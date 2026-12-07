using Godot;
using System;
using System.Runtime.InteropServices;

namespace Wol.Engine.Display;

/// <summary>How one 2D texture is enlarged at load time.</summary>
public readonly record struct TextureScaling(int Factor, bool Smooth)
{
    public static readonly TextureScaling Original = new(1, false);
    public bool Enlarges => Factor > 1;
    /// <summary>A new image at this scaling; the caller owns it.</summary>
    public Image Apply(Image source) => Smooth ? PixelArtScaler.ScaleSmooth(source, Factor) : PixelArtScaler.Scale(source, Factor);
    /// <summary>RGBA8 texels at this scaling (no Godot object: safe on worker threads); the same texels <see cref="Apply"/>
    /// makes. Returns <paramref name="rgba"/> itself when nothing enlarges.</summary>
    public byte[] ApplyRgba(byte[] rgba, int width, int height, out int scaledWidth, out int scaledHeight) => PixelArtScaler.ScaleRgba(rgba, width, height, Factor, Smooth, out scaledWidth, out scaledHeight);
}

/// <summary>
/// Load-time enlargement of original 2D pixel art (sprites, interface tiles, portraits, fonts).
/// Drawing code keeps logical sizes; only the sampled texture gains resolution.
/// </summary>
public static class PixelArtScaler
{
    /// <summary>Uploads an engine-neutral decoded plane into the current host's image representation.</summary>
    public static Image FromRaster(Imaging.RasterImage source) => Image.CreateFromData(source.Width, source.Height, false,
        source.Format == Imaging.RasterFormat.Rgba8 ? Image.Format.Rgba8 : Image.Format.L8, source.Pixels);

    /// <summary>Decodes an image-cache PNG into a portable pixel plane; no native object escapes the codec.</summary>
    public static Imaging.RasterImage DecodePng(byte[] png)
    {
        using var image = new Image();
        if (image.LoadPngFromBuffer(png) != Error.Ok) throw new System.IO.InvalidDataException("The cached image could not be read.");
        var format = image.GetFormat() == Image.Format.L8 ? Imaging.RasterFormat.Luminance8 : Imaging.RasterFormat.Rgba8;
        if (format == Imaging.RasterFormat.Rgba8) image.Convert(Image.Format.Rgba8);
        return new(image.GetWidth(), image.GetHeight(), format, image.GetData());
    }

    /// <summary>Encodes a portable plane for the load-time image cache.</summary>
    public static byte[] EncodePng(Imaging.RasterImage source)
    {
        using var image = FromRaster(source);
        return image.SavePngToBuffer();
    }

    public static readonly int[] Factors = [1, 2, 4, 8];
    public static bool IsFactor(int factor) => factor is 1 or 2 or 4 or 8;
    public static int ValidFactor(int factor, int fallback) => IsFactor(factor) ? factor : fallback;

    /// <summary>
    /// Crisp enlargement: Scale2x (EPX) applied once per doubling, i.e. AdvMAME2x/4x/8x.
    /// Edges between distinct colours are reshaped along diagonals; no new colours are
    /// introduced, so palettes, transparency keys and outlines stay exact.
    /// </summary>
    public static Image Scale(Image source, int factor)
    {
        if (!IsFactor(factor)) throw new ArgumentOutOfRangeException(nameof(factor), "Scale factors are 1, 2, 4 or 8.");
        if (source.IsEmpty()) throw new ArgumentException("Cannot scale an empty image.", nameof(source));
        int width = source.GetWidth(), height = source.GetHeight();
        uint[] pixels = Crisp(Pixels(source), ref width, ref height, factor);
        return FromPixels(pixels, width, height);
    }

    private static uint[] Crisp(uint[] pixels, ref int width, ref int height, int factor)
    {
        for (int step = factor; step > 1; step /= 2)
        {
            pixels = Scale2x(pixels, width, height);
            width *= 2; height *= 2;
        }
        return pixels;
    }

    /// <summary>
    /// <see cref="Scale"/> (or <see cref="ScaleSmooth"/>) over RGBA8 texels instead of an image: Godot-free, so texture
    /// decoding can enlarge on worker threads and hand the main thread finished texels. Returns <paramref name="rgba"/>
    /// itself at factor 1.
    /// </summary>
    public static byte[] ScaleRgba(byte[] rgba, int width, int height, int factor, bool smooth, out int scaledWidth, out int scaledHeight)
    {
        if (!IsFactor(factor)) throw new ArgumentOutOfRangeException(nameof(factor), "Scale factors are 1, 2, 4 or 8.");
        if (width <= 0 || height <= 0 || rgba.Length != width * height * 4) throw new ArgumentException("RGBA8 texels do not match the size.", nameof(rgba));
        scaledWidth = width; scaledHeight = height;
        if (factor == 1) return rgba;
        uint[] pixels = MemoryMarshal.Cast<byte, uint>(rgba.AsSpan()).ToArray();
        if (smooth) { pixels = Contour(pixels, width, height, factor); scaledWidth = width * factor; scaledHeight = height * factor; }
        else pixels = Crisp(pixels, ref scaledWidth, ref scaledHeight, factor);
        return MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
    }

    /// <summary>
    /// Smooth enlargement for text and line art. Glyph coverage is treated as a bilinear field
    /// over source pixel centres and thresholded at one half, with analytic anti-aliasing from
    /// the field's gradient. One-pixel strokes keep their weight while diagonals and corners
    /// become smooth. Colour comes from the nearest covering source pixel, so multi-colour
    /// labels (ink plus outline) keep their exact palette.
    /// </summary>
    public static Image ScaleSmooth(Image source, int factor)
    {
        if (!IsFactor(factor)) throw new ArgumentOutOfRangeException(nameof(factor), "Scale factors are 1, 2, 4 or 8.");
        if (factor == 1) return Scale(source, 1);
        if (source.IsEmpty()) throw new ArgumentException("Cannot scale an empty image.", nameof(source));
        int width = source.GetWidth(), height = source.GetHeight();
        return FromPixels(Contour(Pixels(source), width, height, factor), width * factor, height * factor);
    }

    internal static uint[] Contour(uint[] source, int width, int height, int factor)
    {
        var covered = new float[source.Length];
        for (int i = 0; i < source.Length; i++) covered[i] = source[i] >> 24 >= 128 ? 1 : 0;
        int outWidth = width * factor, outHeight = height * factor;
        var output = new uint[outWidth * outHeight];
        float half = .5f / factor;
        for (int y = 0; y < outHeight; y++)
        {
            float v = (y + .5f) / factor - .5f;
            for (int x = 0; x < outWidth; x++)
            {
                float u = (x + .5f) / factor - .5f;
                float field = Field(covered, width, height, u, v);
                float gx = Field(covered, width, height, u + half, v) - Field(covered, width, height, u - half, v);
                float gy = Field(covered, width, height, u, v + half) - Field(covered, width, height, u, v - half);
                float gradient = MathF.Sqrt(gx * gx + gy * gy);
                float alpha = gradient < 1e-6f ? (field >= .5f ? 1 : 0) : Math.Clamp(.5f + (field - .5f) / gradient, 0, 1);
                if (alpha <= 0) continue;
                uint colour = NearestCovered(source, covered, width, height, u, v);
                if (colour == 0) continue;
                uint scaledAlpha = (uint)MathF.Round(alpha * (colour >> 24));
                output[y * outWidth + x] = colour & 0x00ffffff | scaledAlpha << 24;
            }
        }
        return output;
    }

    private static float Field(float[] covered, int width, int height, float u, float v)
    {
        int x0 = (int)MathF.Floor(u), y0 = (int)MathF.Floor(v); float fx = u - x0, fy = v - y0;
        return Covered(covered, width, height, x0, y0) * (1 - fx) * (1 - fy) + Covered(covered, width, height, x0 + 1, y0) * fx * (1 - fy)
            + Covered(covered, width, height, x0, y0 + 1) * (1 - fx) * fy + Covered(covered, width, height, x0 + 1, y0 + 1) * fx * fy;
    }

    private static float Covered(float[] covered, int width, int height, int x, int y) =>
        covered[Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)];

    // The covering corner with the greatest bilinear weight, else the closest covered pixel nearby.
    private static uint NearestCovered(uint[] source, float[] covered, int width, int height, float u, float v)
    {
        int x0 = (int)MathF.Floor(u), y0 = (int)MathF.Floor(v); float fx = u - x0, fy = v - y0;
        uint best = 0; float weight = -1;
        Consider(x0, y0, (1 - fx) * (1 - fy)); Consider(x0 + 1, y0, fx * (1 - fy)); Consider(x0, y0 + 1, (1 - fx) * fy); Consider(x0 + 1, y0 + 1, fx * fy);
        if (weight >= 0) return best;
        float distance = float.MaxValue;
        for (int dy = -1; dy <= 2; dy++) for (int dx = -1; dx <= 2; dx++)
        {
            int sx = Math.Clamp(x0 + dx, 0, width - 1), sy = Math.Clamp(y0 + dy, 0, height - 1);
            if (covered[sy * width + sx] == 0) continue;
            float ex = sx - u, ey = sy - v, d = ex * ex + ey * ey;
            if (d < distance) { distance = d; best = source[sy * width + sx]; }
        }
        return best;

        void Consider(int x, int y, float w)
        {
            int sx = Math.Clamp(x, 0, width - 1), sy = Math.Clamp(y, 0, height - 1);
            if (covered[sy * width + sx] != 0 && w > weight) { weight = w; best = source[sy * width + sx]; }
        }
    }

    private static uint[] Pixels(Image source)
    {
        using var copy = (Image)source.Duplicate();
        if (copy.IsCompressed() && copy.Decompress() != Error.Ok) throw new ArgumentException("Cannot decompress image for scaling.");
        if (copy.GetFormat() != Image.Format.Rgba8) copy.Convert(Image.Format.Rgba8);
        return MemoryMarshal.Cast<byte, uint>(copy.GetData()).ToArray();
    }

    private static Image FromPixels(uint[] pixels, int width, int height)
    {
        var bytes = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, bytes);
    }

    // Scale2x/EPX. Outside pixels repeat the nearest edge pixel.
    internal static uint[] Scale2x(uint[] source, int width, int height)
    {
        var output = new uint[checked(width * height * 4)];
        int stride = width * 2;
        for (int y = 0; y < height; y++)
        {
            int above = Math.Max(0, y - 1) * width, row = y * width, below = Math.Min(height - 1, y + 1) * width;
            for (int x = 0; x < width; x++)
            {
                uint center = source[row + x], b = source[above + x], h = source[below + x];
                uint d = source[row + Math.Max(0, x - 1)], f = source[row + Math.Min(width - 1, x + 1)];
                uint e0 = center, e1 = center, e2 = center, e3 = center;
                if (b != h && d != f)
                {
                    if (d == b) e0 = d;
                    if (b == f) e1 = f;
                    if (d == h) e2 = d;
                    if (h == f) e3 = f;
                }
                int index = y * 2 * stride + x * 2;
                output[index] = e0; output[index + 1] = e1; output[index + stride] = e2; output[index + stride + 1] = e3;
            }
        }
        return output;
    }
}
