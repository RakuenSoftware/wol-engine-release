#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""Own the public repository and binary SDK publication boundary."""
import argparse
import hashlib
import io
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import struct
import subprocess
import sys
import zipfile


class SDKRelease:
    class PolicyError(ValueError):
        """A fixed public rule label, never archive content or parser diagnostics."""

    TARGETS = {"linux-x64": ("linux", "x86_64", "so"),
               "windows-x64": ("windows", "x86_64", "dll"),
               "macos-universal": ("macos", "universal", "dylib"),
               "android-arm64": ("android", "arm64", "so"),
               "ios-arm64": ("ios", "arm64", "dylib")}
    #: The host editors an SDK may carry. Android cross-compiles from Linux or macOS;
    #: iOS is built on macOS.
    EDITORS = {"linux-x64": {"editor/Godot_v4.7.2-stable_mono_linux.x86_64"},
               "windows-x64": {"editor/Godot_v4.7.2-stable_mono_win64.exe"},
               "macos-universal": {"editor/Godot.app/Contents/MacOS/Godot"},
               "android-arm64": {"editor/Godot_v4.7.2-stable_mono_linux.x86_64",
                                 "editor/Godot.app/Contents/MacOS/Godot"},
               "ios-arm64": {"editor/Godot.app/Contents/MacOS/Godot"}}
    #: The binary format each host editor must carry.
    EDITOR_MAGICS = {"editor/Godot_v4.7.2-stable_mono_linux.x86_64": {b"\x7fELF"},
                     "editor/Godot_v4.7.2-stable_mono_win64.exe": {b"MZ"},
                     "editor/Godot.app/Contents/MacOS/Godot": {b"\xca\xfe\xba\xbe", b"\xbe\xba\xfe\xca", b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf"}}
    PUBLIC_FILES = {"LICENSE", "README.md", "SECURITY.md", "AGENTS.md", ".gitignore", "release.py",
                    "test_release.py", ".github/sdk-release.json", ".github/workflows/build.yml", ".github/workflows/audit.yml"}
    FORBIDDEN = {".c", ".cpp", ".cc", ".cxx", ".h", ".hpp", ".hxx", ".gd", ".gdshader", ".gdshaderinc",
                 ".glsl", ".hlsl", ".shader", ".pdb", ".snupkg", ".csproj", ".sln", ".map", ".py", ".sh", ".ps1", ".js", ".ts", ".rs", ".log"}
    SOURCE_TEXT = re.compile(rb'(?m)^\s*(?:namespace\s+Wol\.Engine\b|(?:public|internal)\s+(?:(?:partial|sealed|static|abstract)\s+)*(?:class|struct|interface|record)\s+\w+|shader_type\s+\w+\s*;|void\s+(?:vertex|fragment)\s*\(|#include\s*[<"])')
    SECRET_TEXT = re.compile(rb'(?:-----BEGIN (?P<pem>(?:OPENSSH |RSA |EC |DSA |ENCRYPTED )?PRIVATE KEY)-----[ \t\r\n]+(?:[A-Za-z0-9+/]{20,}={0,2}[ \t\r\n]+)+-----END (?P=pem)-----|github_pat_[A-Za-z0-9_]{20,}|gh[pousr]_[A-Za-z0-9_]{20,})')

    @classmethod
    def requested_commit(cls, root, override=None):
        if override is None:
            request = json.loads((Path(root) / ".github/sdk-release.json").read_text())
            if not isinstance(request, dict) or set(request) not in ({"engine_commit"}, {"engine_commit", "attempt"}):
                raise cls.PolicyError("Unexpected release request fields")
            attempt = request.get("attempt", 1)
            if type(attempt) is not int or not 1 <= attempt <= 100000:
                raise cls.PolicyError("Release attempt must be a positive integer")
            override = request["engine_commit"]
        if not isinstance(override, str) or not re.fullmatch(r"[0-9a-f]{40}", override):
            raise cls.PolicyError("Release requests require a full engine commit")
        return override

    @classmethod
    def build(cls, source, log, target):
        """Qualify private inputs; expose only fixed failure categories to public logs."""
        if target not in cls.TARGETS:
            raise cls.PolicyError("Unexpected SDK build target")
        source, log = Path(source).resolve(), Path(log).resolve()
        with log.open('w') as stream:
            result = subprocess.run([sys.executable, 'scripts/package_runtime.py', target,
                                     '--output', 'dist/sdk', '--release-repository',
                                     'RakuenSoftware/wol-engine-release'],
                                    cwd=source, stdout=stream, stderr=subprocess.STDOUT)
        if result.returncode == 0:
            return
        # Never echo captured matches, paths, source lines, exception messages or log excerpts.
        # Each emitted word below is an automation-owned constant, independent of log content.
        diagnostics = log.read_text(errors='replace')
        rules = (
            (r'\berror C1083\b', 'MSVC_INCLUDE_MISSING'),
            (r'\berror C2039\b', 'MSVC_MEMBER_MISSING'),
            (r'\berror C2065\b', 'MSVC_IDENTIFIER_MISSING'),
            (r'\berror C2061\b', 'MSVC_SYNTAX'),
            (r'\berror C2059\b', 'MSVC_SYNTAX_TOKEN'),
            (r'\berror C2589\b', 'MSVC_PREPROCESSOR_TOKEN'),
            (r'\berror C2397\b', 'MSVC_NARROWING'),
            (r'\berror C2440\b', 'MSVC_CONVERSION'),
            (r'\berror C2664\b', 'MSVC_ARGUMENT_CONVERSION'),
            (r'\berror C2665\b', 'MSVC_OVERLOAD'),
            (r'\berror C2672\b', 'MSVC_NO_MATCHING_OVERLOAD'),
            (r'\berror LNK(?:2001|2019)\b', 'LINK_SYMBOL_MISSING'),
            (r'\berror LNK1104\b', 'LINK_INPUT_MISSING'),
            (r'\berror CS\d{4}\b', 'MANAGED_COMPILATION'),
            (r'\berror MSB\d{4}\b', 'MANAGED_BUILD'),
            (r'\b(?:HTTPError|URLError)\b', 'DOWNLOAD'),
            (r'\b(?:FileNotFoundError|PermissionError)\b', 'BUILD_FILESYSTEM'),
            (r'BINARY_PROBE_EXIT:', 'BINARY_CONSUMER_PROBE'),
        )
        categories = [label for pattern, label in rules if re.search(pattern, diagnostics)]
        raise cls.PolicyError('SDK build failed: ' + ', '.join(categories or ['UNCLASSIFIED']))

    @classmethod
    def check_repository(cls, root):
        root = Path(root)
        if (root / ".github/sdk-release.json").exists():
            cls.requested_commit(root)
        paths = set(subprocess.check_output(["git", "ls-files", "-z"], cwd=root).decode().split("\0")) - {""}
        revisions = subprocess.check_output(["git", "rev-list", "--all"], cwd=root).decode().splitlines()
        for revision in revisions:
            paths.update(subprocess.check_output(["git", "ls-tree", "-r", "--name-only", "-z", revision], cwd=root).decode().split("\0"))
        if paths - cls.PUBLIC_FILES - {""}:
            raise cls.PolicyError("Repository contains an unapproved path")
        blobs = set()
        for revision in revisions:
            for row in subprocess.check_output(["git", "ls-tree", "-r", revision], cwd=root).splitlines():
                metadata, _ = row.split(b"\t", 1)
                mode, kind, oid = metadata.split()
                if kind != b"blob" or mode not in (b"100644", b"100755"):
                    raise cls.PolicyError("Repository contains a symlink or submodule")
                blobs.add(oid.decode())
        for oid in blobs:
            data = subprocess.check_output(["git", "cat-file", "blob", oid], cwd=root)
            if len(data) > 100_000 or cls.SOURCE_TEXT.search(data) or cls.SECRET_TEXT.search(data):
                raise cls.PolicyError("Repository content failed the publication policy")
        for name in paths - {""}:
            path = root / name
            if path.exists() and (path.is_symlink() or cls.SOURCE_TEXT.search(path.read_bytes()) or cls.SECRET_TEXT.search(path.read_bytes())):
                raise cls.PolicyError("Working tree failed the publication policy")

    @classmethod
    def check_sdk(cls, archive, commit, target):
        if not re.fullmatch(r"[0-9a-f]{40}", commit) or target not in cls.TARGETS:
            raise cls.PolicyError("Invalid SDK identity")
        archive = Path(archive)
        if archive.name != f"wol-engine-{commit}-{target}.zip":
            raise cls.PolicyError("Unexpected SDK archive name")
        sidecar = archive.with_suffix(".zip.sha256").read_bytes()
        checksum = sidecar[:64].decode("ascii")
        if not re.fullmatch(r"[0-9a-f]{64}", checksum) or sidecar != (checksum + "  " + archive.name + "\n").encode("ascii"):
            raise cls.PolicyError("Unexpected checksum sidecar content")
        with archive.open("rb") as stream:
            if hashlib.file_digest(stream, "sha256").hexdigest() != checksum:
                raise cls.PolicyError("SDK archive checksum mismatch")
        native_platform, arch, extension = cls.TARGETS[target]
        required = {"WolEngine.props", "GodotApi.props", "native/spatial.gdextension",
                    f"native/bin/libspatial.{native_platform}.template_release.{arch}.{extension}",
                    "managed/Debug/WolEngine.dll", "managed/Release/WolEngine.dll",
                    "portable/Debug/WolEngine.Core.dll", "portable/Release/WolEngine.Core.dll", "portable/WolEngine.Core.props"}
        editor = None
        required = {"WolEngine.props", "GodotApi.props", "native/spatial.gdextension",
                    f"native/bin/libspatial.{native_platform}.template_release.{arch}.{extension}",
                    "managed/Debug/WolEngine.dll", "managed/Release/WolEngine.dll",
                    "portable/Debug/WolEngine.Core.dll", "portable/Release/WolEngine.Core.dll", "portable/WolEngine.Core.props"}
        editors = cls.EDITORS[target]
        with zipfile.ZipFile(archive) as packed:
            members = packed.infolist()
            names = [m.filename for m in members]
            if len(names) != len(set(names)) or len(names) > 4000 or sum(m.file_size for m in members) > 4 * 1024**3:
                raise cls.PolicyError("Invalid SDK archive structure")
            manifest = json.loads(packed.read("RUNTIME.json"))
            if set(manifest) != {"schema", "target", "godot", "commit", "release", "editor", "files"}:
                raise cls.PolicyError("Unexpected SDK manifest fields")
            if manifest.get("schema") != 1 or manifest.get("commit") != commit or manifest.get("target") != target or manifest.get("godot") != "4.7.2":
                raise cls.PolicyError("SDK manifest identity mismatch")
            expected_release = f"https://github.com/RakuenSoftware/wol-engine-release/releases/tag/runtime-{commit}"
            if manifest.get("release") != expected_release:
                raise cls.PolicyError("SDK release origin mismatch")
            files = manifest["files"]
            if set(names) != set(files) | {"RUNTIME.json"} or not required <= set(files) or manifest.get("editor") not in editors or manifest.get("editor") not in files:
                raise cls.PolicyError("SDK file manifest mismatch")
            for member in members:
                name = member.filename
                path = PurePosixPath(name)
                if path.is_absolute() or ".." in path.parts or "\\" in name or ":" in name or path.as_posix() != name or member.is_dir() or stat.S_ISLNK(member.external_attr >> 16):
                    raise cls.PolicyError("Unsafe SDK member")
                if name == "RUNTIME.json":
                    continue
                data = packed.read(member)
                if hashlib.sha256(data).hexdigest() != files[name]:
                    raise cls.PolicyError("SDK member checksum mismatch")
                suffix = path.suffix.lower()
                if suffix in cls.FORBIDDEN or cls.SECRET_TEXT.search(data):
                    raise cls.PolicyError("Implementation, diagnostics or credentials in SDK")
                allowed = name in required
                allowed |= name in {"portable/Debug/WolEngine.PS2.dll", "portable/Release/WolEngine.PS2.dll", "portable/WolEngine.PS2.props"}
                allowed |= bool(re.fullmatch(r"\.dependencies/godot-api/api/(Debug|Release)/GodotSharp(?:Editor)?\.dll", name))
                allowed |= bool(re.fullmatch(r"licenses/[A-Za-z0-9_.-]+\.(?:txt|md)", name))
                allowed |= name == "runtime/display/graphics_settings.tscn"
                allowed |= bool(re.fullmatch(r"runtime/branding/(?:wol_icon\.(?:png|svg)|wol_splash\.(?:png|svg)|wol\.svg|README\.md)", name))
                allowed |= name.startswith("runtime/") and (name.endswith(".cs") or name.endswith(".cs.uid") or name == "runtime/display/graphics_settings.tscn.uid")
                if name.startswith("editor/"):
                    allowed |= suffix in {".dll", ".exe", ".json", ".nupkg", ".icns", ".car", ".plist", ".strings"}
                    allowed |= name in {"editor/Godot_v4.7.2-stable_mono_linux.x86_64", "editor/Godot.app/Contents/MacOS/Godot", "editor/Godot.app/Contents/PkgInfo", "editor/Godot.app/Contents/CodeResources", "editor/Godot.app/Contents/_CodeSignature/CodeResources"}
                    if suffix == ".nupkg":
                        allowed = bool(re.search(r"/GodotSharp/Tools/nupkgs/(?:GodotSharp(?:Editor)?|Godot\.NET\.Sdk|Godot\.SourceGenerators)\.4\.7\.2\.nupkg$", name))
                if name == "editor/GodotSharp/Tools/GodotTools.OpenVisualStudio":
                    allowed = target == "windows-x64" and data.startswith((b"MZ", b"\x7fELF"))
                if not allowed:
                    raise cls.PolicyError("Unapproved SDK file")
                if suffix == ".nupkg":
                    with zipfile.ZipFile(io.BytesIO(data)) as nested:
                        for entry in nested.infolist():
                            inner = PurePosixPath(entry.filename)
                            if inner.is_absolute() or ".." in inner.parts or "\\" in entry.filename or stat.S_ISLNK(entry.external_attr >> 16):
                                raise cls.PolicyError("Unsafe dependency package")
                            content = nested.read(entry)
                            if inner.suffix.lower() in {".pdb", ".gdshader", ".gdshaderinc", ".glsl", ".hlsl"} or cls.SECRET_TEXT.search(content) or re.search(rb"namespace\s+Wol\.Engine\b", content):
                                raise cls.PolicyError("Private implementation or symbols in dependency package")
                if suffix == ".cs" and data.strip():
                    raise cls.PolicyError("Nonempty C# implementation in SDK")
                if suffix in {".dll", ".exe"} and not data.startswith(b"MZ"):
                    raise cls.PolicyError("Invalid PE binary")
                if suffix == ".dll" and name.startswith(("managed/", "portable/")):
                    # Owned assemblies must not embed portable PDBs or CodeView paths.
                    pe = struct.unpack_from("<I", data, 0x3c)[0]
                    if data[pe:pe + 4] != b"PE\0\0":
                        raise cls.PolicyError("Invalid managed PE header")
                    sections = struct.unpack_from("<H", data, pe + 6)[0]
                    optional_size = struct.unpack_from("<H", data, pe + 20)[0]
                    optional = pe + 24
                    magic = struct.unpack_from("<H", data, optional)[0]
                    if magic not in (0x10b, 0x20b):
                        raise cls.PolicyError("Unknown managed PE format")
                    directories = optional + (96 if magic == 0x10b else 112)
                    debug_rva, debug_size = struct.unpack_from("<II", data, directories + 6 * 8)
                    if debug_size:
                        debug_offset = None
                        for index in range(sections):
                            section = optional + optional_size + index * 40
                            size, address, raw_size, raw = struct.unpack_from("<IIII", data, section + 8)
                            if address <= debug_rva < address + max(size, raw_size):
                                debug_offset = raw + debug_rva - address
                        if debug_offset is None or debug_size % 28:
                            raise cls.PolicyError("Invalid managed debug directory")
                        for offset in range(debug_offset, debug_offset + debug_size, 28):
                            if struct.unpack_from("<I", data, offset + 12)[0] in (2, 17):
                                raise cls.PolicyError("Private debug metadata in managed assembly")
                if suffix == ".so" and not data.startswith(b"\x7fELF"):
                    raise cls.PolicyError("Invalid ELF binary")
                if suffix == ".dylib" and data[:4] not in {b"\xca\xfe\xba\xbe", b"\xbe\xba\xfe\xca", b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf"}:
                    raise cls.PolicyError("Invalid Mach-O binary")
                if name in cls.EDITOR_MAGICS and not any(data.startswith(magic) for magic in cls.EDITOR_MAGICS[name]):
                    raise cls.PolicyError("Invalid editor binary")
                if name != editor and suffix not in {".dll", ".exe", ".so", ".dylib", ".nupkg", ".png", ".icns", ".car"} and cls.SOURCE_TEXT.search(data):
                    raise cls.PolicyError("Implementation text disguised as an SDK resource")
        return archive

    @classmethod
    def stage(cls, source, destination, commit, targets):
        source, destination = Path(source), Path(destination)
        expected = {f"wol-engine-{commit}-{t}.zip{s}" for t in targets for s in ("", ".sha256")}
        if {p.name for p in source.iterdir() if p.is_file() or p.is_symlink()} != expected:
            raise cls.PolicyError("Expected only SDK archives and their checksums")
        if any((source / name).is_symlink() for name in expected):
            raise cls.PolicyError("SDK input must not be a symlink")
        for target in targets:
            cls.check_sdk(source / f"wol-engine-{commit}-{target}.zip", commit, target)
        if destination.exists():
            raise cls.PolicyError("Choose an unused audit staging directory")
        destination.mkdir(parents=True)
        for name in sorted(expected):
            shutil.copyfile(source / name, destination / name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=("check-repository", "resolve-request", "stage", "build"))
    parser.add_argument("--root", default=".")
    parser.add_argument("--input", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--commit")
    parser.add_argument("--target", choices=tuple(SDKRelease.TARGETS))
    args = parser.parse_args()
    try:
        if args.command == "check-repository":
            SDKRelease.check_repository(args.root)
        elif args.command == "resolve-request":
            print("commit=" + SDKRelease.requested_commit(args.root, args.commit))
        elif args.command == "build":
            SDKRelease.build(args.input, args.output, args.target)
        else:
            SDKRelease.stage(args.input, args.output, args.commit, (args.target,) if args.target else tuple(SDKRelease.TARGETS))
    except SDKRelease.PolicyError as error:
        print("PUBLICATION_POLICY_FAILED: " + str(error) + "; output withheld.", file=sys.stderr)
        sys.exit(1)
    except Exception:
        print("PUBLICATION_POLICY_FAILED: output withheld; inspect privately.", file=sys.stderr)
        sys.exit(1)
    if args.command != "resolve-request":
        print("PUBLICATION_POLICY_OK")
