# Controls

`runtime/controls/` owns control rebinding for every game on the engine.

Each game keeps its controls as Godot input actions in its own `project.godot`. Those are the defaults. The player's changes are laid over them.

- **`InputBindings`** is registered by the game as the `InputBindings` autoload:

  ```
  InputBindings="*res://addons/wol_engine/runtime/controls/InputBindings.cs"
  ```

  As it starts, it records each action's project events and then applies the saved changes, so they are in force before any scene reads input.
  - **Where changes are saved.** In the shared preferences file `user://settings.cfg`, section `input`, one entry per action that differs from the project. An action put back to the project's events is left out of the file. Each entry is a list of codes:
    - `key:<physical key code>`
    - `mouse:<button>`
    - `button:<controller button>`
    - `axis:<controller axis>:<-1 or 1>`
  - **Bindings.** `Bindings(action, device)` lists an action's keyboard (keys and mouse buttons) or controller (buttons and stick or trigger directions) bindings.
  - **Changing them.**
    - `Bind(action, slot, event, group)` puts an event in an action's slot for that device. The same key or button is taken from the other actions in `group`, so one press never means two of them.
    - `Clear` removes a slot's binding, and `Reset(actions)` restores the project's.

    Every change is saved at once.
- **`ControlsSettings`** is the panel, a `VBoxContainer`. The game places it in its own settings dialog and sets:
  - `Actions`, the actions to show;
  - `Labels`, their labels;
  - optionally `KeyboardSlots` and `ControllerSlots` (two each by default).

  Each action is a row with a button for each slot. Choosing a button waits for the next key or mouse button, or for the next controller button or stick push past 0.6, and binds it, taking it from the panel's other actions.
  - Escape, or a left click elsewhere, stops waiting.
  - While it waits, an enclosing `AcceptDialog` does not close on Escape or the controller's cancel.
  - Delete, Backspace or a right click clears a binding.
  - **Reset controls to defaults** restores every action shown.

  Controller buttons are named by both layouts ("A / Cross", "B / Circle", …).

Xeno and Vagrant use it in their Settings dialogs. `res://tests/validate_input_bindings.tscn` checks these in its own preferences file and actions:

- a binding moving between actions;
- the saved changes taking effect on the next run;
- clearing and resetting;
- the panel taking a press, and Escape cancelling without closing the dialog.
