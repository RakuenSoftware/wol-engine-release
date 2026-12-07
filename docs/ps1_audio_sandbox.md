# PlayStation audio sandbox

`NativePs1AudioSandbox` (`native/src/ps1_audio_sandbox.cpp`) renders a PlayStation game's music and sound effects at install time. It runs the game's own sound driver, taken from the player's disc, so consumers ship no driver, data or retail audio.

It provides:
- a small R3000A integer interpreter with branch delay slots, 2 MB of mirrored RAM and the scratchpad;
- the SPU register block, mapped to a sound DSP (MAME's SPU via Noah, BSD-3-Clause; see `native/src/ps1_spu/LICENSE` and `native/THIRD_PARTY_NOTICES.txt`);
- DMA channel 4 (SPU) and the DMA interrupt register, described below;
- every other hardware read as idle. BIOS calls (`0xA0`, `0xB0`, `0xC0`), syscalls, COP0 and GTE instructions have no effect.

The engine knows no game. A consumer:
1. loads the PS-X EXE (`load_executable`) and the data the driver needs (`write_memory`);
2. replaces the host routines the driver depends on: `add_return` for timer, event and library calls, and `add_failure` for driver error paths;
3. declares the driver's SPU transfer pair (`add_spu_transfer`), whose writes become direct DSP uploads, unless the driver programs DMA channel 4 itself;
4. calls the driver's entry points (`call(address, arguments, budget)`; a call fails when its instruction budget runs out, and `get_last_error` says why);
5. ticks the driver at its own timer rate and collects 44.1 kHz stereo (`render(frames)`, little-endian int16 pairs).

`render` mixes in steps within the DSP's 2048-frame output queue, so a render of any length equals the same frames rendered in pieces. Each sandbox keeps its own current reverb setting.

Its consumers are Vagrant's sound driver (`runtime/SoundDriver.cs`) and Xeno's audio installation (`installation/XenogearsAudioInstallation.cs`). The PlayStation 2 counterpart, with its own SPU2, is `NativePs2IopAudioSandbox` (see [ps2_iop_audio_sandbox.md](ps2_iop_audio_sandbox.md)); both sandboxes share the R3000A interpreter.

## DMA channel 4

A driver that uploads samples by programming DMA directly runs unchanged. Guest stores to MADR (`0x1F8010C0`), BCR (`0x1F8010C4`) and CHCR (`0x1F8010C8`) are kept, and so is DICR (`0x1F8010F4`). When CHCR's start bit (24) is set with the RAM-to-SPU direction (bit 0), in block mode (sync 1, BCR = block count × block size words) or manual mode (sync 0 with the trigger bit 28, BCR = word count), the transfer runs at once, within that store:
- the words go through the SPU data port from the SPU's current transfer address, as `spu_write` to `0x1A8` would, and advance it; `0x1DA6` keeps the value written, so a further transfer without a new address continues after the last;
- CHCR's start and trigger bits clear; in block mode MADR then holds the end address and BCR's block count is 0;
- when DICR enables channel 4 (bit 20), its flag (bit 28) is set, and the master flag (bit 31) follows bits 15, 23 and the enabled flags. Writing 1 to a flag clears it.

The channel ignores DPCR and the SPU control register's transfer mode. SPU-to-RAM reads, linked-list mode and transfers past the end of SPU RAM fail the call with `get_last_error`.

The sandbox dispatches no interrupts. A driver that waits by polling CHCR or DICR sees completion at once. For a driver whose DMA interrupt handler clears its busy flag and starts the next queued transfer, the host, after each call that may have started a transfer, reads DICR (`read_word(0x1F8010F4)`); while bit 28 is set it acknowledges it (`write_memory(0x1F8010F7, [0x10])`, as the system's interrupt dispatcher would) and calls the handler itself (`call`). A host that knows the driver queues transfers can equally call the handler until the driver's queue is empty.
