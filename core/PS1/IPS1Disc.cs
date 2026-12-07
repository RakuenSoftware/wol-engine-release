// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace Wol.Engine.PS1;

/// <summary>
/// A player's own PlayStation 1 disc, read as a raw 2352-byte MODE2 image (BIN, or single data track named by a CUE
/// sheet). Every file and stream it gives is verified against the game's retail digest catalog, so only a genuine,
/// unmodified disc can be installed. The game owns the catalog; the engine owns reading and verification.
/// </summary>
public interface IPS1Disc : IDisposable
{
    /// <summary>The image the disc was opened from.</summary>
    string ImagePath { get; }

    /// <summary>The system identifier the disc's ISO 9660 volume reports.</summary>
    string SystemIdentifier { get; }

    /// <summary>The volume identifier the disc's ISO 9660 volume reports.</summary>
    string VolumeIdentifier { get; }

    /// <summary>The sector each file on the disc starts at, by path, so game tables that address files by sector can be resolved later.</summary>
    IReadOnlyDictionary<string, long> Sectors { get; }

    /// <summary>Catalog files that were read and verified so far.</summary>
    IReadOnlyCollection<string> VerifiedFiles { get; }

    /// <summary>One raw 2352-byte sector.</summary>
    byte[] ReadSector(long lba);

    /// <summary>The path of the file that starts at <paramref name="lba"/>, for game tables that address files by sector.</summary>
    string PathAt(long lba);

    /// <summary>Reads a Form 1 file and rejects it unless it is byte-identical to the catalog's retail file.</summary>
    byte[] ReadFile(string path);

    /// <summary>Copies a streamed (XA/MDEC) file's raw sectors after verifying them against the catalog.</summary>
    void CopyStream(string path, Stream destination);
}
