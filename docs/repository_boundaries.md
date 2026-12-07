<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# Repository boundaries

`wol-engine-release` is the public **v1** open-source (`AGPL-3.0-only`) engine
repository for console and classic game ports (such as Vagrant, Xenogears, SaGa,
Wild Arms, Wild Arms 3, EarthBound, and future ports).

| Owner | Responsibility |
|---|---|
| `wol-engine-release` (v1, public, AGPL-3.0-only) | Shared Godot 4.7.2 .NET runtime, portable core (`WolEngine.Core`), per-console portable assemblies (`WolEngine.PS1`, `WolEngine.PS2`, `WolEngine.SNES`), native GDExtension (`display_modes`, PS1/PS2 audio sandboxes, PS2 GS layout, STR/XA playback), scene/field/text/display/control/model runtime, SDK packaging, and engine contract tests. |
| Consuming port repositories | Title-specific application, boot flow, autoloads, gameplay rules, asset/disc/cartridge decoders, scenes, catalogs, and game validation. |

Consumers either embed a pinned checkout at `addons/wol_engine` or vendor the
published binary SDK archives from this repository's Releases page. Game-specific
rules and retail content decoders remain in the consuming game rather than
becoming assumptions imposed on every engine consumer.

The standalone engine validation host (`project.godot`) is generated locally by
SCons and ignored by Git. Consumer checkouts contain no nested project so Godot
discovers the shared extension cleanly.

- `runtime/SceneManager.cs` owns scene transitions and renderer-fenced resource retirement.
- `runtime/ui/TextPresentation.cs` owns pending text stacks, modal ownership, dismissal, focus, and spatial expiry.
- `core/Flow/` owns typed event execution, compiled predicates/mutations, source clocks, and presentation receipts.
- `runtime/world/IFieldPresentation.cs` and `FieldScene` own realtime scene presentation.
- Console services (`core/PS1`, `core/PS2`, `core/SNES`) are separate portable assemblies so a game that does not target a console never references it; see [PlayStation discs](playstation_disc.md) and [SNES cartridges](snes_cartridge.md).
- For the complete list of portable interfaces, Godot backend owners, console assemblies, and native `ClassDB` bindings, see the [v1 Interface Reference](v1_interfaces.md).
