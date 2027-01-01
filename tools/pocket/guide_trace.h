// Optional private QA instrumentation only. Keep text and token values out of logs.
#include <llama.h>
#include <android/log.h>
static size_t observe_restore(struct llama_context *ctx, const uint8_t *src, size_t n, llama_seq_id id) {
    size_t result = llama_state_seq_set_data(ctx, src, n, id);
    __android_log_print(ANDROID_LOG_INFO,"Unity","[PocketQA] seq-restore bytes=%zu expected=%zu",result,n);
    return result;
}
#define llama_state_seq_set_data observe_restore
