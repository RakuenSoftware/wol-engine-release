# Super NES cartridges

`core/SNES/SuperNintendoCartridge.cs` gives installers the ROM of the player's own Super NES cartridge. It enforces the same real-media-only rule as the PlayStation discs: the whole image is verified against the game's retail digest before any byte is given out.

**The console's own surface.** `core/SNES/WolEngine.SNES.csproj` (`Wol.Engine.SNES.ISNESCartridge`, `SuperNintendoCartridge`) is an ordinary .NET library with no Godot or host backend dependency. The SDK carries it as `portable/{Debug,Release}/WolEngine.SNES.dll` with `WolEngine.SNES.props` beside it; a Super NES game imports that props file, and no other game does.

**Images.** An SFC image, an SMC image with or without its 512-byte copier header (the header is not part of the cartridge and is dropped), or a ZIP holding exactly one SFC/SMC image.

**Identity.** A game supplies a `SuperNintendoCartridge.Catalog`: its title for messages, the internal title the cartridge header reports, the mapping (LoROM or HiROM), the image size without a copier header, and the image's SHA-256. The size, internal title and digest must all match.

**Banks.** `Banks` gives every ROM bank once, in ROM order, with the bank number the CPU addresses it by: HiROM banks are 64 KiB from `$C0`, LoROM banks 32 KiB at `$8000` from `$80`. Games address their data by CPU address, so an installer keeps each bank as it is and the game resolves a 24-bit pointer to a bank and an offset (`BankBase` gives the address of a bank's first byte). Mirrors are not repeated.

**Pictures.** `SnesColor` converts CGRAM's BGR555 words to RGBA. `SnesVideo` holds the console's picture: VRAM, CGRAM and OAM with the registers that say how they are drawn (background mode, tilemap and character addresses, scrolling, sprite sizes and characters, main-screen layers). `Render` draws the visible 256 × 224 screen as the PPU would: backgrounds in modes 0–4 (2, 4 or 8 bits per pixel, 8×8 or 16×16 tiles, one to four 32×32 tilemap screens), sprites (all size pairs, both name tables, flips, 9-bit X, the 32-sprite and 34-sliver line limits), and each mode's priority order between them. As on the console the first visible line is line 1: it shows background line `scroll + 1`, and a sprite at OAM Y `y` starts on visible line `y`. Modes 5–7, mosaic, windows and colour math are not drawn yet. Games fill the memories and set the registers as their own code does; the console's formats are drawn here.
