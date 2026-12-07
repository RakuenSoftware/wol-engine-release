#include "ps1_audio_sandbox.hpp"
#include "ps1_spu/spu.h"
#include <godot_cpp/core/class_db.hpp>
#include <algorithm>
#include <cstring>

namespace {
constexpr uint32_t RamSize = 0x200000;
constexpr uint32_t ReturnSentinel = 0x801ff800;
constexpr uint32_t StackTop = 0x801ff000;
constexpr uint32_t SpuBase = 0x1f801c00, SpuEnd = 0x1f801e00;
/// DMA channel 4 (SPU): MADR, BCR and CHCR follow at 4-byte steps; DICR holds the DMA interrupt enables and flags.
constexpr uint32_t SpuDmaBase = 0x1f8010c0, DmaInterrupt = 0x1f8010f4;
constexpr uint32_t DmaStart = 1u << 24, DmaTrigger = 1u << 28, DmaFromRam = 1u, DmaBackward = 2u;
constexpr uint32_t SpuDmaEnable = 1u << 20, SpuDmaFlag = 1u << 28;
constexpr uint32_t SpuDataPort = 0x1a8 / 2, SpuRamSize = 0x80000;
machine_config spu_config;
/// The DSP's output queue holds 2048 frames; a longer generate would drop its head, so renders go in smaller steps.
constexpr int64_t RenderStep = 1024;
}

void NativePs1AudioSandbox::_bind_methods() {
 ClassDB::bind_method(D_METHOD("load_executable", "executable"), &NativePs1AudioSandbox::load_executable);
 ClassDB::bind_method(D_METHOD("write_memory", "address", "data"), &NativePs1AudioSandbox::write_memory);
 ClassDB::bind_method(D_METHOD("read_memory", "address", "size"), &NativePs1AudioSandbox::read_memory);
 ClassDB::bind_method(D_METHOD("read_word", "address"), &NativePs1AudioSandbox::read_word);
 ClassDB::bind_method(D_METHOD("add_return", "address", "result"), &NativePs1AudioSandbox::add_return);
 ClassDB::bind_method(D_METHOD("add_failure", "address"), &NativePs1AudioSandbox::add_failure);
 ClassDB::bind_method(D_METHOD("add_spu_transfer", "set_address_routine", "write_routine", "resume_address"), &NativePs1AudioSandbox::add_spu_transfer);
 ClassDB::bind_method(D_METHOD("call", "address", "arguments", "budget"), &NativePs1AudioSandbox::call);
 ClassDB::bind_method(D_METHOD("get_last_error"), &NativePs1AudioSandbox::get_last_error);
 ClassDB::bind_method(D_METHOD("spu_write", "index", "value"), &NativePs1AudioSandbox::spu_write);
 ClassDB::bind_method(D_METHOD("render", "frames"), &NativePs1AudioSandbox::render);
}

NativePs1AudioSandbox::NativePs1AudioSandbox() : ram(RamSize, 0) {
 spu = std::make_unique<spu_device>(spu_config, "sandbox", nullptr, 33868800);
 spu->device_start();
 spu->device_reset();
}

NativePs1AudioSandbox::~NativePs1AudioSandbox() {
 if (spu) spu->device_stop();
}

void NativePs1AudioSandbox::fail(const String &message) {
 if (!failed) last_error = message;
 failed = true;
}

String NativePs1AudioSandbox::get_last_error() const { return last_error; }

uint8_t *NativePs1AudioSandbox::pointer(uint32_t address, int size) {
 uint32_t physical = address & 0x1fffffff;
 if (physical < 0x800000) return &ram[physical & (RamSize - 1)];
 if (physical >= 0x1f800000 && physical + size <= 0x1f800400) return &scratch[physical - 0x1f800000];
 return nullptr;
}

uint32_t *NativePs1AudioSandbox::dma_register(uint32_t physical) {
 if (physical >= SpuDmaBase && physical < SpuDmaBase + 12) return &spu_dma[(physical - SpuDmaBase) / 4];
 if (physical == DmaInterrupt) return &dma_interrupt;
 return nullptr;
}

/// Stores into a DMA register as hardware does: DICR flags are cleared by writing 1 and its master flag is read-only;
/// setting CHCR's start bit runs the channel.
void NativePs1AudioSandbox::store_dma(uint32_t physical, uint32_t value, int size) {
 uint32_t *target = dma_register(physical & ~3u);
 int shift = int(physical & 3) * 8;
 uint32_t mask = (size == 4 ? 0xffffffffu : (1u << (size * 8)) - 1) << shift;
 value <<= shift;
 if (target == &dma_interrupt) {
  constexpr uint32_t Writable = 0x00ff803f, Flags = 0x7f000000;
  dma_interrupt = (dma_interrupt & ~(mask & Writable)) | (value & mask & Writable);
  dma_interrupt &= ~(value & mask & Flags);
 } else {
  constexpr uint32_t Writable[3] = { 0x00ffffff, 0xffffffff, 0x71770703 };
  uint32_t writable = Writable[target - spu_dma] & mask;
  *target = (*target & ~writable) | (value & writable);
  if (target == &spu_dma[2]) run_spu_dma();
 }
 bool raised = (dma_interrupt & 0x8000) || ((dma_interrupt & 0x800000) && ((dma_interrupt >> 24) & (dma_interrupt >> 16) & 0x7f));
 dma_interrupt = (dma_interrupt & 0x7fffffff) | (raised ? 0x80000000u : 0);
}

/// Runs a started DMA channel 4 transfer at once: RAM words go through the SPU data port from its current transfer
/// address, which they advance. Then the channel reports completion in CHCR, MADR, BCR and DICR.
void NativePs1AudioSandbox::run_spu_dma() {
 uint32_t control = spu_dma[2], sync = (control >> 9) & 3;
 if (!(control & DmaStart) || (sync == 0 && !(control & DmaTrigger))) return;
 if (sync == 2 || !(control & DmaFromRam)) { fail("The sound driver started an SPU DMA transfer the sandbox does not model (only RAM to SPU, without linked lists)."); return; }
 uint32_t block = spu_dma[1] & 0xffff, count = spu_dma[1] >> 16;
 uint64_t words = uint64_t(block ? block : 0x10000) * (sync == 0 ? 1 : (count ? count : 0x10000));
 if (spu->transfer_address() + words * 4 > SpuRamSize) { fail("The sound driver requested an invalid SPU transfer."); return; }
 uint32_t address = spu_dma[0] & ~3u;
 for (uint64_t index = 0; index < words; index++) {
  uint32_t word;
  std::memcpy(&word, &ram[address & (RamSize - 1)], 4);
  spu->write(SpuDataPort, uint16_t(word));
  spu->write(SpuDataPort, uint16_t(word >> 16));
  address = (control & DmaBackward ? address - 4 : address + 4) & 0x00ffffff;
 }
 if (sync == 1) {
  spu_dma[0] = address;
  spu_dma[1] &= 0xffff;
 }
 spu_dma[2] &= ~(DmaStart | DmaTrigger);
 if (dma_interrupt & SpuDmaEnable) dma_interrupt |= SpuDmaFlag;
}

uint32_t NativePs1AudioSandbox::load(uint32_t address, int size) {
 uint32_t physical = address & 0x1fffffff;
 if (uint32_t *at = dma_register(physical & ~3u)) {
  uint32_t value = *at >> ((physical & 3) * 8);
  return size == 4 ? value : value & ((1u << (size * 8)) - 1);
 }
 if (physical >= SpuBase && physical < SpuEnd) {
  uint32_t value = 0;
  for (int offset = 0; offset < size; offset += 2) value |= uint32_t(spu->read((physical - SpuBase + offset) / 2) & 0xffff) << (offset * 8);
  return size == 1 ? value & 0xff : value;
 }
 if (uint8_t *at = pointer(address, size)) {
  uint32_t value = 0;
  std::memcpy(&value, at, size);
  return value;
 }
 return 0;  // Other hardware reads as idle: no interrupts or timers are pending.
}

void NativePs1AudioSandbox::store(uint32_t address, uint32_t value, int size) {
 uint32_t physical = address & 0x1fffffff;
 if (physical >= SpuBase && physical < SpuEnd) {
  for (int offset = 0; offset < size; offset += 2) spu->write((physical - SpuBase + offset) / 2, (value >> (offset * 8)) & 0xffff);
  return;
 }
 if (dma_register(physical & ~3u)) { store_dma(physical, value, size); return; }
 if (uint8_t *at = pointer(address, size)) std::memcpy(at, &value, size);
}

bool NativePs1AudioSandbox::load_executable(const PackedByteArray &executable) {
 if (executable.size() < 2048 || std::memcmp(executable.ptr(), "PS-X EXE", 8) != 0) return false;
 uint32_t address, size;
 std::memcpy(&address, executable.ptr() + 24, 4);
 std::memcpy(&size, executable.ptr() + 28, 4);
 if (2048 + int64_t(size) > executable.size() || (address & 0x1fffffff) + size > RamSize) return false;
 std::memcpy(&ram[address & 0x1fffffff], executable.ptr() + 2048, size);
 return true;
}

void NativePs1AudioSandbox::write_memory(int64_t address, const PackedByteArray &data) {
 for (int64_t i = 0; i < data.size(); i++) store(uint32_t(address + i), data[i], 1);
}

PackedByteArray NativePs1AudioSandbox::read_memory(int64_t address, int64_t size) {
 PackedByteArray data;
 data.resize(size);
 for (int64_t i = 0; i < size; i++) data[i] = load(uint32_t(address + i), 1);
 return data;
}

int64_t NativePs1AudioSandbox::read_word(int64_t address) { return load(uint32_t(address), 4); }

void NativePs1AudioSandbox::add_return(int64_t address, int64_t result) { hooks[uint32_t(address)] = { Hook::Return, uint32_t(result) }; }
void NativePs1AudioSandbox::add_failure(int64_t address) { hooks[uint32_t(address)] = { Hook::Failure, 0 }; }

void NativePs1AudioSandbox::add_spu_transfer(int64_t set_address_routine, int64_t write_routine, int64_t resume_address) {
 hooks[uint32_t(set_address_routine)] = { Hook::TransferAddress, 0 };
 hooks[uint32_t(write_routine)] = { Hook::TransferWrite, 0 };
 transfer_resume = uint32_t(resume_address);
}

void NativePs1AudioSandbox::spu_write(int64_t index, int64_t value) { spu->write(uint32_t(index), uint16_t(value)); }

PackedByteArray NativePs1AudioSandbox::render(int64_t frames) {
 PackedByteArray data;
 data.resize(frames * 4);
 uint8_t *sound = data.ptrw();
 int64_t done = 0;
 do {
  int64_t step = std::min(frames - done, RenderStep);
  spu->generate(sound + done * 4, int(step * 4));
  done += step;
 } while (done < frames);
 return data;
}

/// Applies a declared hook at the address. Returns true when it replaced the instruction there.
bool NativePs1AudioSandbox::hook(uint32_t address) {
 // BIOS function tables: the offline driver needs none of their effects (events, interrupts, critical sections).
 if (address == 0xa0 || address == 0xb0 || address == 0xc0) {
  cpu.r[2] = 1;
  cpu.return_to_caller();
  return true;
 }
 auto found = hooks.find(address);
 if (found == hooks.end()) return false;
 switch (found->second.kind) {
 case Hook::Return:
  cpu.r[2] = found->second.value;
  break;
 case Hook::Failure:
  fail(String("The sound driver rejected the conversion (") + String::num_int64(cpu.r[4], 16) + ").");
  return true;
 case Hook::TransferAddress:
  transfer_address = cpu.r[4];
  cpu.r[2] = cpu.r[4];
  break;
 case Hook::TransferWrite: {
  uint32_t source = cpu.r[4], length = cpu.r[5];
  if (length > 0x80000 || transfer_address > 0x80000 - length || !pointer(source, int(length))) { fail("The sound driver requested an invalid SPU transfer."); return true; }
  spu->write(0x1a6 / 2, transfer_address / 8);
  std::vector<uint32_t> words((length + 3) / 4);
  std::memcpy(words.data(), pointer(source, int(length)), length);
  spu->dma_write(words.data(), 0, int(words.size()));
  cpu.r[2] = length;
  if (transfer_resume != 0) { cpu.jump(transfer_resume); return true; }
  break;
 }
 }
 cpu.return_to_caller();
 return true;
}

int64_t NativePs1AudioSandbox::call(int64_t address, const PackedInt32Array &arguments, int64_t budget) {
 failed = false;
 last_error = "";
 for (int i = 0; i < 4; i++) cpu.r[4 + i] = i < arguments.size() ? uint32_t(arguments[i]) : 0;
 cpu.r[29] = StackTop;
 cpu.r[31] = ReturnSentinel;
 cpu.jump(uint32_t(address));
 for (int64_t executed = 0; executed < budget; executed++) {
  if (cpu.pc == ReturnSentinel) return int32_t(cpu.r[2]);
  if (!step() || failed) return 0;
 }
 fail("The sound driver did not return within its instruction budget.");
 return 0;
}

bool NativePs1AudioSandbox::step() {
 if (hook(cpu.pc)) return !failed;
 return cpu.step(*this);
}
