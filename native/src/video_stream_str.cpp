#include "video_stream_str.hpp"
#include <godot_cpp/core/class_db.hpp>
#include <godot_cpp/variant/packed_float32_array.hpp>
#include <algorithm>
#include <cmath>
#include <cstring>

using playstation_movie::Demuxer;
using playstation_movie::XaAudio;

bool VideoStreamPlaybackSTR::open(const String &path, int64_t start_sector, int first_frame, int audio_channel, uint64_t owner) {
 file = FileAccess::open(path, FileAccess::READ);
 if (file.is_null()) return false;
 int64_t length = (int64_t)file->get_length();
 if (length == 0 || length % playstation_movie::raw_sector_size != 0 || start_sector >= length / playstation_movie::raw_sector_size) {
  file.unref();
  return false;
 }
 sectors = length / playstation_movie::raw_sector_size;
 start = cursor = start_sector;
 demuxer.first_frame = first_frame;
 demuxer.audio_channel = audio_channel;
 this->owner = owner;
 // The picture's size and the sound's rate come from the first video and played audio sectors, so the player can
 // lay out before the first frame and set up its mixer.
 int width = 0, height = 0, channel = -1;
 bool sound = audio_channel == Demuxer::no_audio;
 for (int64_t index = start; index < sectors && (width == 0 || !sound); index++) {
  read_sector(index);
  const uint8_t *raw = sector.ptr();
  if (XaAudio::is_audio(raw)) {
   if (sound) continue;
   if (channel < 0) channel = audio_channel == Demuxer::first_audio_channel ? raw[17] : audio_channel;
   if (raw[17] != channel) continue;
   rate = XaAudio::sample_rate(raw[19]);
   sound = true;
  } else if (width == 0 && playstation_movie::is_video(raw)) {
   width = raw[40] | raw[41] << 8;
   height = raw[42] | raw[43] << 8;
  }
 }
 if (width <= 0 || height <= 0) {
  file.unref();
  return false;
 }
 texture = ImageTexture::create_from_image(Image::create(width, height, false, Image::FORMAT_RGB8));
 return true;
}

void VideoStreamPlaybackSTR::read_sector(int64_t index) {
 file->seek((uint64_t)index * playstation_movie::raw_sector_size);
 sector = file->get_buffer(playstation_movie::raw_sector_size);
}

void VideoStreamPlaybackSTR::_play() {
 if (file.is_null()) return;
 if (cursor >= sectors) _seek(0);
 playing = true;
 paused = false;
}

void VideoStreamPlaybackSTR::_stop() {
 playing = false;
 _seek(0);
}

void VideoStreamPlaybackSTR::_seek(double time) {
 this->time = std::max(0.0, time);
 cursor = std::min(sectors, start + (int64_t)(this->time * playstation_movie::sectors_per_second));
 shown = -1;
 shown_count = 0;
 demuxer.reset();
}

void VideoStreamPlaybackSTR::_update(double delta) {
 if (!playing || paused || file.is_null()) return;
 time += delta;
 int64_t target = std::min(sectors, start + (int64_t)std::floor(time * playstation_movie::sectors_per_second));
 while (cursor < target) {
  read_sector(cursor++);
  if (sector.size() != playstation_movie::raw_sector_size) {
   cursor = sectors;
   break;
  }
  if (demuxer.feed(sector.ptr())) {
   const playstation_movie::Picture &picture = demuxer.picture();
   PackedByteArray pixels;
   pixels.resize((int64_t)picture.rgb.size());
   std::memcpy(pixels.ptrw(), picture.rgb.data(), picture.rgb.size());
   image = Image::create_from_data(picture.width, picture.height, false, Image::FORMAT_RGB8, pixels);
   if (texture->get_width() == picture.width && texture->get_height() == picture.height) texture->update(image);
   else texture->set_image(image);
   shown = picture.number;
   shown_count++;
   if (Object *stream = ObjectDB::get_instance(owner)) stream->emit_signal("frame_shown", shown);
  }
  std::vector<int16_t> sound = demuxer.take_sound();
  if (!sound.empty()) {
   PackedFloat32Array mixed;
   mixed.resize((int64_t)sound.size());
   float *out = mixed.ptrw();
   for (size_t i = 0; i < sound.size(); i++) out[i] = sound[i] / 32768.0f;
   mix_audio((int32_t)(sound.size() / 2), mixed, 0);
  }
 }
 if (cursor >= sectors) playing = false;
}

void VideoStreamSTR::_bind_methods() {
 ClassDB::bind_method(D_METHOD("set_start_sector", "sector"), &VideoStreamSTR::set_start_sector);
 ClassDB::bind_method(D_METHOD("get_start_sector"), &VideoStreamSTR::get_start_sector);
 ClassDB::bind_method(D_METHOD("set_first_frame", "frame"), &VideoStreamSTR::set_first_frame);
 ClassDB::bind_method(D_METHOD("get_first_frame"), &VideoStreamSTR::get_first_frame);
 ClassDB::bind_method(D_METHOD("set_audio_channel", "channel"), &VideoStreamSTR::set_audio_channel);
 ClassDB::bind_method(D_METHOD("get_audio_channel"), &VideoStreamSTR::get_audio_channel);
 ClassDB::bind_method(D_METHOD("get_frame"), &VideoStreamSTR::get_frame);
 ClassDB::bind_method(D_METHOD("get_frames_shown"), &VideoStreamSTR::get_frames_shown);
 ClassDB::bind_method(D_METHOD("get_picture"), &VideoStreamSTR::get_picture);
 ADD_PROPERTY(PropertyInfo(Variant::INT, "start_sector", PROPERTY_HINT_RANGE, "0,1,1,or_greater"), "set_start_sector", "get_start_sector");
 ADD_PROPERTY(PropertyInfo(Variant::INT, "first_frame"), "set_first_frame", "get_first_frame");
 ADD_PROPERTY(PropertyInfo(Variant::INT, "audio_channel", PROPERTY_HINT_RANGE, "-2,31,1"), "set_audio_channel", "get_audio_channel");
 ADD_SIGNAL(MethodInfo("frame_shown", PropertyInfo(Variant::INT, "number")));
}

VideoStreamPlaybackSTR *VideoStreamSTR::current() const {
 return Object::cast_to<VideoStreamPlaybackSTR>(ObjectDB::get_instance(playback));
}

int VideoStreamSTR::get_frame() const {
 VideoStreamPlaybackSTR *played = current();
 return played ? played->frame() : -1;
}

int VideoStreamSTR::get_frames_shown() const {
 VideoStreamPlaybackSTR *played = current();
 return played ? played->frames_shown() : 0;
}

Ref<Image> VideoStreamSTR::get_picture() const {
 VideoStreamPlaybackSTR *played = current();
 return played ? played->picture() : Ref<Image>();
}

Ref<VideoStreamPlayback> VideoStreamSTR::_instantiate_playback() {
 Ref<VideoStreamPlaybackSTR> created;
 created.instantiate();
 if (!created->open(get_file(), start_sector, first_frame, audio_channel, get_instance_id())) return Ref<VideoStreamPlayback>();
 playback = created->get_instance_id();
 return created;
}
