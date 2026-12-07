using System;
using System.IO;
using Godot;

namespace Wol.Engine.Audio;

/// <summary>Godot GDExtension adapter for <see cref="IPs1AudioSandbox"/>.</summary>
public sealed class GodotPs1AudioSandbox : IPs1AudioSandbox
{
    private static readonly StringName
        AddFailureMethod = "add_failure",
        AddReturnMethod = "add_return",
        AddSpuTransferMethod = "add_spu_transfer",
        CallMethod = "call",
        GetLastErrorMethod = "get_last_error",
        LoadExecutableMethod = "load_executable",
        ReadMemoryMethod = "read_memory",
        ReadWordMethod = "read_word",
        RenderMethod = "render",
        SpuWriteMethod = "spu_write",
        WriteMemoryMethod = "write_memory";

    private GodotObject? _sandbox;

    public GodotPs1AudioSandbox()
    {
        if (!ClassDB.ClassExists("NativePs1AudioSandbox"))
            throw new InvalidDataException("The shared engine's audio sandbox is unavailable.");
        _sandbox = ClassDB.Instantiate("NativePs1AudioSandbox").AsGodotObject();
    }

    private GodotObject Machine => _sandbox ?? throw new ObjectDisposedException(nameof(GodotPs1AudioSandbox));

    public bool LoadExecutable(byte[] executable) => Machine.Call(LoadExecutableMethod, executable).AsBool();
    public void AddReturn(long address, int value) => Machine.Call(AddReturnMethod, address, value);
    public void AddFailure(long address) => Machine.Call(AddFailureMethod, address);
    public void AddSpuTransfer(long setAddress, long writeSpu, int value) => Machine.Call(AddSpuTransferMethod, setAddress, writeSpu, value);
    public int Call(long address, int[] arguments, long budget) => Machine.Call(CallMethod, address, arguments, budget).AsInt32();
    public string GetLastError() => Machine.Call(GetLastErrorMethod).AsString();
    public void WriteMemory(long address, byte[] data) => Machine.Call(WriteMemoryMethod, address, data);
    public byte[] ReadMemory(long address, int length) => Machine.Call(ReadMemoryMethod, address, length).AsByteArray();
    public long ReadWord(long address) => Machine.Call(ReadWordMethod, address).AsInt64();
    public void SpuWrite(int register, int value) => Machine.Call(SpuWriteMethod, register, value);
    public byte[] Render(int frames) => Machine.Call(RenderMethod, frames).AsByteArray();

    public void Dispose()
    {
        _sandbox?.Dispose();
        _sandbox = null;
    }
}
