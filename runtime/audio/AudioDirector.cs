using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Wol.Engine.Flow;

namespace Wol.Engine.Audio;

/// <summary>Owns eight sound channels, music and their source-clock transitions on the game thread.</summary>
public partial class AudioDirector : Node
{
    public event Action<PresentationReceipt, bool>? CommandCompleted;
    private sealed class SoundChannel
    {
        public AudioStreamPlayer Player = null!;
        public AudioEffectPanner Pan = null!;
        public string Bus = "";
        public long End = -2, Started;
        public float SpatialGain = 1;
        public GainTransition Gain;
        public int FirstWait = -1, LastWait = -1;
    }
    private struct GainTransition
    {
        public bool Active;
        public float Start, End;
        public double Tick, Ticks;
        public GainTransition(float start, float end, double tick, double ticks) { Active = true; Start = start; End = end; Tick = tick; Ticks = ticks; }
        public void Reclock(long tick, double ratio) { if (Active) { Tick = tick + (Tick - tick) * ratio; Ticks = Math.Max(1, Ticks * ratio); } }
        public float Sample(long tick) { double ratio = Math.Clamp((tick - Tick) / Ticks, 0, 1); if (ratio >= 1) Active = false; return Mathf.Lerp(Start, End, (float)ratio); }
    }
    [InlineArray(8)] private struct WaitLinks { private int _first; }
    private struct SoundWait
    {
        public PresentationReceipt Receipt;
        public byte Pending;
        public int FreeNext;
        public long Order;
        public WaitLinks Previous, Next;
    }
    private readonly SoundChannel[] _channels = new SoundChannel[8];
    // Identity index only. The wait owns a typed receipt and channel links, never named properties or a command graph.
    private readonly Dictionary<PresentationReceipt, int> _waitAddresses = new();
    private SoundWait[] _waits = [];
    private int _freeWait = -1;
    private readonly PriorityQueue<(PresentationReceipt Receipt, bool Interrupted), long> _completed = new();
    private bool _notifying;
    private AudioStreamPlayer _music = null!;
    private string _musicKey = "", _musicBus = "";
    private readonly AudioEffectPitchShift _musicPitch = new();
    private GainTransition _musicGain, _tempo, _transpose;
    private float _musicSemitones;
    /// <summary>Current music transposition in semitones, independent of tempo.</summary>
    public float MusicTranspose => _musicSemitones;
    /// <summary>Pitch-shift ratio currently applied on the music bus (transposition over tempo compensation).</summary>
    public float MusicPitchShift => _musicPitch.PitchScale;
    private long _tick, _soundSerial, _waitSerial;
    private double _presentationHz = 60;
    public long SoundSerial=>_soundSerial;
    public AudioDirector() { for (int index = 0; index < 8; index++) _channels[index] = new(); ReserveWaits(128); }
    public double PresentationHz
    {
        get => _presentationHz;
        set
        {
            if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            double ratio = value / _presentationHz;
            foreach (var channel in _channels)
            {
                if (channel.End >= 0) channel.End = _tick + Math.Max(1, checked((long)Math.Ceiling((channel.End - _tick) * ratio)));
                channel.Gain.Reclock(_tick, ratio);
            }
            _musicGain.Reclock(_tick, ratio); _tempo.Reclock(_tick, ratio); _transpose.Reclock(_tick, ratio); _presentationHz = value;
        }
    }
    /// <summary>Reserve the authored maximum at scene load. Capacity never grows during command execution.</summary>
    public void ReserveWaits(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (_waitAddresses.Count != 0 || _completed.Count != 0 || _notifying) throw new InvalidOperationException("Cannot replace active sound wait storage.");
        _waits = new SoundWait[capacity]; _completed.Clear(); _completed.EnsureCapacity(capacity); _waitAddresses.EnsureCapacity(capacity);
        for (int index = 0; index < capacity; index++) _waits[index].FreeNext = index + 1 < capacity ? index + 1 : -1;
        _freeWait = 0;
    }
    public override void _Ready()
    {
        _musicBus = "wol_music_" + GetInstanceId(); AudioServer.AddBus(); int musicIndex = AudioServer.BusCount - 1;
        AudioServer.SetBusName(musicIndex, _musicBus); AudioServer.SetBusSend(musicIndex, "Master"); AudioServer.AddBusEffect(musicIndex, _musicPitch); AudioServer.SetBusEffectEnabled(musicIndex, 0, false);
        _music = new AudioStreamPlayer { Bus = _musicBus }; AddChild(_music);
        for (int index = 0; index < 8; index++)
        {
            var channel = _channels[index]; channel.Bus = "wol_audio_" + GetInstanceId() + "_" + index;
            AudioServer.AddBus(); int bus = AudioServer.BusCount - 1; AudioServer.SetBusName(bus, channel.Bus); AudioServer.SetBusSend(bus, "Master");
            channel.Pan = new(); AudioServer.AddBusEffect(bus, channel.Pan); channel.Player = new() { Bus = channel.Bus }; AddChild(channel.Player);
        }
    }
    public override void _ExitTree()
    {
        _waitAddresses.Clear(); _completed.Clear();
        if (_music != null) { _music.Stop(); _music.Stream = null; }
        foreach (var channel in _channels)
        {
            if (channel.Player != null) { channel.Player.Stop(); channel.Player.Stream = null; }
            channel.End = -2; channel.FirstWait = channel.LastWait = -1;
            int index = AudioServer.GetBusIndex(channel.Bus); if (index > 0) AudioServer.RemoveBus(index);
        }
        int music = AudioServer.GetBusIndex(_musicBus); if (music > 0) AudioServer.RemoveBus(music);
    }
    public Error PlayMusic(AudioStream stream, string key = "", float volume = 1)
    {
        if (stream == null) return Error.FileMissingDependencies;
        if (!float.IsFinite(volume)) return Error.InvalidParameter;
        if (key != _musicKey || !_music.Playing)
        {
            _tempo = _transpose = default; _musicSemitones = 0; _musicGain = default; _music.PitchScale = 1; _musicPitch.PitchScale = 1;
            AudioServer.SetBusEffectEnabled(AudioServer.GetBusIndex(_music.Bus), 0, false);
            _musicKey = key; _music.Stream = stream; _music.VolumeLinear = Math.Clamp(volume, 0, 1); _music.Play();
        }
        return Error.Ok;
    }
    public void StopMusic() { _music.Stop(); _music.Stream = null; _musicKey = ""; _musicGain = _tempo = _transpose = default; }
    private AudioStream? _suspendedStream;
    private string _suspendedKey = "";
    private float _suspendedPosition, _suspendedTempo = 1, _suspendedSemitones;
    private bool _suspended;
    /// <summary>Key of the music now playing, or empty.</summary>
    public string MusicKey => _music.Playing ? _musicKey : "";
    /// <summary>Whether SuspendMusic holds a piece (or the silence it interrupted) for ResumeMusic.</summary>
    public bool MusicSuspended => _suspended;
    /// <summary>Stop the music but keep its stream, position, tempo and transposition for ResumeMusic. Silence is kept too,
    /// so a resume after it stops whatever played in between. A piece already held is dropped.</summary>
    public void SuspendMusic()
    {
        bool playing = _music.Playing && _music.Stream != null;
        _suspendedStream = playing ? _music.Stream : null; _suspendedKey = playing ? _musicKey : "";
        _suspendedPosition = playing ? _music.GetPlaybackPosition() : 0; _suspendedTempo = playing ? _music.PitchScale : 1; _suspendedSemitones = playing ? _musicSemitones : 0;
        _suspended = true; StopMusic();
    }
    /// <summary>Replace the current music with the suspended piece at the position it was stopped, rising from silence
    /// to the volume over the ticks.</summary>
    public Error ResumeMusic(float volume = 1, int ticks = 1)
    {
        if (!_suspended) return Error.DoesNotExist;
        if (!float.IsFinite(volume) || ticks < 0) return Error.InvalidParameter;
        var stream = _suspendedStream; string key = _suspendedKey; float position = _suspendedPosition, tempo = _suspendedTempo, semitones = _suspendedSemitones;
        DiscardSuspendedMusic(); StopMusic();
        if (stream == null) return Error.Ok;
        _musicKey = key; _music.Stream = stream; _music.VolumeLinear = 0; _music.PitchScale = tempo; _musicSemitones = semitones;
        float shift = MathF.Pow(2, semitones / 12) / tempo; _musicPitch.PitchScale = shift;
        AudioServer.SetBusEffectEnabled(AudioServer.GetBusIndex(_music.Bus), 0, !Mathf.IsEqualApprox(shift, 1));
        _music.Play(position);
        return FadeMusic(volume, ticks);
    }
    public void DiscardSuspendedMusic() { _suspended = false; _suspendedStream = null; _suspendedKey = ""; _suspendedPosition = 0; _suspendedTempo = 1; _suspendedSemitones = 0; }
    /// <summary>Ramp the music's pitch by semitones without changing its tempo.</summary>
    public Error SetMusicTranspose(float semitones, int ticks = 1)
    {
        if (!float.IsFinite(semitones) || Math.Abs(semitones) > 48 || ticks < 0) return Error.InvalidParameter;
        _transpose = new(_musicSemitones, semitones, _tick, Math.Max(1, ticks)); AudioServer.SetBusEffectEnabled(AudioServer.GetBusIndex(_music.Bus), 0, true); return Error.Ok;
    }
    public Error SetMusicTempo(float scale, int ticks = 1)
    {
        if (!float.IsFinite(scale) || scale < 1f / 16 || scale > 16 || ticks < 0) return Error.InvalidParameter;
        _tempo = new(_music.PitchScale, scale, _tick, Math.Max(1, ticks)); AudioServer.SetBusEffectEnabled(AudioServer.GetBusIndex(_music.Bus), 0, true); return Error.Ok;
    }
    public Error FadeMusic(float volume, int ticks = 1)
    {
        if (!float.IsFinite(volume) || ticks < 0) return Error.InvalidParameter;
        _musicGain = new(_music.VolumeLinear, Math.Clamp(volume, 0, 1), _tick, Math.Max(1, ticks)); return Error.Ok;
    }
    /// <summary>A channel of -1 selects the first idle channel in the ordered pool, otherwise the oldest sound.</summary>
    public Error PlaySound(AudioStream stream, int channel = -1, ReadOnlySpan<int> pool = default, float volume = 1, float pan = 0, bool loop = false, Vector3? position = null, Vector3? listener = null, Vector3? right = null, float radius = 12)
    {
        if (stream == null) return Error.FileMissingDependencies;
        if (channel is < -1 or > 7 || !float.IsFinite(volume) || !float.IsFinite(pan)) return Error.InvalidParameter;
        float spatialGain=1;
        if (position.HasValue)
        {
            if (!position.Value.IsFinite() || listener is not { } ear || !ear.IsFinite() || right is not { } side || !side.IsFinite() || !float.IsFinite(radius) || radius <= 0) return Error.InvalidParameter;
            var delta=position.Value-ear;delta.Y=0;
            float distanceGain=Math.Clamp(1-delta.Length()/radius,0,1);
            spatialGain=distanceGain*distanceGain;volume=Math.Clamp(volume,0,1)*spatialGain;side.Y=0;
            pan=Math.Clamp(pan+delta.Dot(side.Normalized())/radius,-1,1);
        }
        if (channel == -1)
        {
            // Empty means the complete built-in pool; authored empty pools must be rejected when compiling the command.
            foreach (int candidate in pool) if ((uint)candidate >= 8) return Error.InvalidParameter;
            bool idle = false; long oldest = long.MaxValue; int count = pool.IsEmpty ? 8 : pool.Length;
            for (int index = 0; index < count; index++)
            {
                int candidate = pool.IsEmpty ? index : pool[index]; var state = _channels[candidate];
                if (state.End == -2) { if (!idle) channel = candidate; idle = true; }
                else if (!idle && state.Started < oldest) { channel = candidate; oldest = state.Started; }
            }
        }
        var target = _channels[channel]; target.Player.Stop(); target.Player.Stream = stream;
        target.Player.VolumeLinear = Math.Clamp(volume, 0, 1); target.Pan.Pan = Math.Clamp(pan, -1, 1); target.Player.Play();
        target.SpatialGain=spatialGain;target.Gain = default; target.Started = ++_soundSerial;
        target.End = loop ? -1 : checked(_tick + Math.Max(1, (long)Math.Ceiling(stream.GetLength() * PresentationHz - .000001)));
        return Error.Ok;
    }
    public Error StopSound(int channel)
    {
        if ((uint)channel >= 8) return Error.InvalidParameter;
        var target = _channels[channel]; target.Player.Stop(); target.Player.Stream = null; target.End = -2; target.Gain = default;
        ReleaseChannel(channel); NotifyCompleted(); return Error.Ok;
    }
    /// <summary>Stop every voice still playing this installed stream; voices that replaced it keep playing.</summary>
    public Error StopSound(AudioStream stream)
    {
        if (!GodotObject.IsInstanceValid(stream)) return Error.InvalidParameter;
        for (int channel = 0; channel < _channels.Length; channel++)
            if (_channels[channel].End != -2 && _channels[channel].Player.Stream == stream) StopSound(channel);
        return Error.Ok;
    }
    public Error PanSound(int channel, float pan)
    {
        if ((uint)channel >= 8 || !float.IsFinite(pan)) return Error.InvalidParameter;
        _channels[channel].Pan.Pan = Math.Clamp(pan, -1, 1); return Error.Ok;
    }
    public Error FadeSound(int channel, float volume, int ticks = 1)
    {
        if ((uint)channel >= 8 || !float.IsFinite(volume) || ticks < 0) return Error.InvalidParameter;
        var target = _channels[channel]; target.Gain = new(target.Player.VolumeLinear, Math.Clamp(volume, 0, 1)*target.SpatialGain, _tick, Math.Max(1, ticks)); return Error.Ok;
    }
    /// <summary>Change only voices still playing this installed stream; unrelated channel replacements retain their gain.</summary>
    public Error FadeSound(AudioStream stream,float volume,int ticks=1)
    {
        if(!GodotObject.IsInstanceValid(stream) || !float.IsFinite(volume) || ticks<0)return Error.InvalidParameter;
        for(int channel=0;channel<_channels.Length;channel++)
            if(_channels[channel].End!=-2 && _channels[channel].Player.Stream==stream)FadeSound(channel,volume,ticks);
        return Error.Ok;
    }
    public Error WaitForSounds(in PresentationReceipt receipt, byte channels)
    {
        if (!receipt.Awaited || _waitAddresses.ContainsKey(receipt)) return Error.InvalidParameter;
        byte pending = 0; for (int channel = 0; channel < 8; channel++) if ((channels & 1 << channel) != 0 && _channels[channel].End != -2) pending |= (byte)(1 << channel);
        long order = checked(++_waitSerial);
        if (pending == 0) { QueueCompletion(receipt, false, order); NotifyCompleted(); return Error.Ok; }
        if (_freeWait < 0) return Error.OutOfMemory;
        int slot = _freeWait; ref var wait = ref _waits[slot]; _freeWait = wait.FreeNext; wait.Receipt = receipt; wait.Pending = pending; wait.Order = order;
        _waitAddresses.Add(receipt, slot);
        for (int channel = 0; channel < 8; channel++) if ((pending & 1 << channel) != 0)
        {
            int previous = _channels[channel].LastWait; wait.Previous[channel] = previous; wait.Next[channel] = -1;
            if (previous >= 0) _waits[previous].Next[channel] = slot; else _channels[channel].FirstWait = slot;
            _channels[channel].LastWait = slot;
        }
        return Error.Ok;
    }
    public bool Cancel(in PresentationReceipt receipt)
    {
        if (!_waitAddresses.TryGetValue(receipt, out int slot)) return false;
        RetireWait(slot, true); NotifyCompleted(); return true;
    }
    private void ReleaseChannel(int channel)
    {
        while (_channels[channel].FirstWait >= 0)
        {
            int slot = _channels[channel].FirstWait; Unlink(slot, channel); _waits[slot].Pending &= (byte)~(1 << channel);
            if (_waits[slot].Pending == 0) RetireWait(slot, false);
        }
    }
    private void Unlink(int slot, int channel)
    {
        ref var wait = ref _waits[slot]; int previous = wait.Previous[channel], next = wait.Next[channel];
        if (previous >= 0) _waits[previous].Next[channel] = next; else _channels[channel].FirstWait = next;
        if (next >= 0) _waits[next].Previous[channel] = previous; else _channels[channel].LastWait = previous;
    }
    private void RetireWait(int slot, bool interrupted)
    {
        ref var wait = ref _waits[slot]; for (int channel = 0; channel < 8; channel++) if ((wait.Pending & 1 << channel) != 0) Unlink(slot, channel);
        var receipt = wait.Receipt; _waitAddresses.Remove(receipt); wait.Pending = 0; wait.FreeNext = _freeWait; _freeWait = slot;
        QueueCompletion(receipt, interrupted, wait.Order);
    }
    private void QueueCompletion(in PresentationReceipt receipt, bool interrupted, long order)
    {
        if (_completed.Count == _waits.Length) throw new InvalidOperationException("Sound completion queue capacity exceeded.");
        _completed.Enqueue((receipt, interrupted), order);
    }
    private void NotifyCompleted()
    {
        if (_notifying) return; _notifying = true;
        try { while (_completed.TryDequeue(out var result, out _)) CommandCompleted?.Invoke(result.Receipt, result.Interrupted); }
        finally { _notifying = false; }
    }
    public void AdvancePresentation()
    {
        _tick++;
        if (_tempo.Active || _transpose.Active)
        {
            float scale = _tempo.Active ? _tempo.Sample(_tick) : _music.PitchScale;
            if (_transpose.Active) _musicSemitones = _transpose.Sample(_tick);
            float shift = MathF.Pow(2, _musicSemitones / 12) / scale; _music.PitchScale = scale; _musicPitch.PitchScale = shift;
            if (!_tempo.Active && !_transpose.Active && Mathf.IsEqualApprox(shift, 1)) AudioServer.SetBusEffectEnabled(AudioServer.GetBusIndex(_music.Bus), 0, false);
        }
        if (_musicGain.Active) _music.VolumeLinear = _musicGain.Sample(_tick);
        for (int index = 0; index < 8; index++)
        {
            var channel = _channels[index];
            if (channel.End >= 0 && _tick >= channel.End) { channel.Player.Stop(); channel.Player.Stream = null; channel.End = -2; ReleaseChannel(index); }
            if (channel.Gain.Active) channel.Player.VolumeLinear = channel.Gain.Sample(_tick);
        }
        NotifyCompleted();
    }
}
