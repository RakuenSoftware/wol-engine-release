using Godot;
using System;
using System.IO;

namespace Wol.Engine.Contracts;

/// <summary>
/// The native STR player without game content: a synthetic one-second stream of raw sectors holds two 32 by 16 frames
/// of flat colour (DC coefficients only), the first in a data-submode sector and the second in a video-submode one,
/// and silent stereo XA sound. Played in an ordinary VideoStreamPlayer at fixed 60 Hz, each frame shows its exact
/// colours once its sector is reached and is reported by number, picture and signal, the stream lasts its sectors at
/// double speed and finishes, and a file that is not whole raw sectors is refused. A second player reads the same
/// file with first_frame 2 (frame 1 is dropped) and a third from start sector 75 without sound (half a second, only
/// frame 2). Needs a rendering display.
/// </summary>
public partial class MovieContracts : Node
{
    private const int Sector = 2352;
    private VideoStreamPlayer _player = null!, _skipping = null!, _late = null!;
    private VideoStream _stream = null!, _skipped = null!;
    private readonly System.Collections.Generic.List<int> _signalled = new();
    private bool _finished;
    private int _frame;
    private string _path = "";

    /// <summary>One block coded as its 10-bit DC value and the end-of-block code.</summary>
    private static void Block(System.Collections.Generic.List<bool> bits, int dc)
    {
        for (int i = 9; i >= 0; i--) bits.Add(((dc & 0x3FF) >> i & 1) != 0);
        bits.Add(true); bits.Add(false);
    }

    /// <summary>A video sector holding a whole frame: two macroblocks side by side, (Y, Cr, Cb) DC values each.</summary>
    private static byte[] Video(int number, (int Y, int Cr, int Cb) left, (int Y, int Cr, int Cb) right, byte submode = 0x48)
    {
        var bits = new System.Collections.Generic.List<bool>();
        foreach (var (y, cr, cb) in new[] { left, right })
        {
            Block(bits, cr); Block(bits, cb);
            for (int i = 0; i < 4; i++) Block(bits, y);
        }
        var stream = new byte[8 + (bits.Count + 15) / 16 * 2 + 4];
        BitConverter.GetBytes((ushort)0x3800).CopyTo(stream, 2);
        BitConverter.GetBytes((ushort)1).CopyTo(stream, 4);
        BitConverter.GetBytes((ushort)2).CopyTo(stream, 6);
        for (int i = 0; i < bits.Count; i++)
            if (bits[i]) stream[8 + i / 16 * 2 + (i % 16 < 8 ? 1 : 0)] |= (byte)(0x80 >> (i % 8));
        var sector = Raw(submode, 0);
        BitConverter.GetBytes((ushort)0x0160).CopyTo(sector, 24);
        BitConverter.GetBytes((ushort)0x8001).CopyTo(sector, 26);
        BitConverter.GetBytes((ushort)0).CopyTo(sector, 28);
        BitConverter.GetBytes((ushort)1).CopyTo(sector, 30);
        BitConverter.GetBytes(number).CopyTo(sector, 32);
        BitConverter.GetBytes(stream.Length).CopyTo(sector, 36);
        BitConverter.GetBytes((ushort)32).CopyTo(sector, 40);
        BitConverter.GetBytes((ushort)16).CopyTo(sector, 42);
        stream.CopyTo(sector, 24 + 32);
        return sector;
    }

    private static byte[] Raw(byte submode, byte coding)
    {
        var sector = new byte[Sector];
        for (int i = 1; i <= 10; i++) sector[i] = 0xFF;
        sector[15] = 2;
        sector[16] = sector[20] = 1; sector[17] = sector[21] = 1;
        sector[18] = sector[22] = submode; sector[19] = sector[23] = coding;
        return sector;
    }

    public override void _Ready()
    {
        try
        {
            string folder = Path.Combine(Path.GetTempPath(), "wol-movie-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            _path = Path.Combine(folder, "fixture.str");
            using (var file = File.Create(_path))
            {
                // Grey on the left, red-heavy on the right; then the second frame swaps them at sector 75 (half a second).
                for (int i = 0; i < 150; i++)
                    file.Write(i == 0 ? Video(1, (200, 0, 0), (-400, 400, 0)) : i == 75 ? Video(2, (-400, 400, 0), (200, 0, 0), 0x42) : i % 8 == 7 ? Raw(0x64, 0x01) : Raw(0x08, 0));
            }
            string broken = Path.Combine(folder, "broken.str");
            File.WriteAllBytes(broken, new byte[Sector + 1]);
            var refused = new VideoStreamPlayer { Stream = (VideoStream)ClassDB.Instantiate("VideoStreamSTR") };
            refused.Stream.File = broken;
            AddChild(refused);
            refused.Play();
            if (refused.IsPlaying() || refused.GetStreamLength() != 0) throw new InvalidOperationException("A file that is not whole raw sectors must not play.");
            refused.QueueFree();

            var stream = (VideoStream)ClassDB.Instantiate("VideoStreamSTR");
            stream.File = _path;
            _stream = stream;
            stream.Connect("frame_shown", Callable.From((int number) => _signalled.Add(number)));
            _player = new VideoStreamPlayer { Stream = stream };
            AddChild(_player);
            _player.Finished += () => _finished = true;
            _player.Play();
            if ((int)stream.Call("get_frame") != -1) throw new InvalidOperationException("No frame is on screen before the first is reached.");

            _skipped = (VideoStream)ClassDB.Instantiate("VideoStreamSTR");
            _skipped.File = _path;
            _skipped.Set("first_frame", 2);
            _skipping = new VideoStreamPlayer { Stream = _skipped };
            AddChild(_skipping);
            _skipping.Play();

            var late = (VideoStream)ClassDB.Instantiate("VideoStreamSTR");
            late.File = _path;
            late.Set("start_sector", 75);
            late.Set("audio_channel", -2);
            _late = new VideoStreamPlayer { Stream = late };
            AddChild(_late);
            _late.Play();
            if (Math.Abs(_late.GetStreamLength() - 0.5) > 1e-9) throw new InvalidOperationException("A stream from sector 75 of 150 lasts half a second.");
            var outside = (VideoStream)ClassDB.Instantiate("VideoStreamSTR");
            outside.File = _path;
            outside.Set("start_sector", 150);
            var refusedStart = new VideoStreamPlayer { Stream = outside };
            AddChild(refusedStart);
            refusedStart.Play();
            if (refusedStart.IsPlaying()) throw new InvalidOperationException("A start sector past the file must not play.");
            refusedStart.QueueFree();
            if (Math.Abs(_player.GetStreamLength() - 1.0) > 1e-9) throw new InvalidOperationException("150 sectors last one second.");
            var texture = _player.GetVideoTexture();
            if (texture.GetWidth() != 32 || texture.GetHeight() != 16) throw new InvalidOperationException("The picture size comes from the first video sector.");
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private static void Expect(Image image, int x, Color colour, string what)
    {
        var pixel = image.GetPixel(x, 8);
        if (Math.Abs(pixel.R8 - colour.R8) > 1 || Math.Abs(pixel.G8 - colour.G8) > 1 || Math.Abs(pixel.B8 - colour.B8) > 1)
            throw new InvalidOperationException($"{what}: pixel {x} is {pixel.R8},{pixel.G8},{pixel.B8}, expected {colour.R8},{colour.G8},{colour.B8}");
    }

    public override void _Process(double delta)
    {
        if (_player == null) return;
        try
        {
            _frame++;
            // Y = DC * 2 / 8 + 128; R = Y + 1.402 Cr, G = Y - 0.7143 Cr, B = Y (chroma likewise DC * 2 / 8).
            Color grey = Color.Color8(178, 178, 178), red = Color.Color8(168, 0, 28);
            if (_frame == 15)
            {
                var image = _player.GetVideoTexture().GetImage();
                Expect(image, 4, grey, "first frame, left"); Expect(image, 20, red, "first frame, right");
                if ((int)_stream.Call("get_frame") != 1 || (int)_stream.Call("get_frames_shown") != 1) throw new InvalidOperationException("Frame 1 is reported on screen.");
                var picture = (Image)_stream.Call("get_picture");
                Expect(picture, 4, grey, "first picture, left");
                if ((int)_skipped.Call("get_frame") != -1) throw new InvalidOperationException("first_frame 2 drops frame 1.");
            }
            if (_frame == 50)
            {
                var image = _player.GetVideoTexture().GetImage();
                Expect(image, 4, red, "second frame, left"); Expect(image, 20, grey, "second frame, right");
                if ((int)_stream.Call("get_frame") != 2 || (int)_stream.Call("get_frames_shown") != 2) throw new InvalidOperationException("Frame 2, a video-submode sector, is reported on screen.");
                if ((int)_skipped.Call("get_frame") != 2 || (int)_skipped.Call("get_frames_shown") != 1) throw new InvalidOperationException("first_frame 2 shows only frame 2.");
                Expect(_skipping.GetVideoTexture().GetImage(), 4, red, "first_frame 2, left");
                Expect(_late.GetVideoTexture().GetImage(), 4, red, "start sector 75, left");
                if (_late.IsPlaying()) throw new InvalidOperationException("A stream from sector 75 finishes after half a second.");
            }
            if (_frame < 70) return;
            if (!_finished || _player.IsPlaying()) throw new InvalidOperationException("The stream finishes after its last sector.");
            if (string.Join(",", _signalled) != "1,2") throw new InvalidOperationException($"frame_shown signalled {string.Join(",", _signalled)}, expected 1,2.");
            Directory.Delete(Path.GetDirectoryName(_path)!, true);
            GD.Print("MOVIE_CONTRACTS_OK: synthetic STR frames in data and video sectors decode to exact colours in a VideoStreamPlayer at the disc's rate and are reported by number, picture and signal; first_frame drops earlier frames, start_sector shortens the stream, silent XA mixes, playback finishes, partial sectors and starts past the end are refused");
            _player = null!;
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); _player = null!; GetTree().Quit(1); }
    }
}
