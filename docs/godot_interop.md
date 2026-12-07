# Godot managed interop qualification

Large event catalogs exposed native crashes during background collection and
collection finalization in the stock Godot 4.7.2 .NET API. A direct crash dump
identified a native collection destructor clearing a managed field at an
inaccessible address. Inspecting the installed API's IL showed an unmanaged
callback receiving an interior pointer obtained through `CustomUnsafe.AsPointer`,
without a pinned managed reference. Collection disposal calls this boundary
with fields of managed objects, so the generator's assumption that these
interop structs reside on the stack is insufficient.

`patches/godot-4.7.2-interop-pinning.patch` changes the existing Godot callback
generator to hold each by-reference interop argument in a `fixed` scope through
the call. It preserves callback order, signatures and native ABI. The source
is [Godot 4.7.2](https://github.com/godotengine/godot/tree/4.7.2-stable/modules/mono/glue/GodotSharp);
its MIT license is included beside the patch.

The same SDK patch keeps basic-plane UTF-32 string conversion in the existing
marshaling method, allocating only the returned managed string. Supplementary
scalars, invalid scalar input and other byte orders retain the standard decoder.
This avoids allocating a decoder fallback buffer for every event symbol read.

Background GC remains enabled. Forced collections stay confined to diagnostic
contracts. The event representation and allocation costs require separate work.

## Build and qualification

The engine's SCons build prepares this dependency before managed compilation:

```sh
python -m SCons platform=linux target=template_release arch=x86_64 precision=single -j4
dotnet build
export GODOT_BIN="$(python -c 'import json; print(json.load(open(".dependencies/godot-api/qualified.json"))["executable"])')"
"$GODOT_BIN" --headless --path . res://scripts/godot_interop_contracts.tscn -- --additional-api=.dependencies/godot-api/api/Release/GodotSharp.dll
dotnet run --project tests/domain/DomainContracts.csproj
"$GODOT_BIN" --headless --path . res://scripts/engine_contracts.tscn
```

Set `godot_editor=/path/to/editor` if the original editor is not registered as
`godot-dotnet`. The source archive is pinned by SHA-256 and editor commit. The
build applies the patch, generates the matching API and compiles Debug and
Release APIs, including the editor API. It prepares an isolated editor copy
and common managed references under the ignored `.dependencies/godot-api`.
Verified output hashes and input versions allow later builds to reuse them.
The installed SDK used by other projects remains unchanged. `managed_api=no`
selects native-only building; it does not provide a replacement managed API.

A consumer imports `addons/wol_engine/GodotApi.props` and builds the extension
with `game_root` pointing at its project. The shared configuration replaces
implicit stock API references, so managed publish copies the same corrected
Release API. Launch development sessions and tests with `GODOT_BIN` from the
build profile: an editor can load its own API assembly independently of the
project reference. This is development setup; players' disc installation does
not download or compile an SDK.

The interop contract checks the actual loaded API for pinned managed interiors
in array, dictionary and Variant destruction, then exercises collection
allocation/finalization alongside bounded concurrent compaction. Its optional
`--additional-api` argument also checks an API intended for export. It rejects
the stock unpinned API before running stress. A short stress run can pass on an
affected SDK because the race is intermittent. Forced collection belongs only
to this diagnostic contract.

The contract also checks ASCII, Japanese, basic-plane boundaries, supplementary
characters and the native constructor's NUL termination, and bounds repeated
symbol reads to the returned string allocation.

CI uses the corrected editor, checks both API configurations, and verifies the
consumer's managed publish output against the corrected Release DLL. This is
managed dependency qualification; rendered gameplay and platform export
qualification remain separate requirements.

Event construction uses the pinned SDK’s public `Variant.CopyNativeVariant()` and read-only `godot_array.Elements` view to identify already-consolidated operation buffers. `GodotApi.props` enables the scoped unsafe block for consumers compiling engine sources. The compiler only converts the borrowed pointer to an identity key; it does not write through it. Native Variant leases and retained managed Array owners keep the buffers alive, and the identity index is discarded before construction returns. Compiled execution contracts preserve scalar types, signed zero, neighboring floats and dictionary order.
