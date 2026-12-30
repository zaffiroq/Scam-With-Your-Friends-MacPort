#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
root="$PWD"
cache="${SCAM_BUILD_DIR:-$root/work}"
mkdir -p "$cache/managed"
cache="$(cd "$cache" && pwd)"
py="$cache/portenv/bin/python"
game="${1:-$("$py" -c 'from prepare import find_game; print(find_game())')}"
data="$game/Scam With Your Friends_Data"
app="${2:-$root/Scam with your friends.app}"
fetch() {
    local path="$cache/$1"
    if [[ ! -f "$path" ]]; then
        curl -fLSs --retry 3 -C - -o "$path.part" "$2"
        mv "$path.part" "$path"
    fi
    echo "$3  $path" | shasum -a 256 -c -
}
unity=https://download.unity3d.com/download_unity/de8167e7440c
fetch unityplayer.pkg "$unity/MacEditorTargetInstaller/UnitySetup-Mac-Mono-Support-for-Editor-6000.3.26f1.pkg" 135bc3ad369d432a64d638f61d7907cb4e71a44062059436c583cf46f5bea406
u="$cache/unity/TargetSupport.pkg.tmp/Payload"
if [[ ! -d "$u/Variations" ]]; then
    mkdir -p "$cache/unity" "$cache/unity-pkg" "$u"
    xar -xf "$cache/unityplayer.pkg" -C "$cache/unity-pkg" TargetSupport.pkg.tmp/Payload
    tar -xf "$cache/unity-pkg/TargetSupport.pkg.tmp/Payload" -C "$u"
fi
if [[ ! -f "$cache/bcl/mscorlib.dll" ]]; then
    if [[ ! -f "$cache/editor-running.pkg" ]]; then
        curl -fLSs --retry 3 --range 0-1082130431 -o "$cache/editor-running.pkg" "$unity/MacEditorInstallerArm64/Unity-6000.3.26f1.pkg"
    fi
    "$py" mono.py "$cache/editor-running.pkg" "$cache/bcl"
fi
fetch steamworks.tgz https://codeload.github.com/rlabrecque/Steamworks.NET/tar.gz/refs/tags/2025.163.0 1ded6cbc297e9010266cae19ae07f75b805709cc0a6b7e3014160bb3fd21a657
fetch webrtc.tgz https://download.packages.unity.com/com.unity.webrtc/-/com.unity.webrtc-3.0.0.tgz c35c8f117760dcf68306455ee7f088c6522e864b5b7c5705c51ab2ba82a5fbbc
fetch dotnet.tgz https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.401/dotnet-sdk-10.0.401-osx-arm64.tar.gz d143ccec4474dce17d7b778854598137a2599b81828bce51e809897fe8bdf035
fetch cecil.nupkg https://api.nuget.org/v3-flatcontainer/mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg d2a23832aaa948ba9a01acc42b5726e34c5f995958f1b30d45c0e7c70b3a72d5
models=https://huggingface.co/audio-cpp/audio.cpp-gguf/resolve/b0cc520b36ebcf0434a97184224a670677379895
fetch asr-complete.gguf "$models/Qwen3-ASR-0.6B-GGUF/qwen3-asr-0.6b-q8_0.gguf" 5c53bbb9a6b2ade85c16c290c560658ca18b78a23c323378528f1f945683fcbe
fetch tts-complete.gguf "$models/Qwen3-TTS-12Hz-0.6B-Base-GGUF/qwen3-tts-12hz-0.6b-base-q8_0.gguf" c7d0e6c9485a25ae1f6a4c0796f0023230a0051c44cbd2bd05d73770f2cce637
mkdir -p "$cache/dotnet"
if [[ ! -x "$cache/dotnet/dotnet" ]]; then
    tar -xf "$cache/dotnet.tgz" -C "$cache/dotnet"
fi
tar -xf "$cache/steamworks.tgz" -C "$cache"
tar -xOf "$cache/webrtc.tgz" package/Runtime/Plugins/macOS/libwebrtc.dylib > "$cache/libwebrtc.dylib"
unzip -p "$cache/cecil.nupkg" lib/netstandard2.0/Mono.Cecil.dll > "$cache/managed/Mono.Cecil.dll"
v="$cache/Steamworks.NET-2025.163.0/com.rlabrecque.steamworks.net"
export DOTNET_ROOT="$cache/dotnet" DOTNET_CLI_HOME="$cache/dotnet-home" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
csc="$DOTNET_ROOT/sdk/10.0.401/Roslyn/bincore/csc.dll"
d="$data"
"$DOTNET_ROOT/dotnet" "$csc" -nologo -target:library -optimize+ -unsafe -nostdlib -langversion:9 -define:UNITY_STANDALONE_OSX,UNITY_STANDALONE,UNITY_64,UNITY_5_3_OR_NEWER,UNITY_2017_1_OR_NEWER,UNITY_2022_3_OR_NEWER,UNITY_6000_0_OR_NEWER -r:"$d/Managed/mscorlib.dll" -r:"$d/Managed/netstandard.dll" -r:"$d/Managed/System.dll" -r:"$d/Managed/System.Core.dll" -r:"$u/Variations/mono/Managed/UnityEngine.CoreModule.dll" -out:"$cache"/managed/com.rlabrecque.steamworks.net.dll -recurse:"$v/Runtime/*.cs"
"$DOTNET_ROOT/dotnet" "$csc" -nologo -target:library -optimize+ -nostdlib -langversion:9 -r:"$d/Managed/mscorlib.dll" -r:"$d/Managed/netstandard.dll" -r:"$d/Managed/System.dll" -r:"$d/Managed/System.Core.dll" -r:"$u/Variations/mono/Managed/UnityEngine.CoreModule.dll" -r:"$u/Variations/mono/Managed/UnityEngine.AudioModule.dll" -r:"$d/Managed/Metater.MetaSave.dll" -r:"$d/Managed/com.whisper.unity.dll" -out:"$cache"/managed/MacVoice.dll MacVoice.cs EnglishAmounts.cs RoomVisibility.cs MacFrames.cs MacDesktop.cs
set -e
mkdir -p "$cache"/managed
printf 'global using System; global using System.IO; global using System.Collections.Generic; global using System.Linq;\n' > "$cache"/managed/Common.cs
printf '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.12"}}}' > "$cache"/managed/Adapt.runtimeconfig.json
"$DOTNET_ROOT/dotnet" "$csc" -nologo -out:"$cache"/managed/Adapt.dll -target:exe -r:"$cache"/managed/Mono.Cecil.dll -r:"$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.12/ref/net10.0/netstandard.dll" -r:"$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.12/ref/net10.0/System.Runtime.dll" -r:"$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.12/ref/net10.0/System.Linq.dll" -r:"$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.12/ref/net10.0/System.Collections.dll" -r:"$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.12/ref/net10.0/System.Console.dll" "$cache"/managed/Common.cs Adapt.cs
"$DOTNET_ROOT/dotnet" "$cache"/managed/Adapt.dll "$d/Managed" "$cache"/managed
"$py" assemble.py "$cache" "$app" --game "$game"
