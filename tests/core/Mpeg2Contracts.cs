using System;
using Wol.Engine.Media;

/// <summary>
/// The MPEG-2 decoder against a stream written by hand from the standard: two intra pictures, each with four flat
/// quadrants of light. The decoder reads them in the order they are shown, each quadrant comes out with the light it
/// was given, the chroma stays as the standard's middle, and the picture's colours are the television range the
/// standard sets out.
/// </summary>
internal static class Mpeg2Contracts
{
    public static void Check()
    {
        byte[] stream = Mpeg2Stream.Elementary();
        var decoder = new Mpeg2VideoDecoder();
        decoder.Feed(stream, 0, stream.Length);
        decoder.Finish();
        if (!decoder.TryDecodeFrame(out var first) || first == null)
            throw new InvalidOperationException("The decoder hands out the first picture of the stream.");
        if (!decoder.TryDecodeFrame(out var second) || second == null)
            throw new InvalidOperationException("The decoder hands out the second picture of the stream.");
        if (decoder.TryDecodeFrame(out _))
            throw new InvalidOperationException("A stream of two pictures holds no third.");
        if (decoder.PicturesDecoded != 2) throw new InvalidOperationException("Both pictures are decoded.");
        if (decoder.FrameRate != 30) throw new InvalidOperationException("The stream's own header says how fast its pictures come.");

        Light(first, Mpeg2Stream.FirstPicture);
        Light(second, Mpeg2Stream.SecondPicture);
        Colours(first, Mpeg2Stream.FirstPicture);
        Colours(second, Mpeg2Stream.SecondPicture);
    }

    /// <summary>Checks the light of the four quadrants of a picture, and the chroma that goes with them.</summary>
    private static void Light(Mpeg2VideoFrame frame, int[] light)
    {
        if (frame.Width != Mpeg2Stream.Width || frame.Height != Mpeg2Stream.Height)
            throw new InvalidOperationException("The picture is the size the stream's header gives.");
        int[] xs = { 4, 20, 4, 20 }, ys = { 4, 4, 20, 20 };
        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            int x = xs[quadrant], y = ys[quadrant];
            int value = frame.Luma[y * frame.Width + x];
            if (value != light[quadrant])
                throw new InvalidOperationException($"The quadrant {quadrant} is {value}, expected {light[quadrant]}.");
        }
        for (int i = 0; i < frame.ChromaBlue.Length; i++)
            if (frame.ChromaBlue[i] != 128 || frame.ChromaRed[i] != 128)
                throw new InvalidOperationException("The chroma of a picture without a chroma difference stays at the middle.");
    }

    /// <summary>Checks the colours the picture's light makes, in the television range the standard sets out.</summary>
    private static void Colours(Mpeg2VideoFrame frame, int[] light)
    {
        var colours = new byte[frame.Width * frame.Height * 3];
        frame.WriteRgb(colours);
        int[] xs = { 4, 20, 4, 20 }, ys = { 4, 4, 20, 20 };
        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            int x = xs[quadrant], y = ys[quadrant];
            int index = (y * frame.Width + x) * 3;
            int expected = (298 * (light[quadrant] - 16) + 128) >> 8;
            if (colours[index] != expected || colours[index + 1] != expected || colours[index + 2] != expected)
                throw new InvalidOperationException($"The colours of the quadrant {quadrant} are {colours[index]},{colours[index + 1]},{colours[index + 2]}, expected {expected}.");
        }
    }
}
