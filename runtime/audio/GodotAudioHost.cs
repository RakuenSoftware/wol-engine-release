// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.Audio;

/// <summary>
/// Godot <see cref="Node"/> implementation of <see cref="IAudioHost"/> using pooled <see cref="AudioStreamPlayer"/> nodes.
/// </summary>
public sealed partial class GodotAudioHost : Node, IAudioHost
{
    private readonly Dictionary<string, AudioStreamPlayer> _players = new(StringComparer.Ordinal);

    public void PlayWav(string id, byte[] wavBytes, float volumeDb = 0f)
    {
        var stream = AudioStreamWav.LoadFromBuffer(wavBytes);
        if (stream != null) PlayStream(id, stream, volumeDb);
    }

    public void PlayOgg(string id, string path, float volumeDb = 0f)
    {
        var stream = AudioStreamOggVorbis.LoadFromFile(path);
        if (stream != null) PlayStream(id, stream, volumeDb);
    }

    public void PlayPcm(string id, byte[] pcm16Stereo, int sampleRate, float volumeDb = 0f) =>
        PlayPcm(id, pcm16Stereo, sampleRate, stereo: true, volumeDb);

    public void PlayPcm(string id, byte[] pcm16, int sampleRate, bool stereo, float volumeDb = 0f)
    {
        var stream = new AudioStreamWav
        {
            Data = pcm16,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = stereo,
        };
        PlayStream(id, stream, volumeDb);
    }

    public bool IsPlaying(string id) =>
        _players.TryGetValue(id, out var player) && player.Playing;

    public void SetPaused(string id, bool paused)
    {
        if (_players.TryGetValue(id, out var player)) player.StreamPaused = paused;
    }

    public void Stop(string id)
    {
        if (_players.TryGetValue(id, out var player)) player.Stop();
    }

    public void StopAll()
    {
        foreach (var player in _players.Values) player.Stop();
    }

    public void SetVolumeDb(string id, float volumeDb)
    {
        if (_players.TryGetValue(id, out var player)) player.VolumeDb = volumeDb;
    }

    public void SetMasterVolume(float linear)
    {
        int bus = AudioServer.GetBusIndex("Master");
        if (bus < 0) return;
        AudioServer.SetBusMute(bus, linear <= 0.0001f);
        AudioServer.SetBusVolumeDb(bus, Mathf.LinearToDb(Mathf.Clamp(linear, 0.0001f, 2f)));
    }

    private AudioEffectStereoEnhance? _stereoEffect;
    public void SetStereo(bool stereo)
    {
        int bus = AudioServer.GetBusIndex("Master");
        if (bus < 0) return;
        if (_stereoEffect == null)
        {
            _stereoEffect = new AudioEffectStereoEnhance();
            AudioServer.AddBusEffect(bus, _stereoEffect);
        }
        _stereoEffect.PanPullout = stereo ? 1f : 0f;
    }

    public IPs1AudioSandbox CreatePs1AudioSandbox() => new GodotPs1AudioSandbox();

    public IPcmAudioOutput CreatePcmOutput(int sampleRate, float bufferSeconds = 0.1f, string bus = "Master") =>
        new PcmStreamOutput(this, sampleRate, bufferSeconds, bus);

    private void PlayStream(string id, AudioStream stream, float volumeDb)
    {
        if (!_players.TryGetValue(id, out var player))
        {
            player = new AudioStreamPlayer { Name = $"Audio_{id}" };
            AddChild(player);
            _players[id] = player;
        }
        player.Stream = stream;
        player.StreamPaused = false;
        player.VolumeDb = volumeDb;
        player.Play();
    }
}
