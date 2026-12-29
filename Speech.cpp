#include "audiocpp.h"
#include "whisper.h"
#include <mach/mach.h>
#include <algorithm>
#include <cmath>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <vector>

using AudioSink = int (*)(const float *, int, void *);
extern "C" audiocpp_status audiocpp_stream_audio(audiocpp_session *, const audiocpp_request *, AudioSink, void *);

namespace {
thread_local std::string error;
void check(audiocpp_status status) {
    if (status != AUDIOCPP_OK) throw std::runtime_error(audiocpp_last_error());
}

template <typename T, void (*release)(T*)>
using Owned = std::unique_ptr<T, decltype(release)>;

struct Speech {
    std::mutex lock;
    Owned<whisper_context, whisper_free> whisper{nullptr, whisper_free};
    Owned<audiocpp_registry, audiocpp_registry_free> registry{nullptr, audiocpp_registry_free};
    Owned<audiocpp_model, audiocpp_model_free> model{nullptr, audiocpp_model_free};
    Owned<audiocpp_session, audiocpp_session_free> session{nullptr, audiocpp_session_free};
    std::string mode;
    std::string transcript;
    std::vector<float> audio;
    int rate = 0;

    Speech(const char *path, const char *task) : mode(task) {
        if (mode == "whisper") {
            auto settings = whisper_context_default_params();
            settings.use_gpu = true;
            whisper.reset(whisper_init_from_file_with_params(path, settings));
            if (!whisper) throw std::runtime_error("Whisper model load failed");
            return;
        }
        if (mode != "asr" && mode != "tts" && mode != "stream") throw std::runtime_error("Unknown speech mode");
        audiocpp_registry *r = nullptr;
        check(audiocpp_registry_create(nullptr, &r));
        registry.reset(r);
        audiocpp_model_config config{mode == "asr" ? "qwen3_asr" : "qwen3_tts", nullptr, nullptr, nullptr};
        audiocpp_model *m = nullptr;
        check(audiocpp_model_load(r, path, &config, nullptr, &m));
        model.reset(m);
        audiocpp_backend_config metal{"metal", 0, 4};
        audiocpp_session *s = nullptr;
        Owned<audiocpp_options, audiocpp_options_free> options(audiocpp_options_create(), audiocpp_options_free);
        if (mode == "stream") {
            check(audiocpp_options_set(options.get(), "qwen3_tts.perf_mode", "cuda_perf"));
            check(audiocpp_options_set(options.get(), "qwen3_tts.voice_prompt_cache_slots", "2"));
        }
        check(audiocpp_session_create(m, mode == "asr" ? "asr" : "clon",
                                      mode == "stream" ? "streaming" : "offline", &metal, options.get(), &s));
        session.reset(s);
    }

    void recognize(const float *pcm, int frames, const char *language) {
        if (!pcm || frames <= 0 || frames > 16000 * 30 || !language || mode == "tts" || mode == "stream")
            throw std::runtime_error("Expected mono, 16 kHz, <=30 s");
        transcript.clear();
        if (whisper) {
            auto p = whisper_full_default_params(WHISPER_SAMPLING_GREEDY);
            p.n_threads = 4;
            p.language = language;
            p.no_context = true;
            p.print_progress = p.print_realtime = p.print_timestamps = false;
            p.temperature_inc = 0;
            if (whisper_full(whisper.get(), p, pcm, frames) != 0)
                throw std::runtime_error("Whisper inference failed");
            for (int i = 0; i < whisper_full_n_segments(whisper.get()); ++i)
                transcript += whisper_full_get_segment_text(whisper.get(), i);
            return;
        }
        Owned<audiocpp_request, audiocpp_request_free> req(audiocpp_request_create(), audiocpp_request_free);
        check(audiocpp_request_set_audio(req.get(), pcm, frames, 16000, 1));
        check(audiocpp_request_set_option(req.get(), "language", language));
        audiocpp_result *out = nullptr;
        check(audiocpp_session_run(session.get(), req.get(), &out));
        Owned<audiocpp_result, audiocpp_result_free> result(out, audiocpp_result_free);
        const char *text = nullptr;
        check(audiocpp_result_text(out, &text, nullptr));
        if (text) transcript = text;
    }

    void synthesize(const char *text, const char *language, const float *ref, int frames, int sampleRate,
                    AudioSink sink = nullptr, void *context = nullptr) {
        if (mode != (sink ? "stream" : "tts") || !text || !*text || !language || !ref || sampleRate < 8000 ||
            sampleRate > 96000 || frames <= 0 || frames > sampleRate * 30)
            throw std::runtime_error("Invalid TTS request");
        audio.clear();
        Owned<audiocpp_request, audiocpp_request_free> req(audiocpp_request_create(), audiocpp_request_free);
        check(audiocpp_request_set_text(req.get(), text, language));
        check(audiocpp_request_set_voice_audio(req.get(), ref, frames, sampleRate, 1));
        check(audiocpp_request_set_option(req.get(), "x_vector_only_mode", "true"));
        if (sink) {
            check(audiocpp_request_set_option(req.get(), "stream_chunk_policy", "grow"));
            check(audiocpp_request_set_option(req.get(), "stream_frames_per_event", "12"));
            check(audiocpp_stream_audio(session.get(), req.get(), sink, context));
            return;
        }
        audiocpp_result *out = nullptr;
        check(audiocpp_session_run(session.get(), req.get(), &out));
        Owned<audiocpp_result, audiocpp_result_free> result(out, audiocpp_result_free);
        const float *samples = nullptr;
        size_t count = 0;
        int channels = 0;
        check(audiocpp_result_audio(out, &samples, &count, &rate, &channels));
        if (!samples || channels != 1 || rate < 8000 || rate > 96000 || !count || count > 120u * rate)
            throw std::runtime_error("Invalid TTS output");
        audio.assign(samples, samples + count);
    }
};
}

extern "C" {
int64_t available_memory_mib() {
    vm_statistics64_data_t stats{};
    mach_msg_type_number_t count = HOST_VM_INFO64_COUNT;
    auto host = mach_host_self();
    auto status = host_statistics64(host, HOST_VM_INFO64, reinterpret_cast<host_info64_t>(&stats), &count);
    mach_port_deallocate(mach_task_self(), host);
    if (status != KERN_SUCCESS) return -1;
    // Include reclaimable file-backed pages. Do not count the compressed heap as free.
    uint64_t pages = uint64_t(stats.free_count) + std::min(stats.inactive_count, stats.external_page_count);
    return int64_t(pages * vm_page_size / (1024 * 1024));
}
const char *speech_error() { return error.c_str(); }
Speech *speech_open(const char *path, const char *mode) {
    if (!path || !mode) return nullptr;
    try { return new Speech(path, mode); }
    catch (const std::exception &e) { error = e.what(); return nullptr; }
}
void speech_close(Speech *handle) { delete handle; }
const char *speech_recognize(Speech *handle, const float *pcm, int frames, const char *language) {
    if (!handle) return nullptr;
    std::lock_guard guard(handle->lock);
    try {
        handle->recognize(pcm, frames, language);
        return handle->transcript.c_str();
    } catch (const std::exception &e) { error = e.what(); return nullptr; }
}
int speech_stream(Speech *handle, const char *text, const char *language, const float *ref,
                  int frames, int rate, AudioSink sink, void *context) {
    if (!handle || !sink) return 0;
    std::lock_guard guard(handle->lock);
    try {
        handle->synthesize(text, language, ref, frames, rate, sink, context);
        return 1;
    } catch (const std::exception &e) { error = e.what(); return 0; }
}
const float *speech_synthesize(Speech *handle, const char *text, const char *language, const float *ref,
                              int frames, int rate, int *outFrames, int *outRate) {
    if (!handle || !outFrames || !outRate) return nullptr;
    std::lock_guard guard(handle->lock);
    try {
        handle->synthesize(text, language, ref, frames, rate);
        *outFrames = static_cast<int>(handle->audio.size());
        *outRate = handle->rate;
        return handle->audio.data();
    } catch (const std::exception &e) { error = e.what(); return nullptr; }
}
}
