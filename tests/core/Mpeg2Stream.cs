using System;
using System.Collections.Generic;

/// <summary>
/// Builds a synthetic MPEG-2 video stream: two intra pictures, each with four flat quadrants of light.
/// <para>
/// The stream is written by hand from the standard: the sequence header, the sequence extension, the group header,
/// the picture header, the picture coding extension and the slices, each with the codes the standard gives them. The
/// picture is 32 by 32, so two macroblocks by two, one slice for each row of macroblocks.
/// </para>
/// <para>
/// The light of the quadrants of the first picture is 144, 128, 96 and 160 and of the second 192, 128, 160 and 128;
/// the chroma of both is 128 throughout.
/// </para>
/// </summary>
public static class Mpeg2Stream
{
    /// <summary>The standard's intra direct current codes: the symbol is the number of magnitude bits that follow.</summary>
    private static readonly (int Code, int Length)[] DcLuma =
    {
        (0b100, 3), (0b00, 2), (0b01, 2), (0b101, 3), (0b110, 3), (0b1110, 4),
        (0b11110, 5), (0b111110, 6), (0b1111110, 7), (0b11111110, 8),
        (0b111111110, 9), (0b111111111, 9),
    };

    /// <summary>The standard's chroma direct current codes.</summary>
    private static readonly (int Code, int Length)[] DcChroma =
    {
        (0b00, 2), (0b01, 2), (0b10, 2), (0b110, 3), (0b1110, 4), (0b11110, 5),
        (0b111110, 6), (0b1111110, 7), (0b11111110, 8), (0b111111110, 9),
        (0b1111111110, 10), (0b1111111111, 10),
    };

    /// <summary>The standard's macroblock address increment: the symbol is the number of macroblocks it steps over.</summary>
    private static readonly (int Code, int Length)[] Increment =
    {
        (0x1, 1), (0x3, 3), (0x2, 3), (0x3, 4), (0x2, 4), (0x3, 5), (0x2, 5),
        (0x7, 7), (0x6, 7), (0xb, 8), (0xa, 8), (0x9, 8), (0x8, 8), (0x7, 8), (0x6, 8),
        (0x17, 10), (0x16, 10), (0x15, 10), (0x14, 10), (0x13, 10), (0x12, 10),
        (0x23, 11), (0x22, 11), (0x21, 11), (0x20, 11), (0x1f, 11), (0x1e, 11),
        (0x1d, 11), (0x1c, 11), (0x1b, 11), (0x1a, 11), (0x19, 11), (0x18, 11),
        (0x8, 11), (0xf, 11), (0x0, 8),
    };

    /// <summary>The end of a block, as the standard's first intra table gives it.</summary>
    private const int EndOfBlockCode = 0b10, EndOfBlockLength = 2;

    /// <summary>The end of a slice, as the standard's address increment gives it.</summary>
    private const int EndOfSlice = 35;

    /// <summary>The picture's width and height.</summary>
    public const int Width = 32, Height = 32;

    /// <summary>The light of the four quadrants of the first picture.</summary>
    public static readonly int[] FirstPicture = { 144, 128, 96, 160 };

    /// <summary>The light of the four quadrants of the second picture.</summary>
    public static readonly int[] SecondPicture = { 192, 128, 160, 128 };

    /// <summary>The elementary stream: the two pictures, in the order they are shown.</summary>
    public static byte[] Elementary()
    {
        var output = new List<byte>();
        SequenceHeader(output);
        SequenceExtension(output);
        GroupHeader(output);
        Picture(output, 0, new[] { 16, -16, -32, 64 });
        Picture(output, 1, new[] { 64, -64, 32, -32 });
        return output.ToArray();
    }

    private static void StartCode(List<byte> output, int code)
    {
        output.Add((byte)(code >> 24));
        output.Add((byte)(code >> 16));
        output.Add((byte)(code >> 8));
        output.Add((byte)code);
    }

    private static void SequenceHeader(List<byte> output)
    {
        var bits = new Bits();
        bits.Put(Width, 12);
        bits.Put(Height, 12);
        bits.Put(1, 4);          // the aspect ratio
        bits.Put(5, 4);          // thirty pictures a second
        bits.Put(0x3ffff, 18);   // the bit rate
        bits.Put(1, 1);          // the marker
        bits.Put(0, 10);         // the buffer size
        bits.Put(0, 1);          // the constrained parameters flag
        bits.Put(0, 1);          // no quantisation matrix
        bits.Put(0, 1);
        StartCode(output, 0x000001b3);
        output.AddRange(bits.Bytes());
    }

    private static void SequenceExtension(List<byte> output)
    {
        var bits = new Bits();
        bits.Put(1, 4);          // the sequence extension
        bits.Put(1, 1);          // the profile and level escape
        bits.Put(4, 3);          // the main profile
        bits.Put(8, 4);          // the main level
        bits.Put(1, 1);          // progressive
        bits.Put(1, 2);          // four two zero
        bits.Put(0, 2);          // no horizontal size extension
        bits.Put(0, 2);          // no vertical size extension
        bits.Put(0, 12);         // no bit rate extension
        bits.Put(1, 1);          // the marker
        bits.Put(0, 8);          // no buffer size extension
        bits.Put(0, 1);          // no low delay
        bits.Put(0, 2);          // no frame rate extension
        bits.Put(0, 5);
        StartCode(output, 0x000001b5);
        output.AddRange(bits.Bytes());
    }

    private static void GroupHeader(List<byte> output)
    {
        var bits = new Bits();
        bits.Put(0, 5);          // the time code
        bits.Put(1, 1);          // a closed group
        bits.Put(0, 1);          // not broken
        StartCode(output, 0x000001b8);
        output.AddRange(bits.Bytes());
    }

    private static void Picture(List<byte> output, int temporal, int[] light)
    {
        var header = new Bits();
        header.Put(temporal, 10);
        header.Put(1, 3);        // an intra picture
        header.Put(0, 16);       // the delay
        StartCode(output, 0x00000100);
        output.AddRange(header.Bytes());

        var extension = new Bits();
        extension.Put(8, 4);     // the picture coding extension
        for (int i = 0; i < 4; i++) extension.Put(1, 4);   // the forward and backward codes
        extension.Put(0, 2);     // the direct current precision
        extension.Put(3, 2);     // a frame picture
        extension.Put(0, 1);     // no top field first
        extension.Put(1, 1);     // a frame prediction
        extension.Put(0, 1);     // no concealed motion
        extension.Put(0, 1);     // the linear quantiser
        extension.Put(0, 1);     // the first intra table
        extension.Put(0, 1);     // the usual scan
        extension.Put(0, 1);     // no repeated field
        extension.Put(1, 1);     // four two zero
        extension.Put(1, 1);     // a progressive frame
        StartCode(output, 0x000001b5);
        output.AddRange(extension.Bytes());
        output.AddRange(new byte[4]);   // the padding the console's stream carries

        for (int row = 0; row < 2; row++) Slice(output, row, light[row * 2], light[row * 2 + 1]);
    }

    private static void Slice(List<byte> output, int row, int left, int right)
    {
        var bits = new Bits();
        bits.Put(1, 5);          // the quantiser
        bits.Put(0, 1);          // no extra slice information
        foreach (int light in new[] { left, right })
        {
            bits.Code(Increment[0].Code, Increment[0].Length);   // the macroblock that follows the one before
            bits.Put(1, 1);        // an intra macroblock
            for (int block = 0; block < 4; block++)
            {
                DirectCurrent(bits, block == 0 ? light : 0, true);
                bits.Code(EndOfBlockCode, EndOfBlockLength);
            }
            for (int block = 0; block < 2; block++)
            {
                DirectCurrent(bits, 0, false);
                bits.Code(EndOfBlockCode, EndOfBlockLength);
            }
        }
        bits.Code(Increment[EndOfSlice].Code, Increment[EndOfSlice].Length);
        StartCode(output, 0x00000100 + row + 1);
        byte[] payload = bits.Bytes();
        // the console's stream pads its slices to whole eight-byte blocks
        int padded = (payload.Length + 7) / 8 * 8;
        output.AddRange(payload);
        for (int i = payload.Length; i < padded; i++) output.Add(0);
    }

    /// <summary>
    /// Writes a direct current coefficient: the code that names the size of the difference, then the difference
    /// itself, whose first bit gives its sign.
    /// </summary>
    private static void DirectCurrent(Bits bits, int difference, bool luma)
    {
        (int Code, int Length)[] table = luma ? DcLuma : DcChroma;
        if (difference == 0)
        {
            bits.Code(table[0].Code, table[0].Length);
            return;
        }
        int size = 1;
        while ((1 << size) <= Math.Abs(difference)) size++;
        int field = difference > 0 ? difference : difference + (1 << size) - 1;
        bits.Code(table[size].Code, table[size].Length);
        bits.Put(field, size);
    }

    /// <summary>The bits of a stream, most significant bit first.</summary>
    private sealed class Bits
    {
        private readonly List<bool> _bits = new();

        public void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--) _bits.Add(((value >> i) & 1) != 0);
        }

        public void Code(int code, int length) => Put(code, length);

        public byte[] Bytes()
        {
            var bits = new List<bool>(_bits);
            while (bits.Count % 8 != 0) bits.Add(false);
            var output = new byte[bits.Count / 8];
            for (int i = 0; i < output.Length; i++)
            {
                int value = 0;
                for (int bit = 0; bit < 8; bit++) value = (value << 1) | (bits[i * 8 + bit] ? 1 : 0);
                output[i] = (byte)value;
            }
            return output;
        }
    }
}
