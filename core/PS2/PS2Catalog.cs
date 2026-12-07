using System.Collections.Generic;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// What a game accepts of the player's PlayStation 2 disc: its title (for messages), the ISO 9660 volume identifier
/// (empty on discs that record none), the start of the <c>SYSTEM.CNF</c> boot line, and SHA-256 digests of every file
/// it reads.
/// </summary>
public sealed record PS2Catalog(string Title, string VolumeIdentifier, string BootLine, IReadOnlyDictionary<string, string> FileDigests);
