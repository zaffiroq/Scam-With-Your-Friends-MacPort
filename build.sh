#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
root="$PWD"
cache="${SCAM_BUILD_DIR:-$root/work}"
mkdir -p "$cache"
cache="$(cd "$cache" && pwd)"
[[ "$(uname -m)" == arm64 ]] || { echo "Apple Silicon is required."; exit 1; }
python3 -c 'import sys; sys.exit(0 if (3, 11) <= sys.version_info[:2] <= (3, 14) else "Python 3.11–3.14 required")'
xcode-select -p >/dev/null
if [[ ! -x "$cache/portenv/bin/python" ]]; then
    python3 -m venv "$cache/portenv"
fi
"$cache/portenv/bin/python" -m pip install --disable-pip-version-check -r requirements.txt
py="$cache/portenv/bin/python"
cmake="$cache/portenv/bin/cmake"
game="${1:-$("$py" -c 'from prepare import find_game; print(find_game())')}"
game="$(cd "$game" && pwd -P)"
data="$game/Scam With Your Friends_Data"
app="${2:-$root/Scam with your friends.app}"
"$py" - "$game" "$cache" "$app" <<'PY_CHECK'
from pathlib import Path
import sys
game, cache, app = (Path(p).resolve() for p in sys.argv[1:])
if app.exists() or app.is_relative_to(game) or cache.is_relative_to(game):
    sys.exit("Choose a new output path and a build directory outside the Steam copy.")
PY_CHECK
(cd "$data" && shasum -a 256 -c "$root/game-sha256.txt") || {
    echo "Unsupported game files. Expected Steam build 27350014 (0.1.106)." >&2
    exit 1
}
[[ -f "$data/data.unity3d" ]] || { echo "Missing data.unity3d"; exit 1; }
fetch() {
    local path="$cache/$1"
    if [[ ! -f "$path" ]]; then
        curl -fLSs --retry 3 -C - -o "$path.part" "$2"
        mv "$path.part" "$path"
    fi
    echo "$3  $path" | shasum -a 256 -c -
}
"$cmake" -S tools/dxbc2metal -B tools/dxbc2metal/build -DCMAKE_POLICY_VERSION_MINIMUM=3.10
"$cmake" --build tools/dxbc2metal/build -j 4
clang -fobjc-arc -dynamiclib -O2 -framework Foundation -framework Metal tools/mtlcheck/mtlcheck.m -o tools/mtlcheck/libmtlcheck.dylib
mkdir -p "$cache/metal2"
"$py" -I tools/py/port_shaders.py "$data" "$cache/metal2" data.unity3d --validate --jobs 4
"$py" prepare.py --game "$game" --converted "$cache/metal2" --out "$cache/native-data"
"$py" -I tools/py/make_icon.py "$game/Scam With Your Friends.exe" "$cache/Game.icns"
fetch whisper.tgz https://codeload.github.com/ggml-org/whisper.cpp/tar.gz/refs/tags/v1.7.5 2fda42b57b7b8427d724551bd041616d85401fb9382e42b0349132a28920a34f
fetch audio-src.tgz https://codeload.github.com/0xShug0/audio.cpp/tar.gz/refs/tags/v0.9.3 2a8e0927bf79360b56da84f116bae85bfa0c844da2e16d787f5b1ade0743bce1
tar -xf "$cache/audio-src.tgz" -C "$cache"
audio="$cache/audio.cpp-0.9.3"
cp QwenStream.cpp "$audio/src/capi/"
printf '\n#include "QwenStream.cpp"\n' >> "$audio/src/capi/audiocpp.cpp"
"$cmake" -S "$audio" -B "$cache/audio-build" -DCMAKE_BUILD_TYPE=Release -DAUDIOCPP_VERSION=0.9.3 -DAUDIOCPP_BUILD_C_API=ON -DAUDIOCPP_MODEL_SET=custom -DAUDIOCPP_MODELS=qwen3_tts,qwen3_asr -DENGINE_ENABLE_METAL=ON -DENGINE_ENABLE_OPENMP=OFF -DGGML_OPENMP=OFF -DGGML_METAL_EMBED_LIBRARY=ON -DCMAKE_POLICY_VERSION_MINIMUM=3.10 -DAUDIOCPP_BUILD_NATIVE_MODEL_MANAGER=OFF
"$cmake" --build "$cache/audio-build" --target audiocpp -j 4
tar -xf "$cache/whisper.tgz" -C "$cache"
whisper="$cache/whisper.cpp-1.7.5"
wc="$cache/whisper-build"
"$cmake" -S "$whisper" -B "$wc" -DCMAKE_BUILD_TYPE=Release -DGGML_METAL=ON -DGGML_METAL_EMBED_LIBRARY=ON -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_EXAMPLES=ON -DWHISPER_BUILD_SERVER=OFF -DCMAKE_POLICY_VERSION_MINIMUM=3.10
"$cmake" --build "$wc" -j 4 --target whisper
cp -L "$wc/src/libwhisper.1.dylib" "$wc/ggml/src/"*.dylib "$wc/ggml/src/ggml-blas/libggml-blas.dylib" "$wc/ggml/src/ggml-metal/libggml-metal.dylib" "$cache/audio-build/bin/libaudiocpp.0.dylib" "$cache/"
clang++ -std=c++17 -O3 -dynamiclib -arch arm64 -I"$whisper/include" -I"$whisper/ggml/include" -I"$audio/include" Speech.cpp -L"$wc/src" -L"$cache/audio-build/bin" -lwhisper -laudiocpp -Wl,-rpath,@loader_path -o "$cache/libScamSpeech.dylib"
fetch rnnoise.tgz https://codeload.github.com/xiph/rnnoise/tar.gz/refs/tags/v0.1.1 1641712c9ae31f3b364e8b2f2e0ec3ce24330e76055c151f695941b0ea5d3987
tar -xf "$cache/rnnoise.tgz" -C "$cache"
rn="$cache/rnnoise-0.1.1"
clang -dynamiclib -O3 -arch arm64 -I"$rn/include" -I"$rn/src" "$rn/src/"*.c -o "$cache/librnnoise.dylib"
clang++ -std=c++17 -arch arm64 -O3 -dynamiclib VoiceBuffer.cpp -o "$cache/libmeta_voice_chat_neteq.dylib"
fetch sp.tgz https://codeload.github.com/google/sentencepiece/tar.gz/refs/tags/v0.2.0 9970f0a0afee1648890293321665e5b2efa04eaec9f1671fcf8048f456f5bb86
tar -xf "$cache/sp.tgz" -C "$cache"
sp="$cache/sentencepiece-0.2.0"
"$cmake" -S "$sp" -B "$cache/sp-build" -DCMAKE_POLICY_VERSION_MINIMUM=3.10 -DCMAKE_BUILD_TYPE=Release -DSPM_ENABLE_SHARED=OFF -DSPM_ENABLE_TCMALLOC=OFF
"$cmake" --build "$cache/sp-build" -j 4 --target sentencepiece-static
clang++ -std=c++17 -O3 -dynamiclib -arch arm64 -I"$sp/src" SentencePiece.cpp "$cache/sp-build/src/libsentencepiece.a" -o "$cache/libSentencePieceWrapper.dylib"
fetch ort.whl https://files.pythonhosted.org/packages/82/ff/4a1a6747e039ef29a8d4ee4510060e9a805982b6da906a3da2306b7a3be6/onnxruntime-1.22.1-cp311-cp311-macosx_13_0_universal2.whl f4581bccb786da68725d8eac7c63a8f31a89116b8761ff8b4989dc58b61d49a0
unzip -p "$cache/ort.whl" onnxruntime/capi/libonnxruntime.1.22.1.dylib >"$cache/libonnxruntime.dylib"
exec "$root/player.sh" "$game" "$app"
