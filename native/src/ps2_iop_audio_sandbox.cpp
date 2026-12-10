#include "ps2_iop_audio_sandbox.hpp"
#include <godot_cpp/core/class_db.hpp>
#include <algorithm>
#include <cstring>

namespace {
constexpr uint32_t RamSize = 0x200000;
constexpr uint32_t HeapStart = 0x20000, StackTop = 0x1fe000, ReturnSentinel = 0x1ffff0;
constexpr uint32_t ExportMagic = 0x41c00000, ImportMagic = 0x41e00000, JrRa = 0x03e00008;
constexpr uint32_t SpuBase = 0x1f900000, SpuEnd = 0x1f900800, IoBase = 0x1f801000, IoEnd = 0x1f802000;
// SPU DMA: channel 4 (core 0) at 0x1f8010c0 and channel 7 (core 1) at 0x1f801500, each MADR, BCR, CHCR; their
// completion interrupts are 36 and 40.
constexpr uint32_t Dma4 = 0x1f8010c0, Dma7 = 0x1f801500;
constexpr int Dma4Interrupt = 36, Dma7Interrupt = 40;
constexpr double SystemClock = 36864000.0;
constexpr int64_t CallBudget = 20000000, HandlerBudget = 2000000;

uint32_t read32(const uint8_t *data) { uint32_t value; std::memcpy(&value, data, 4); return value; }
uint16_t read16(const uint8_t *data) { uint16_t value; std::memcpy(&value, data, 2); return value; }
}

void NativePs2IopAudioSandbox::_bind_methods() {
 ClassDB::bind_method(D_METHOD("load_module", "module", "arguments"), &NativePs2IopAudioSandbox::load_module);
 ClassDB::bind_method(D_METHOD("export_address", "library", "index"), &NativePs2IopAudioSandbox::export_address);
 ClassDB::bind_method(D_METHOD("call", "address", "arguments", "budget"), &NativePs2IopAudioSandbox::call);
 ClassDB::bind_method(D_METHOD("allocate", "size"), &NativePs2IopAudioSandbox::allocate);
 ClassDB::bind_method(D_METHOD("write_memory", "address", "data"), &NativePs2IopAudioSandbox::write_memory);
 ClassDB::bind_method(D_METHOD("read_memory", "address", "size"), &NativePs2IopAudioSandbox::read_memory);
 ClassDB::bind_method(D_METHOD("read_word", "address"), &NativePs2IopAudioSandbox::read_word);
 ClassDB::bind_method(D_METHOD("render", "frames"), &NativePs2IopAudioSandbox::render);
 ClassDB::bind_method(D_METHOD("get_last_error"), &NativePs2IopAudioSandbox::get_last_error);
 ClassDB::bind_method(D_METHOD("get_log"), &NativePs2IopAudioSandbox::get_log);
 ClassDB::bind_method(D_METHOD("set_trace", "enabled"), &NativePs2IopAudioSandbox::set_trace);
}

NativePs2IopAudioSandbox::NativePs2IopAudioSandbox() : ram(RamSize, 0), heap_low(HeapStart), heap_high(StackTop - 0x10000) {}

void NativePs2IopAudioSandbox::fail(const String &message) {
 if (!failed) last_error = message;
 failed = true;
}

String NativePs2IopAudioSandbox::get_last_error() const { return last_error; }
String NativePs2IopAudioSandbox::get_log() const { return log; }
void NativePs2IopAudioSandbox::set_trace(bool enabled) { trace = enabled; }

uint8_t *NativePs2IopAudioSandbox::pointer(uint32_t address, uint32_t size) {
 uint32_t physical = address & 0x1fffffff;
 if (physical + size <= RamSize) return &ram[physical];
 if (physical >= 0x1f800000 && physical + size <= 0x1f800400) return &scratch[physical - 0x1f800000];
 return nullptr;
}

uint32_t NativePs2IopAudioSandbox::load(uint32_t address, int size) {
 uint32_t physical = address & 0x1fffffff;
 if (physical >= SpuBase && physical < SpuEnd) {
  uint32_t value = 0;
  for (int offset = 0; offset < size; offset += 2) value |= uint32_t(spu.read(physical - SpuBase + offset)) << (offset * 8);
  return size == 1 ? value & 0xff : value;
 }
 if (physical >= IoBase && physical + size <= IoEnd) {
  uint32_t value = 0;
  std::memcpy(&value, &io[physical - IoBase], size);
  return value;
 }
 if (uint8_t *at = pointer(address, size)) {
  uint32_t value = 0;
  std::memcpy(&value, at, size);
  return value;
 }
 return 0;
}

void NativePs2IopAudioSandbox::store(uint32_t address, uint32_t value, int size) {
 uint32_t physical = address & 0x1fffffff;
 if (physical >= SpuBase && physical < SpuEnd) {
  for (int offset = 0; offset < size; offset += 2) spu.write(physical - SpuBase + offset, uint16_t(value >> (offset * 8)));
  return;
 }
 if (physical >= IoBase && physical + size <= IoEnd) {
  std::memcpy(&io[physical - IoBase], &value, size);
  if (physical == Dma4 + 8 && (value & 0x01000000)) dma(4);
  if (physical == Dma7 + 8 && (value & 0x01000000)) dma(7);
  return;
 }
 if (uint8_t *at = pointer(address, size)) std::memcpy(at, &value, size);
}

/// A started SPU DMA transfer completes at once: the block count times the block size in 32-bit words, between IOP
/// memory at MADR and the core's sound memory at its transfer address. Its completion interrupt is then pending.
void NativePs2IopAudioSandbox::dma(int channel) {
 uint32_t base = channel == 4 ? Dma4 : Dma7;
 uint32_t madr = read32(&io[base - IoBase]) & 0xffffff, bcr = read32(&io[base + 4 - IoBase]), chcr = read32(&io[base + 8 - IoBase]);
 uint32_t block = bcr & 0xffff, count = bcr >> 16;
 uint32_t words = block * (count ? count : 1);
 if (!(chcr & 1)) { fail("A sound module requested an SPU-to-memory DMA transfer, which the sandbox does not provide."); return; }
 uint8_t *source = pointer(madr, words * 4);
 if (!source) { fail("A sound module started an SPU DMA transfer outside IOP memory."); return; }
 std::vector<uint16_t> data(words * 2);
 std::memcpy(data.data(), source, words * 4);
 spu.dma_write(channel == 4 ? 0 : 1, data.data(), words * 2);
 uint32_t finished = chcr & ~0x01000000u;
 std::memcpy(&io[base + 8 - IoBase], &finished, 4);
 interrupts[channel == 4 ? Dma4Interrupt : Dma7Interrupt].pending = true;
}

std::string NativePs2IopAudioSandbox::string_at(uint32_t address) {
 std::string text;
 for (uint32_t i = 0; i < 4096; i++) {
  char c = char(load(address + i, 1));
  if (!c) break;
  text += c;
 }
 return text;
}

/// The routine's arguments: a0..a3, then the caller's stack from sp + 16.
uint32_t NativePs2IopAudioSandbox::argument(int index) {
 return index < 4 ? cpu.r[4 + index] : load(cpu.r[29] + 16 + 4 * (index - 4), 4);
}

/// printf-style formatting of the routine's arguments from the given one: %d %i %u %x %X %c %s %p and %%, with flags,
/// width and precision.
std::string NativePs2IopAudioSandbox::format(uint32_t format_address, int first_argument) {
 std::string pattern = string_at(format_address), text;
 int next = first_argument;
 for (size_t i = 0; i < pattern.size(); i++) {
  if (pattern[i] != '%') { text += pattern[i]; continue; }
  size_t start = i++;
  while (i < pattern.size() && std::strchr("-+ #0123456789.lh", pattern[i])) i++;
  if (i >= pattern.size()) break;
  std::string spec = pattern.substr(start, i - start);
  spec.erase(std::remove(spec.begin(), spec.end(), 'l'), spec.end());
  spec.erase(std::remove(spec.begin(), spec.end(), 'h'), spec.end());
  char conversion = pattern[i], buffer[512];
  switch (conversion) {
  case '%': text += '%'; continue;
  case 's': std::snprintf(buffer, sizeof buffer, (spec + "s").c_str(), string_at(argument(next++)).c_str()); break;
  case 'c': std::snprintf(buffer, sizeof buffer, (spec + "c").c_str(), int(argument(next++) & 0xff)); break;
  case 'd': case 'i': std::snprintf(buffer, sizeof buffer, (spec + "d").c_str(), int32_t(argument(next++))); break;
  case 'u': case 'x': case 'X': std::snprintf(buffer, sizeof buffer, (spec + conversion).c_str(), argument(next++)); break;
  case 'p': std::snprintf(buffer, sizeof buffer, "%08x", argument(next++)); break;
  default: buffer[0] = 0; break;
  }
  text += buffer;
 }
 return text;
}

uint32_t NativePs2IopAudioSandbox::gp_for(uint32_t address) const {
 for (const Module &module : modules)
  if (address >= module.base && address < module.base + module.size) return module.gp;
 return 0;
}

/// Runs a routine to its return, with the CPU state around it preserved, so the kernel can call handlers from within a
/// running module (an interrupt or a timer) as the hardware would.
uint32_t NativePs2IopAudioSandbox::invoke(uint32_t address, const std::vector<uint32_t> &arguments) {
 R3000A saved = cpu;
 uint32_t stack = depth == 0 ? StackTop : ((cpu.r[29] - 0x200) & ~7u);
 depth++;
 for (size_t i = 0; i < arguments.size() && i < 4; i++) cpu.r[4 + i] = arguments[i];
 cpu.r[29] = stack - 0x40;
 for (size_t i = 4; i < arguments.size(); i++) store(cpu.r[29] + 16 + 4 * uint32_t(i - 4), arguments[i], 4);
 cpu.r[28] = gp_for(address);
 cpu.r[31] = ReturnSentinel;
 cpu.jump(address);
 uint32_t result = 0;
 while (!failed) {
  if (cpu.pc == ReturnSentinel) { result = cpu.r[2]; break; }
  if (budget_left-- <= 0) { fail(String("A sound module did not return within its instruction budget (at ") + String::num_int64(cpu.pc, 16) + ")."); break; }
  if (!in_interrupt && !suspended) deliver_interrupts();
  if (failed) break;
  if (service(cpu.pc)) continue;
  if (!cpu.step(*this)) break;
 }
 depth--;
 cpu = saved;
 return result;
}

void NativePs2IopAudioSandbox::deliver_interrupts() {
 for (auto &[line, interrupt] : interrupts) {
  if (!interrupt.pending || !interrupt.enabled || !interrupt.handler) continue;
  interrupt.pending = false;
  in_interrupt = true;
  invoke(interrupt.handler, { interrupt.argument });
  in_interrupt = false;
  if (failed) return;
 }
}

/// Executes a kernel service or reports a call to something no module provides. Returns true when the address was one.
bool NativePs2IopAudioSandbox::service(uint32_t address) {
 auto found = kernel.find(address);
 if (found != kernel.end()) {
  cpu.r[2] = 0;
  run_kernel(found->second);
  if (!failed) cpu.return_to_caller();
  return true;
 }
 auto missing = unresolved.find(address);
 if (missing != unresolved.end()) {
  fail(String("A sound module called ") + String(missing->second.c_str()) + ", which nothing provides.");
  return true;
 }
 return false;
}

void NativePs2IopAudioSandbox::run_kernel(const Kernel &call) {
 uint32_t a0 = argument(0), a1 = argument(1), a2 = argument(2), a3 = argument(3);
 uint32_t &v0 = cpu.r[2];
 static const char *names[] = { "sysmem", "intrman", "loadcore", "stdio", "sysclib", "thbase", "thevent", "timrman", "sifman" };
 if (trace)
  log += String(names[int(call.library)]) + " #" + String::num_int64(call.number) + " (" + String::num_int64(a0, 16) + ", " + String::num_int64(a1, 16) + ", "
   + String::num_int64(a2, 16) + ", " + String::num_int64(a3, 16) + ") from " + String::num_int64(cpu.r[31], 16) + "\n";
 auto unknown = [&](const char *library) {
  fail(String("A sound module called ") + library + " #" + String::num_int64(call.number) + ", which the sandbox does not provide.");
 };
 switch (call.library) {
 case Library::Sysmem:
  switch (call.number) {
  case 4: {  // AllocSysMemory(mode, size, address)
   uint32_t size = (a1 + 0xff) & ~0xffu;
   if (heap_high - heap_low < size) { v0 = 0; break; }
   if (a0 == 1) { heap_high -= size; v0 = heap_high; } else { v0 = heap_low; heap_low += size; }
   break;
  }
  case 5: v0 = 0; break;                       // FreeSysMemory: offline modules never need the memory back
  case 7: v0 = heap_high - heap_low; break;    // QueryMaxFreeMemSize
  case 14: log += String(format(a0, 1).c_str()); break;  // Kprintf
  default: unknown("sysmem");
  }
  break;
 case Library::Intrman:
  switch (call.number) {
  case 4: interrupts[int(a0)].handler = a2; interrupts[int(a0)].argument = a3; break;  // RegisterIntrHandler(line, mode, handler, argument)
  case 5: interrupts[int(a0)].handler = 0; break;   // ReleaseIntrHandler
  case 6: interrupts[int(a0)].enabled = true; break; // EnableIntr
  case 7:                                            // DisableIntr(line, *previous)
   if (a1) store(a1, interrupts[int(a0)].enabled ? a0 : 0, 4);
   interrupts[int(a0)].enabled = false;
   break;
  case 8: suspended = true; break;                   // CpuDisableIntr
  case 9: suspended = false; break;                  // CpuEnableIntr
  case 17:                                           // CpuSuspendIntr(*state)
   if (a0) store(a0, suspended ? 1 : 0, 4);
   v0 = suspended ? uint32_t(-102) : 0;
   suspended = true;
   break;
  case 18: suspended = a0 != 0; break;               // CpuResumeIntr(state)
  case 23: v0 = in_interrupt ? 1 : 0; break;         // QueryIntrContext
  default: unknown("intrman");
  }
  break;
 case Library::Loadcore:
  switch (call.number) {
  case 5: break;  // FlushDcache: no cache offline
  case 6: {       // RegisterLibraryEntries(table)
   if (load(a0, 4) != ExportMagic) { v0 = uint32_t(-1); break; }
   std::string name;
   for (int i = 0; i < 8; i++) { char c = char(load(a0 + 12 + i, 1)); if (!c) break; name += c; }
   libraries[name] = a0;
   break;
  }
  default: unknown("loadcore");
  }
  break;
 case Library::Stdio:
  if (call.number == 4) log += String(format(a0, 1).c_str());  // printf
  else unknown("stdio");
  break;
 case Library::Sysclib:
  switch (call.number) {
  case 17: for (uint32_t i = 0; i < a1; i++) store(a0 + i, 0, 1); break;  // bzero(pointer, size)
  case 19: {                                                              // sprintf(buffer, format, ...)
   std::string text = format(a1, 2);
   for (size_t i = 0; i <= text.size(); i++) store(a0 + uint32_t(i), i < text.size() ? uint8_t(text[i]) : 0, 1);
   v0 = uint32_t(text.size());
   break;
  }
  default: unknown("sysclib");
  }
  break;
 case Library::Thbase:
  switch (call.number) {
  case 39: {  // USec2SysClock(microseconds, *clock): the system clock's own ticks for that many microseconds
   uint64_t ticks = uint64_t(a0) * uint64_t(SystemClock) / 1000000;
   store(a1, uint32_t(ticks), 4);
   store(a1 + 4, uint32_t(ticks >> 32), 4);
   break;
  }
  case 40: {  // SysClock2USec(*clock, *seconds, *microseconds)
   uint64_t ticks = uint64_t(load(a0, 4)) | (uint64_t(load(a0 + 4, 4)) << 32);
   uint64_t microseconds = uint64_t(double(ticks) * 1000000.0 / SystemClock);
   store(a1, uint32_t(microseconds / 1000000), 4);
   store(a2, uint32_t(microseconds % 1000000), 4);
   break;
  }
  default: unknown("thbase");
  }
  break;
 case Library::Thevent:
  switch (call.number) {
  case 4: {  // CreateEventFlag(*{attributes, option, initial})
   int id = int(event_flags.size()) + 1;
   event_flags[id] = load(a0 + 8, 4);
   v0 = uint32_t(id);
   break;
  }
  case 5: event_flags.erase(int(a0)); break;
  case 6: case 7: event_flags[int(a0)] |= a1; break;   // SetEventFlag, iSetEventFlag
  case 8: case 9: event_flags[int(a0)] &= a1; break;   // ClearEventFlag, iClearEventFlag: keep the given bits
  case 10: {  // WaitEventFlag(id, bits, mode, *result): nothing else runs offline, so pending interrupts are its only source
   auto satisfied = [&]() { uint32_t flags = event_flags[int(a0)]; return (a2 & 1) ? (flags & a1) != 0 : (flags & a1) == a1; };
   if (!satisfied()) {
    bool was = suspended;
    suspended = false;
    deliver_interrupts();
    suspended = was;
   }
   if (failed) break;
   if (!satisfied()) { fail("A sound module waits on an event flag nothing will set."); break; }
   if (a3) store(a3, event_flags[int(a0)], 4);
   if (a2 & 0x20) event_flags[int(a0)] = 0;
   else if (a2 & 0x10) event_flags[int(a0)] &= ~a1;
   break;
  }
  default: unknown("thevent");
  }
  break;
 case Library::Timrman:
  switch (call.number) {
  case 4: {  // AllocHardTimer(source, size, prescale)
   Timer timer;
   timer.allocated = true;
   timer.source = a0;
   timer.prescale = std::max<uint32_t>(1, a2);
   timers.push_back(timer);
   v0 = uint32_t(timers.size());
   break;
  }
  case 10: {  // GetTimerCounter(id)
   if (a0 == 0 || a0 > timers.size()) { v0 = 0; break; }
   v0 = uint32_t(timers[a0 - 1].counter);
   break;
  }
  case 20:  // SetTimerHandler(id, compare, handler, argument)
   if (a0 == 0 || a0 > timers.size()) { v0 = uint32_t(-1); break; }
   timers[a0 - 1].compare = a1;
   timers[a0 - 1].handler = a2;
   timers[a0 - 1].argument = a3;
   break;
  case 22:  // SetupHardTimer(id, source, mode, prescale)
   if (a0 == 0 || a0 > timers.size()) { v0 = uint32_t(-1); break; }
   timers[a0 - 1].source = a1;
   timers[a0 - 1].prescale = std::max<uint32_t>(1, a3);
   break;
  case 23: if (a0 && a0 <= timers.size()) { timers[a0 - 1].running = true; timers[a0 - 1].counter = 0; } break;  // StartHardTimer
  case 24: if (a0 && a0 <= timers.size()) timers[a0 - 1].running = false; break;                                // StopHardTimer
  default: unknown("timrman");
  }
  break;
 case Library::Sifman:
  switch (call.number) {
  case 7: v0 = 1; break;            // sceSifSetDma: there is no EE offline; the transfer is dropped
  case 8: v0 = uint32_t(-1); break; // sceSifDmaStat: complete
  default: unknown("sifman");
  }
  break;
 }
}

/// Links a loaded module's import stubs: to libraries registered by earlier modules, to kernel services, or to a
/// failure naming the import.
bool NativePs2IopAudioSandbox::link(uint32_t base, uint32_t size) {
 static const std::map<std::string, Library> services = {
  { "sysmem", Library::Sysmem }, { "intrman", Library::Intrman }, { "loadcore", Library::Loadcore }, { "stdio", Library::Stdio },
  { "sysclib", Library::Sysclib }, { "thbase", Library::Thbase }, { "thevent", Library::Thevent }, { "timrman", Library::Timrman },
  { "sifman", Library::Sifman },
 };
 for (uint32_t at = base; at + 28 <= base + size; at += 4) {
  if (load(at, 4) != ImportMagic || load(at + 4, 4) != 0) continue;
  std::string name;
  for (int i = 0; i < 8; i++) { char c = char(load(at + 12 + i, 1)); if (!c) break; name += c; }
  if (name.empty() || load(at + 20, 4) != JrRa) continue;
  for (uint32_t stub = at + 20; load(stub, 4) == JrRa; stub += 8) {
   int number = int(load(stub + 4, 4) & 0xffff);
   auto library = libraries.find(name);
   if (library != libraries.end()) {
    uint32_t target = load(library->second + 20 + 4 * uint32_t(number), 4);
    if (target == 0) { unresolved[stub] = name + " #" + std::to_string(number); continue; }
    store(stub, 0x08000000 | ((target >> 2) & 0x3ffffff), 4);  // j target; the delay slot stays
    continue;
   }
   auto service = services.find(name);
   if (service != services.end()) kernel[stub] = { service->second, number };
   else unresolved[stub] = name + " #" + std::to_string(number);
  }
 }
 return true;
}

int64_t NativePs2IopAudioSandbox::load_module(const PackedByteArray &module, const PackedStringArray &arguments) {
 failed = false;
 last_error = "";
 const uint8_t *data = module.ptr();
 int64_t length = module.size();
 if (length < 0x34 || read32(data) != 0x464c457f || read16(data + 16) != 0xff80) { fail("The module is not an IRX."); return -1; }
 uint32_t phoff = read32(data + 0x1c), shoff = read32(data + 0x20);
 uint16_t phentsize = read16(data + 0x2a), phnum = read16(data + 0x2c), shentsize = read16(data + 0x2e), shnum = read16(data + 0x30);
 const uint8_t *info = nullptr;
 uint32_t load_offset = 0, file_size = 0, memory_size = 0;
 for (int i = 0; i < phnum; i++) {
  const uint8_t *header = data + phoff + uint32_t(i) * phentsize;
  if (phoff + uint32_t(i + 1) * phentsize > length) { fail("The module's program headers are truncated."); return -1; }
  uint32_t type = read32(header);
  if (type == 0x70000080) info = data + read32(header + 4);
  if (type == 1) { load_offset = read32(header + 4); file_size = read32(header + 16); memory_size = read32(header + 20); }
 }
 if (!info || memory_size == 0 || load_offset + file_size > length) { fail("The module has no IOP module information or loadable image."); return -1; }
 uint32_t entry = read32(info + 4), gp = read32(info + 8);
 std::string name(reinterpret_cast<const char *>(info + 0x1a));
 uint32_t size = (memory_size + 0xff) & ~0xffu;
 if (heap_high - heap_low < size) { fail("The IOP has no room for the module."); return -1; }
 uint32_t base = heap_low;
 heap_low += size;
 std::memset(&ram[base], 0, size);
 std::memcpy(&ram[base], data + load_offset, file_size);
 // Relocate: every reference is module-relative; HI16 entries wait for the LO16 that completes their address.
 std::vector<uint32_t> pending_high;
 for (int i = 0; i < shnum; i++) {
  const uint8_t *section = data + shoff + uint32_t(i) * shentsize;
  if (read32(section + 4) != 9) continue;  // SHT_REL
  uint32_t offset = read32(section + 16), bytes = read32(section + 20);
  if (offset + bytes > length) { fail("The module's relocations are truncated."); return -1; }
  for (uint32_t r = 0; r + 8 <= bytes; r += 8) {
   uint32_t where = read32(data + offset + r), type = read32(data + offset + r + 4) & 0xff;
   if (where + 4 > memory_size) { fail("A relocation lies outside the module."); return -1; }
   uint32_t word = read32(&ram[base + where]);
   switch (type) {
   case 2: word += base; break;
   case 4: word = (word & 0xfc000000) | (((((word & 0x3ffffff) << 2) + base) >> 2) & 0x3ffffff); break;
   case 5: pending_high.push_back(where); continue;
   case 6: {
    int32_t low = int16_t(word & 0xffff);
    for (uint32_t high_at : pending_high) {
     uint32_t high = read32(&ram[base + high_at]);
     uint32_t value = ((high & 0xffff) << 16) + uint32_t(low) + base;
     high = (high & 0xffff0000) | (((value + 0x8000) >> 16) & 0xffff);
     std::memcpy(&ram[base + high_at], &high, 4);
    }
    pending_high.clear();
    word = (word & 0xffff0000) | ((uint32_t(low) + base) & 0xffff);
    break;
   }
   default: fail(String("The module uses relocation type ") + String::num_int64(type) + ", which the sandbox does not provide."); return -1;
   }
   std::memcpy(&ram[base + where], &word, 4);
  }
 }
 modules.push_back({ name, base, size, gp ? gp + base : 0 });
 link(base, size);
 // argv: the module's name, then the arguments.
 std::vector<uint32_t> pointers;
 std::vector<std::string> texts = { name };
 for (int i = 0; i < arguments.size(); i++) texts.push_back(arguments[i].utf8().get_data());
 for (const std::string &text : texts) {
  uint32_t at = heap_low;
  heap_low += uint32_t(text.size() + 4) & ~3u;
  for (size_t i = 0; i <= text.size(); i++) ram[at + i] = i < text.size() ? uint8_t(text[i]) : 0;
  pointers.push_back(at);
 }
 uint32_t argv = heap_low;
 heap_low += uint32_t(pointers.size() + 1) * 4;
 for (size_t i = 0; i < pointers.size(); i++) store(argv + uint32_t(i) * 4, pointers[i], 4);
 store(argv + uint32_t(pointers.size()) * 4, 0, 4);
 budget_left = CallBudget;
 uint32_t result = invoke(base + entry, { uint32_t(pointers.size()), argv });
 if (failed) return -1;
 return int32_t(result) & 3;
}

int64_t NativePs2IopAudioSandbox::export_address(const String &library, int64_t index) const {
 auto found = libraries.find(library.utf8().get_data());
 if (found == libraries.end() || index < 0) return 0;
 uint32_t table = found->second;
 // Walk the table so an index past its end reads as absent.
 for (int64_t i = 0; i <= index; i++) {
  uint32_t physical = (table + 20 + uint32_t(i) * 4) & 0x1fffffff;
  if (physical + 4 > RamSize) return 0;
  uint32_t value = read32(&ram[physical]);
  if (value == 0) return 0;
  if (i == index) return value;
 }
 return 0;
}

int64_t NativePs2IopAudioSandbox::call(int64_t address, const PackedInt32Array &arguments, int64_t budget) {
 failed = false;
 last_error = "";
 if (arguments.size() > 8) { fail("At most eight arguments can be passed."); return 0; }
 std::vector<uint32_t> values;
 for (int i = 0; i < arguments.size(); i++) values.push_back(uint32_t(arguments[i]));
 budget_left = budget;
 uint32_t result = invoke(uint32_t(address), values);
 return failed ? 0 : int32_t(result);
}

int64_t NativePs2IopAudioSandbox::allocate(int64_t size) {
 uint32_t rounded = (uint32_t(size) + 0xff) & ~0xffu;
 if (size <= 0 || heap_high - heap_low < rounded) return 0;
 uint32_t at = heap_low;
 heap_low += rounded;
 return at;
}

void NativePs2IopAudioSandbox::write_memory(int64_t address, const PackedByteArray &data) {
 for (int64_t i = 0; i < data.size(); i++) store(uint32_t(address + i), data[i], 1);
}

PackedByteArray NativePs2IopAudioSandbox::read_memory(int64_t address, int64_t size) {
 PackedByteArray data;
 data.resize(size);
 for (int64_t i = 0; i < size; i++) data[i] = uint8_t(load(uint32_t(address + i), 1));
 return data;
}

int64_t NativePs2IopAudioSandbox::read_word(int64_t address) { return load(uint32_t(address), 4); }

PackedByteArray NativePs2IopAudioSandbox::render(int64_t frames) {
 failed = false;
 last_error = "";
 PackedByteArray data;
 data.resize(frames * 4);
 int16_t *out = reinterpret_cast<int16_t *>(data.ptrw());
 for (int64_t frame = 0; frame < frames && !failed; frame++) {
  for (size_t i = 0; i < timers.size(); i++) {
   Timer &timer = timers[i];
   if (!timer.running || !timer.handler) continue;
   if (timer.source != 1) { fail("A sound module runs a hard timer on a clock other than the system clock."); break; }
   timer.counter += SystemClock / timer.prescale / Ps2Spu2::SampleRate;
   // A compare of 0 is due at once; from then on the handler's result is the period.
   while (timer.running && timer.counter >= timer.compare && !failed) {
    timer.counter -= timer.compare;
    budget_left = HandlerBudget;
    in_interrupt = true;
    uint32_t next = invoke(timer.handler, { timer.argument });
    in_interrupt = false;
    if (next == 0) timer.running = false; else timer.compare = next;
   }
  }
  if (!suspended) {
   budget_left = HandlerBudget;
   deliver_interrupts();
  }
  spu.render(out + frame * 2, 1);
 }
 return data;
}
