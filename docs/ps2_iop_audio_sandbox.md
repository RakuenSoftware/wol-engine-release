# PlayStation 2 audio sandbox

`NativePs2IopAudioSandbox` (`native/src/ps2_iop_audio_sandbox.cpp`) renders a PlayStation 2 game's sound at install time. PS2 sound drivers run on the I/O processor (IOP) as IRX modules: Sony's sound library (`LIBSD.IRX`) and the game's driver above it. The sandbox runs those modules, taken from the player's disc, so consumers ship no driver, data or retail audio.

The sandbox is the IOP's hardware and kernel, not its software:
- the R3000A interpreter shared with the PlayStation sandbox (`native/src/r3000a.hpp`), 2 MB of RAM and the scratchpad;
- the SPU2 (`native/src/ps2_spu2.cpp`), an independent register-level model: two cores of 24 voices, 2 MB of sound memory, ADPCM, Gaussian interpolation, ADSR, pitch modulation, noise, per-voice dry and effect sends, the core mix (MMIX; core 0's output is core 1's external input) and reverb, 48 kHz stereo out;
- the SPU DMA channels (4 for core 0, 7 for core 1): a started transfer completes at once and raises its interrupt (36, 40), which is delivered to the registered handler when interrupts are enabled;
- an IRX loader: relocation (R_MIPS_32, 26, HI16/LO16), import linking to the libraries earlier modules registered, and the entry run with argv;
- the kernel services sound modules import: `sysmem` (allocation, Kprintf), `intrman` (handlers, line and CPU masking), `loadcore` (library registration, cache flush), `stdio` printf, `sysclib` bzero and sprintf, `thbase` SysClock2USec, `thevent` (event flags; a wait nothing will satisfy fails), `timrman` (hard timers on the system clock) and `sifman` (no EE offline: transfers are dropped). Any other import fails by name when called.

Hard timers run in rendered time: `render(frames)` advances each running timer by the system clock (36.864 MHz over its prescale) per 48 kHz frame and calls its handler when it falls due; the handler's result is the next period (a starting compare of 0 is due at once). A driver's tick therefore comes from its own timer settings.

A consumer:
1. loads the modules in the console's order (`load_module(irx, arguments)`; the entry's result, or -1 with `get_last_error`);
2. reserves memory for data it places (`allocate`, `write_memory`);
3. calls the driver's exports as the game's remote-procedure server would (`export_address(library, index)`, `call(address, arguments, budget)`);
4. collects 48 kHz stereo (`render(frames)`, little-endian int16 pairs).

`get_log` returns what the modules printed; `set_trace(true)` adds every kernel service call with its arguments and caller, for bringing up a new driver.

Voices are resampled with the SPU's 4-point Gaussian interpolation: the table and formula documented in the psx-spx hardware reference, indexed by bits 4–11 of the pitch counter.

Saga (Xenosaga Episode I) is the first consumer: Square's SSD driver over the disc's libsd.
