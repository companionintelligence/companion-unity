// Android-only handoff of a newly opened, empty model to the Unity chat worker.
// No prompts, user data or chat sessions are cached. No lock is taken by the UI.
#include <jni.h>
#include <pthread.h>
#include <string.h>
#include <time.h>

extern void *pocket_open(const char *, int);
extern void pocket_close(void *);

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t changed = PTHREAD_COND_INITIALIZER;
static const char *source;
static int budget;
static void *model;

JNIEXPORT void JNICALL Java_computer_ci_avatar_PocketDevice_preload(
        JNIEnv *env, jclass clazz, jstring path, jint threads) {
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
