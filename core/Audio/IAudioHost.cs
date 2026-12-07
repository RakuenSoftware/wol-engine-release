// SPDX-License-Identifier: AGPL-3.0-only
namespace Wol.Engine.Audio;

/// <summary>
/// Backend-free audio playback port for WAV, OGG Vorbis, and interleaved 16-bit stereo PCM streams.
/// </summary>
public interface IAudioHost
{
    void PlayWav(string id, byte[] wavBytes, float volumeDb = 0f);
    void PlayOgg(string id, string path, float volumeDb = 0f);
    void PlayPcm(string id, byte[] pcm16Stereo, int sampleRate, float volumeDb = 0f);
    void PlayPcm(string id, byte[] pcm16, int sampleRate, bool stereo, float volumeDb = 0f);
    bool IsPlaying(string id);
    void SetPaused(string id, bool paused);
    void Stop(string id);
    void StopAll();
    void SetVolumeDb(string id, float volumeDb) { }
    void SetMasterVolume(float linear) { }
    void SetStereo(bool stereo) { }
    IPs1AudioSandbox CreatePs1AudioSandbox() => throw new System.NotSupportedException("PS1 audio sandbox is not supported by this audio host.");
    IPcmAudioOutput CreatePcmOutput(int sampleRate, float bufferSeconds = 0.1f, string bus = "Master") => throw new System.NotSupportedException("PCM audio output is not supported by this audio host.");
}
