#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""Vendor a published wol-engine binary SDK into addons/wol_engine.

Xeno consumes the engine only as the binary SDK that RakuenSoftware/wol-engine-release publishes: compiled managed and
native binaries, the Godot API assemblies, licences and empty C# resource identity stubs. No engine implementation source
is vendored: an archive that carries any (a nonempty .cs file, C/C++, shaders, project files, scripts) is refused.

    python packaging/vendor_engine.py --commit FULL_SHA [--download-dir DIR]
    python packaging/vendor_engine.py --archives LINUX.zip MACOS.zip WINDOWS.zip

The three desktop archives are verified against their .sha256 records and against every file hash in their RUNTIME.json,
must name the same engine commit and come from the wol-engine-release runtime-<commit> release, and are merged into
addons/wol_engine with platforms/<target>/ for the per-platform files. VENDOR.json records the release, each archive's
checksum and the hash of every vendored file. An existing addons/wol_engine is replaced only with --replace.

The SDK's qualified Godot editor (editor/ in each archive) is not vendored: the host's copy is extracted to
.cache/engine-editor/<target>/ (ignored), where builds, checks and exports find it.
"""
import argparse
import hashlib
import json
import shutil
import tempfile
import urllib.request
import zipfile
from pathlib import Path

GODOT = "4.7.2"
TARGETS = ("linux-x64", "macos-universal", "windows-x64", "android-arm64", "ios-arm64")
RELEASES = "https://github.com/RakuenSoftware/wol-engine-release/releases"
SOURCE_SUFFIXES = {".c", ".cc", ".cpp", ".cxx", ".h", ".hh", ".hpp", ".hxx", ".pdb", ".snupkg", ".csproj", ".sln", ".gd",
                   ".gdshader", ".gdshaderinc", ".glsl", ".hlsl", ".shader", ".py", ".sh", ".ps1", ".js", ".ts", ".rs",
                   ".map", ".log"}
TEXT_SUFFIXES = {".txt", ".md", ".svg", ".uid", ".tscn", ".gdextension", ".props", ".json"}
PLATFORM_ROOTS = ("managed/", "portable/", ".dependencies/")
PLATFORM_FILES = ("GodotApi.props", "WolEngine.props")


def download(commit: str, directory: Path) -> list[Path]:
    directory.mkdir(parents=True, exist_ok=True)
    archives = []
    for target in TARGETS:
        name = f"wol-engine-{commit}-{target}.zip"
        for file in (name, name + ".sha256"):
            path = directory / file
            if not path.exists():
                partial = path.with_name(path.name + ".download")
                urllib.request.urlretrieve(f"{RELEASES}/download/runtime-{commit}/{file}", partial)
                partial.replace(path)
        archives.append(directory / name)
    return archives


def vendor(archives: list[Path], engine: Path, replace: bool, editors: Path) -> dict:
    if engine.exists() and not replace:
        raise SystemExit(f"{engine} exists; pass --replace to swap the vendored SDK")
    release: dict = {"schema": 1, "godot": GODOT, "targets": {}}
    with tempfile.TemporaryDirectory(prefix="xeno-engine-vendor-") as temp:
        stage = Path(temp) / "wol_engine"
        for archive in archives:
            digest = hashlib.sha256(archive.read_bytes()).hexdigest()
            if Path(str(archive) + ".sha256").read_text().split()[0] != digest:
                raise SystemExit(f"Checksum mismatch: {archive.name}")
            with zipfile.ZipFile(archive) as packed:
                manifest = json.loads(packed.read("RUNTIME.json"))
                commit, target = manifest["commit"], manifest["target"]
                if target not in TARGETS or target in release["targets"] or manifest["godot"] != GODOT:
                    raise SystemExit("Provide each SDK target (linux-x64, macos-universal, windows-x64, android-arm64, ios-arm64) exactly once")
                if release.setdefault("commit", commit) != commit:
                    raise SystemExit("The SDK archives name different engine commits")
                source = manifest.get("release", f"{RELEASES}/tag/runtime-{commit}")
                if source != f"{RELEASES}/tag/runtime-{commit}":
                    raise SystemExit(f"Unexpected SDK provenance: {source}")
                release.setdefault("release", source)
                binary = manifest.get("binary_commit", commit)
                if release.setdefault("binary_commit", binary) != binary:
                    raise SystemExit("The SDK archives were built from different binary revisions")
                listed = set(manifest["files"]) | {"RUNTIME.json"}
                if {entry.filename for entry in packed.infolist() if not entry.is_dir()} != listed:
                    raise SystemExit(f"{archive.name}: archive contents differ from its RUNTIME.json")
                for name, checksum in manifest["files"].items():
                    path = Path(name)
                    if path.is_absolute() or ".." in path.parts:
                        raise SystemExit(f"Unsafe path in SDK: {name}")
                    data = packed.read(name)
                    if hashlib.sha256(data).hexdigest() != checksum:
                        raise SystemExit(f"File checksum mismatch: {name}")
                    if name.startswith("editor/"):
                        # The qualified editor stays a local tool, never vendored.
                        local = editors / target / Path(*path.parts[1:])
                        local.parent.mkdir(parents=True, exist_ok=True)
                        local.write_bytes(data)
                        mode = packed.getinfo(name).external_attr >> 16
                        local.chmod((mode & 0o777) or 0o755)
                        continue
                    if path.suffix.lower() in SOURCE_SUFFIXES:
                        raise SystemExit(f"Engine implementation or development file in the SDK: {name}")
                    if path.suffix == ".cs":
                        if data.strip():
                            raise SystemExit(f"Engine source in the SDK: {name}")
                        data = b"\n"
                    if path.suffix in TEXT_SUFFIXES:
                        data = data.replace(b"\r\n", b"\n")
                    if name.startswith(PLATFORM_ROOTS) or name in PLATFORM_FILES:
                        destination = stage / "platforms" / target / path
                    else:
                        destination = stage / path
                    if destination.exists() and destination.read_bytes() != data:
                        raise SystemExit(f"Shared SDK resource differs between platforms: {name}")
                    destination.parent.mkdir(parents=True, exist_ok=True)
                    destination.write_bytes(data)
                runtime = stage / "platforms" / target / "RUNTIME.json"
                runtime.parent.mkdir(parents=True, exist_ok=True)
                runtime.write_bytes(packed.read("RUNTIME.json").replace(b"\r\n", b"\n"))
                release["targets"][target] = {"asset": archive.name, "sha256": digest}
        if set(release["targets"]) != set(TARGETS):
            raise SystemExit("All five SDK targets (linux-x64, macos-universal, windows-x64, android-arm64, ios-arm64) are required")
        release["files"] = {p.relative_to(stage).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
                            for p in sorted(stage.rglob("*")) if p.is_file()}
        (stage / "VENDOR.json").write_text(json.dumps(release, indent=2) + "\n")
        if engine.exists():
            shutil.rmtree(engine)
        shutil.copytree(stage, engine)
    return release


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--commit", help="engine commit of a published runtime-<commit> release")
    source.add_argument("--archives", nargs=len(TARGETS), type=Path, metavar="SDK_ZIP", help="the downloaded SDK archives")
    parser.add_argument("--download-dir", type=Path, default=Path.home() / ".cache/xeno-engine-sdk")
    parser.add_argument("--replace", action="store_true", help="replace an existing vendored SDK")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    archives = args.archives or download(args.commit, args.download_dir / args.commit)
    release = vendor([Path(a).resolve() for a in archives], root / "addons/wol_engine", args.replace, root / ".cache/engine-editor")
    print(f"VENDORED_ENGINE {release['commit']} {release['release']}")


if __name__ == "__main__":
    main()
