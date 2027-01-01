// Host test of the generated sequence state using the actual model and all shipped prompts.
#include <llama.h>
#include <cassert>
#include <iostream>

static bool fail_restore = false;
static size_t attempts, successes;
static size_t intercept(llama_context *ctx, const uint8_t *source, size_t size, llama_seq_id dest) {
    ++attempts;
    if (fail_restore) return 0;
    auto n = llama_state_seq_set_data(ctx, source, size, dest);
    if (n == size) ++successes;
    return n;
}
#define llama_state_seq_set_data intercept
#include "pocket_native.cpp"
#undef llama_state_seq_set_data

int main(int argc, char **argv) {
    assert(argc == 2);
    auto ctx = std::unique_ptr<Session>(static_cast<Session *>(pocket_open(argv[1], 1)));
    assert(ctx);
    uint32_t length;
    size_t guides = 0;
    while (std::cin.read(reinterpret_cast<char *>(&length), 4)) {
        assert(length && length <= 4096);
        std::string prompt(length, '\0');
        assert(std::cin.read(prompt.data(), length));
        Tokens expected;
        assert(format(*ctx, prompt.c_str(), nullptr, 0, expected));
        const auto before = attempts;
        assert(pocket_prepare(ctx.get(), prompt.c_str()) == 0);
        assert(attempts == before + 1 && successes == guides + 1 && ctx->consumed == expected);
        assert(pocket_prepare(ctx.get(), prompt.c_str()) == 0 && attempts == before + 1);
        assert(pocket_begin(ctx.get(), prompt.c_str(), "What is the capital of Italy?", 60) == 0);
        std::string reply;
        char buf[4096];
        int n;
        while ((n = pocket_next(ctx.get(), buf, sizeof(buf))) > 0) reply.append(buf, n);
        assert(n == 0 && reply.find("Rome") != std::string::npos);
        assert(pocket_prepare(ctx.get(), prompt.c_str()) != 0 && attempts == before + 1);
        pocket_reset(ctx.get());
        if (!guides) {
            assert(pocket_prepare(ctx.get(), "Unrelated system prompt") == 0 && attempts == 1);
            pocket_reset(ctx.get());
            fail_restore = true;
            assert(pocket_prepare(ctx.get(), prompt.c_str()) == 0);
            assert(attempts == 2 && successes == 1 && ctx->consumed == expected);
            pocket_reset(ctx.get());
            fail_restore = false;
        }
        ++guides;
    }
    assert(guides >= 2 && successes == guides && attempts == guides + 1);
    std::cout << guides << " guides passed restore, token and generation checks. "
              << "Mismatch and simulated restore failure used normal preparation.\n";
}
