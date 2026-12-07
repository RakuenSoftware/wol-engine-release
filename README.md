<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# wol-engine (v1 — Public Open-Source Runtime)

One shared Godot 4.7.2 .NET runtime (`AGPL-3.0-only`) for console and classic game ports (Vagrant, Xenogears, SaGa, Wild Arms, Wild Arms 3, EarthBound, and future ports). Games own their application, rules, retail decoders, scenes, content and assets; this repository owns reusable engine behavior. See [Repository boundaries](docs/repository_boundaries.md) and the full [v1 Interface Reference](docs/v1_interfaces.md).

The shared implementation includes the portable core (`core/WolEngine.Core.csproj`), per-console portable assemblies (`WolEngine.PS1`, `WolEngine.PS2`, `WolEngine.SNES`), native GDExtension services (display mode enumeration, PS1/PS2 audio sandboxes, PS2 GS layout, STR/XA playback), scene transition/resource-retirement (`runtime/SceneManager.cs`), realtime field presentation (`runtime/world/FieldScene.cs`), display/HDR/pixel-art scaling (`runtime/display/`), text presentation (`runtime/ui/`), and the shared [event system](docs/event_system.md) (`core/Flow/`). These implementations have one owner. Games call them directly; no copied engine or game-specific facade is required.

## Build and engine checks

Godot **4.7.2 .NET**, the **.NET 10 SDK** (pinned in `global.json`), Python with SCons 4.11.1, and a C++17 toolchain are required. `godot-dotnet` below denotes the .NET editor executable. Initialize the pinned SDK before building:

```sh
git submodule update --init --recursive
python -m SCons platform=linux target=template_release arch=x86_64 precision=single -j4
dotnet build
export GODOT_BIN="$(python -c 'import json; print(json.load(open(".dependencies/godot-api/qualified.json"))["executable"])')"
"$GODOT_BIN" --headless --editor --import --path . --quit
"$GODOT_BIN" --headless --path . res://scripts/godot_interop_contracts.tscn
"$GODOT_BIN" --headless --path . res://scripts/graphics_layout_contracts.tscn
"$GODOT_BIN" --headless --path . res://scripts/engine_contracts.tscn
```

Exercise native audio playback and mixer retirement on an isolated display:

```sh
gamescope --backend headless -w 960 -h 672 -- "$GODOT_BIN" --display-driver x11 --audio-driver Dummy --rendering-method gl_compatibility --path . res://scripts/audio_contracts.tscn
```

The purely headless Dummy run can report unretired playback instances at shutdown.

See [managed interop qualification](docs/godot_interop.md) for the Godot 4.7.2
callback-pinning patch and its SDK regression contract.

Use `platform=windows` on Windows. See [native runtime contracts](docs/native_runtime.md) for toolchain and Web requirements.

## Startup branding

The shared [WoL branding assets](runtime/branding/README.md) provide the startup
splash and window/export icon. They ship in binary SDKs as runtime resources;
consumers point their application and export settings to the shared PNGs.
SConstruct configures the standalone engine host automatically.

## Binary SDK releases

`.github/workflows/build.yml` builds Linux x86_64, Windows x86_64, universal
macOS, Android arm64, and iOS arm64 SDKs directly from this public repository on
GitHub-hosted runners. Pushing a `runtime-<full-commit>` tag or dispatching the
workflow builds, audits, and publishes `wol-engine-<commit>-<target>.zip` and
`.zip.sha256` to GitHub Releases.

The SDK contains precompiled WolEngine Debug/Release DLLs, portable core and
console assemblies (`WolEngine.Core`, `WolEngine.PS1`, `WolEngine.PS2`,
`WolEngine.SNES`), the native library, Godot resource stubs/scenes, matching API
binaries, a qualified build-time editor, licences/notices, and `RUNTIME.json` with
per-file hashes. Each SDK is compiled with its scripts at the stable
`res://addons/wol_engine/runtime/` paths and smoke-tested by a binary-only
consumer. Consumers import `WolEngine.props` and `GodotApi.props`, register the
engine's script assembly before engine autoloads, and vendor runtime
resources/native libraries in their player. They must not ship the SDK's editor.

Source consumers may also embed this repository directly as `addons/wol_engine`.

For a development qualification on a native build host:

```sh
python scripts/package_runtime.py linux-x64 --output dist/sdk
```

The managed DLL contains platform-independent .NET code; native libraries and
the build-time editor must match the host platform. Player exports supply their
platform's self-contained .NET runtime.

## Consume from a game

Embed a pinned checkout as `addons/wol_engine` in the game repository, with its SDK submodule initialized recursively. From the game's root:

```sh
python -m SCons -C addons/wol_engine game_root=../.. platform=linux target=template_release arch=x86_64 precision=single -j4
dotnet build
export GODOT_BIN="$(python -c 'import json; print(json.load(open("addons/wol_engine/.dependencies/godot-api/qualified.json"))["executable"])')"
"$GODOT_BIN" --headless --editor --import --path . --quit
```

Import `addons/wol_engine/GodotApi.props` in the consumer's project file. This
selects the same corrected API for compilation and managed publish output.
The first SCons build generates the matching API from the pinned Godot source
and prepares a private editor; subsequent builds validate and reuse it. Set
`godot_editor=/path/to/original/editor` when `godot-dotnet` is not registered.
`managed_api=no` builds only the native library; managed consumers still need
the qualified API before compiling. The original SDK remains untouched.

The build writes the consumer's native startup dependency index before autoload parsing. The same extension manifest uses paths relative to itself, so the engine works both independently and under a consumer. Runtime libraries are built locally and are not committed. Each game owns its boot scene and autoloads; SCons generates a local `project.godot` only for independent engine validation. That file is not committed: shipping a nested project would make Godot ignore the addon in consumers.

## Licence

This repository is licensed under the GNU Affero General Public License v3.0 only (`AGPL-3.0-only`); see [LICENSE](LICENSE). Third-party notices live in [native/THIRD_PARTY_NOTICES.txt](native/THIRD_PARTY_NOTICES.txt) and [native/src/ps1_spu/LICENSE](native/src/ps1_spu/LICENSE).

## Shared display settings

`runtime/display/DisplaySettings.cs` owns graphics preferences, AA, anisotropic
filtering, render scale, texture filtering, monitor-supported resolution choices,
fullscreen display selection, monitor synchronization and HDR output. Consumers
register it as the `DisplaySettings` autoload and embed
`runtime/display/graphics_settings.tscn` in their settings dialog. Call the
panel's `refresh()` before showing it and the owner's `save_preferences()` when
closing it. Preferences merge into `user://settings.cfg`, preserving other
consumer sections. UI content that should follow texture smoothing joins
`wol_ui`; native fields already use `wol_fields`. A consumer may set the panel's
`original_frame_rate` to label its original presentation rate.

Enhanced 2D art and enhanced text are independent switches, each with a 2x, 4x
or 8x factor (defaults: on, 2x art and 4x text). `DisplaySettings.SpriteScaling`
and `FontScaling` give the `TextureScaling` a loader applies;
`runtime/display/PixelArtScaler.cs` enlarges original pixel art at load time with
Scale2x/AdvMAME (crisp, no new colours) or, for text, by thresholding a bilinear
coverage field with analytic anti-aliasing (smooth diagonals and corners,
original stroke weight, colours from the source pixels). `BitmapFontAsset.Load` and
`ScreenGlyphAtlas` accept a scale and keep glyph metrics and quad sizes in
original pixels, so layout is unchanged. Owners reload 2D textures on
`AssetScalingChanged`. Contract: `"$GODOT_BIN" --headless --path . res://scripts/scaling_contracts.tscn`.

Synchronized presentation prefers mailbox VSync, falling back to enabled VSync
when the backend cannot provide it. Match display caps rendering at the reported
monitor refresh while VSync handles fractional refresh and scan-out timing. The
dropdown offers Match display and only those 30/60/120/240
FPS caps no greater than the active desktop refresh. Moving between displays
refreshes choices and replaces unsupported saved caps with Match display.
This does not change OS display modes or the game's simulation clock.
Consumers using fixed-step transform animation should enable Godot physics
interpolation and keep their simulation tick frequency independent of output.
Native field placement, teleports and camera cuts reset interpolation history.

HDR output uses Godot 4.7's native, typed output APIs with automatic SDR fallback.
For HDR-capable consumers, set
`rendering/renderer/rendering_method="forward_plus"` (or `"mobile"`),
`rendering/viewport/hdr_2d=true`,
`display/window/hdr/request_hdr_output=true`,
`rendering/rendering_device/driver.windows="d3d12"`, and
`display/display_server/driver.linuxbsd="wayland"`. Godot retains native backend
fallback. See [Godot's HDR output requirements](https://docs.godotengine.org/en/4.7/tutorials/rendering/hdr_output.html).
The shared panel offers automatic HDR or off and reports actual output status.
Reference white and peak luminance always follow OS brightness and display
calibration. Legacy manual luminance preferences are ignored and removed on save.
Godot handles monitor and OS HDR changes; the preference remains requested on SDR
monitors so moving onto an HDR monitor activates output automatically.

Consumers reproducing a console that blends the values it shows (a 15-bit frame
buffer: additive, subtractive and averaged semi-transparency on display values)
set `rendering/wol/display_space_blending=true` (`Wol.Engine.Display.DisplaySpace`).
Forward+ and Mobile then blend display values exactly as Compatibility does: the
window's canvas is an 8-bit display-value canvas (no HDR 2D), the engine's spatial
shaders write display values into the 3D buffer (source-coloured inputs re-encoded,
display-value products left as they are; every model view's unshaded standard
materials draw the engine's override, by the depth test where not ordered), and the
field environment ends the 3D picture with a colour correction holding the sRGB
decode, so the canvas receives the drawn values. Environment colours are given as
display values. HDR output stays requested and active where offered (the picture
at reference white); highlights above reference white need HDR 2D and stay off.
Compatibility is unchanged. Custom spatial shaders in such a project take part with
`DisplaySpace.WithFunctions(code)` and `wol_in(...)` on source-coloured inputs.
Run `res://scripts/display_space_contracts.tscn` under both renderers. `FieldScene.SetModelVertexColours` applies finite RGBA corner colours privately to a model instance, preserving geometry, live textures and ordering attributes. Null rows retain source surfaces; a null collection restores the source. Updates invalidate display/depth-cue bindings only when they change, and model replacement or retirement releases the private drawing. The rendered contracts cover these transitions.

For unshaded fields without tonemapping/post-processing, consumers may opt into
`FieldScene.AdditiveHighlightLimit` (default 1, unchanged presentation). This caps
additive sprite/particle highlights relative to reference white, limited further
by the window's available headroom on every rendered frame. One shared fragment
expression lifts only bright texels in linear light, retaining hue, black edges,
dim detail and opacity. Additive sprites and particles use linear texture sampling
with clamped edges for smooth enlargement of source effect images. Mixed/subtractive sprites, backgrounds and UI are not
boosted; SDR and HDR with no headroom retain original values. Use stable scene
emission with Reinhard or AgX for lit/tonemapped scenes instead of this option.
SDR video decoding is not upgraded to HDR decoding.

Panorama background layers support `fill_background: true` for an opaque
surrounding backdrop. They repeat horizontally, extend their top/bottom texels
vertically and retain source black rather than exposing the viewport clear color.
Leave this off for panorama bands composited over an authored gradient. Model
materials clamp texture edges; consumers should export texel-centered, padded
regions before generating mipmaps to avoid bleeding between source atlas cells.

Run `godot-dotnet --headless --path . res://scripts/hdr_contracts.tscn`
for asset-free automatic preference, legacy migration and fallback checks. On an
isolated GPU, the same script reads back the production sprite/particle shaders
with a synthetic gain of 4, checks dim colors/hue/opacity, and returns to gain 1.
It also feeds an over-range frame back through the screen echo for 60 frames: the
echo reads the frame saturated at white, so it stays bounded, and in-range echoes
are unchanged.
This tests float precision without claiming physical HDR output. Use
`gamescope --backend headless --expose-wayland -- godot-dotnet --path . --display-driver wayland res://scripts/hdr_contracts.tscn`.

Run `godot-dotnet --headless --path . res://scripts/field_contracts.tscn`
for asset-free logic and persistence checks. Run the same script through an
isolated `gamescope --backend headless --expose-wayland` session with
`--rendering-method forward_plus` for real GPU HDR intermediates, and with
`--rendering-method gl_compatibility --display-driver x11` for SDR fallback.
An HDR-capable physical monitor and enabled OS HDR mode are still required to
validate actual visible HDR output and calibration.

`FieldScene.RoundModel` prepares scene-owned display geometry for static models.
It subdivides triangle topology with bounded smoothing, pins open/non-manifold
boundaries and structural creases, and preserves material seams through shared
geometric edge positions and separate corner UVs. Source `ModelMeshes` and their
buffers stay unchanged. Instances share the prepared result, including later
`SetModel` assignments. Pass zero subdivisions to restore the source mesh.
With `roundCircles: true`, regular circular outlines and cap subcycles are
refined on their fitted circumference, including open rims and quantized spoke
meshes with doubled faces. Use `strength: 0` for circle-only refinement without
softening rectangular furniture. Three passes turn a hexagonal rim into 48
segments while retaining its radius. Side triangles joining parallel rims follow
the cylinder or tapered profile between them; cap interiors and spokes stay flat.
Collapsed source material surfaces remain
present. Source data and per-corner UV/material ownership stay intact.
Skinned and morphing models are excluded.
Run `godot-dotnet --headless --path . res://scripts/model_rounding_contracts.tscn`
for source preservation, tip rounding, displacement/boundary, material, instance
sharing, cache, invalid-input and restoration checks.

`FieldScene.RoundCurvedModels` is the general rounded-shape display, decided from
geometry alone by `ModelCurvature` (no model lists). A circular profile is a planar
run of mesh edges that turns the same way at every corner (straight-through vertices
allowed, so walls split by doors and windows count): rings and open arcs whose corners
lie on one circle, gradually turning non-circular runs (oval rooms), and evenly spaced
flat cap outlines (discs, spoked wheels). Runs drawn across flat areas, boxes,
irregular rocks and straight edges never qualify. Large uneven mostly level pieces
are ground and stay exact; profiles spanning most of the scene are backdrop shells
and stay exact; billboard and alpha-blended surfaces are ignored. Only pieces holding
a profile are refined: profile edges onto their circle, coaxial ring bands as
cylinders/frustums, and the rest of the curved band by cubic midpoints from smoothed
band normals (bulge capped by the arc sagitta), so domes, roofs and walls round off
while flat faces and creases stay straight. Subdivisions follow the profiles' turn
(about 7.5 degrees per final segment, at most three passes), edge by edge: only edges
whose new point changes the shape are divided, faces beside them are split at those
points without T-junctions, and cylinder side quads divide around the axis only. `DisplaySettings.RoundGeometry`
(default on, `graphics/round_geometry`) applies it to every loaded field scene and the
graphics settings expose it as "Rounded shapes". A load rounds on the worker pool in
the background; a scene being deleted stops and waits for every pass it started,
superseded ones included, so none builds a mesh after the engine is torn down. Run
`godot-dotnet --headless --path . res://scripts/model_curvature_contracts.tscn`.

Closing the window (`SceneManager`) retires the current and suspended scenes and quits
only once they are freed. A scene whose own background work still uses the engine
cancels its deletion (`CancelFree` in predelete) and frees itself when that work is
done. `res://scripts/scene_transition_contracts.tscn` checks both suspension and this close.

`AudioDirector.PlaySound` accepts an optional source/listener position, listener
right vector and audible radius for one-shot positional effects. Distance
attenuation and stereo placement use the existing channel owner and fade path;
channel fades retain the spatial gain. Calls without positions retain their
global mix. Consumers own emitter selection and ambience levels. Run
`godot-dotnet --headless --path . res://scripts/audio_contracts.tscn` for spatial,
fade, channel-pool, wait and music timing checks.

`actor.model_screen_scale` keeps an actor's visual mesh at a chosen number of
reference pixels per authored unit. Supply `actor`, positive `pixels_per_unit`
and `reference_size: [width, height]`; `enabled: false` restores the authored
mesh pose. Perspective/frustum sizing follows camera depth and focal length;
orthographic sizing follows the projection scale. The calculation uses the
vertical reference size and preserves authored actor scale and mesh rotation.
Optional nonnegative `depth_quantum`, `focal_quantum`, `inverse_quantum` and
`scale_quantum` reproduce quantized projection pipelines. Depth, reciprocal
scale and output scale round down; focal length rounds to the nearest quantum.
The reciprocal has a minimum positive quantum to avoid division by zero.

Sizing composes the sampled visual pose through SceneManager, which restores
the captured source pose before simulation. It requires that presentation
owner and a mesh model; it neither scales the actor nor modifies mesh buffers.
Composed renderers can use `ApplyPresentationPose` after capturing a visual
node with `CapturePresentationPose`; uncaptured/read-only poses are rejected.
The same restoration ownership applies with interpolation disabled. Shared
field and interpolation contracts cover this behavior and repeated rendering
without scale accumulation or per-frame pose allocation.

## C# ownership and consumption

Reusable runtime code is C#; native C++ owners remain GDExtensions. The engine project builds the standalone validation assembly. A game compiles the pinned addon runtime `.cs` sources into its own Godot assembly, giving Godot the correct consumer-relative script paths. Exclude the addon’s `scripts/` and `tests/` contract hosts and ignored build/SDK directories from the game project. Do not copy runtime classes into a game or introduce GDScript bridges.

Public CLR APIs use C# names (`FlowRuntime.AdvanceTick`, `CommandExecutor.ExecuteImmediate`, `SceneManager.ChangeScene`). Live state uses concrete game records; import and save formats are boundary data. Godot 4 C# does not support Web export. The native SDK’s 4.3 ABI baseline does not lower the managed runtime’s 4.7.2 .NET requirement.
[Painted character presentation](docs/painted_characters.md) adds individual-frame playback, directional art, independent attachments and native connected-fabric simulation. Games supply their own source art, animation recipes and frame banks.

[Controls](docs/controls.md): the shared rebinding of a game's input actions and the settings panel for it; validation `res://tests/validate_input_bindings.tscn`.

[Text presentation](docs/text_presentation.md) owns the shared newest-first stack,
individual dismissal, modal input/focus and source proximity lifetime. Games
inherit this owner and supply their own text, controls, layout and appearance.

[PlayStation 2 movies](docs/ps2_movie.md) own the console's movie container, its picture (the portable
[MPEG-2 video](docs/mpeg2_video.md) decoder) and its sound, together with the shared player that shows them. A game
opens the console's own movie and hands it to the engine's player; the sound is the clock the picture follows.

Typed flow and combat contracts run with `dotnet run --project tests/domain/DomainContracts.csproj`; source-clock rig, proximity, Unicode dialogue and audio contracts run with `res://scripts/presentation_contracts.tscn`. Field movement contracts cover 30/60/120/240 update cadences.

Compiled field bindings and numeric operations are qualified by the typed domain suite. Event scheduling runs on the game thread over authoritative records.
