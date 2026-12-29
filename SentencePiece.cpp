#include "sentencepiece_processor.h"
#include <cstdlib>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

using sentencepiece::SentencePieceProcessor;
struct Pieces {
    char **pieces;
    int count;
};

extern "C" {
SentencePieceProcessor *spw_load_processor(const char *path) {
    try {
        auto processor = std::make_unique<SentencePieceProcessor>();
        if (path && processor->Load(path).ok()) return processor.release();
    } catch (...) {}
    return nullptr;
}

void spw_dispose_processor(SentencePieceProcessor *processor) {
    delete processor;
}

void spw_free_string(char *piece) {
    free(piece);
}

void spw_free_string_array(Pieces items) {
    // PocketTTS releases each string with spw_free_string before releasing the pointer table.
    free(items.pieces);
}

Pieces spw_encode_to_pieces(SentencePieceProcessor *processor, const char *text) {
    try {
        std::vector<std::string> tokens;
        if (!processor || !text || !processor->Encode(text, &tokens).ok()) return {};
        auto pieces = static_cast<char **>(calloc(tokens.size(), sizeof(char *)));
        if (!pieces) return {};
        Pieces result{pieces, 0};
        for (const auto &token : tokens) {
            char *copy = strdup(token.c_str());
            if (!copy) {
                for (int i = 0; i < result.count; ++i) free(result.pieces[i]);
                spw_free_string_array(result);
                return {};
            }
            pieces[result.count++] = copy;
        }
        return result;
    } catch (...) { return {}; }
}

int spw_piece_to_id(SentencePieceProcessor *processor, const char *piece) {
    return processor && piece ? processor->PieceToId(piece) : -1;
}

char *spw_id_to_piece(SentencePieceProcessor *processor, int id) {
    if (!processor || id < 0 || id >= processor->GetPieceSize()) return nullptr;
    return strdup(processor->IdToPiece(id).c_str());
}
}
