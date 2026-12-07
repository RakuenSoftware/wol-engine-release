using System;
using System.Collections.Generic;

namespace Wol.Engine.Install.PS2;

/// <summary>
/// The player's own PlayStation 2 DVD, read as a 2048-byte sector image. Every file it gives is verified against the
/// catalog's retail digest, so only a genuine, unmodified disc can be installed. The game owns the catalog; the
/// engine owns reading and verification.
/// <para>
/// A dual-layer image holds a separate ISO 9660 volume on each layer. Layer 1 begins 16 sectors before the end of
/// layer 0's volume, so its descriptor sits where layer 0's volume ends, and its directory counts sectors from its own
/// start. Both layers' files form one tree; sectors given out are image sectors.
/// </para>
/// </summary>
public interface IPS2Disc : IDisposable
{
    /// <summary>The size of a sector of the image, in bytes.</summary>
    int SectorSize { get; }

    /// <summary>The image the disc was opened from.</summary>
    string ImagePath { get; }

    /// <summary>The system identifier the disc's volume reports.</summary>
    string SystemIdentifier { get; }

    /// <summary>The volume identifier the disc's volume reports.</summary>
    string VolumeIdentifier { get; }

    /// <summary>The image sector layer 1 starts at, or -1 for a single-layer disc.</summary>
    long SecondLayerStart { get; }

    /// <summary>The image sector each file on the disc starts at, by path, so game tables that address files by sector can be resolved later.</summary>
    IReadOnlyDictionary<string, long> Sectors { get; }

    /// <summary>Catalog files that were read and verified so far.</summary>
    IReadOnlyCollection<string> VerifiedFiles { get; }

    /// <summary>The path of the file that starts at image sector <paramref name="lba"/>, for game tables that address files by sector.</summary>
    string PathAt(long lba);

    /// <summary>The size in bytes of a file on the disc.</summary>
    long SizeOf(string path);

    /// <summary>Reads a whole file and rejects it unless it is byte-identical to the catalog's retail file.</summary>
    byte[] ReadFile(string path);

    /// <summary>
    /// Reads <paramref name="length"/> bytes at <paramref name="offset"/> within a file. The first read of a file
    /// verifies the whole file against the catalog, so large archives are verified once and then read in parts.
    /// </summary>
    byte[] Read(string path, long offset, int length);

    /// <summary>Verifies a whole file against the catalog without holding it in memory.</summary>
    void Verify(string path);
}
