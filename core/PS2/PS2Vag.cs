// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// Decoder for PlayStation 2 SPU2 VAG (<c>VAGp</c>) sound samples and raw 16-byte SPU2 ADPCM blocks.
/// </summary>
public sealed class PS2Vag
{
    public const int HeaderSize = 48;
    public const int BlockBytes = 16;
    public const int SamplesPerBlock = 28;

    private static readonly int[] FilterPos = { 0, 60, 115, 98, 122 };
    private static readonly int[] FilterNeg = { 0, 0, -52, -55, -60 };

    public uint Version { get; }
    public int SampleRate { get; }
    public string Name { get; }
    public short[] Samples { get; }
    /// <summary>Sample index where the loop starts, or <c>-1</c> if the sample does not loop.</summary>
    public int LoopStartSample { get; }
    /// <summary>Sample index where the loop ends (exclusive), or <c>-1</c> if the sample does not loop.</summary>
    public int LoopEndSample { get; }

    private PS2Vag(uint version, int sampleRate, string name, short[] samples, int loopStartSample, int loopEndSample)
    {
        Version = version;
        SampleRate = sampleRate;
        Name = name;
        Samples = samples;
        LoopStartSample = loopStartSample;
        LoopEndSample = loopEndSample;
    }

    /// <summary>Parses and decodes a <c>VAGp</c> sound file.</summary>
    public static PS2Vag Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || data[0] != (byte)'V' || data[1] != (byte)'A' || data[2] != (byte)'G' || data[3] != (byte)'p')
            throw new InvalidDataException("Not a PS2 VAGp sound file.");

        uint version = BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
        int dataSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data[12..16]);
        int sampleRate = (int)BinaryPrimitives.ReadUInt32BigEndian(data[16..20]);
        if (sampleRate <= 0) throw new InvalidDataException("Invalid VAGp sample rate.");

        int nameLen = 0;
        while (nameLen < 16 && data[32 + nameLen] != 0) nameLen++;
        string name = Encoding.ASCII.GetString(data.Slice(32, nameLen));

        int available = data.Length - HeaderSize;
        int payloadLen = dataSize > 0 ? Math.Min(dataSize, available) : available;
        short[] pcm = DecodeAdpcmBlocks(data.Slice(HeaderSize, payloadLen), out int loopStart, out int loopEnd);
        return new PS2Vag(version, sampleRate, name, pcm, loopStart, loopEnd);
    }

    /// <summary>
    /// Decodes a sequence of 16-byte SPU2 ADPCM blocks into 16-bit signed PCM samples,
    /// recording any SPU2 loop-start (<c>0x04</c>) and loop-end (<c>0x01</c>) flags.
    /// </summary>
    public static short[] DecodeAdpcmBlocks(ReadOnlySpan<byte> adpcm, out int loopStartSample, out int loopEndSample)
    {
        int blockCount = adpcm.Length / BlockBytes;
        short[] pcm = new short[blockCount * SamplesPerBlock];
        int s1 = 0, s2 = 0;
        loopStartSample = -1;
        loopEndSample = -1;
        int written = 0;

        for (int b = 0; b < blockCount; b++)
        {
            var block = adpcm.Slice(b * BlockBytes, BlockBytes);
            int predict = (block[0] >> 4) & 0x0F;
            int shift = block[0] & 0x0F;
            if (predict >= FilterPos.Length) predict = 0;
            if (shift > 12) shift = 9;
            byte flags = block[1];
            if ((flags & 0x04) != 0 && loopStartSample < 0) loopStartSample = written;
            if (flags == 0x07) break;

            int f0 = FilterPos[predict];
            int f1 = FilterNeg[predict];
            for (int i = 0; i < 14; i++)
            {
                byte packed = block[2 + i];
                for (int n = 0; n < 2; n++)
                {
                    int nibble = n == 0 ? (packed & 0x0F) : (packed >> 4);
                    if (nibble >= 8) nibble -= 16;
                    int sample = (nibble << 12) >> shift;
                    sample += (s1 * f0 + s2 * f1 + 32) >> 6;
                    sample = Math.Clamp(sample, short.MinValue, short.MaxValue);
                    s2 = s1;
                    s1 = sample;
                    pcm[written++] = (short)sample;
                }
            }
            if ((flags & 0x01) != 0)
            {
                if ((flags & 0x02) != 0) loopEndSample = written;
                break;
            }
        }
        if (written < pcm.Length) Array.Resize(ref pcm, written);
        return pcm;
    }
}
