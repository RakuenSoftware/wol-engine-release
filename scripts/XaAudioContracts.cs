using Godot;
using System;
using System.IO;

namespace Wol.Engine.Contracts;

/// <summary>
/// The native XA sound stream without game content: synthetic files of raw sectors hold constructed 4-bit ADPCM sound
/// groups whose decoded samples are known by construction. Mixed one stream frame per output frame, the samples come
/// out exactly, stereo and mono, at 37.8 and 18.9 kHz, with the prediction history running on from one sector to the
/// next; interleave plays one audio sector of each group, a subheader file and channel filter plays one of several
/// interleaved tracks up to its own end-of-file sector, the length follows the played sectors, seeking lands on its
/// frame with the history it would have had, an AudioStreamPlayer plays a stream to its end, and missing, partial and soundless files are refused.
/// Runs headless with the Dummy audio driver.
/// </summary>
public partial class XaAudioContracts : Node
{
    private const int Sector = 2352;
    private string _folder = "";
    private AudioStreamPlayer _player = null!;
    private bool _finished;
    private double _elapsed;

    private static byte[] Raw(byte submode, byte coding)
    {
        var sector = new byte[Sector];
        for (int i = 1; i <= 10; i++) sector[i] = 0xFF;
        sector[15] = 2;
        sector[16] = sector[20] = 1;
        sector[18] = sector[22] = submode; sector[19] = sector[23] = coding;
        return sector;
    }

    /// <summary>An audio sector whose 18 sound groups take each unit's filter and range, and each sample's nibble,
    /// from the given rules (group, unit, sample).</summary>
    private static byte[] Audio(byte coding, Func<int, int, (int Filter, int Range)> parameters, Func<int, int, int, int> nibble)
    {
        var sector = Raw(0x64, coding);
        for (int group = 0; group < 18; group++)
        {
            int at = 24 + group * 128;
            for (int unit = 0; unit < 8; unit++)
            {
                var (filter, range) = parameters(group, unit);
                byte parameter = (byte)(filter << 4 | range);
                // Units 0-3 are also kept at bytes 0-3 and 4-7 at 12-15, as recorded sound groups repeat them.
                sector[at + 4 + unit] = parameter;
                sector[at + (unit < 4 ? unit : unit + 8)] = parameter;
                for (int sample = 0; sample < 28; sample++)
                    sector[at + 16 + sample * 4 + unit / 2] |= (byte)((nibble(group, unit, sample) & 0x0F) << (unit & 1) * 4);
            }
        }
        return sector;
    }

    /// <summary>A stereo 37.8 kHz sector with no prediction (filter 0, range 12) whose samples are all value.</summary>
    private static byte[] Flat(int value) => Audio(0x01, (_, _) => (0, 12), (_, _, _) => value);

    private string Write(string name, params byte[][] sectors)
    {
        string path = Path.Combine(_folder, name);
        using var file = File.Create(path);
        foreach (var sector in sectors) file.Write(sector);
        return path;
    }

    /// <summary>A flat stereo sector of the given value on a subheader file and channel, marked end of file when eof.</summary>
    private static byte[] Track(int value, int file, int channel, bool eof = false)
    {
        var sector = Flat(value);
        sector[16] = sector[20] = (byte)file;
        sector[17] = sector[21] = (byte)channel;
        if (eof) { sector[18] |= 0x80; sector[22] |= 0x80; }
        return sector;
    }

    private static AudioStream Stream(string path, int interleave = 1, int file = -1, int channel = -1)
    {
        var stream = (AudioStream)ClassDB.Instantiate("AudioStreamXA");
        stream.Set("file", path);
        stream.Set("interleave", interleave);
        stream.Set("file_number", file);
        stream.Set("channel", channel);
        return stream;
    }

    /// <summary>Starts playback at from seconds and mixes frames with a rate scale that steps the resampler exactly one
    /// stream frame per output frame, so every output frame is a decoded sample. The resampler's cubic history leads
    /// with two silent frames, and it reports the last few frames before a stream's end as mixed only once the stream
    /// has ended, so frames stops at least six short of the end.</summary>
    private static Vector2[] Mix(AudioStreamPlayback playback, int rate, int frames, double from = 0)
    {
        playback.Start(from);
        float mix = AudioServer.GetMixRate(), scale = (float)(mix / rate);
        while ((double)(rate * scale) / mix < 1.0) scale = MathF.BitIncrement(scale);
        var mixed = playback.MixAudio(scale, frames + 2);
        if (mixed.Length != frames + 2 || mixed[0] != Vector2.Zero || mixed[1] != Vector2.Zero)
            throw new InvalidOperationException($"The resampler did not lead with its two frames of history: {mixed.Length} frames for {frames + 2}, {mixed[0] * 32768} {mixed[1] * 32768} {mixed[2] * 32768}.");
        return mixed[2..];
    }

    private static void Expect(Vector2 frame, int left, int right, string what)
    {
        if (frame.X != left / 32768f || frame.Y != right / 32768f)
            throw new InvalidOperationException($"{what}: decoded {frame.X * 32768},{frame.Y * 32768}, expected {left},{right}.");
    }

    private static void ExpectLength(AudioStream stream, int frames, int rate, string what)
    {
        if (Math.Abs(stream.GetLength() - (double)frames / rate) > 1e-9) throw new InvalidOperationException($"{what}: length {stream.GetLength()}, expected {frames}/{rate} s.");
    }

    public override void _Ready()
    {
        try
        {
            _folder = Path.Combine(Path.GetTempPath(), "wol-xa-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);

            // Stereo, 37.8 kHz, no prediction: a sample is its nibble shifted left by 12 - range. Each group lowers the
            // range by group % 4, each unit pair offsets the nibble, and right units carry the negated left nibble.
            var stereo = Stream(Write("stereo.xa", Audio(0x01, (group, _) => (0, 12 - group % 4),
                (group, unit, sample) => unit % 2 == 0 ? (sample + unit / 2) % 8 : -((sample + unit / 2) % 8))));
            ExpectLength(stereo, 2016, 37800, "one stereo sector");
            var mixed = Mix(stereo.InstantiatePlayback(), 37800, 2010);
            for (int frame = 0; frame < 2010; frame++)
            {
                int group = frame / 112, pair = frame % 112 / 28, sample = frame % 28, value = (sample + pair) % 8 << group % 4;
                Expect(mixed[frame], value, -value, $"stereo frame {frame}");
            }

            // Mono, 18.9 kHz, filter 1 (60/64 of the last sample), range 0: nibble 1 adds 4096 each step until the
            // sum clamps at 32767; the next sector's nibble 0 then decays from the carried history: 32767 * 60 / 64.
            var mono = Stream(Write("mono.xa",
                Audio(0x04, (_, _) => (1, 0), (_, _, _) => 1),
                Audio(0x04, (_, _) => (1, 0), (_, _, _) => 0)));
            ExpectLength(mono, 2 * 4032, 18900, "two mono sectors");
            mixed = Mix(mono.InstantiatePlayback(), 18900, 4033);
            int[] rising = { 4096, 7936, 11536, 14911 };
            for (int frame = 0; frame < rising.Length; frame++) Expect(mixed[frame], rising[frame], rising[frame], $"mono frame {frame}");
            Expect(mixed[4031], 32767, 32767, "mono clamp");
            Expect(mixed[4032], 30719, 30719, "history carried into the next sector");
            // A seek decodes the played sector before its own, so the history is the same as when played through.
            mixed = Mix(mono.InstantiatePlayback(), 18900, 1, 4032 / 18900.0);
            Expect(mixed[0], 30719, 30719, "history carried into a seek");

            // Eight flat stereo sectors valued 1..7 and -1 among data sectors: interleave picks audio sectors 0, n, 2n...
            var layout = new[] { Flat(1), Raw(0x08, 0), Flat(2), Flat(3), Raw(0x08, 0), Flat(4), Flat(5), Flat(6), Flat(7), Raw(0x08, 0), Flat(-1) };
            string groups = Write("groups.xa", layout);
            foreach (var (interleave, values) in new[] { (1, new[] { 1, 2, 3, 4, 5, 6, 7, -1 }), (3, new[] { 1, 4, 7 }), (4, new[] { 1, 5 }) })
            {
                var stream = Stream(groups, interleave);
                ExpectLength(stream, values.Length * 2016, 37800, $"interleave {interleave}");
                var playback = stream.InstantiatePlayback();
                mixed = Mix(playback, 37800, values.Length * 2016 - 6);
                for (int i = 0; i < values.Length; i++)
                {
                    Expect(mixed[i * 2016], values[i], values[i], $"interleave {interleave}, played sector {i} start");
                    Expect(mixed[i * 2016 + 2009], values[i], values[i], $"interleave {interleave}, played sector {i} end");
                }
                if (playback.MixAudio(1, 100).Length >= 100 || playback.IsPlaying()) throw new InvalidOperationException($"Interleave {interleave}: playback continued past its last sector.");
            }

            // Two tracks interleaved on channels 0 and 1 of file 1, each ending with its own end-of-file sector, then a
            // track on file 2. A channel filter plays its file and channel up to that channel's end of file; with no
            // filter every audio sector plays, as before.
            string tracks = Write("tracks.xa", Track(1, 1, 0), Track(-1, 1, 1), Track(2, 1, 0), Track(-2, 1, 1), Raw(0x08, 0),
                Track(3, 1, 0, eof: true), Track(-3, 1, 1), Track(4, 1, 0), Track(-4, 1, 1, eof: true), Track(5, 2, 0, eof: true), Track(-5, 1, 1));
            foreach (var (file, channel, interleave, values) in new[] {
                (1, 0, 1, new[] { 1, 2, 3 }), (1, 1, 1, new[] { -1, -2, -3, -4 }), (-1, 0, 1, new[] { 1, 2, 3 }), (2, -1, 1, new[] { 5 }),
                (2, 0, 1, new[] { 5 }), (1, 1, 2, new[] { -1, -3 }), (-1, -1, 1, new[] { 1, -1, 2, -2, 3, -3, 4, -4, 5, -5 }) })
            {
                string what = $"file {file} channel {channel} interleave {interleave}";
                var stream = Stream(tracks, interleave, file, channel);
                if (stream.Get("file_number").AsInt32() != file || stream.Get("channel").AsInt32() != channel) throw new InvalidOperationException($"{what}: the filter reads back.");
                ExpectLength(stream, values.Length * 2016, 37800, what);
                var playback = stream.InstantiatePlayback();
                mixed = Mix(playback, 37800, values.Length * 2016 - 6);
                for (int i = 0; i < values.Length; i++)
                {
                    Expect(mixed[i * 2016], values[i], values[i], $"{what}, played sector {i} start");
                    Expect(mixed[i * 2016 + 2009], values[i], values[i], $"{what}, played sector {i} end");
                }
                if (playback.MixAudio(1, 100).Length >= 100 || playback.IsPlaying()) throw new InvalidOperationException($"{what}: playback continued past its end of file.");
            }
            var absent = Stream(tracks, 1, 3, 0);
            if (absent.InstantiatePlayback() != null || absent.GetLength() != 0) throw new InvalidOperationException("A filter matching no sector must not play.");

            // Seeking lands on its frame: 10 frames into the third sector.
            var seeking = Stream(groups).InstantiatePlayback();
            mixed = Mix(seeking, 37800, 2016, (2 * 2016 + 10) / 37800.0);
            Expect(mixed[0], 3, 3, "seek into the third sector");
            Expect(mixed[2005], 3, 3, "seek, last frame of the third sector");
            Expect(mixed[2006], 4, 4, "seek, first frame of the fourth sector");

            foreach (var (name, path) in new[] {
                ("missing", Path.Combine(_folder, "missing.xa")),
                ("partial", Write("partial.xa", Flat(1), new byte[1])),
                ("soundless", Write("soundless.xa", Raw(0x08, 0), Raw(0x08, 0))) })
            {
                var refused = Stream(path);
                if (refused.InstantiatePlayback() != null || refused.GetLength() != 0) throw new InvalidOperationException($"A {name} file must not play.");
            }

            _player = new AudioStreamPlayer { Stream = Stream(groups, 4) };
            AddChild(_player);
            _player.Finished += () => _finished = true;
            _player.Play();
            if (!_player.Playing) throw new InvalidOperationException("The player did not start the stream.");
        }
        catch (Exception error) { Fail(error); }
    }

    public override void _Process(double delta)
    {
        if (_player == null) return;
        _elapsed += delta;
        if (!_finished && _elapsed < 5) return;
        try
        {
            if (!_finished || _player.Playing) throw new InvalidOperationException("The player did not finish the stream.");
            Directory.Delete(_folder, true);
            GD.Print("XA_AUDIO_CONTRACTS_OK: synthetic XA sectors decode to exact samples (stereo/mono, 37.8/18.9 kHz, carried history), interleave picks one sector per group, a file and channel filter plays one track to its end of file, length and seek follow the played sectors, a player finishes, missing/partial/soundless files are refused");
            _player = null!;
            GetTree().Quit();
        }
        catch (Exception error) { Fail(error); }
    }

    private void Fail(Exception error)
    {
        GD.PushError(error.ToString());
        _player = null!;
        GetTree().Quit(1);
    }
}
