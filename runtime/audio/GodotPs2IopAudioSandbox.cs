// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Godot;

namespace Wol.Engine.Audio;

/// <summary>Godot GDExtension adapter for <see cref="IPs2IopAudioSandbox"/>.</summary>
public sealed class GodotPs2IopAudioSandbox : IPs2IopAudioSandbox
{
    private static readonly StringName
        AllocateMethod = "allocate",
        CallMethod = "call",
        ExportAddressMethod = "export_address",
        GetLastErrorMethod = "get_last_error",
        LoadModuleMethod = "load_module",
        RenderMethod = "render",
        WriteMemoryMethod = "write_memory";

    private GodotObject? _sandbox;

    public GodotPs2IopAudioSandbox()
    {
        if (!ClassDB.ClassExists("NativePs2IopAudioSandbox"))
            throw new InvalidDataException("The shared engine's PS2 IOP audio sandbox is unavailable.");
        _sandbox = ClassDB.Instantiate("NativePs2IopAudioSandbox").AsGodotObject();
    }

    private GodotObject Machine => _sandbox ?? throw new ObjectDisposedException(nameof(GodotPs2IopAudioSandbox));

    public long LoadModule(byte[] module, string[] arguments) => Machine.Call(LoadModuleMethod, module, arguments).AsInt64();
    public long ExportAddress(string library, int index) => Machine.Call(ExportAddressMethod, library, index).AsInt64();
    public long Allocate(int bytes) => Machine.Call(AllocateMethod, bytes).AsInt64();
    public void WriteMemory(int address, byte[] data) => Machine.Call(WriteMemoryMethod, address, data);
    public long Call(long address, int[] arguments, int budget) => Machine.Call(CallMethod, address, arguments, budget).AsInt64();
    public byte[] Render(int frames) => Machine.Call(RenderMethod, frames).AsByteArray();
    public string GetLastError() => Machine.Call(GetLastErrorMethod).AsString();

    public void Dispose()
    {
        _sandbox?.Dispose();
        _sandbox = null;
    }
}
