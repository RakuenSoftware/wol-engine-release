#pragma once
#include "playstation_movie.hpp"
#include <godot_cpp/classes/audio_stream.hpp>
#include <godot_cpp/classes/audio_stream_playback_resampled.hpp>
#include <godot_cpp/classes/file_access.hpp>
#include <memory>
using namespace godot;

/// Plays XA ADPCM sound from a file of raw 2352-byte disc sectors, as installers copy streamed files, in an
/// AudioStreamPlayer. Sectors are read from the file and decoded one at a time as the mixer asks for sound; nothing
/// is converted or cached.
class AudioStreamPlaybackXA : public AudioStreamPlaybackResampled {
 GDCLASS(AudioStreamPlaybackXA, AudioStreamPlaybackResampled)
protected:
 static void _bind_methods() {}
public:
 /// The audio sectors a playback decodes, in order: each sector's index in the file and the frame its sound starts
 /// at. The last entry holds the file's sector count and the total frames.
 struct Sector { int64_t index, start; };
 /// Opens the file for the given played sectors at the given rate; false when it cannot be read.
 bool open(const String &path, std::shared_ptr<const std::vector<Sector>> sectors, int rate);
 void _start(double from) override;
 void _stop() override { playing = false; }
 bool _is_playing() const override { return playing; }
 int32_t _get_loop_count() const override { return 0; }
 double _get_playback_position() const override { return (double)position / rate; }
 void _seek(double time) override;
 int32_t _mix_resampled(AudioFrame *buffer, int32_t frames) override;
 double _get_stream_sampling_rate() const override { return rate; }
private:
 Ref<FileAccess> file;
 std::shared_ptr<const std::vector<Sector>> sectors;
 playstation_movie::XaAudio xa;
 uint8_t raw[playstation_movie::raw_sector_size];
 std::vector<int16_t> sound;
 size_t next = 0, offset = 0;
 int64_t position = 0;
 int rate = 37800;
 bool playing = false;
 /// Decodes the next played sector into sound; false at the end of the stream or of a short file.
 bool decode_next();
};

/// An XA sound resource: set its file to the installed raw-sector stream. A channel filter plays only the audio sectors
/// whose subheader file number (byte 16) and channel number (byte 17) match file_number and channel, up to and
/// including that channel's sector marked end of file (submode bit 0x80), as a drive's channel filter does for files
/// that interleave several tracks; -1 matches any number, and with both at -1 every audio sector plays to the end of
/// the file. Interleave then plays one of every interleave such sectors, as a drive reading a stream at a fraction of
/// its interleaving picks one sector of each group; streams that write each packet into several consecutive sectors
/// need it to play each packet once.
class AudioStreamXA : public AudioStream {
 GDCLASS(AudioStreamXA, AudioStream)
protected:
 static void _bind_methods();
public:
 void set_file(const String &path);
 String get_file() const { return file; }
 void set_interleave(int interleave);
 int get_interleave() const { return interleave; }
 void set_file_number(int file_number);
 int get_file_number() const { return file_number; }
 void set_channel(int channel);
 int get_channel() const { return channel; }
 Ref<AudioStreamPlayback> _instantiate_playback() const override;
 String _get_stream_name() const override { return file.get_file(); }
 double _get_length() const override;
 bool _is_monophonic() const override { return false; }
private:
 String file;
 int interleave = 1, file_number = -1, channel = -1;
 /// An audio sector's index in the file and its subheader: file number, channel number, submode and coding.
 struct Audio { int64_t index; uint8_t file, channel, submode, coding; };
 /// Every audio sector of the file; empty when the file is refused.
 std::vector<Audio> audio;
 int64_t sector_count = 0;
 /// The played sectors for the current interleave, or null when nothing plays.
 std::shared_ptr<const std::vector<AudioStreamPlaybackXA::Sector>> played;
 int rate = 37800;
 void pick();
};
