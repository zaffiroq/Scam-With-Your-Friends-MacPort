using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Whisper;

public sealed class MacVoice : IDisposable {
    const string Library = "ScamSpeech";
    [DllImport(Library)] static extern IntPtr speech_open(string path, string mode);
    [DllImport(Library)] static extern void speech_close(IntPtr handle);
    [DllImport(Library)] static extern IntPtr speech_error();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int AudioSink(IntPtr samples, int frames, IntPtr context);
    [DllImport(Library)] static extern int speech_stream(IntPtr handle, string text, string language,
        float[] samples, int length, int rate, AudioSink sink, IntPtr context);
    [DllImport(Library)] static extern IntPtr speech_recognize(IntPtr handle, float[] samples, int length, string language);
    [DllImport("libwhisper")] static extern IntPtr whisper_print_system_info();
    [DllImport(Library)] static extern long available_memory_mib();
    [DllImport("meta_voice_chat_neteq")] static extern void voice_counts(
        out ulong packets, out ulong audible, out ulong silent, out ulong gaps);
    static ulong lastPackets;
    static float peakOutput;
    public static void SpeakerOutput(float rms) {
        if (rms > peakOutput) peakOutput = rms;
        if (rms > 0.001f && Volatile.Read(ref waitingForSound) != 0 &&
            Interlocked.Exchange(ref waitingForSound, 0) != 0)
            Interlocked.Exchange(ref outputAt, Now());
    }

    // The recognition pipeline counts silence at 16 kHz. Time the last voiced
    // sample separately from the final ASR result and the first audible block.
    static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
    static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    static long lastEnd, finalized, submitted, received, firstFrame, outputAt, endOfSpeech;
    static int waitingForSound;
    static bool measuring, fillerFrame;
    static float originalPause;
    // A short pause can occur inside a sentence. Only the game's final
    // inference may submit a turn. A preview never publishes a transcript.
    const int PreviewSilenceSamples = 4000;
    static float[] previewSamples;
    static Task<string> preview;
    static string previewLanguage;
    static bool HasQwen => !string.IsNullOrEmpty(modelPath) && File.Exists(modelPath);

    // The game's two local provider IDs select the fallback model. The menu
    // and the in-game phone both format these IDs through the same methods.
    static bool UsesQwenLabel(string choice) =>
        (choice == "WhisperBase" || choice == "WhisperSmall") && HasQwen;

    public static string RecognitionLabel(string localized, string choice) =>
        UsesQwenLabel(choice) ? "Qwen3-ASR (" + localized + ")" : localized;

    public static string RecognitionDescription(string localized, string choice, string language) {
        if (!UsesQwenLabel(choice)) return localized;
        if (language?.StartsWith("ru", StringComparison.OrdinalIgnoreCase) == true)
            return "Речь распознаёт Qwen3-ASR на этом Mac. При сбое используется резервная модель Whisper. " + localized;
        if (language?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true)
            return "Qwen3-ASR runs locally. Whisper is the fallback. " + localized;
        return "Qwen3-ASR → Whisper. " + localized;
    }

    public static bool AllowPartial() => !HasQwen;

    public static float ResponsePause(float seconds, int silence, List<float> buffer, string language) {
        originalPause = seconds;
        if (silence == 0) {
            previewSamples = null;
        } else if (silence >= PreviewSilenceSamples && previewSamples == null &&
                   (preview == null || preview.IsCompleted) && HasQwen) {
            // The finalizer trims trailing silence to the same 250 ms.
            // Copy on the capture thread, before the buffer can be reused.
            int count = buffer.Count - silence + PreviewSilenceSamples;
            if (count >= 17600 && count <= 30 * 16000) {
                var snapshot = new float[count];
                buffer.CopyTo(0, snapshot, 0, count);
                previewSamples = snapshot;
                previewLanguage = language;
                preview = Task.Run(() => {
                    lock (recognitionLock) {
                        return RecognizeQwen(snapshot, language);
                    }
                });
            }
        }
        return seconds;
    }
    public static void UtteranceEnded(int silenceSamples) {
        finalized = Now();
        lastEnd = finalized - silenceSamples * System.Diagnostics.Stopwatch.Frequency / 16000;
    }
    public static void Submitted(bool typed) {
        long now = Now();
        submitted = !typed && lastEnd > 0 && Ms(now - finalized) < 3000 ? now : 0;
        endOfSpeech = lastEnd;
        lastEnd = 0;
        received = 0;
        if (measuring && submitted != 0) {
            Debug.Log($"[Turn] endPauseMs={Ms(finalized - endOfSpeech):F0} configuredMs={originalPause * 1000:F0} asrMs={Ms(now - finalized):F0}");
        }
    }
    public static double FillerDelay(double seconds) =>
        submitted != 0 && Ms(Now() - submitted) < 800 ? 0.04 : seconds;
    public static void ResponseReceived() {
        if (submitted != 0) received = Now();
    }
    public static void FirstAudio(bool filler) {
        if (!measuring || submitted == 0) return;
        long now = Now();
        if (Ms(now - submitted) > 15000) return;
        firstFrame = now;
        fillerFrame = filler;
        Interlocked.Exchange(ref outputAt, 0);
        Volatile.Write(ref waitingForSound, 1);
        if (!filler) submitted = 0;
    }
    static void MeasureOutput() {
        long played = Interlocked.Exchange(ref outputAt, 0);
        if (played == 0) return;
        string type = fillerFrame ? "filler" : "reply";
        Debug.Log($"[Turn] type={type} firstFrameMs={Ms(firstFrame - endOfSpeech):F0} outputMs={Ms(played - endOfSpeech):F0} " +
                  $"afterServerMs={(received == 0 ? -1 : Ms(played - received)):F0}");
    }
    [DllImport("libaudiocpp.0.dylib")] static extern uint audiocpp_abi_version();
    [DllImport("libaudiocpp.0.dylib")] static extern IntPtr audiocpp_build_version();
    public static void CheckRuntime(string root) {
        if (audiocpp_abi_version() != 0x0200 ||
            Marshal.PtrToStringAnsi(audiocpp_build_version()) != "0.9.3")
            throw new InvalidDataException("Incompatible audio.cpp runtime");
    }
    public static long AvailableMemory(out long physical, out long commit) {
        physical = commit = available_memory_mib();
        return physical;
    }
    public static void CheckWhisper() {
        if (whisper_print_system_info() == IntPtr.Zero) throw new IOException("Whisper unavailable");
    }
    public static void CheckMemory(string path) {
        if (available_memory_mib() < 512 || !File.Exists(path))
            throw new IOException("Whisper model unavailable or insufficient RAM");
    }
    public static IntPtr OpenWhisper(string path) {
        CheckMemory(path);
        var model = speech_open(path, "whisper");
        if (model == IntPtr.Zero) throw Error();
        return model;
    }
    public static void CloseWhisper(IntPtr model) => speech_close(model);
    static Exception Error() => new IOException(Marshal.PtrToStringAnsi(speech_error()));
    static readonly object synthesisLock = new object();
    static IntPtr synthesis;
    static string synthesisPath;
    static Timer idle;
    static bool quitting;
    volatile bool disposed;
    string model;
    public static bool Choose(out string backend, bool checkMemory) {
        backend = "metal";
        return SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Metal &&
               SystemInfo.systemMemorySize >= 12000 && (!checkMemory || synthesis != IntPtr.Zero || available_memory_mib() >= 2304);
    }
    static void ReleaseModel() {
        if (synthesis != IntPtr.Zero) speech_close(synthesis);
        synthesis = IntPtr.Zero;
        synthesisPath = null;
    }
    static void OpenModel(string path) {
        if (quitting) throw new ObjectDisposedException("QwenTts");
        if (synthesis != IntPtr.Zero && path == synthesisPath) return;
        ReleaseModel();
        synthesis = speech_open(path, "stream");
        if (synthesis == IntPtr.Zero) throw Error();
        synthesisPath = path;
        Debug.Log("[MacVoice] Qwen3 TTS initialized");
    }
    public void Load(string path, string backend) {
        lock (synthesisLock) {
            if (disposed) throw new ObjectDisposedException("QwenTts");
            idle.Change(Timeout.Infinite, Timeout.Infinite);
            OpenModel(path);
            model = path;
        }
    }
    public void Synthesize(string text, string language, float[] reference, Action<float[]> emit, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        lock (synthesisLock) {
            if (disposed || model == null) throw new ObjectDisposedException("QwenTts");
            idle.Change(Timeout.Infinite, Timeout.Infinite);
            OpenModel(model);
            int total = 0;
            var pending = new List<float>(24000);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            long firstChunk = -1;
            bool playing = false;
            Exception failure = null;
            AudioSink sink = (samples, frames, context) => {
                if (token.IsCancellationRequested || disposed) return 0;
                try {
                    var pcm = new float[frames];
                    Marshal.Copy(samples, pcm, 0, frames);
                    total += frames;
                    if (firstChunk < 0) firstChunk = timer.ElapsedMilliseconds;
                    if (playing) {
                        emit(pcm);
                    } else {
                        pending.AddRange(pcm);
                        // Wait for a useful lead before starting playback. Slow generation
                        // needs a larger buffer to avoid gaps between codec blocks.
                        double bufferedMs = total / 24.0;
                        double decodedMs = timer.ElapsedMilliseconds - firstChunk;
                        if ((bufferedMs >= 240 && decodedMs < bufferedMs * 0.7) ||
                            (bufferedMs >= 560 && decodedMs < bufferedMs * 0.85)) {
                            emit(pending.ToArray());
                            pending.Clear();
                            playing = true;
                        }
                    }
                    return 1;
                } catch (Exception ex) {
                    failure = ex;
                    return 0;
                }
            };
            int success = speech_stream(synthesis, text, language, reference, reference.Length, 24000, sink, IntPtr.Zero);
            GC.KeepAlive(sink);
            token.ThrowIfCancellationRequested();
            if (failure != null) throw failure;
            if (success == 0 || total == 0) throw Error();
            if (!playing) emit(pending.ToArray());
            Debug.Log("[MacVoice] Qwen3 TTS samples: " + total + " first_ms=" + firstChunk +
                      " total_ms=" + timer.ElapsedMilliseconds + " streamed=" + playing);
        }
    }
    public void Dispose() {
        disposed = true;
        idle?.Change(90000, Timeout.Infinite);
    }
    static readonly object recognitionLock = new object();
    static IntPtr recognition;
    static string modelPath;
    public static void Initialize() {
        modelPath = Path.Combine(Application.streamingAssetsPath, "qwen3-asr.gguf");
        Directory.SetCurrentDirectory(Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "..", "..")));
        Debug.Log("[MacVoice] Microphone devices: " + Microphone.devices.Length);
        Debug.Log("[MacVoice] Available memory MiB: " + available_memory_mib());
        Debug.Log("[MacVoice] Active scene: " + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
            Debug.Log("[MacVoice] Scene: " + scene.name);
        measuring = Array.IndexOf(Environment.GetCommandLineArgs(), "-scamMeasure") >= 0;
        MacFrames.Initialize();
        if (measuring)
            Application.onBeforeRender += Measure;
        idle = new Timer(_ => {
            lock (synthesisLock) ReleaseModel();
        }, null, Timeout.Infinite, Timeout.Infinite);
        Application.quitting += () => {
            quitting = true;
            idle.Dispose();
            lock (synthesisLock) ReleaseModel();
            lock (recognitionLock) {
                if (recognition != IntPtr.Zero) speech_close(recognition);
                recognition = IntPtr.Zero;
            }
        };
        if (File.Exists(modelPath)) Task.Run(() => {
            lock (recognitionLock) {
                if (OpenASR() == IntPtr.Zero) Debug.LogWarning("[MacVoice] " + Error().Message);
                else Debug.Log("[MacVoice] Qwen3 ASR initialized");
            }
        });
    }
    public static void DesktopReady() {
        MacFrames.DesktopReady();
        Debug.Log("[MacPort] Desktop initialized, available memory MiB: " + available_memory_mib());
    }
    static int frames;
    static float start;
    static void Measure() {
        MeasureOutput();
        float current = Time.realtimeSinceStartup;
        if (frames == 0) start = current;
        frames++;
        if (current - start < 10) return;
        Debug.Log("[MacVoice] Average FPS: " + (frames / (current - start)).ToString("F1"));
        voice_counts(out ulong packets, out ulong audible, out ulong silent, out ulong gaps);
        if (lastPackets != packets) {
            Debug.Log("[MacVoice] Playback packets=" + packets + " audible=" + audible +
                      " silent=" + silent + " underruns=" + gaps + " rms=" + peakOutput.ToString("F5"));
            lastPackets = packets;
        }
        peakOutput = 0;
        frames = 0;
    }
    static IntPtr OpenASR() {
        if (recognition == IntPtr.Zero) recognition = speech_open(modelPath, "asr");
        return recognition;
    }
    // Both the speculative and final paths use the same language and
    // numerical checks. The native result is owned by the session.
    static string RecognizeQwen(float[] samples, string language) {
        if (quitting || OpenASR() == IntPtr.Zero) return null;
        string code = string.IsNullOrEmpty(language) || language == "auto" ? "Auto" : language;
        string Decode(float[] input, string hint) {
            IntPtr result = speech_recognize(recognition, input, input.Length, hint);
            return result == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(result);
        }
        string text = Decode(samples, code);
        // Qwen can emit Arabic script for Hebrew input. Let the existing
        // multilingual fallback handle a result in the wrong alphabet.
        if (code == "he" && text != null && System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u0600-\u06ff]"))
            return null;
        return code == "en" ? EnglishAmounts.Verify(text, samples, input => Decode(input, "English")) : text;
    }
    public static async Task<WhisperResult> Recognize(SafeHandle fallback, float[] samples, WhisperManager settings) {
        string language = settings.language ?? "auto";
        bool useQwen = HasQwen;
        var candidate = previewSamples;
        var pending = preview;
        previewSamples = null;
        if (useQwen && language == previewLanguage && candidate != null && pending != null && candidate.Length == samples.Length) {
            // A pause followed by more speech or a new call must never reuse
            // a transcript from the previous waveform.
            bool match = true;
            for (int i = 0; i < samples.Length; ++i) {
                if (samples[i] != candidate[i]) {
                    match = false;
                    break;
                }
            }
            if (match) {
                string cached = await pending;
                if (!string.IsNullOrWhiteSpace(cached)) {
                    if (measuring) Debug.Log("[MacVoice] Reused pause recognition, samples: " + samples.Length);
                    return Transcript(cached, samples.Length, language);
                }
            }
        }
        return await Task.Run(() => {
            lock (recognitionLock) {
                string text = useQwen ? RecognizeQwen(samples, language) : null;
                if (text != null) {
                    if (measuring) Debug.Log("[MacVoice] Qwen3 ASR language=" + language + " samples: " + samples.Length);
                    return Transcript(text, samples.Length, language);
                }
                bool acquired = false;
                try {
                    fallback.DangerousAddRef(ref acquired);
                    IntPtr value = speech_recognize(fallback.DangerousGetHandle(), samples, samples.Length, language);
                    if (value == IntPtr.Zero) throw Error();
                    text = Marshal.PtrToStringAnsi(value);
                } finally {
                    if (acquired) fallback.DangerousRelease();
                }
                return Transcript(text, samples.Length, language);
            }
        });
    }
    static WhisperResult Transcript(string text, int length, string language) {
        var segments = new List<WhisperSegment>();
        if (!string.IsNullOrWhiteSpace(text))
            segments.Add(new WhisperSegment(0, text, 0, (ulong)(length / 160)));
        int languageId = WhisperLanguage.GetLanguageId(language);
        return new WhisperResult(segments, Math.Max(0, languageId));
    }
}
