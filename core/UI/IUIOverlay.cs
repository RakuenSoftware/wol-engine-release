// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Imaging;

namespace Wol.Engine.UI;

/// <summary>One interactive button inside a declarative <see cref="UIPanelDocument"/>.</summary>
public readonly record struct UIPanelButton(string Id, string Label, bool Disabled = false, bool Focused = false);

/// <summary>Declarative, backend-free modal panel document for combat HUDs, minigames, and game menus.</summary>
public sealed record UIPanelDocument(
    string Title,
    string Body,
    string Status,
    IReadOnlyList<UIPanelButton> Buttons,
    Rgba32 BackdropTint,
    float MinWidth = 540f);

/// <summary>
/// Backend-free modal UI overlay contract: portable gameplay libraries present declarative
/// <see cref="UIPanelDocument"/> instances and receive typed button action IDs without referencing Godot.
/// </summary>
public interface IUIOverlay
{
    bool Visible { get; set; }
    event Action<string>? ActionPressed;
    void Present(UIPanelDocument document);
    void Hide();
}
