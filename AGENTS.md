<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# Repository ownership

- `wol-engine-release` owns the public **v1** open-source (`AGPL-3.0-only`) shared engine consumed by console and classic game ports (Vagrant, Xenogears, SaGa, Wild Arms, Wild Arms 3, EarthBound, and future ports): reusable runtime mechanisms, portable core (`WolEngine.Core`), console-specific portable assemblies (`WolEngine.PS1`, `WolEngine.PS2`, `WolEngine.SNES`), native GDExtension (`display_modes`, PS1/PS2 audio sandboxes, PS2 GS layout, STR/XA playback), shared schemas, validation, and SDK builds.
- Consuming port repositories own their title-specific rules, retail content decoders, data, application flow, scenes, content, runtime assets, game save migrations, and game validation. Do not add game-specific application code or retail assets to the shared engine.

# Runtime language

- Runtime implementation is C# on Godot 4.7.2 .NET; native C++ GDExtensions remain native. Do not add GDScript runtime implementations, shims or duplicate language paths. Binary SDK consumers reference the compiled WolEngine assembly and vendor matching native libraries and resource stubs; source consumers remain supported by the engine project.

# Local launches and testing

- Run the engine in the foreground only when the user explicitly requests a foreground launch. Unrequested game/test windows must never steal focus from the user's desktop.
- Run logic tests with `--headless`. Run rendering, exploratory and UI tests on an isolated virtual display, for example `gamescope --backend headless -w 1280 -h 720 -W 1280 -H 720 -- <test command>`. Do not fall back to the active desktop if isolation is unavailable.

# Prohibition on helpers and divergent behavior

- Do not create helpers or divergent behavior without explicit authorization. Shared behavior has one owning implementation regardless of its consumers.
- Place behavior in the shared base or owning domain type; remove displaced implementations.

# Generated output

- Never commit generated test logs, run reports, state/save dumps, rendered test captures, benchmark output matrices or checkpoint diaries. Keep them in local cache or temporary storage outside the repository and ignore any retained local output directories.
- Commit runnable tests and concise maintained validation instructions. A test fixture must be a deliberate input or independently specified expectation, not a generated run/state dump renamed to evade this rule.

# Runtime state and threading

- Live state, commands, events, results and renderer data use explicit C# types. Dictionary/Variant property bags must not be used for live gameplay state.
- Imported and serialized data are boundary formats. Compile authored field references to typed access; do not use serialized data structures as live gameplay state.
- Game logic, events, field/city/dungeon/world-map state and combat use one authoritative mutable state on the game thread. Update it in place.
- Do not copy the runtime state or event graph on ticks, dispatch, command completion or worker handoffs. Do not introduce snapshot/rollback execution paths.
- Do not add gameplay/event workers. Target a simple single-threaded game and renderer; rendering parallelism requires measured evidence that single-threaded rendering is insufficient.
