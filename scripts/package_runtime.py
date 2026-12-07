#!/usr/bin/env python3
"""Build the versioned binary SDK consumed at res://addons/wol_engine/."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile


class RuntimePackage:
    GODOT = "4.7.2"
    SOURCE_SUFFIXES = {".c", ".cpp", ".cc", ".cxx", ".hpp", ".h", ".hxx", ".pdb", ".csproj", ".sln", ".gd", ".gdshader", ".gdshaderinc", ".glsl", ".hlsl", ".shader", ".py", ".sh", ".ps1", ".js", ".ts", ".rs", ".map", ".snupkg"}
    TARGETS = {"linux-x64": ("linux", "x86_64", "so"),
               "windows-x64": ("windows", "x86_64", "dll"),
               "macos-universal": ("macos", "universal", "dylib"),
               "android-arm64": ("android", "arm64", "so"),
               "ios-arm64": ("ios", "arm64", "dylib")}

    #: The hosts each target may be built on. Android cross-compiles from Linux or macOS;
    #: iOS needs Xcode, and so macOS.
    HOSTS = {"linux-x64": ("Linux",), "windows-x64": ("Windows",), "macos-universal": ("Darwin",),
             "android-arm64": ("Linux", "Darwin"), "ios-arm64": ("Darwin",)}
    #: The native library the build host itself can load, for the targets it cannot.
    HOST_NATIVE = {"Linux": ("linux", "x86_64", "so"), "Darwin": ("macos", "universal", "dylib")}

    def __init__(self, args):
        self.args = args
        self.root = Path(__file__).resolve().parents[1]
        self.cache = Path.home() / ".cache/wol-runtime-tools" / self.GODOT
        self.cache.mkdir(parents=True, exist_ok=True)

    def run(self, *command, cwd=None, env=None):
        print("+", " ".join(map(str, command)), flush=True)
        environment = dict(os.environ)
        if env:
            environment.update(env)
        subprocess.run(list(map(str, command)), cwd=cwd or self.root, check=True, env=environment)

    def update_resources(self):
        """Publish resource-only SDK updates without rebuilding unchanged platform binaries."""
        commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root, text=True).strip()
        output = Path(self.args.output).resolve()
        output.mkdir(parents=True, exist_ok=True)
        targets = set()
        base_commit = None
        resources = {"runtime/branding/" + p.name: p.read_bytes()
                     for p in (self.root / "runtime/branding").iterdir() if p.is_file()}
        if not resources or any(Path(name).suffix not in (".png", ".svg", ".md") for name in resources):
            raise RuntimeError("The branding update may contain artwork and its documentation only")
        for archive in sorted(Path(self.args.resources_from).glob("*.zip")):
            with archive.open("rb") as stream:
                if hashlib.file_digest(stream, "sha256").hexdigest() != archive.with_suffix(".zip.sha256").read_text().split()[0]:
                    raise RuntimeError("Base SDK checksum mismatch")
            with zipfile.ZipFile(archive) as original:
                manifest = json.loads(original.read("RUNTIME.json"))
                target = manifest["target"]
                if target not in self.TARGETS or target in targets or manifest["godot"] != self.GODOT:
                    raise RuntimeError("Provide each qualified SDK exactly once")
                targets.add(target)
                if base_commit is None:
                    base_commit = manifest["commit"]
                    changed = subprocess.check_output(["git", "diff", "--name-only", base_commit, "HEAD", "--",
                        "runtime", "native", "patches", "GodotApi.props", "WolEngine.csproj", "global.json"], cwd=self.root, text=True).splitlines()
                    if any(not name.startswith("runtime/branding/") for name in changed):
                        raise RuntimeError("Binary implementation/build dependencies changed; use a full native SDK build")
                    project_diff = subprocess.check_output(["git", "diff", "--unified=0", base_commit, "HEAD", "--", "SConstruct"], cwd=self.root, text=True)
                    for line in project_diff.splitlines():
                        if line.startswith(("+", "-")) and not line.startswith(("+++", "---")):
                            if not line[1:].lstrip().startswith(("'config/icon=", "'boot_splash/")):
                                raise RuntimeError("Native build configuration changed; use a full native SDK build")
                elif manifest["commit"] != base_commit:
                    raise RuntimeError("Base SDK revisions differ")
                if set(original.namelist()) != set(manifest["files"]) | {"RUNTIME.json"}:
                    raise RuntimeError("Base SDK file list mismatch")
                manifest["binary_commit"] = manifest.get("binary_commit", manifest["commit"])
                manifest["base_release"] = "runtime-" + manifest["commit"]
                manifest["commit"] = commit
                manifest["release"] = "https://github.com/" + self.args.release_repository + "/releases/tag/resources-" + commit
                destination = output / f"wol-engine-{commit}-{target}.zip"
                with zipfile.ZipFile(destination, "w", zipfile.ZIP_DEFLATED) as updated:
                    for name, expected in manifest["files"].copy().items():
                        path = Path(name)
                        if path.is_absolute() or ".." in path.parts:
                            raise RuntimeError("Unsafe base SDK path")
                        data = original.read(name)
                        if path.suffix.lower() in self.SOURCE_SUFFIXES or path.suffix.lower() == ".cs" and data.strip():
                            raise RuntimeError("Base SDK contains implementation/development files; build a new native SDK")
                        if hashlib.sha256(data).hexdigest() != expected:
                            raise RuntimeError("Base SDK file checksum mismatch: " + name)
                        if name not in resources:
                            updated.writestr(original.getinfo(name), data)
                    for name, data in resources.items():
                        updated.writestr(name, data)
                        manifest["files"][name] = hashlib.sha256(data).hexdigest()
                    updated.writestr("RUNTIME.json", json.dumps(manifest, indent=2) + "\n")
            with destination.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            destination.with_suffix(".zip.sha256").write_text(digest + "  " + destination.name + "\n", encoding="utf-8", newline="\n")
            print("RESOURCE_SDK_OK:", target, "unchanged platform binaries from", manifest["binary_commit"], flush=True)
        if targets != set(self.TARGETS):
            raise RuntimeError("Every base SDK is required")

    def build(self):
        native_platform, arch, extension = self.TARGETS[self.args.target]
        if platform.system() not in self.HOSTS[self.args.target]:
            raise RuntimeError("Runtime SDKs are built on their qualified CI hosts.")
        if self.args.godot:
            editor = Path(self.args.godot).resolve()
        else:
            slug = {"Linux": "linux_x86_64", "Windows": "win64", "Darwin": "macos.universal"}[platform.system()]
            filename = f"Godot_v{self.GODOT}-stable_mono_{slug}.zip"
            base = f"https://github.com/godotengine/godot/releases/download/{self.GODOT}-stable/"
            sums = urllib.request.urlopen(base + "SHA512-SUMS.txt").read().decode()
            expected = next(line.split()[0] for line in sums.splitlines() if line.endswith(filename))
            archive = self.cache / filename
            if not archive.exists():
                urllib.request.urlretrieve(base + filename, archive)
            with archive.open("rb") as source:
                if hashlib.file_digest(source, "sha512").hexdigest() != expected:
                    raise RuntimeError("Official editor checksum mismatch")
            distribution = self.cache / slug
            with zipfile.ZipFile(archive) as packed:
                for entry in packed.infolist():
                    path = Path(entry.filename)
                    if path.is_absolute() or ".." in path.parts:
                        raise RuntimeError("Unsafe editor archive path")
                    if entry.is_dir():
                        continue
                    destination = distribution / path
                    destination.parent.mkdir(parents=True, exist_ok=True)
                    destination.write_bytes(packed.read(entry))
                    if entry.external_attr >> 16:
                        destination.chmod((entry.external_attr >> 16) & 0o777)
            pattern = {"Linux": "*mono_linux.x86_64", "Windows": "*mono_win64.exe", "Darwin": "Contents/MacOS/Godot"}[platform.system()]
            editor = next(distribution.rglob(pattern))
            editor.chmod(editor.stat().st_mode | 0o111)
        if not self.args.skip_native:
            command = [sys.executable, "-m", "SCons", f"platform={native_platform}", f"arch={arch}",
                       "target=template_release", "debug_symbols=no", "precision=single", f"godot_editor={editor}"]
            environment = {}
            if native_platform == "android":
                # Godot-C++ resolves the NDK through ANDROID_HOME's fixed layout, or through
                # ANDROID_NDK_ROOT when ANDROID_HOME is empty. An empty ANDROID_HOME takes the
                # NDK root as it is, so the builder chooses the NDK version.
                ndk = os.environ.get("ANDROID_NDK_ROOT")
                if not ndk:
                    raise RuntimeError("Set ANDROID_NDK_ROOT to the NDK the Android library is built with.")
                environment = {"ANDROID_HOME": "", "ANDROID_NDK_ROOT": ndk}
                command.append("ANDROID_HOME=")
            command.append("-j4")
            self.run(*command, env=environment)
        # A phone's library cannot be loaded by the build host, so the boundary probe below runs
        # against the host's own library, which the same descriptor names.
        host_native = None
        if native_platform in ("android", "ios"):
            host_platform, host_arch, host_extension = self.HOST_NATIVE[platform.system()]
            self.run(sys.executable, "-m", "SCons", f"platform={host_platform}", f"arch={host_arch}",
                     "target=template_release", "debug_symbols=no", "precision=single", f"godot_editor={editor}", "-j4")
            host_native = self.root / f"native/bin/libspatial.{host_platform}.template_release.{host_arch}.{host_extension}"
            if not host_native.is_file():
                raise RuntimeError("Missing host native runtime: " + str(host_native))
        api = self.root / ".dependencies/godot-api"
        profile = json.loads((api / "qualified.json").read_text())
        qualified = Path(profile["executable"])
        editor_root = api / "editor"
        editor_relative = qualified.relative_to(editor_root)
        binary = self.root / f"native/bin/libspatial.{native_platform}.template_release.{arch}.{extension}"
        if not binary.is_file():
            raise RuntimeError("Missing native runtime: " + str(binary))
        output = Path(self.args.output).resolve()
        if output.exists() and any(output.iterdir()):
            raise RuntimeError("Choose an empty output directory")
        output.mkdir(parents=True, exist_ok=True)
        self.run("dotnet", "run", "--project", self.root / "tests/core/CoreContracts.csproj", "-c", "Release")
        self.run("dotnet", "run", "--project", self.root / "tests/ps1/PS1Contracts.csproj", "-c", "Release")
        self.run("dotnet", "run", "--project", self.root / "tests/ps2/PS2Contracts.csproj", "-c", "Release")
        self.run("dotnet", "run", "--project", self.root / "tests/snes/SNESContracts.csproj", "-c", "Release")
        # Generate the library at the consumer's addon resource paths, rather than the engine project's paths.
        with tempfile.TemporaryDirectory(prefix="wol-runtime-", dir=self.cache) as temp:
            stage = Path(temp)
            addon = stage / "addons/wol_engine"
            shutil.copytree(self.root / "runtime", addon / "runtime")
            shutil.copytree(self.root / "core", stage / "core", ignore=shutil.ignore_patterns("bin", "obj"))
            shutil.copy2(self.root / "GodotApi.props", addon / "GodotApi.props")
            for configuration in ("Debug", "Release"):
                destination = addon / ".dependencies/godot-api/api" / configuration
                destination.mkdir(parents=True)
                for dll in (api / "api" / configuration).glob("*.dll"):
                    shutil.copy2(dll, destination / dll.name)
            shutil.copy2(self.root / "global.json", stage / "global.json")
            (stage / "WolEngine.csproj").write_text('''<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading>
    <Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <DebugType>none</DebugType><DebugSymbols>false</DebugSymbols><EmbedAllSources>false</EmbedAllSources>
    <PathMap>$(MSBuildProjectDirectory)=/_/engine</PathMap>
    <AssemblyName>WolEngine</AssemblyName><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>
  <ItemGroup><Compile Include="addons/wol_engine/runtime/**/*.cs" /><ProjectReference Include="core/WolEngine.Core.csproj" /></ItemGroup>
  <Import Project="addons/wol_engine/GodotApi.props" />
</Project>
''')
            for configuration, packaged in (("Debug", "Debug"), ("ExportRelease", "Release")):
                self.run("dotnet", "build", "WolEngine.csproj", "-c", configuration, "--nologo", cwd=stage)
                destination = output / "managed" / packaged
                destination.mkdir(parents=True)
                shutil.copy2(stage / f".godot/mono/temp/bin/{configuration}/WolEngine.dll", destination)
                portable = output / "portable" / packaged
                portable.mkdir(parents=True)
                shutil.copy2(stage / f".godot/mono/temp/bin/{configuration}/WolEngine.Core.dll", portable)
            # Each console's own surface is a portable assembly of its own: a game that is not for that console never
            # references it.
            for console in ("PS1", "PS2", "SNES"):
                for configuration, packaged in (("Debug", "Debug"), ("Release", "Release")):
                    self.run("dotnet", "build", f"core/{console}/WolEngine.{console}.csproj", "-c", configuration, "--nologo", cwd=stage)
                    portable = output / "portable" / packaged
                    portable.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(stage / f"core/{console}/bin/{configuration}/net10.0/WolEngine.{console}.dll", portable)
        shutil.copy2(self.root / "distribution/WolEngine.Core.props", output / "portable/WolEngine.Core.props")
        shutil.copy2(self.root / "distribution/WolEngine.PS1.props", output / "portable/WolEngine.PS1.props")
        shutil.copy2(self.root / "distribution/WolEngine.PS2.props", output / "portable/WolEngine.PS2.props")
        shutil.copy2(self.root / "distribution/WolEngine.SNES.props", output / "portable/WolEngine.SNES.props")
        for resource in (self.root / "runtime").rglob("*"):
            if not resource.is_file():
                continue
            destination = output / "runtime" / resource.relative_to(self.root / "runtime")
            destination.parent.mkdir(parents=True, exist_ok=True)
            if resource.suffix == ".cs":
                destination.write_text("\n")  # Godot resource identity, with no implementation text.
            else:
                shutil.copy2(resource, destination)
        (output / "native/bin").mkdir(parents=True)
        shutil.copy2(binary, output / "native/bin" / binary.name)
        shutil.copy2(self.root / "native/spatial.gdextension", output / "native/spatial.gdextension")
        shutil.copy2(self.root / "GodotApi.props", output / "GodotApi.props")
        shutil.copy2(self.root / "distribution/WolEngine.props", output / "WolEngine.props")
        for configuration in ("Debug", "Release"):
            destination = output / ".dependencies/godot-api/api" / configuration
            destination.mkdir(parents=True)
            for dll in (api / "api" / configuration).glob("*.dll"):
                shutil.copy2(dll, destination / dll.name)
        # Build-time tools only: retain the qualified editor layout but never its API sources or SDK source cache.
        editor_destination = output / "editor"
        if platform.system() == "Darwin":
            # Keep a real app bundle and renew its signature after replacing the managed API.
            editor_destination /= "Godot.app/Contents"
        shutil.copytree(editor_root, editor_destination, ignore=shutil.ignore_patterns("*.pdb", "*.xml", "*.snupkg"))
        (output / "licenses").mkdir()
        shutil.copy2(self.root / "LICENSE", output / "licenses/WOL-ENGINE-LICENSE.txt")
        shutil.copy2(self.root / "native/THIRD_PARTY_NOTICES.txt", output / "licenses/WOL-THIRD-PARTY-NOTICES.txt")
        shutil.copy2(self.root / "native/src/ps1_spu/LICENSE", output / "licenses/PS1-SPU-LICENSE.txt")
        with tarfile.open(api / "godot-4.7.2-source.tar.gz") as source:
            for name in ("LICENSE.txt", "COPYRIGHT.txt"):
                notice = source.extractfile("godot-4.7.2-stable/" + name)
                if notice is None:
                    raise RuntimeError("Missing Godot notice: " + name)
                (output / "licenses" / ("GODOT-" + name)).write_bytes(notice.read())
            if platform.system() == "Darwin":
                entitlements = source.extractfile("godot-4.7.2-stable/misc/dist/macos/editor.entitlements")
                if entitlements is None:
                    raise RuntimeError("Missing Godot editor entitlements")
                signing = self.cache / "editor.entitlements"
                signing.write_bytes(entitlements.read())
                self.run("codesign", "--force", "--deep", "--sign", "-", "--options=runtime",
                         "--entitlements", signing, output / "editor/Godot.app")
                self.run("codesign", "--verify", "--deep", "--strict", output / "editor/Godot.app")
                editor_relative = Path("Godot.app/Contents") / editor_relative
        # Exercise the binary-only consumer boundary before publishing any SDK.
        with tempfile.TemporaryDirectory(prefix="wol-binary-probe-", dir=self.cache) as temp:
            stage = Path(temp)
            addon = stage / "addons/wol_engine"
            shutil.copytree(output / "runtime", addon / "runtime")
            shutil.copytree(output / "native", addon / "native")
            if host_native:
                shutil.copy2(host_native, addon / "native/bin" / host_native.name)
            (stage / ".godot").mkdir()
            (stage / ".godot/extension_list.cfg").write_text("res://addons/wol_engine/native/spatial.gdextension\n")
            shutil.copy2(self.root / "global.json", stage / "global.json")
            (stage / "RuntimeProbe.csproj").write_text(f'''<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><EnableDynamicLoading>true</EnableDynamicLoading></PropertyGroup>
  <Import Project="{output.as_posix()}/WolEngine.props" />
  <Import Project="{output.as_posix()}/portable/WolEngine.PS1.props" />
  <Import Project="{output.as_posix()}/GodotApi.props" />
</Project>
''')
            (stage / "project.godot").write_text('''config_version=5
[application]
run/main_scene="res://probe.tscn"
config/icon="res://addons/wol_engine/runtime/branding/wol_icon.png"
boot_splash/show_image=true
boot_splash/image="res://addons/wol_engine/runtime/branding/wol_splash.png"
boot_splash/bg_color=Color(0, 0, 0, 1)
boot_splash/stretch_mode=1
boot_splash/use_filter=true
[autoload]
Bootstrap="*res://RuntimeProbe.cs"
DisplaySettings="*res://addons/wol_engine/runtime/display/DisplaySettings.cs"
SceneManager="*res://addons/wol_engine/runtime/SceneManager.cs"
InputBindings="*res://addons/wol_engine/runtime/controls/InputBindings.cs"
[dotnet]
project/assembly_name="RuntimeProbe"
''')
            (stage / "probe.tscn").write_text('[gd_scene format=3]\n[node name="Probe" type="Node"]\n')
            (stage / "RuntimeProbe.cs").write_text('''using Godot;
public partial class RuntimeProbe : Node
{
    static RuntimeProbe() => Godot.Bridge.ScriptManagerBridge.LookupScriptsInAssembly(typeof(Wol.Engine.SceneManager).Assembly);
    private bool _checking;
    public override async void _Process(double delta)
    {
        if (_checking) return;
        _checking = true;
        try
        {
            if (typeof(Wol.Engine.SceneManager).Assembly == typeof(RuntimeProbe).Assembly || !ClassDB.ClassExists("NativePs1AudioSandbox"))
                throw new System.InvalidOperationException("The separately compiled managed/native engine is missing");
            _ = GetNode<Wol.Engine.Display.DisplaySettings>("/root/DisplaySettings");
            _ = GetNode<Wol.Engine.SceneManager>("/root/SceneManager");
            _ = GetNode<Wol.Engine.Controls.InputBindings>("/root/InputBindings");
            System.Action<float, float> controllerOutput = Wol.Engine.Controls.InputBindings.SetVibration;
            // The binary boundary must expose strengths without Godot argument/result types. No physical
            // controller is driven by this probe; gameplay tests exercise the callback with recorded output.
            System.GC.KeepAlive(controllerOutput);
            var pixels = new Wol.Engine.Imaging.RasterImage(2, 1);
            pixels.SetPixel(0, 0, new(17, 83, 201, 127));
            pixels.SetPixel(1, 0, new(255, 0, 1));
            using var uploaded = Wol.Engine.Display.PixelArtScaler.FromRaster(pixels);
            if (!System.Linq.Enumerable.SequenceEqual(uploaded.GetData(), pixels.Pixels))
                throw new System.InvalidOperationException("The host changed decoded raster bytes");
            var restoredPixels = Wol.Engine.Display.PixelArtScaler.DecodePng(Wol.Engine.Display.PixelArtScaler.EncodePng(pixels));
            if (!System.Linq.Enumerable.SequenceEqual(restoredPixels.Pixels, pixels.Pixels))
                throw new System.InvalidOperationException("The binary host codec changed raster bytes");
            foreach (var reference in typeof(Wol.Engine.Imaging.RasterImage).Assembly.GetReferencedAssemblies())
                if (reference.Name is not { } name || !name.StartsWith("System", System.StringComparison.Ordinal))
                    throw new System.InvalidOperationException("The portable engine core depends on a backend");
            foreach (var type in new[] { typeof(Wol.Engine.Install.ContentFormat), typeof(Wol.Engine.Install.ContentReplacements), typeof(Wol.Engine.Install.ContentPackInstaller) })
                if (type.Assembly != typeof(Wol.Engine.Imaging.RasterImage).Assembly || System.Type.GetType(type.FullName + ", WolEngine", true) != type)
                    throw new System.InvalidOperationException("A previous binary installation type no longer resolves to its portable owner");
            foreach (var reference in typeof(Wol.Engine.PS1.PlayStationDisc).Assembly.GetReferencedAssemblies())
                if (reference.Name is not { } name || (!name.StartsWith("System", System.StringComparison.Ordinal) && name != "WolEngine.Core"))
                    throw new System.InvalidOperationException("The portable PS1 assembly depends on a backend or another console");
            Wol.Engine.Install.IMediaTools media = new Wol.Engine.Install.MediaTools("WoL Engine SDK");
            System.GC.KeepAlive(media);
            var field = new Wol.Engine.World.FieldScene(); AddChild(field); field.CreateScreenLayer();
            Wol.Engine.World.DialogueMessage.Load(new Godot.Collections.Dictionary { ["text"] = new string('M', 30) }, out var longLine);
            Wol.Engine.World.DialogueMessage.Load(new Godot.Collections.Dictionary { ["text"] = "short" }, out var shortLine);
            field.OpenDialogue("reuse", longLine!, new(new Vector2(10,10), new Vector2(300,60), new Vector2(4,4), ShowPortrait:false, Wrap:false));
            field.Dialogues["reuse"].Label.VisibleCharacters = -1;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            field.OpenDialogue("reuse", shortLine!, new(new Vector2(10,10), new Vector2(96,40), new Vector2(4,4), ShowPortrait:false, Wrap:false, Alignment:HorizontalAlignment.Center));
            if (field.Dialogues["reuse"].Label.Size.X > 84.01f)
                throw new System.InvalidOperationException("A short centred dialogue retained the preceding line's width");
            GD.Print("BINARY_RUNTIME_OK");
            GetTree().Quit();
        }
        catch (System.Exception error) { GD.PrintErr(error); GetTree().Quit(1); }
    }
}
''')
            self.run("dotnet", "build", "RuntimeProbe.csproj", "--nologo", cwd=stage)
            probe = subprocess.run([str(output / "editor" / editor_relative), "--headless", "--path", str(stage), "--quit-after", "60"],
                                   cwd=stage, capture_output=True, text=True, timeout=90)
            print("BINARY_PROBE_EXIT:", probe.returncode, probe.stdout, probe.stderr, flush=True)
            if probe.returncode != 0 or "BINARY_RUNTIME_OK" not in probe.stdout:
                raise RuntimeError("The binary-only consumer smoke test failed")
        for file in output.rglob("*"):
            if file.is_symlink() or file.suffix.lower() in self.SOURCE_SUFFIXES:
                raise RuntimeError("Development file in runtime SDK: " + str(file))
            if file.suffix == ".cs" and file.read_text().strip():
                raise RuntimeError("Source in runtime SDK: " + str(file))
        manifest = {"schema": 1, "target": self.args.target, "godot": self.GODOT,
                    "commit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root, text=True).strip(),
                    "editor": "editor/" + editor_relative.as_posix(),
                    "files": {p.relative_to(output).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
                              for p in output.rglob("*") if p.is_file()}}
        manifest["release"] = "https://github.com/" + self.args.release_repository + "/releases/tag/runtime-" + manifest["commit"]
        (output / "RUNTIME.json").write_text(json.dumps(manifest, indent=2) + "\n")
        archive = output.parent / f"wol-engine-{manifest['commit']}-{self.args.target}.zip"
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as packed:
            for file in sorted(output.rglob("*")):
                if file.is_file():
                    packed.write(file, file.relative_to(output))
        archive.with_suffix(".zip.sha256").write_text(hashlib.sha256(archive.read_bytes()).hexdigest() + "  " + archive.name + "\n", encoding="utf-8", newline="\n")
        print("RUNTIME_ARCHIVE:", archive)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=RuntimePackage.TARGETS, nargs="?")
    parser.add_argument("--output", required=True)
    parser.add_argument("--godot")
    parser.add_argument("--skip-native", action="store_true", help="For development qualification only")
    parser.add_argument("--resources-from", type=Path, help="Update artwork only in three previously qualified release SDKs")
    parser.add_argument("--release-repository", default="RakuenSoftware/wol-engine-release", choices=("RakuenSoftware/wol-engine-release", "RakuenSoftware/wol-engine"))
    args = parser.parse_args()
    package = RuntimePackage(args)
    if args.resources_from:
        package.update_resources()
    elif args.target:
        package.build()
    else:
        parser.error("a desktop target or --resources-from is required")
