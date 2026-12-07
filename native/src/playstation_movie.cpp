#include "playstation_movie.hpp"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace playstation_movie {
namespace {

/// The run-length codes for AC coefficients: the MPEG-1 intra table without the sign bit that follows each code,
/// as (code bits, run, level). End of block is "10"; "000001" escapes to a 6-bit run and 10-bit signed level.
struct Code { const char *bits; uint8_t run; uint8_t level; };
const Code codes[] = {
 {"11",0,1},{"011",1,1},{"0100",0,2},{"0101",2,1},{"00101",0,3},{"00111",3,1},{"00110",4,1},
 {"000110",1,2},{"000111",5,1},{"000101",6,1},{"000100",7,1},
 {"0000110",0,4},{"0000100",2,2},{"0000111",8,1},{"0000101",9,1},
 {"00100110",0,5},{"00100001",0,6},{"00100101",1,3},{"00100100",3,2},{"00100111",10,1},{"00100011",11,1},{"00100010",12,1},{"00100000",13,1},
 {"0000001010",0,7},{"0000001100",1,4},{"0000001011",2,3},{"0000001111",4,2},{"0000001001",5,2},{"0000001110",14,1},{"0000001101",15,1},{"0000001000",16,1},
 {"000000011101",0,8},{"000000011000",0,9},{"000000010011",0,10},{"000000010000",0,11},{"000000011011",1,5},{"000000010100",2,4},
 {"000000011100",3,3},{"000000010010",4,3},{"000000011110",6,2},{"000000010101",7,2},{"000000010001",8,2},{"000000011111",17,1},
 {"000000011010",18,1},{"000000011001",19,1},{"000000010111",20,1},{"000000010110",21,1},
 {"0000000011010",0,12},{"0000000011001",0,13},{"0000000011000",0,14},{"0000000010111",0,15},{"0000000010110",1,6},{"0000000010101",1,7},
 {"0000000010100",2,5},{"0000000010011",3,4},{"0000000010010",5,3},{"0000000010001",9,2},{"0000000010000",10,2},{"0000000011111",22,1},
 {"0000000011110",23,1},{"0000000011101",24,1},{"0000000011100",25,1},{"0000000011011",26,1},
 {"00000000011111",0,16},{"00000000011110",0,17},{"00000000011101",0,18},{"00000000011100",0,19},{"00000000011011",0,20},{"00000000011010",0,21},
 {"00000000011001",0,22},{"00000000011000",0,23},{"00000000010111",0,24},{"00000000010110",0,25},{"00000000010101",0,26},{"00000000010100",0,27},
 {"00000000010011",0,28},{"00000000010010",0,29},{"00000000010001",0,30},{"00000000010000",0,31},
 {"000000000011000",0,32},{"000000000010111",0,33},{"000000000010110",0,34},{"000000000010101",0,35},{"000000000010100",0,36},{"000000000010011",0,37},
 {"000000000010010",0,38},{"000000000010001",0,39},{"000000000010000",0,40},{"000000000011111",1,8},{"000000000011110",1,9},{"000000000011101",1,10},
 {"000000000011100",1,11},{"000000000011011",1,12},{"000000000011010",1,13},{"000000000011001",1,14},
 {"0000000000010011",1,15},{"0000000000010010",1,16},{"0000000000010001",1,17},{"0000000000010000",1,18},{"0000000000010100",6,3},
 {"0000000000011010",11,2},{"0000000000011001",12,2},{"0000000000011000",13,2},{"0000000000010111",14,2},{"0000000000010110",15,2},
 {"0000000000010101",16,2},{"0000000000011111",27,1},{"0000000000011110",28,1},{"0000000000011101",29,1},{"0000000000011100",30,1},{"0000000000011011",31,1},
};

enum : uint8_t { kind_invalid, kind_coefficient, kind_end, kind_escape };
/// What the next 16 bits of the stream begin with: its kind, code length (sign excluded), run and level.
struct Entry { uint8_t kind = kind_invalid, length = 0, run = 0, level = 0; };

struct Table {
 Entry entries[1 << 16];
 Table() {
  auto fill = [this](const char *bits, Entry entry) {
   int length = (int)std::strlen(bits), prefix = 0;
   for (int i = 0; i < length; i++) prefix = prefix << 1 | (bits[i] == '1');
   entry.length = (uint8_t)length;
   for (int rest = 0; rest < 1 << (16 - length); rest++) entries[prefix << (16 - length) | rest] = entry;
  };
  for (const Code &code : codes) fill(code.bits, {kind_coefficient, 0, code.run, code.level});
  fill("10", {kind_end, 0, 0, 0});
  fill("000001", {kind_escape, 0, 0, 0});
 }
};
const Table &table() { static const Table instance; return instance; }

/// Zigzag scan position to natural (row-major) position in the 8x8 block.
const uint8_t zigzag[64] = {
 0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63};

/// The decoder's quantisation matrix in natural order: MPEG-1's default intra matrix with a DC weight of 2.
const uint8_t quantisation[64] = {
 2, 16, 19, 22, 26, 27, 29, 34, 16, 16, 22, 24, 27, 29, 34, 37, 19, 22, 26, 27, 29, 34, 34, 38, 22, 22, 26, 27, 29, 34, 37, 40,
 22, 26, 27, 29, 32, 35, 40, 48, 26, 27, 29, 32, 35, 40, 48, 58, 26, 27, 29, 34, 38, 46, 56, 69, 27, 29, 35, 38, 46, 56, 69, 83};

struct Cosines {
 float c[8][8];
 Cosines() {
  for (int x = 0; x < 8; x++)
   for (int u = 0; u < 8; u++) c[x][u] = (u == 0 ? std::sqrt(0.125f) : 0.5f) * std::cos((2 * x + 1) * u * 3.14159265358979f / 16);
 }
};
const Cosines &cosines() { static const Cosines instance; return instance; }

/// Bits read most significant first from little-endian 16-bit words.
class Bits {
public:
 Bits(const uint8_t *data, size_t size) : data(data), size(size) {}
 uint32_t peek16() {
  fill();
  return (buffer >> (count - 16)) & 0xFFFF;
 }
 uint32_t read(int n) {
  fill();
  uint32_t value = (buffer >> (count - n)) & ((1u << n) - 1);
  count -= n;
  return value;
 }
 bool exhausted() const { return position >= size + 4; }
private:
 const uint8_t *data;
 size_t size, position = 0;
 uint64_t buffer = 0;
 int count = 0;
 void fill() {
  while (count <= 32) {
   uint32_t word = position + 1 < size ? data[position] | data[position + 1] << 8 : 0;
   position += 2;
   buffer = buffer << 16 | word;
   count += 16;
  }
 }
};

/// Reads one block's coefficients and returns its 8x8 inverse transform. Returns false on an invalid code.
bool block(Bits &bits, int scale, float *out) {
 int32_t coefficients[64] = {};
 int dc = (int)bits.read(10);
 if (dc & 0x200) dc -= 0x400;
 coefficients[0] = dc * quantisation[0];
 int index = 0;
 const Table &codes = table();
 for (;;) {
  const Entry &entry = codes.entries[bits.peek16()];
  if (entry.kind == kind_invalid || bits.exhausted()) return false;
  bits.read(entry.length);
  if (entry.kind == kind_end) break;
  int run, level;
  if (entry.kind == kind_escape) {
   uint32_t raw = bits.read(16);
   run = (int)(raw >> 10);
   level = (int)(raw & 0x3FF);
   if (level & 0x200) level -= 0x400;
  } else {
   run = entry.run;
   level = bits.read(1) ? -entry.level : entry.level;
  }
  index += run + 1;
  if (index > 63) return false;
  int position = zigzag[index];
  int value = (level * scale * quantisation[position] + 4) / 8;
  coefficients[position] = std::clamp(value, -0x400, 0x3FF);
 }
 const Cosines &cos = cosines();
 float rows[64];
 for (int v = 0; v < 8; v++)
  for (int x = 0; x < 8; x++) {
   float sum = 0;
   for (int u = 0; u < 8; u++) sum += cos.c[x][u] * (float)coefficients[v * 8 + u];
   rows[v * 8 + x] = sum;
  }
 for (int y = 0; y < 8; y++)
  for (int x = 0; x < 8; x++) {
   float sum = 0;
   for (int v = 0; v < 8; v++) sum += cos.c[y][v] * rows[v * 8 + x];
   out[y * 8 + x] = sum;
  }
 return true;
}

uint8_t clamp_byte(float value) { return (uint8_t)std::clamp((int)std::lround(value), 0, 255); }

}

bool decode_frame(const uint8_t *data, size_t size, int width, int height, uint8_t *rgb) {
 if (size < 8 || width <= 0 || height <= 0) return false;
 int scale = data[4] | data[5] << 8, version = data[6] | data[7] << 8;
 if ((data[2] | data[3] << 8) != 0x3800 || version != 2) return false;
 Bits bits(data + 8, size - 8);
 int columns = (width + 15) / 16, rows = (height + 15) / 16;
 float cr[64], cb[64], y[4][64];
 // Macroblocks run down each column of the picture, then across.
 for (int column = 0; column < columns; column++)
  for (int row = 0; row < rows; row++) {
   if (!block(bits, scale, cr) || !block(bits, scale, cb)) return false;
   for (auto &luma : y)
    if (!block(bits, scale, luma)) return false;
   for (int py = 0; py < 16; py++)
    for (int px = 0; px < 16; px++) {
     int x = column * 16 + px, line = row * 16 + py;
     if (x >= width || line >= height) continue;
     int chroma = (py / 2) * 8 + px / 2;
     float luminance = y[(py / 8) * 2 + px / 8][(py % 8) * 8 + px % 8] + 128;
     float red = cr[chroma], blue = cb[chroma];
     uint8_t *pixel = rgb + ((size_t)line * width + x) * 3;
     pixel[0] = clamp_byte(luminance + 1.402f * red);
     pixel[1] = clamp_byte(luminance - 0.3437f * blue - 0.7143f * red);
     pixel[2] = clamp_byte(luminance + 1.772f * blue);
    }
  }
 return true;
}

bool Demuxer::feed(const uint8_t *sector) {
 if (XaAudio::is_audio(sector)) {
  if (audio_channel == no_audio) return false;
  int channel = sector[17];
  if (audio_channel == first_audio_channel && channel_met < 0) channel_met = channel;
  if (channel != (audio_channel == first_audio_channel ? channel_met : audio_channel)) return false;
  rate = XaAudio::sample_rate(sector[19]);
  xa.decode(sector, sound);
  return false;
 }
 const uint8_t *user = sector + 24;
 if (!is_video(sector)) return false;
 int chunk = user[4] | user[5] << 8, count = user[6] | user[7] << 8;
 int frame = (int)(user[8] | user[9] << 8 | user[10] << 16 | (uint32_t)user[11] << 24);
 size_t frame_size = user[12] | user[13] << 8 | user[14] << 16 | (size_t)user[15] << 24;
 int width = user[16] | user[17] << 8, height = user[18] | user[19] << 8;
 constexpr size_t payload = 2016;
 if (count <= 0 || chunk >= count || frame_size > (size_t)count * payload || width <= 0 || height <= 0) return false;
 if (frame < first_frame) return false;
 if (frame != assembly_frame) {
  assembly_frame = frame;
  assembly_width = width;
  assembly_height = height;
  chunks_left = count;
  chunks_seen.assign(count, false);
  assembly.assign((size_t)count * payload, 0);
 }
 if ((int)chunks_seen.size() != count || chunks_seen[chunk]) return false;
 chunks_seen[chunk] = true;
 std::memcpy(assembly.data() + (size_t)chunk * payload, user + 32, payload);
 if (--chunks_left != 0) return false;
 assembly_frame = -1;
 current.width = assembly_width;
 current.height = assembly_height;
 current.number = frame;
 current.rgb.assign((size_t)assembly_width * assembly_height * 3, 0);
 // The header's frame size can fall short of the coded data, so the bitstream may run to the end of its chunks.
 // A frame whose bitstream does not decode is skipped; the previous picture stays up.
 return decode_frame(assembly.data(), assembly.size(), assembly_width, assembly_height, current.rgb.data());
}

bool XaAudio::decode(const uint8_t *sector, std::vector<int16_t> &sound) {
 static const int positive[4] = {0, 60, 115, 98}, negative[4] = {0, 0, -52, -55};
 if (!is_decoded(sector[19])) return false;
 bool stereo = is_stereo(sector[19]);
 const uint8_t *data = sector + 24;
 for (int group = 0; group < 18; group++) {
  const uint8_t *g = data + group * 128;
  int16_t units[8][28];
  for (int unit = 0; unit < 8; unit++) {
   int parameter = g[4 + unit], range = parameter & 0x0F, filter = (parameter >> 4) & 0x03;
   if (range > 12) range = 9;
   int channel = stereo ? unit & 1 : 0;
   int32_t &old = history[channel][0], &older = history[channel][1];
   for (int i = 0; i < 28; i++) {
    int nibble = (g[16 + unit / 2 + i * 4] >> ((unit & 1) * 4)) & 0x0F;
    int32_t sample = (int32_t)(int16_t)(nibble << 12) >> range;
    sample += (old * positive[filter] + older * negative[filter] + 32) >> 6;
    sample = std::clamp(sample, -0x8000, 0x7FFF);
    older = old;
    old = sample;
    units[unit][i] = (int16_t)sample;
   }
  }
  if (stereo)
   for (int pair = 0; pair < 4; pair++)
    for (int i = 0; i < 28; i++) {
     sound.push_back(units[pair * 2][i]);
     sound.push_back(units[pair * 2 + 1][i]);
    }
  else
   for (int unit = 0; unit < 8; unit++)
    for (int i = 0; i < 28; i++) {
     sound.push_back(units[unit][i]);
     sound.push_back(units[unit][i]);
    }
 }
 return true;
}

void XaAudio::reset() { std::memset(history, 0, sizeof history); }

std::vector<int16_t> Demuxer::take_sound() {
 std::vector<int16_t> taken;
 taken.swap(sound);
 return taken;
}

void Demuxer::reset() {
 assembly_frame = -1;
 chunks_left = 0;
 channel_met = -1;
 sound.clear();
 xa.reset();
}

}
