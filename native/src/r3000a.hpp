#pragma once
#include <godot_cpp/variant/string.hpp>
#include <cstdint>

/// The integer core of the MIPS R3000A, the CPU of the PlayStation and of the PlayStation 2's I/O processor, for the
/// offline audio sandboxes. It executes one instruction at a time against a bus (load, store and fail). There is no
/// cache, no exceptions and no coprocessor state: syscall and break do nothing, COP0 reads as zero and its writes are
/// ignored, and GTE instructions are skipped, because the sound drivers the sandboxes run need none of them offline.
class R3000A {
public:
 uint32_t r[32] = {};
 uint32_t hi = 0, lo = 0, pc = 0, next_pc = 0;

 /// Starts execution at an address, as a jump does.
 void jump(uint32_t address) {
  pc = address;
  next_pc = address + 4;
 }

 /// Returns from a routine to its caller ($ra), as jr $ra does.
 void return_to_caller() { jump(r[31]); }

 /// Executes one instruction. Returns false when the instruction is not supported (the bus has been told why).
 template <class Bus> bool step(Bus &bus) {
  uint32_t instruction = bus.load(pc, 4);
  uint32_t current = pc;
  pc = next_pc;
  next_pc = pc + 4;
  uint32_t op = instruction >> 26, rs = (instruction >> 21) & 31, rt = (instruction >> 16) & 31, rd = (instruction >> 11) & 31;
  uint32_t shift = (instruction >> 6) & 31, function = instruction & 63;
  int32_t immediate = int16_t(instruction & 0xffff);
  uint32_t unsigned_immediate = instruction & 0xffff;
  auto branch = [&](bool taken) { if (taken) next_pc = pc + (uint32_t(immediate) << 2); };
  auto set = [&](uint32_t index, uint32_t value) { if (index) r[index] = value; };
  auto unsupported = [&]() {
   bus.fail(godot::String("Unsupported instruction ") + godot::String::num_int64(instruction, 16) + " at " + godot::String::num_int64(current, 16) + ".");
   return false;
  };
  uint32_t address = r[rs] + uint32_t(immediate);
  switch (op) {
  case 0x00:
   switch (function) {
   case 0x00: set(rd, r[rt] << shift); break;
   case 0x02: set(rd, r[rt] >> shift); break;
   case 0x03: set(rd, uint32_t(int32_t(r[rt]) >> shift)); break;
   case 0x04: set(rd, r[rt] << (r[rs] & 31)); break;
   case 0x06: set(rd, r[rt] >> (r[rs] & 31)); break;
   case 0x07: set(rd, uint32_t(int32_t(r[rt]) >> (r[rs] & 31))); break;
   case 0x08: next_pc = r[rs]; break;
   case 0x09: { uint32_t target = r[rs]; set(rd, current + 8); next_pc = target; break; }
   case 0x0c: case 0x0d: break;  // syscall and break: critical sections and debugging have no offline effect
   case 0x10: set(rd, hi); break;
   case 0x11: hi = r[rs]; break;
   case 0x12: set(rd, lo); break;
   case 0x13: lo = r[rs]; break;
   case 0x18: { int64_t product = int64_t(int32_t(r[rs])) * int32_t(r[rt]); lo = uint32_t(product); hi = uint32_t(uint64_t(product) >> 32); break; }
   case 0x19: { uint64_t product = uint64_t(r[rs]) * r[rt]; lo = uint32_t(product); hi = uint32_t(product >> 32); break; }
   case 0x1a: {
    int32_t n = int32_t(r[rs]), d = int32_t(r[rt]);
    if (d == 0) { lo = n >= 0 ? 0xffffffff : 1; hi = uint32_t(n); }
    else if (n == INT32_MIN && d == -1) { lo = uint32_t(n); hi = 0; }
    else { lo = uint32_t(n / d); hi = uint32_t(n % d); }
    break;
   }
   case 0x1b: {
    uint32_t n = r[rs], d = r[rt];
    if (d == 0) { lo = 0xffffffff; hi = n; } else { lo = n / d; hi = n % d; }
    break;
   }
   case 0x20: case 0x21: set(rd, r[rs] + r[rt]); break;
   case 0x22: case 0x23: set(rd, r[rs] - r[rt]); break;
   case 0x24: set(rd, r[rs] & r[rt]); break;
   case 0x25: set(rd, r[rs] | r[rt]); break;
   case 0x26: set(rd, r[rs] ^ r[rt]); break;
   case 0x27: set(rd, ~(r[rs] | r[rt])); break;
   case 0x2a: set(rd, int32_t(r[rs]) < int32_t(r[rt]) ? 1 : 0); break;
   case 0x2b: set(rd, r[rs] < r[rt] ? 1 : 0); break;
   default: return unsupported();
   }
   break;
  case 0x01: {
   bool link = (rt & 0x1e) == 0x10;
   bool taken = (rt & 1) ? int32_t(r[rs]) >= 0 : int32_t(r[rs]) < 0;
   if (link) r[31] = current + 8;
   branch(taken);
   break;
  }
  case 0x02: next_pc = (pc & 0xf0000000) | ((instruction & 0x3ffffff) << 2); break;
  case 0x03: r[31] = current + 8; next_pc = (pc & 0xf0000000) | ((instruction & 0x3ffffff) << 2); break;
  case 0x04: branch(r[rs] == r[rt]); break;
  case 0x05: branch(r[rs] != r[rt]); break;
  case 0x06: branch(int32_t(r[rs]) <= 0); break;
  case 0x07: branch(int32_t(r[rs]) > 0); break;
  case 0x08: case 0x09: set(rt, r[rs] + uint32_t(immediate)); break;
  case 0x0a: set(rt, int32_t(r[rs]) < immediate ? 1 : 0); break;
  case 0x0b: set(rt, r[rs] < uint32_t(immediate) ? 1 : 0); break;
  case 0x0c: set(rt, r[rs] & unsigned_immediate); break;
  case 0x0d: set(rt, r[rs] | unsigned_immediate); break;
  case 0x0e: set(rt, r[rs] ^ unsigned_immediate); break;
  case 0x0f: set(rt, unsigned_immediate << 16); break;
  case 0x10: if (rs == 0) set(rt, 0); break;  // COP0: status and cause read as zero; writes and rfe have no offline effect
  case 0x12: case 0x32: case 0x3a: break;    // GTE: unused by sound drivers
  case 0x20: set(rt, uint32_t(int32_t(int8_t(bus.load(address, 1))))); break;
  case 0x21: set(rt, uint32_t(int32_t(int16_t(bus.load(address, 2))))); break;
  case 0x22: { uint32_t aligned = bus.load(address & ~3u, 4); int s = (address & 3); set(rt, (r[rt] & (0x00ffffffu >> (s * 8))) | (aligned << ((3 - s) * 8))); break; }
  case 0x23: set(rt, bus.load(address, 4)); break;
  case 0x24: set(rt, bus.load(address, 1)); break;
  case 0x25: set(rt, bus.load(address, 2)); break;
  case 0x26: { uint32_t aligned = bus.load(address & ~3u, 4); int s = (address & 3); set(rt, (r[rt] & (0xffffff00u << ((3 - s) * 8))) | (aligned >> (s * 8))); break; }
  case 0x28: bus.store(address, r[rt] & 0xff, 1); break;
  case 0x29: bus.store(address, r[rt] & 0xffff, 2); break;
  case 0x2a: { uint32_t aligned = bus.load(address & ~3u, 4); int s = (address & 3); bus.store(address & ~3u, (aligned & (0xffffff00u << (s * 8))) | (r[rt] >> ((3 - s) * 8)), 4); break; }
  case 0x2b: bus.store(address, r[rt], 4); break;
  case 0x2e: { uint32_t aligned = bus.load(address & ~3u, 4); int s = (address & 3); bus.store(address & ~3u, (aligned & (0x00ffffffu >> ((3 - s) * 8))) | (r[rt] << (s * 8)), 4); break; }
  default: return unsupported();
  }
  return true;
 }
};
