// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Wol.Engine.PS1;

/// <summary>
/// One PlayStation STR stream as raw 2352-byte sectors , read in disc order.
/// Video sectors (submode type data/video, user data starting 60 01 01 80) carry chunks of one MDEC frame; audio
/// sectors (submode type audio) carry 18 XA ADPCM sound groups. The stream plays at 150 sectors per second (double
/// speed), so every sector has a time: frame and audio timing come from sector positions, not from a fixed rate.
/// </summary>
public sealed class Ps1StrStream
{
    public const int RawSector = 2352, SectorsPerSecond = 150, ChunkData = 2016, ChunkOffset = 56;
    private readonly byte[] _raw;
    private int _sector;
    private byte[]? _frame;
    private int _frameNumber = -1, _frameSize, _chunks, _received;
    private readonly Ps1XaAdpcm _audio = new();
    private int _audioChannel = -1;

    private readonly int _firstFrame;
    private readonly bool _withAudio, _filtered;

    public Ps1StrStream(byte[] rawSectors) : this(rawSectors, 0, 0, -1) { }

    /// <summary>
    /// A stream read the way the field movie decoder starts it (800a7218 -> 801d37cc): from sector
    /// <paramref name="startSector"/>; video sectors of frames before <paramref name="firstFrame"/> are dropped (the sector
    /// filter 801d6040) but still take their read time; XA audio of channel <paramref name="audioChannel"/> is decoded
    /// (the CD filter 801d3928: file 1, that channel), none when it is -2, the first channel met when -1.
    /// Times and <see cref="Position"/> count from the start sector.
    /// </summary>
    public Ps1StrStream(byte[] rawSectors, int startSector, int firstFrame, int audioChannel)
    {
        if (rawSectors.Length == 0 || rawSectors.Length % RawSector != 0) throw new InvalidDataException("An STR stream is a whole number of raw 2352-byte sectors.");
        _raw = rawSectors;
        Sectors = rawSectors.Length / RawSector;
        if (startSector < 0 || startSector >= Sectors) throw new InvalidDataException($"STR start sector {startSector} is outside the stream's {Sectors} sectors.");
        Start = _sector = startSector; _firstFrame = firstFrame; _withAudio = audioChannel != -2; _filtered = audioChannel >= 0; _audioChannel = _filtered ? audioChannel : -1;
    }

    /// <summary>The first frame the sector filter keeps (801d37cc's start frame, 801e8984).</summary>
    public int FirstFrame => _firstFrame;
    /// <summary>801d37cc's last frame (801d68cc): the decoder fades the XA audio out from three frames before it
    /// (801d3fd8..801d4018). The field movie loop also ends there (800a8098); the boot movie's frame callback (800768d8).</summary>
    public int LastFrame { get; init; } = int.MaxValue;
    /// <summary>Total sectors of the file; <see cref="Start"/> is the first one read.</summary>
    public int Sectors { get; }
    public int Start { get; }
    /// <summary>Sectors read since <see cref="Start"/>; <see cref="Length"/> at the end.</summary>
    public int Position => _sector - Start;
    public int Length => Sectors - Start;
    public bool Finished => _sector >= Sectors;
    /// <summary>Sample rate of the stream's XA audio (37800 or 18900); 0 before the first audio sector.</summary>
    public int AudioRate { get; private set; }
    public bool AudioStereo { get; private set; }

    /// <summary>
    /// Reads sectors until a whole video frame is assembled or the stream ends. Decoded audio of the sectors read is
    /// appended to <paramref name="audio"/> as interleaved stereo (mono is duplicated to both sides).
    /// Returns the frame's bitstream, or null at the end.
    /// </summary>
    public StrFrame? Next(List<short> audio)
    {
        while (_sector < Sectors)
        {
            int at = _sector * RawSector; int index = _sector++;
            var sector = _raw.AsSpan(at, RawSector);
            byte submode = sector[18];
            int type = submode & 0x0e;
            if (type == 0x04)
            {
                // XA audio: only one channel (the first one met) belongs to the movie.
                int channel = sector[17];
                if (!_withAudio || _filtered && sector[16] != 1) continue;
                if (_audioChannel < 0) _audioChannel = channel;
                if (channel != _audioChannel) continue;
                byte coding = sector[19];
                if ((coding & 0x30) != 0) throw new InvalidDataException($"STR sector {index}: 8-bit XA audio is not a movie format.");
                int rate = (coding & 0x04) != 0 ? 18900 : 37800; bool stereo = (coding & 0x01) != 0;
                if (AudioRate != 0 && (rate != AudioRate || stereo != AudioStereo)) throw new InvalidDataException($"STR sector {index}: audio format changes inside the stream.");
                AudioRate = rate; AudioStereo = stereo;
                _audio.DecodeSector(sector.Slice(24, 2304), stereo, audio);
                continue;
            }
            if (type is not (0x08 or 0x02)) continue;
            if (BinaryPrimitives.ReadUInt32LittleEndian(sector[24..]) != 0x80010160) continue;
            int chunk = BinaryPrimitives.ReadUInt16LittleEndian(sector[28..]), chunks = BinaryPrimitives.ReadUInt16LittleEndian(sector[30..]);
            int number = BinaryPrimitives.ReadInt32LittleEndian(sector[32..]), size = BinaryPrimitives.ReadInt32LittleEndian(sector[36..]);
            int width = BinaryPrimitives.ReadUInt16LittleEndian(sector[40..]), height = BinaryPrimitives.ReadUInt16LittleEndian(sector[42..]);
            if (chunks <= 0 || chunk >= chunks || size <= 0 || size > chunks * ChunkData || width <= 0 || height <= 0 || width > 1024 || height > 512)
                throw new InvalidDataException($"STR sector {index}: invalid video chunk header.");
            if (number < _firstFrame) continue;
            if (number != _frameNumber)
            {
                _frame = new byte[chunks * ChunkData]; _frameNumber = number; _frameSize = size; _chunks = chunks; _received = 0;
                Width = width; Height = height;
            }
            else if (chunks != _chunks || size != _frameSize) throw new InvalidDataException($"STR sector {index}: frame {number} changes its size between chunks.");
            sector.Slice(ChunkOffset, ChunkData).CopyTo(_frame.AsSpan(chunk * ChunkData));
            _received++;
            if (_received == chunks)
            {
                var data = _frame!.AsSpan(0, size).ToArray(); _frame = null;
                return new StrFrame(number, Width, Height, data, index - Start);
            }
        }
        return null;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
}

/// <summary>One assembled MDEC frame; <see cref="LastSector"/> is the sector (counted from the stream's start sector) that completed it (its presentation time).</summary>
public sealed record StrFrame(int Number, int Width, int Height, byte[] Bitstream, int LastSector)
{
    public double Time => (double)(LastSector + 1) / Ps1StrStream.SectorsPerSecond;
}

/// <summary>
/// CD-XA ADPCM (4-bit): 18 sound groups of 128 bytes per 2304-byte sector, each group 8 sound units of 28 samples
/// with a (filter, shift) parameter byte; in stereo even units are left and odd units right.
/// </summary>
public sealed class Ps1XaAdpcm
{
    private static readonly int[] F0 = { 0, 60, 115, 98, 122 }, F1 = { 0, 0, -52, -55, -60 };
    private int _l1, _l2, _r1, _r2;

    public void Reset() { _l1 = _l2 = _r1 = _r2 = 0; }

    /// <summary>Decodes one sector's 2304 audio bytes, appending interleaved stereo samples.</summary>
    public void DecodeSector(ReadOnlySpan<byte> data, bool stereo, List<short> output)
    {
        Span<short> left = stackalloc short[28 * 8], right = stackalloc short[28 * 8];
        for (int group = 0; group < 18; group++)
        {
            var g = data.Slice(group * 128, 128);
            if (stereo)
            {
                for (int unit = 0; unit < 4; unit++)
                {
                    Unit(g, unit * 2, false, ref _l1, ref _l2, left.Slice(unit * 28, 28));
                    Unit(g, unit * 2 + 1, true, ref _r1, ref _r2, right.Slice(unit * 28, 28));
                }
                for (int i = 0; i < 112; i++) { output.Add(left[i]); output.Add(right[i]); }
            }
            else
            {
                for (int unit = 0; unit < 8; unit++) Unit(g, unit, (unit & 1) != 0, ref _l1, ref _l2, left.Slice(unit * 28, 28));
                for (int i = 0; i < 224; i++) { output.Add(left[i]); output.Add(left[i]); }
            }
        }
    }

    private static void Unit(ReadOnlySpan<byte> group, int unit, bool high, ref int s1, ref int s2, Span<short> output)
    {
        byte parameter = group[4 + unit];
        int shift = 12 - (parameter & 15), filter = parameter >> 4;
        if (filter > 4) filter = 0;
        if (shift < 0) shift = 0;
        int f0 = F0[filter], f1 = F1[filter], word = unit >> 1;
        for (int j = 0; j < 28; j++)
        {
            int d = group[16 + word + j * 4];
            int t = high ? (sbyte)(d & 0xf0) >> 4 : (sbyte)(d << 4) >> 4;
            int s = (t << shift) + ((s1 * f0 + s2 * f1 + 32) >> 6);
            s2 = s1; s1 = Math.Clamp(s, short.MinValue, short.MaxValue);
            output[j] = (short)s1;
        }
    }
}
