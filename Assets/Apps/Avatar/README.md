# Avatar app

Companion Avatar on every device in the build matrix: talk to the companion, and it answers aloud with lip sync. This
folder holds only what the Avatar app uses: its scene, app UI and config. The intelligence and the avatar rig are in
`Packages/com.companionintelligence.ai`; the rig, devices and world-space UI are in `com.companionintelligence.core`.

| Path | What |
| --- | --- |
| `Scenes/Avatar.unity` | The start scene: the core rig, the avatar (`CI_Companion.glb`), the language model and its reply check, speech in and out, the conversation loop, the app and its settings panel. Made by `Editor/AvatarSceneBuilder.cs`; do not edit it by hand, rebuild it. |
| `build-scenes.txt` | The scenes the builder ships (the first is the start scene). |
| `Config/` | `AvatarLlm` (an Ollama server, llava:7b, `num_ctx` 4096, reply check `granite3-guardian:2b`), `AvatarVoice` (a self-hosted speech server with OpenAI-style routes, such as Speaches), `AvatarAi` (both, the model names offered before the server's list is read, the report address). No server address is committed. |
| `Scripts/AvatarApp.cs` | Start-up: the transport policy, the first-run AI notice, the avatar placed in front of the user, push-to-talk, the main panel (a phone's is `AvatarPhoneDock`). |
| `Scripts/AvatarPhoneDock.cs` | A phone's or tablet's main screen: status, transcript, the typed question and the button bar, around the avatar. |
| `Scripts/AvatarSettingsPanel.cs` | The settings, on core's world-space UI: the avatar row (`AvatarStylePreference`), the Companion Account row (core's sign-in page), then the rows of `AiSettingsModel`. |
| `Editor/AvatarBuildHooks.cs` | What an iOS build adds: replies from the loudspeaker after the microphone, a build number, the encryption flag, the local-network text and the app's privacy manifest (`Editor/iOS/PrivacyInfo.xcprivacy`). |
| `Editor/OrbPreviewCapture.cs` | Renders the Green Orb at rest, listening, thinking and speaking to PNG files (Companion > Avatar > Capture orb preview). |
| `Tests/Editor` | The scene's wiring, the config (no server address) and the transcript. |
| `Tests/PlayMode` | The account row and page, the talk hint, and the phone layout. |

Rebuild the scene and the config assets:

```
Unity -batchmode -quit -projectPath . -executeMethod Companion.Avatar.EditorTools.AvatarSceneBuilder.Build
```

Build for a device with the core builder, for example `tools/build.sh avatar quest3 Builds/avatar-quest3`. An iOS
build's number is `COMPANION_BUILD_NUMBER` (else 1); its version is the project's.

## Using it

- **Talk:** hold either controller's grip on a headset, hold the panel's "Hold to talk" button (a hand's pinch; on a
  phone, a finger on the bar's button), or hold Space on a desktop. Release to send. A phone and a desktop also take a typed question. On a
  headset the status line names the control in hand: the grip for controllers, Hold to talk for tracked hands, which
  have no grip button. The transcript shows a reply only beside the question it answers.
- **Avatar:** Settings' first row switches between the CI Companion model and the **Green Orb**, a floating ball of light
  in CI phthalo that glows and sends rings out as it speaks, the same orb as companion-avatar's web app. The choice is
  kept in PlayerPrefs (`orb:green` or `model`), Reset puts the model back, and `-companionAvatar orb` chooses the orb
  from the command line. The orb reads the speech's AudioSource, so its voice and the model's lip sync are the same
  signal.
- **Phones and tablets:** they have their own screen, not the headsets' card: the status line at the top; at the bottom
  the transcript, the typed question and a bar with Hold to talk, Settings and Recenter, leaving the middle to the
  avatar. Held sideways, the transcript is a column on the left. The AI notice and Settings are full-screen cards;
  Settings scrolls, and talking is off while either is open.
- **Settings:** the Settings button, the left controller's menu button, or F1. It opens by itself while the LLM or
  speech server is not usable. **No server address is built in:** on a first run, type the LLM server (an Ollama) and
  the speech server there. A release build takes only https addresses. What is typed is kept in PlayerPrefs, which wins
  over `COMPANION_LLM_URL` and `COMPANION_SPEECH_URL` in the environment, and Reset removes it.
- **Companion Account:** where a Scan server's address is set (`Companion.Url.ScanServer`, `COMPANION_SCAN_SERVER_URL`,
  or an Android build's `-scanServerUrl`), the second row of Settings opens core's sign-in page (`AccountPage`; see the
  core package's README) in the panel. Without one there is no row: only the Scan server signs in, and nothing in the
  app sets its address, so an iPhone has none. The client id is `companion-unity-avatar`. The avatar sends the token
  nowhere: its LLM and speech servers do not take it and keep their own settings.
- **First launch:** the AI notice comes first, whatever the server settings are, and Understood closes it for good.
- Every reply passes the reply check before it is spoken. A withheld reply is replaced by a fixed line, and the
  settings panel's Reply safety check row says why when the check could not run.

## Lip sync and headset readiness

`AvatarLipSync` reads the same `AudioSource` that `SpeechPlayer` plays. The scene uses the pinned uLipSync female sample
profile, which emits A/I/U/E/O and a rest channel (`-`). Those five vowels drive five of the rig's 15 Oculus visemes.
The code also maps S for profiles that emit it. If the package or profile is unavailable, or the profile and rig share
no mapped shapes, the amplitude fallback can drive a compatible `mouthOpen`, `jawOpen` or `viseme_aa` shape. Both paths
read the existing audio playback.

The comparison projects use different voice paths. [Unity-QuestConversationalAI](https://github.com/danieloquelis/Unity-QuestConversationalAI)
integrates OpenAI Realtime and ElevenLabs in Unity; that voice stack is separate from Companion Avatar's Ollama and
self-hosted TTS flow. The current [chat-avatar-ai](https://github.com/danieloquelis/chat-avatar-ai) reference runs
wav2vec2 phoneme recognition on its server at 20 ms resolution and coarticulates a 15-viseme schedule; it is a richer
timing path, but requires a server-side model and is not a drop-in replacement for this Unity playback component.

Keep [Rhubarb Lip Sync WASM](https://github.com/danieloquelis/rhubarb-lip-sync-wasm) as a comparison experiment, not a
production dependency. It analyzes complete clips synchronously, expects 16 kHz PCM, and the local review observed heap
growth across reused calls and 1.5x cue timestamps when given 24 kHz audio. Those limits need to be resolved and profiled
on headset hardware before considering it for live speech.

The recorded builds were not installed on a physical headset, so mouth-to-audio timing is still unverified on device.
Before release, listen and watch on a Quest and each supported Android XR headset with short phrases covering plosives
(P/B/M), sibilants (S/F), open vowels and rounded vowels; confirm the mouth returns to rest after each reply. Compare the
uLipSync path with the amplitude fallback and record the device, build and observations. The
[speech and animation roadmap](ROADMAP.md) records the alternative timing paths and MetaHuman track.
