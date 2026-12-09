<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# WoL Engine v1 Interface Reference

This document is the authoritative interface reference for **WoL Engine v1**
(`RakuenSoftware/wol-engine-release`, `AGPL-3.0-only`). It covers every public
portable contract, Godot backend owner, console-specific assembly, and native
GDExtension `ClassDB` binding exposed to consuming games.

---

## 1. Assemblies and Ownership

| Assembly | Props File | Dependencies | Role |
|---|---|---|---|
| `WolEngine.Core` | `distribution/WolEngine.Core.props` | .NET 10 (`System.*` only) | Backend-free portable interfaces, value types, flow/combat/party runtimes, raster/MPEG-2/install core. |
| `WolEngine.PS1` | `distribution/WolEngine.PS1.props` | `WolEngine.Core` | PlayStation 1 disc verification, MODE2/2352 reading, TIM/TMD/EXE/MDEC/STR, software GPU canvas, GTE math. |
| `WolEngine.PS2` | `distribution/WolEngine.PS2.props` | `WolEngine.Core` | PlayStation 2 DVD (single/dual-layer) verification, ELF, GS, MPEG-2/PSS movie, VAG audio. |
| `WolEngine.SNES` | `distribution/WolEngine.SNES.props` | `WolEngine.Core` | Super NES cartridge verification (SFC/SMC/ZIP, LoROM/HiROM), CGRAM colour, PPU video renderer. |
| `WolEngine` | `distribution/WolEngine.props` + `GodotApi.props` | `WolEngine.Core`, Godot 4.7.2 .NET | Godot 4.7.2 runtime backend implementing all portable host, field, audio, display, UI, and media contracts. |
| `libspatial` | `native/spatial.gdextension` | Godot 4.3+ GDExtension ABI | Native C++ extension for display mode enumeration, PS1/PS2 audio sandboxes, PS2 GS layout, and STR/XA streams. |

**Architectural invariants**:
- **Explicit types**: Live state, commands, events, and presentation use explicit C# types and `System.Numerics`. Portable assemblies never reference Godot types.
- **Single-threaded authoritative state**: Game logic, flows, combat, and presentation run on the game thread and update authoritative state in place without snapshotting or background gameplay workers.
- **One owner**: Games own title-specific rules, retail format decoders, catalogs, and scenes; the engine owns reusable runtime mechanisms, media/console verification, and presentation.

---

## 2. Application Host & Entry Point (`Wol.Engine.Host`)

Defined in `core/Host/IGameHost.cs`. Implemented on Godot by `runtime/host/GodotGameHost.cs`.

### Assembly Registration
```csharp
[assembly: WolGameApp(typeof(MyGameApp))]
```
`WolGameAppAttribute` identifies the `IGameApp` implementation instantiated by any backend host (Godot, headless runner, or custom host).

### `IGameApp : IDisposable`
```csharp
public interface IGameApp : IDisposable
{
    GameAppDescriptor Descriptor { get; }
    bool IsInstalled(string installRoot, string cliDiscPath, out string failure);
    string InstallFromDisc(string installRoot, string discPath, IInstallHost host, Action<string> progress);
    string InstallFromDiscs(string installRoot, IReadOnlyList<string> discPaths, IInstallHost host, Action<string> progress);
    void Start(IGameHost host, string installRoot, string cliDiscPath);
    void Process(double delta);
    void PhysicsProcess(double delta);
    bool HandleInputAction(string action);
    bool HandleRawKey(int key);
}
```
- `GameAppDescriptor`: Declarative metadata (`Title`, `LegacyAppDataName`, `DefaultInstallSubdir`, `InstallPrompt`, `FileFilter`, `FileDialogTitle`, `SettingsOriginalFrameRate`, `SettingsFooterNote`, `ControlActions`, `ControlLabels`, `RequiredNativeClass`, `VirtualWidth = 512`, `VirtualHeight = 448`, `DiscCount = 1`, `DiscLabels`, `ExtraNativeClasses`, `DisallowedExtensions`, `DisallowedDigests`, `StageSquarePixels = false`).

### `IGameHost`
Provides every platform capability a portable `IGameApp` requests:
- **Roots & sub-hosts**: `InstallRoot`, `UserDataRoot`, `InstallHost` (`IInstallHost`), `AssetBackend` (`IAssetBackend`), `Audio` (`IAudioHost`), `SubtitleOverlay` (`IScreenOverlay`).
- **Factory methods**:
  - `CreateScreenOverlay(string name, int layer, OverlayBlend blend = OverlayBlend.Normal)` -> `IScreenOverlay`
  - `CreateModelPreviewStage(string name, int layer, int width, int height, float fovDegrees, float near, float far, IScreenOverlay targetOverlay, string atlasId)` -> `IModelPreviewStage`
  - `CreatePs1Screen(string name, int layer)` / `CreatePs1ScreenHost(string name, int layer)` -> `IPs1ScreenHost`
  - `CreatePs1AudioSandbox()` -> `IPs1AudioSandbox`
  - `CreatePcmAudioOutput(int sampleRate, float bufferSeconds = 0.08f)` -> `IPcmAudioOutput`
  - `CreateUIOverlay(string name, int layer)` -> `IUIOverlay`
  - `CreateStageMount(string name, bool inSubViewport[, bool replaceExisting])` -> `PortableStageMount` (pairs `IPortableFieldPresentation` + `IScreenOverlay` + visibility/disposal).
- **Settings & UI chrome**: `SettingsOpen`, `OpenSettings([IReadOnlyList<PortableToggleOption>? toggles])`, `SetNoticeText(string)`, `SetPauseVisible(bool)`, `SetPauseImage(RasterImage)`, `SetStageLayout(bool showVideo, bool show2DScreen, bool showNotice, bool showFrame, bool showField, bool showScenePicture)`, `ShowFatalDialog(string title, string message, string okLabel, Action onClosed)`.
- **Video & XA playback**: `PlayVideoFile(string)`, `PlayPs1StrVideo(string)`, `StopVideo()`, `VideoPlaying`, `VideoPosition`, `event Action? VideoFinished`, `ShowMovieFrame(MoviePicture)`, `ClearMoviePicture()`, `PlayPs1XaAudio(string, int interleave)`, `StopPs1XaAudio()`, `Ps1XaPlaying`, `AudioMono`.
- **2D frame & viewport**: `Set2DFrame(IReadOnlyList<Sprite2DCommand>, float fadeAlpha)`, `ViewportSize`, `CaptureViewport()`, `SetViewportClip(int x, int y, int width, int height)`, `ClearViewportClip()`, `DecodePng(byte[])`.
- **Input & haptics**: `IsActionPressed(string)`, `IsActionJustPressed(string)`, `GetAxis(string negative, string positive)`, `SetJoyVibration(float weak, float strong, float seconds)`.
- **Lifecycle & diagnostics**: `ChangeScene(string scenePath, RasterImage? loadingImage = null, bool showLoading = false)`, `CommandLineArgs`, `IsHeadless`, `Log(string)`, `LogError(string)`, `Quit(int exitCode = 0)`.

---

## 3. Audio & Console Sound Sandboxes (`Wol.Engine.Audio`)

### `IAudioHost` (`core/Audio/IAudioHost.cs`, Godot: `runtime/audio/GodotAudioHost.cs`)
```csharp
public interface IAudioHost
{
    void PlayWav(string id, byte[] wavBytes, float volumeDb = 0f);
    void PlayOgg(string id, string path, float volumeDb = 0f);
    void PlayPcm(string id, byte[] pcm16Stereo, int sampleRate, float volumeDb = 0f);
    void PlayPcm(string id, byte[] pcm16, int sampleRate, bool stereo, float volumeDb = 0f);
    bool IsPlaying(string id);
    void SetPaused(string id, bool paused);
    void Stop(string id);
    void StopAll();
    void SetVolumeDb(string id, float volumeDb);
    void SetMasterVolume(float linear);
    void SetStereo(bool stereo);
    IPs1AudioSandbox CreatePs1AudioSandbox();
    IPcmAudioOutput CreatePcmOutput(int sampleRate, float bufferSeconds = 0.1f, string bus = "Master");
}
```

### `IPcmAudioOutput : IDisposable` (`core/Audio/IPcmAudioOutput.cs`, Godot: `runtime/audio/PcmStreamOutput.cs`)
Streams interleaved little-endian stereo PCM16 frames to an audio device:
- `bool HasDevice { get; }`, `int FramesAvailable { get; }`
- `bool CanPushFrames(int count)`
- `bool PushFrames(ReadOnlySpan<byte> samples)`
- `void SetVolumeDb(float volumeDb)`

### `IPs1AudioSandbox : IDisposable` (`core/Audio/IPs1AudioSandbox.cs`, Godot: `runtime/audio/GodotPs1AudioSandbox.cs`)
Isolated PS1 R3000A + SPU machine for running a game's verified sound driver and rendering stereo PCM16 frames:
- `bool LoadExecutable(byte[] executable)`
- `void AddReturn(long address, int value)`, `void AddFailure(long address)`, `void AddSpuTransfer(long setAddress, long writeSpu, int value)`
- `int Call(long address, int[] arguments, long budget)`, `string GetLastError()`
- `void WriteMemory(long address, byte[] data)`, `byte[] ReadMemory(long address, int length)`, `long ReadWord(long address)`
- `void SpuWrite(int register, int value)`
- `byte[] Render(int frames)`
See [PS1 audio sandbox](ps1_audio_sandbox.md).

### `IPs2IopAudioSandbox : IDisposable` (`core/Audio/IPs2IopAudioSandbox.cs`, Godot: `runtime/audio/GodotPs2IopAudioSandbox.cs`)
Isolated PS2 IOP + SPU2 machine for running verified IRX sound driver modules (48 kHz stereo PCM16):
- `long LoadModule(byte[] module, string[] arguments)`
- `long ExportAddress(string library, int index)`
- `long Allocate(int bytes)`, `void WriteMemory(int address, byte[] data)`
- `long Call(long address, int[] arguments, int budget)`
- `byte[] Render(int frames)`, `string GetLastError()`
See [PS2 IOP audio sandbox](ps2_iop_audio_sandbox.md).

---

## 4. Display, Overlays & UI (`Wol.Engine.Display`, `Wol.Engine.UI`, `Wol.Engine.Imaging`)

### `IScreenOverlay` (`core/Display/IScreenOverlay.cs`, Godot: `runtime/display/GodotScreenOverlay.cs`)
2D virtual-coordinate screen overlay for defocus/colour-wash quads, bitmap text, fades, circles, and retained atlas layers:
- `SetDefocusQuads(float virtualWidth, float virtualHeight, IReadOnlyList<OverlayQuad> quads)` / `ClearDefocusQuads()`
- `SetBitmapGlyphs(string atlasId, RasterImage? atlas, float virtualWidth, float virtualHeight, IReadOnlyList<OverlayGlyph> glyphs, Rgba32? outlineColour = null)` / `ClearBitmapGlyphs()`
- `SetFade(Rgba32 color, float alpha)` / `ClearFade()`
- `SetCircles(IReadOnlyList<OverlayCircle> circles)` / `ClearCircles()`
- `RegisterAtlas(string atlasId, RasterImage image)` / `UnregisterAtlas(string atlasId)`
- `SetLayer(string layerId, OverlayLayer layer)` / `ClearLayer(string layerId)`

### `IPs1ScreenHost` (`core/Display/IPs1ScreenHost.cs`, Godot: `runtime/display/GodotPs1Screen.cs`)
- `bool Visible { get; set; }`
- `void Present(int width, int height, int levels, ReadOnlySpan<byte> pixels)`
- `void Clear()`

### `IModelPreviewStage` (`core/Display/IModelPreviewStage.cs`, Godot: `runtime/display/GodotModelPreviewStage.cs`)
Offscreen 3D model preview stage for menus/status screens:
- `bool HasSubject { get; }`
- `void Clear()`
- `void ShowActorCopy(IPortableFieldPresentation? field, string actorId, string clipName)`
- `void SetCameraPose(Vector3 eye, Vector3 lookAt)`
- `Vector2? ProjectBone(string boneName, float virtualWidth, float virtualHeight, float yOffset = 0f)`

### `IUIOverlay` (`core/UI/IUIOverlay.cs`, Godot: `runtime/ui/GodotUIOverlay.cs`)
Declarative modal panel overlay (`UIPanelDocument`, `UIPanelButton`):
- `bool Visible { get; set; }`
- `event Action<string>? ActionPressed`
- `void Present(UIPanelDocument document)` / `void Hide()`

### `RasterImage` & `Rgba32` (`core/Imaging/RasterImage.cs`)
Owned RGBA8 pixel buffer (`Width`, `Height`, `Pixels`, `GetPixel`, `SetPixel`, blitting, palette expansion, and region copying) with zero Godot dependency.

---

## 5. Realtime 3D Field Presentation (`Wol.Engine.World`)

### `IPortableFieldPresentation` (`core/World/IPortableFieldPresentation.cs`, Godot: `runtime/world/GodotPortableFieldPresentation.cs`)
Backend-free 3D scene presentation contract using `System.Numerics` and `RasterImage`/`Rgba32`:
- **Scene & model loading**: `LoadField(PortableFieldDocument, IReadOnlyDictionary<string, RasterImage>)`, `LoadModels(IReadOnlyList<PortableModel>, IReadOnlyDictionary<string, RasterImage>)`, `PrepareEnvironment()`, `LoadedModels`, `WalkmeshLayerCount`, `UpdateTexture`, `RegisterTexture`, `RegisterModelTexture`, `SetPixelArtModels`.
- **Actors, transforms & locomotion**: `AddActor`, `RemoveActor`, `HasActor`, `ActorPosition`, `ActorVisible`, `ActorWorldMatrix`, `SetActorTransform`, `SetActorBasisTransform`, `SetActorPosition`, `SetActorScale`, `SetActorModelRotation`, `SetActorVisible`, `SetActorSurfaceVisible`, `SetActorHeading`, `ActorHeading`, `ParentActor`, `SetActorCameraSpace`, `AttachPlayer`, `PlayerId`, `PlayerTriangle`, `ControlEnabled`, `SurfacePosition`, `SetActorControlInput`, `SetActorPhysics`, `SetActorSpeed`.
- **Rigs, compiled models & equipment**: `BindActorRig`, `SetActorRigPose`, `SpawnGltfActor`, `SpawnCompiledModel`, `AddActorAnimationSet`, `AddCompiledAnimationClips`, `SetActorAnimation`, `SetActorAnimationSpeed`, `ActorCurrentAnimation`, `ActorAnimationPosition`, `ActorAnimationLength`, `HasActorAnimation`, `ActorBoneGlobalTransform`, `ActorWeaponBoneGlobalTransform`, `AttachActorToBone`, `DetachActorFromBone`, `AttachActorEquipment`, `AttachCompiledEquipment`, `SetActorEquipmentVisible`, `ClearActorEquipment`, `SetActorPartHighlight`, `PulseActorPartHighlight`, `ActorWeaponReach`, `SetActorWeaponGlow`.
- **Sprites, billboards & particles**: `SetCharacter`, `SetCharacterVisibility`, `SetCharacterScreenDrawn`, `ApplySpriteStyle`, `SetSpriteClip`, `GetPresentedActorDrawing`, `TryGetDrawingAnchor`, `UpdateCharacterDirection`, `SetEffectBillboards`, `SetFireSmoke`, `SetAtmosphere` (`PortableAtmosphere`: sky, haze, firelight, shimmer, sharpening, painted distance, shadows and a panorama ring), `ClearEffectBillboards`, `DrawTriangles`, `RemoveTriangles`, `ShowRangeEllipsoid`, `HideRangeEllipsoid`, `ShowFloatingText`, `StepFloatingTexts`, `ClearFloatingTexts`.
- **Camera & backgrounds**: `CameraScriptMode`, `MirrorView`, `CameraEye`, `CameraTarget`, `CameraGlobalPosition`, `FollowCamera`, `SetCameraGeometry`, `SetCameraLimits`, `SetCameraFocusHeight`, `SetCameraPerspective`, `SetCameraLensShift`, `SetCameraTransform`, `SetCameraView`, `SetCameraOrbitControl`, `SnapCamera`, `StopCameraPoints`, `SetCameraAnchor`, `CameraAnchor`, `GetCameraView`, `ProjectToScreen`, `UnprojectPosition`, `IsBehindCamera`, `SetDepthOfField`, `SetBackgroundLayerEnabled`, `SetBackgroundColors`, `SetBackgroundPanorama`, `SetBackgroundPanoramaPicture`, `SetBackgroundAnchor`.
- **Lighting, shadows & fog**: `SetAmbientLight`, `PrepareDirectionalLight`, `SetDirectionalLight`, `SetPointLight`, `ClearPointLights`, `SetEffectLight`, `RemoveEffectLight`, `SetActorLight`, `SetActorColour`, `SetActorTint`, `SetActorVertexLight`, `SetActorSpecular`, `SetFieldLight`, `SetRigLight`, `SetRoomDim`, `SetActorShadow`, `PlaceSlopedActorShadow`, `ClearActorShadows`, `SetShadowCasters`, `SetDepthFog`, `SetDisplayFog`.
- **Console-accurate 3D presentation**: `SetAffineTextures`, `SetColourDepth`, `SetOrderingTable`, `SetModelDepthCue`, `SetVertexLight`, `SetModelVertexColours`, `PrepareGeometryTint`, `SetGeometryTint`, `SetGeometryTintOffset`, `SetFieldNearCut`, `SetModelOrder`, `SetModelScreenBound`, `SetRoomNearFaces`, `UpdateRoomNearFaces`, `ProjectActorNear`, `CaptureScreen`.
- **Screen effects, pictures & dialogue**: `SetScreenBackground`, `FadeScreen`, `SetScreenFade`, `ScreenFadeLevel`, `SetScreenBlank`, `SetScreenColorEffect`, `SetScreenDistortion`, `LoadScreenPictures`, `SetScreenPicturesOverMask`, `CarryScreenPicturesFrom`, `ClearScreenPictures`, `SetDialogueBox`, `CloseDialogue`.
- **Clock & flow commands**: `PresentationHz`, `PhysicsProcessing`, `AdvancePresentation`, `CommitPresentationFrame`, `ResetPhysicsInterpolation`, `PresentCommand(PresentationReceipt, FieldCommand, Action<PresentationReceipt>)`.

### `IFieldPresentation` (`runtime/world/IFieldPresentation.cs`, Godot: `runtime/world/FieldScene.cs`)
Godot-typed realtime scene contract (`Node3D`, `Camera3D`, `WalkSurface[]`, `Color`, `DialogueMessage`, `DialogueStyle`, `DialogueView`, `Material? PictureMaterial(...)`). See [scene presentation](scene_presentation.md).

### Portable Command & Text Types (`core/World/`)
- `FieldCommand`, `ActorCommands`, `CameraCommands`, `ScreenCommands`, `DialogueText`, `ActorPhysicsState`, `ActorJumpState`, `PortableFieldTypes`.

---

## 6. Assets, Models, Media & Installation (`Wol.Engine.Models`, `Wol.Engine.Media`, `Wol.Engine.Install`)

### `IAssetBackend` (`core/Models/IAssetBackend.cs`, Godot: `runtime/models/GodotAssetBackend.cs`)
```csharp
public interface IAssetBackend
{
    string CacheIdentity { get; }
    byte[] CompileModel(RiggedModel model);
    byte[] EncodeImage(RasterImage image);
    RasterImage DecodeImage(byte[] encoded);
}
```
Compiled artifacts are opaque cache bytes partitioned by `CacheIdentity`; games never parse or depend on backend formats. See [game contracts](game_contracts.md).

### `IMovie` & `IMovieSound` (`core/Media/IMovie.cs`, Godot: `runtime/media/MoviePlayer.cs`)
- `IMovie : IDisposable`: `double FrameRate`, `IMovieSound Sound`, `bool TryReadPicture(out MoviePicture? picture)`
- `IMovieSound`: `int SampleRate`, `int Channels`, `byte[] Pcm`, `double Seconds`
- `MoviePicture(int Width, int Height, byte[] Rgb)`
- `Mpeg2VideoDecoder` / `Mpeg2VideoFrame`: Pure .NET MPEG-2 video decoder (see [MPEG-2 video](mpeg2_video.md)).

### `IInstallHost` (`core/Install/IInstallHost.cs`, Godot: `runtime/install/GodotInstallHost.cs`)
- `IPs2GraphicsLayout Graphics { get; }`
- `IPs2IopAudioSandbox CreateAudioSandbox()`
- `bool ConvertJpegToPng(byte[] jpegBytes, int expectedWidth, int expectedHeight, string pngPath)`
- `void SavePng(RasterImage image, string pngPath)`

### `IMediaTools` (`core/Install/IMediaTools.cs`, Godot: `runtime/install/MediaTools.cs`)
- `string Executable(string name)`
- `string Run(string executable, params string[] arguments)` (individual argument values, never shell strings)

### `IPs2GraphicsLayout` (`core/Install/IPs2GraphicsLayout.cs`)
- `int FormatCt32`, `int FormatT8`, `int FormatT4`
- `byte[] UnpackCt32AsT4(int ct32BufferWidth, int transferWidth, int transferHeight, int t4BufferWidth, int width, int height, byte[] ct32Bytes)`
- `byte[] Upload(int format, int bufferWidth, int width, int height, byte[] pixels, byte[] memory, int offset)`
- `byte[] Unpack(int format, int bufferWidth, int width, int height, byte[] memory)`
- `byte[] Palette(int paletteBlock, byte[] memory)`

### `ContentPack` (`core/Install/ContentPack.cs`)
Data-only replacement packs, digest verification, provenance records, and atomic pack installation (`ContentFormat`, `ContentReplacements`, `ContentPackInstaller`).

---

## 7. Event Flows, Combat & Party (`Wol.Engine.Flow`, `Wol.Engine.Combat`, `Wol.Engine.Party`)

### Event Flow (`core/Flow/`)
- **Authoring bindings**: `IFlowBindings<TWorld, TPresentation>` (`BindEffect`, `BindCondition`), `IFlowPresentationBindings` (`BindPresentation(JsonElement)`), `IFlowCompletionBindings` (`BindPresentation(JsonElement, JsonElement)`), `IFlowDelayBindings<TWorld>` (`BindDelay`).
- **Execution control**: `IFlowControl` (`Tick`, `Invalidate`, `Changed`, `Signal`), `IFlowControl<TWorld>` (`Complete(in PresentationReceipt)`, `Complete<TResult>(...)`).
- **Presentation sink**: `IFlowPresentation<TPresentation>` (`Present(in PresentationReceipt, in TPresentation)`, `Cancel(in PresentationReceipt)`).
- **Runtime**: `FlowProgram<TWorld, TPresentation>.Compile(...)` and `FlowRuntime<TWorld, TPresentation>`. See [event system](event_system.md) and [world events](world_events.md).

### Combat Commands (`core/Combat/CommandExecutor.cs`)
- `ICombatRules<TWorld, TCommand>`: `CommandResult Execute(TWorld world, in TCommand command, CommandExecutor<TWorld, TCommand> executor)`
- `CommandExecutor<TWorld, TCommand>`: `Stage`, `CommitPending`, `InterruptPending`, `Execute`, `ExecuteImmediate`, `ExecuteChild`, `ExecuteSteps`, `Finish` (`MaximumSteps = 256`, `CommandPhase`, `CommandResult`, `CommandStep`).

### Canonical Roster (`core/Party/Roster.cs`)
- `Roster<TId, TMember>`: Canonical active/inactive member ownership (`AddInactive`, `SetActive`, `Activate`, `Deactivate`, `Get`, `TryGet`). See [entity rosters](entity_rosters.md).

---

## 8. Console-Specific Portable Assemblies

### PlayStation 1 (`WolEngine.PS1`, `Wol.Engine.PS1`)
- `IPS1Disc : IDisposable` (`PlayStationDisc`): Raw 2352-byte MODE2 BIN/CUE verification against retail digest catalogs (`ImagePath`, `SystemIdentifier`, `VolumeIdentifier`, `Sectors`, `VerifiedFiles`, `ReadSector`, `PathAt`, `ReadFile`, `CopyStream`). See [PlayStation discs](playstation_disc.md).
- Hardware & format owners: `Ps1Color`, `Ps1Exe`, `Ps1GpuCanvas` (1024×512 16-bit VRAM, OT, semi-transparency, dithering), `Ps1GteLight`, `Ps1GteProjection`, `Ps1Mdec`, `Ps1StrStream`, `Ps1Tim`, `Ps1Tmd`, `Ps1Vram`.

### PlayStation 2 (`WolEngine.PS2`, `Wol.Engine.Install.PS2`)
- `IPS2Disc : IDisposable` (`PS2Disc`): 2048-byte single/dual-layer DVD image reader with retail digest verification (`SectorSize`, `ImagePath`, `SystemIdentifier`, `VolumeIdentifier`, `SecondLayerStart`, `Sectors`, `VerifiedFiles`, `PathAt`, `SizeOf`, `ReadFile`, `Read`, `Verify`).
- `IPS2MovieAudio : IMovieSound` (`PS2MovieAudio`).
- Format owners: `PS2Catalog`, `PS2Elf`, `PS2Gs`, `PS2Movie`, `PS2ProgramStream`, `PS2Vag`. See [PS2 movie](ps2_movie.md).

### Super NES (`WolEngine.SNES`, `Wol.Engine.SNES`)
- `ISNESCartridge` (`SuperNintendoCartridge`): SFC/SMC/ZIP cartridge verification and LoROM/HiROM bank mapping (`ImagePath`, `InternalTitle`, `Map`, `Banks`).
- Hardware owners: `SnesColor`, `SnesVideo` (VRAM, CGRAM, OAM, PPU rendering). See [SNES cartridges](snes_cartridge.md).

---

## 9. Godot Runtime Autoloads & Services (`WolEngine`)

| Owner | Path | Responsibility |
|---|---|---|
| `SceneManager` | `runtime/SceneManager.cs` | Scene stack suspension/resume, transitions, and renderer-fenced node retirement. |
| `DisplaySettings` | `runtime/display/DisplaySettings.cs` | Resolution, VSync/FPS caps, AA, AF, render scale, HDR output, sprite/font scaling preferences (`user://settings.cfg`). |
| `DisplaySpace` | `runtime/display/DisplaySpace.cs` | Console 15-bit display-space blending under Forward+/Mobile (`rendering/wol/display_space_blending`). |
| `PixelArtScaler` | `runtime/display/PixelArtScaler.cs` | Load-time 2×/4×/8× Scale2x/AdvMAME sprite scaling and analytic AA font scaling; `RasterImage` <-> Godot `Image`/PNG codec. |
| `AudioDirector` / `AudioSettings` | `runtime/audio/` | Typed audio channel playback, volume/mono preferences, and mixer retirement. |
| `InputBindings` / `ControlsSettings` | `runtime/controls/` | Action rebinding, gamepad/keyboard persistence, and `SetVibration`. See [controls](controls.md). |
| `TextPresentation` | `runtime/ui/TextPresentation.cs` | Pending modal text stack, focus, dismissal, and spatial expiry. See [text presentation](text_presentation.md). |
| `BitmapFontAsset` / `ScreenGlyphAtlas` / `ScreenPolygonCanvas` | `runtime/ui/` | Scaled bitmap font rendering and screen-space polygon/glyph atlases. |
| `RiggedModel3D` | `runtime/models/RiggedModel3D.cs` | Godot skeleton/mesh/animation construction and glTF compilation from `RiggedModel`. |

---

## 10. Native GDExtension `ClassDB` Reference (`native/spatial.gdextension`)

All six native classes registered in `native/src/register.cpp`:

### `NativeDisplayModes` (`native/src/display_modes.cpp`)
- Static `supported_resolutions(driver, position, current_size)` -> monitor-supported resolution list (X11/XRandR/Wayland, CoreGraphics, Win32).

### `NativePs1AudioSandbox` (`native/src/ps1_audio_sandbox.cpp`)
- `load_executable(executable)`
- `write_memory(address, data)`, `read_memory(address, size)`, `read_word(address)`
- `add_return(address, result)`, `add_failure(address)`, `add_spu_transfer(set_address_routine, write_routine, resume_address)`
- `call(address, arguments, budget)`, `get_last_error()`
- `spu_write(index, value)`, `render(frames)`

### `NativePs2IopAudioSandbox` (`native/src/ps2_iop_audio_sandbox.cpp`)
- `load_module(module, arguments)`, `export_address(library, index)`
- `allocate(size)`, `write_memory(address, data)`, `read_memory(address, size)`, `read_word(address)`
- `call(address, arguments, budget)`, `render(frames)`
- `get_last_error()`, `get_log()`, `set_trace(enabled)`

### `NativePs2GraphicsLayout` (`native/src/ps2_graphics_layout.cpp`)
- Constants: `FORMAT_CT32`, `FORMAT_T8`, `FORMAT_T4`
- Static `pack(format, buffer_width, width, height, pixels)`
- Static `unpack(format, buffer_width, width, height, memory)`
- Static `upload(format, buffer_width, width, height, pixels, memory, offset)`
- Static `Palette(block, memory)`

### `VideoStreamSTR` / `VideoStreamPlaybackSTR` (`native/src/video_stream_str.cpp`)
- Properties: `start_sector` (`set_start_sector` / `get_start_sector`), `first_frame` (`set_first_frame` / `get_first_frame`), `audio_channel` (`set_audio_channel` / `get_audio_channel`)
- Methods: `get_frame()`, `get_frames_shown()`, `get_picture()`
- Signal: `frame_shown(number: int)`

### `AudioStreamXA` / `AudioStreamPlaybackXA` (`native/src/audio_stream_xa.cpp`)
- Properties: `file` (`set_file` / `get_file`), `interleave` (`set_interleave` / `get_interleave`), `file_number` (`set_file_number` / `get_file_number`), `channel` (`set_channel` / `get_channel`)
