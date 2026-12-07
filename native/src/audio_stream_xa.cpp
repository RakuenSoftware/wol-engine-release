#include "audio_stream_xa.hpp"
#include <godot_cpp/core/class_db.hpp>
#include <algorithm>
#include <cmath>

using playstation_movie::XaAudio;
using playstation_movie::raw_sector_size;

bool AudioStreamPlaybackXA::open(const String &path, std::shared_ptr<const std::vector<Sector>> sectors, int rate) {
 file = FileAccess::open(path, FileAccess::READ);
 if (file.is_null() || !sectors) return false;
 this->sectors = std::move(sectors);
 this->rate = rate;
 // A mono sector, the larger, decodes to 4032 frames; keep the mixer from allocating once playing.
 sound.reserve(4032 * 2);
 return true;
}

bool AudioStreamPlaybackXA::decode_next() {
 if (next + 1 >= sectors->size()) return false;
 file->seek((uint64_t)(*sectors)[next].index * raw_sector_size);
 if (file->get_buffer(raw, raw_sector_size) != (uint64_t)raw_sector_size) return false;
 next++;
 sound.clear();
 offset = 0;
 xa.decode(raw, sound);
 return true;
}

void AudioStreamPlaybackXA::_start(double from) {
 _seek(from);
 playing = true;
 begin_resample();
}

void AudioStreamPlaybackXA::_seek(double time) {
 const std::vector<Sector> &list = *sectors;
 int64_t total = list.back().start;
 int64_t frame = std::clamp((int64_t)std::llround(std::max(0.0, time) * rate), (int64_t)0, total);
 xa.reset();
 sound.clear();
 offset = 0;
 position = frame;
 next = list.size() - 1;
 if (frame == total) return;
 // The sector holding the frame. Its prediction history is what the played sector before it leaves, so that one is
 // decoded first and its sound dropped.
 auto found = std::upper_bound(list.begin(), list.end() - 1, frame, [](int64_t value, const Sector &sector) { return value < sector.start; });
 size_t target = (size_t)(found - list.begin()) - 1;
 next = target == 0 ? 0 : target - 1;
 if (next < target && !decode_next()) {
  next = list.size() - 1;
  return;
 }
 if (decode_next()) offset = (size_t)(frame - list[target].start);
}

int32_t AudioStreamPlaybackXA::_mix_resampled(AudioFrame *buffer, int32_t frames) {
 int32_t done = 0;
 while (done < frames && playing) {
  size_t available = sound.size() / 2 - offset;
  if (available == 0) {
   if (!decode_next()) playing = false;
   continue;
  }
  int32_t count = (int32_t)std::min(available, (size_t)(frames - done));
  const int16_t *from = sound.data() + offset * 2;
  for (int32_t i = 0; i < count; i++) {
   buffer[done + i].left = from[i * 2] / 32768.0f;
   buffer[done + i].right = from[i * 2 + 1] / 32768.0f;
  }
  offset += count;
  done += count;
  position += count;
 }
 for (int32_t i = done; i < frames; i++) buffer[i].left = buffer[i].right = 0;
 return done;
}

void AudioStreamXA::_bind_methods() {
 ClassDB::bind_method(D_METHOD("set_file", "file"), &AudioStreamXA::set_file);
 ClassDB::bind_method(D_METHOD("get_file"), &AudioStreamXA::get_file);
 ClassDB::bind_method(D_METHOD("set_interleave", "interleave"), &AudioStreamXA::set_interleave);
 ClassDB::bind_method(D_METHOD("get_interleave"), &AudioStreamXA::get_interleave);
 ClassDB::bind_method(D_METHOD("set_file_number", "file_number"), &AudioStreamXA::set_file_number);
 ClassDB::bind_method(D_METHOD("get_file_number"), &AudioStreamXA::get_file_number);
 ClassDB::bind_method(D_METHOD("set_channel", "channel"), &AudioStreamXA::set_channel);
 ClassDB::bind_method(D_METHOD("get_channel"), &AudioStreamXA::get_channel);
 ADD_PROPERTY(PropertyInfo(Variant::STRING, "file", PROPERTY_HINT_FILE), "set_file", "get_file");
 ADD_PROPERTY(PropertyInfo(Variant::INT, "interleave", PROPERTY_HINT_RANGE, "1,16,1,or_greater"), "set_interleave", "get_interleave");
 ADD_PROPERTY(PropertyInfo(Variant::INT, "file_number", PROPERTY_HINT_RANGE, "-1,255,1"), "set_file_number", "get_file_number");
 ADD_PROPERTY(PropertyInfo(Variant::INT, "channel", PROPERTY_HINT_RANGE, "-1,255,1"), "set_channel", "get_channel");
}

void AudioStreamXA::set_file(const String &path) {
 file = path;
 audio.clear();
 sector_count = 0;
 Ref<FileAccess> source = FileAccess::open(path, FileAccess::READ);
 int64_t length = source.is_null() ? 0 : (int64_t)source->get_length();
 if (length != 0 && length % raw_sector_size == 0) {
  sector_count = length / raw_sector_size;
  // Only each sector's header is read: sync, address, mode and the subheader that marks audio and its coding.
  uint8_t header[24];
  for (int64_t index = 0; index < sector_count; index++) {
   source->seek((uint64_t)index * raw_sector_size);
   if (source->get_buffer(header, sizeof header) != sizeof header) break;
   if (XaAudio::is_audio(header)) audio.push_back({index, header[16], header[17], header[18], header[19]});
  }
 }
 pick();
 emit_changed();
}

void AudioStreamXA::set_interleave(int interleave) {
 this->interleave = std::max(1, interleave);
 pick();
 emit_changed();
}

void AudioStreamXA::set_file_number(int file_number) {
 this->file_number = std::max(-1, file_number);
 pick();
 emit_changed();
}

void AudioStreamXA::set_channel(int channel) {
 this->channel = std::max(-1, channel);
 pick();
 emit_changed();
}

void AudioStreamXA::pick() {
 auto list = std::make_shared<std::vector<AudioStreamPlaybackXA::Sector>>();
 int64_t start = 0;
 bool filtered = file_number >= 0 || channel >= 0;
 size_t ordinal = 0;
 for (const Audio &sector : audio) {
  if ((file_number >= 0 && sector.file != file_number) || (channel >= 0 && sector.channel != channel)) continue;
  if (ordinal++ % (size_t)interleave == 0 && XaAudio::is_decoded(sector.coding)) {
   if (list->empty()) rate = XaAudio::sample_rate(sector.coding);
   list->push_back({sector.index, start});
   start += XaAudio::frames(sector.coding);
  }
  if (filtered && (sector.submode & 0x80)) break;
 }
 if (list->empty()) {
  played.reset();
  return;
 }
 list->push_back({sector_count, start});
 played = std::move(list);
}

double AudioStreamXA::_get_length() const {
 return played ? (double)played->back().start / rate : 0.0;
}

Ref<AudioStreamPlayback> AudioStreamXA::_instantiate_playback() const {
 if (!played) return Ref<AudioStreamPlayback>();
 Ref<AudioStreamPlaybackXA> playback;
 playback.instantiate();
 if (!playback->open(file, played, rate)) return Ref<AudioStreamPlayback>();
 return playback;
}
