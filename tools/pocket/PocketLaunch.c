// Handoff of a fresh model with an optional packaged persona prefix.
// No questions, answers or user data enter this path. The UI never takes the lock.
#include <jni.h>
#include <pthread.h>
#include <string.h>
#include <time.h>

extern void *pocket_open(const char *, int);
extern int pocket_prepare(void *, const char *);
extern void pocket_reset(void *);
extern void pocket_close(void *);

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t changed = PTHREAD_COND_INITIALIZER;
static const char *source;
static int budget;
static void *model;

JNIEXPORT void JNICALL Java_computer_ci_avatar_PocketDevice_preloadGuide(
        JNIEnv *env, jclass clazz, jstring path, jint threads, jbyteArray prompt) {
    (void)clazz;
    const char *name = (*env)->GetStringUTFChars(env, path, NULL);
    if (!name) return;
    pthread_mutex_lock(&lock);
    if (!source) {
        source = name;
        budget = threads;
        // Only the background chat worker can wait here. Opening on this worker
        // before Unity's first scene avoids opening the same GGUF twice.
        model = pocket_open(name, threads);
        if (model) {
            // The normal chat worker still calls pocket_prepare with the current
            // persona. Only an exact token match can skip decoding the prefix.
            jsize count = prompt ? (*env)->GetArrayLength(env, prompt) : 0;
            if (count > 0 && count <= 4096) {
                char text[4097];
                (*env)->GetByteArrayRegion(env, prompt, 0, count, (jbyte *)text);
                text[count] = 0;
                if (!(*env)->ExceptionCheck(env) && !memchr(text, 0, count)
                        && pocket_prepare(model, text) != 0) pocket_reset(model);
            }
            struct timespec expiry;
            clock_gettime(CLOCK_REALTIME, &expiry);
            expiry.tv_sec += 30;
            while (model && !pthread_cond_timedwait(&changed, &lock, &expiry)) {}
            if (model) pocket_close(model);
            model = NULL;
        }
        source = NULL;
    }
    pthread_mutex_unlock(&lock);
    (*env)->ReleaseStringUTFChars(env, path, name);
}

// Called from PocketDeviceBrain.Run only. Successful adoption transfers sole
// ownership, including cancellation and shutdown, to the regular chat worker.
__attribute__((visibility("default")))
void *pocket_launch_take(const char *path, int threads) {
    void *ctx = NULL;
    pthread_mutex_lock(&lock);
    if (model && budget == threads && strcmp(source, path) == 0) {
        ctx = model;
        model = NULL;
        pthread_cond_signal(&changed);
    }
    pthread_mutex_unlock(&lock);
    return ctx;
}

#if defined(__ANDROID__)
#include <fcntl.h>
#include <sys/stat.h>

// A hint on an already-open, application-owned file. Keep both the range
// and each kernel request bounded. Unsupported files use normal demand I/O.
JNIEXPORT void JNICALL Java_computer_ci_avatar_PocketDevice_advisePages(
        JNIEnv *env, jclass type, jint fd, jlong start, jlong length, jboolean engine) {
    (void)env; (void)type;
    struct stat st;
    const off_t chunk = (engine ? 4 : 2) * 1024 * 1024;
    const jlong limit = (engine ? 24 : 32) * 1024 * 1024;
    if (fd < 0 || start < 0 || length <= 0 || length > limit || fstat(fd, &st) ||
        !S_ISREG(st.st_mode) || start > st.st_size - length) return;
    for (off_t i = 0; i < length; i += chunk) {
        off_t bytes = length - i < chunk ? length - i : chunk;
        if (posix_fadvise(fd, start + i, bytes, POSIX_FADV_WILLNEED)) break;
    }
}
#endif
