#pragma once
#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/variant/packed_byte_array.hpp>
#include <godot_cpp/variant/packed_int32_array.hpp>
#include <godot_cpp/variant/string.hpp>
#include "r3000a.hpp"
#include <cstdint>
#include <memory>
#include <unordered_map>
#include <vector>
using namespace godot;

class spu_device;

/// Offline PlayStation audio sandbox for install-time conversion. It runs a game's own sound driver, taken from the
/// player's disc, on a small R3000A integer interpreter, with the SPU registers mapped to a sound DSP. Consumers
/// declare the driver's entry points and the host routines to replace; the sandbox renders the resulting audio.
/// DMA channel 4 moves RAM to SPU RAM as hardware does, completing within the write that starts it.
/// No game code, data or addresses are part of the engine.
class NativePs1AudioSandbox : public RefCounted {
 GDCLASS(NativePs1AudioSandbox, RefCounted)
protected:
 static void _bind_methods();
public:
 NativePs1AudioSandbox();
 ~NativePs1AudioSandbox();
 /// Loads a PS-X EXE into RAM. Returns false when the header is not an executable.
 bool load_executable(const PackedByteArray &executable);
 void write_memory(int64_t address, const PackedByteArray &data);
 PackedByteArray read_memory(int64_t address, int64_t size);
 int64_t read_word(int64_t address);
 /// When execution reaches the address, the routine returns at once with the given result.
 void add_return(int64_t address, int64_t result);
 /// When execution reaches the address, the call fails with the routine's first argument in the error.
 void add_failure(int64_t address);
 /// Replaces the driver's SPU transfer: the first routine sets the SPU address (its first argument), the second
 /// writes (pointer, byte length) there. Execution then continues at resume_address, or returns when it is 0.
 void add_spu_transfer(int64_t set_address_routine, int64_t write_routine, int64_t resume_address);
 /// Calls a routine with up to four arguments and returns its v0. Fails when the instruction budget runs out.
 int64_t call(int64_t address, const PackedInt32Array &arguments, int64_t budget);
 String get_last_error() const;
 void spu_write(int64_t index, int64_t value);
 /// Renders the next frames of 44.1 kHz stereo as little-endian int16 pairs, in steps within the DSP's output queue.
 PackedByteArray render(int64_t frames);
private:
 enum class Hook { Return, Failure, TransferAddress, TransferWrite };
 struct HookEntry { Hook kind; uint32_t value; };
 std::vector<uint8_t> ram;
 uint8_t scratch[0x400] = {};
 R3000A cpu;
 uint32_t transfer_address = 0, transfer_resume = 0;
 /// DMA channel 4 (SPU) MADR, BCR and CHCR, and the DMA interrupt register (DICR).
 uint32_t spu_dma[3] = {}, dma_interrupt = 0;
 std::unordered_map<uint32_t, HookEntry> hooks;
 std::unique_ptr<spu_device> spu;
 String last_error;
 bool failed = false;
 uint32_t load(uint32_t address, int size);
 void store(uint32_t address, uint32_t value, int size);
 uint8_t *pointer(uint32_t address, int size);
 uint32_t *dma_register(uint32_t physical);
 void store_dma(uint32_t physical, uint32_t value, int size);
 void run_spu_dma();
 bool step();
 bool hook(uint32_t address);
 void fail(const String &message);
 friend class R3000A;
};
