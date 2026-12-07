#pragma once
#include "ps2_spu2.hpp"
#include "r3000a.hpp"
#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/variant/packed_byte_array.hpp>
#include <godot_cpp/variant/packed_int32_array.hpp>
#include <godot_cpp/variant/packed_string_array.hpp>
#include <godot_cpp/variant/string.hpp>
#include <cstdint>
#include <map>
#include <string>
#include <unordered_map>
#include <vector>

using namespace godot;

/// Offline PlayStation 2 audio sandbox for install-time conversion. It runs a game's own I/O-processor sound modules,
/// taken from the player's disc (IRX files: the sound library and the game's driver above it), on an R3000A
/// interpreter with the SPU2 and the IOP's SPU DMA channels mapped to a sound DSP, and renders what they play.
/// <para>
/// The sandbox is the IOP's hardware and kernel, not its software: it loads and relocates modules, links their imports
/// to the libraries earlier modules registered, and provides the kernel services sound modules use (memory, interrupt
/// handlers and masking, event flags, hard timers, cache and library registration, console output). Hard timers run
/// in rendered time, so a driver's tick comes from its own timer settings. No game code, data or addresses are part of
/// the engine.
/// </para>
class NativePs2IopAudioSandbox : public RefCounted {
 GDCLASS(NativePs2IopAudioSandbox, RefCounted)
protected:
 static void _bind_methods();

public:
 NativePs2IopAudioSandbox();
 /// Loads an IRX, links its imports and runs its entry with the arguments (argv[0] is the module's name). Returns the
 /// entry's result (0 or 2 when the module stays resident, 1 when it does not), or -1 when it cannot load or run.
 int64_t load_module(const PackedByteArray &module, const PackedStringArray &arguments);
 /// The address of a function a module registered: library name and export number. 0 when there is none.
 int64_t export_address(const String &library, int64_t index) const;
 /// Calls a routine with up to eight arguments and returns its v0. Fails when the instruction budget runs out.
 int64_t call(int64_t address, const PackedInt32Array &arguments, int64_t budget);
 /// Reserves IOP memory as the kernel's allocator would, for data the host places for the modules.
 int64_t allocate(int64_t size);
 void write_memory(int64_t address, const PackedByteArray &data);
 PackedByteArray read_memory(int64_t address, int64_t size);
 int64_t read_word(int64_t address);
 /// Renders the next frames of 48 kHz stereo as little-endian int16 pairs, running hard-timer handlers as they fall due.
 PackedByteArray render(int64_t frames);
 String get_last_error() const;
 /// What the modules printed, and with tracing on, every kernel service they called.
 String get_log() const;
 void set_trace(bool enabled);

private:
 friend class R3000A;
 enum class Library { Sysmem, Intrman, Loadcore, Stdio, Sysclib, Thbase, Thevent, Timrman, Sifman };
 struct Kernel { Library library; int number; };
 struct Module { std::string name; uint32_t base, size, gp; };
 struct Interrupt { uint32_t handler = 0, argument = 0; bool enabled = false, pending = false; };
 struct Timer { bool allocated = false, running = false; uint32_t source = 0, prescale = 1, compare = 0, handler = 0, argument = 0; double counter = 0; };

 std::vector<uint8_t> ram;
 uint8_t scratch[0x400] = {};
 uint8_t io[0x1000] = {};
 Ps2Spu2 spu;
 R3000A cpu;
 std::vector<Module> modules;
 std::map<std::string, uint32_t> libraries;          // name -> export table
 std::unordered_map<uint32_t, Kernel> kernel;          // import stub -> kernel service
 std::unordered_map<uint32_t, std::string> unresolved; // import stub -> what it wanted
 std::map<int, Interrupt> interrupts;
 std::map<int, uint32_t> event_flags;
 std::vector<Timer> timers;
 uint32_t heap_low, heap_high;
 bool suspended = false, in_interrupt = false;
 int depth = 0;
 int64_t budget_left = 0;
 String last_error, log;
 bool failed = false, trace = false;

 uint8_t *pointer(uint32_t address, uint32_t size);
 uint32_t load(uint32_t address, int size);
 void store(uint32_t address, uint32_t value, int size);
 void fail(const String &message);
 bool link(uint32_t base, uint32_t size);
 uint32_t invoke(uint32_t address, const std::vector<uint32_t> &arguments);
 bool service(uint32_t address);
 void run_kernel(const Kernel &call);
 void deliver_interrupts();
 void dma(int channel);
 std::string format(uint32_t format_address, int first_argument);
 uint32_t argument(int index);
 std::string string_at(uint32_t address);
 uint32_t gp_for(uint32_t address) const;
};
