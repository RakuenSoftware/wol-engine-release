# PlayStation 2 movies

A PlayStation 2 movie is a `.PSS` file: an MPEG-2 program stream that carries the console's picture and the console's
sound. The engine reads it in three parts, each with one owner:

| Assembly | Types | What they own |
|---|---|---|
| `WolEngine.Core` | `Wol.Engine.Media.Mpeg2VideoDecoder`, `Mpeg2VideoFrame` | the picture, as the standard defines it |
| `WolEngine.PS2` | `Wol.Engine.Install.PS2.PS2ProgramStream`, `PS2Movie`, `PS2MovieAudio`, `IPS2MovieAudio` | the console's container and its sound |
| `WolEngine` (runtime) | `Wol.Engine.Media.MoviePlayer` | the picture on the screen and the sound through the mixer |

A game reaches a movie through the console's own surface (`PS2Movie`) and names the engine's implementation only where
it opens the movie. A game that is not for this console never references it.

## The container

`PS2ProgramStream` reads the program's packets in the order the file writes them:

- The **picture** sits in an elementary stream of its own (0x1E0 to 0x1EF). Its packets carry two flag bytes, one
  length byte and the header of the packet, and then the elementary stream itself.
- The **sound** sits in the console's private stream one (0x1BD). Each of its packets begins with a four-byte sub-stream
  header naming the track the sound belongs to (0xA0 to 0xAF).

Everything else in the file — the packs, the program stream map — is read past.

## The movie

`PS2Movie` is a movie: the picture it carries and the sound it carries.

```csharp
using var movie = PS2Movie.Open(path);       // the console's movie
while (movie.TryReadPicture(out var picture)) { /* the picture, in the order it is shown */ }
```

- The **sound is read whole** when the movie opens, so that the picture and the sound begin together. The file is
  therefore read twice: once for the sound and once for the picture.
- The **picture** is decoded as the file is read, by the portable core's MPEG-2 decoder, and handed out in the order
  it is shown. The picture's bytes belong to the movie and are replaced by the next one, so they are read before the
  next call.
- The movie's own header says how fast its pictures come, so `FrameRate` is right before the first picture is shown.

## The sound

`PS2MovieAudio` decodes the sound track to PCM: the samples, the rate they are played at and the channels they hold.

- The payload of each private-stream-1 packet starts with the sub-stream header naming the track; the payloads of a
  track concatenated hold an `SShd` header (size, codec, sample rate, channels, interleave, loop points), then `SSbd`
  and the data's size, then the data.
- The sound of a movie is **PS ADPCM** (codec 0x10) or **plain sixteen-bit sound** (codec 0x01). Both are written the
  same way: blocks of the interleave size in turn, each a run of one channel's samples, the blocks taking the channels
  in turn.
- A movie names one track. When it names the second one (0xA1), that is the sound the console plays; otherwise the
  first one (0xA0) is.
- `Interleaved` decodes a headerless track the same way, such as a game's voice streams.

```csharp
IPS2MovieAudio sound;
using (var file = File.OpenRead(movie)) sound = PS2MovieAudio.Decode(file);
```

## Playing a movie

`runtime/media/MoviePlayer.cs` is the shared runtime's player: it shows the pictures of a movie and plays its sound
through the console's own mixer.

```csharp
var player = new MoviePlayer();
AddChild(player);
player.Start(PS2Movie.Open(path));
```

**The sound is the clock**: the picture on the screen is the one the sound has reached, so the two keep step however
long the decoder takes. Where the sound does not move — a machine with no sound, or a driver that does not play — the
wall's own time stands in for it.

The picture is shown in the console's 4:3 frame, so the console's own picture and the game's own picture sit in the same
place.

## Checks

`tests/ps2/PS2Contracts.cs` builds a synthetic movie: one pack, the picture in its own elementary stream (written by
hand from the standard by the portable core's own contracts) and the sound in the console's private stream one. It
checks that the program's packets give the picture and the sound apart, that the movie hands out the pictures in the
order they are shown with the light they were given, that the sound of the movie is the track the console names last,
and that a movie naming one track plays that one.

```sh
dotnet run --project tests/ps2/PS2Contracts.csproj
```

No retail data is part of the engine.
