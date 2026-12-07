// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;

namespace Wol.Engine.SNES;

/// <summary>
/// A player's own Super NES cartridge, read from its ROM image (SFC, SMC with or without a copier header, or a ZIP
/// holding one of them). The whole image is verified against the game's retail digest before anything is given, so
/// only a genuine, unmodified cartridge can be installed. The game owns the catalog; the engine owns reading,
/// verification and the cartridge's address map.
/// </summary>
public interface ISNESCartridge
{
    /// <summary>The image the cartridge was opened from.</summary>
    string ImagePath { get; }

    /// <summary>The title the cartridge's internal header reports.</summary>
    string InternalTitle { get; }

    /// <summary>How the cartridge's ROM appears in the CPU's address space.</summary>
    SuperNintendoCartridge.Mapping Map { get; }

    /// <summary>
    /// Every ROM bank as the CPU addresses it, each once, in ROM order: the bank number and its bytes (64 KiB for
    /// HiROM, 32 KiB at $8000 for LoROM). Mirrors are not repeated.
    /// </summary>
    IReadOnlyList<(int Bank, byte[] Bytes)> Banks { get; }
}
