using Godot;
using System;
using Wol.Engine.Audio;
using Wol.Engine.Flow;

namespace Wol.Engine.Contracts;

public partial class AudioContracts : Node
{
    public override async void _Ready()
    {
        try
        {
            var audio=new AudioDirector { PresentationHz=30 }; AddChild(audio);
            using var stream=new AudioStreamWav { Format=AudioStreamWav.FormatEnum.Format16Bits,MixRate=44100,Stereo=false,Data=new byte[88200],LoopMode=AudioStreamWav.LoopModeEnum.Forward,LoopEnd=44100 };
            if (audio.PlayMusic(stream,"music")!=Error.Ok || audio.SetMusicTempo(.25f,30)!=Error.Ok) throw new InvalidOperationException("Music or its tempo ramp did not start.");
            var player=audio.GetChild<AudioStreamPlayer>(0); int bus=AudioServer.GetBusIndex(player.Bus); var pitch=(AudioEffectPitchShift)AudioServer.GetBusEffect(bus,0);
            for (int tick=0;tick<15;tick++) audio.AdvancePresentation();
            if (!Mathf.IsEqualApprox(player.PitchScale,.625f) || !Mathf.IsEqualApprox(player.PitchScale*pitch.PitchScale,1)) throw new InvalidOperationException("Tempo ramp changed the requested pitch.");
            audio.PresentationHz=120;
            for (int tick=0;tick<60;tick++) audio.AdvancePresentation();
            if (!Mathf.IsEqualApprox(player.PitchScale,.25f) || !Mathf.IsEqualApprox(pitch.PitchScale,4)) throw new InvalidOperationException("Changing presentation rate stretched the tempo ramp.");
            if (audio.SetMusicTempo(0)!=Error.InvalidParameter || !Mathf.IsEqualApprox(player.PitchScale,.25f)) throw new InvalidOperationException("Invalid tempo mutated playback.");
            audio.PlayMusic(stream,"next");
            if (!Mathf.IsEqualApprox(player.PitchScale,1) || AudioServer.IsBusEffectEnabled(bus,0)) throw new InvalidOperationException("New music inherited the previous tempo.");
            // A suspended piece keeps its stream, key and tempo and returns from silence; suspended silence stops what played between.
            using var interlude=new AudioStreamWav { Format=AudioStreamWav.FormatEnum.Format16Bits,MixRate=44100,Stereo=false,Data=new byte[88200] };
            if (audio.SetMusicTempo(.5f)!=Error.Ok) throw new InvalidOperationException("The tempo before the suspension was refused.");
            audio.AdvancePresentation(); audio.SuspendMusic();
            if (player.Playing || !audio.MusicSuspended || audio.MusicKey!="") throw new InvalidOperationException("Suspending left the music playing or unheld.");
            if (audio.PlayMusic(interlude,"interlude")!=Error.Ok || audio.MusicKey!="interlude") throw new InvalidOperationException("Music could not play over a suspension.");
            if (audio.ResumeMusic(float.NaN)!=Error.InvalidParameter || audio.ResumeMusic(1,-1)!=Error.InvalidParameter || !audio.MusicSuspended || player.Stream!=interlude) throw new InvalidOperationException("An invalid resume changed playback.");
            if (audio.ResumeMusic(1,10)!=Error.Ok || player.Stream!=stream || audio.MusicKey!="next" || !Mathf.IsEqualApprox(player.PitchScale,.5f) || audio.MusicSuspended || player.VolumeLinear>.2f) throw new InvalidOperationException("Resuming lost the piece, its key or tempo, or did not start from silence.");
            for (int tick=0;tick<10;tick++) audio.AdvancePresentation();
            if (!Mathf.IsEqualApprox(player.VolumeLinear,1)) throw new InvalidOperationException("The resumed piece did not reach its volume.");
            if (audio.ResumeMusic()!=Error.DoesNotExist) throw new InvalidOperationException("A second resume found a piece.");
            audio.StopMusic(); audio.SuspendMusic(); audio.PlayMusic(interlude,"interlude");
            if (audio.ResumeMusic()!=Error.Ok || player.Playing || audio.MusicKey!="") throw new InvalidOperationException("Resuming suspended silence left the interlude playing.");
            audio.PlayMusic(stream,"next"); audio.SuspendMusic(); audio.DiscardSuspendedMusic();
            if (audio.MusicSuspended || audio.ResumeMusic()!=Error.DoesNotExist) throw new InvalidOperationException("A discarded piece could still resume.");
            audio.PlayMusic(stream,"next");
            GD.Print("AUDIO_MUSIC_SUSPEND_CONTRACT_OK held_piece=1 tempo_kept=1 from_silence=1 suspended_silence=1 invalid_preserves=1 discard=1");
            var sounds=new[] { new AudioStreamWav(),new AudioStreamWav(),new AudioStreamWav() };
            foreach (var sound in sounds) { sound.Format=AudioStreamWav.FormatEnum.Format16Bits; sound.MixRate=44100; sound.Data=new byte[88200]; }
            audio.PlaySound(stream,channel:7,loop:true);
            foreach (var sound in sounds) if (audio.PlaySound(sound,pool:[1,2])!=Error.Ok) throw new InvalidOperationException("Sound pool rejected playback.");
            if (audio.GetChild<AudioStreamPlayer>(2).Stream!=sounds[2] || audio.GetChild<AudioStreamPlayer>(3).Stream!=sounds[1] || audio.GetChild<AudioStreamPlayer>(8).Stream!=stream) throw new InvalidOperationException("Sound pool lost overlap, oldest-first replacement, or channel isolation.");
            if (audio.PlaySound(sounds[0],pool:[1,99])!=Error.InvalidParameter || audio.GetChild<AudioStreamPlayer>(2).Stream!=sounds[2]) throw new InvalidOperationException("Invalid sound pool mutated playback.");
            audio.StopSound(2); audio.PlaySound(sounds[0],pool:[1,2]);
            if (audio.GetChild<AudioStreamPlayer>(2).Stream!=sounds[2] || audio.GetChild<AudioStreamPlayer>(3).Stream!=sounds[0]) throw new InvalidOperationException("Sound pool did not reuse its free channel.");
            audio.PlaySound(stream,channel:5,loop:true);audio.PlaySound(stream,channel:6,loop:true);
            if(audio.FadeSound(stream,.25f,2)!=Error.Ok)throw new InvalidOperationException("A stream-bound gain ramp did not start.");
            audio.PlaySound(sounds[1],channel:6);
            for(int tick=0;tick<8;tick++)audio.AdvancePresentation();
            if(!Mathf.IsEqualApprox(audio.GetChild<AudioStreamPlayer>(6).VolumeLinear,.25f) || !Mathf.IsEqualApprox(audio.GetChild<AudioStreamPlayer>(7).VolumeLinear,1))throw new InvalidOperationException("Stream-bound fading changed a replacement voice or missed its current voice.");
            audio.StopSound(5);audio.StopSound(6);
            GD.Print("AUDIO_STREAM_GAIN_CONTRACT_OK matched_stream=1 replacement_isolated=1");
            audio.PlaySound(stream,channel:5,loop:true);audio.PlaySound(stream,channel:6,loop:true);audio.PlaySound(sounds[1],channel:6);
            if(audio.StopSound(stream)!=Error.Ok || audio.GetChild<AudioStreamPlayer>(6).Stream!=null || audio.GetChild<AudioStreamPlayer>(8).Stream!=null || audio.GetChild<AudioStreamPlayer>(7).Stream!=sounds[1] || !audio.GetChild<AudioStreamPlayer>(7).Playing)throw new InvalidOperationException("Stopping a stream missed one of its voices or stopped a replacement voice.");
            audio.StopSound(6);audio.PlaySound(stream,channel:7,loop:true);
            GD.Print("AUDIO_STREAM_STOP_CONTRACT_OK matched_stream=1 replacement_isolated=1");
            var positioned=audio.GetChild<AudioStreamPlayer>(1);int positionedBus=AudioServer.GetBusIndex(positioned.Bus);var panner=(AudioEffectPanner)AudioServer.GetBusEffect(positionedBus,0);
            if(audio.PlaySound(sounds[0],channel:0,position:Vector3.Right*6,listener:Vector3.Zero,right:Vector3.Right,radius:12)!=Error.Ok || Math.Abs(positioned.VolumeLinear-.25f)>.0001f || Math.Abs(panner.Pan-.5f)>.0001f)throw new InvalidOperationException("Positioned sound lost its distance/pan.");
            audio.FadeSound(0,.5f,1);audio.AdvancePresentation();if(Math.Abs(positioned.VolumeLinear-.125f)>.0001f)throw new InvalidOperationException("An authored fade bypassed spatial attenuation.");
            audio.PlaySound(sounds[0],channel:0,position:Vector3.Left*13,listener:Vector3.Zero,right:Vector3.Right);
            if(positioned.VolumeLinear>.000001f || panner.Pan>=0)throw new InvalidOperationException("Distant effects are still audible across the field.");
            var previousStream=positioned.Stream;
            if(audio.PlaySound(sounds[1],channel:0,position:Vector3.Zero)!=Error.InvalidParameter || positioned.Stream!=previousStream)throw new InvalidOperationException("Invalid positional input replaced playback.");
            audio.PlaySound(sounds[1],channel:0);audio.FadeSound(0,.6f,1);audio.AdvancePresentation();
            if(Math.Abs(positioned.VolumeLinear-.6f)>.0001f)throw new InvalidOperationException("A global cue inherited the previous spatial gain.");
            GD.Print("AUDIO_POSITION_CONTRACT_OK distance=1 stereo_pan=1 far_silent=1 fades_preserve_attenuation=1 invalid_preserves=1 global_reset=1");
            int cancelledReceipts=0,stoppedReceipts=0; var retired=new PresentationReceipt(100,0,1); var stopped=new PresentationReceipt(100,0,2);
            audio.CommandCompleted+=(receipt,interrupted)=> { if (receipt==retired && interrupted) cancelledReceipts++; if (receipt==stopped && !interrupted) stoppedReceipts++; };
            if (audio.WaitForSounds(retired,1<<7)!=Error.Ok || !audio.Cancel(retired) || audio.Cancel(retired)) throw new InvalidOperationException("Exact audio wait retirement failed.");
            audio.AdvancePresentation();
            if (cancelledReceipts!=1 || audio.GetChild<AudioStreamPlayer>(8).Stream!=stream) throw new InvalidOperationException("Cancelling an audio owner lost its one interrupted receipt or replaced playback.");
            if (audio.WaitForSounds(stopped,1<<7)!=Error.Ok || audio.StopSound(7)!=Error.Ok || stoppedReceipts!=1 || cancelledReceipts!=1) throw new InvalidOperationException("Stopping playback failed to complete its one live receipt.");
            audio.AdvancePresentation(); if (stoppedReceipts!=1) throw new InvalidOperationException("Stopped playback replayed a completion.");
            GD.Print("AUDIO_WAIT_RETIREMENT_CONTRACT_OK exact_cancel=1 interrupted_once=1 playback_retained=1 live_stop_receipt_once=1");
            GD.Print("AUDIO_POOL_CONTRACT_OK overlap=1 oldest_replacement=1 reserved_channel=1 invalid_pool=1 free_reuse=1");
            audio.Free();
            // Playback retires on the host mixer after its players release the streams.
            await ToSignal(GetTree().CreateTimer(.1),SceneTreeTimer.SignalName.Timeout);
            foreach (var sound in sounds) sound.Dispose();
            GD.Print("AUDIO_TEMPO_CONTRACT_OK pitch_compensation=1 source_time=1 invalid_target=1 new_stream_reset=1"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
