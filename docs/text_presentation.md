# Text presentation

`runtime/ui/TextPresentation.cs` is the shared `Control` base for text hosts.
Games own prose, controls, fonts, themes, window layout, item rendering and
interaction rules. The engine owns the pending presentation stack, modal
blocking, focus, cancellation and source lifetime. It loads no game resources
and requires no game autoloads.

After parenting and populating a frame under the host, call `Present(entry)`:

```csharp
host.Present(new Godot.Collections.Dictionary
{
    ["id"] = "conversation",
    ["frame"] = conversationFrame,
    ["blocking"] = true,
    ["cancel"] = closeConversation,
    ["source"] = new Godot.Collections.Dictionary
    {
        ["observer"] = player,
        ["space"] = player.GetParent(),
        ["point"] = interactionPosition,
        ["reach"] = interactionRange,
    },
});
```

`id` identifies the consumer's view; repeated IDs are supported. The newest
frame is visible and actionable. `Windows[id]` refers to the newest pending
frame with that ID. `DismissText()` removes exactly the newest entry and
reveals the next valid one. Escape invokes the current entry's optional
`cancel` callback and removes that entry if the callback did not already do
so. A buried modal retains input ownership through `Modal` until it closes or
expires. Consumers gate their world input on that property.

`source` is optional. When omitted, presentation snapshots the host's
`TextSource`, allowing a game to scope an entire interaction once. An explicit
empty dictionary denotes global text. `observer` is a `Node3D`; `space` is its
parent; `point` is a `Vector3` in that parent's coordinates; `reach` is the
exclusive distance limit. Each entry expires independently, including while
covered, at the boundary, when its observer leaves that space or when the
observer is removed. Expiry never invokes a cancel/confirmation action.
`TextSourceLeft` signals expiry of a blocking entry, allowing a game to
release its own camera or interaction state. Returning to the source does not
reopen expired text.

`ClearWindows(true)` retains pending text frames/blockers during a consumer UI
rebuild. `ClearWindows()` performs explicit teardown. A consumer can request
`retain_empty: true`, optionally with a `label: Label` and `payload: Control`:
when the final entry with that ID closes, its hidden frame remains registered,
the label is cleared and the payload is retired. This supports layout anchors
without coupling the engine to item controls or game-specific window names.

The base's `ResizeFrames` reconciles layers and registered views. A renderer
may override it, calling `base.ResizeFrames(prepareDismissal)` before its
own layout. `FocusFirst` traverses native controls, preserves detached-node
safety and restores the previous live focus when a top entry closes.

Run the standalone contract in the engine's local validation host:

```sh
godot-dotnet --headless --path . res://tests/validate_text_presentation.tscn
```

It uses native Godot controls and two independent consumers, with no X checkout,
game theme, item classes, campaign or autoload dependency. Game integration
checks remain with their consumer.
