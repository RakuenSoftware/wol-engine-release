using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.Controls;

/// <summary>
/// The shared controls panel: one row for each of the game's actions, with its keyboard and controller bindings.
/// Choosing a binding waits for the next key (or mouse button) or controller button or stick, which takes its place;
/// Escape or a left click elsewhere stops waiting, and Delete, Backspace or a right click clears the binding. Reset restores the project's
/// bindings for every action shown. The game names the actions and their labels and owns the dialog around it;
/// changes are saved as they are made (<see cref="InputBindings"/>).
/// </summary>
public partial class ControlsSettings : VBoxContainer
{
    [Export] public NodePath BindingsPath { get; set; } = new("/root/InputBindings");
    /// <summary>The input actions shown, in order.</summary>
    [Export] public string[] Actions { get; set; } = Array.Empty<string>();
    /// <summary>Each action's label, as the player knows it.</summary>
    [Export] public string[] Labels { get; set; } = Array.Empty<string>();
    [Export] public int KeyboardSlots { get; set; } = 2;
    [Export] public int ControllerSlots { get; set; } = 2;

    private InputBindings _bindings = null!;
    private readonly List<(string Action, InputDevice Device, int Slot, Button Button)> _cells = new();
    private (string Action, InputDevice Device, int Slot, Button Button)? _waiting;
    /// <summary>Whether the dialog around the panel closed on Escape before a binding waited; it does not while one waits.</summary>
    private bool _dialogClosedOnEscape;

    /// <summary>Whether a binding is waiting for its new key or button.</summary>
    public bool Waiting => _waiting != null;

    public override void _Ready()
    {
        _bindings = GetNode<InputBindings>(BindingsPath);
        AddThemeConstantOverride("separation", 8);
        var grid = new GridContainer { Name = "Bindings", Columns = 1 + KeyboardSlots + ControllerSlots, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 4);
        AddChild(grid);
        grid.AddChild(new Label { Text = "Action" });
        for (int i = 0; i < KeyboardSlots; i++) grid.AddChild(new Label { Text = i == 0 ? "Keyboard" : "" });
        for (int i = 0; i < ControllerSlots; i++) grid.AddChild(new Label { Text = i == 0 ? "Controller" : "" });
        for (int row = 0; row < Actions.Length; row++)
        {
            string action = Actions[row];
            grid.AddChild(new Label { Text = row < Labels.Length ? Labels[row] : action });
            foreach (var (device, slots) in new[] { (InputDevice.Keyboard, KeyboardSlots), (InputDevice.Controller, ControllerSlots) })
                for (int slot = 0; slot < slots; slot++)
                {
                    var button = new Button { Name = $"{action}_{device}_{slot}", SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, CustomMinimumSize = new Vector2(120, 0) };
                    var cell = (action, device, slot, button);
                    button.Pressed += () => Wait(cell);
                    button.GuiInput += input =>
                    {
                        if (_waiting != null) return;
                        bool clear = input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }
                            || input is InputEventKey { Pressed: true, Echo: false } key && key.PhysicalKeycode is Key.Delete or Key.Backspace;
                        if (!clear) return;
                        _bindings.Clear(cell.action, cell.device, cell.slot);
                        button.AcceptEvent();
                    };
                    _cells.Add(cell);
                    grid.AddChild(button);
                }
        }
        var reset = new Button { Name = "Reset", Text = "Reset controls to defaults", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        reset.Pressed += () => { Stop(); _bindings.Reset(Actions); };
        AddChild(reset);
        AddChild(new Label
        {
            Text = "Choose a binding, then press the new key or button. Escape or a click elsewhere cancels; Delete, Backspace or a right click clears a binding.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });
        _bindings.Changed += Refresh;
        Refresh();
    }

    public override void _ExitTree()
    {
        if (IsInstanceValid(_bindings)) _bindings.Changed -= Refresh;
    }

    /// <summary>Shows each binding's current name.</summary>
    public void Refresh()
    {
        foreach (var (action, device, slot, button) in _cells)
        {
            if (_waiting is { } waiting && waiting.Button == button) continue;
            var bindings = _bindings.Bindings(action, device);
            button.Text = slot < bindings.Count ? InputBindings.Describe(bindings[slot]) : "—";
        }
    }

    private void Wait((string Action, InputDevice Device, int Slot, Button Button) cell)
    {
        Stop();
        _waiting = cell;
        // Escape, or the controller's cancel, is the binding's, not the dialog's, while it waits.
        if (GetWindow() is AcceptDialog dialog) { _dialogClosedOnEscape = dialog.DialogCloseOnEscape; dialog.DialogCloseOnEscape = false; }
        cell.Button.Text = cell.Device == InputDevice.Keyboard ? "Press a key…" : "Press a button…";
    }

    private void Stop()
    {
        if (_waiting != null && GetWindow() is AcceptDialog dialog) dialog.DialogCloseOnEscape = _dialogClosedOnEscape;
        _waiting = null;
        Refresh();
    }

    /// <summary>While a binding waits, the next press of its device is taken for it, before anything else sees it.</summary>
    public override void _Input(InputEvent input)
    {
        if (_waiting is not { } waiting) return;
        if (input is InputEventKey { Pressed: true, Echo: false } key && key.PhysicalKeycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            Stop();
            return;
        }
        // A left click elsewhere stops waiting and goes on to what it clicked.
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) { Stop(); return; }
        bool taken = input switch
        {
            InputEventKey { Pressed: true, Echo: false } => waiting.Device == InputDevice.Keyboard,
            InputEventMouseButton { Pressed: true } mouse => waiting.Device == InputDevice.Keyboard && mouse.ButtonIndex is not (MouseButton.Left or MouseButton.WheelUp or MouseButton.WheelDown),
            InputEventJoypadButton { Pressed: true } => waiting.Device == InputDevice.Controller,
            InputEventJoypadMotion motion => waiting.Device == InputDevice.Controller && Math.Abs(motion.AxisValue) >= 0.6f,
            _ => false,
        };
        // Whatever the device, nothing else acts on input while a binding waits.
        if (input is InputEventKey or InputEventMouseButton or InputEventJoypadButton or InputEventJoypadMotion) GetViewport().SetInputAsHandled();
        if (!taken) return;
        Stop();
        _bindings.Bind(waiting.Action, waiting.Slot, input, Actions);
        waiting.Button.GrabFocus();
        Refresh();
    }
}
