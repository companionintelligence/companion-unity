// Host-only builder. Reuse the exact production tokenizer and role formatting.
// Build as a standalone executable linked only to the pinned llama.cpp libraries.
#include "pocket_native.cpp"
#include <fstream>
#include <iostream>

int main(int argc, char **argv) {
    if (argc != 3) return 1;
    auto ctx = std::unique_ptr<Session>(static_cast<Session *>(pocket_open(argv[1], 1)));
    if (!ctx) return 2;
    Tokens common;
    size_t guides = 0;
    size_t minimum = 4096;
    uint32_t length;
    while (std::cin.read(reinterpret_cast<char *>(&length), 4)) {
        if (!length || length > 4096) return 3;
        std::string prompt(length, '\0');
        if (!std::cin.read(prompt.data(), length) || prompt.find('\0') != std::string::npos) return 4;
        Tokens tokens;
        if (!format(*ctx, prompt.c_str(), nullptr, 0, tokens) ||
            tokens.empty() || tokens.size() >= llama_n_ctx(ctx->context)) return 5;
        minimum = std::min(minimum, tokens.size());
        if (!guides++) common = tokens;
        auto end = std::mismatch(common.begin(), common.end(), tokens.begin(), tokens.end());
        common.erase(end.first, common.end());
    }
    if (!std::cin.eof() || std::cin.gcount() || guides < 2 || common.empty() ||
        common.size() >= minimum || !evaluate(*ctx, common)) return 6;
    auto size = llama_state_seq_get_size(ctx->context, 0);
    if (!size || size > 32 * 1024 * 1024) return 7;
    std::vector<uint8_t> state(size);
    if (llama_state_seq_get_data(ctx->context, state.data(), size, 0) != size) return 8;
    std::ofstream out(argv[2], std::ios::binary);
    auto count = static_cast<uint32_t>(ctx->consumed.size());
    out.write(reinterpret_cast<const char *>(&count), 4);
    out.write(reinterpret_cast<const char *>(ctx->consumed.data()), count * sizeof(llama_token));
    out.write(reinterpret_cast<const char *>(state.data()), size);
    out.close();
    return out ? 0 : 9;
}
