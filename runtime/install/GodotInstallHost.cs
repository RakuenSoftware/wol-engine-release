// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Engine.Audio;
using Wol.Engine.Imaging;

namespace Wol.Engine.Install;

/// <summary>
/// Godot host implementation of <see cref="IInstallHost"/> and <see cref="IPs2GraphicsLayout"/>: wraps
/// <c>NativePs2GraphicsLayout</c>, <see cref="GodotPs2IopAudioSandbox"/>, and <see cref="Image"/> so game installers
/// require zero Godot references.
/// </summary>
public sealed class GodotInstallHost : IInstallHost, IPs2GraphicsLayout
{
    public static readonly GodotInstallHost Instance = new();

    private static readonly int Ct32 = (int)ClassDB.ClassGetIntegerConstant("NativePs2GraphicsLayout", "FORMAT_CT32");
    private static readonly int T8 = (int)ClassDB.ClassGetIntegerConstant("NativePs2GraphicsLayout", "FORMAT_T8");
    private static readonly int T4 = (int)ClassDB.ClassGetIntegerConstant("NativePs2GraphicsLayout", "FORMAT_T4");

    public IPs2GraphicsLayout Graphics => this;
    public int FormatCt32 => Ct32;
    public int FormatT8 => T8;
    public int FormatT4 => T4;

    public IPs2IopAudioSandbox CreateAudioSandbox() => new GodotPs2IopAudioSandbox();

    public bool ConvertJpegToPng(byte[] jpegBytes, int expectedWidth, int expectedHeight, string pngPath)
    {
        using var image = new Image();
        if (image.LoadJpgFromBuffer(jpegBytes) != Error.Ok || image.GetWidth() != expectedWidth || image.GetHeight() != expectedHeight)
            return false;
        image.SavePng(pngPath);
        return true;
    }

    public void SavePng(RasterImage image, string pngPath)
    {
        using var godot = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Pixels);
        godot.SavePng(pngPath);
    }

    public byte[] UnpackCt32AsT4(int ct32BufferWidth, int transferWidth, int transferHeight, int t4BufferWidth, int width, int height, byte[] ct32Bytes)
    {
        var memory = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", Ct32, ct32BufferWidth, transferWidth, transferHeight, ct32Bytes).AsByteArray();
        if (memory.Length == 0) return Array.Empty<byte>();
        return ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", T4, t4BufferWidth, width, height, memory).AsByteArray();
    }

    public byte[] Upload(int format, int bufferWidth, int width, int height, byte[] pixels, byte[] memory, int offset) =>
        ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "upload", format, bufferWidth, width, height, pixels, memory, offset).AsByteArray();

    public byte[] Unpack(int format, int bufferWidth, int width, int height, byte[] memory) =>
        ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", format, bufferWidth, width, height, memory).AsByteArray();

    public byte[] Palette(int paletteBlock, byte[] memory) =>
        ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "Palette", paletteBlock, memory).AsByteArray();
}
