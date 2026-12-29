#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <new>
#include <vector>

// The game supplies decoded PCM on the audio thread, in sequence-number order.
// Keep enough space for bursts while bounding the live playback delay.
namespace {
struct Network {
    uint16_t current, target, jitter, expand, speechExpand, preemptive, accelerate;
    int32_t waiting[4];
    uint32_t reordered, packets;
    uint16_t reorderRate, maxReorder;
    float operations[9];
};
struct Stats {
    Network network;
    uint64_t lifetime[13];
    uint32_t current, target;
    uint64_t pending;
    uint32_t packetsPerSecond;
};
static_assert(sizeof(Stats) == 208);

struct Buffer {
    const int rate, channels;
    int minDelay, maxDelay, extra;
    std::vector<float> pcm;
    size_t read = 0, used = 0;
    int packetSize = 0;
    uint16_t latest = 0;
    bool started = false, haveSequence = false;
    Stats stats{};
    Buffer(int hz, int ch, int packets, int maximum, int minimum, int additional)
        : rate(hz), channels(ch), minDelay(minimum), maxDelay(maximum), extra(additional),
          pcm(size_t(hz) * ch * std::clamp(packets, 8, 200) / 50) {}
    int ms() const { return int(used * 1000 / (rate * channels)); }
    int delay() const { return std::clamp(minDelay + extra, 0, maxDelay); }
    void discard(size_t count) {
        count = std::min(count, used);
        read = (read + count) % pcm.size();
        used -= count;
    }
};
std::atomic<uint64_t> outputFrames{0};
std::atomic<uint64_t> silentFrames{0};
std::atomic<uint64_t> deliveredPackets{0};
std::atomic<uint64_t> underruns{0};
}

extern "C" {
Buffer *create_neteq(int rate, int channels, int packets, int maximum, int minimum, int additional) {
    if (rate < 8000 || rate > 96000 || channels < 1 || channels > 2 || packets < 1) return nullptr;
    try {
        return new Buffer(rate, channels, packets, std::clamp(maximum, 20, 2000),
                          std::clamp(minimum, 0, 1000), std::clamp(additional, 0, 1000));
    } catch (...) { return nullptr; }
}
void free_neteq(Buffer *b) { delete b; }
void flush(Buffer *b) {
    if (!b) return;
    b->read = b->used = 0;
    b->started = b->haveSequence = false;
    ++b->stats.lifetime[11];
}
void insert_packet(Buffer *b, uint16_t sequence, uint32_t timestamp, const float *pcm, int count,
                   int rate, int channels, int duration) {
    if (!b || !pcm || count <= 0 || size_t(count) > b->pcm.size() || rate != b->rate ||
        channels != b->channels || count % channels || duration <= 0) return;
    if (b->haveSequence && int16_t(sequence - b->latest) <= 0) {
        ++b->stats.lifetime[12];
        return;
    }
    b->haveSequence = true;
    b->latest = sequence;
    b->packetSize = count;
    if (b->used + count > b->pcm.size()) b->discard(b->used + count - b->pcm.size());
    const size_t write = (b->read + b->used) % b->pcm.size();
    const size_t first = std::min<size_t>(count, b->pcm.size() - write);
    std::copy_n(pcm, first, b->pcm.data() + write);
    std::copy_n(pcm + first, count - first, b->pcm.data());
    b->used += count;
    ++b->stats.network.packets;
    b->stats.lifetime[0] += count / channels;
    ++b->stats.lifetime[10];
    ++deliveredPackets;
}
int get_audio(Buffer *b, float *out, int capacity) {
    if (!b || !out || capacity <= 0) return 0;
    if (!b->started && b->ms() < std::min(40, b->delay())) return 0;
    if (b->used == 0) {
        if (b->started) ++underruns;
        b->started = false;
        return 0;
    }
    b->started = true;
    const auto count = std::min<size_t>(capacity, b->used);
    const auto first = std::min(count, b->pcm.size() - b->read);
    std::copy_n(b->pcm.data() + b->read, first, out);
    std::copy_n(b->pcm.data(), count - first, out + first);
    b->discard(count);
    b->stats.lifetime[4] += count / b->channels;
    if (std::any_of(out, out + count, [](float x) { return std::abs(x) > 0.0001f; }))
        ++outputFrames;
    else ++silentFrames;
    return int(count);
}
int current_buffer_size_ms(Buffer *b) { return b ? b->ms() : 0; }
int current_buffer_size_samples(Buffer *b) { return b ? int(b->used / b->channels) : 0; }
int target_delay_ms(Buffer *b) { return b ? std::min(40, b->delay()) : 0; }
int is_empty(Buffer *b) { return !b || !b->used; }
int set_minimum_delay(Buffer *b, int ms) {
    if (!b || ms < 0 || ms > b->maxDelay) return 0;
    b->minDelay = ms;
    return 1;
}
int set_maximum_delay(Buffer *b, int ms) {
    if (!b || ms < b->minDelay || ms > 2000) return 0;
    b->maxDelay = ms;
    return 1;
}
int get_statistics(Buffer *b, Stats *out) {
    if (!b || !out) return 0;
    *out = b->stats;
    out->current = out->network.current = b->ms();
    out->target = out->network.target = target_delay_ms(b);
    out->pending = b->packetSize ? b->used / b->packetSize : 0;
    return 1;
}
void voice_counts(uint64_t *packets, uint64_t *audible, uint64_t *silent, uint64_t *gaps) {
    *packets = deliveredPackets.load();
    *audible = outputFrames.load();
    *silent = silentFrames.load();
    *gaps = underruns.load();
}
}
