// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace Wol.Engine.Media;

/// <summary>
/// Decodes an MPEG-2 video stream, as ISO/IEC 13818-2 defines it.
/// <para>
/// A picture's slices are named by the macroblock row they start, so a picture's slices are decoded in the order the
/// stream carries them, and each slice's quantiser is the five bits the standard puts before the macroblock layer.
/// </para>
/// <para>
/// Pictures arrive in coding order and are handed out in display order: the B pictures of a group follow the
/// reference picture they sit behind, and that reference picture is held back until the group after it has been
/// decoded.
/// </para>
/// </summary>
public sealed class Mpeg2VideoDecoder
{
    private const int PictureIntra = 1;
    private const int PicturePredicted = 2;
    private const int PictureBidirectional = 3;

    private const int PictureFrame = 3;

    private const int BlockIntra = 1;
    private const int BlockQuantiser = 2;
    private const int BlockForward = 4;
    private const int BlockBackward = 8;
    private const int BlockPattern = 16;
    private const int BlockZeroMotion = 32;

    private const int MotionField = 1;
    private const int MotionFrame = 2;
    private const int MotionDualPrime = 3;

    private const int DirectionForward = 1;
    private const int DirectionBackward = 2;

    private static readonly int[] AddressIncrementCodes =
    {
        0x01, 1, 0x03, 3, 0x02, 3, 0x03, 4, 0x02, 4, 0x03, 5, 0x02, 5, 0x07, 7, 0x06, 7, 0x0b, 8, 0x0a, 8, 0x09, 8,
        0x08, 8, 0x07, 8, 0x06, 8, 0x17, 10, 0x16, 10, 0x15, 10, 0x14, 10, 0x13, 10, 0x12, 10, 0x23, 11, 0x22, 11,
        0x21, 11, 0x20, 11, 0x1f, 11, 0x1e, 11, 0x1d, 11, 0x1c, 11, 0x1b, 11, 0x1a, 11, 0x19, 11, 0x18, 11,
        0x08, 11, 0x0f, 11, 0x00, 8,
    };

    private static readonly int[] CodedBlockPatternCodes =
    {
        0x01, 9, 0x0b, 5, 0x09, 5, 0x0d, 6, 0x0d, 4, 0x17, 7, 0x13, 7, 0x1f, 8, 0x0c, 4, 0x16, 7, 0x12, 7, 0x1e, 8,
        0x13, 5, 0x1b, 8, 0x17, 8, 0x13, 8, 0x0b, 4, 0x15, 7, 0x11, 7, 0x1d, 8, 0x11, 5, 0x19, 8, 0x15, 8, 0x11, 8,
        0x0f, 6, 0x0f, 8, 0x0d, 8, 0x03, 9, 0x0f, 5, 0x0b, 8, 0x07, 8, 0x07, 9, 0x0a, 4, 0x14, 7, 0x10, 7, 0x1c, 8,
        0x0e, 6, 0x0e, 8, 0x0c, 8, 0x02, 9, 0x10, 5, 0x18, 8, 0x14, 8, 0x10, 8, 0x0e, 5, 0x0a, 8, 0x06, 8, 0x06, 9,
        0x12, 5, 0x1a, 8, 0x16, 8, 0x12, 8, 0x0d, 5, 0x09, 8, 0x05, 8, 0x05, 9, 0x0c, 5, 0x08, 8, 0x04, 8, 0x04, 9,
        0x07, 3, 0x0a, 5, 0x08, 5, 0x0c, 6,
    };

    private static readonly int[] MotionVectorCodes =
    {
        0x01, 1, 0x01, 2, 0x01, 3, 0x01, 4, 0x03, 6, 0x05, 7, 0x04, 7, 0x03, 7, 0x0b, 9, 0x0a, 9, 0x09, 9, 0x11, 10,
        0x10, 10, 0x0f, 10, 0x0e, 10, 0x0d, 10, 0x0c, 10,
    };

    private static readonly int[] MacroblockTypePCodes =
    {
        0x03, 5, 0x01, 2, 0x01, 3, 0x01, 1, 0x01, 6, 0x01, 5, 0x02, 5,
    };

    private static readonly int[] MacroblockTypeBCodes =
    {
        0x03, 5, 0x02, 3, 0x03, 3, 0x02, 4, 0x03, 4, 0x02, 2, 0x03, 2, 0x01, 6, 0x02, 6, 0x03, 6, 0x02, 5,
    };

    private static readonly int[] DcLumaCodes =
    {
        0x04, 3, 0x00, 2, 0x01, 2, 0x05, 3, 0x06, 3, 0x0e, 4, 0x1e, 5, 0x3e, 6, 0x7e, 7, 0xfe, 8, 0x1fe, 9,
        0x1ff, 9,
    };

    private static readonly int[] DcChromaCodes =
    {
        0x00, 2, 0x01, 2, 0x02, 2, 0x06, 3, 0x0e, 4, 0x1e, 5, 0x3e, 6, 0x7e, 7, 0xfe, 8, 0x1fe, 9, 0x3fe, 10,
        0x3ff, 10,
    };

    private static readonly int[] CoefficientCodesMpeg1 =
    {
        0x03, 2, 0x04, 4, 0x05, 5, 0x06, 7, 0x26, 8, 0x21, 8, 0x0a, 10, 0x1d, 12, 0x18, 12, 0x13, 12, 0x10, 12,
        0x1a, 13, 0x19, 13, 0x18, 13, 0x17, 13, 0x1f, 14, 0x1e, 14, 0x1d, 14, 0x1c, 14, 0x1b, 14, 0x1a, 14,
        0x19, 14, 0x18, 14, 0x17, 14, 0x16, 14, 0x15, 14, 0x14, 14, 0x13, 14, 0x12, 14, 0x11, 14, 0x10, 14,
        0x18, 15, 0x17, 15, 0x16, 15, 0x15, 15, 0x14, 15, 0x13, 15, 0x12, 15, 0x11, 15, 0x10, 15, 0x03, 3, 0x06, 6,
        0x25, 8, 0x0c, 10, 0x1b, 12, 0x16, 13, 0x15, 13, 0x1f, 15, 0x1e, 15, 0x1d, 15, 0x1c, 15, 0x1b, 15, 0x1a, 15,
        0x19, 15, 0x13, 16, 0x12, 16, 0x11, 16, 0x10, 16, 0x05, 4, 0x04, 7, 0x0b, 10, 0x14, 12, 0x14, 13, 0x07, 5,
        0x24, 8, 0x1c, 12, 0x13, 13, 0x06, 5, 0x0f, 10, 0x12, 12, 0x07, 6, 0x09, 10, 0x12, 13, 0x05, 6, 0x1e, 12,
        0x14, 16, 0x04, 6, 0x15, 12, 0x07, 7, 0x11, 12, 0x05, 7, 0x11, 13, 0x27, 8, 0x10, 13, 0x23, 8, 0x1a, 16,
        0x22, 8, 0x19, 16, 0x20, 8, 0x18, 16, 0x0e, 10, 0x17, 16, 0x0d, 10, 0x16, 16, 0x08, 10, 0x15, 16, 0x1f, 12,
        0x1a, 12, 0x19, 12, 0x17, 12, 0x16, 12, 0x1f, 13, 0x1e, 13, 0x1d, 13, 0x1c, 13, 0x1b, 13, 0x1f, 16,
        0x1e, 16, 0x1d, 16, 0x1c, 16, 0x1b, 16, 0x01, 6, 0x02, 2,
    };

    private static readonly int[] CoefficientCodesMpeg2 =
    {
        0x02, 2, 0x06, 3, 0x07, 4, 0x1c, 5, 0x1d, 5, 0x05, 6, 0x04, 6, 0x7b, 7, 0x7c, 7, 0x23, 8, 0x22, 8, 0xfa, 8,
        0xfb, 8, 0xfe, 8, 0xff, 8, 0x1f, 14, 0x1e, 14, 0x1d, 14, 0x1c, 14, 0x1b, 14, 0x1a, 14, 0x19, 14, 0x18, 14,
        0x17, 14, 0x16, 14, 0x15, 14, 0x14, 14, 0x13, 14, 0x12, 14, 0x11, 14, 0x10, 14, 0x18, 15, 0x17, 15,
        0x16, 15, 0x15, 15, 0x14, 15, 0x13, 15, 0x12, 15, 0x11, 15, 0x10, 15, 0x02, 3, 0x06, 5, 0x79, 7, 0x27, 8,
        0x20, 8, 0x16, 13, 0x15, 13, 0x1f, 15, 0x1e, 15, 0x1d, 15, 0x1c, 15, 0x1b, 15, 0x1a, 15, 0x19, 15, 0x13, 16,
        0x12, 16, 0x11, 16, 0x10, 16, 0x05, 5, 0x07, 7, 0xfc, 8, 0x0c, 10, 0x14, 13, 0x07, 5, 0x26, 8, 0x1c, 12,
        0x13, 13, 0x06, 6, 0xfd, 8, 0x12, 12, 0x07, 6, 0x04, 9, 0x12, 13, 0x06, 7, 0x1e, 12, 0x14, 16, 0x04, 7,
        0x15, 12, 0x05, 7, 0x11, 12, 0x78, 7, 0x11, 13, 0x7a, 7, 0x10, 13, 0x21, 8, 0x1a, 16, 0x25, 8, 0x19, 16,
        0x24, 8, 0x18, 16, 0x05, 9, 0x17, 16, 0x07, 9, 0x16, 16, 0x0d, 10, 0x15, 16, 0x1f, 12, 0x1a, 12, 0x19, 12,
        0x17, 12, 0x16, 12, 0x1f, 13, 0x1e, 13, 0x1d, 13, 0x1c, 13, 0x1b, 13, 0x1f, 16, 0x1e, 16, 0x1d, 16,
        0x1c, 16, 0x1b, 16, 0x01, 6, 0x06, 4,
    };

    private static readonly int[] CoefficientRuns =
    {
       0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
       0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
       0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1,
       1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3,
       3, 3, 3, 4, 4, 4, 5, 5, 5, 6, 6, 6, 7, 7, 8, 8,
       9, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14, 15, 15, 16, 16,
       17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31,
    };

    private static readonly int[] CoefficientLevels =
    {
       1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
       17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
       33, 34, 35, 36, 37, 38, 39, 40, 1, 2, 3, 4, 5, 6, 7, 8,
       9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 1, 2, 3, 4, 5, 1,
       2, 3, 4, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 1, 2,
       1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2,
       1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    };

    private static readonly int[] DefaultIntraMatrix =
    {
       8, 16, 19, 22, 26, 27, 29, 34, 16, 16, 22, 24, 27, 29, 34, 37,
       19, 22, 26, 27, 29, 34, 34, 38, 22, 22, 26, 27, 29, 34, 37, 40,
       22, 26, 27, 29, 32, 35, 40, 48, 26, 27, 29, 32, 35, 40, 48, 58,
       26, 27, 29, 34, 38, 46, 56, 69, 27, 29, 35, 38, 46, 56, 69, 83,
    };

    private static readonly int[] DefaultNonIntraMatrix =
    {
       16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
       16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
       16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
       16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
    };

    private static readonly byte[] ZigZagScan =
    {
       0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
       12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
       35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
       58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    };

    private static readonly byte[] AlternateVerticalScan =
    {
       0, 8, 16, 24, 1, 9, 2, 10, 17, 25, 32, 40, 48, 56, 57, 49,
       41, 33, 26, 18, 3, 11, 4, 12, 19, 27, 34, 42, 50, 58, 35, 43,
       51, 59, 20, 28, 5, 13, 6, 14, 21, 29, 36, 44, 52, 60, 37, 45,
       53, 61, 22, 30, 7, 15, 23, 31, 38, 46, 54, 62, 39, 47, 55, 63,
    };

    /// <summary>The picture's width in pixels, once the stream has told us.</summary>
    public int Width { get; private set; }

    /// <summary>The picture's height in pixels, once the stream has told us.</summary>
    public int Height { get; private set; }

    /// <summary>The picture's rate in frames per second, once the stream has told us.</summary>
    public double FrameRate { get; private set; } = 25;

    /// <summary>How many pictures have been decoded, in coding order.</summary>
    public int PicturesDecoded { get; private set; }

    // ---- the stream's description
    private int _macroblockWidth;
    private int _macroblockHeight;
    private readonly int[] _intraMatrix = new int[64];
    private readonly int[] _interMatrix = new int[64];

    // ---- the picture being decoded
    private int _pictureType;
    private readonly int[] _fCode = new int[4];
    private int _intraDcPrecision;
    private int _pictureStructure = PictureFrame;
    private int _topFieldFirst;
    private int _framePredFrameDct;
    private int _concealmentMotionVectors;
    private int _qScaleType;
    private int _intraVlcFormat;
    private int _alternateScan;
    private int _repeatFirstField;
    private int _chroma420Type;
    private int _progressiveFrame;
    private bool _progressiveSequence;

    private Mpeg2VideoFrame? _picture;
    private int _quantiserScale = 1;
    private int _lastDcLuma;
    private int _lastDcBlue;
    private int _lastDcRed;
    private readonly int[] _lastMotion = new int[8];
    private readonly int[] _motion = new int[16];
    private readonly int[] _fieldSelect = new int[4];
    private int _motionDirection;
    private int _lastMacroblockType;
    private int _interlacedDct;
    private int _motionType;
    private readonly int[] _block = new int[6 * 64];
    private readonly int[] _samples = new int[64];
    private readonly Transform _transform = new();

    // ---- the reference pictures: the older one predicts forwards, the newer one backwards
    private Mpeg2VideoFrame? _olderReference;
    private Mpeg2VideoFrame? _newerReference;

    // ---- the display order
    private Mpeg2VideoFrame? _heldReference;
    private Mpeg2VideoFrame? _previousHeldReference;
    private readonly List<Mpeg2VideoFrame> _pendingBiPictures = new();
    private readonly Queue<Mpeg2VideoFrame> _ready = new();

    // ---- the elementary stream waiting to be read
    private byte[] _buffer = new byte[1 << 16];
    private int _bufferStart;
    private int _bufferEnd;
    private int _scan;
    private bool _ended;
    private bool _released;
    private int _sliceRow;
    private int _macroblockX;

    // ---- the variable-length codes of the standard
    private static readonly Code AddressIncrement = new(AddressIncrementCodes, 11);
    private static readonly Code CodedBlockPattern = new(CodedBlockPatternCodes, 9);
    private static readonly Code MotionVector = new(MotionVectorCodes, 10);
    private static readonly Code MacroblockTypeP = new(MacroblockTypePCodes, 6);
    private static readonly Code MacroblockTypeB = new(MacroblockTypeBCodes, 6);
    private static readonly Code DcLuma = new(DcLumaCodes, 9);
    private static readonly Code DcChroma = new(DcChromaCodes, 10);
    private static readonly Code CoefficientsMpeg1 = new(CoefficientCodesMpeg1, 16);
    private static readonly Code CoefficientsMpeg2 = new(CoefficientCodesMpeg2, 16);

    /// <summary>Adds elementary stream bytes to the decoder.</summary>
    public void Feed(byte[] data, int offset, int count)
    {
        if (count <= 0) return;
        MakeRoom(count);
        Buffer.BlockCopy(data, offset, _buffer, _bufferEnd, count);
        _bufferEnd += count;
    }

    /// <summary>
    /// Decodes the next picture in display order. Returns false while the stream does not hold one yet.
    /// </summary>
    public bool TryDecodeFrame(out Mpeg2VideoFrame? frame)
    {
        frame = null;
        while (true)
        {
            if (_ready.Count > 0)
            {
                frame = _ready.Dequeue();
                return true;
            }
            if (_released) return false;
            if (TryDecodePicture()) continue;
            if (!_ended) return false;
            // The stream is over. The last picture is the one the buffer cannot bound, and the pictures held
            // back for it come out with it.
            _released = true;
            int start = FindStartCode(_scan, _bufferEnd);
            if (start >= 0 && _buffer[start + 3] == 0x00)
            {
                int end = FindPictureEnd(start + 8);
                if (end < 0) end = _bufferEnd;
                DecodePicture(start, end);
                _scan = end;
            }
            if (_previousHeldReference != null) _ready.Enqueue(_previousHeldReference);
            foreach (Mpeg2VideoFrame bi in _pendingBiPictures) _ready.Enqueue(bi);
            _pendingBiPictures.Clear();
            if (_heldReference != null) _ready.Enqueue(_heldReference);
            _previousHeldReference = null;
            _heldReference = null;
        }
    }

    /// <summary>
    /// Tells the decoder that the stream is over. The pictures still to come are the ones the buffer holds and
    /// the ones held back for them.
    /// </summary>
    public void Finish() => _ended = true;

    // ---------------------------------------------------------------- the stream

    private void MakeRoom(int count)
    {
        if (_bufferEnd + count <= _buffer.Length) return;
        int used = _bufferEnd - _bufferStart;
        if (_bufferStart > 0)
        {
            Buffer.BlockCopy(_buffer, _bufferStart, _buffer, 0, used);
            _scan -= _bufferStart;
            _bufferStart = 0;
            _bufferEnd = used;
        }
        if (_bufferEnd + count > _buffer.Length)
        {
            int size = _buffer.Length;
            while (size < _bufferEnd + count) size *= 2;
            Array.Resize(ref _buffer, size);
        }
    }

    /// <summary>Finds the next start code at or after <paramref name="from"/>.</summary>
    private int FindStartCode(int from, int limit)
    {
        for (int i = from; i + 3 < limit; i++)
            if (_buffer[i] == 0 && _buffer[i + 1] == 0 && _buffer[i + 2] == 1) return i;
        return -1;
    }

    private bool TryDecodePicture()
    {
        int start = FindStartCode(_scan, _bufferEnd);
        if (start < 0)
        {
            _scan = _bufferEnd > 3 ? _bufferEnd - 3 : _bufferStart;
            return false;
        }
        int code = _buffer[start + 3];
        switch (code)
        {
            case 0xB3: // the sequence header
            {
                if (_bufferEnd - start < 4 + 8) return false;
                _scan = start + 4 + ReadSequenceHeader(start + 4);
                return true;
            }
            case 0xB5: // a sequence extension or a quantisation matrix extension
            {
                if (_bufferEnd - start < 5) return false;
                _scan = start + 4 + ReadSequenceExtension(start + 4);
                return true;
            }
            case 0x00: // a picture
            {
                int end = FindPictureEnd(start + 8);
                if (end < 0) return false;
                DecodePicture(start, end);
                _scan = end;
                return true;
            }
            default: // a group of pictures, user data or anything else the picture layer ignores
            {
                int next = FindStartCode(start + 4, _bufferEnd);
                if (next < 0) return false;
                _scan = next;
                return true;
            }
        }
    }

    /// <summary>Finds where the picture that starts at <paramref name="from"/> ends.</summary>
    private int FindPictureEnd(int from)
    {
        int position = from;
        while (true)
        {
            int next = FindStartCode(position, _bufferEnd);
            if (next < 0) return -1;
            int code = _buffer[next + 3];
            if (code == 0x00 || code == 0xB3 || code == 0xB8) return next;
            position = next + 4;
        }
    }

    // ---------------------------------------------------------------- the headers

    private int ReadSequenceHeader(int start)
    {
        var bits = new Bits(_buffer, start, _bufferEnd);
        int width = bits.Read(12);
        int height = bits.Read(12);
        bits.Read(4); // the aspect ratio
        int frameRateCode = bits.Read(4);
        bits.Read(18); // the bit rate
        bits.Read(1); // the marker
        bits.Read(10); // the buffer size
        bits.Read(1); // the constrained parameters flag
        bool loadIntra = bits.Read(1) == 1;
        if (loadIntra)
            for (int i = 0; i < 64; i++) _intraMatrix[ZigZagScan[i]] = bits.Read(8);
        else
            for (int i = 0; i < 64; i++) _intraMatrix[i] = DefaultIntraMatrix[i];
        bool loadNonIntra = bits.Read(1) == 1;
        if (loadNonIntra)
            for (int i = 0; i < 64; i++) _interMatrix[ZigZagScan[i]] = bits.Read(8);
        else
            for (int i = 0; i < 64; i++) _interMatrix[i] = DefaultNonIntraMatrix[i];

        Width = width;
        Height = height;
        _macroblockWidth = (width + 15) / 16;
        _macroblockHeight = (height + 15) / 16;
        FrameRate = FrameRates[frameRateCode & 15];
        return 8 + (loadIntra ? 64 : 0) + (loadNonIntra ? 64 : 0);
    }

    private int ReadSequenceExtension(int start)
    {
        var bits = new Bits(_buffer, start, _bufferEnd);
        int identifier = bits.Read(4);
        switch (identifier)
        {
            case 1: // the sequence extension
            {
                bits.Read(1); // the profile and the level escape
                bits.Read(3); // the profile
                bits.Read(4); // the level
                _progressiveSequence = bits.Read(1) == 1;
                int chromaFormat = bits.Read(2);
                bits.Read(2); // the horizontal size extension
                bits.Read(2); // the vertical size extension
                bits.Read(12); // the bit rate extension
                bits.Read(1); // the marker
                bits.Read(8); // the buffer size extension
                bits.Read(1); // the low delay flag
                int extensionNumerator = bits.Read(2);
                int extensionDenominator = bits.Read(5);
                if (extensionNumerator != 0)
                    FrameRate = FrameRate * (extensionNumerator + 1) / (extensionDenominator + 1);
                // some streams leave the chroma unsaid, and then it is 4:2:0
                if (chromaFormat == 0) chromaFormat = 1;
                if (chromaFormat != 1)
                    throw new NotSupportedException($"The stream codes the chroma in format {chromaFormat}, which this decoder does not read.");
                return 6;
            }
            case 3: // the quantisation matrix extension
            {
                bool loadIntra = bits.Read(1) == 1;
                if (loadIntra)
                    for (int i = 0; i < 64; i++) _intraMatrix[ZigZagScan[i]] = bits.Read(8);
                bool loadNonIntra = bits.Read(1) == 1;
                if (loadNonIntra)
                    for (int i = 0; i < 64; i++) _interMatrix[ZigZagScan[i]] = bits.Read(8);
                return 1 + (loadIntra ? 64 : 0) + (loadNonIntra ? 64 : 0);
            }
            default:
                return 1;
        }
    }

    private void ReadPictureCodingExtension(int start)
    {
        var bits = new Bits(_buffer, start, _bufferEnd);
        bits.Read(4); // the extension's own identifier
        for (int i = 0; i < 4; i++)
        {
            _fCode[i] = bits.Read(4);
            if (_fCode[i] == 0) _fCode[i] = 1;
        }
        _intraDcPrecision = bits.Read(2);
        _pictureStructure = bits.Read(2);
        _topFieldFirst = bits.Read(1);
        _framePredFrameDct = bits.Read(1);
        _concealmentMotionVectors = bits.Read(1);
        _qScaleType = bits.Read(1);
        _intraVlcFormat = bits.Read(1);
        _alternateScan = bits.Read(1);
        _repeatFirstField = bits.Read(1);
        _chroma420Type = bits.Read(1);
        _progressiveFrame = bits.Read(1);
    }

    // ---------------------------------------------------------------- the picture

    private void DecodePicture(int start, int end)
    {
        var bits = new Bits(_buffer, start + 4, end);
        bits.Read(10); // the temporal reference
        _pictureType = bits.Read(3);
        bits.Read(16); // the buffer delay

        _picture = new Mpeg2VideoFrame(Width, Height);
        _lastDcLuma = _lastDcBlue = _lastDcRed = 128 << _intraDcPrecision;
        if (_pictureType != PictureBidirectional)
        {
            _olderReference = _newerReference;
            _newerReference = _picture;
        }

        int position = start + 8;
        while (position < end)
        {
            int next = FindStartCode(position, end);
            if (next < 0) break;
            int code = _buffer[next + 3];
            if (code == 0xB5)
            {
                ReadPictureCodingExtension(next + 4);
                position = next + 9;
            }
            else if (code >= 0x01 && code <= 0xAF)
            {
                int sliceEnd = FindStartCode(next + 4, end);
                if (sliceEnd < 0) sliceEnd = end;
                DecodeSlice(next + 4, sliceEnd, code);
                position = sliceEnd;
            }
            else position = next + 4;
        }

        PicturesDecoded++;
        if (_pictureType == PictureBidirectional)
        {
            _pendingBiPictures.Add(_picture);
        }
        else
        {
            if (_previousHeldReference != null) _ready.Enqueue(_previousHeldReference);
            foreach (Mpeg2VideoFrame bi in _pendingBiPictures) _ready.Enqueue(bi);
            _pendingBiPictures.Clear();
            _previousHeldReference = _heldReference;
            _heldReference = _picture;
        }
    }

    // ---------------------------------------------------------------- the slice

    private void DecodeSlice(int start, int end, int sliceCode)
    {
        var bits = new Bits(_buffer, start, end);
        int quantiser = ReadQuantiser(ref bits);
        if (quantiser == 0) throw new InvalidDataException("The stream's slice carries no quantiser.");
        while (bits.Read(1) == 1)
        {
            bits.Skip(8);
            if (bits.BitsLeft < 0) throw new InvalidDataException("The stream's slice header is truncated.");
        }

        int macroblockY = sliceCode - 1;
        _sliceRow = macroblockY;
        if (macroblockY < 0 || macroblockY >= _macroblockHeight)
            throw new InvalidDataException($"The stream's slice names the macroblock row {macroblockY}, which the picture does not have.");

        _quantiserScale = quantiser;
        _lastDcLuma = _lastDcBlue = _lastDcRed = 128 << _intraDcPrecision;
        Array.Clear(_lastMotion);
        // The direction of the macroblock before the slice is kept: a macroblock the stream skips takes it.

        int macroblockX = 0;
        int skipped = 0;
        int first = ReadAddressIncrement(ref bits);
        if (first < 0) return; // an empty slice
        macroblockX = first;
        while (true)
        {
            if (skipped > 0)
            {
                skipped--;
                SkipMacroblock(macroblockX, macroblockY);
                macroblockX++;
                if (macroblockX >= _macroblockWidth)
                {
                    macroblockX = 0;
                    macroblockY++;
                    if (macroblockY >= _macroblockHeight) break;
                }
                continue; // the skipped macroblocks carry no bits of their own
            }
            DecodeMacroblock(ref bits, macroblockX, macroblockY);
            macroblockX++;
            if (macroblockX >= _macroblockWidth)
            {
                macroblockX = 0;
                macroblockY++;
                if (macroblockY >= _macroblockHeight) break;
            }
            skipped = ReadAddressIncrement(ref bits);
            if (skipped < 0) break; // the slice ends here
        }
    }

    /// <summary>Names the place in the stream where a fault happened.</summary>
    private string Where(string what)
    {
        string picture = _pictureType == PictureIntra ? "an intra"
            : _pictureType == PicturePredicted ? "a predicted" : "a bidirectional";
        return $"The stream's {picture} picture {PicturesDecoded}, macroblock ({_macroblockX},{_sliceRow}), holds {what}.";
    }

    /// <summary>
    /// Reads how many macroblocks the slice skips before the next one it codes. A negative result is the end
    /// of the slice.
    /// </summary>
    private int ReadAddressIncrement(ref Bits bits)
    {
        int total = 0;
        while (true)
        {
            int symbol = AddressIncrement.Read(ref bits);
            if (symbol < 0)
            {
                // The slice ran out of bits. The padding after its last macroblock reads as the end of the
                // slice, so an empty tail means the slice is over and anything else means it is damaged.
                if (bits.RestIsZero()) return -1;
                throw new InvalidDataException(Where("a macroblock address that does not exist"));
            }
            if (symbol < 33) return total + symbol;
            if (symbol == 33)
            {
                total += 33;
                continue;
            }
            if (symbol == 35) return -1; // the end of the slice
            // symbol 34 is stuffing and carries no count
        }
    }

    // ---------------------------------------------------------------- the macroblock

    private void DecodeMacroblock(ref Bits bits, int macroblockX, int macroblockY)
    {
        int macroblockType;
        if (_pictureType == PictureIntra)
        {
            if (bits.Read(1) == 0)
            {
                if (bits.Read(1) == 0) throw new InvalidDataException(Where("an intra macroblock type that does not exist"));
                macroblockType = BlockIntra | BlockQuantiser;
            }
            else macroblockType = BlockIntra;
        }
        else if (_pictureType == PicturePredicted)
        {
            int symbol = MacroblockTypeP.Read(ref bits);
            if (symbol < 0) throw new InvalidDataException(Where("a macroblock type that does not exist"));
            macroblockType = MacroblockTypePFlags[symbol];
        }
        else
        {
            int symbol = MacroblockTypeB.Read(ref bits);
            if (symbol < 0) throw new InvalidDataException(Where("a macroblock type that does not exist"));
            macroblockType = MacroblockTypeBFlags[symbol];
        }
        _lastMacroblockType = macroblockType;
        _interlacedDct = 0;
        _macroblockX = macroblockX;

        if ((macroblockType & BlockIntra) != 0)
        {
            if (_pictureStructure == PictureFrame && _framePredFrameDct == 0) _interlacedDct = bits.Read(1);
            if ((macroblockType & BlockQuantiser) != 0) _quantiserScale = ReadQuantiser(ref bits);
            if (_concealmentMotionVectors != 0) ReadConcealedMotion(ref bits);
            else Array.Clear(_lastMotion);
            DecodeIntraBlocks(ref bits, macroblockX, macroblockY);
            return;
        }

        if ((macroblockType & BlockZeroMotion) != 0)
        {
            _motionDirection = DirectionForward;
            _motionType = MotionFrame;
            if (_pictureStructure == PictureFrame && _framePredFrameDct == 0) _interlacedDct = bits.Read(1);
            if ((macroblockType & BlockQuantiser) != 0) _quantiserScale = ReadQuantiser(ref bits);
            for (int i = 0; i < 8; i++)
            {
                _lastMotion[i] = 0;
                _motion[i] = 0;
            }
        }
        else
        {
            int motionType;
            if (_pictureStructure == PictureFrame && _framePredFrameDct != 0) motionType = MotionFrame;
            else
            {
                motionType = bits.Read(2);
                if (_pictureStructure == PictureFrame && (macroblockType & BlockPattern) != 0)
                    _interlacedDct = bits.Read(1);
            }
            _motionType = motionType;
            if ((macroblockType & BlockQuantiser) != 0) _quantiserScale = ReadQuantiser(ref bits);
            _motionDirection = (macroblockType & BlockForward) != 0
                ? (macroblockType & BlockBackward) != 0 ? DirectionForward | DirectionBackward : DirectionForward
                : DirectionBackward;
            switch (motionType)
            {
                case MotionFrame: ReadFrameMotion(ref bits); break;
                case MotionField: ReadFieldMotion(ref bits); break;
                case MotionDualPrime: ReadDualPrimeMotion(ref bits); break;
                default:
                    throw new InvalidDataException(Where($"the macroblock names the motion type {motionType}, which does not exist"));
            }
        }

        _lastDcLuma = _lastDcBlue = _lastDcRed = 128 << _intraDcPrecision;

        int pattern = 0;
        if ((macroblockType & BlockPattern) != 0)
        {
            int symbol = CodedBlockPattern.Read(ref bits);
            if (symbol < 0) throw new InvalidDataException(Where("a coded block pattern that does not exist"));
            pattern = symbol;
        }
        ReadNonIntraBlocks(ref bits, pattern);
        Reconstruct(macroblockX, macroblockY);
    }

    private void SkipMacroblock(int macroblockX, int macroblockY)
    {
        _lastDcLuma = _lastDcBlue = _lastDcRed = 128 << _intraDcPrecision;
        // A macroblock the stream skips is predicted from the whole of the reference picture, and carries no
        // difference of its own.
        Array.Clear(_block, 0, _block.Length);
        _motionType = MotionFrame;
        if (_pictureType == PicturePredicted)
        {
            _motionDirection = DirectionForward;
            for (int i = 0; i < 8; i++)
            {
                _lastMotion[i] = 0;
                _motion[i] = 0;
            }
        }
        else
        {
            _motionDirection = (_lastMacroblockType & BlockForward) != 0
                ? (_lastMacroblockType & BlockBackward) != 0 ? DirectionForward | DirectionBackward : DirectionForward
                : DirectionBackward;
            for (int direction = 0; direction < 2; direction++)
            {
                _motion[direction * 4 + 0] = _lastMotion[direction * 4 + 0];
                _motion[direction * 4 + 1] = _lastMotion[direction * 4 + 1];
            }
        }
        Reconstruct(macroblockX, macroblockY);
    }

    private int ReadQuantiser(ref Bits bits)
    {
        int code = bits.Read(5);
        // the linear quantiser counts in steps of two, the other one names a value of its own
        return _qScaleType != 0 ? NonLinearQuantisers[code] : code << 1;
    }

    // ---------------------------------------------------------------- the motion vectors

    private void ReadConcealedMotion(ref Bits bits)
    {
        if (_pictureStructure != PictureFrame) bits.Read(1);
        _lastMotion[0] = ReadMotion(ref bits, _fCode[0], _lastMotion[0]);
        _lastMotion[1] = ReadMotion(ref bits, _fCode[1], _lastMotion[1]);
    }

    /// <summary>
    /// Reads one motion vector component. The standard's ruler gives the difference from the vector the
    /// previous macroblock left behind, in half-pel units.
    /// </summary>
    private int ReadMotion(ref Bits bits, int fCode, int predictor)
    {
        int symbol = MotionVector.Read(ref bits);
        if (symbol < 0) throw new InvalidDataException(Where("a motion vector that does not exist"));
        if (symbol == 0) return predictor;
        bool negative = bits.Read(1) == 1;
        int shift = fCode - 1;
        int value = symbol;
        if (shift > 0)
        {
            value = (value - 1) << shift;
            value |= bits.Read(shift);
            value++;
        }
        if (negative) value = -value;
        value += predictor;
        int width = 5 + shift;
        int mask = (1 << width) - 1;
        value &= mask;
        if ((value & (1 << (width - 1))) != 0) value -= 1 << width;
        return value;
    }

    private void ReadFrameMotion(ref Bits bits)
    {
        for (int direction = 0; direction < 2; direction++)
        {
            if (!HasMotion(direction)) continue;
            int horizontal = ReadMotion(ref bits, _fCode[direction * 2], _lastMotion[direction * 4 + 0]);
            int vertical = ReadMotion(ref bits, _fCode[direction * 2 + 1], _lastMotion[direction * 4 + 1]);
            for (int field = 0; field < 2; field++)
            {
                _lastMotion[direction * 4 + field * 2 + 0] = horizontal;
                _lastMotion[direction * 4 + field * 2 + 1] = vertical;
            }
            _motion[direction * 4 + 0] = horizontal;
            _motion[direction * 4 + 1] = vertical;
        }
    }

    private void ReadFieldMotion(ref Bits bits)
    {
        for (int direction = 0; direction < 2; direction++)
        {
            if (!HasMotion(direction)) continue;
            for (int field = 0; field < 2; field++)
            {
                _fieldSelect[direction * 2 + field] = bits.Read(1);
                int horizontal = ReadMotion(ref bits, _fCode[direction * 2], _lastMotion[direction * 4 + field * 2 + 0]);
                // A field's vertical vector counts the lines of that field, so the one the previous macroblock
                // left behind is read back in the field's own measure.
                int vertical = ReadMotion(ref bits, _fCode[direction * 2 + 1], _lastMotion[direction * 4 + field * 2 + 1] >> 1);
                _lastMotion[direction * 4 + field * 2 + 0] = horizontal;
                _lastMotion[direction * 4 + field * 2 + 1] = vertical * 2;
                _motion[direction * 4 + field * 2 + 0] = horizontal;
                _motion[direction * 4 + field * 2 + 1] = vertical;
            }
        }
    }

    private void ReadDualPrimeMotion(ref Bits bits)
    {
        for (int direction = 0; direction < 2; direction++)
        {
            if (!HasMotion(direction)) continue;
            int horizontal = ReadMotion(ref bits, _fCode[direction * 2], _lastMotion[direction * 4 + 0]);
            // The standard puts each difference between its own vector and the one that follows it.
            int horizontalDifference = bits.Read(1) == 1 ? 1 - bits.Read(1) * 2 : 0;
            int vertical = ReadMotion(ref bits, _fCode[direction * 2 + 1], _lastMotion[direction * 4 + 1] >> 1);
            int verticalDifference = bits.Read(1) == 1 ? 1 - bits.Read(1) * 2 : 0;
            // The first vector holds for the field it was read in, the second for the field that follows it.
            int factor = _topFieldFirst != 0 ? 1 : 3;
            _motion[direction * 4 + 0] = horizontal;
            _motion[direction * 4 + 1] = vertical;
            _motion[direction * 4 + 2] = horizontal;
            _motion[direction * 4 + 3] = vertical;
            _motion[direction * 4 + 4] = ((horizontal * factor + (horizontal > 0 ? 1 : 0)) >> 1) + horizontalDifference;
            _motion[direction * 4 + 5] = ((vertical * factor + (vertical > 0 ? 1 : 0)) >> 1) + verticalDifference - 1;
            factor = 4 - factor;
            _motion[direction * 4 + 6] = ((horizontal * factor + (horizontal > 0 ? 1 : 0)) >> 1) + horizontalDifference;
            _motion[direction * 4 + 7] = ((vertical * factor + (vertical > 0 ? 1 : 0)) >> 1) + verticalDifference + 1;
            _lastMotion[direction * 4 + 0] = horizontal;
            _lastMotion[direction * 4 + 1] = vertical * 2;
            _lastMotion[direction * 4 + 2] = horizontal;
            _lastMotion[direction * 4 + 3] = vertical * 2;
        }
    }

    private bool HasMotion(int direction)
    {
        if (direction == 0) return (_motionDirection & DirectionForward) != 0;
        return (_motionDirection & DirectionBackward) != 0;
    }

    // ---------------------------------------------------------------- the coefficients

    private void DecodeIntraBlocks(ref Bits bits, int macroblockX, int macroblockY)
    {
        byte[] scan = _alternateScan != 0 ? AlternateVerticalScan : ZigZagScan;
        for (int block = 0; block < 6; block++)
        {
            bool luma = block < 4;
            Code code = luma ? DcLuma : DcChroma;
            int width = code.Read(ref bits);
            if (width < 0) throw new InvalidDataException(Where("a direct current coefficient that does not exist"));
            int difference = width == 0 ? 0 : bits.ReadDifference(width);
            int offset = block * 64;
            Array.Clear(_block, offset, 64);
            if (luma)
            {
                _lastDcLuma += difference;
                _block[offset] = _lastDcLuma * (1 << (3 - _intraDcPrecision));
            }
            else if (block == 4)
            {
                _lastDcBlue += difference;
                _block[offset] = _lastDcBlue * (1 << (3 - _intraDcPrecision));
            }
            else
            {
                _lastDcRed += difference;
                _block[offset] = _lastDcRed * (1 << (3 - _intraDcPrecision));
            }
            ReadIntraCoefficients(ref bits, offset, scan);
            if (luma)
            {
                BlockPlacement(block, macroblockX, macroblockY, out int x, out int y, out int step);
                WriteBlock(_block, offset, _picture!.Luma, Width, x, y, true, step);
            }
            else if (block == 4) WriteBlock(_block, offset, _picture!.ChromaBlue, Width / 2, macroblockX * 8, macroblockY * 8, true, 1);
            else WriteBlock(_block, offset, _picture!.ChromaRed, Width / 2, macroblockX * 8, macroblockY * 8, true, 1);
        }
    }

    private void ReadIntraCoefficients(ref Bits bits, int offset, byte[] scan)
    {
        Code code = _intraVlcFormat != 0 ? CoefficientsMpeg2 : CoefficientsMpeg1;
        int position = 0;
        while (bits.BitsLeft > 0)
        {
            int symbol = code.Read(ref bits);
            if (symbol < 0) break;
            if (symbol == 112) break; // the end of the block
            int run;
            int level;
            bool negative;
            if (symbol == 111)
            {
                run = bits.Read(6) + 1;
                level = bits.ReadSigned(12);
                negative = level < 0;
                level = Math.Abs(level);
            }
            else
            {
                run = CoefficientRuns[symbol] + 1;
                level = CoefficientLevels[symbol];
                negative = bits.Read(1) == 1;
            }
            position += run;
            if (position > 63) break;
            int index = scan[position];
            int value = level * _quantiserScale * _intraMatrix[index] >> 4;
            _block[offset + index] = negative ? -value : value;
        }
    }

    private void ReadNonIntraBlocks(ref Bits bits, int pattern)
    {
        byte[] scan = _alternateScan != 0 ? AlternateVerticalScan : ZigZagScan;
        for (int block = 0; block < 6; block++)
        {
            int offset = block * 64;
            Array.Clear(_block, offset, 64);
            if ((pattern & (1 << (5 - block))) == 0) continue;
            int position = -1;
            // The direct current coefficient of a block that is not coded inside the picture is
            // either the two bit code that stands for a magnitude of one, or, like every other
            // coefficient, a code from the table above. Only the first kind takes a bit of its
            // own, so the bit that tells the two apart is looked at and not taken.
            if (bits.Peek(1) == 1)
            {
                bits.Skip(1);
                int level = (3 * _quantiserScale * _interMatrix[0]) >> 5;
                if (bits.Read(1) == 1) level = -level;
                _block[offset] = level;
                position = 0;
            }
            while (bits.BitsLeft > 0)
            {
                int symbol = CoefficientsMpeg1.Read(ref bits);
                if (symbol < 0) break;
                if (symbol == 112) break; // the end of the block
                int run;
                int level;
                bool escaped = symbol == 111;
                if (escaped)
                {
                    run = bits.Read(6) + 1;
                    level = bits.ReadSigned(12);
                }
                else
                {
                    run = CoefficientRuns[symbol] + 1;
                    level = CoefficientLevels[symbol];
                }
                position += run;
                if (position > 63) break;
                int index = scan[position];
                if (escaped)
                {
                    // The escaped coefficient carries its own sign, and its size is the size of the code
                    // plus one.
                    _block[offset + index] = level < 0
                        ? -((-level * 2 + 1) * _quantiserScale * _interMatrix[index] >> 5)
                        : (level * 2 + 1) * _quantiserScale * _interMatrix[index] >> 5;
                }
                else
                {
                    // The table's code gives the size and the bit after it gives the sign, which is given
                    // to the coefficient once it has been scaled.
                    int scaled = (level * 2 + 1) * _quantiserScale * _interMatrix[index] >> 5;
                    _block[offset + index] = bits.Read(1) == 1 ? -scaled : scaled;
                }
            }
        }
    }

    // ---------------------------------------------------------------- the picture's pixels

    private void Reconstruct(int macroblockX, int macroblockY)
    {
        bool forward = (_motionDirection & DirectionForward) != 0;
        bool backward = (_motionDirection & DirectionBackward) != 0;
        // The backward prediction is averaged with the forward one only when the macroblock has both;
        // on its own it is simply written into the picture.
        if (forward) Predict(_olderReference, 0, macroblockX, macroblockY, false);
        if (backward) Predict(_newerReference, 1, macroblockX, macroblockY, forward);
        for (int block = 0; block < 6; block++)
        {
            bool luma = block < 4;
            if (luma)
            {
                BlockPlacement(block, macroblockX, macroblockY, out int x, out int y, out int step);
                WriteBlock(_block, block * 64, _picture!.Luma, Width, x, y, false, step);
            }
            else if (block == 4) WriteBlock(_block, block * 64, _picture!.ChromaBlue, Width / 2, macroblockX * 8, macroblockY * 8, false, 1);
            else WriteBlock(_block, block * 64, _picture!.ChromaRed, Width / 2, macroblockX * 8, macroblockY * 8, false, 1);
        }
    }

    /// <summary>
    /// Copies the prediction of one macroblock out of a reference picture. The backward prediction is averaged
    /// with the forward one, as a B picture's two references share the macroblock.
    /// </summary>
    private void Predict(Mpeg2VideoFrame? reference, int direction, int macroblockX, int macroblockY, bool average)
    {
        if (reference == null) return;
        if (_motionType == MotionField)
        {
            // The picture's two fields each keep their own vector and their own field of the reference.
            for (int half = 0; half < 2; half++)
            {
                PredictFromField(reference, macroblockX, macroblockY, half,
                    _fieldSelect[direction * 2 + half],
                    _motion[direction * 4 + half * 2 + 0], _motion[direction * 4 + half * 2 + 1], average);
            }
            return;
        }
        if (_motionType == MotionDualPrime)
        {
            // Both fields of the reference take part in the prediction of both fields of the picture, and the
            // two predictions of each field are averaged together.
            PredictFromField(reference, macroblockX, macroblockY, 0, 0,
                _motion[direction * 4 + 0], _motion[direction * 4 + 1], average);
            PredictFromField(reference, macroblockX, macroblockY, 0, 1,
                _motion[direction * 4 + 4], _motion[direction * 4 + 5], true);
            PredictFromField(reference, macroblockX, macroblockY, 1, 1,
                _motion[direction * 4 + 2], _motion[direction * 4 + 3], average);
            PredictFromField(reference, macroblockX, macroblockY, 1, 0,
                _motion[direction * 4 + 6], _motion[direction * 4 + 7], true);
            return;
        }
        int horizontal = _motion[direction * 4 + 0];
        int vertical = _motion[direction * 4 + 1];
        int sourceX = macroblockX * 16 + (horizontal >> 1);
        int sourceY = macroblockY * 16 + (vertical >> 1);
        bool halfX = (horizontal & 1) != 0;
        bool halfY = (vertical & 1) != 0;
        Interpolate(reference.Luma, reference.Width, _picture!.Luma, Width, sourceX, sourceY,
            macroblockX * 16, macroblockY * 16, 16, 16, halfX, halfY, average, 1, 1);

        int chromaHorizontal = horizontal / 2;
        int chromaVertical = vertical / 2;
        int chromaSourceX = macroblockX * 8 + (chromaHorizontal >> 1);
        int chromaSourceY = macroblockY * 8 + (chromaVertical >> 1);
        bool chromaHalfX = (chromaHorizontal & 1) != 0;
        bool chromaHalfY = (chromaVertical & 1) != 0;
        Interpolate(reference.ChromaBlue, reference.Width / 2, _picture!.ChromaBlue, Width / 2, chromaSourceX, chromaSourceY,
            macroblockX * 8, macroblockY * 8, 8, 8, chromaHalfX, chromaHalfY, average, 1, 1);
        Interpolate(reference.ChromaRed, reference.Width / 2, _picture!.ChromaRed, Width / 2, chromaSourceX, chromaSourceY,
            macroblockX * 8, macroblockY * 8, 8, 8, chromaHalfX, chromaHalfY, average, 1, 1);
    }

    /// <summary>
    /// Puts the prediction of one field of a macroblock into the picture. The field's lines are the even
    /// ones of the macroblock or the odd ones, and they come from one field of the reference picture.
    /// </summary>
    private void PredictFromField(Mpeg2VideoFrame reference, int macroblockX, int macroblockY, int rows,
        int field, int horizontal, int vertical, bool average)
    {
        // The field of the reference that the prediction comes from: the one of the same parity as the field being
        // written, unless the macroblock asks for the other one.
        int parity = field;
        int sourceX = macroblockX * 16 + (horizontal >> 1);
        int sourceY = 2 * (macroblockY * 8 + (vertical >> 1)) + parity;
        Interpolate(reference.Luma, reference.Width, _picture!.Luma, Width, sourceX, sourceY,
            macroblockX * 16, macroblockY * 16 + rows, 16, 8, (horizontal & 1) != 0, (vertical & 1) != 0, average, 2, 2);

        int chromaHorizontal = horizontal / 2;
        int chromaVertical = vertical / 2;
        int chromaSourceX = macroblockX * 8 + (chromaHorizontal >> 1);
        int chromaSourceY = 2 * (macroblockY * 4 + (chromaVertical >> 1)) + parity;
        bool chromaHalfX = (chromaHorizontal & 1) != 0;
        bool chromaHalfY = (chromaVertical & 1) != 0;
        Interpolate(reference.ChromaBlue, reference.Width / 2, _picture!.ChromaBlue, Width / 2, chromaSourceX, chromaSourceY,
            macroblockX * 8, macroblockY * 8 + rows, 8, 4, chromaHalfX, chromaHalfY, average, 2, 2);
        Interpolate(reference.ChromaRed, reference.Width / 2, _picture!.ChromaRed, Width / 2, chromaSourceX, chromaSourceY,
            macroblockX * 8, macroblockY * 8 + rows, 8, 4, chromaHalfX, chromaHalfY, average, 2, 2);
    }

    /// <summary>
    /// Copies a block out of a reference picture, reading between its pixels when the motion vector points at
    /// the half of a pel between them. The steps say how far apart the lines of the source and of the
    /// destination stand, which is two when the block belongs to one field of an interlaced picture.
    /// </summary>
    private static void Interpolate(byte[] source, int sourceWidth, byte[] destination, int destinationWidth,
        int sourceX, int sourceY, int destinationX, int destinationY, int width, int height, bool halfX, bool halfY,
        bool average, int sourceStep, int destinationStep)
    {
        for (int row = 0; row < height; row++)
        {
            int from = sourceY + row * sourceStep;
            int to = destinationY + row * destinationStep;
            for (int column = 0; column < width; column++)
            {
                int at = sourceX + column;
                int value = Sample(source, sourceWidth, at, from);
                if (halfX || halfY)
                {
                    int right = halfX ? Sample(source, sourceWidth, at + 1, from) : value;
                    int below = halfY ? Sample(source, sourceWidth, at, from + sourceStep) : value;
                    if (halfX && halfY)
                    {
                        int corner = Sample(source, sourceWidth, at + 1, from + sourceStep);
                        value = (value + right + below + corner + 2) >> 2;
                    }
                    else if (halfX) value = (value + right + 1) >> 1;
                    else value = (value + below + 1) >> 1;
                }
                int index = to * destinationWidth + destinationX + column;
                if (average) destination[index] = (byte)((destination[index] + value + 1) >> 1);
                else destination[index] = (byte)value;
            }
        }
    }

    /// <summary>Reads one sample of a reference picture, holding at its edge rather than reading past it.</summary>
    private static int Sample(byte[] source, int width, int x, int y)
    {
        int height = source.Length / width;
        if (x < 0) x = 0;
        else if (x >= width) x = width - 1;
        if (y < 0) y = 0;
        else if (y >= height) y = height - 1;
        return source[y * width + x];
    }

    /// <summary>
    /// Transforms a block of coefficients and puts it into the picture. An intra block carries the picture's
    /// own colour, a predicted block only the difference from the prediction. The step says how far apart
    /// the lines of the block stand, which is two when the block belongs to one field of the picture.
    /// </summary>
    private void WriteBlock(int[] coefficients, int offset, byte[] plane, int width, int x, int y, bool intra, int step)
    {
        _transform.Apply(coefficients, offset, _samples);
        for (int row = 0; row < 8; row++)
        {
            int index = (y + row * step) * width + x;
            for (int column = 0; column < 8; column++)
            {
                int value = _samples[row * 8 + column];
                int sum = intra ? value : plane[index + column] + value;
                plane[index + column] = (byte)Math.Clamp(sum, 0, 255);
            }
        }
    }

    /// <summary>
    /// Where one of a macroblock's blocks of light lands in the picture. A macroblock that uses the field
    /// transform keeps the picture's two fields apart, so its blocks spread over the lines of one field
    /// instead of over eight neighbouring lines.
    /// </summary>
    private void BlockPlacement(int block, int macroblockX, int macroblockY, out int x, out int y, out int step)
    {
        x = macroblockX * 16 + (block & 1) * 8;
        if (_interlacedDct != 0)
        {
            y = macroblockY * 16 + (block >> 1);
            step = 2;
        }
        else
        {
            y = macroblockY * 16 + (block >> 1) * 8;
            step = 1;
        }
    }

    // ---------------------------------------------------------------- the bits of a slice

    /// <summary>Reads the bits of a slice, most significant bit first.</summary>
    private struct Bits
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _position;

        public Bits(byte[] data, int start, int end)
        {
            _data = data;
            _position = start * 8;
            _end = end * 8;
        }

        public int BitsLeft => _end - _position;

        public int Position => _position;

        public int Read(int count)
        {
            int value = 0;
            int position = _position;
            int taken = 0;
            while (taken < count)
            {
                int offset = position & 7;
                int take = Math.Min(8 - offset, count - taken);
                int bits = (_data[position >> 3] >> (8 - offset - take)) & ((1 << take) - 1);
                value = (value << take) | bits;
                position += take;
                taken += take;
            }
            _position = position;
            return value;
        }

        public int ReadSigned(int count)
        {
            int value = Read(count);
            if (count > 0 && (value & (1 << (count - 1))) != 0) value -= 1 << count;
            return value;
        }

        /// <summary>
        /// Reads one of the standard's differences. The first of the bits gives the sign: when it is set the
        /// bits hold the value itself, and when it is clear they hold the value in ones' complement, so the
        /// difference is the number of bits' worth of ones less what was read.
        /// </summary>
        public int ReadDifference(int count)
        {
            int value = Read(count);
            if (count > 0 && (value & (1 << (count - 1))) == 0) value -= (1 << count) - 1;
            return value;
        }

        public int Peek(int count)
        {
            int value = 0;
            int position = _position;
            int taken = 0;
            while (taken < count)
            {
                int offset = position & 7;
                int take = Math.Min(8 - offset, count - taken);
                int index = position >> 3;
                int bits = index < _data.Length ? (_data[index] >> (8 - offset - take)) & ((1 << take) - 1) : 0;
                value = (value << take) | bits;
                position += take;
                taken += take;
            }
            return value;
        }

        public void Skip(int count) => _position += count;

        /// <summary>Whether every bit left in the slice is zero, which is how a slice's padding reads.</summary>
        public bool RestIsZero()
        {
            for (int position = _position; position < _end; position++)
            {
                int index = position >> 3;
                if (index >= _data.Length) break;
                int bit = (_data[index] >> (7 - (position & 7))) & 1;
                if (bit != 0) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// One of the standard's variable-length codes, read out of a flat table of the next sixteen bits.
    /// </summary>
    private sealed class Code
    {
        private readonly ushort[] _lookup;
        private readonly int _maxBits;

        public Code(int[] codes, int maxBits)
        {
            _maxBits = maxBits;
            _lookup = new ushort[1 << maxBits];
            for (int symbol = 0; symbol * 2 + 1 < codes.Length; symbol++)
            {
                int code = codes[symbol * 2];
                int length = codes[symbol * 2 + 1];
                int shift = maxBits - length;
                int first = code << shift;
                ushort entry = (ushort)((length << 8) | symbol);
                for (int fill = 0; fill < 1 << shift; fill++) _lookup[first + fill] = entry;
            }
        }

        public int Read(ref Bits bits)
        {
            ushort entry = _lookup[bits.Peek(_maxBits)];
            int length = entry >> 8;
            if (length == 0 || length > bits.BitsLeft) return -1;
            bits.Skip(length);
            return entry & 0xff;
        }
    }

    /// <summary>The inverse discrete cosine transform of the standard.</summary>
    private sealed class Transform
    {
        /// <summary>The cosine of the standard's transform, scaled so that the direct current term lands right.</summary>
        private static readonly double[] Cosines = BuildCosines();

        /// <summary>The lines of the block after the first half of the transform.</summary>
        private readonly double[] _lines = new double[64];

        private static double[] BuildCosines()
        {
            var cosines = new double[64];
            for (int u = 0; u < 8; u++)
            {
                double scale = 0.5 * (u == 0 ? 1 / Math.Sqrt(2) : 1);
                for (int x = 0; x < 8; x++)
                    cosines[u * 8 + x] = scale * Math.Cos((2 * x + 1) * u * Math.PI / 16);
            }
            return cosines;
        }

        /// <summary>
        /// Transforms the coefficients of one block into its samples, row by row. The transform works one way at
        /// a time: first along the lines of the block, then along the columns of the result.
        /// </summary>
        public void Apply(int[] coefficients, int offset, int[] samples)
        {
            for (int v = 0; v < 8; v++)
            {
                for (int column = 0; column < 8; column++)
                {
                    double line = 0;
                    for (int u = 0; u < 8; u++)
                    {
                        int coefficient = coefficients[offset + v * 8 + u];
                        if (coefficient != 0) line += coefficient * Cosines[u * 8 + column];
                    }
                    _lines[v * 8 + column] = line;
                }
            }
            for (int column = 0; column < 8; column++)
            {
                for (int row = 0; row < 8; row++)
                {
                    double sum = 0;
                    for (int v = 0; v < 8; v++)
                    {
                        double line = _lines[v * 8 + column];
                        if (line != 0) sum += line * Cosines[v * 8 + row];
                    }
                    samples[row * 8 + column] = (int)Math.Round(sum);
                }
            }
        }
    }

    // ---------------------------------------------------------------- the standard's tables

    /// <summary>The macroblock types of a P picture: the standard's table and the flags each one stands for.</summary>
    private static readonly int[] MacroblockTypePFlags =
    {
        BlockIntra,
        BlockForward | BlockPattern | BlockZeroMotion,
        BlockForward,
        BlockForward | BlockPattern,
        BlockIntra | BlockQuantiser,
        BlockQuantiser | BlockForward | BlockPattern | BlockZeroMotion,
        BlockQuantiser | BlockForward | BlockPattern,
    };

    /// <summary>The macroblock types of a B picture.</summary>
    private static readonly int[] MacroblockTypeBFlags =
    {
        BlockIntra,
        BlockBackward,
        BlockBackward | BlockPattern,
        BlockForward,
        BlockForward | BlockPattern,
        BlockForward | BlockBackward,
        BlockForward | BlockBackward | BlockPattern,
        BlockIntra | BlockQuantiser,
        BlockQuantiser | BlockBackward | BlockPattern,
        BlockQuantiser | BlockForward | BlockPattern,
        BlockQuantiser | BlockForward | BlockBackward | BlockPattern,
    };

    /// <summary>The frame rates the standard's frame rate code names.</summary>
    private static readonly double[] FrameRates =
    {
        0, 24000 / 1001.0, 24, 25, 30000 / 1001.0, 30, 50, 60000 / 1001.0, 60,
        0, 0, 0, 0, 0, 0, 0,
    };

    /// <summary>The quantiser values the standard's non-linear scale names.</summary>
    private static readonly int[] NonLinearQuantisers =
    {
        0, 1, 2, 3, 4, 5, 6, 7,
        8, 10, 12, 14, 16, 18, 20, 22,
        24, 28, 32, 36, 40, 44, 48, 52,
        56, 64, 72, 80, 88, 96, 104, 112,
    };
}
