#include "ps2_spu2.hpp"
#include <algorithm>
#include <cstring>

namespace {
constexpr uint32_t AddressMask = Ps2Spu2::MemoryWords - 1;
constexpr int32_t AdpcmPositive[5] = { 0, 60, 115, 98, 122 };
constexpr int32_t AdpcmNegative[5] = { 0, 0, -52, -55, -60 };
// Reverb registers, in the order of their address (from 0x2e4 of a core) and coefficient (from 0x774) blocks.
enum { ApfSize1, ApfSize2, LSame, RSame, LComb1, RComb1, LComb2, RComb2, LSameSource, RSameSource, LDiff, RDiff, LComb3, RComb3,
 LComb4, RComb4, LDiffSource, RDiffSource, LApf1, RApf1, LApf2, RApf2 };
enum { Iir, Comb1, Comb2, Comb3, Comb4, Wall, Apf1, Apf2, InLeft, InRight };

// The SPU's 4-point Gaussian interpolation weights (shared by the PlayStation SPU and the SPU2), as documented
// in the psx-spx hardware reference ("4-Point Gaussian Interpolation").
constexpr int16_t Gauss[512] = {
 -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1,
 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 3, 3,
 3, 4, 4, 5, 5, 6, 7, 7, 8, 9, 9, 10, 11, 12, 13, 14,
 15, 16, 17, 18, 19, 21, 22, 24, 25, 27, 28, 30, 32, 33, 35, 37,
 39, 41, 44, 46, 48, 51, 53, 56, 58, 61, 64, 67, 70, 73, 77, 80,
 84, 87, 91, 95, 99, 103, 107, 111, 116, 120, 125, 130, 135, 140, 145, 150,
 156, 161, 167, 173, 179, 186, 192, 199, 205, 212, 219, 227, 234, 242, 250, 257,
 266, 274, 283, 291, 300, 309, 319, 328, 338, 348, 358, 369, 379, 390, 401, 412,
 424, 436, 448, 460, 473, 485, 498, 512, 525, 539, 553, 567, 582, 597, 612, 627,
 643, 659, 675, 692, 708, 726, 743, 761, 779, 797, 816, 835, 854, 874, 894, 914,
 935, 956, 977, 999, 1020, 1043, 1066, 1089, 1112, 1136, 1160, 1184, 1209, 1234, 1260, 1286,
 1312, 1339, 1366, 1394, 1422, 1450, 1479, 1508, 1537, 1567, 1598, 1628, 1660, 1691, 1723, 1756,
 1789, 1822, 1856, 1890, 1924, 1959, 1995, 2031, 2067, 2104, 2141, 2179, 2217, 2256, 2295, 2334,
 2374, 2415, 2456, 2497, 2539, 2582, 2624, 2668, 2712, 2756, 2801, 2846, 2892, 2938, 2985, 3032,
 3079, 3128, 3176, 3225, 3275, 3325, 3376, 3427, 3479, 3531, 3584, 3637, 3691, 3745, 3799, 3855,
 3910, 3967, 4023, 4081, 4138, 4197, 4255, 4315, 4374, 4435, 4495, 4557, 4619, 4681, 4744, 4807,
 4871, 4935, 5000, 5065, 5131, 5197, 5264, 5332, 5399, 5468, 5536, 5606, 5676, 5746, 5817, 5888,
 5959, 6032, 6104, 6177, 6251, 6325, 6400, 6475, 6550, 6626, 6702, 6779, 6856, 6934, 7012, 7091,
 7170, 7249, 7329, 7409, 7490, 7571, 7653, 7735, 7817, 7900, 7983, 8066, 8150, 8234, 8319, 8404,
 8489, 8575, 8661, 8748, 8834, 8922, 9009, 9097, 9185, 9273, 9362, 9451, 9541, 9630, 9720, 9811,
 9901, 9992, 10083, 10174, 10266, 10358, 10450, 10542, 10635, 10727, 10820, 10913, 11007, 11100, 11194, 11288,
 11382, 11476, 11571, 11665, 11760, 11855, 11950, 12045, 12140, 12236, 12331, 12427, 12522, 12618, 12714, 12809,
 12905, 13001, 13097, 13193, 13289, 13385, 13481, 13577, 13673, 13769, 13865, 13961, 14056, 14152, 14248, 14343,
 14439, 14534, 14630, 14725, 14820, 14915, 15010, 15104, 15199, 15293, 15387, 15481, 15575, 15669, 15762, 15855,
 15948, 16041, 16133, 16226, 16317, 16409, 16500, 16592, 16682, 16773, 16863, 16953, 17042, 17131, 17220, 17308,
 17396, 17484, 17571, 17658, 17744, 17830, 17916, 18001, 18086, 18170, 18254, 18337, 18420, 18502, 18584, 18665,
 18746, 18826, 18905, 18985, 19063, 19141, 19219, 19295, 19372, 19447, 19522, 19597, 19671, 19744, 19816, 19888,
 19959, 20030, 20100, 20169, 20238, 20306, 20373, 20439, 20505, 20570, 20634, 20698, 20760, 20822, 20884, 20944,
 21004, 21063, 21121, 21178, 21235, 21290, 21345, 21399, 21452, 21505, 21556, 21607, 21657, 21706, 21754, 21801,
 21848, 21893, 21938, 21982, 22025, 22066, 22107, 22148, 22187, 22225, 22262, 22299, 22334, 22369, 22402, 22435,
 22467, 22498, 22527, 22556, 22584, 22611, 22637, 22662, 22686, 22709, 22731, 22752, 22772, 22791, 22809, 22826,
 22842, 22857, 22872, 22885, 22897, 22908, 22918, 22927, 22935, 22942, 22948, 22953, 22957, 22960, 22962, 22963,
};
int32_t clamp16(int32_t value) { return std::clamp(value, -0x8000, 0x7fff); }
uint32_t address(uint16_t high, uint16_t low) { return (uint32_t(high & 0xf) << 16) | low; }

/// One step of the ADSR or volume-sweep stepping: a 7-bit rate gives a shift (rate / 4) and a step (rate % 4), so
/// rates below 44 step every sample by a larger amount and rates above it step by the base amount every 2^(n-11) samples.
void envelope_step(int rate, bool exponential, bool decrease, int32_t level, int32_t &step, int32_t &cycles) {
 int shift = rate >> 2;
 int32_t base = decrease ? -8 + (rate & 3) : 7 - (rate & 3);
 cycles = 1 << std::max(0, shift - 11);
 step = base << std::max(0, 11 - shift);
 if (exponential && !decrease && level > 0x6000) cycles *= 4;
 if (exponential && decrease) step = int32_t(int64_t(step) * level >> 15);
}
}

Ps2Spu2::Ps2Spu2() : ram(MemoryWords, 0) {}

int32_t Ps2Spu2::volume(uint16_t value) {
 // Fixed volume: 15 bits, signed, as the upper bits of a 16-bit volume. Sweeping volumes start from their bits here.
 return int16_t(uint16_t(value << 1));
}

uint16_t Ps2Spu2::read(uint32_t offset) {
 offset &= 0x7fe;
 if (offset < 0x760) {
  Core &c = core[offset >= 0x400 ? 1 : 0];
  uint32_t r = offset & 0x3ff;
  if (r < 0x180) {
   Voice &v = c.voice[r >> 4];
   switch ((r & 0xf) >> 1) {
   case 0: return v.volume[0];
   case 1: return v.volume[1];
   case 2: return v.pitch;
   case 3: return v.adsr1;
   case 4: return v.adsr2;
   case 5: return uint16_t(v.envelope);
   default: return uint16_t(v.output);
   }
  }
  if (r >= 0x1c0 && r < 0x2e0) {
   Voice &v = c.voice[(r - 0x1c0) / 12];
   switch (((r - 0x1c0) % 12) >> 1) {
   case 0: return uint16_t(v.start >> 16);
   case 1: return uint16_t(v.start);
   case 2: return uint16_t(v.loop >> 16);
   case 3: return uint16_t(v.loop);
   case 4: return uint16_t(v.next >> 16);
   default: return uint16_t(v.next);
   }
  }
  switch (r) {
  case 0x180: return uint16_t(c.pitch_modulation);
  case 0x182: return uint16_t(c.pitch_modulation >> 16);
  case 0x184: return uint16_t(c.noise);
  case 0x186: return uint16_t(c.noise >> 16);
  case 0x188: return uint16_t(c.dry[0]);
  case 0x18a: return uint16_t(c.dry[0] >> 16);
  case 0x18c: return uint16_t(c.wet[0]);
  case 0x18e: return uint16_t(c.wet[0] >> 16);
  case 0x190: return uint16_t(c.dry[1]);
  case 0x192: return uint16_t(c.dry[1] >> 16);
  case 0x194: return uint16_t(c.wet[1]);
  case 0x196: return uint16_t(c.wet[1] >> 16);
  case 0x198: return c.mix;
  case 0x19a: return c.attributes;
  case 0x19c: return uint16_t(c.irq >> 16);
  case 0x19e: return uint16_t(c.irq);
  case 0x1a8: return uint16_t(c.transfer >> 16);
  case 0x1aa: return uint16_t(c.transfer);
  case 0x2e0: return uint16_t(c.effect_start >> 16);
  case 0x2e2: return uint16_t(c.effect_start);
  case 0x33c: return uint16_t(c.effect_end >> 16);
  case 0x340: return uint16_t(c.end_flags);
  case 0x342: return uint16_t(c.end_flags >> 16);
  case 0x344: return 0x80;  // status: the last transfer has completed (transfers complete at once), no interrupt pending
  default:
   if (r >= 0x2e4 && r < 0x33c) {
    uint32_t value = c.effect_address[(r - 0x2e4) >> 2];
    return uint16_t((r & 2) ? value : value >> 16);
   }
   return 0;
  }
 }
 if (offset < 0x7b0) {
  Core &c = core[(offset - 0x760) / 0x28];
  int k = ((offset - 0x760) % 0x28) >> 1;
  switch (k) {
  case 0: case 1: return c.master[k];
  case 2: case 3: return c.effect_volume[k - 2];
  case 4: case 5: return c.external_volume[k - 4];
  case 6: case 7: return c.input_volume[k - 6];
  case 8: case 9: return c.master[k - 8];
  default: return uint16_t(c.effect_coefficient[k - 10]);
  }
 }
 return 0;
}

void Ps2Spu2::write(uint32_t offset, uint16_t value) {
 offset &= 0x7fe;
 if (offset < 0x760) {
  Core &c = core[offset >= 0x400 ? 1 : 0];
  uint32_t r = offset & 0x3ff;
  if (r < 0x180) {
   Voice &v = c.voice[r >> 4];
   switch ((r & 0xf) >> 1) {
   case 0: v.volume[0] = value; break;
   case 1: v.volume[1] = value; break;
   case 2: v.pitch = value; break;
   case 3: v.adsr1 = value; break;
   case 4: v.adsr2 = value; break;
   case 5: v.envelope = int16_t(value) & 0x7fff; break;
   default: break;
   }
   return;
  }
  if (r >= 0x1c0 && r < 0x2e0) {
   Voice &v = c.voice[(r - 0x1c0) / 12];
   auto high = [&](uint32_t &a) { a = ((uint32_t(value) & 0xf) << 16) | (a & 0xffff); };
   auto low = [&](uint32_t &a) { a = (a & 0xf0000) | value; };
   switch (((r - 0x1c0) % 12) >> 1) {
   case 0: high(v.start); break;
   case 1: low(v.start); break;
   case 2: high(v.loop); v.custom_loop = true; break;
   case 3: low(v.loop); v.custom_loop = true; break;
   case 4: high(v.next); break;
   default: low(v.next); break;
   }
   return;
  }
  auto low = [&](uint32_t &bits) { bits = (bits & 0xff0000) | value; };
  auto high = [&](uint32_t &bits) { bits = (bits & 0xffff) | (uint32_t(value & 0xff) << 16); };
  switch (r) {
  case 0x180: low(c.pitch_modulation); break;
  case 0x182: high(c.pitch_modulation); break;
  case 0x184: low(c.noise); break;
  case 0x186: high(c.noise); break;
  case 0x188: low(c.dry[0]); break;
  case 0x18a: high(c.dry[0]); break;
  case 0x18c: low(c.wet[0]); break;
  case 0x18e: high(c.wet[0]); break;
  case 0x190: low(c.dry[1]); break;
  case 0x192: high(c.dry[1]); break;
  case 0x194: low(c.wet[1]); break;
  case 0x196: high(c.wet[1]); break;
  case 0x198: c.mix = value; break;
  case 0x19a: c.attributes = value; break;
  case 0x19c: c.irq = address(value, uint16_t(c.irq)); break;
  case 0x19e: c.irq = address(uint16_t(c.irq >> 16), value); break;
  case 0x1a0: for (int i = 0; i < 16; i++) if (value & (1 << i)) key_on(c, i); break;
  case 0x1a2: for (int i = 0; i < 8; i++) if (value & (1 << i)) key_on(c, 16 + i); break;
  case 0x1a4: for (int i = 0; i < 16; i++) if (value & (1 << i)) key_off(c, i); break;
  case 0x1a6: for (int i = 0; i < 8; i++) if (value & (1 << i)) key_off(c, 16 + i); break;
  case 0x1a8: c.transfer = address(value, uint16_t(c.transfer)); break;
  case 0x1aa: c.transfer = address(uint16_t(c.transfer >> 16), value); break;
  case 0x1ac: ram[c.transfer] = value; c.transfer = (c.transfer + 1) & AddressMask; break;
  case 0x2e0: c.effect_start = address(value, uint16_t(c.effect_start)); c.effect_position = 0; break;
  case 0x2e2: c.effect_start = address(uint16_t(c.effect_start >> 16), value); c.effect_position = 0; break;
  case 0x33c: c.effect_end = (uint32_t(value & 0xf) << 16) | 0xffff; break;
  default:
   if (r >= 0x2e4 && r < 0x33c) {
    uint32_t &a = c.effect_address[(r - 0x2e4) >> 2];
    a = (r & 2) ? address(uint16_t(a >> 16), value) : address(value, uint16_t(a));
   }
   break;
  }
  return;
 }
 if (offset < 0x7b0) {
  Core &c = core[(offset - 0x760) / 0x28];
  int k = ((offset - 0x760) % 0x28) >> 1;
  switch (k) {
  case 0: case 1: c.master[k] = value; break;
  case 2: case 3: c.effect_volume[k - 2] = value; break;
  case 4: case 5: c.external_volume[k - 4] = value; break;
  case 6: case 7: c.input_volume[k - 6] = value; break;
  case 8: case 9: break;
  default: c.effect_coefficient[k - 10] = int16_t(value); break;
  }
 }
}

void Ps2Spu2::dma_write(int core_index, const uint16_t *data, uint32_t words) {
 Core &c = core[core_index & 1];
 for (uint32_t i = 0; i < words; i++) {
  ram[c.transfer] = data[i];
  c.transfer = (c.transfer + 1) & AddressMask;
 }
}

void Ps2Spu2::key_on(Core &c, int index) {
 Voice &v = c.voice[index];
 v.next = v.start & ~7u;
 v.phase = Phase::Attack;
 v.envelope = 0;
 v.envelope_wait = 0;
 v.counter = 0;
 v.position = 28;
 std::memset(v.history, 0, sizeof v.history);
 v.previous[0] = v.previous[1] = 0;
 v.output = 0;
 c.end_flags &= ~(1u << index);
}

void Ps2Spu2::key_off(Core &c, int index) {
 Voice &v = c.voice[index];
 if (v.phase != Phase::Off) {
  v.phase = Phase::Release;
  v.envelope_wait = 0;
 }
}

void Ps2Spu2::decode_block(Core &c, int index, Voice &v) {
 uint32_t block = v.next & AddressMask & ~7u;
 uint16_t header = ram[block];
 int shift = header & 0xf, filter = std::min((header >> 4) & 7, 4), flags = header >> 8;
 if (shift > 12) shift = 9;
 if ((flags & 4) && !v.custom_loop) v.loop = block;
 for (int i = 0; i < 28; i++) {
  int32_t nibble = int16_t(uint16_t(((ram[(block + 1 + i / 4) & AddressMask] >> ((i & 3) * 4)) & 0xf) << 12)) >> shift;
  int32_t sample = clamp16(nibble + ((v.previous[0] * AdpcmPositive[filter] + v.previous[1] * AdpcmNegative[filter] + 32) >> 6));
  v.previous[1] = v.previous[0];
  v.previous[0] = sample;
  v.decoded[i] = int16_t(sample);
 }
 v.position = 0;
 if (flags & 1) {
  // Loop end: the voice continues at its loop address, and stops there unless the block repeats.
  c.end_flags |= 1u << index;
  v.next = v.loop & ~7u;
  if (!(flags & 2)) {
   v.phase = Phase::Off;
   v.envelope = 0;
  }
 } else {
  v.next = (block + 8) & AddressMask;
 }
}

int32_t Ps2Spu2::next_sample(Core &c, int index, Voice &v) {
 if (v.position >= 28) decode_block(c, index, v);
 return v.decoded[v.position++];
}

void Ps2Spu2::step_envelope(Voice &v) {
 if (v.phase == Phase::Off) return;
 if (v.envelope_wait > 0) { v.envelope_wait--; return; }
 int rate = 0;
 bool exponential = false, decrease = false;
 switch (v.phase) {
 case Phase::Attack: rate = (v.adsr1 >> 8) & 0x7f; exponential = v.adsr1 & 0x8000; break;
 case Phase::Decay: rate = ((v.adsr1 >> 4) & 0xf) << 2; exponential = true; decrease = true; break;
 case Phase::Sustain: rate = (v.adsr2 >> 6) & 0x7f; exponential = v.adsr2 & 0x8000; decrease = v.adsr2 & 0x4000; break;
 case Phase::Release: rate = (v.adsr2 & 0x1f) << 2; exponential = v.adsr2 & 0x20; decrease = true; break;
 default: break;
 }
 int32_t step, cycles;
 envelope_step(rate, exponential, decrease, v.envelope, step, cycles);
 v.envelope_wait = cycles - 1;
 v.envelope = std::clamp(v.envelope + step, 0, 0x7fff);
 switch (v.phase) {
 case Phase::Attack:
  if (v.envelope >= 0x7fff) v.phase = Phase::Decay;
  break;
 case Phase::Decay:
  if (v.envelope <= ((v.adsr1 & 0xf) + 1) * 0x800) v.phase = Phase::Sustain;
  break;
 case Phase::Release:
  if (v.envelope <= 0) v.phase = Phase::Off;
  break;
 default: break;
 }
}

void Ps2Spu2::step_noise(Core &c) {
 int clock = (c.attributes >> 8) & 0x3f;
 int shift = clock >> 2, step = 4 + (clock & 3);
 c.noise_timer -= step;
 int parity = ((c.noise_level >> 15) ^ (c.noise_level >> 12) ^ (c.noise_level >> 11) ^ (c.noise_level >> 10) ^ 1) & 1;
 if (c.noise_timer < 0) {
  c.noise_level = ((c.noise_level << 1) | parity) & 0xffff;
  c.noise_timer += 0x20000 >> shift;
  if (c.noise_timer < 0) c.noise_timer += 0x20000 >> shift;
 }
}

uint32_t Ps2Spu2::effect_index(const Core &c, uint32_t offset) const {
 uint32_t size = c.effect_end > c.effect_start ? c.effect_end - c.effect_start + 1 : 1;
 return c.effect_start + (c.effect_position + offset) % size;
}

void Ps2Spu2::reverb(Core &c, int32_t in_left, int32_t in_right) {
 const uint32_t *a = c.effect_address;
 const int16_t *k = c.effect_coefficient;
 auto get = [&](uint32_t offset) { return int32_t(int16_t(ram[effect_index(c, offset) & AddressMask])); };
 auto put = [&](uint32_t offset, int32_t value) { ram[effect_index(c, offset) & AddressMask] = uint16_t(clamp16(value)); };
 auto mul = [](int32_t x, int32_t coefficient) { return int32_t(int64_t(x) * coefficient >> 15); };
 uint32_t size = c.effect_end > c.effect_start ? c.effect_end - c.effect_start + 1 : 1;
 auto before = [&](uint32_t offset, uint32_t back) { return (offset + size - back % size) % size; };
 int32_t left = mul(in_left, k[InLeft]), right = mul(in_right, k[InRight]);
 // Same-side and cross-side reflections, through the wall and the IIR filter.
 put(a[LSame], mul(left + mul(get(a[LSameSource]), k[Wall]) - get(before(a[LSame], 1)), k[Iir]) + get(before(a[LSame], 1)));
 put(a[RSame], mul(right + mul(get(a[RSameSource]), k[Wall]) - get(before(a[RSame], 1)), k[Iir]) + get(before(a[RSame], 1)));
 put(a[LDiff], mul(left + mul(get(a[RDiffSource]), k[Wall]) - get(before(a[LDiff], 1)), k[Iir]) + get(before(a[LDiff], 1)));
 put(a[RDiff], mul(right + mul(get(a[LDiffSource]), k[Wall]) - get(before(a[RDiff], 1)), k[Iir]) + get(before(a[RDiff], 1)));
 // Early echo from the four combs, then two all-pass filters.
 int32_t out[2] = {
  mul(get(a[LComb1]), k[Comb1]) + mul(get(a[LComb2]), k[Comb2]) + mul(get(a[LComb3]), k[Comb3]) + mul(get(a[LComb4]), k[Comb4]),
  mul(get(a[RComb1]), k[Comb1]) + mul(get(a[RComb2]), k[Comb2]) + mul(get(a[RComb3]), k[Comb3]) + mul(get(a[RComb4]), k[Comb4]),
 };
 const int apf1[2] = { LApf1, RApf1 }, apf2[2] = { LApf2, RApf2 };
 for (int side = 0; side < 2; side++) {
  int32_t delayed = get(before(a[apf1[side]], a[ApfSize1]));
  out[side] -= mul(delayed, k[Apf1]);
  put(a[apf1[side]], out[side]);
  out[side] = mul(out[side], k[Apf1]) + delayed;
  delayed = get(before(a[apf2[side]], a[ApfSize2]));
  out[side] -= mul(delayed, k[Apf2]);
  put(a[apf2[side]], out[side]);
  out[side] = mul(out[side], k[Apf2]) + delayed;
  c.effect_out[side] = clamp16(out[side]);
 }
 c.effect_position = (c.effect_position + 1) % size;
}

void Ps2Spu2::render(int16_t *out, int frames) {
 for (int frame = 0; frame < frames; frame++) {
  int32_t external[2] = { 0, 0 };
  for (int ci = 0; ci < 2; ci++) {
   Core &c = core[ci];
   step_noise(c);
   int32_t sum_dry[2] = { 0, 0 }, sum_wet[2] = { 0, 0 };
   int32_t previous_output = 0;
   for (int vi = 0; vi < 24; vi++) {
    Voice &v = c.voice[vi];
    if (v.phase == Phase::Off) { v.output = 0; previous_output = 0; continue; }
    // Gaussian interpolation of the four most recent samples, indexed by bits 4-11 of the pitch counter.
    int i = (v.counter >> 4) & 0xff;
    int32_t interpolated = (Gauss[0xff - i] * v.history[0] >> 15) + (Gauss[0x1ff - i] * v.history[1] >> 15)
     + (Gauss[0x100 + i] * v.history[2] >> 15) + (Gauss[i] * v.history[3] >> 15);
    int32_t sample = (c.noise & (1u << vi)) ? int32_t(int16_t(c.noise_level)) : clamp16(interpolated);
    sample = int32_t(int64_t(sample) * v.envelope >> 15);
    uint32_t step = std::min<uint32_t>(v.pitch, 0x3fff);
    if (vi > 0 && (c.pitch_modulation & (1u << vi))) step = std::min<uint32_t>(uint32_t((int64_t(step) * (previous_output + 0x8000)) >> 15), 0x3fff);
    v.counter += step;
    while (v.counter >= 0x1000 && v.phase != Phase::Off) {
     v.counter -= 0x1000;
     int32_t next = next_sample(c, vi, v);
     v.history[0] = v.history[1];
     v.history[1] = v.history[2];
     v.history[2] = v.history[3];
     v.history[3] = int16_t(next);
    }
    step_envelope(v);
    v.output = sample;
    previous_output = sample;
    for (int side = 0; side < 2; side++) {
     int32_t panned = int32_t(int64_t(sample) * volume(v.volume[side]) >> 15);
     if (c.dry[side] & (1u << vi)) sum_dry[side] += panned;
     if (c.wet[side] & (1u << vi)) sum_wet[side] += panned;
    }
   }
   int32_t ext[2], dry[2], wet[2];
   // The effect return (EVOL), the previous core's output (AVOL) and sound data input (BVOL) volumes are plain signed
   // 16-bit values, not the sweep format of the master and voice volumes: 0x7fff is the whole of the signal.
   for (int side = 0; side < 2; side++) ext[side] = int32_t(int64_t(external[side]) * int16_t(c.external_volume[side]) >> 15);
   // MMIX: bits 11..8 voices (dry L, dry R, wet L, wet R), 7..4 sound data input, 3..0 the previous core's output.
   dry[0] = ((c.mix & 0x800) ? sum_dry[0] : 0) + ((c.mix & 0x008) ? ext[0] : 0);
   dry[1] = ((c.mix & 0x400) ? sum_dry[1] : 0) + ((c.mix & 0x004) ? ext[1] : 0);
   wet[0] = ((c.mix & 0x200) ? sum_wet[0] : 0) + ((c.mix & 0x002) ? ext[0] : 0);
   wet[1] = ((c.mix & 0x100) ? sum_wet[1] : 0) + ((c.mix & 0x001) ? ext[1] : 0);
   // Reverb runs at half the output rate.
   if ((c.attributes & 0x80) && !odd_sample) reverb(c, clamp16(wet[0]), clamp16(wet[1]));
   for (int side = 0; side < 2; side++) {
    int32_t mixed = dry[side];
    if (c.attributes & 0x80) mixed += int32_t(int64_t(c.effect_out[side]) * int16_t(c.effect_volume[side]) >> 15);
    external[side] = clamp16(int32_t(int64_t(clamp16(mixed)) * volume(c.master[side]) >> 15));
   }
  }
  out[frame * 2] = int16_t(external[0]);
  out[frame * 2 + 1] = int16_t(external[1]);
  odd_sample = !odd_sample;
 }
}
