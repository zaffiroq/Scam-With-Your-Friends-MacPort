#!/usr/bin/env python3
"""Rebuild the UnityFS player data from the installed copy. No game files are distributed."""
from pathlib import Path
import argparse
import json
import os
import sys
import UnityPy
from UnityPy.enums import BuildTarget

GAME = "Scam With Your Friends"
VERSION = "6000.3.26f1"

def find_game():
    root = Path.home() / "Library/Application Support"
    base = Path("drive_c/Program Files (x86)/Steam/steamapps/common") / GAME
    for candidate in (root / "Steam/steamapps/common" / GAME,
                      root / "Highball/bottles/Games" / base,
                      root / "CrossOver/Bottles/Steam" / base):
        if (candidate / (GAME + "_Data") / "data.unity3d").is_file():
            return candidate
    sys.exit("Pass the installed game directory with --game.")

def prepare(source, destination):
    env = UnityPy.load(str(source))
    bundle = next(iter(env.files.values()))
    if bundle.version_engine != VERSION:
        sys.exit(f"Expected Unity {VERSION}, found {bundle.version_engine}")
    settings = [obj for obj in env.objects if obj.type.name == "BuildSettings"]
    if len(settings) != 1:
        sys.exit("Expected exactly one BuildSettings object.")
    config = settings[0].read_typetree()
    if config["m_GraphicsAPIs"] != [2, 18]:
        sys.exit("Unexpected graphics API list.")
    config["m_GraphicsAPIs"] = [16]
    settings[0].save_typetree(config)
    shaders = 0
    for obj in env.objects:
        if obj.type.name == "Shader":
            platforms = obj.read_typetree()["platforms"]
            if platforms != [14]:
                sys.exit(f"Unconverted shader {obj.path_id}: {platforms}")
            shaders += 1
    if not shaders:
        sys.exit("No shaders found.")
    for asset in bundle.files.values():
        if hasattr(asset, "target_platform"):
            asset.target_platform = BuildTarget.StandaloneOSX
            asset._m_target_platform = int(BuildTarget.StandaloneOSX)
    temp = destination.with_suffix(".tmp")
    temp.write_bytes(bundle.save())
    os.replace(temp, destination)
    print(f"Unity {VERSION}, Metal, {shaders} shaders, {len(bundle.files)} files")

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--game", type=Path)
    parser.add_argument("--converted", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    game = args.game or find_game()
    data = game / (GAME + "_Data")
    if not (data / "Managed/Assembly-CSharp.dll").is_file():
        sys.exit("The Unity Mono game build is required.")
    if args.out.resolve().is_relative_to(game.resolve()):
        sys.exit("Choose a build directory outside the game folder.")
    report = json.loads((args.converted / "data.unity3d.json").read_text())
    if any(item["failed"] for item in report):
        sys.exit("Metal compilation failed.")
    args.out.mkdir(parents=True, exist_ok=True)
    prepare(args.converted / "data.unity3d", args.out / "data.unity3d")

if __name__ == "__main__":
    main()
