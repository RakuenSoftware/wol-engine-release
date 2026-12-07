#pragma once
#include <cstdint>
#include <vector>

/// The PlayStation 2's sound processor (SPU2) at register level, for offline rendering: two cores of 24 voices over
/// 2 MiB of sound memory, 48 kHz stereo out. A voice plays 4-bit ADPCM blocks with an ADSR envelope, pitch (and pitch
/// modulation by the voice before it), noise and per-voice dry and effect sends; each core mixes its voices, its
/// external input (core 0's output, for core 1) and its reverb, and core 1's output is the console's.
/// <para>
/// Registers are addressed as on the IOP bus from 0x1f900000 (offsets below 0x800, 16 bits wide). Sound memory
/// addresses are in 16-bit words. Transfers arrive through each core's data port or by DMA at its transfer address
/// (TSA). The status register reports every transfer complete: transfers complete at once.
/// </para>
class Ps2Spu2 {
public:
 static constexpr int SampleRate = 48000;
 static constexpr uint32_t MemoryWords = 0x100000;

 Ps2Spu2();
 uint16_t read(uint32_t offset);
 void write(uint32_t offset, uint16_t value);
 /// A DMA transfer into a core's sound memory at its transfer address, which advances past it.
 void dma_write(int core, const uint16_t *data, uint32_t words);
 /// Renders stereo 16-bit frames.
 void render(int16_t *out, int frames);
 const std::vector<uint16_t> &memory() const { return ram; }

private:
 enum class Phase { Off, Attack, Decay, Sustain, Release };
 struct Voice {
  uint16_t volume[2] = {}, pitch = 0, adsr1 = 0, adsr2 = 0;
  uint32_t start = 0, loop = 0, next = 0;
  bool custom_loop = false;
  Phase phase = Phase::Off;
  int32_t envelope = 0, envelope_wait = 0;
  uint32_t counter = 0;
  int16_t decoded[28] = {};
  int position = 28;           // the next decoded sample; 28 means a block must be decoded
  int16_t history[4] = {};     // the last four samples, newest last, for interpolation
  int32_t previous[2] = {};    // ADPCM filter state
  int32_t output = 0;          // the last output, for the next voice's pitch modulation
 };
 struct Core {
  Voice voice[24];
  uint32_t pitch_modulation = 0, noise = 0, dry[2] = {}, wet[2] = {};
  uint32_t end_flags = 0;
  uint16_t mix = 0, attributes = 0;
  uint16_t master[2] = {}, effect_volume[2] = {}, external_volume[2] = {}, input_volume[2] = {};
  uint32_t transfer = 0, irq = 0;
  // Reverb: work area, the 22 address registers (relative to the area) and 10 coefficients.
  uint32_t effect_start = 0, effect_end = 0, effect_position = 0;
  uint32_t effect_address[22] = {};
  int16_t effect_coefficient[10] = {};
  int32_t effect_out[2] = {};
  int32_t noise_level = 1, noise_timer = 0;
 };

 std::vector<uint16_t> ram;
 Core core[2];
 bool odd_sample = false;

 void key_on(Core &c, int v);
 void key_off(Core &c, int v);
 void decode_block(Core &c, int index, Voice &v);
 int32_t next_sample(Core &c, int index, Voice &v);
 void step_envelope(Voice &v);
 void step_noise(Core &c);
 void reverb(Core &c, int32_t in_left, int32_t in_right);
 uint32_t effect_index(const Core &c, uint32_t offset) const;
 static int32_t volume(uint16_t value);
};
