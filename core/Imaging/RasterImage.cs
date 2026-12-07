using System;

namespace Wol.Engine.Imaging;

/// <summary>A byte-defined color, independent of a renderer's color space or resource types.</summary>
public readonly record struct Rgba32(byte Red, byte Green, byte Blue, byte Alpha = 255);

public enum RasterFormat { Rgba8, Luminance8 }

/// <summary>
/// A decoded pixel plane. The owner mutates its one buffer; a host creates its own graphics resource from it.
/// Luminance planes hold an eight-bit value per pixel, including palette-index planes used by bitmap interfaces.
/// </summary>
public sealed class RasterImage
{
    public int Width { get; }
    public int Height { get; }
    public RasterFormat Format { get; }
    public byte[] Pixels { get; }
    public int BytesPerPixel => Format == RasterFormat.Rgba8 ? 4 : 1;

    public RasterImage(int width, int height, RasterFormat format = RasterFormat.Rgba8, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Raster dimensions must be positive.");
        if (format is not (RasterFormat.Rgba8 or RasterFormat.Luminance8)) throw new ArgumentOutOfRangeException(nameof(format));
        int length = checked(width * height * (format == RasterFormat.Rgba8 ? 4 : 1));
        if (pixels != null && pixels.Length != length) throw new ArgumentException("Pixel data does not match raster dimensions.", nameof(pixels));
        Width = width; Height = height; Format = format; Pixels = pixels ?? new byte[length];
    }

    public Rgba32 Pixel(int x, int y)
    {
        if ((uint)x >= Width || (uint)y >= Height) throw new ArgumentOutOfRangeException(nameof(x));
        int at = (y * Width + x) * BytesPerPixel;
        return Format == RasterFormat.Rgba8 ? new(Pixels[at], Pixels[at + 1], Pixels[at + 2], Pixels[at + 3]) : new(Pixels[at], Pixels[at], Pixels[at]);
    }

    public void SetPixel(int x, int y, Rgba32 value)
    {
        if ((uint)x >= Width || (uint)y >= Height) throw new ArgumentOutOfRangeException(nameof(x));
        int at = (y * Width + x) * BytesPerPixel;
        if (Format == RasterFormat.Luminance8) { Pixels[at] = Math.Max(value.Red, Math.Max(value.Green, value.Blue)); return; }
        Pixels[at] = value.Red; Pixels[at + 1] = value.Green; Pixels[at + 2] = value.Blue; Pixels[at + 3] = value.Alpha;
    }

    /// <summary>Copies the intersection of an authored source rectangle and destination plane without resampling.</summary>
    public void CopyFrom(RasterImage source, int sourceX, int sourceY, int width, int height, int destinationX = 0, int destinationY = 0)
    {
        if (Format != source.Format) throw new ArgumentException("Raster formats differ.", nameof(source));
        int left = Math.Max(0, Math.Max(-sourceX, -destinationX));
        int top = Math.Max(0, Math.Max(-sourceY, -destinationY));
        int right = Math.Min(width, Math.Min(source.Width - sourceX, Width - destinationX));
        int bottom = Math.Min(height, Math.Min(source.Height - sourceY, Height - destinationY));
        if (right <= left || bottom <= top) return;
        int bytes = (right - left) * BytesPerPixel;
        int begin = top, end = bottom, direction = 1;
        if (ReferenceEquals(source, this) && destinationY > sourceY) { begin = bottom - 1; end = top - 1; direction = -1; }
        for (int y = begin; y != end; y += direction)
            Array.Copy(source.Pixels, ((sourceY + y) * source.Width + sourceX + left) * BytesPerPixel,
                Pixels, ((destinationY + y) * Width + destinationX + left) * BytesPerPixel, bytes);
    }

    /// <summary>An authored rectangular image with zero-filled pixels outside the source plane.</summary>
    public RasterImage Region(int x, int y, int width, int height)
    {
        var result = new RasterImage(width, height, Format);
        result.CopyFrom(this, x, y, width, height);
        return result;
    }
}
