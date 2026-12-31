// Keep the bundled Flite symbols private. Only this small C ABI crosses into Unity.
extern int pocket_speak(const char *, int, short **, int *, int *);
extern void pocket_speech_free(short *);
__attribute__((visibility("default")))
int pocket_unity_speak(const char *text, int voice, short **samples, int *count, int *rate) {
    return pocket_speak(text, voice, samples, count, rate);
}
__attribute__((visibility("default")))
void pocket_unity_free(short *samples) { pocket_speech_free(samples); }
