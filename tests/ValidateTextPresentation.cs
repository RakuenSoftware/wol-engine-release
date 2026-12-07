using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.UI;

namespace Wol.Engine.Validation;

public partial class ValidateTextPresentation : Node
{
    public override async void _Ready()
    {
        try
        {
            var tree = GetTree();
            var root = tree.Root;
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            var host = new TextPresentation();
            root.AddChild(host);
            var other = new TextPresentation();
            root.AddChild(other);
            var failures = new List<string>();
            var space = new Node3D();
            root.AddChild(space);
            var observer = new Node3D();
            space.AddChild(observer);
            var frames = new List<Control>();
            foreach (string caption in new[] { "First", "Second", "Second" })
            {
                var frame = new Control();
                host.AddChild(frame);
                frames.Add(frame);
                var label = new Label { Text = caption };
                frame.AddChild(label);
                var close = new Button { Text = "Close" };
                close.Pressed += () => host.DismissText();
                frame.AddChild(close);
                host.Present(new("notice", frame) { Label = label, RetainEmpty = true });
            }
            host.ClearWindows(true);
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!frames[2].Visible || frames[1].Visible || frames[0].Visible || host.PresentationCount != 3)
                failures.Add(
                    "Newest presentation must own visibility and survive consumer UI rebuilding"
                );
            frames[2].GetChild<Button>(1).EmitSignal(BaseButton.SignalName.Pressed);
            if (host.Windows["notice"] != frames[1] || !frames[1].Visible || frames[0].Visible)
                failures.Add("Close must reveal exactly one older entry");
            var escape = new InputEventAction { Action = "ui_cancel", Pressed = true };
            host._Input(escape);
            if (host.Windows["notice"] != frames[0] || !frames[0].Visible)
                failures.Add("Cancel must reveal the next older entry");
            host.DismissText();
            if (frames[0].Visible || frames[0].GetChild<Label>(0).Text != "" || host.PresentationCount != 0)
                failures.Add("Consumer-requested empty view retention must clear its label");
            host.ClearWindows();
            var independent = new Control();
            other.AddChild(independent);
            other.Present(new("independent", independent));
            int cancelled = 0, left = 0;
            host.TextSourceLeft += () => left++;
            foreach (var point in new[] { Vector3.Zero, new Vector3(2, 0, 0) })
            {
                var frame = new Control();
                host.AddChild(frame);
                var close = new Button { Text = "Close" };
                frame.AddChild(close);
                host.TextSource = new TextOrigin(observer, space, point, 3);
                host.Present(new("local", frame));
            }
            host.TextSource = null;
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            var focused = host.Windows["local"].GetChild<Control>(0);
            focused.GrabFocus();
            observer.Position = new Vector3(4, 0, 0);
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (
                host.PresentationCount != 1
                || !host.Windows["local"].Visible
                || root.GuiGetFocusOwner() != focused
            )
                failures.Add(
                    "Covered text must expire independently without stealing visible focus"
                );
            host.DismissText();
            if (host.PresentationCount != 0 || !other.Windows["independent"].Visible)
                failures.Add(
                    "Closing current text must not revive expired text or alter another consumer"
                );
            observer.Position = Vector3.Zero;
            var dialogue = new Control();
            host.AddChild(dialogue);
            host.TextSource = new TextOrigin(observer, space, Vector3.Zero, 3);
            host.Present(new("dialogue", dialogue) { Blocking = true, Cancel = () => cancelled++ });
            host.TextSource = null;
            var global = new Control();
            host.AddChild(global);
            host.Present(new("global", global));
            if (dialogue.Visible || !global.Visible || host.Modal == null)
                failures.Add(
                    "Newest nonblocking text must cover dialogue while retaining its pending input ownership"
                );
            observer.Position = new Vector3(3, 0, 0);
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (
                host.Modal != null
                || host.Windows.ContainsKey("dialogue")
                || cancelled != 0
                || left != 1
                || !global.Visible
            )
                failures.Add(
                    "Hidden dialogue must expire at its boundary without executing cancellation or closing global text"
                );
            observer.Position = Vector3.Zero;
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (host.Windows.ContainsKey("dialogue"))
                failures.Add("Reentering source range must not resurrect expired text");
            host.DismissText();
            foreach (var point in new[] { Vector3.Zero, new Vector3(2, 0, 0) })
            {
                var frame = new Control();
                host.AddChild(frame);
                host.Present(new("local", frame) { Source = new TextOrigin(observer, space, point, 3) });
            }
            observer.Position = new Vector3(-2, 0, 0);
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (host.PresentationCount != 1 || !host.Windows["local"].Visible)
                failures.Add("Expiring newest text must reveal the still-valid older source");
            for (int warm = 0; warm < 64; warm++) host._Process(1d / 60);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 4096; tick++) host._Process(1d / 60);
            long sourceBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (sourceBytes != 0) failures.Add("Text-source lifetime checks allocate managed state: " + sourceBytes);
            GD.Print("ENGINE_TYPED_TEXT_SOURCE_PASS ticks=4096 runtime_bytes=", sourceBytes, " native_observer=1 no_metadata_bags=1");
            observer.Free();
            for (int tick = 0; tick < 3; tick++)
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (host.PresentationCount != 0)
                failures.Add("Removing an observer must expire its remaining text");
            host.ClearWindows();
            other.ClearWindows();
            var selfClosing = new Control(); host.AddChild(selfClosing);
            int closed = 0;
            host.Present(new("self", selfClosing) { Cancel = () => { closed++; host.DismissText(); } });
            host._Input(escape);
            if (closed != 1 || host.PresentationCount != 0) failures.Add("A self-closing cancel callback was dismissed twice.");
            var expired = new Control(); host.AddChild(expired);
            host.Present(new("expired", expired) { Blocking = true, Source = new TextOrigin(observer, space, Vector3.Zero, 3) });
            var covered = new Control(); host.AddChild(covered); host.Present(new("covered", covered));
            host.TextSourceLeft += () => host.ClearWindows(); host._Process(1d / 60);
            if (host.PresentationCount != 0) failures.Add("Source retirement did not permit consumer teardown during its notification.");
            if (host.Windows.Count != 0 || host.Modal != null || other.Windows.Count != 0)
                failures.Add("Explicit consumer teardown must clear all pending views");
            if (failures.Count == 0)
                GD.Print(
                    "ENGINE_TEXT_PRESENTATION_OK: independent consumers, native controls, LIFO order, close/cancel, UI rebuilding, hidden expiry, boundary/reentry and observer removal"
                );
            else
                GD.PushError("ENGINE_TEXT_PRESENTATION_FAILED: " + string.Join("; ", failures));
            host.QueueFree();
            other.QueueFree();
            space.QueueFree();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            tree.Quit(failures.Count == 0 ? 0 : 1);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
