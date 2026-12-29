#!/usr/bin/env python3
"""Assemble a local ARM64 test player. Input game files are never edited."""
import argparse
import json
from pathlib import Path
import plistlib
import shutil
import subprocess

from prepare import GAME, find_game

def clone(source, target):
    target.parent.mkdir(parents=True, exist_ok=True)
    if source.is_dir():
        subprocess.run(["/bin/cp", "-cR", str(source), str(target)], check=True)
    else:
        subprocess.run(["/bin/cp", "-c", str(source), str(target)], check=True)

def register_voice(data, cache):
    assets = data / "StreamingAssets"
    clone(cache / "asr-complete.gguf", assets / "qwen3-asr.gguf")
    clone(cache / "tts-complete.gguf", assets / "qwen3-tts/874fcb41ececda20bcbc0782d6b4ea7f7d069ea8"
          / "qwen3-tts-12hz-0.6b-base-q8_0.gguf")
    clone(cache / "managed/MacVoice.dll", data / "Managed/MacVoice.dll")
    path = data / "ScriptingAssemblies.json"
    assemblies = json.loads(path.read_text())
    assemblies["names"].append("MacVoice.dll")
    assemblies["types"].append(16)
    path.write_text(json.dumps(assemblies))
    path = data / "RuntimeInitializeOnLoads.json"
    runtime = json.loads(path.read_text())
    runtime["root"].insert(0, {"assemblyName": "MacVoice", "nameSpace": "", "className": "MacVoice",
                               "methodName": "Initialize", "loadTypes": 1, "isUnityClass": False})
    path.write_text(json.dumps(runtime))

def fix_addressables(data):
    folder = data / "StreamingAssets/aa"
    catalog = folder / "catalog.bin"
    paths = catalog.read_bytes()
    prefix = b"\\StandaloneWindows64\\"
    if paths.count(prefix) != len(list((folder / "StandaloneWindows64").glob("*.bundle"))):
        raise ValueError("Unexpected Addressables catalog")
    # Keep offsets and string lengths intact in the binary catalog.
    catalog.write_bytes(paths.replace(prefix, b"/StandaloneWindows64/"))

def assemble(cache, game, app):
    source = game / (GAME + "_Data")
    module = cache / "unity/TargetSupport.pkg.tmp/Payload"
    player = module / "Variations/macos_arm64_player_nondevelopment_mono/UnityPlayer.app"
    steam = cache / "Steamworks.NET-2025.163.0/com.rlabrecque.steamworks.net"
    bcl = cache / "bcl"
    if not (bcl / "mscorlib.dll").is_file():
        raise SystemExit("The macOS Unity Mono libraries are required.")
    if app.exists() or app.resolve().is_relative_to(game.resolve()):
        raise SystemExit("Choose a new app path outside the game folder.")
    contents = app / "Contents"
    data = contents / "Resources/Data"
    frameworks = contents / "Frameworks"
    clone(player, app)
    clone(module / "MonoBleedingEdge", contents / "MonoBleedingEdge")
    clone(module / "Source/Player/MacPlayer/MacPlayerEntryPoint/Resources/MainMenu.nib",
          contents / "Resources/MainMenu.nib")
    plugin = Path("PlugIns/steam_api.bundle/Contents")
    for file in ("Info.plist", "MacOS/libsteam_api.dylib"):
        clone(steam / "Plugins/steam_api.bundle/Contents" / file, contents / plugin / file)
    for lib in cache.glob("lib*.dylib"):
        clone(lib, frameworks / lib.name)
    (frameworks / "libwhisper.dylib").symlink_to("libwhisper.1.dylib")
    for item in source.iterdir():
        if item.name not in {"Plugins", "Managed", "Resources", "data.unity3d", "StreamingAssets"}:
            clone(item, data / item.name)
    for item in (source / "StreamingAssets").iterdir():
        if item.name not in {"kolkata-arm-speech", "kolkata-x64-speech", "kolkata-qwen-runtime", "KolkataWebRTC"}:
            clone(item, data / "StreamingAssets" / item.name)
    clone(cache / "native-data/data.unity3d", data / "data.unity3d")
    for item in (source / "Managed").glob("*.dll"):
        choices = [cache / "managed", module / "Variations/mono/Managed", bcl, bcl / "Facades"]
        native = next((folder / item.name for folder in choices if (folder / item.name).is_file()), item)
        clone(native, data / "Managed" / item.name)
    register_voice(data, cache)
    fix_addressables(data)
    (contents / "Resources/steam_appid.txt").write_text("4954910\n")
    info = {
        "CFBundleExecutable": "UnityPlayer", "CFBundleName": GAME,
        "CFBundleDisplayName": GAME + " Native", "CFBundlePackageType": "APPL",
        "CFBundleIdentifier": "local.scamwithyourfriends.native", "CFBundleVersion": "27350014",
        "CFBundleShortVersionString": "0.1.106", "CFBundleInfoDictionaryVersion": "6.0",
        "CFBundleDevelopmentRegion": "en", "NSPrincipalClass": "NSApplication",
        "NSMainNibFile": "MainMenu", "NSHighResolutionCapable": True,
        "NSMicrophoneUsageDescription": "The microphone is used for voice chat and speech recognition.",
        "UnityBuildNumber": "de8167e7440c", "LSMinimumSystemVersion": "14.0"
    }
    if (cache / "Game.icns").exists():
        clone(cache / "Game.icns", contents / "Resources/Game.icns")
        info["CFBundleIconFile"] = "Game.icns"
    (contents / "Info.plist").write_bytes(plistlib.dumps(info))
    for path in [*frameworks.glob("*.dylib"), *(contents / "PlugIns").glob("*.bundle"), app]:
        if path.is_symlink():
            continue
        subprocess.run(["codesign", "--force", "--sign", "-", str(path)], check=True)
    subprocess.run(["codesign", "--verify", "--deep", "--strict", str(app)], check=True)
    print(app)

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("cache", type=Path)
    parser.add_argument("app", type=Path)
    parser.add_argument("--game", type=Path)
    args = parser.parse_args()
    assemble(args.cache.resolve(), args.game or find_game(), args.app.resolve())
