using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.Controls;

/// <summary>Which kind of device a binding belongs to: keys (and mouse buttons), or a controller's buttons and sticks.</summary>
public enum InputDevice { Keyboard, Controller }

/// <summary>
/// The player's control bindings: the game's input actions as its project defines them, with whatever the player has
/// rebound laid over them and kept in the shared preferences file (section "input", one entry per changed action).
/// Registered by each game as the <c>InputBindings</c> autoload, so the saved bindings are in force from the start;
/// <see cref="ControlsSettings"/> is the panel that changes them.
/// </summary>
public partial class InputBindings : Node
{
    private const string Section = "input";

    /// <summary>The preferences file, shared with the display settings; checks set their own before the node is added.</summary>
    public string Preferences { get; set; } = Display.DisplaySettings.Preferences;

    /// <summary>Raised after any binding changes.</summary>
    public event Action? Changed;

    /// <summary>Each action's events as the project defines them, before the player's changes.</summary>
    private readonly Dictionary<string, List<string>> _defaults = new(StringComparer.Ordinal);

    public override void _Ready()
    {
        foreach (var action in InputMap.GetActions())
        {
            var codes = new List<string>();
            foreach (var input in InputMap.ActionGetEvents(action)) if (Encode(input) is { } code) codes.Add(code);
            _defaults[action] = codes;
        }
        using var config = new ConfigFile();
        if (config.Load(Preferences) != Error.Ok || !config.HasSection(Section)) return;
        foreach (string action in config.GetSectionKeys(Section))
            if (InputMap.HasAction(action)) Apply(action, config.GetValue(Section, action).AsStringArray());
    }

    /// <summary>An action's bindings on one kind of device, in order.</summary>
    public List<InputEvent> Bindings(string action, InputDevice device)
    {
        var list = new List<InputEvent>();
        if (!InputMap.HasAction(action)) return list;
        foreach (var input in InputMap.ActionGetEvents(action)) if (DeviceOf(input) == device) list.Add(input);
        return list;
    }

    /// <summary>
    /// Binds <paramref name="input"/> to <paramref name="action"/> in the <paramref name="slot"/>th place for its device
    /// (past the last, it is added). The same key or button is taken from the other actions of <paramref name="group"/>,
    /// so that one press never means two of them.
    /// </summary>
    public void Bind(string action, int slot, InputEvent input, IEnumerable<string> group)
    {
        if (!InputMap.HasAction(action) || DeviceOf(input) is not { } device || Encode(input) is not { } code) return;
        foreach (string other in group)
        {
            if (other == action || !InputMap.HasAction(other)) continue;
            var codes = Codes(other);
            if (codes.Remove(code)) Apply(other, codes.ToArray());
        }
        var mine = Codes(action);
        mine.Remove(code);
        int place = 0;
        for (int i = 0; i < mine.Count; i++)
        {
            if (DeviceOf(Decode(mine[i])!) != device) continue;
            if (place++ == slot) { mine[i] = code; code = ""; break; }
        }
        if (code.Length > 0) mine.Add(code);
        Apply(action, mine.ToArray());
        Save();
    }

    /// <summary>Removes the <paramref name="slot"/>th binding of <paramref name="device"/> from <paramref name="action"/>.</summary>
    public void Clear(string action, InputDevice device, int slot)
    {
        if (!InputMap.HasAction(action)) return;
        var codes = Codes(action);
        int place = 0;
        for (int i = 0; i < codes.Count; i++)
        {
            if (DeviceOf(Decode(codes[i])!) != device) continue;
            if (place++ == slot) { codes.RemoveAt(i); Apply(action, codes.ToArray()); Save(); return; }
        }
    }

    /// <summary>Puts <paramref name="actions"/> back to the project's bindings.</summary>
    public void Reset(IEnumerable<string> actions)
    {
        foreach (string action in actions)
            if (_defaults.TryGetValue(action, out var codes) && InputMap.HasAction(action)) Apply(action, codes.ToArray());
        Save();
    }

    private List<string> Codes(string action)
    {
        var codes = new List<string>();
        foreach (var input in InputMap.ActionGetEvents(action)) if (Encode(input) is { } code) codes.Add(code);
        return codes;
    }

    private void Apply(string action, string[] codes)
    {
        InputMap.ActionEraseEvents(action);
        foreach (string code in codes) if (Decode(code) is { } input) InputMap.ActionAddEvent(action, input);
        Changed?.Invoke();
    }

    /// <summary>Writes the actions that differ from the project's bindings; the others are left out, and follow the project.</summary>
    private void Save()
    {
        using var config = new ConfigFile();
        config.Load(Preferences);
        if (config.HasSection(Section)) config.EraseSection(Section);
        foreach (var (action, defaults) in _defaults)
        {
            if (!InputMap.HasAction(action)) continue;
            var codes = Codes(action);
            if (codes.Count != defaults.Count || !codes.TrueForAll(defaults.Contains)) config.SetValue(Section, action, codes.ToArray());
        }
        var result = config.Save(Preferences);
        if (result != Error.Ok) GD.PushWarning("Could not save the control bindings: " + result);
    }

    /// <summary>
    /// Sends normalized weak/strong motor strengths to connected controllers. Game-specific envelopes and
    /// timing remain with the game; only the host's device operations are owned here. Zero stops both motors.
    /// </summary>
    public static void SetVibration(float weak, float strong)
    {
        foreach (int pad in Input.GetConnectedJoypads())
        {
            if (weak == 0 && strong == 0) Input.StopJoyVibration(pad);
            else Input.StartJoyVibration(pad, weak, strong, 0);
        }
    }

    /// <summary>The device an event belongs to, or null for events that are not bindings.</summary>
    public static InputDevice? DeviceOf(InputEvent input) => input switch
    {
        InputEventKey or InputEventMouseButton => InputDevice.Keyboard,
        InputEventJoypadButton or InputEventJoypadMotion => InputDevice.Controller,
        _ => null,
    };

    /// <summary>
    /// A binding as the preferences keep it: <c>key:</c> and its physical key code, <c>mouse:</c> and its button,
    /// <c>button:</c> and a controller button, or <c>axis:</c>, a controller axis and its direction (-1 or 1).
    /// </summary>
    public static string? Encode(InputEvent input) => input switch
    {
        InputEventKey key => $"key:{(long)(key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode)}",
        InputEventMouseButton mouse => $"mouse:{(int)mouse.ButtonIndex}",
        InputEventJoypadButton button => $"button:{(int)button.ButtonIndex}",
        InputEventJoypadMotion motion when Math.Abs(motion.AxisValue) > 0 => $"axis:{(int)motion.Axis}:{Math.Sign(motion.AxisValue)}",
        _ => null,
    };

    public static InputEvent? Decode(string code)
    {
        var parts = code.Split(':');
        if (parts.Length < 2 || !long.TryParse(parts[1], out long value)) return null;
        return parts[0] switch
        {
            "key" => new InputEventKey { PhysicalKeycode = (Key)value },
            "mouse" => new InputEventMouseButton { ButtonIndex = (MouseButton)value },
            "button" => new InputEventJoypadButton { ButtonIndex = (JoyButton)value, Device = -1 },
            "axis" when parts.Length == 3 && int.TryParse(parts[2], out int sign) && sign != 0 => new InputEventJoypadMotion { Axis = (JoyAxis)value, AxisValue = Math.Sign(sign), Device = -1 },
            _ => null,
        };
    }

    private static readonly string[] ButtonNames =
    {
        "A / Cross", "B / Circle", "X / Square", "Y / Triangle", "Back / Select", "Guide / PS", "Start", "Left stick press",
        "Right stick press", "LB / L1", "RB / R1", "D-pad up", "D-pad down", "D-pad left", "D-pad right", "Share / Mic",
    };

    private static readonly string[] AxisNames = { "Left stick", "Left stick", "Right stick", "Right stick", "LT / L2", "RT / R2" };

    /// <summary>A binding's name as the panel shows it.</summary>
    public static string Describe(InputEvent input)
    {
        switch (input)
        {
            case InputEventKey key:
            {
                var physical = key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;
                var shown = DisplayServer.GetName() == "headless" ? physical : DisplayServer.KeyboardGetKeycodeFromPhysical(physical);
                return OS.GetKeycodeString(shown == Key.None ? physical : shown);
            }
            case InputEventMouseButton mouse: return $"Mouse {(int)mouse.ButtonIndex}";
            case InputEventJoypadButton button:
                return (int)button.ButtonIndex < ButtonNames.Length ? ButtonNames[(int)button.ButtonIndex] : $"Button {(int)button.ButtonIndex}";
            case InputEventJoypadMotion motion:
            {
                int axis = (int)motion.Axis;
                string name = axis < AxisNames.Length ? AxisNames[axis] : $"Axis {axis}";
                if (axis >= 4 && axis < AxisNames.Length) return name;
                string direction = axis % 2 == 0 ? motion.AxisValue < 0 ? "left" : "right" : motion.AxisValue < 0 ? "up" : "down";
                return $"{name} {direction}";
            }
            default: return input.AsText();
        }
    }
}
