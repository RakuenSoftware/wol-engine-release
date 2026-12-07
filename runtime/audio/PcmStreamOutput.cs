using System;
using System.Buffers.Binary;
using Godot;

namespace Wol.Engine.Audio;

/// <summary>Streams interleaved stereo PCM16 to a Godot audio player owned by the given node.</summary>
public sealed class PcmStreamOutput : IPcmAudioOutput
{
    private AudioStreamPlayer? _player;
    private AudioStreamGeneratorPlayback? _playback;
    // Rational source clocks can alternate adjacent block sizes. Reuse the last two buffers.
    private Vector2[] _frames = [], _previousFrames = [];

    public PcmStreamOutput(Node owner, int sampleRate, float bufferSeconds, string bus = "Master")
    {
        var stream = new AudioStreamGenerator { MixRate = sampleRate, BufferLength = bufferSeconds };
        _player = new AudioStreamPlayer { Name = "Output", Stream = stream, Bus = bus };
        owner.AddChild(_player);
        _player.Play();
        _playback = _player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        HasDevice = _playback != null && AudioServer.GetDriverName() != "Dummy";
    }

    public bool HasDevice { get; }
    public int FramesAvailable => _playback?.GetFramesAvailable() ?? 0;

    public void SetVolumeDb(float volumeDb)
    {
        if (_player != null) _player.VolumeDb = volumeDb;
    }

    public void Dispose()
    {
        _player?.Stop();
        _playback?.Dispose();
        _playback = null;
        if (_player != null && GodotObject.IsInstanceValid(_player)) _player.QueueFree();
        _player = null;
    }

    /// <summary>Tests capacity from the thread that supplies the samples.</summary>
    public bool CanPushFrames(int count) => _playback?.CanPushBuffer(count) == true;

    /// <summary>Submits one frame block. Capacity checks and writes must use the same producer thread.</summary>
    public bool PushFrames(ReadOnlySpan<byte> samples)
    {
        const int bytesPerFrame = 4;
        int count = samples.Length / bytesPerFrame;
        if (samples.Length % bytesPerFrame != 0) throw new ArgumentException("PCM data contains a partial stereo frame.", nameof(samples));
        if (_frames.Length != count)
        {
            if (_previousFrames.Length != count) _previousFrames = new Vector2[count];
            (_frames, _previousFrames) = (_previousFrames, _frames);
        }
        for (int i = 0; i < count; i++)
        {
            var frame = samples.Slice(i * bytesPerFrame, bytesPerFrame);
            _frames[i] = new Vector2(BinaryPrimitives.ReadInt16LittleEndian(frame) / 32768f,
                BinaryPrimitives.ReadInt16LittleEndian(frame[2..]) / 32768f);
        }
        return _playback?.PushBuffer(_frames) == true;
    }
}
