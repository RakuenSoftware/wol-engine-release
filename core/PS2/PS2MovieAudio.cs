using System;
using System.Collections.Generic;
using System.IO;
using Wol.Engine.Media;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// A PlayStation 2 sound track: the sound of a movie (<see cref="Decode"/>) or a headerless streamed track's
/// (<see cref="Interleaved"/>, such as a game's voice streams).
/// <para>
/// A movie (PSS) is an MPEG program stream whose sound is in the console's private stream 1 rather than in an MPEG
/// audio stream, so general decoders see a silent movie. The sound of the movie is PS ADPCM or plain sixteen-bit
/// sound, and both are written the same way: blocks of the interleave size in turn, each a run of one channel's
/// samples, the blocks taking the channels in turn.
/// </para>
/// <para>
/// The payload of each private-stream-1 packet starts with a 4-byte sub-stream header naming the track; the payloads
/// of a track concatenated hold an <c>SShd</c> header (size, codec, sample rate, channels, interleave, loop points),
/// then <c>SSbd</c> and the data's size, then the data: for PS ADPCM a run of 16-byte frames (shift and filter,
/// flags, 28 4-bit samples) as the SPU decodes them, and for plain sound the samples themselves.
/// </para>
/// </summary>
public sealed class PS2MovieAudio : IPS2MovieAudio
{
    /// <summary>The PS ADPCM codec number in an <c>SShd</c> header.</summary>
    public const int AdpcmCodec = 0x10;

    /// <summary>The plain sixteen-bit sound codec number in an <c>SShd</c> header.</summary>
    public const int PcmCodec = 0x01;

    /// <summary>The console's first sound track, the one most discs name their sound by.</summary>
    public const int FirstSoundTrack = 0xa0;

    /// <summary>The console's second sound track, the one the console's own movies name their sound by.</summary>
    public const int SecondSoundTrack = 0xa1;

    private static readonly int[] Positive = { 0, 60, 115, 98, 122 }, Negative = { 0, 0, -52, -55, -60 };

    public int SampleRate { get; }
    public int Channels { get; }
    /// <summary>16-bit little-endian PCM, channels interleaved per sample.</summary>
    public byte[] Pcm { get; }
    public double Seconds => Pcm.Length / 2.0 / Channels / SampleRate;

    private PS2MovieAudio(int rate, int channels, byte[] pcm) { SampleRate = rate; Channels = channels; Pcm = pcm; }

    /// <summary>Demuxes and decodes a PSS's sound track. Throws when the stream has none or it is malformed.</summary>
    public static PS2MovieAudio Decode(Stream movie)
    {
        var tracks = new List<MemoryStream>();
        using (var program = new PS2ProgramStream(movie))
        {
            while (program.TryRead(out var part))
            {
                if (part.IsPicture) continue;
                int index = part.Track - FirstSoundTrack;
                if (index < 0) continue;
                while (tracks.Count <= index) tracks.Add(new MemoryStream());
                tracks[index].Write(part.Data);
            }
        }
        // a movie names one track; when it names the second one, that is the sound the console plays
        int chosen = tracks.Count > 1 && tracks[1].Length > 0 ? 1 : 0;
        if (tracks.Count == 0 || tracks[chosen].Length == 0) throw new InvalidDataException("The movie has no PS2 audio track.");
        var data = tracks[chosen].ToArray();
        if (data.Length < 0x28 || data[0] != 'S' || data[1] != 'S' || data[2] != 'h' || data[3] != 'd')
            throw new InvalidDataException("The movie has no PS2 audio track.");
        int headerSize = BitConverter.ToInt32(data, 4), codec = BitConverter.ToInt32(data, 8), rate = BitConverter.ToInt32(data, 12);
        int channels = BitConverter.ToInt32(data, 16), interleave = BitConverter.ToInt32(data, 20);
        int body = 8 + headerSize;
        if ((codec != AdpcmCodec && codec != PcmCodec) || rate <= 0 || channels is < 1 or > 2 || interleave <= 0
            || interleave % 16 != 0 || data.Length < body + 8
            || data[body] != 'S' || data[body + 1] != 'S' || data[body + 2] != 'b' || data[body + 3] != 'd')
            throw new InvalidDataException("The movie's audio header is not a sound track this decoder reads.");
        int bytes = Math.Min(BitConverter.ToInt32(data, body + 4), data.Length - body - 8);
        return codec == PcmCodec
            ? Plain(data, body + 8, bytes, rate, channels, interleave)
            : Adpcm(data, body + 8, bytes, rate, channels, interleave);
    }

    /// <summary>
    /// Decodes a headerless track: channel blocks of <paramref name="interleave"/> bytes in turn, each a run of 16-byte
    /// ADPCM frames, at <paramref name="rate"/>. A trailing partial round is dropped.
    /// </summary>
    public static PS2MovieAudio Interleaved(byte[] data, int rate, int channels, int interleave)
    {
        if (rate <= 0 || channels is < 1 or > 2 || interleave <= 0 || interleave % 16 != 0) throw new ArgumentOutOfRangeException(nameof(interleave), "An ADPCM track needs a rate, one or two channels and an interleave of whole frames.");
        if (data.Length < interleave * channels) throw new InvalidDataException("The ADPCM track is shorter than one block per channel.");
        return Adpcm(data, 0, data.Length, rate, channels, interleave);
    }

    /// <summary>
    /// Decodes plain sixteen-bit sound: channel blocks of <paramref name="interleave"/> bytes in turn, each a run of
    /// that channel's samples.
    /// </summary>
    private static PS2MovieAudio Plain(byte[] data, int start, int bytes, int rate, int channels, int interleave)
    {
        int samples = interleave / 2;
        int rounds = bytes / (interleave * channels);
        var pcm = new byte[rounds * samples * channels * 2];
        for (int round = 0; round < rounds; round++)
            for (int channel = 0; channel < channels; channel++)
            {
                int block = start + (round * channels + channel) * interleave;
                for (int sample = 0; sample < samples; sample++)
                {
                    int index = ((round * samples + sample) * channels + channel) * 2;
                    pcm[index] = data[block + sample * 2];
                    pcm[index + 1] = data[block + sample * 2 + 1];
                }
            }
        return new PS2MovieAudio(rate, channels, pcm);
    }

    private static PS2MovieAudio Adpcm(byte[] data, int start, int bytes, int rate, int channels, int interleave)
    {
        int rounds = bytes / (interleave * channels);
        int framesPerBlock = interleave / 16;
        var pcm = new byte[rounds * framesPerBlock * 28 * channels * 2];
        var history = new int[channels, 2];
        for (int round = 0; round < rounds; round++)
            for (int channel = 0; channel < channels; channel++)
            {
                int block = start + (round * channels + channel) * interleave;
                for (int frame = 0; frame < framesPerBlock; frame++)
                {
                    int at = block + frame * 16;
                    int shift = data[at] & 0xf, filter = Math.Min((data[at] >> 4) & 7, 4);
                    if (shift > 12) shift = 9;
                    for (int i = 0; i < 28; i++)
                    {
                        int nibble = (data[at + 2 + i / 2] >> ((i & 1) * 4)) & 0xf;
                        int sample = ((short)(nibble << 12) >> shift)
                            + ((history[channel, 0] * Positive[filter] + history[channel, 1] * Negative[filter] + 32) >> 6);
                        sample = Math.Clamp(sample, short.MinValue, short.MaxValue);
                        history[channel, 1] = history[channel, 0];
                        history[channel, 0] = sample;
                        int index = (((round * framesPerBlock + frame) * 28 + i) * channels + channel) * 2;
                        pcm[index] = (byte)sample;
                        pcm[index + 1] = (byte)(sample >> 8);
                    }
                }
            }
        return new PS2MovieAudio(rate, channels, pcm);
    }
}
