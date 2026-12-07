// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Audio;
using Wol.Engine.Imaging;

namespace Wol.Engine.Install;

/// <summary>
/// Engine-agnostic host port for disc installers: supplies PS2 GS VRAM layout, PS2 IOP audio rendering,
/// and host image encoding/decoding without exposing Godot types to game installation libraries.
/// </summary>
public interface IInstallHost
{
    IPs2GraphicsLayout Graphics { get; }
    IPs2IopAudioSandbox CreateAudioSandbox();

    /// <summary>Decodes a JPEG buffer, verifies its dimensions, and saves it as a PNG at <paramref name="pngPath"/>.</summary>
    bool ConvertJpegToPng(byte[] jpegBytes, int expectedWidth, int expectedHeight, string pngPath);

    /// <summary>Saves an RGBA8 <see cref="RasterImage"/> as a PNG at <paramref name="pngPath"/>.</summary>
    void SavePng(RasterImage image, string pngPath);
}
