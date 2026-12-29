// Compiled in the audio.cpp 0.9.3 C API translation unit to access the streaming session.
extern "C" AUDIOCPP_API audiocpp_status audiocpp_stream_audio(
    audiocpp_session *session, const audiocpp_request *request,
    int (*emit)(const float *, int, void *), void *context) {
    if (!session || !request || !emit) return AUDIOCPP_ERR_INVALID_ARGUMENT;
    return guard([&] {
        auto &stream = session->streaming();
        stream.set_stream_event_sink([&](const rt::StreamEvent &event) {
            if (!event.audio_output || event.audio_output->samples.empty()) return;
            const auto &audio = *event.audio_output;
            if (audio.sample_rate != 24000 || audio.channels != 1)
                throw std::runtime_error("Unexpected Qwen audio format");
            if (!emit(audio.samples.data(), static_cast<int>(audio.samples.size()), context))
                throw std::runtime_error("Synthesis cancelled");
        });
        auto status = audiocpp_stream_start(session, request);
        stream.set_stream_event_sink({});
        if (status != AUDIOCPP_OK) return status;
        audiocpp_result *result = nullptr;
        status = audiocpp_stream_finish(session, &result);
        audiocpp_result_free(result);
        return status;
    });
}
