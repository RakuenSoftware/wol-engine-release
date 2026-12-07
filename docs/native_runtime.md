# Native runtime owners

The native library implements native display-mode enumeration, PlayStation 1/2 audio sandboxes, PlayStation 2 Graphics Synthesizer memory layout, and STR/XA media playback. C# consumers use those owners directly through Godot `ClassDB`. Native C++ retains performance-sensitive and hardware-layout operations; managed owning types retain construction, state, and callback lifecycles.

`NativePs2GraphicsLayout` owns the PlayStation 2 Graphics Synthesizer's memory layout: it packs a rectangle of pixels into the bytes local memory holds and reads that rectangle back out of them, for the PSMCT32 and PSMT4 storage formats the retail content uses. It is a layout, not a memory: nothing is kept between calls, and the rectangle starts at the buffer's first page. A texture uploaded in one format and sampled in another is converted by packing it in the first and unpacking it in the second. `upload` writes a rectangle into local memory the way a host transfer does: the pixels land where the layout puts them and the memory keeps everything else it held, so a rectangle narrower than its buffer leaves the pages it does not fill as they were. Installers reach the native owner through `ClassDB`.

## Build before importing

Initialize the pinned SDK, install SCons, and build the host library before opening/importing a clean project:

```sh
git submodule update --init --recursive
python3 -m venv ~/.cache/wol-native-build
~/.cache/wol-native-build/bin/python -m pip install scons==4.11.1
~/.cache/wol-native-build/bin/python -m SCons platform=linux target=template_release arch=x86_64 precision=single -j4
godot-dotnet --headless --editor --import --path .
```

On Windows, use Python with SCons 4.11.1 and an installed C++17 toolchain, then run the same SCons command with `platform=windows`. The SDK selects MSVC by default; `use_mingw=yes` selects MinGW. MSVC uses `/fp:strict`; GCC/Clang disable contraction and fast math. Desktop selectors for debug/release both use the qualified single-precision `template_release` library.

`.dependencies/godot-cpp` is pinned to Godot 4.3 commit `fbbf9ec4efd8f1055d00edb8d926eef8ba4c2cce`. The build profile limits generated bindings to the owners' actual engine dependencies. SDK source lives in a hidden directory so the editor/exporter does not import it. Native objects and the standard extension startup index live under ignored `.godot/`; shared libraries live under ignored `native/bin/`.

For a consumer embedded at `addons/wol_engine`, build from the game root using `python -m SCons -C addons/wol_engine game_root=../..` with the same platform/target options. The descriptor resolves its libraries relative to its own directory.

The build generates the selected project's `.godot/extension_list.cfg` through the standard SCons Textfile operation and preserves other descriptor entries. Godot 4.3 needs this index before its first autoload parse; loading the descriptor from a script is too late. Rebuild after removing `.godot/`, then import. Run different Godot versions from separate project/import caches.

## Web and packages

The retained native-only browser toolchain uses Godot 4.3's extension-enabled, non-threaded Web templates and Emscripten 3.1.64. Build the host library first so the export editor can parse native types, activate that Emscripten toolchain, and build:

```sh
~/.cache/wol-native-build/bin/python -m SCons platform=web target=template_release arch=wasm32 precision=single threads=no -j4
```

The Web preset keeps extensions enabled and threads disabled. Its side module uses `SIDE_MODULE=2` and explicitly exports the library entry point; retaining all unused SDK bindings can reference classes absent from a Web build. Full browser exports need the matching extension-enabled templates. A PCK-only export does not copy physical native libraries. The existing pack validator stages only manifest-declared libraries for its actual host before starting the pack from an empty directory; it does not fabricate platform features or use source scripts as fallback. Distribute `native/THIRD_PARTY_NOTICES.txt` with the library.

## Mobile platforms

Android and iOS builds cross-compile the same owners, so a game vendoring the engine's runtime keeps its native types on a phone.

Android is built with the NDK's Clang toolchain. The SDK's Godot-C++ port finds the NDK through `ANDROID_HOME`, which resolves a fixed NDK version under the SDK root; an empty `ANDROID_HOME` selects `ANDROID_NDK_ROOT` directly, so the NDK version is the builder's to choose:

```sh
ANDROID_NDK_ROOT="$NDK_ROOT" python scripts/package_runtime.py android-arm64 --output dist/sdk
```

The library is `native/bin/libspatial.android.template_release.arm64.so`, built for API 21 and linked against the NDK's `libc++_shared.so`, which the Android runtime ships. The descriptor's `android.debug.arm64` and `android.release.arm64` entries name it; Godot resolves the entry by its feature tags and loads the file name from the application's native library directory when the descriptor's own path is not a file.

iOS builds the same library with Xcode's toolchain on macOS:

```sh
python scripts/package_runtime.py ios-arm64 --output dist/sdk
```

The library is `native/bin/libspatial.ios.template_release.arm64.dylib`, named by the descriptor's `ios.debug.arm64` and `ios.release.arm64` entries.

An exported application carries the mobile library as a native shared object, not as a project resource: the Android exporter places it in the application's `lib/<abi>` directory, and the iOS exporter turns it into a framework that the application bundle holds in its `Frameworks` directory, where the runtime finds it by the name the descriptor gives. A consumer that ships the engine on a phone registers that shared object in its export plugin; the engine's own desktop packaging copies the library beside the descriptor.

## Preserve the contract

Keep scalar/packed-vector precision boundaries and deterministic ordering explicit; do not enable fast math to improve timing.

Use existing runnable validators for graphics layout, audio sandboxes, movie/XA playback, field presentation, startup, and SDK packages. Logic checks run headlessly; actual rendering uses an isolated display runner. Logs, comparison captures, timing tables, and state snapshots stay outside Git.

Managed runtime builds require the .NET editor and SDK described in the repository README. Native Web side-module instructions apply only to the C++ extension; Godot 4 does not support exporting the C# runtime to Web.

World events and combat execute through the managed typed owners described in
[world events](world_events.md). The native library has no generic world-path
interpreter, property-bag mutation bridge or program freezer. Spatial, rendering
and other numerical owners retain their existing native implementations.
