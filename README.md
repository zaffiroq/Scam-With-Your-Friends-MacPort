# Scam With Your Friends MacPort

[Steam](https://store.steampowered.com/app/4954910/)

Build an unofficial Apple Silicon app from your own Windows Steam installation. The game runs in the ARM64 Unity player with Metal and native Steam for macOS. The repository contains the build tools and patches. The game, the player, the voice models and the finished app stay on your Mac.

**Supported input** — Steam app 4954910, Windows build **27350014** (0.1.106), Unity 6000.3.26f1 Mono. The build checks the exact input files before applying patches. A different game update may require a new port revision.

## Build on macOS

Use an Apple Silicon Mac with macOS 14 or later, 16 GB of memory recommended for Qwen, native Python 3.11–3.14, Xcode Command Line Tools and an internet connection. Allow at least 35 GB of free space in addition to the Steam installation. The first build compiles Metal shaders and downloads several gigabytes. The app itself is about 9 GB.

1. Install the Command Line Tools with `xcode-select --install` if needed. Run `python3 --version` and `uname -m` in a native terminal. The architecture should be `arm64`.
2. Locate the **Windows** game installation. The folder must contain `Scam With Your Friends.exe` and `Scam With Your Friends_Data`. Use the [SteamCMD instructions](#getting-the-windows-files) if you only have macOS.
3. Run these commands, replacing the game path with your own.

```bash
git clone https://github.com/zaffiroq/Scam-With-Your-Friends-MacPort.git
cd Scam-With-Your-Friends-MacPort
./build.sh "$HOME/Games/Scam With Your Friends"
```

4. Sign in to Steam for macOS with the account that owns the game. Open the generated app in Finder or run `open "Scam with your friends.app"`. Allow microphone access at the macOS prompt. Select Qwen3-TTS for speech synthesis and set your call language. For local recognition, choose **Qwen3-ASR (Whisper Base)** or **Qwen3-ASR (Whisper Small)**. The name in parentheses identifies the fallback model.

`./install.sh` copies the signed app to `~/Applications/Scam with your friends Native.app`. It builds first if needed and preserves an existing installation. To build into a different location, pass a new app path as the second argument to `build.sh`. Use `SCAM_BUILD_DIR` to put the dedicated cache on another volume. The build writes its intermediate files into `work/` by default. Keep the source game and the build directory separate.

## Getting the Windows files

Use an existing Steam installation from Windows or download the Windows build with [Valve SteamCMD](https://developer.valvesoftware.com/wiki/SteamCMD). In the SteamCMD console, use an absolute directory and your Steam account name. Enter credentials and Steam Guard codes only at Steam's prompts.

```text
@sSteamCmdForcePlatformType windows
force_install_dir "/Users/yourname/Games/Scam With Your Friends"
login your_steam_account
app_update 4954910 validate
quit
```

SteamCMD installs the current Steam build. Check the supported version above before building. The port accepts the game directory directly and also looks for it under the default Steam library and existing Highball or CrossOver Steam libraries. No compatibility layer is required to run the built app.

## What's included

- ARM64 Unity Mono, validated Metal shaders, native Steamworks.NET and WebRTC, local icon extraction and a locally signed app.
- Metal integer rendering-layer outputs for the triplanar wall shaders. Closed break rooms and meeting rooms hide selected furniture and fixtures until the door opens or the player or camera enters.
- The stairwell keeps the first floor's directional light across floor transitions. The game's floor streamer resumes control outside the stairwell.
- Borderless fullscreen uses the selected game resolution. The menu uses one full-screen camera and checks room visibility from its position.
- The desktop prepares the selected wallpaper and app icons when a workspace is available. It keeps the initialized UI between visits and loads other wallpapers on demand.
- Addressables path fixes for the in-game desktop and its applications.
- Qwen3-ASR and streaming Qwen3-TTS 0.6B Q8 through audio.cpp with Metal, voice prompt caching and an adaptive playback buffer.
- Native decoded PCM playback for live calls, the game's configured silence threshold (1.25 seconds by default) and early delivery of optional short acknowledgements.
- The adapter tries Qwen3-ASR first for every call language. It can start transcribing after 250 ms of silence and reuses the result only when the final audio and language match. Resuming speech invalidates the preview.
- For a single whole-dollar amount in English, the adapter checks the number with a second decode at a slightly different speed. If the readings disagree, a third decode must confirm the correction. This can add recognition time on longer turns.
- Hebrew and Estonian are outside the [official Qwen3-ASR language list](https://huggingface.co/Qwen/Qwen3-ASR-0.6B). Recognition in these languages is experimental. The adapter uses the bundled Whisper model if Qwen fails or returns Arabic script for Hebrew.
- Local saves and settings under `~/Library/Application Support/local.scamwithyourfriends.native`. Back up this directory before moving profiles.

## Verification and limitations

The original port was tested on a MacBook Air M4 with 16 GB of memory. Steam login, solo lobby, desktop, speech input and audible Russian replies worked. Windows multiplayer and invitations still need a second player for an end-to-end test.

The checkout built and launched on the same Mac with Python 3.14.7. All 15,400 shader variants passed conversion. The corrected triplanar shaders passed a Metal pipeline test with an `R8Uint` attachment. In the solo lobby, the wall concealed the furniture in the adjacent room.

In a local test with synthetic Russian speech, a 600 ms pause inside a sentence produced one complete transcript. The final recognition step took 6 ms after the silence threshold in the repeat test. This measures the adapter alone, without a server request or voice playback.

Before the pause fix, three Russian turns took **2.26–2.40 seconds** from the last voiced sample to audio in Unity. The server portion alone took 1.10–1.38 seconds. Warm Qwen synthesis delivered the first block in 220–260 ms. Short acknowledgements are counted separately. The remote dialogue service needs a network connection. Response time and recognition accuracy vary.

To inspect the result, run the commands below. Look for `[MacVoice]` and `[Turn]` for audio, and `[Frames]` for menu, computer entry and desktop frame intervals. The entry measurement includes the camera transition. Menu and desktop summaries cover up to ten seconds each. Unity may report unavailable CPU or GPU timings as `n/a`. The log can contain dialogue and account identifiers. Redact it before sharing.

```bash
codesign --verify --deep --strict "Scam with your friends.app"
file "Scam with your friends.app/Contents/MacOS/UnityPlayer"
open -n "Scam with your friends.app" --args -scamMeasure -logFile "$PWD/player.log"
```

If the build reports a checksum mismatch, check the game version and validate your installation in Steam. If audio is missing, check the selected voice model, microphone permission and the in-game volume. A new build requires a fresh output path.

## Credits

Based on the shader conversion and icon tools from [Schedule I MacPort](https://github.com/grovebit/Schedule-I-macport/tree/cd91518447f6a1ef8af8f44e470e817087e783a0) by grovebit. See [its MIT notice](LICENSE-ScamWithYourFriends) and [HLSLcc's license](tools/hlslcc/license.txt). The builder downloads [audio.cpp](https://github.com/0xShug0/audio.cpp), [Qwen models](https://huggingface.co/audio-cpp/audio.cpp-gguf), [whisper.cpp](https://github.com/ggml-org/whisper.cpp), [Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET) and the other pinned dependencies in `build.sh` and `player.sh`. Their own terms apply. This community project is independent of the game developers, publisher, Valve and Unity.
