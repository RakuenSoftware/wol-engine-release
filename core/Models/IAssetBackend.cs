// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Imaging;

namespace Wol.Engine.Models;

/// <summary>
/// The asset capabilities a game requests from its host engine. Implementations borrow decoded
/// data synchronously without mutating it. Returned bytes are opaque, disposable cache artifacts:
/// games store and return them, and do not interpret their format or use them as live game state.
/// Neither a renderer resource type nor a particular model/image file format crosses this boundary.
/// </summary>
public interface IAssetBackend
{
    /// <summary>
    /// Identifies the backend and its artifact compatibility version. Change this whenever cached
    /// artifacts become incompatible. Different backends must use different identities.
    /// </summary>
    string CacheIdentity { get; }

    byte[] CompileModel(RiggedModel model);
    byte[] EncodeImage(RasterImage image);
    RasterImage DecodeImage(byte[] encoded);
}
