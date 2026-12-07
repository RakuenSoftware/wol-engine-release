using System;

namespace Wol.Engine.Audio;

/// <summary>
/// Isolated PlayStation audio CPU and SPU machine that runs a game's verified sound driver code
/// and renders interleaved little-endian stereo PCM16 frames.
/// </summary>
public interface IPs1AudioSandbox : IDisposable
{
    bool LoadExecutable(byte[] executable);
    void AddReturn(long address, int value);
    void AddFailure(long address) { }
    void AddSpuTransfer(long setAddress, long writeSpu, int value);
    int Call(long address, int[] arguments, long budget);
    string GetLastError();
    void WriteMemory(long address, byte[] data);
    byte[] ReadMemory(long address, int length) => Array.Empty<byte>();
    long ReadWord(long address);
    void SpuWrite(int register, int value);
    byte[] Render(int frames);
}
