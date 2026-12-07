// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Engine.Display;

/// <summary>
/// Backend-free presenter for a PlayStation 1 2D GPU transfer-buffer frame (e.g. 320×224 × N 5-bit background levels).
/// Portable gameplay code renders into a software PS1 GPU canvas and submits its RGBA8 transfer buffer here.
/// </summary>
public interface IPs1ScreenHost
{
    bool Visible { get; set; }
    void Present(int width, int height, int levels, ReadOnlySpan<byte> pixels);
    void Clear();
}
