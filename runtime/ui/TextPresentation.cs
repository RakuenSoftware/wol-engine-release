using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.UI;

public readonly record struct TextOrigin(Node3D Observer, Node Space, Vector3 Point, double Reach);

/// <summary>One live window, its native controls, and the input/source lifetime it owns.</summary>
public sealed class TextWindow(string id, Control frame)
{
    public string Id { get; } = id;
    public Control Frame { get; } = frame;
    public Label? Label;
    public Control? Payload;
    public bool RetainEmpty, Blocking;
    public Action? Cancel;
    public TextOrigin? Source;
    internal Control? PreviousFocus, Overlay;
}

// Consumers supply content and controls; this owner retains presentation lifetime.
public partial class TextPresentation : Control
{
    [Signal] public delegate void TextSourceLeftEventHandler();
    public const int PresentationLayer = 20;
    public readonly Dictionary<string, Control> Windows = new();
    public Control? Modal;
    public TextOrigin? TextSource;
    protected readonly List<TextWindow> Presentations = new();
    public int PresentationCount => Presentations.Count;
    public Color ScrimColor = new(0, 0, 0, .64f);

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); MouseFilter = MouseFilterEnum.Ignore;
    }
    public void Present(TextWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (Presentations.Contains(window)) throw new InvalidOperationException("A live text window already belongs to this presentation stack.");
        var frame = window.Frame; window.PreviousFocus = GetViewport().GuiGetFocusOwner(); window.Source ??= TextSource;
        frame.ZIndex = PresentationLayer;
        if (window.Blocking)
        {
            var blocker = new Control { ZIndex = PresentationLayer, Name = "ModalOverlay", MouseFilter = MouseFilterEnum.Stop };
            blocker.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(blocker);
            var scrim = new ColorRect { Color = ScrimColor }; scrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); blocker.AddChild(scrim);
            window.Overlay = blocker;
        }
        Presentations.Add(window); ResizeFrames(false); Callable.From(() => FocusFirst(frame)).CallDeferred();
    }
    public virtual void ClearWindows(bool preserveText = false)
    {
        if (!preserveText) Presentations.Clear();
        foreach (var child in GetChildren())
        {
            bool retained = false;
            if (preserveText) foreach (var window in Presentations)
                if (window.Frame == child || window.Overlay == child) { retained = true; break; }
            if (retained) continue;
            RemoveChild(child); child.QueueFree();
        }
        Windows.Clear(); Modal = null; ResizeFrames(false);
    }
    public void DismissText(int index = -1)
    {
        if (Presentations.Count == 0) return;
        if (index < 0) index = Presentations.Count - 1;
        bool wasTop = index == Presentations.Count - 1;
        var window = Presentations[index]; Presentations.RemoveAt(index);
        var frame = window.Frame; frame.Visible = false;
        if (Windows.GetValueOrDefault(window.Id) == frame) Windows.Remove(window.Id);
        if (window.Overlay != null) { window.Overlay.Visible = false; window.Overlay.QueueFree(); window.Overlay = null; }
        bool retainEmpty = window.RetainEmpty;
        if (retainEmpty) foreach (var older in Presentations) if (older.Id == window.Id) { retainEmpty = false; break; }
        if (retainEmpty)
        {
            if (window.Label != null) window.Label.Text = "";
            window.Source = null;
            if (IsInstanceValid(window.Payload)) { window.Payload!.GetParent().RemoveChild(window.Payload); window.Payload.QueueFree(); window.Payload = null; }
            Windows[window.Id] = frame;
        }
        else { RemoveChild(frame); frame.QueueFree(); }
        ResizeFrames(false);
        if (wasTop)
        {
            var focus = window.PreviousFocus;
            if (IsInstanceValid(focus) && focus!.IsVisibleInTree() && (Presentations.Count == 0 || Presentations[^1].Frame.IsAncestorOf(focus))) focus.GrabFocus();
            else if (Presentations.Count > 0) { var top = Presentations[^1].Frame; Callable.From(() => FocusFirst(top)).CallDeferred(); }
        }
    }
    public override void _Process(double delta)
    {
        for (int index = Presentations.Count - 1; index >= 0; index--)
        {
            var window = Presentations[index]; if (window.Source is not { } source) continue;
            bool outside = !IsInstanceValid(source.Observer) || !source.Observer.IsInsideTree();
            if (!outside) outside = !IsInstanceValid(source.Space) || source.Observer.GetParent() != source.Space || source.Observer.Position.DistanceTo(source.Point) >= source.Reach;
            if (!outside) continue;
            bool blocking = window.Overlay != null; DismissText(index);
            if (blocking) EmitSignal(SignalName.TextSourceLeft);
            index = Math.Min(index, Presentations.Count);
        }
    }
    protected virtual void ResizeFrames(bool prepareDismissal = true)
    {
        Modal = null;
        for (int index = 0; index < Presentations.Count; index++)
        {
            var window = Presentations[index]; Windows[window.Id] = window.Frame;
            bool top = index == Presentations.Count - 1; window.Frame.Visible = top;
            if (window.Overlay != null) { Modal = window.Overlay; Modal.Visible = top; }
        }
        if (Presentations.Count > 0) MoveChild(Presentations[^1].Frame, GetChildCount() - 1);
    }
    public void FocusFirst(string id) { if (Windows.TryGetValue(id, out var frame)) FocusFirst(frame); }
    public void FocusFirst(Node owner)
    {
        if (!IsInsideTree() || !IsInstanceValid(owner) || !owner.IsInsideTree()) return;
        foreach (var node in owner.GetChildren())
        {
            if (node is BaseButton button && !button.Disabled && button.IsVisibleInTree()) { button.GrabFocus(); return; }
            if (node is LineEdit line && line.IsVisibleInTree()) { line.GrabFocus(); return; }
            FocusFirst(node);
            if (!IsInsideTree() || !IsInstanceValid(owner) || !owner.IsInsideTree()) return;
            var focused = GetViewport().GuiGetFocusOwner(); if (focused != null && owner.IsAncestorOf(focused)) return;
        }
    }
    public override void _Input(InputEvent ev)
    {
        if (Presentations.Count == 0 || !ev.IsActionPressed("ui_cancel")) return;
        var window = Presentations[^1]; window.Cancel?.Invoke();
        int remaining = Presentations.IndexOf(window); if (remaining >= 0) DismissText(remaining);
        GetViewport().SetInputAsHandled();
    }
}
