#!/usr/bin/env python
"""Build the actual native owners and their Godot startup dependency index."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request

EnsureSConsVersion(4, 0)
# The managed API is a build dependency, compiled before consumer projects.
# Keep the editor's loaded API and the API copied into exports identical.
# This uses a private distribution; it never changes the registered SDK.
if ARGUMENTS.get("managed_api", "yes") == "yes":
    api_root = Path(Dir("#").abspath) / ".dependencies/godot-api"
    api_root.mkdir(parents=True, exist_ok=True)
    profile_file = api_root / "qualified.json"
    previous_profile = json.loads(profile_file.read_text()) if profile_file.exists() else {}
    editor_name = ARGUMENTS.get("godot_editor") or os.environ.get("GODOT_BIN") or shutil.which("godot-dotnet")
    if not editor_name:
        Exit("Set godot_editor to the Godot 4.7.2 .NET editor executable.")
    editor = Path(editor_name).resolve()
    if api_root in editor.parents:
        editor = Path(previous_profile.get("source_editor", ""))
    if not editor.is_file():
        Exit("Set godot_editor to the original Godot 4.7.2 .NET distribution.")
    version = subprocess.check_output([str(editor), "--version"], text=True).strip()
    if not version.startswith("4.7.2.stable.mono.") or "ed1daf0bf" not in version:
        Exit("Managed API qualification requires the pinned Godot 4.7.2 .NET editor (ed1daf0bf).")
    bundle = editor.parent
    source_api = bundle / "GodotSharp/Api"
    if not source_api.is_dir() and (bundle.parent / "Resources/GodotSharp/Api").is_dir():
        bundle = bundle.parent
        source_api = bundle / "Resources/GodotSharp/Api"
    if not source_api.is_dir():
        Exit("The selected editor must retain its GodotSharp/Api distribution directory.")
    patch = Path(File("#patches/godot-4.7.2-interop-pinning.patch").abspath)
    with editor.open("rb") as source:
        editor_hash = hashlib.file_digest(source, "sha256").hexdigest()
    inputs = dict(editor_sha256=editor_hash, patch_sha256=hashlib.sha256(patch.read_bytes()).hexdigest(), dotnet=subprocess.check_output(["dotnet", "--version"], text=True).strip())
    qualified_editor = api_root / "editor" / editor.relative_to(bundle)
    qualified = previous_profile.get("inputs") == inputs and bool(previous_profile.get("outputs")) and qualified_editor.is_file()
    if qualified:
        with qualified_editor.open("rb") as source:
            qualified = hashlib.file_digest(source, "sha256").hexdigest() == editor_hash
    if qualified:
        for name, digest in previous_profile["outputs"].items():
            output = api_root / name
            if not output.is_file():
                qualified = False
                break
            with output.open("rb") as source:
                if hashlib.file_digest(source, "sha256").hexdigest() != digest:
                    qualified = False
                    break
    if not qualified:
        archive = api_root / "godot-4.7.2-source.tar.gz"
        if not archive.exists():
            partial = archive.with_suffix(".download")
            urllib.request.urlretrieve("https://codeload.github.com/godotengine/godot/tar.gz/refs/tags/4.7.2-stable", partial)
            partial.replace(archive)
        with archive.open("rb") as source:
            if hashlib.file_digest(source, "sha256").hexdigest() != "e954996374cbd1cb5d72e0e3781cc537408e6ce73b010b12c6c2f308a820690a":
                Exit("The Godot source archive differs from the qualified 4.7.2 source.")
        source_root = api_root / "source/godot-4.7.2-stable"
        with tarfile.open(archive) as source:
            if source.pax_headers.get("comment") != "ed1daf0bf001b61586d9930840f2f1394092c079":
                Exit("The Godot source archive does not match the editor commit.")
            source.extractall(api_root / "source", members=[entry for entry in source.getmembers() if "/modules/mono/glue/GodotSharp/" in entry.name or entry.name in ("godot-4.7.2-stable/modules/mono/Directory.Build.props", "godot-4.7.2-stable/modules/mono/Directory.Build.targets")], filter="data")
        subprocess.run(["patch", "--batch", "-p1", "-i", str(patch)], cwd=source_root, check=True)
        mono = source_root / "modules/mono"
        (mono / "SdkPackageVersions.props").write_text("<Project><PropertyGroup><PackageVersion_GodotSharp>4.7.2</PackageVersion_GodotSharp><PackageVersion_GodotSharpEditor>4.7.2</PackageVersion_GodotSharpEditor></PropertyGroup></Project>\n")
        with tempfile.TemporaryDirectory(prefix="wol-godot-api-") as generation_directory:
            subprocess.run([str(editor), "--headless", "--generate-mono-glue", str(mono / "glue"), "--quit"], cwd=generation_directory, check=True)
        project_root = mono / "glue/GodotSharp"
        for configuration in ("Debug", "Release"):
            subprocess.run(["dotnet", "build", str(project_root / "GodotSharpEditor/GodotSharpEditor.csproj"), "-c", configuration, "-p:GeneratePackageOnBuild=false"], check=True)
        # Copy the distribution before replacing only its freshly built API.
        # Preserve the editor's own resolver layout on each supported host.
        shutil.copytree(bundle, api_root / "editor", dirs_exist_ok=True)
        installed_api = api_root / "editor" / source_api.relative_to(bundle)
        for configuration in ("Debug", "Release"):
            public_api = api_root / "api" / configuration
            public_api.mkdir(parents=True, exist_ok=True)
            for assembly in ("GodotSharp", "GodotSharpEditor"):
                output_root = project_root / assembly / "bin" / configuration
                if not (output_root / (assembly + ".dll")).is_file():
                    Exit("The managed API build did not produce " + assembly + " for " + configuration + ".")
                for extension in ("dll", "pdb", "xml"):
                    source = output_root / (assembly + "." + extension)
                    if source.exists():
                        shutil.copyfile(source, public_api / source.name)
                        shutil.copyfile(source, installed_api / configuration / source.name)
        outputs = {}
        for root in (api_root / "api", installed_api):
            for assembly in root.glob("*/GodotSharp*.dll"):
                with assembly.open("rb") as source:
                    outputs[assembly.relative_to(api_root).as_posix()] = hashlib.file_digest(source, "sha256").hexdigest()
        outputs[qualified_editor.relative_to(api_root).as_posix()] = editor_hash
        profile_file.write_text(json.dumps(dict(inputs=inputs, source_editor=str(editor), executable=str(qualified_editor), outputs=outputs), sort_keys=True, indent=2) + "\n")
    if qualified and previous_profile.get("executable") != str(qualified_editor):
        previous_profile.update(executable=str(qualified_editor), source_editor=str(editor))
        profile_file.write_text(json.dumps(previous_profile, sort_keys=True, indent=2) + "\n")
    print("Qualified Godot editor: " + str(qualified_editor))

# .dependencies/godot-cpp is the gitlink pinned to godot-4.3-stable:
# fbbf9ec4efd8f1055d00edb8d926eef8ba4c2cce, the minimum supported engine ABI.
ARGUMENTS.setdefault("target", "template_release")
ARGUMENTS.setdefault("build_profile", File("#native/build_profile.json").abspath)
ARGUMENTS.setdefault("silence_msvc", "no")
if ARGUMENTS.get("platform") == "web":
    ARGUMENTS.setdefault("threads", "no")
with open(File("#.dependencies/godot-cpp/gdextension/extension_api.json").abspath, encoding="utf-8") as source:
    header = json.load(source)["header"]
if (header["version_major"], header["version_minor"]) != (4, 3):
    Exit("Initialize the pinned Godot 4.3 godot-cpp submodule before building.")

env = SConscript(".dependencies/godot-cpp/SConstruct")
if env["target"] != "template_release" or env["precision"] != "single":
    Exit("This project uses the qualified single-precision template_release native libraries.")
# The returned SDK environment owns both SDK and application compilation.
if env.get("is_msvc", False):
    env.Append(CXXFLAGS=["/fp:strict"])
else:
    env.Append(CXXFLAGS=["-ffp-contract=off", "-fno-fast-math"])
if env["platform"] == "web":
    if env["threads"]:
        Exit("The configured Web preset requires threads=no.")
    version = subprocess.check_output([env.subst("$CXX"), "--version"], env=env["ENV"], text=True)
    if re.search(r"\b3\.1\.64\b", version) is None:
        Exit("Web side modules require the qualified Emscripten 3.1.64 toolchain.")
    # Replace the 4.3 SDK's SIDE_MODULE=1, preserving the actual entry point.
    env["CPPFLAGS"] = [flag for flag in env.get("CPPFLAGS", []) if not str(flag).startswith("-sSIDE_MODULE=")]
    env["LINKFLAGS"] = [flag for flag in env.get("LINKFLAGS", []) if not str(flag).startswith("-sSIDE_MODULE=")]
    env.Append(CPPFLAGS=["-sSIDE_MODULE=2"])
    env.Append(LINKFLAGS=["-sSIDE_MODULE=2", '-sEXPORTED_FUNCTIONS=["_spatial_library_init"]'])
env.Append(CPPPATH=[env.Dir("#native/src")])
# Native monitor mode enumeration is optional on Linux development hosts. It
# reports only the current mode if those platform SDK headers are unavailable.
if env["platform"] == "linux":
    try:
        display_flags = subprocess.run(["pkg-config", "--cflags", "--libs", "x11", "xrandr", "wayland-client"], capture_output=True, text=True)
        if display_flags.returncode == 0:
            env.MergeFlags(display_flags.stdout)
            env.Append(CPPDEFINES=["WOL_LINUX_DISPLAY_MODES"])
    except FileNotFoundError:
        pass
elif env["platform"] == "macos":
    # Only a desktop enumerates its displays; a phone has one screen and knows its size.
    env.Append(FRAMEWORKS=["CoreGraphics", "CoreFoundation"])
    env.Append(CPPDEFINES=["WOL_APPLE_DISPLAY_MODES"])
elif env["platform"] == "windows":
    env.Append(LIBS=["user32"])

objects = [env.SharedObject(target="#.godot/native_objects/" + env["suffix"].lstrip(".") + "/" + source.name.rsplit(".", 1)[0] + env.subst("$SHOBJSUFFIX"), source=source) for source in Glob("native/src/*.cpp")]
# The vendored PlayStation SPU DSP (BSD-3-Clause; see native/src/ps1_spu/LICENSE) predates explicit standard includes.
vendor = env.Clone()
if vendor.get("is_msvc", False):
    vendor.Append(CCFLAGS=["/FIcstdint", "/FIalgorithm", "/FIcstdio"])
else:
    vendor.Append(CCFLAGS=["-include", "cstdint", "-include", "algorithm", "-include", "cstdio", "-w"])
objects += [vendor.SharedObject(target="#.godot/native_objects/" + env["suffix"].lstrip(".") + "/ps1_spu_" + source.name.rsplit(".", 1)[0] + vendor.subst("$SHOBJSUFFIX"), source=source) for source in Glob("native/src/ps1_spu/*.cpp")]
library = env.SharedLibrary("#native/bin/libspatial" + env["suffix"] + env["SHLIBSUFFIX"], source=objects)
# Godot 4.3 parses autoloads before its first filesystem scan. This normal
# ignored engine index makes native types available before that first parse.
# It declares a dependency; it contains no script facade or fallback.
env.Tool("textfile")
# A consumer embeds this checkout as a pinned addon. Write its startup index
# before autoload parsing, using the same manifest and native implementation.
consumer_root = Path(ARGUMENTS.get("game_root", Dir("#").abspath)).resolve()
descriptor = Path(File("#native/spatial.gdextension").abspath)
try:
    resource_path = descriptor.relative_to(consumer_root).as_posix()
except ValueError:
    Exit("game_root must contain this engine checkout (for example addons/wol_engine).")
extension_index = File(str(consumer_root / ".godot/extension_list.cfg"))
extensions = {"res://" + resource_path}
if extension_index.exists():
    with open(extension_index.abspath, encoding="utf-8") as previous:
        extensions.update(line.rstrip("\r\n") for line in previous if line.rstrip("\r\n"))
index = env.Textfile(extension_index, [Value("\n".join(sorted(extensions)) + "\n")], TEXTFILESUFFIX="", LINESEPARATOR="\n")
Depends(index, [library, File("#native/spatial.gdextension")])
# Do not ship a nested project.godot in consumers: Godot skips that subtree.
# Only standalone engine validation needs a generated project host.
standalone_project = []
if consumer_root == Path(Dir("#").abspath).resolve():
    standalone_project = env.Textfile(File("#project.godot"), [Value(
        'config_version=5\n[application]\nconfig/name="WoL Shared Engine"\n'
        'config/features=PackedStringArray("4.7", "C#", "Forward Plus")\n'
        'config/icon="res://runtime/branding/wol_icon.png"\n'
        'boot_splash/show_image=true\nboot_splash/image="res://runtime/branding/wol_splash.png"\n'
        'boot_splash/bg_color=Color(0, 0, 0, 1)\nboot_splash/stretch_mode=1\nboot_splash/use_filter=true\n'
        '[autoload]\nSceneManager="*res://runtime/SceneManager.cs"\n'
        '[dotnet]\nproject/assembly_name="WolEngine"\n'
        '[display]\ndisplay_server/driver.linuxbsd="wayland"\n'
        'window/hdr/request_hdr_output=true\n'
        '[rendering]\nrendering_device/driver.windows="d3d12"\n'
        'viewport/hdr_2d=true\nrenderer/rendering_method="forward_plus"\n'
        'renderer/rendering_method.mobile="mobile"\n'
    )], TEXTFILESUFFIX="", LINESEPARATOR="\n")
Default(library, index, standalone_project)
