#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""Own the desktop release build, isolated export, package audit and player archive.

One target per native host: the engine SDK ships a Linux x86_64, a Windows x86_64
and a universal macOS build, and each is exported on the host it runs on. The
archive holds the exported player, the licences that apply to it and a BUILD.json
recording exactly what went in.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile


class DesktopRelease:
    VERSION = "4.7.2"
    TARGETS = {
        "linux-x64": ("Linux x86_64", "linux", "x86_64", "ProjectZenogias.x86_64"),
        "windows-x64": ("Windows x86_64", "windows", "x86_64", "ProjectZenogias.exe"),
        "macos-universal": ("macOS Universal", "macos", "universal", "ProjectZenogias.app"),
        "android-arm64": ("Android arm64", "android", "arm64", "ProjectZenogias.apk"),
        "ios-arm64": ("iOS arm64", "ios", "arm64", "ProjectZenogias.ipa"),
    }
    HOST_TARGETS = {
        "Linux": {"linux-x64", "android-arm64"},
        "Windows": {"windows-x64"},
        "Darwin": {"macos-universal", "ios-arm64"},
    }
    MOBILE_PLATFORMS = {"android", "ios"}
    # The exported player must not carry the game's own data or the development tree.
    FORBIDDEN_SUFFIXES = {".cs", ".cpp", ".hpp", ".h", ".pdb", ".mdb", ".csproj", ".sln",
                          ".cue", ".iso", ".chd", ".xml", ".str", ".xa"}
    PRIVATE_PARTS = {"disc", "cache", "captures", "screenshots", "test-results",
                     ".git", ".dependencies", "tmp", "work"}

    def __init__(self, args):
        self.args = args
        self.root = Path(__file__).resolve().parents[1]
        self.engine = self.root / "addons/wol_engine"
        self.cache = Path.home() / ".cache/zenogias-release-tools" / self.VERSION
        self.cache.mkdir(parents=True, exist_ok=True)
        self.preset, self.native_platform, self.arch, self.executable = self.TARGETS[args.target or "linux-x64"]

    def run(self, *command, cwd=None):
        print("+", " ".join(map(str, command)), flush=True)
        # Every temporary file stays on real disk: the export stage, the NuGet intermediates and the
        # build's own scratch all live beside the release cache, never in the system temp directory.
        environment = dict(os.environ, TMPDIR=str(self.cache), TEMP=str(self.cache), TMP=str(self.cache),
                           WolEngineTarget=self.args.target or "linux-x64")
        subprocess.run(list(map(str, command)), cwd=cwd or self.root, check=True, env=environment)

    def preflight(self, *, managed=False, source=False):
        """Check the build inputs before any download, export or output directory is created."""
        errors = []
        host = platform.system()
        allowed = self.HOST_TARGETS.get(host, set())
        if self.args.target not in allowed:
            errors.append(f"Build {self.args.target} on its native host (this host is {host}).")
        if sys.version_info < (3, 12):
            errors.append("Python 3.12 or newer.")
        if managed:
            requested = json.loads((self.root / "global.json").read_text())["sdk"]["version"]
            dotnet = shutil.which("dotnet")
            if not dotnet:
                errors.append(f"Install .NET SDK {requested} and put dotnet on PATH (required by global.json).")
            else:
                # Let the SDK resolver enforce global.json, including its roll-forward policy.
                result = subprocess.run([dotnet, "--version"], cwd=self.root, capture_output=True, text=True)
                if result.returncode:
                    installed = subprocess.run([dotnet, "--list-sdks"], cwd=self.root, capture_output=True, text=True)
                    versions = ", ".join(line.split()[0] for line in installed.stdout.splitlines() if line.strip()) or "none"
                    errors.append(f"Install .NET SDK {requested}, as required by global.json. Installed SDKs: {versions}.")
        identity = {"game_source": "archive", "game_commit": None, "game_worktree_dirty": None}
        if source and (self.root / ".git").exists():
            git = shutil.which("git")
            if not git:
                errors.append("Install git and put it on PATH to record this checkout's revision, or build from a source ZIP.")
            else:
                revision = subprocess.run([git, "rev-parse", "--verify", "HEAD"], cwd=self.root, capture_output=True, text=True)
                status = subprocess.run([git, "status", "--porcelain", "--ignore-submodules=all"], cwd=self.root, capture_output=True, text=True)
                if revision.returncode or status.returncode:
                    errors.append("Cannot read this checkout's Git revision/status. Repair the checkout or use a source ZIP.")
                else:
                    identity = {"game_source": "git", "game_commit": revision.stdout.strip(),
                                "game_worktree_dirty": bool(status.stdout)}
        if errors:
            raise RuntimeError("Build prerequisites are not ready:\n- " + "\n- ".join(errors))
        return identity

    def download(self, filename):
        """Fetch an official Godot release file and verify it against the release's SHA-512 sums."""
        target = self.cache / filename
        sums_file = self.cache / "SHA512-SUMS.txt"
        base = f"https://github.com/godotengine/godot/releases/download/{self.VERSION}-stable/"
        if not sums_file.exists():
            sums_text = urllib.request.urlopen(base + "SHA512-SUMS.txt").read().decode()
            sums_file.write_text(sums_text, encoding="utf-8")
        else:
            sums_text = sums_file.read_text(encoding="utf-8")
        expected = next(line.split()[0] for line in sums_text.splitlines() if line.endswith(filename))
        if not target.exists():
            print("download", base + filename, flush=True)
            partial = target.with_suffix(target.suffix + ".download")
            urllib.request.urlretrieve(base + filename, partial)
            partial.replace(target)
        with target.open("rb") as source:
            if hashlib.file_digest(source, "sha512").hexdigest() != expected:
                raise RuntimeError("Official checksum mismatch: " + filename)
        return target

    def unzip(self, archive, destination, strip_templates=False, prefix=None):
        """Extract an archive. `prefix` keeps only the entries under that directory and strips it;
        `strip_templates` drops the export templates' own top-level directory."""
        destination.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(archive) as packed:
            for member in packed.infolist():
                parts = Path(member.filename).parts
                if prefix is not None:
                    wanted = Path(prefix).parts
                    if parts[:len(wanted)] != wanted:
                        continue
                    parts = parts[len(wanted):]
                    if not parts:
                        continue
                if strip_templates and parts and parts[0] == "templates":
                    parts = parts[1:]
                    if not parts:
                        continue
                name = str(Path(*parts))
                if Path(name).is_absolute() or ".." in Path(name).parts:
                    raise RuntimeError("Unsafe archive path: " + member.filename)
                if member.is_dir():
                    (destination / name).mkdir(parents=True, exist_ok=True)
                    continue
                path = destination / name
                path.parent.mkdir(parents=True, exist_ok=True)
                with packed.open(member) as source, path.open("wb") as sink:
                    shutil.copyfileobj(source, sink)
                if member.external_attr >> 16 & 0o111:
                    path.chmod(path.stat().st_mode | 0o111)

    def sdk_archive(self):
        """The published engine SDK archive for this target, downloaded once and kept."""
        commit = json.loads((self.engine / "VENDOR.json").read_text())["commit"]
        directory = Path.home() / ".cache/xeno-engine-sdk" / commit
        directory.mkdir(parents=True, exist_ok=True)
        name = f"wol-engine-{commit}-{self.args.target}.zip"
        archive = directory / name
        if not archive.exists():
            url = f"https://github.com/RakuenSoftware/wol-engine-release/releases/download/runtime-{commit}/{name}"
            print("download", url, flush=True)
            urllib.request.urlretrieve(url, archive)
        checksum = directory / (name + ".sha256")
        if checksum.is_file():
            expected = checksum.read_text().split()[0]
            if hashlib.sha256(archive.read_bytes()).hexdigest() != expected:
                raise RuntimeError("Engine SDK archive checksum mismatch: " + name)
        return archive

    def prepare(self):
        """The qualified editor and the engine SDK, taken from the published release archive."""
        host = platform.system()
        self.runtime = json.loads((self.engine / "VENDOR.json").read_text())
        if self.runtime["godot"] != self.VERSION or self.args.target not in self.runtime["targets"]:
            raise RuntimeError("Vendored engine Godot version or target mismatch")
        expected = set(self.runtime["files"]) | {"VENDOR.json"}
        actual = {p.relative_to(self.engine).as_posix() for p in self.engine.rglob("*") if p.is_file()}
        if actual != expected:
            raise RuntimeError("Vendored runtime file list does not match VENDOR.json")
        for name, checksum in self.runtime["files"].items():
            if hashlib.sha256((self.engine / name).read_bytes()).hexdigest() != checksum:
                raise RuntimeError("Vendored runtime checksum mismatch: " + name)
        self.sdk = self.engine / "platforms" / self.args.target
        # The qualified editor is the engine release's own editor/ entry: the official Godot editor
        # with the engine's rebuilt Godot API assemblies beside it. It is a local tool, never vendored.
        qualified = self.cache / "qualified" / self.runtime["commit"] / self.args.target

        def find_editor():
            for candidate in sorted(qualified.glob("Godot_v*")):
                if candidate.is_file():
                    return candidate
            # The macOS editor is an application bundle; its binary is inside it.
            for bundle in sorted(qualified.glob("*.app")):
                inner = bundle / "Contents/MacOS/Godot"
                if inner.is_file():
                    return inner
            return None

        if find_editor() is None:
            self.unzip(self.sdk_archive(), qualified, prefix="editor/")
        editor_binary = find_editor()
        if editor_binary is None:
            raise RuntimeError("The engine SDK archive holds no editor for " + self.args.target)
        if host == "Darwin":
            # The editor's own entitlements are kept when its replaced API resources are re-signed.
            bundle = editor_binary.parents[2]
            entitlements = subprocess.check_output(["codesign", "-d", "--entitlements", ":-", str(bundle)])
            sign_cmd = ["codesign", "--force", "--deep", "--sign", "-", "--options=runtime"]
            if entitlements.strip():
                signing = qualified / "editor.entitlements"
                signing.write_bytes(entitlements)
                sign_cmd += ["--entitlements", str(signing)]
            sign_cmd.append(str(bundle))
            self.run(*sign_cmd)
            self.run("codesign", "--verify", "--deep", "--strict", str(bundle))
        editor_binary.chmod(editor_binary.stat().st_mode | 0o111)
        api = self.sdk / ".dependencies/godot-api"
        if host == "Windows":
            templates = Path(os.environ["APPDATA"]) / "Godot/export_templates"
        elif host == "Darwin":
            templates = Path.home() / "Library/Application Support/Godot/export_templates"
        else:
            templates = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share")) / "godot/export_templates"
        installed = templates / f"{self.VERSION}.stable.mono"
        if not (installed / "version.txt").is_file():
            self.unzip(self.download(f"Godot_v{self.VERSION}-stable_mono_export_templates.tpz"), installed, True)
        (self.root / ".godot").mkdir(exist_ok=True)
        (self.root / ".godot/extension_list.cfg").write_text("res://addons/wol_engine/native/spatial.gdextension\n")
        return editor_binary, api, installed

    def audit(self, output):
        """Refuse to publish a player that carries source, disc data or development files."""
        for file in output.rglob("*"):
            if file.is_symlink():
                raise RuntimeError("Player packages must not depend on checkout symlinks: " + str(file))
            if file.is_file() and file.suffix.lower() in self.FORBIDDEN_SUFFIXES:
                raise RuntimeError("Source, symbols or disc data in player: " + str(file))
            if file.is_file() and any(part in self.PRIVATE_PARTS for part in file.relative_to(output).parts):
                raise RuntimeError("Private/development data in player: " + str(file))
            if file.is_file():
                with file.open("rb") as source:
                    signature = source.read(12)
                    source.seek(0)
                    digest = hashlib.file_digest(source, "sha256").hexdigest()
                if signature.startswith(b"PS-X EXE") or signature == b"\0" + b"\xff" * 10 + b"\0":
                    raise RuntimeError("Retail disc content/signature in player: " + str(file))
                if file.stat().st_size >= 32 and digest in self.retail_digests():
                    raise RuntimeError("Retail disc content in player: " + str(file))
        if self.native_platform in self.MOBILE_PLATFORMS:
            package = output / self.executable
            if not package.is_file():
                raise RuntimeError("Missing mobile package: " + str(package))
            with tempfile.TemporaryDirectory(prefix="zenogias-mobile-audit-", dir=self.cache) as unpacked_dir:
                unpacked = Path(unpacked_dir)
                self.unzip(package, unpacked)
                mobile_forbidden = self.FORBIDDEN_SUFFIXES - {".xml"} if self.native_platform == "android" else self.FORBIDDEN_SUFFIXES
                for file in unpacked.rglob("*"):
                    if not file.is_file():
                        continue
                    suffix = file.suffix.lower()
                    if suffix == ".cs":
                        if file.read_bytes().strip():
                            raise RuntimeError("C# source content in mobile package: " + str(file))
                    elif suffix in mobile_forbidden:
                        raise RuntimeError("Source, symbols or disc data in mobile package: " + str(file))
                    if file.is_file() and any(part in self.PRIVATE_PARTS for part in file.relative_to(unpacked).parts):
                        raise RuntimeError("Private/development data in mobile package: " + str(file))
                if self.native_platform == "ios":
                    # iOS compiles managed code ahead-of-time into Xeno.framework (NativeAOT), so no .dlls ship.
                    if not list(unpacked.rglob("Xeno.framework/Xeno")):
                        raise RuntimeError("The iOS IPA does not carry the compiled Xeno.framework binary.")
                    if not list(unpacked.rglob("*spatial*")):
                        raise RuntimeError("The iOS IPA does not carry the compiled libspatial native library.")
                else:
                    self._audit_assemblies(unpacked)
            return
        self._audit_assemblies(output)

    def _audit_assemblies(self, root):
        # The published player carries ReadyToRun-compiled copies of the pinned assemblies, so the
        # bytes differ from the SDK's. The module version id is what identifies the assembly itself
        # and survives that compilation, so that is what the audit compares.
        for name, source in (("GodotSharp.dll", ".dependencies/godot-api/api/Release/GodotSharp.dll"),
                             ("WolEngine.dll", "managed/Release/WolEngine.dll"),
                             ("WolEngine.Core.dll", "portable/Release/WolEngine.Core.dll")):
            expected = self.module_id(self.sdk / source)
            libraries = list(root.rglob(name))
            if not libraries:
                raise RuntimeError("The player does not carry the pinned library: " + name)
            for library in libraries:
                if self.module_id(library) != expected:
                    raise RuntimeError("The player carries a different build of " + name)

    def module_id(self, path):
        """The identity of a managed assembly: its version and module version id.

        The published player carries ReadyToRun-compiled copies of the pinned assemblies, so their
        bytes differ from the SDK's. The version and the module version id name the assembly itself
        and survive that compilation, so that is what the audit compares.
        """
        result = self.run_dotnet("""
using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

foreach (var path in args)
{
    using var stream = File.OpenRead(Path.GetFullPath(path));
    using var pe = new PEReader(stream);
    var reader = pe.GetMetadataReader();
    var version = reader.GetAssemblyDefinition().Version;
    var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
    Console.WriteLine(version + " " + mvid);
}
""", path)
        return result.strip().splitlines()[-1].strip()

    def run_dotnet(self, source, assembly):
        """Run a short C# program against one assembly and return its output."""
        with tempfile.TemporaryDirectory(prefix="zenogias-audit-", dir=self.cache) as temporary:
            project = Path(temporary)
            (project / "Program.cs").write_text(source)
            (project / "audit.csproj").write_text(
                '<Project Sdk="Microsoft.NET.Sdk">\n'
                '  <PropertyGroup>\n'
                '    <OutputType>Exe</OutputType>\n'
                '    <TargetFramework>net10.0</TargetFramework>\n'
                '    <Nullable>enable</Nullable>\n'
                '    <ImplicitUsings>enable</ImplicitUsings>\n'
                '  </PropertyGroup>\n'
                '</Project>\n')
            (project / "target.dll").write_bytes(Path(assembly).read_bytes())
            (project / "Directory.Build.props").write_text("<Project></Project>\n")
            completed = subprocess.run(
                ["dotnet", "run", "--no-launch-profile", "--project", str(project), "--", str(assembly)],
                cwd=self.root, capture_output=True, text=True,
                env=dict(os.environ, TMPDIR=str(self.cache), TEMP=str(self.cache), TMP=str(self.cache)))
            if completed.returncode:
                raise RuntimeError("The assembly identity check failed: " + completed.stderr[-400:])
            return completed.stdout

    def retail_digests(self):
        """The digests of the owner's own disc files, read from the installation manifest when present."""
        manifest = Path.home() / ".local/share/godot/app_userdata/ProjectZenogias/manifest.json"
        if not manifest.is_file():
            return set()
        try:
            data = json.loads(manifest.read_text())
        except (OSError, ValueError):
            return set()
        return {entry.get("sha256") for entry in data.get("files", []) if isinstance(entry, dict)}

    def build(self):
        output = Path(self.args.output or self.root / "dist" / self.args.target).resolve()
        if output.exists() and any(output.iterdir()):
            raise RuntimeError("Choose an empty output directory; existing files are not removed.")
        version = self.args.version
        if not version or any(c not in "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-" for c in version):
            raise RuntimeError("Version must contain only letters, digits, dots, hyphens or underscores.")
        identity = self.preflight(managed=True, source=True)
        editor, api, templates_dir = self.prepare()
        output.mkdir(parents=True, exist_ok=True)
        # A whitelist keeps local discs, caches, test assets and unrelated engine content out of the exporter.
        with tempfile.TemporaryDirectory(prefix="zenogias-export-", dir=self.cache, delete=not self.args.keep_stage, ignore_cleanup_errors=True) as temp:
            stage = Path(temp)
            for name in ("project.godot", "Xeno.csproj", "EngineBootstrap.cs", "global.json",
                         "Directory.Build.props", "export_presets.cfg", "gameplay", "scenes", "assets"):
                # The Godot solution file is not at the root, where it would make `dotnet build` ambiguous.
                source = self.root / name
                if source.is_dir():
                    shutil.copytree(source, stage / name, ignore=shutil.ignore_patterns("bin", "obj"))
                else:
                    shutil.copy2(source, stage / name)
            # Godot's .NET export asks for the solution at the project root. The repository keeps it
            # under packaging/ with a ..\Xeno.csproj reference, so the copy is rewritten for the root.
            solution = (self.root / "packaging/Xeno.sln").read_text()
            solution = solution.replace('"..\\Xeno.csproj"', '"Xeno.csproj"')
            (stage / "Xeno.sln").write_text(solution)
            addon = stage / "addons/wol_engine"
            shutil.copytree(self.engine / "runtime", addon / "runtime")
            sdk = addon / "platforms" / self.args.target
            sdk.mkdir(parents=True)
            shutil.copy2(self.sdk / "GodotApi.props", sdk / "GodotApi.props")
            shutil.copy2(self.sdk / "WolEngine.props", sdk / "WolEngine.props")
            shutil.copytree(self.sdk / "managed", sdk / "managed")
            shutil.copytree(self.sdk / "portable", sdk / "portable")
            (addon / "native/bin").mkdir(parents=True)
            shutil.copy2(self.engine / "native/spatial.gdextension", addon / "native/spatial.gdextension")
            suffix = {"linux": "so", "windows": "dll", "macos": "dylib", "android": "so", "ios": "dylib"}[self.native_platform]
            binary = self.engine / f"native/bin/libspatial.{self.native_platform}.template_release.{self.arch}.{suffix}"
            shutil.copy2(binary, addon / "native/bin" / binary.name)
            if self.native_platform in self.MOBILE_PLATFORMS:
                host_bin = {
                    "Linux": "libspatial.linux.template_release.x86_64.so",
                    "Darwin": "libspatial.macos.template_release.universal.dylib",
                }.get(platform.system())
                if host_bin:
                    shutil.copy2(self.engine / "native/bin" / host_bin, addon / "native/bin" / host_bin)
            for configuration in ("Debug", "Release"):
                destination = sdk / ".dependencies/godot-api/api" / configuration
                destination.mkdir(parents=True)
                for dll in (api / "api" / configuration).glob("*.dll"):
                    shutil.copy2(dll, destination / dll.name)
            # dotnet build writes its output under .godot/mono in the project directory; the export
            # reads the game's assemblies from there, so the directory must exist before the build.
            (stage / ".godot").mkdir(exist_ok=True)
            (stage / ".godot/extension_list.cfg").write_text("res://addons/wol_engine/native/spatial.gdextension\n")
            preset = stage / "export_presets.cfg"
            text = preset.read_text()
            numeric = version.removeprefix("v")
            if numeric and all(c in "0123456789." for c in numeric):
                text = text.replace('application/short_version="1.0.0"', f'application/short_version="{numeric}"')
                text = text.replace('application/version="1.0.0"', f'application/version="{numeric}"')
                text = text.replace('version/name="1.0.0"', f'version/name="{numeric}"')
            preset.write_text(text)
            if self.native_platform == "android":
                keystore = os.environ.get("ANDROID_RELEASE_KEYSTORE")
                ks_user = os.environ.get("ANDROID_RELEASE_KEYSTORE_USER", "zenogias")
                ks_pass = os.environ.get("ANDROID_RELEASE_KEYSTORE_PASSWORD", "zenogias-preview")
                if not keystore:
                    generated = stage / "preview.keystore"
                    keytool = shutil.which("keytool")
                    if not keytool and os.environ.get("JAVA_HOME"):
                        candidate = Path(os.environ["JAVA_HOME"]) / "bin/keytool"
                        if candidate.is_file():
                            keytool = str(candidate)
                    if not keytool:
                        raise RuntimeError("Install JDK 17 (keytool) to sign the Android APK.")
                    self.run(keytool, "-genkeypair", "-v", "-keystore", generated,
                             "-alias", ks_user, "-keyalg", "RSA", "-keysize", "2048",
                             "-validity", "10000", "-storepass", ks_pass, "-keypass", ks_pass,
                             "-dname", "CN=ProjectZenogias,O=RakuenSoftware,C=US")
                    keystore = str(generated)
                text = preset.read_text()
                text = text.replace(
                    'package/signed=true',
                    f'package/signed=true\nkeystore/release="{keystore}"\nkeystore/release_user="{ks_user}"\nkeystore/release_password="{ks_pass}"',
                    1,
                )
                preset.write_text(text)
                android_source = templates_dir / "android_source.zip"
                if not android_source.is_file():
                    raise RuntimeError("Missing Godot Android Gradle source template: " + str(android_source))
                self.unzip(android_source, stage / "android/build")
                (stage / "android/.build_version").write_text((templates_dir / "version.txt").read_text())
                (stage / "android/build/.gdignore").write_text("")
            # The editor loads Debug autoloads during import; the player is published as ExportRelease.
            # Both configurations are built: Debug for the import, ExportRelease for the assemblies the
            # export collects, which carry the pinned Release Godot API.
            self.run("dotnet", "build", stage / "Xeno.csproj", "-c", "Debug", "--nologo")
            self.run("dotnet", "build", stage / "Xeno.csproj", "-c", "ExportRelease", "--nologo")
            self.run(editor, "--headless", "--editor", "--import", "--path", stage, "--quit")
            if self.native_platform == "ios":
                ios_dir = stage / "ios-export"
                ios_dir.mkdir(parents=True, exist_ok=True)
                xcodeproj = ios_dir / "ProjectZenogias.xcodeproj"
                self.run(editor, "--headless", "--path", stage, "--export-release", self.preset, xcodeproj)
                derived = stage / "ios-derived"
                self.run(
                    "xcodebuild",
                    "-project", xcodeproj,
                    "-scheme", "ProjectZenogias",
                    "-configuration", "Release",
                    "-sdk", "iphoneos",
                    "-derivedDataPath", derived,
                    "CODE_SIGNING_ALLOWED=NO",
                    "CODE_SIGNING_REQUIRED=NO",
                    "CODE_SIGN_IDENTITY=",
                    "DEVELOPMENT_TEAM=",
                    "build",
                )
                apps = list((derived / "Build/Products/Release-iphoneos").glob("*.app"))
                if not apps:
                    raise RuntimeError("xcodebuild produced no iOS .app bundle.")
                app_bundle = apps[0]
                ipa_path = output / self.executable
                with zipfile.ZipFile(ipa_path, "w", zipfile.ZIP_DEFLATED) as ipa:
                    for file in sorted(app_bundle.rglob("*")):
                        if file.is_file():
                            ipa.write(file, Path("Payload") / app_bundle.name / file.relative_to(app_bundle))
            else:
                self.run(editor, "--headless", "--path", stage, "--export-release", self.preset, output / self.executable)
        if self.native_platform == "macos":
            has_sig = subprocess.run(["codesign", "-d", str(output / self.executable)], capture_output=True).returncode == 0
            sign_cmd = ["codesign", "--force", "--deep", "--sign", "-"]
            if has_sig:
                sign_cmd.append("--preserve-metadata=entitlements")
            sign_cmd.append(output / self.executable)
            self.run(*sign_cmd)
            self.run("codesign", "--verify", "--deep", "--strict", output / self.executable)
        self.audit(output)
        shutil.copy2(self.root / "LICENSE", output / "LICENSE")
        shutil.copy2(self.root / "distribution/README.txt", output / "README.txt")
        notices = output / "licenses"
        notices.mkdir()
        for source in (self.root / "distribution").glob("GODOT-*.txt"):
            shutil.copy2(source, notices / source.name)
        shutil.copy2(self.engine / "licenses/WOL-THIRD-PARTY-NOTICES.txt", notices / "WOL-THIRD-PARTY-NOTICES.txt")
        shutil.copy2(self.engine / "licenses/PS1-SPU-LICENSE.txt", notices / "PS1-SPU-LICENSE.txt")
        # The self-contained .NET runtime is distributed under its own MIT/third-party notices.
        nuget = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
        runtime_notices = 0
        for deps in output.rglob("Xeno.deps.json"):
            for dependency in json.loads(deps.read_text()).get("libraries", {}):
                name, _, number = dependency.partition("/")
                if "Microsoft.NETCore.App.Runtime." not in name:
                    continue
                package = nuget / name.removeprefix("runtimepack.").lower() / number
                for filename in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
                    source = package / filename
                    if not source.is_file():
                        raise RuntimeError("Missing .NET runtime notice: " + str(source))
                    shutil.copy2(source, notices / f"DOTNET-{name}-{filename}")
                    runtime_notices += 1
        if runtime_notices == 0 and self.native_platform not in self.MOBILE_PLATFORMS:
            raise RuntimeError("The self-contained .NET runtime/notices could not be identified.")
        native = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in output.rglob("*spatial*") if p.is_file()}
        if not native and self.native_platform in self.MOBILE_PLATFORMS:
            with zipfile.ZipFile(output / self.executable) as packed:
                for name in packed.namelist():
                    if "spatial" in Path(name).name and not name.endswith("/"):
                        native[Path(name).name] = hashlib.sha256(packed.read(name)).hexdigest()
        manifest = {
            "version": version, "target": self.args.target,
            **identity,
            "engine_commit": self.runtime["commit"],
            "engine_binary_commit": self.runtime.get("binary_commit", self.runtime["commit"]),
            "godot": self.VERSION, "native_sha256": native,
            "engine_package_sha256": self.runtime["targets"][self.args.target]["sha256"],
            "disc_content_included": False, "engine_source_included": False,
            "license": "AGPL-3.0-only",
        }
        (output / "BUILD.json").write_text(json.dumps(manifest, indent=2) + "\n")
        host = {"Linux": "linux-x64", "Windows": "windows-x64", "Darwin": "macos-universal"}[platform.system()]
        if host == self.args.target:
            # The player must start with no disc installed and report the missing disc, not crash.
            executable = output / self.executable
            if platform.system() == "Darwin":
                with (executable / "Contents/Info.plist").open("rb") as info:
                    executable = executable / "Contents/MacOS" / plistlib.load(info)["CFBundleExecutable"]
            executable.chmod(executable.stat().st_mode | 0o111)
            with tempfile.TemporaryDirectory(prefix="zenogias-no-disc-", dir=self.cache) as empty:
                self.run(executable, "--headless", "--", "--verify-package", "--install-root=" + empty, cwd=output)
        if self.native_platform in self.MOBILE_PLATFORMS:
            ext = ".apk" if self.native_platform == "android" else ".ipa"
            archive = output.parent / f"ProjectZenogias-{version}-{self.args.target}{ext}"
            shutil.copy2(output / self.executable, archive)
            archive.with_suffix(ext + ".sha256").write_text(
                hashlib.sha256(archive.read_bytes()).hexdigest() + "  " + archive.name + "\n",
                encoding="utf-8", newline="\n")
            print("PLAYER_ARCHIVE:", archive, flush=True)
            return
        archive = output.parent / f"ProjectZenogias-{version}-{self.args.target}.zip"
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as packed:
            for file in sorted(output.rglob("*")):
                if file.is_file():
                    packed.write(file, Path("ProjectZenogias") / file.relative_to(output))
        archive.with_suffix(".zip.sha256").write_text(
            hashlib.sha256(archive.read_bytes()).hexdigest() + "  " + archive.name + "\n",
            encoding="utf-8", newline="\n")
        print("PLAYER_ARCHIVE:", archive, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=DesktopRelease.TARGETS, nargs="?")
    parser.add_argument("--version", default="development")
    parser.add_argument("--output")
    parser.add_argument("--audit", type=Path, help="Audit an existing player directory without building")
    parser.add_argument("--keep-stage", action="store_true", help="Keep the export staging directory for inspection")
    args = parser.parse_args()
    release = DesktopRelease(args)
    if args.audit:
        release.audit(args.audit.resolve())
        print("AUDIT_PASS", args.audit)
    else:
        release.build()
