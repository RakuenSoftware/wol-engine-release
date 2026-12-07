using System;
using System.Collections.Generic;
using System.Linq;
using Wol.Engine.Install.PS2;

internal static class PS2Contracts
{
    /// <summary>
    /// A synthetic dual-layer 2048-byte image: layer 0's volume (descriptor, root, SYSTEM.CNF, one file) ends at sector
    /// 24, so layer 1 starts at 8 with its descriptor at 24, and its root and file are addressed from that start.
    /// </summary>
    public static void CheckDisc()
    {
        const int VolumeSectors = 24, SecondLayer = VolumeSectors - 16, Sectors = SecondLayer + 20;
        var image = new byte[Sectors * PS2Disc.SectorSize];
        void Put(int sector, byte[] data) => Array.Copy(data, 0, image, sector * PS2Disc.SectorSize, Math.Min(data.Length, PS2Disc.SectorSize));
        byte[] Ascii(string text, int length) { var bytes = new byte[length]; Array.Fill(bytes, (byte)' '); System.Text.Encoding.ASCII.GetBytes(text).CopyTo(bytes, 0); return bytes; }
        byte[] Record(int sector, int size, string name, bool directory)
        {
            var record = new byte[33 + name.Length + (name.Length % 2 == 0 ? 1 : 0)];
            record[0] = (byte)record.Length;
            BitConverter.GetBytes(sector).CopyTo(record, 2);
            BitConverter.GetBytes(size).CopyTo(record, 10);
            record[25] = (byte)(directory ? 2 : 0);
            record[32] = (byte)name.Length;
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(record, 33);
            return record;
        }
        byte[] Descriptor(int volumeSectors)
        {
            var descriptor = new byte[PS2Disc.SectorSize];
            descriptor[0] = 1;
            System.Text.Encoding.ASCII.GetBytes("CD001").CopyTo(descriptor, 1);
            Ascii("PLAYSTATION", 32).CopyTo(descriptor, 8);
            Ascii("", 32).CopyTo(descriptor, 40);
            BitConverter.GetBytes(volumeSectors).CopyTo(descriptor, 80);
            Record(18, PS2Disc.SectorSize, "\0", true).CopyTo(descriptor, 156);
            return descriptor;
        }
        byte[] Root(params byte[][] records)
        {
            var root = new List<byte>();
            root.AddRange(Record(18, PS2Disc.SectorSize, "\0", true));
            root.AddRange(Record(18, PS2Disc.SectorSize, "\u0001", true));
            foreach (byte[] record in records) root.AddRange(record);
            return root.ToArray();
        }
        byte[] boot = System.Text.Encoding.ASCII.GetBytes("BOOT2 = cdrom0:\\TEST_000.00;1\r\nVER = 1.0\r\n");
        byte[] first = System.Text.Encoding.ASCII.GetBytes("layer zero file"), second = System.Text.Encoding.ASCII.GetBytes("layer one file");
        Put(16, Descriptor(VolumeSectors));
        Put(18, Root(Record(19, boot.Length, "SYSTEM.CNF;1", false), Record(20, first.Length, "FIRST.BIN;1", false)));
        Put(19, boot);
        Put(20, first);
        Put(SecondLayer + 16, Descriptor(Sectors - SecondLayer));
        Put(SecondLayer + 18, Root(Record(19, second.Length, "SECOND.BIN;1", false)));
        Put(SecondLayer + 19, second);
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "engine-ps2-disc-" + Guid.NewGuid().ToString("N")), path = System.IO.Path.Combine(folder, "disc.iso");
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.WriteAllBytes(path, image);
            string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var files = new Dictionary<string, string> { ["SYSTEM.CNF"] = Digest(boot), ["FIRST.BIN"] = Digest(first), ["SECOND.BIN"] = Digest(second) };
            var catalog = new PS2Catalog("Test", "", "BOOT2 = cdrom0:\\TEST_000.00;1", files);
            // The disc is reached through the console's own contract: a game never names the engine's disc.
            IPS2Disc disc = PS2Disc.Open(path, catalog);
            using (disc)
            {
                if (disc.SecondLayerStart != SecondLayer || System.Text.Encoding.ASCII.GetString(disc.ReadFile("FIRST.BIN")) != "layer zero file")
                    throw new InvalidOperationException("A PS2 disc reads layer 0's verified files and finds layer 1.");
                if (System.Text.Encoding.ASCII.GetString(disc.Read("SECOND.BIN", 6, 3)) != "one" || disc.PathAt(SecondLayer + 19) != "SECOND.BIN" || disc.SizeOf("SECOND.BIN") != second.Length)
                    throw new InvalidOperationException("A PS2 disc reads ranges of layer 1's files at their image sectors.");
                if (disc.SectorSize != 2048 || !disc.Sectors.ContainsKey("FIRST.BIN") || !disc.VerifiedFiles.Contains("FIRST.BIN"))
                    throw new InvalidOperationException("A PS2 disc reports its sectors and the files it has verified.");
                bool refused = false;
                try { disc.ReadFile("OTHER.BIN"); } catch (InvalidOperationException) { refused = true; }
                if (!refused) throw new InvalidOperationException("A PS2 disc refuses files outside its catalog.");
            }
            void Rejects(PS2Catalog other, string disk, string message)
            {
                try { using var opened = PS2Disc.Open(disk, other); }
                catch (System.IO.InvalidDataException)
                {
                    // A rejected image is closed at once: an exclusive open fails while any handle remains, and Windows
                    // cannot delete a file left open.
                    try { using var exclusive = new System.IO.FileStream(disk, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
                    catch (System.IO.IOException) { throw new InvalidOperationException("A rejected PS2 disc image is closed: " + message); }
                    return;
                }
                throw new InvalidOperationException(message);
            }
            using (var modified = PS2Disc.Open(path, catalog with { FileDigests = new Dictionary<string, string>(files) { ["SECOND.BIN"] = Digest(first) } }))
            {
                bool rejected = false;
                try { modified.Read("SECOND.BIN", 0, 1); } catch (System.IO.InvalidDataException) { rejected = true; }
                if (!rejected) throw new InvalidOperationException("A modified file is rejected before any part of it is read.");
            }
            Rejects(catalog with { BootLine = "BOOT2 = cdrom0:\\TEST_000.01;1" }, path, "Another disc's boot line is rejected.");
            Rejects(catalog with { VolumeIdentifier = "TEST" }, path, "Another volume is rejected.");
            string truncated = System.IO.Path.Combine(folder, "truncated.iso");
            System.IO.File.WriteAllBytes(truncated, image[..(image.Length - 1)]);
            Rejects(catalog, truncated, "An image that is not whole 2048-byte sectors is rejected.");
            string compressed = System.IO.Path.Combine(folder, "disc.chd");
            System.IO.File.WriteAllBytes(compressed, new byte[16]);
            Rejects(catalog, compressed, "Compressed images are rejected.");
        }
        finally { System.IO.Directory.Delete(folder, true); }
    }

    /// <summary>A synthetic PSS: one pack, a video packet to skip, and one private-stream-1 packet holding the SShd and
    /// SSbd headers and two interleaved channel blocks of unpredicted ADPCM (left all +7, right all -7, shift 0), which
    /// decode to +28672 and -28672 in turn; a stream without that audio is rejected.</summary>
    public static void CheckMovieAudio()
    {
        static byte[] Big(uint value) => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };
        var audio = new List<byte>();
        audio.AddRange(new byte[] { 0xff, 0xa1, 0, 0 });
        audio.AddRange("SShd"u8.ToArray());
        foreach (int value in new[] { 0x18, PS2MovieAudio.AdpcmCodec, 48000, 2, 16, -1, -1 }) audio.AddRange(BitConverter.GetBytes(value));
        audio.AddRange("SSbd"u8.ToArray());
        audio.AddRange(BitConverter.GetBytes(32));
        foreach (byte nibbles in new byte[] { 0x77, 0x99 })
        {
            audio.Add(0); audio.Add(0);
            for (int i = 0; i < 14; i++) audio.Add(nibbles);
        }
        var stream = new List<byte>();
        stream.AddRange(Big(0x000001ba)); stream.AddRange(new byte[] { 0x44, 0, 4, 0, 4, 1, 1, 0x22, 0x97, 0xf8 });
        stream.AddRange(Big(0x000001e0)); stream.AddRange(new byte[] { 0, 4, 0xde, 0xad, 0xbe, 0xef });
        stream.AddRange(Big(0x000001bd)); int size = 3 + audio.Count; stream.Add((byte)(size >> 8)); stream.Add((byte)size);
        stream.AddRange(new byte[] { 0x81, 0x80, 0 }); stream.AddRange(audio);
        stream.AddRange(Big(0x000001b9));
        // The sound is reached through the console's own contract: a game never names the engine's decoder.
        IPS2MovieAudio decoded = PS2MovieAudio.Decode(new System.IO.MemoryStream(stream.ToArray()));
        if (decoded.SampleRate != 48000 || decoded.Channels != 2 || decoded.Pcm.Length != 28 * 2 * 2)
            throw new InvalidOperationException("A PSS's audio header gives its rate and channels, and every frame decodes to 28 samples.");
        for (int i = 0; i < 28; i++)
            if (BitConverter.ToInt16(decoded.Pcm, i * 4) != 28672 || BitConverter.ToInt16(decoded.Pcm, i * 4 + 2) != -28672)
                throw new InvalidOperationException("Interleaved channel blocks decode to their own channels.");
        bool rejected = false;
        try { PS2MovieAudio.Decode(new System.IO.MemoryStream(new byte[] { 0, 0, 1, 0xb9 })); } catch (System.IO.InvalidDataException) { rejected = true; }
        if (!rejected) throw new InvalidOperationException("A movie without a PS2 audio track is rejected.");

        // A headerless streamed track: the same frames, channel blocks of the interleave in turn.
        var track = new List<byte>();
        foreach (byte nibbles in new byte[] { 0x77, 0x99, 0x77, 0x99 })
        {
            track.Add(0); track.Add(0);
            for (int i = 0; i < 14; i++) track.Add(nibbles);
        }
        IPS2MovieAudio streamed = PS2MovieAudio.Interleaved(track.ToArray(), 44100, 2, 16);
        if (streamed.SampleRate != 44100 || streamed.Channels != 2 || streamed.Pcm.Length != 2 * 28 * 2 * 2 || BitConverter.ToInt16(streamed.Pcm, 28 * 4 + 2) != -28672)
            throw new InvalidOperationException("A headerless track decodes at its given rate, its channels interleaved per block.");
        rejected = false;
        try { PS2MovieAudio.Interleaved(new byte[16], 48000, 2, 16); } catch (System.IO.InvalidDataException) { rejected = true; }
        if (!rejected) throw new InvalidOperationException("A headerless track shorter than one block per channel is rejected.");
    }

    /// <summary>
    /// A synthetic movie: one pack, the picture in its own elementary stream and the sound in the console's private
    /// stream one. The program's packets give the picture and the sound apart, the movie hands out the pictures in
    /// the order they are shown with the light they were given, and the sound of the movie is the track the console
    /// names last — the plain sixteen-bit one — decoded to its own samples.
    /// </summary>
    public static void CheckMovie()
    {
        byte[] video = Mpeg2Stream.Elementary();
        var samples = new List<byte>();
        for (int round = 0; round < 2; round++)
            for (int channel = 0; channel < 2; channel++)
                for (int sample = 0; sample < 256; sample++)
                    samples.AddRange(channel == 0 ? new byte[] { 1, 0 } : new byte[] { 0xff, 0xff });
        byte[] sound = Sound(PS2MovieAudio.SecondSoundTrack, PS2MovieAudio.PcmCodec, 48000, 2, 512, samples.ToArray());
        byte[] movie = Program(video, sound);

        // The program's packets give the picture and the sound apart, in the order the file writes them.
        using (var program = new PS2ProgramStream(new System.IO.MemoryStream(movie)))
        {
            if (!program.TryRead(out var picture) || !picture.IsPicture)
                throw new InvalidOperationException("The picture comes out of the program in its own stream.");
            if (!program.TryRead(out var track) || track.IsPicture || track.Track != PS2MovieAudio.SecondSoundTrack)
                throw new InvalidOperationException("The sound comes out of the program's private stream, under the track the console names it by.");
            if (program.TryRead(out _)) throw new InvalidOperationException("The program ends after its packets.");
        }

        using (var film = new PS2Movie(new System.IO.MemoryStream(movie)))
        {
            if (film.FrameRate != 30) throw new InvalidOperationException("The movie's own header says how fast its pictures come.");
            if (film.Sound.SampleRate != 48000 || film.Sound.Channels != 2)
                throw new InvalidOperationException("The movie's sound keeps the rate and the channels its header gives.");
            if (film.Sound.Pcm.Length != 2048)
                throw new InvalidOperationException("The movie's plain sound decodes to its own samples.");
            if (BitConverter.ToInt16(film.Sound.Pcm, 0) != 1 || BitConverter.ToInt16(film.Sound.Pcm, 2) != -1)
                throw new InvalidOperationException("The channel blocks of the movie's sound decode to their own channels, in turn.");
            if (!film.TryReadPicture(out var first) || first is not { } firstPicture)
                throw new InvalidOperationException("The movie hands out the first picture.");
            // the picture's bytes belong to the movie, so each one is read before the next is asked for
            Picture(firstPicture, Mpeg2Stream.FirstPicture);
            if (!film.TryReadPicture(out var second) || second is not { } secondPicture)
                throw new InvalidOperationException("The movie hands out the second picture.");
            Picture(secondPicture, Mpeg2Stream.SecondPicture);
            if (film.TryReadPicture(out _)) throw new InvalidOperationException("A movie of two pictures holds no third.");
        }

        // A movie that names only the first track plays that one.
        byte[] alone = Program(video, Sound(PS2MovieAudio.FirstSoundTrack, PS2MovieAudio.PcmCodec, 44100, 1, 512, samples.ToArray()));
        using (var film = new PS2Movie(new System.IO.MemoryStream(alone)))
        {
            if (film.Sound.SampleRate != 44100 || film.Sound.Channels != 1)
                throw new InvalidOperationException("A movie that names one track plays that track.");
        }
    }

    /// <summary>Checks the light of the four quadrants of a picture, as the movie hands it over in colour.</summary>
    private static void Picture(Wol.Engine.Media.MoviePicture picture, int[] light)
    {
        int[] xs = { 4, 20, 4, 20 }, ys = { 4, 4, 20, 20 };
        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            int index = (ys[quadrant] * picture.Width + xs[quadrant]) * 3;
            int expected = (298 * (light[quadrant] - 16) + 128) >> 8;
            if (picture.Rgb[index] != expected || picture.Rgb[index + 1] != expected || picture.Rgb[index + 2] != expected)
                throw new InvalidOperationException($"The colours of the quadrant {quadrant} are {picture.Rgb[index]},{picture.Rgb[index + 1]},{picture.Rgb[index + 2]}, expected {expected}.");
        }
    }

    /// <summary>Builds a sound track: the sub-stream header, the headers of the track and its own samples.</summary>
    private static byte[] Sound(int track, int codec, int rate, int channels, int interleave, byte[] data)
    {
        var output = new List<byte>();
        output.AddRange(new byte[] { 0xff, (byte)track, 0, 0 });
        output.AddRange("SShd"u8.ToArray());
        foreach (int value in new[] { 0x18, codec, rate, channels, interleave, -1, -1 }) output.AddRange(BitConverter.GetBytes(value));
        output.AddRange("SSbd"u8.ToArray());
        output.AddRange(BitConverter.GetBytes(data.Length));
        output.AddRange(data);
        return output.ToArray();
    }

    /// <summary>Builds the console's movie: one pack, the picture's packet and the sound's packets.</summary>
    private static byte[] Program(byte[] video, params byte[][] tracks)
    {
        var output = new List<byte>();
        void Big(uint value)
        {
            output.Add((byte)(value >> 24));
            output.Add((byte)(value >> 16));
            output.Add((byte)(value >> 8));
            output.Add((byte)value);
        }
        Big(0x000001ba);
        output.AddRange(new byte[] { 0x44, 0, 4, 0, 4, 1, 1, 0x22, 0x97, 0xf8 });
        Big(0x000001e0);
        int picture = video.Length + 16;
        output.Add((byte)(picture >> 8));
        output.Add((byte)picture);
        output.AddRange(new byte[] { 0x83, 0xc1, 0x0d });
        output.AddRange(new byte[] { 0x31, 0x00, 0x01, 0x22, 0x35, 0x11, 0x00, 0x01, 0x0a, 0xc5, 0x1e, 0x67, 0x06 });
        output.AddRange(video);
        foreach (byte[] track in tracks)
        {
            Big(0x000001bd);
            int size = 3 + track.Length;
            output.Add((byte)(size >> 8));
            output.Add((byte)size);
            output.AddRange(new byte[] { 0x81, 0x80, 0 });
            output.AddRange(track);
        }
        Big(0x000001b9);
        return output.ToArray();
    }
}
