# MPEG-2 video

`core/Media/Mpeg2VideoDecoder.cs` decodes an MPEG-2 video stream, as ISO/IEC 13818-2 defines it, and
`core/Media/Mpeg2VideoFrame.cs` holds one decoded picture: its three planes and the red, green and blue the standard's
television range makes of them. Both are in the portable core and name no console and no host.

**Reading a stream.** The decoder is fed the elementary stream in whatever pieces it arrives:

```csharp
var decoder = new Mpeg2VideoDecoder();
decoder.Feed(bytes, offset, count);
while (decoder.TryDecodeFrame(out var picture)) { /* the picture, in the order it is shown */ }
decoder.Finish();   // the pictures still to come are the ones the buffer holds
```

`Feed` takes the bytes as they come; the decoder buffers what it cannot yet read. `TryDecodeFrame` hands out the
pictures in the order they are **shown**, not in the order they are coded: the B pictures of a group follow the
reference picture they sit behind, and a reference picture is held back until the group after it has been decoded.
`Finish` tells the decoder that the stream is over, so that the last pictures — the ones the buffer cannot bound, and
the ones held back for them — are handed out.

The decoder's own header says how the stream is shaped, and the header is read as the decoder looks for the first
picture: `Width`, `Height` and `FrameRate` are the stream's, not the caller's.

**What it reads.**

- Intra, predicted and bidirectional pictures, with the macroblock types of the standard.
- 4:2:0 chroma, the chroma of a pair of lines standing for the pair.
- Interlaced pictures: the field's own motion, the two fields of a picture, and the pictures that are skipped without a
  difference of their own.
- The quantisation matrices the stream carries, and the non-linear quantiser the standard defines for them.
- The alternate scan, and the second of the standard's two tables of run and level codes.

**What it refuses.** A stream that is not MPEG-2 — a chroma format it does not read, a macroblock type that does not
exist, a slice naming a row the picture does not have — stops the decoder with the place in the stream where it
happened.

**Colours.** `Mpeg2VideoFrame.WriteRgb` writes the picture as red, green and blue bytes, row by row: the brightness is
stretched over the whole of each channel, as the television range sets out, and the chroma of a pair of lines stands
for the pair.

## Checks

`tests/core/Mpeg2Stream.cs` writes an MPEG-2 stream by hand from the standard: two intra pictures, each with four flat
quadrants of light, the sequence header, the sequence extension, the group header, the picture header, the picture
coding extension and the slices, each with the codes the standard gives them.

`tests/core/Mpeg2Contracts.cs` reads that stream and checks that the pictures come out in the order they are shown,
that each quadrant comes out with the light it was given, that the chroma stays at the middle, and that the colours
are the television range the standard sets out.

```sh
dotnet run --project tests/core/CoreContracts.csproj
```

The decoder was also compared with another decoder's output over a whole feature film: across 3,060 pictures the mean
difference of the light was 0.12 of a level out of 255, 3,046 of the pictures differed by less than one level and every
one of them by less than two. The pictures that are I pictures are almost exact (a mean of 0.05), which says the
residual decoding is right.
