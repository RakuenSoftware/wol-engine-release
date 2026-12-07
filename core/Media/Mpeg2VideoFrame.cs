// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Engine.Media;

/// <summary>
/// One decoded picture of an MPEG-2 video stream: the three planes of a 4:2:0 image, each one byte per sample.
/// </summary>
public sealed class Mpeg2VideoFrame
{
    /// <summary>The picture's width in pixels.</summary>
    public int Width { get; }

    /// <summary>The picture's height in pixels.</summary>
    public int Height { get; }

    /// <summary>The luma plane, one byte per pixel, row by row.</summary>
    public byte[] Luma { get; }

    /// <summary>The blue chroma plane, one byte per pixel of the half-size image.</summary>
    public byte[] ChromaBlue { get; }

    /// <summary>The red chroma plane, one byte per pixel of the half-size image.</summary>
    public byte[] ChromaRed { get; }

    public Mpeg2VideoFrame(int width, int height)
    {
        Width = width;
        Height = height;
        Luma = new byte[width * height];
        ChromaBlue = new byte[width / 2 * (height / 2)];
        ChromaRed = new byte[width / 2 * (height / 2)];
        for (int i = 0; i < Luma.Length; i++) Luma[i] = 128;
        for (int i = 0; i < ChromaBlue.Length; i++) ChromaBlue[i] = 128;
        for (int i = 0; i < ChromaRed.Length; i++) ChromaRed[i] = 128;
    }

    /// <summary>
    /// Writes the picture as red, green and blue bytes, row by row, into the given buffer. The colours are the
    /// standard's television range, so the brightness is stretched over the whole of each channel, and the chroma
    /// of a pair of lines stands for the pair.
    /// </summary>
    public void WriteRgb(byte[] destination)
    {
        int width = Width, height = Height, chromaWidth = width / 2;
        for (int row = 0; row < height; row++)
        {
            int lumaRow = row * width;
            int chromaRow = (row / 2) * chromaWidth;
            for (int column = 0; column < width; column++)
            {
                int luma = Luma[lumaRow + column] - 16;
                int blue = ChromaBlue[chromaRow + column / 2] - 128;
                int red = ChromaRed[chromaRow + column / 2] - 128;
                int index = (lumaRow + column) * 3;
                destination[index] = (byte)Math.Clamp((298 * luma + 409 * red + 128) >> 8, 0, 255);
                destination[index + 1] = (byte)Math.Clamp((298 * luma - 100 * blue - 208 * red + 128) >> 8, 0, 255);
                destination[index + 2] = (byte)Math.Clamp((298 * luma + 516 * blue + 128) >> 8, 0, 255);
            }
        }
    }
}
