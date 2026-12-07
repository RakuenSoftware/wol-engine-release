#pragma once
#include <cstddef>
#include <cstdint>
#include <vector>

/// PlayStation STR movies as the disc streams them: raw 2352-byte sectors at double speed (150 a second), with video
/// frames split into chunks across data sectors and XA ADPCM sound in interleaved audio sectors. This is the format
/// layer only; it has no Godot types so that it can be checked on its own.
namespace playstation_movie {

constexpr int raw_sector_size = 2352;
constexpr int sectors_per_second = 150;

/// A decoded video frame, 24-bit RGB rows top to bottom.
struct Picture {
 int width = 0, height = 0;
 int number = 0;
 std::vector<uint8_t> rgb;
};

/// Decodes one demuxed frame (the bitstream header and its run-length coded macroblocks) into rgb, which must hold
/// width * height * 3 bytes. Returns false for a bitstream this decoder does not read (only version 2 is known).
bool decode_frame(const uint8_t *data, size_t size, int width, int height, uint8_t *rgb);

/// XA ADPCM sound as audio sectors carry it: 18 sound groups of eight 28-sample units, 4-bit,
/// mono or stereo at 37.8 or 18.9 kHz as the sector's coding byte says. Each channel's two-sample prediction history
/// runs on from one decoded sector to the next.
class XaAudio {
public:
 /// Whether a raw sector is an audio sector (submode bit 0x04).
 static bool is_audio(const uint8_t *sector) { return sector[18] & 0x04; }
 /// What an audio sector's coding byte (sector[19]) says of its sound. Only 4-bit sound is decoded; 8-bit is skipped.
 static bool is_decoded(uint8_t coding) { return !(coding & 0x10); }
 static bool is_stereo(uint8_t coding) { return coding & 0x01; }
 static int sample_rate(uint8_t coding) { return coding & 0x04 ? 18900 : 37800; }
 /// Stereo frames one decoded audio sector yields: 2016 for stereo, 4032 for mono.
 static int frames(uint8_t coding) { return is_stereo(coding) ? 2016 : 4032; }
 /// Decodes a raw audio sector, appending frames(sector[19]) interleaved stereo 16-bit frames to sound (mono sound
 /// on both sides). An 8-bit sector appends nothing and returns false.
 bool decode(const uint8_t *sector, std::vector<int16_t> &sound);
 /// Forgets the prediction history, as before a sector that does not follow the last one decoded.
 void reset();
private:
 int32_t history[2][2] = {};
};

/// Whether a raw sector carries an STR video chunk: a video (0x02) or data (0x08) submode sector whose user data
/// starts with the chunk header's 0x0160 status word. Games mark their movie sectors either way.
inline bool is_video(const uint8_t *sector) {
 return !(sector[18] & 0x04) && (sector[18] & 0x0A) && (sector[24] | sector[25] << 8) == 0x0160;
}

/// Gathers a stream's sectors in order into whole video frames and decoded sound.
class Demuxer {
public:
 /// No XA sound is decoded.
 static constexpr int no_audio = -2;
 /// The sound of the first XA channel met is decoded, as when a game sets no channel filter.
 static constexpr int first_audio_channel = -1;
 /// Chunks of frames numbered below first_frame are dropped, as a game's sector filter starting a movie part-way.
 int first_frame = 0;
 /// The XA channel (subheader byte 17) whose sound is decoded, or no_audio or first_audio_channel; sound of other
 /// channels is skipped, as the drive's channel filter does.
 int audio_channel = first_audio_channel;
 /// Feeds the next raw sector. Video chunks are collected until their frame is complete; audio sectors of the chosen
 /// channel are decoded and appended to the pending sound. Returns true when the sector completed a frame, now in
 /// picture().
 bool feed(const uint8_t *sector);
 const Picture &picture() const { return current; }
 /// Interleaved stereo 16-bit sound decoded since the last take, at sample_rate().
 std::vector<int16_t> take_sound();
 int sample_rate() const { return rate; }
 /// Forgets partial frames, pending sound and the ADPCM history, as after a seek.
 void reset();
private:
 Picture current;
 std::vector<uint8_t> assembly;
 std::vector<bool> chunks_seen;
 int assembly_frame = -1, chunks_left = 0, assembly_width = 0, assembly_height = 0;
 std::vector<int16_t> sound;
 XaAudio xa;
 int rate = 37800;
 int channel_met = -1;
};

}
