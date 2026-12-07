// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Wol.Engine.Media;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// A PlayStation 2 movie: the picture a <c>.PSS</c> file carries and the sound it carries.
/// <para>
/// The sound is read whole when the movie opens, so that the picture and the sound begin together; the picture is
/// then decoded as the file is read, in the order it is shown.
/// </para>
/// </summary>
public sealed class PS2Movie : IMovie
{
    private readonly Stream _source;
    private readonly PS2ProgramStream _stream;
    private readonly PS2MovieAudio _sound;
    private readonly Mpeg2VideoDecoder _decoder = new();
    private Mpeg2VideoFrame? _pending;
    private byte[] _rgb = Array.Empty<byte>();
    private bool _ended;

    /// <summary>The pictures a second, as the movie's own header gives them.</summary>
    public double FrameRate => _decoder.FrameRate;

    /// <summary>The sound the movie plays with.</summary>
    public IMovieSound Sound => _sound;

    /// <summary>How long the movie runs, in seconds.</summary>
    public double Seconds => _sound.Seconds;

    /// <summary>
    /// Opens the movie in the given stream. The stream is read twice: once for the sound, which is read whole, and
    /// once for the picture, so it must be seekable.
    /// </summary>
    public PS2Movie(Stream source)
    {
        _source = source;
        _sound = PS2MovieAudio.Decode(source);
        source.Position = 0;
        _stream = new PS2ProgramStream(source);
        // the movie's own header says how fast its pictures come, so the first of them is read now
        while (_stream.TryRead(out var part))
        {
            if (!part.IsPicture) continue;
            _decoder.Feed(part.Data, 0, part.Data.Length);
            break;
        }
        // the decoder reads that header as it looks for the first picture
        _decoder.TryDecodeFrame(out _pending);
    }

    /// <summary>Opens the movie at the given path.</summary>
    public static PS2Movie Open(string path) => new(File.OpenRead(path));

    /// <summary>
    /// Reads the next picture in the order the movie shows it. The picture's bytes belong to the movie and are
    /// replaced by the next one, so they are read before the next call.
    /// </summary>
    public bool TryReadPicture(out MoviePicture? picture)
    {
        picture = null;
        while (true)
        {
            Mpeg2VideoFrame? frame = _pending;
            _pending = null;
            if (frame == null) _decoder.TryDecodeFrame(out frame);
            if (frame != null)
            {
                int length = frame.Width * frame.Height * 3;
                if (_rgb.Length != length) _rgb = new byte[length];
                frame.WriteRgb(_rgb);
                picture = new MoviePicture(frame.Width, frame.Height, _rgb);
                return true;
            }
            if (!_stream.TryRead(out var part))
            {
                // the file is over: the pictures still to come are the ones the decoder holds back
                if (_ended) return false;
                _ended = true;
                _decoder.Finish();
                continue;
            }
            if (part.IsPicture) _decoder.Feed(part.Data, 0, part.Data.Length);
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        _source.Dispose();
    }
}
