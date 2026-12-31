// Standalone host test. No Unity runtime, model or microphone required.
// Substitute the 30 s wait so the expiration case takes ~100 ms.
#include <assert.h>
#include <stdio.h>
#include <stdatomic.h>
#include <unistd.h>
#include <pthread.h>
#include <time.h>

static int short_wait(pthread_cond_t *cond, pthread_mutex_t *mutex, const struct timespec *expiry) {
    (void)expiry;
    struct timespec ts;
    clock_gettime(CLOCK_REALTIME, &ts);
    ts.tv_nsec += 100000000;
    ts.tv_sec += ts.tv_nsec / 1000000000;
    ts.tv_nsec %= 1000000000;
    return pthread_cond_timedwait(cond, mutex, &ts);
}
#define pthread_cond_timedwait short_wait
#include "PocketLaunch.c"

static int context, closes;
static atomic_int opens;
static int fail;
void *pocket_open(const char *path, int threads) {
    assert(!strcmp(path, "base.apk@123") && threads == 1);
    ++opens;
    usleep(2000);
    return fail ? NULL : &context;
}
void pocket_close(void *ctx) {
    assert(ctx == &context);
    closes++;
}

static const char *chars(JNIEnv *env, jstring name, jboolean *copy) {
    (void)env; (void)name; (void)copy;
    return "base.apk@123";
}
static void release(JNIEnv *env, jstring name, const char *source) {
    (void)env; (void)name;
    assert(!strcmp(source, "base.apk@123"));
}
static void *prepare(void *arg) {
    (void)arg;
    struct JNINativeInterface_ api = {.GetStringUTFChars = chars, .ReleaseStringUTFChars = release};
    JNIEnv env = &api;
    Java_computer_ci_avatar_PocketDevice_preload(&env, NULL, NULL, 1);
    return NULL;
}

int main(void) {
    pthread_t thread;
    const char *path = "base.apk@123";
    assert(pocket_launch_take(path, 1) == NULL);
    assert(!pthread_create(&thread, NULL, prepare, NULL));
    while (!opens) usleep(100);
    assert(pocket_launch_take("other.apk@3", 1) == NULL);
    assert(pocket_launch_take(path, 3) == NULL);
    assert(pocket_launch_take(path, 1) == &context);
    assert(pocket_launch_take(path, 1) == NULL);
    pthread_join(thread, NULL);
    assert(opens == 1 && closes == 0); // Caller owns the context.
    prepare(NULL);
    assert(opens == 2 && closes == 1 && !pocket_launch_take(path, 1));
    fail = 1;
    prepare(NULL);
    assert(opens == 3 && closes == 1 && !pocket_launch_take(path, 1));
    puts("PASS no launch, in-flight adoption, mismatches, single use, expiry, failed open");
}
