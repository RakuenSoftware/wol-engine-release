// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// The program stream of a PlayStation 2 movie: the packs and the packets of a <c>.PSS</c> file, read as the picture
/// they carry and the sound tracks they carry.
/// <para>
/// The picture sits in an elementary stream of its own (0x1E0 to 0x1EF) and the sound in the console's private
/// stream one (0x1BD), whose packets begin with a four-byte sub-stream header naming the track the sound belongs to
/// (0xA0 to 0xAF). Both come out of the file in the order they are written, so the picture's bytes and the sound's
/// bytes can be read side by side.
/// </para>
/// </summary>
public sealed class PS2ProgramStream : IDisposable
{
    private const uint PackStart = 0x000001ba;
    private const uint PrivateStreamOne = 0x000001bd;
    private const uint ProgramEnd = 0x000001b9;

    /// <summary>One part of a movie: the picture's stream or a sound track's bytes.</summary>
    public readonly struct Part
    {
        /// <summary>Whether the part holds the picture.</summary>
        public bool IsPicture { get; }

        /// <summary>The sound track the part belongs to; meaningless for a picture.</summary>
        public int Track { get; }

        /// <summary>The bytes of the part.</summary>
        public byte[] Data { get; }

        internal Part(bool isPicture, int track, byte[] data)
        {
            IsPicture = isPicture;
            Track = track;
            Data = data;
        }
    }

    private readonly Stream _source;
    private readonly BinaryReader _reader;
    private bool _closed;

    public PS2ProgramStream(Stream source)
    {
        _source = source;
        _reader = new BinaryReader(source, System.Text.Encoding.UTF8, true);
    }

    /// <summary>Reads the next part of the movie. Returns false when the file holds nothing more.</summary>
    public bool TryRead(out Part part)
    {
        part = default;
        while (true)
        {
            if (_closed) throw new ObjectDisposedException(nameof(PS2ProgramStream));
            if (_source.Position + 4 > _source.Length) return false;
            byte[] code = _reader.ReadBytes(4);
            if (code.Length < 4) return false;
            uint stream = (uint)((code[0] << 24) | (code[1] << 16) | (code[2] << 8) | code[3]);
            if (stream == ProgramEnd) return false;
            if (stream == PackStart)
            {
                // the pack header: ten bytes, the last three bits of which count stuffing bytes
                byte[] pack = _reader.ReadBytes(10);
                if (pack.Length < 10 || (pack[0] & 0xc0) != 0x40) throw new InvalidDataException("The movie is not an MPEG-2 program stream.");
                _source.Position += pack[9] & 7;
                continue;
            }
            if ((stream >> 8) != 1 || stream < 0x1bb) throw new InvalidDataException("The movie's packet stream is broken.");
            byte[] size = _reader.ReadBytes(2);
            if (size.Length < 2) throw new InvalidDataException("The movie's last packet is truncated.");
            int length = (size[0] << 8) | size[1];
            long end = _source.Position + length;
            if (end > _source.Length) throw new InvalidDataException("The movie's last packet is truncated.");
            // the packet's own header: two flags and the length of the header data that follows them
            _source.Position += 2;
            byte[] headerLength = _reader.ReadBytes(1);
            if (headerLength.Length < 1) throw new InvalidDataException("The movie's last packet is truncated.");
            _source.Position += headerLength[0];
            if (_source.Position > end)
            {
                // the packet's own header runs past the packet: nothing is left of it to read
                _source.Position = end;
                continue;
            }
            int payload = (int)(end - _source.Position);
            if (stream == PrivateStreamOne)
            {
                // the console's sub-stream header names the track the sound belongs to
                byte[] sub = _reader.ReadBytes(4);
                if (sub.Length == 4 && sub[0] == 0xff && sub[1] >= 0xa0 && sub[1] <= 0xaf)
                {
                    part = new Part(false, sub[1], _reader.ReadBytes(payload - 4));
                    return true;
                }
                _source.Position = end;
                continue;
            }
            if (stream >= 0x1e0 && stream <= 0x1ef)
            {
                part = new Part(true, 0, _reader.ReadBytes(payload));
                return true;
            }
            _source.Position = end;
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _reader.Dispose();
    }
}
