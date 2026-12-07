// SPDX-License-Identifier: AGPL-3.0-only
namespace Wol.Engine.Install;

/// <summary>
/// Engine-agnostic PlayStation 2 GS VRAM layout port, allowing portable game decoders to pack, upload,
/// unpack, and read GS VRAM pages without referencing Godot's <c>ClassDB</c>.
/// </summary>
public interface IPs2GraphicsLayout
{
    int FormatCt32 { get; }
    int FormatT8 { get; }
    int FormatT4 { get; }

    /// <summary>Packs a PSMCT32 transfer into GS VRAM pages and reads it back as packed PSMT4 texels.</summary>
    byte[] UnpackCt32AsT4(int ct32BufferWidth, int transferWidth, int transferHeight, int t4BufferWidth, int width, int height, byte[] ct32Bytes);

    /// <summary>Uploads a rectangle into GS VRAM memory at <paramref name="offset"/>.</summary>
    byte[] Upload(int format, int bufferWidth, int width, int height, byte[] pixels, byte[] memory, int offset);

    /// <summary>Unpacks a texture buffer from GS VRAM memory in the given GS format.</summary>
    byte[] Unpack(int format, int bufferWidth, int width, int height, byte[] memory);

    /// <summary>Reads a 256-entry RGBA32 palette from GS VRAM memory at block <paramref name="paletteBlock"/>.</summary>
    byte[] Palette(int paletteBlock, byte[] memory);
}
