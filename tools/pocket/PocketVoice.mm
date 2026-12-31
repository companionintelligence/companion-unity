#import <AVFoundation/AVFoundation.h>
#include <stdint.h>

// Build with ARC. The owner calls these on Unity's main thread. Use installed
// English voices only. Never request Personal Voice or microphone access.
extern "C" void *PocketVoiceCreate() {
    return (__bridge_retained void *)[[AVSpeechSynthesizer alloc] init];
}

extern "C" int32_t PocketVoiceSpeak(void *handle, const char *text, int index) {
    if (!handle || !text || index < 0) return 0;
    @autoreleasepool {
        auto synth = (__bridge AVSpeechSynthesizer *)handle;
        NSMutableArray<AVSpeechSynthesisVoice *> *voices = [NSMutableArray array];
        for (AVSpeechSynthesisVoice *voice in AVSpeechSynthesisVoice.speechVoices) {
            if (![voice.language hasPrefix:@"en-"]) continue;
            if (@available(iOS 17, macOS 14, *)) {
                if (voice.voiceTraits & AVSpeechSynthesisVoiceTraitIsPersonalVoice) continue;
            }
            [voices addObject:voice];
        }
        if (voices.count == 0) return 0;
        NSString *line = [NSString stringWithUTF8String:text];
        if (!line.length) return 0;
        AVSpeechUtterance *utterance = [AVSpeechUtterance speechUtteranceWithString:line];
        utterance.voice = voices[index % voices.count];
        [synth speakUtterance:utterance];
        return 1;
    }
}

extern "C" void PocketVoiceStop(void *handle) {
    [(__bridge AVSpeechSynthesizer *)handle stopSpeakingAtBoundary:AVSpeechBoundaryImmediate];
}

extern "C" void PocketVoiceClose(void *handle) {
    AVSpeechSynthesizer *synth = (__bridge_transfer AVSpeechSynthesizer *)handle;
    [synth stopSpeakingAtBoundary:AVSpeechBoundaryImmediate];
}
