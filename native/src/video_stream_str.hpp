#pragma once
#include "playstation_movie.hpp"
#include <godot_cpp/classes/file_access.hpp>
#include <godot_cpp/classes/image.hpp>
#include <godot_cpp/classes/image_texture.hpp>
#include <godot_cpp/classes/video_stream.hpp>
#include <godot_cpp/classes/video_stream_playback.hpp>
using namespace godot;

/// Plays a PlayStation STR movie kept as its raw 2352-byte disc sectors, as installers copy streamed files, in a
/// VideoStreamPlayer. Sectors are read at the disc's double speed as time advances: audio sectors are decoded and
/// mixed, and each video frame is shown once its last chunk has arrived, so picture and sound keep the disc's own
/// interleaving. Nothing is converted or cached.
class VideoStreamPlaybackSTR : public VideoStreamPlayback {
 GDCLASS(VideoStreamPlaybackSTR, VideoStreamPlayback)
protected:
 static void _bind_methods() {}
public:
 /// Opens the file to play from start_sector with the stream's filters; false when it is missing, not whole raw
 /// sectors, or holds no video sector from start_sector on.
 bool open(const String &path, int64_t start_sector, int first_frame, int audio_channel, uint64_t owner);
 void _play() override;
 void _stop() override;
 bool _is_playing() const override { return playing; }
 void _set_paused(bool paused) override { this->paused = paused; }
 bool _is_paused() const override { return paused; }
 double _get_length() const override { return (double)(sectors - start) / playstation_movie::sectors_per_second; }
 double _get_playback_position() const override { return time; }
 void _seek(double time) override;
 void _set_audio_track(int32_t) override {}
 Ref<Texture2D> _get_texture() const override { return texture; }
 void _update(double delta) override;
 int32_t _get_channels() const override { return 2; }
 int32_t _get_mix_rate() const override { return rate; }
 /// The STR frame number on screen, -1 before the first; frames shown since play; the picture on screen.
 int frame() const { return shown; }
 int frames_shown() const { return shown_count; }
 Ref<Image> picture() const { return image; }
private:
 Ref<FileAccess> file;
 Ref<ImageTexture> texture;
 Ref<Image> image;
 playstation_movie::Demuxer demuxer;
 PackedByteArray sector;
 int64_t sectors = 0, start = 0, cursor = 0;
 double time = 0;
 int rate = 37800, shown = -1, shown_count = 0;
 bool playing = false, paused = false;
 uint64_t owner = 0;
 void read_sector(int64_t index);
};

/// A STR movie resource: set its file to the installed raw-sector stream. start_sector, first_frame and
/// audio_channel read part of a stream the way a game's movie player starts one: from a sector, dropping frames
/// numbered before first_frame, with the sound of one XA channel. The latest playback's frame on screen is reported
/// by get_frame, get_frames_shown and get_picture, and each shown frame emits frame_shown.
class VideoStreamSTR : public VideoStream {
 GDCLASS(VideoStreamSTR, VideoStream)
protected:
 static void _bind_methods();
public:
 Ref<VideoStreamPlayback> _instantiate_playback() override;
 void set_start_sector(int64_t value) { start_sector = value < 0 ? 0 : value; }
 int64_t get_start_sector() const { return start_sector; }
 void set_first_frame(int value) { first_frame = value; }
 int get_first_frame() const { return first_frame; }
 void set_audio_channel(int value) { audio_channel = value < playstation_movie::Demuxer::no_audio ? playstation_movie::Demuxer::no_audio : value; }
 int get_audio_channel() const { return audio_channel; }
 int get_frame() const;
 int get_frames_shown() const;
 Ref<Image> get_picture() const;
private:
 int64_t start_sector = 0;
 int first_frame = 0;
 int audio_channel = playstation_movie::Demuxer::first_audio_channel;
 uint64_t playback = 0;
 VideoStreamPlaybackSTR *current() const;
};
