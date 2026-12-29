#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
app="$PWD/Scam with your friends.app"
if [[ ! -d "$app" ]]; then
    ./build.sh "${1:-}" "$app"
fi
codesign --verify --deep --strict "$app"
dest="$HOME/Applications/Scam with your friends Native.app"
mkdir -p "$HOME/Applications"
if [[ -e "$dest" ]]; then
    echo "The app already exists. Move it before installing the new build."
    exit 1
fi
cp -cR "$app" "$dest"
codesign --verify --deep --strict "$dest"
open -R "$dest"
