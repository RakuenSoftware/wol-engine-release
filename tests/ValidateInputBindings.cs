using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Controls;

namespace Wol.Engine.Validation;

/// <summary>
/// Control rebinding: a binding moves between actions of a group, is kept in the preferences and in force for the next
/// run, clears, resets to the project's, and the panel takes the next press for a waiting binding (Escape cancelling).
/// Uses its own preferences file and actions, never the player's.
/// </summary>
public partial class ValidateInputBindings : Node
{
    private const string File = "user://validate_input_bindings.cfg";

    public override async void _Ready()
    {
        var failures = new List<string>();
        void Expect(bool condition, string what) { if (!condition) failures.Add(what); }
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (Godot.FileAccess.FileExists(File)) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(File));
            string[] actions = { "check_a", "check_b" };
            void Define()
            {
                foreach (string action in actions) { if (InputMap.HasAction(action)) InputMap.EraseAction(action); InputMap.AddAction(action); }
                InputMap.ActionAddEvent("check_a", new InputEventKey { PhysicalKeycode = Key.A });
                InputMap.ActionAddEvent("check_a", new InputEventJoypadButton { ButtonIndex = JoyButton.A });
                InputMap.ActionAddEvent("check_b", new InputEventKey { PhysicalKeycode = Key.B });
            }
            string Keys(InputBindings b, string action, InputDevice device) => string.Join(",", b.Bindings(action, device).ConvertAll(e => InputBindings.Encode(e)));
            Define();
            var bindings = new InputBindings { Name = "InputBindings", Preferences = File };
            GetTree().Root.AddChild(bindings);

            // B moves to check_a's first key, and leaves check_b.
            bindings.Bind("check_a", 0, new InputEventKey { PhysicalKeycode = Key.B, Keycode = Key.B, Pressed = true }, actions);
            Expect(Keys(bindings, "check_a", InputDevice.Keyboard) == $"key:{(long)Key.B}", "B did not take check_a's first key: " + Keys(bindings, "check_a", InputDevice.Keyboard));
            Expect(Keys(bindings, "check_b", InputDevice.Keyboard) == "", "B stayed on check_b");
            Expect(Keys(bindings, "check_a", InputDevice.Controller) == $"button:{(int)JoyButton.A}", "the controller binding changed with the key");
            // A stick direction as a second controller binding.
            bindings.Bind("check_a", 1, new InputEventJoypadMotion { Axis = JoyAxis.LeftY, AxisValue = -0.8f }, actions);
            Expect(Keys(bindings, "check_a", InputDevice.Controller) == $"button:{(int)JoyButton.A},axis:{(int)JoyAxis.LeftY}:-1", "the stick did not bind: " + Keys(bindings, "check_a", InputDevice.Controller));
            Expect(InputBindings.Describe(new InputEventJoypadMotion { Axis = JoyAxis.LeftY, AxisValue = -1 }) == "Left stick up", "the stick's name");

            // The next run starts from the project's bindings and lays the saved ones over them.
            bindings.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Define();
            var next = new InputBindings { Name = "InputBindingsNext", Preferences = File };
            GetTree().Root.AddChild(next);
            Expect(Keys(next, "check_a", InputDevice.Keyboard) == $"key:{(long)Key.B}" && Keys(next, "check_b", InputDevice.Keyboard) == "", "the saved bindings were not in force for the next run");

            next.Clear("check_a", InputDevice.Controller, 0);
            Expect(Keys(next, "check_a", InputDevice.Controller) == $"axis:{(int)JoyAxis.LeftY}:-1", "Clear did not remove the first controller binding");

            // The panel: a waiting binding takes the next key; Escape cancels.
            var panel = new ControlsSettings { Actions = actions, Labels = new[] { "Check A", "Check B" }, BindingsPath = next.GetPath() };
            GetTree().Root.AddChild(panel);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var cell = panel.GetNode<Button>("Bindings/check_b_Keyboard_0");
            cell.EmitSignal(BaseButton.SignalName.Pressed);
            Expect(panel.Waiting && cell.Text == "Press a key…", "choosing a binding did not wait for a key");
            GetViewport().PushInput(new InputEventKey { PhysicalKeycode = Key.Escape, Keycode = Key.Escape, Pressed = true });
            Expect(!panel.Waiting && Keys(next, "check_b", InputDevice.Keyboard) == "", "Escape did not cancel, or was bound");
            cell.EmitSignal(BaseButton.SignalName.Pressed);
            GetViewport().PushInput(new InputEventJoypadButton { ButtonIndex = JoyButton.B, Pressed = true });
            Expect(panel.Waiting, "a controller button was taken for a keyboard binding");
            GetViewport().PushInput(new InputEventKey { PhysicalKeycode = Key.C, Keycode = Key.C, Pressed = true });
            Expect(!panel.Waiting && Keys(next, "check_b", InputDevice.Keyboard) == $"key:{(long)Key.C}", "the panel did not bind C: " + Keys(next, "check_b", InputDevice.Keyboard));
            Expect(cell.Text == InputBindings.Describe(new InputEventKey { PhysicalKeycode = Key.C }), "the panel did not show the new key: " + cell.Text);

            // In a dialog, Escape while a binding waits cancels the binding and leaves the dialog open.
            panel.GetParent().RemoveChild(panel);
            var dialog = new AcceptDialog { Title = "Controls" };
            GetTree().Root.AddChild(dialog);
            dialog.AddChild(panel);
            dialog.PopupCentered(new Vector2I(800, 400));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            cell.EmitSignal(BaseButton.SignalName.Pressed);
            var escapeKey = new InputEventKey { PhysicalKeycode = Key.Escape, Keycode = Key.Escape, Pressed = true };
            // Sent as the window system sends it, through the root to the focused dialog.
            GetTree().Root.PushInput(escapeKey);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Expect(dialog.Visible && !panel.Waiting && dialog.DialogCloseOnEscape, "Escape while waiting closed the dialog, or did not cancel the binding");
            // With nothing waiting, the same Escape closes it: the route above reached the dialog.
            GetTree().Root.PushInput(new InputEventKey { PhysicalKeycode = Key.Escape, Keycode = Key.Escape, Pressed = true });
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Expect(!dialog.Visible, "Escape did not reach the dialog, so the check above proves nothing");

            // Reset puts the project's bindings back, and the preferences forget the changes.
            panel.GetNode<Button>("Reset").EmitSignal(BaseButton.SignalName.Pressed);
            Expect(Keys(next, "check_a", InputDevice.Keyboard) == $"key:{(long)Key.A}" && Keys(next, "check_b", InputDevice.Keyboard) == $"key:{(long)Key.B}"
                && Keys(next, "check_a", InputDevice.Controller) == $"button:{(int)JoyButton.A}", "Reset did not restore the project's bindings");
            using var config = new ConfigFile();
            Expect(config.Load(File) == Error.Ok && !config.HasSection("input"), "Reset left changed bindings in the preferences");
        }
        catch (Exception error) { failures.Add(error.ToString()); }
        if (Godot.FileAccess.FileExists(File)) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(File));
        GD.Print(failures.Count == 0 ? "INPUT_BINDINGS_OK" : "INPUT_BINDINGS_FAILED: " + string.Join("; ", failures));
        GetTree().Quit(failures.Count == 0 ? 0 : 1);
    }
}
