// SPDX-License-Identifier: AGPL-3.0-only
using System;

PS1Contracts.CheckAssemblyIsolation();
PS1Contracts.CheckPlayStationDisc();
PS1Contracts.CheckPs1Color();
PS1Contracts.CheckPs1Tim();
PS1Contracts.CheckPs1Exe();
PS1Contracts.CheckPs1GpuCanvas();
PS1Contracts.CheckPs1GteProjection();
Console.WriteLine("PS1_CONTRACTS_OK: assembly isolation, MODE2/2352 disc identity and digests, RGB555A1 colour, TIM/PS-X EXE decoders, PS1 2D GPU canvas and GTE projection without Godot");
