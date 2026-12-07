// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Engine.Media;

/// <summary>
/// A movie: the pictures it shows and the sound it plays with.
/// <para>
/// The sound of a movie is read whole before the first picture, so that the two begin together; the pictures are
/// then read in the order they are shown.
/// </para>
/// </summary>
public interface IMovie : IDisposable
{
    /// <summary>The pictures a second.</summary>
    double FrameRate { get; }

    /// <summary>The sound the movie plays with.</summary>
    IMovieSound Sound { get; }

    /// <summary>
    /// Reads the next picture in the order the movie shows it. The picture's bytes belong to the movie and are
    /// replaced by the next one, so they are read before the next call.
    /// </summary>
    bool TryReadPicture(out MoviePicture? picture);
}

/// <summary>The sound of a movie: its samples, the rate they are played at and the channels they hold.</summary>
public interface IMovieSound
{
    /// <summary>The rate the samples are played at.</summary>
    int SampleRate { get; }

    /// <summary>The number of channels the samples hold.</summary>
    int Channels { get; }

    /// <summary>16-bit little-endian PCM, channels interleaved per sample.</summary>
    byte[] Pcm { get; }

    /// <summary>How long the sound lasts, in seconds.</summary>
    double Seconds { get; }
}

/// <summary>One picture of a movie: its size and its red, green and blue bytes, row by row.</summary>
public readonly record struct MoviePicture(int Width, int Height, byte[] Rgb);
