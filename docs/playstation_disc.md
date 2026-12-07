# PlayStation discs

`runtime/install/PlayStationDisc.cs` gives installers the files they consume from the player's own PlayStation disc. It enforces the real-disc-only rule shared by the engine's PlayStation consumers.

**The console's own surface.** Each console's disc reader is a portable assembly of its own, so a game that is not for that console never references it:

| Assembly | Types | Games |
|---|---|---|
| `WolEngine.Core` | `Wol.Engine.Install.PlayStationDisc` (the PlayStation disc) | every PlayStation game |
| `WolEngine.PS2` | `Wol.Engine.Install.PS2.IPS2Disc`, `PS2Disc`, `PS2Catalog`, `IPS2MovieAudio`, `PS2MovieAudio`, `PS2ProgramStream`, `PS2Movie` | PlayStation 2 games only |

A game reaches its console's disc through the console's own contract (`IPS2Disc`) and names the engine's implementation only where it opens the disc. The PlayStation 2's reader is `PS2Disc`, which reads a 2048-byte DVD image; `PS2Catalog` is what a game accepts of the disc (its title, the volume it reports, the boot line it carries and the digest of every file it reads). `IPS2MovieAudio` is the console's own sound: a movie's private stream and a headerless voice track, decoded to PCM.

`core/PS2/WolEngine.PS2.csproj` is an ordinary .NET library with no Godot or host backend dependency, like the portable core. The SDK carries it as `portable/{Debug,Release}/WolEngine.PS2.dll` with `WolEngine.PS2.props` beside it; a PlayStation 2 game imports that props file, and no other game does.

**Images.** The PlayStation reader opens a raw 2352-byte MODE2 image: a BIN, or a CUE sheet naming a single file with one MODE2/2352 track. The PlayStation 2's reader opens a DVD image of 2048 bytes per sector. A CHD image is compressed, so both are rejected with the conversion that gives them what they read: `chdman extractcd -i disc.chd -o disc.cue`. For the retail PlayStation 2 disc that writes a BIN of 2048-byte sectors, which is what the second reader takes.

**Identity.** It reads the ISO 9660 primary volume descriptor and file tree, then checks:
- the system identifier is `PLAYSTATION`;
- the volume identifier matches the catalog;
- the start of `SYSTEM.CNF`'s boot line matches the catalog.

**Verified reads.** A game supplies a `PlayStationDisc.Catalog`: its title for messages, the volume identifier, the boot line, and SHA-256 digests of every file it reads.
- `ReadFile` reads Form 1 file bytes.
- `CopyStream` copies the raw sectors of streamed XA/MDEC files. Its digest covers bytes 16–2352 of each sector, excluding the address header.
- Both refuse files outside the catalog and reject any file whose digest differs.
- `VerifiedFiles` lists what was read.

**Lookup.** `PathAt` maps a sector to its file for game tables that address files by LBA.

The engine contracts exercise it with a synthetic image.

## Movies

The PlayStation 2's movies are MPEG-2 program streams: see [PlayStation 2 movies](ps2_movie.md) for the container, the
picture and the sound, and [MPEG-2 video](mpeg2_video.md) for the decoder the picture is read with.

`VideoStreamSTR` (native, `native/src/video_stream_str.cpp`) is a `VideoStream` that Godot's ordinary
`VideoStreamPlayer` plays from an STR movie kept as raw sectors, as `CopyStream` installs it. Set its `file` to the
installed stream: `var movie = (VideoStream)ClassDB.Instantiate("VideoStreamSTR"); movie.File = path;`.

- Playback reads the sectors at the disc's double speed (150 a second) as time advances, so a stream lasts its
  sector count / 150 seconds and keeps the disc's own interleaving of picture and sound.
- Video sectors (video or data submode, user data starting with the 0x0160 chunk status word; games mark them
  either way) carry frame chunks; a frame is shown once its last chunk has arrived. Frames are MDEC bitstream
  version 2 (10-bit DC, MPEG-1 run/level codes, macroblocks down each column), decoded in
  `native/src/playstation_movie.cpp` with no Godot types. Other bitstream versions are skipped, keeping the
  previous picture.
- Audio sectors are XA ADPCM (4-bit, mono or stereo, 37.8 or 18.9 kHz), decoded and mixed through the player.
- Nothing is converted or cached; a file that is not whole raw sectors is refused.
- Part of a stream, as a game's movie player starts one: `start_sector` (playback and its length count from it),
  `first_frame` (chunks of frames numbered below it are dropped but still take their read time) and `audio_channel`
  (the XA channel, subheader byte 17, whose sound plays; -1, the default, is the first channel met, -2 none).
- The latest playback's frame on screen: `get_frame()` (its STR number, -1 before the first), `get_frames_shown()`,
  `get_picture()` (an RGB8 `Image`), and the `frame_shown(number)` signal for each frame shown.

`scripts/movie_contracts.tscn` checks it with a synthetic stream on a rendering display (`--fixed-fps 60`).

## XA sound

`AudioStreamXA` (native, `native/src/audio_stream_xa.cpp`) is an `AudioStream` that an ordinary `AudioStreamPlayer`
plays from XA ADPCM sound kept as raw sectors, as `CopyStream` installs it. Set its `file` to the installed stream and
its `interleave` (default 1):
`var music = (AudioStream)ClassDB.Instantiate("AudioStreamXA"); music.Set("file", path); music.Set("interleave", 4);`.

- `file_number` and `channel` (default -1, any) are the drive's channel filter: only audio sectors whose subheader file
  number (byte 16) and channel number (byte 17) match play, and the track ends with its own sector marked end of file
  (submode bit 0x80), so one of several tracks interleaved in one file plays alone and stops at its end. With both at
  -1 every audio sector plays to the end of the file. For a file of 8 interleaved stereo 37.8 kHz tracks:
  `music.Set("file_number", 1); music.Set("channel", 3);`.
- `interleave` plays one audio sector of every `interleave` audio sectors (the first of each group), as a drive
  reading the stream at a fraction of its interleaving picks one; it counts the sectors the filter lets through. A
  stream that writes each packet into several consecutive sectors needs it set to that count, or each packet plays
  that many times.
- Sound is 4-bit, mono or stereo, 37.8 or 18.9 kHz as the first played sector's coding byte says, resampled to the
  mix rate. 8-bit sectors and sectors without the audio submode bit are skipped.
- The length is the played sectors' frames (2016 stereo or 4032 mono each) over the rate. Seeking decodes the played
  sector before the target first, so the prediction history matches playing through.
- Setting `file` reads only the sectors' headers; playback reads and decodes one sector at a time as the mixer asks.
  A missing file, one that is not whole raw sectors, or one with no 4-bit audio sectors gives no playback.
- The decoder (`playstation_movie::XaAudio`, no Godot types) is the one `VideoStreamSTR` uses for movie sound.

`scripts/xa_audio_contracts.tscn` checks exact decoded samples from constructed sectors headlessly
(`--audio-driver Dummy`). No retail data is part of the engine.
