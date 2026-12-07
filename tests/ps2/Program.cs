using System;
using Wol.Engine.Install.PS2;

PS2Contracts.CheckDisc();
PS2Contracts.CheckMovieAudio();
PS2Contracts.CheckMovie();
Wol.Engine.Tests.PS2HardwareContracts.Check();
Console.WriteLine("PS2_CONTRACTS_OK: the disc's own identity, digests and both layers, the movie's own sound, the movie's picture and sound read from the console's own program stream, and PS2 GS/ELF/VAG decoders through the PlayStation 2's contracts");
