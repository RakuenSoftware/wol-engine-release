// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Engine.Audio;

/// <summary>
/// Isolated PlayStation 2 IOP audio CPU and SPU2 machine that runs a game's verified IOP sound driver modules
/// (such as <c>LIBSD.IRX</c> and <c>SSD.IRX</c>) and renders interleaved little-endian 48 kHz stereo PCM16 frames.
/// </summary>
public interface IPs2IopAudioSandbox : IDisposable
{
    long LoadModule(byte[] module, string[] arguments);
    long ExportAddress(string library, int index);
    long Allocate(int bytes);
    void WriteMemory(int address, byte[] data);
    long Call(long address, int[] arguments, int budget);
    byte[] Render(int frames);
    string GetLastError();
}
