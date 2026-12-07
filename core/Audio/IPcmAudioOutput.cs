using System;

namespace Wol.Engine.Audio;

/// <summary>Streams interleaved little-endian stereo PCM16 frames to an engine audio device.</summary>
public interface IPcmAudioOutput : IDisposable
{
    bool HasDevice { get; }
    int FramesAvailable => 0;

    /// <summary>Tests capacity from the producer thread supplying the samples.</summary>
    bool CanPushFrames(int count);

    /// <summary>Submits one frame block of interleaved little-endian stereo PCM16.</summary>
    bool PushFrames(ReadOnlySpan<byte> samples);

    void SetVolumeDb(float volumeDb) { }
    void IDisposable.Dispose() { }
}
