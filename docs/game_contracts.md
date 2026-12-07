# Game and engine ownership

Games own their rules, original-format decoders, content, timing and game state.
wol-engine owns reusable execution mechanisms, rendering, audio, input, device
resources and the Godot backend. A game selects what happens; the engine performs
the requested operation. Moving a game decoder into the engine would move the
boundary in the wrong direction.

Portable contracts belong in `WolEngine.Core`. They use explicit .NET types and
`System.Numerics`, with no reference to Godot or the backend assembly. Backend
objects must not appear in their parameters, return values or callbacks. Preserve
one authoritative mutable game state on the game thread; presentation consumes
its data synchronously. Import and save documents remain boundary formats.

## Scene flow execution

`core/Flow` compiles and executes scene flows against the game's authoritative
state. A game binds authored conditions, effects and commands to its state
through `FlowStateSchema` and `IFlowPresentationBindings`. A host receives the
resolved commands through `IFlowPresentation<TCommand>` and completes awaited
commands with their `PresentationReceipt`. The runtime owns scheduling,
interrupts and receipt validity. The game owns its command definitions, how
its scene clock is driven and which state mutations the script can make.

Both the interpreter and its host can use these contracts from
`WolEngine.Core`. The Godot backend uses the same receipt types when
presenting awaited work.

## Field presentation commands

`core/World/CameraCommands.cs` defines the typed camera operations a portable
scene interpreter can emit. Positions and offsets use `System.Numerics.Vector3`.
`FieldCommand.FrameRate` preserves authored timing, and awaited operations use
the issuing flow's receipt for completion and cancellation. A host supplies the
live actor or bone binding for a guide. The Godot field resolves presentation
using its own camera tracks and, where needed, a host-supplied node anchor.

`ScreenCommands.cs` supplies fades, blanking, echo, screen filters and picture
operations. The interpreter can deliver them through the same field command
boundary. Each backend supplies its own presentation and wait completion.

`ActorCommands.cs` supplies commands for actor motion, animation, shape, rim
colour and activity waits. Positions, angles, scales and colour use .NET
vectors. An engine host binds live scene actors and renders them.

## Dialogue text

`core/World/DialogueText.cs` owns immutable text, source-clock controls and
Unicode scalar offsets. A portable interpreter may build it directly or
load a document. The Godot `DialogueMessage` binds it to font shaping and
caches prepared pages for a presentation size. Existing Godot Dictionary and
JSON imports both produce the same portable text model.

## PCM output and PlayStation audio sandbox

`core/Audio/IPcmAudioOutput.cs` defines the portable stereo PCM16 streaming
interface (`HasDevice`, `CanPushFrames`, `PushFrames`), and
`core/Audio/IPs1AudioSandbox.cs` defines the portable PlayStation audio CPU/SPU
sandbox contract. Any engine can implement these interfaces so a game's
verified-disc sound driver runs in portable .NET with no Godot dependency.

`runtime/audio/PcmStreamOutput.cs` implements `IPcmAudioOutput` over Godot's
`AudioStreamGeneratorPlayback`, reusing buffers for alternating source-clock
block sizes. `runtime/audio/GodotPs1AudioSandbox.cs` implements
`IPs1AudioSandbox` over the native `NativePs1AudioSandbox` GDExtension. Game
code owns what generates the samples, including Vagrant's verified-disc sound
driver and its source clock.

## PlayStation 1 2D GPU canvas

`core/Imaging/Ps1GpuCanvas.cs` owns the portable PlayStation 1 2D software GPU
canvas: 1024×512 16-bit VRAM, TIM loading, reverse ordering table, textured or
plain flat/Gouraud triangles and quads, 4-mode semi-transparency, 4×4 dithering,
and 32-level background transfer RGBA8 output. Any engine host can upload the
resulting pixel buffer to a texture and composite it over the live scene.
`core/Imaging/Ps1GteProjection.cs` owns PlayStation 1 GTE perspective
projection clamping and GPU triangle-span culling (`Project` and `GpuDrops`).

## Rigged models

`core/Models/RiggedModel.cs` describes a rigidly skinned model. The contract is
intentionally limited to the representation supported by this implementation:

- Bones are indexed, parents precede children, and rest transforms are local
  translations with identity rotation. Vertices are in global rest space and
  carry one owning bone index.
- Surfaces contain triangle vertices, UVs, optional vertex colours and decoded
  raster textures. Their order is preserved. Blend mode, sidedness and colour multiplier are typed
  properties, not material-name conventions exposed to games.
- Bone position, rotation and scale keys are local transforms, ordered in seconds.
  Quaternion composition and source coordinate conversion belong to the decoder.
  Clip duration and looping are explicit. Movement records remain game-space
  information; model construction does not move the authoritative actor.
- The producer owns the buffers. `RiggedModel3D` reads them synchronously and
  creates backend resources. It does not modify the model data or copy live game
  state. The caller owns the resulting node and frees it after use.

`runtime/models/RiggedModel3D.cs` owns Godot skeletons, skins, meshes, materials,
animation resources and glTF export. It preserves the final held animation frame
before enabling looping and keeps zero-scale tracks nonsingular for Godot.
These are backend responsibilities. A game does not need Godot to decode a model
or inspect its animation timing and geometry.

## Asset backend interface

`core/Models/IAssetBackend.cs` is the portable asset capability a game requests
from its host. Any engine can implement it using only `WolEngine.Core`:

- `CompileModel` reads a `RiggedModel` synchronously and returns an opaque cached
  artifact. Games may persist and return those bytes; they must not interpret
  them or assume glTF, Godot resource paths or a particular file extension.
- `EncodeImage` and `DecodeImage` serialize portable `RasterImage` data. The codec
  is a backend choice; games retain their original-format image decoding.
- `CacheIdentity` identifies the backend and artifact compatibility version.
  Change it when stored artifacts become incompatible. Distinct implementations
  must use distinct identities; the game partitions its cache by that identity.

Implementations borrow input data without modifying it. These calls do not move
live game state or introduce workers. Host resource types never cross this
interface. A host binds its own artifact loader and resource lifetime directly;
the portable game need not hold a node or resource handle.

`GodotAssetBackend` is the Godot implementation and owns model templates. Its
artifact stores glTF plus explicit material settings and loop flags that glTF
cannot retain. It creates independent actor mesh/material instances while sharing
geometry; callers free instances and dispose the backend to clear templates.
`RiggedModel3D.InstallClips` constructs and binds typed late clips to the actual
host skeleton. Neither resource rebinding nor glTF repair belongs in games.

The backend uses `b<index>` bone names under `Space/Skeleton`. Those paths,
material names and artifact layout are private implementation details. Vertex
colour gain is explicit input, with a neutral default; retail-specific gain
belongs in the game's decoder.

This interface covers assets. It does not yet define all input, presentation,
audio or application lifecycle capabilities required to run an entire game on
another engine. Extract those at their production owners rather than adding a
universal game class or pretending a backend-specific scene is portable.

## Validation

Build the engine normally, then run:

```sh
godot-dotnet --headless --path . res://tests/validate_rigged_model.tscn
```

The synthetic test needs no game or disc. It checks hierarchy, units, material
passes, held final keys, backend artifact reconstruction, image round trips,
independent actor materials, late clip binding and damaged artifact rejection. Game repositories test their
own format decoding in ordinary .NET and their integration against the packaged
SDK. SDK builds must retain the resource identity for `RiggedModel3D.cs`, just as
for other compiled engine types; `scripts/package_runtime.py` does this for all
runtime sources.
