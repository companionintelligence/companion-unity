# Avatar speech, animation, and MetaHuman roadmap

Reviewed 2026-11-30 against companion-unity `bbc840c` and CI-MetaHuman `9ba8260`.

## Reference review

| Reference | What to apply in Companion Avatar |
| --- | --- |
| [chat-avatar-ai `45ea9dc`](https://github.com/danieloquelis/chat-avatar-ai/tree/45ea9dc57bbafa628c9246937feba8206ddc5a02) | Its server runs a wav2vec2 phoneme model on PCM and returns timestamped viseme cues. Its browser samples the playback clock, overlaps adjacent shapes, suppresses open shapes during P/B/M closure, and blends expression and body animation separately. Use those behaviors as comparison cases. Include server cold start, network latency, language coverage, and the roughly 330 MB model download reported by the project in the evaluation. |
| [Rhubarb Lip Sync WASM `1cefe81`](https://github.com/danieloquelis/rhubarb-lip-sync-wasm/tree/1cefe81a7b2403dccb25236e4be3483419c2e6c7) | Use as a whole-clip comparison. The wrapper documents mono 16 kHz signed 16-bit PCM and passes bytes directly to the WASM module. Resample 24 kHz inputs and verify cue duration, repeated-call memory use, and processing time before considering it in a playback path. |
| [Unity-QuestConversationalAI `df74dea`](https://github.com/danieloquelis/Unity-QuestConversationalAI/tree/df74dea219884d7ecea20e970609cbdc2db6390c) | Compare streamed audio deltas, buffering, turn IDs, and interruption behavior. The sample OpenAI and ElevenLabs clients read provider keys from Unity config assets. Evaluate realtime voice behind a service that holds the keys and preserve Companion's reply gate before approved audio playback. |
| [VibeMetaHumans `12be3a6`](https://github.com/kevinpbuckley/VibeMetaHumans/tree/12be3a6bc001002273c54c6e8cd368c635287b4e) | CI-MetaHuman already vendors the UE 5.8 editor plugin and enables it for Editor targets. Use its authoring, rigging and audio-driven performance export as tools for an approved character and reference animation. The hosted game uses its own speech runtime and Pixel Streaming 2. |

The Unity app captures push-to-talk audio, transcribes it, checks the Ollama reply, synthesizes the approved text, and
analyzes the clip during playback. The model has blink, viewer gaze and procedural breathing and torso posture for
listening, thinking and audible speech. The Green Orb reads the same audio and shows conversation state.
`GestureController` remains a pointer component; Unity has no authored gesture clips or animation mixer yet.
`SpeechPlayer.IsSpeaking` includes pending synthesis, so body motion checks the AudioSource playback clock before
entering its speaking pose. Measure voice latency from playback start, using the actual audio or sample index for
animation.

The Aura build uses the Android XR full-space unmanaged OpenXR activity. Its app controls use basic hand gestures; it does
not read eye tracking or face tracking. The built manifest has `android.software.xr.api.openxr` and the unmanaged activity
property, with no `HEAD_TRACKING` permission: Android XR documents that unmanaged OpenXR activities do not need it, and
that basic pinching, poking, aiming, and gripping do not need `HAND_TRACKING`
([permissions](https://developer.android.com/develop/xr/permissions)). The hands' outlines and the palm-up menu pinch do,
so the shared rig asks for `HAND_TRACKING` until the person answers. The build CLI still prints a
generic Android XR permission warning; that message is shared build tooling and does not account for this app's mode or
data use. Recheck hand interaction on an Aura device before distribution.

The Aura's see-through UI uses a smaller panel centered in the readable area; its physical dimensions follow XREAL's
[Aura app design guidance](https://tutorials.xreal.com/docs/aura/developers/app-design-guidelines/). The settings panel
has not yet been checked through the actual Aura optics.

## Completed in the Unity Avatar

`AvatarLipSync` already binds phonemes from the active uLipSync profile and falls back to audio amplitude when the
profile is missing or none of its phonemes map to blend shapes on the current rig. The current review also added
procedural breathing and conversation posture on the spine and chest. These channels remain separate from facial
visemes, blink and gaze. Device timing, authored body clips and a Unity animation mixer remain open work.

## Delivery sequence

| Order | Owner | Work and acceptance |
| --- | --- | --- |
| 1 | Companion Avatar | Run the same WAVs through amplitude, uLipSync, and a candidate timed-cue track. Cover P/B/M, F/V, S/Z, vowels, a pause, and a mid-utterance interruption. Record device, build, voice, time to first audible sample, mouth-to-audio offset, lip closure, and whether the face returns to rest. Use Quest 3, Aura, and one Android phone. |
| 2 | Avatar speech service | Compare wav2vec2 acoustic cues against the existing CI-MetaHuman Kokoro alignment prototype on the same audio. Prefer cues generated from the exact played waveform or the same synthesis call. Adopt a versioned cue track with playback ID, timing source, clip duration and ordered viseme spans tied to that specific clip. Reject invalid or stale cues and retain playback-time fallback so an unavailable aligner cannot block speech. |
| 3 | Companion Avatar | Pilot cue playback using the audio sample clock, then add overlap and explicit P/B/M closure. Cancel both audio and animation on interruption. Layer blink, gaze, expression and body motion after checking channel ownership so two drivers cannot write the same shape. Use the fixed-utterance results to decide whether the added path ships. |
| 4 | Companion Avatar / voice service | Prototype a streamed voice mode using cancellable checked text segments and bounded audio buffering. Measure first audio, interruption latency, reconnect behavior, and rejected segments. Keep push-to-talk available and compare before changing the default. |
| M1 | CI-MetaHuman | Author Eliza's in-house MetaHuman variant in UE 5.8 with the bundled VibeMetaHumans editor tools and stage the private Eliza directory with `eliza_manifest.json` set to `variant: metahuman`. Prepare a fixed audio-driven performance as a visual reference. The repo records owner acceptance of Epic terms and approval for one auto-rig and texture-source download as prerequisites. [Editor setup](https://github.com/companionintelligence/CI-MetaHuman/blob/9ba8260/Docs/EDITOR-AI-TOOLS.md), [owner steps](https://github.com/companionintelligence/CI-MetaHuman/blob/9ba8260/NOTICE.md#L303-L311). |
| M2 | CI-MetaHuman | Author and cook an isolated Eliza preview with `MHLLM_RESIDENT=eliza` and `MHLLM_ELIZA_VARIANT=metahuman`. Require `resident: ELIZA placed (variant=metahuman` in the authoring result. Verify the `ARKitMH` profile publishes to the Eliza Live Link subject and drives the face Animation Blueprint in the packaged stream. Check a full voice turn, eye and mouth movement, and interruption. [Resident authoring](https://github.com/companionintelligence/CI-MetaHuman/blob/9ba8260/Docs/SCENE-AUTHORING.md#the-resident), [face pipeline](https://github.com/companionintelligence/CI-MetaHuman/blob/9ba8260/Docs/FACE-PIPELINE.md#332-elizas-metahuman-variant-arkitmh-over-live-link). |
| M3 | Avatar product | Pilot a separately hosted MetaHuman Avatar mode for desktop and mobile browsers. Use the shared utterance fixtures and explicit audio/cue agreement before connecting its live voice experience. Measure browser startup, input-to-audio delay, face synchronization, and GPU cost per session. Set auth and session isolation before expanding access. |

MetaHuman's current face component already has a timed viseme planner and a rig profile layer. Its historical voice
pipeline synthesizes the played clip and the reported alignment separately, and the repository measured timing drift
between those engines. Reuse the rig-independent cue vocabulary and compare timing against the exact clip before
sharing alignment across Unity and Unreal. The MetaHuman version was scoped as a hosted stream because the editor
tooling and prepared character are Unreal assets. Native headset rendering would require a separate asset and runtime
evaluation.

The documented Eliza staging location on core-2 did not contain an Eliza manifest during this review. The existing Seo
exports belong to the separate legacy resident described in CI-MetaHuman's licensing notes. [Asset and resident notes](https://github.com/companionintelligence/CI-MetaHuman/blob/9ba8260/README.md#licensing).

Meta's Quest OpenXR and device profiling references were verified via the developer documentation CLI. [Quest OpenXR settings](https://developers.meta.com/vr/documentation/unity/unity-openxr-settings-quest), [Unity Profiler on Quest](https://developers.meta.com/vr/documentation/unity/tools-unityprofiler).
