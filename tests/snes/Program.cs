// SPDX-License-Identifier: AGPL-3.0-only
using System;

SNESContracts.CheckAssemblyIsolation();
SNESContracts.CheckCartridge();
SNESContracts.CheckVideo();
Console.WriteLine("SNES_CONTRACTS_OK: assembly isolation, cartridge identity and digest, copier header, ZIP images and the LoROM/HiROM bank map, BGR555 colour, and the picture (backgrounds in modes 1 and 3, sprites, priorities, the line limit) without Godot");
