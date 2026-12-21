# Avatar app

Companion Avatar on every device in the build matrix: talk to the companion, and it answers aloud with lip sync. This
folder holds only what the Avatar app uses: its scene, app UI and config. The intelligence and the avatar rig are in
`Packages/com.companionintelligence.ai`; the rig, devices and world-space UI are in `com.companionintelligence.core`.

On a device the app is called **Avatar Unity**, so it can be told from the Capacitor app called Avatar; a store
listing would say Companion Avatar. Its icon is Companion Avatar's mark with a UNITY badge
(`Assets/Build/Icons/avatar.png`, drawn by Companion-Avatar's `pnpm gen-icons --unity`): the build's default icon, and
on Android, Quest, PICO and the Aura the adaptive icon each build makes from it (`Assets/Build/Editor/AdaptiveIcon.cs`).

| Path | What |
| --- | --- |
| `Scenes/Avatar.unity` | The start scene: the core rig, the avatar (`CI_Companion.glb`), the language model and its reply check, speech in and out, the conversation loop, the app and its settings panel. Made by `Editor/AvatarSceneBuilder.cs`; do not edit it by hand, rebuild it. |
| `build-scenes.txt` | The scenes the builder ships (the first is the start scene). |
| `Config/` | `AvatarLlm` (an Ollama server, llava:7b, `num_ctx` 4096, reply check `granite3-guardian:2b`), `AvatarVoice` (a self-hosted speech server with OpenAI-style routes, such as Speaches), `AvatarAi` (both, the model names offered before the server's list is read, the report address). No server address is committed. |
| `Scripts/AvatarApp.cs` | Start-up: the transport policy, the first-run AI notice, the avatar placed in front of the user, push-to-talk, the main panel (a phone's is `AvatarPhoneDock`). |
| `Scripts/AvatarPhoneDock.cs` | A phone's or tablet's main screen: status, transcript, the typed question and the button bar, around the avatar. |
| `Scripts/AvatarSettingsPanel.cs` | The shared GLB/VRM avatar catalog and custom URL, Companion Account, personality and voice rows, then `AiSettingsModel`. |
| `Editor/AvatarBuildHooks.cs` | What an iOS build adds: replies from the loudspeaker after the microphone, a build number, the encryption flag, the local-network text and the app's privacy manifest (`Editor/iOS/PrivacyInfo.xcprivacy`). |
| `Editor/OrbPreviewCapture.cs` | Renders the Green Orb at rest, listening, thinking and speaking to PNG files (Companion > Avatar > Capture orb preview). |
| `Tests/Editor` | Scene wiring, model URL formats, body motion, settings and transcript behavior. |
| `Tests/PlayMode` | Account sign-in, the talk hint, the phone settings layout, and the Quest's and Aura's settings panel (no row, notice or button over another; every word shown, a long server address too; every button takes a ray; a long list scrolls). |

See the [current cross-platform UI, avatar, voice and user-story QA report](QA-REPORT-2026-12-02.md), refreshed 2026-12-06 with Quest 3 simulator connection evidence and outstanding validation gates, and corrected 2026-12-08: the panel-facing change of [PR #66](https://github.com/companionintelligence/companion-unity/pull/66) was backwards and is reverted. The [2026-12-01 Quest capture report](TEST-REPORT-2026-12-01-HISTORICAL.md) and screenshots are retained as historical failure evidence.

### Meta XR Simulator in Unity Editor

The editor needs a separate simulation-only Standalone OpenXR profile. Run `tools/configure-xrsim.sh` once, start the Meta XR Simulator, then open the Avatar scene with `tools/launch-xrsim-editor.sh`. The launcher selects the Quest 3 world-space rig and points OpenXR at the simulator runtime; this does not change Quest or Aura Android build profiles. Verify `metavr xrsim runtime status` reports a connected app before counting Game view output as XR evidence. The latest session connected and rendered the avatar, but its Game view had no visible controls. The cause is still unknown; which way the panels face is not it. Capture the disclosure, main, Settings and input in a fresh Play Mode run before calling the UI fixed.

Rebuild the scene and the config assets:

```
Unity -batchmode -quit -projectPath . -executeMethod Companion.Avatar.EditorTools.AvatarSceneBuilder.Build
```

Build for a device with the core builder, for example `tools/build.sh avatar quest3 Builds/avatar-quest3`. An iOS
build's number is the core builder's (`-buildNumber`, else `COMPANION_BUILD_NUMBER`, else the project's commit count:
see `Assets/Build/README.md`), and the builder sets `COMPANION_BUILD_NUMBER` to it for the avatar's own iOS step. That
step uses 1 only in a build made without the core builder and without the variable. Its version is the project's.

## Using it

- **Talk:** hold either controller's grip on a headset, hold the panel's "Hold to talk" button (a hand's pinch; on a
  phone, a finger on the bar's button), or hold Space on a desktop. Release to send. A phone and a desktop also take a typed question. On a
  headset the status line names the control in hand: the grip for controllers, Hold to talk for tracked hands, which
  have no grip button. The transcript shows a reply only beside the question it answers.
- **Avatar:** Settings' first row cycles the bundled CI Companion, the 24 GLB/VRM models shared with the web app and the
  **Green Orb**, which glows and sends rings as it speaks. Its URL action accepts a custom HTTPS `.glb` or `.vrm`; remote
  downloads are capped at 64 MB and contain no external texture or animation dependencies. The selected avatar source
  stays in PlayerPrefs and Reset clears it. `-companionAvatar orb` chooses the orb at launch. GLB uses glTFast; VRM 0.x/1.0
  uses UniVRM. VRM visemes and blink use expression adapters, while audio playback drives the active face/lip-sync path.
- **Phones and tablets:** they have their own screen, not the headsets' card: the status line at the top; at the bottom
  the transcript, the typed question and a bar with Hold to talk, Settings and Recenter, leaving the middle to the
  avatar. Held sideways, the transcript is a column on the left. The AI notice and Settings are full-screen cards;
  Settings scrolls, and talking is off while either is open.
- **Settings:** the Settings button, the left controller's menu button, or F1. It opens by itself while the LLM or
  speech server is not usable. **No server address is built in:** on a first run, type the LLM server (an Ollama) and
  the speech server there. A release build takes only https addresses. What is typed is kept in PlayerPrefs, which wins
  over `COMPANION_LLM_URL` and `COMPANION_SPEECH_URL` in the environment, and Reset removes it.
- **Companion Account:** the second row opens CI Portal device-code sign-in (`AccountPage`; see the core package's README)
  with the shared `companion-unity-avatar` OAuth client. Portal access and refresh tokens stay in memory for this app run;
  sign in again after restart. The account currently supplies profile identity only; avatar, memory, AI and voice settings
  are not synchronized across devices.
- **Personality and voice:** choose the same six personality labels as web; each affects the conversation prompt and body
  gesture energy. The voice row cycles nine common OpenAI-compatible TTS voice IDs. The configured speech service decides
  which IDs it supports, and no live voice inventory is queried.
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

## Night Shift

Open `Scenes/NightShift.unity` or use **Companion → Avatar → Build Night Shift**. Pass `-product avatar -nightShift` to the existing build CLI for this scene. A regular Avatar build keeps the default scene. The operator uses an adapted Microsoft Rocketbox Female 07 model with a separate hair primitive, an idle pose and 67 facial controls. See Bay07/NOTICE.txt.

The set shares its geometry with WebXR. From the Companion-Avatar root run `node packages/core/retrofutura.mjs`, then copy `assets/environments/bay07.glb` to `Assets/Apps/Avatar/Bay07/` and rebuild Night Shift. Keep the Unity .meta file. The Tape Room shader reads baked linear light from vertex colors. The glazing uses a separate transparent pass. Run `Companion.Avatar.EditorTools.AvatarSceneBuilder.RebuildAndCheckNightShift` in batch mode to validate the saved scene.

Settings offers three recorded lines with captions and a separate machine-room sound switch. Alt+M also toggles that sound on desktop. The recordings use the speech audio source for lip motion. A conversation takes priority over a recording. Disable motion on TapeRoom in the Inspector to stop the reels.

In **Settings**, select a trusted model endpoint and speech service reachable from the device. A loopback address points to the headset itself unless a USB tunnel is active. The scene contains no credentials or server addresses.

Night Shift uses `qwen4:35b-a3b` and `granite3-guardian:2b`. The Ollama service must support model warmup, tags and non-streaming `/api/chat` with an assistant message in the response. June includes up to three previous approved exchanges as separate user and assistant messages. This history stays in memory and clears when the conversation ends or the model or server changes. Hidden replies, rejected replies and pairs longer than 1,024 characters are omitted. The regular Avatar scene retains single-turn generation.

June sends speech to `/v1/audio/transcriptions` and requests `bf_emma` from `/api/tts/timed`. The latter accepts `{"text":"Hello","voice":"bf_emma","format":"wav"}` and returns base64 WAV in `audio` plus `timings.visemes`, `timings.vtimes` and `timings.vdurations`. Use Oculus mouth names without the `viseme_` prefix and times in milliseconds relative to the WAV. The driver samples the playing clip's sample position and releases on cancellation. Missing or malformed timing data falls back to lip sync from the audio. For a server offering plain OpenAI-compatible audio, set the voice asset's `ttsPath` to `/v1/audio/speech` before building.

## June 1.2 headset store candidates

Use a clean release checkout of the full project. Keep a separate output directory per target, and run one Unity build at a time per checkout. The editor changes XR packages and settings temporarily. Use a CI secret provider or protected environment to supply `JUNE_KEYSTORE_PATH` (absolute), `JUNE_KEY_ALIAS`, `JUNE_KEYSTORE_PASSWORD` and `JUNE_KEY_PASSWORD` for each channel. Use the registered key and a new positive `VERSION_CODE` from that store. Coordinate Play version codes across the phone and XR tracks. Confirm each application ID against the publisher dashboard before signing.

| Device argument | App ID | Candidate |
| --- | --- | --- |
| `quest3` | `com.companionintelligence.avatar.unity` | Meta Horizon APK |
| `aura` | `com.companionintelligence.avatar` | Android XR Play AAB |
| `steamframe` | `com.companionintelligence.avatar.unity` | Steam Android depot APK |
| `pico4pro` | `com.companionintelligence.avatar.unity` | PICO APK, Khronos profile by default |

Set `DEVICE` to one of the four values above. This command builds locally. No store submission occurs.

```bash
bash tools/build.sh avatar "${DEVICE:?select headset}" "Builds/june-1.2/$DEVICE" \
  -juneStore -buildNumber "${VERSION_CODE:?supply store version code}"
```

The store flag selects the Night Shift scene and the Companion Avatar name. It rejects development mode, test addresses supplied as build overrides, QA replay content and the private loopback bridge. The packaged Bay 07 credit must match the source. The Play check reads the merged manifest using Unity’s bundletool and checks required OpenXR support, microphone and network permissions. Check the corresponding `.build.json`, signed certificate fingerprint, version code, declared permissions, and content on the actual store-delivered install before promotion. Do not reuse a private QA package.

Run `Companion.Build.Tests.JuneStoreBuildTests` and `Companion.AI.Tests.ConversationTests` in Edit Mode. On a physical headset, listen to all three guided clips before pairing. Run four live turns, pause during recording and again during a reply, resume and verify silence until a fresh interaction. Check that a held trigger needs a release and new press, denied microphone access cannot start recording and a user can return to the guided tour. Confirm hand input on Aura and Quest, controller input on Quest, and proper recovery of rendering on each device.

See [Android XR distribution](https://developer.android.com/develop/xr/package-and-distribute), [Meta application lifecycle](https://developers.meta.com/vr/documentation/unity/unity-lifecycle/), [Steam Android depots](https://partner.steamgames.com/doc/steamhardware/steamframe/apk_upload) and [PICO test channels](https://developer.picoxr.com/document/distribute/channel-types/).

### Before signing June 1.2

Run `python3 tools/test_june_assets.py` from the project root to check the serialized scene links, embedded meshes, speech and expression targets, and guided audio. This check runs without a Unity license. It cannot establish runtime performance, signing identity or device compatibility.

The opt-in store gate reads the built APK or AAB and fails if its package, 1.2 version name or requested version code differs, or if Android reports it as debuggable. It also rejects duplicate archive paths, directory traversal and numbered replay recordings in assets. Keep a failed output out of store channels. A passing local check still needs the signed build and the device checks above.

### Private signing workflow

The [June signing workflow](../../../.github/workflows/june-store.yml) runs manually on main. Keep the repository variable `JUNE_SIGNING_ENABLED` unset until a protected signing host and store identities are approved. It stages one signed player locally and has no upload or promotion step.

1. Configure a restricted `june-signing` macOS ARM64 runner group with access limited to the trusted workflow on main. Use disposable runners with a licensed pinned Unity editor, the Android module, a local JDK 17+, Python 3 and `apksigner` on PATH. Keep the signed output path on a separate private persistent volume. Run EditMode and review its results before signing.
2. Protect each `june-<device>` environment with reviewers and main-only access. Set `JUNE_PRIVATE_STAGE` to the existing absolute private directory outside the checkout. Set `JUNE_CERT_SHA256` from the registered channel certificate, using the upload certificate for Play. Supply the four signing values above as environment secrets. The keystore must already be mounted on the isolated runner.
3. Select the device and reserved version code. The diagnostics offer defaults off. Enable it only after reviewing disclosures and confirming the public `AVATAR_SENTRY_DSN` project address. Players still start with sharing disabled on first install. In Settings → Diagnostics, check consent text, enable with a synthetic error, disable, relaunch and verify silence. No raw errors or audio are sent.
4. Keep logs, builds and signing tools private. Use only the per-run `verified/` folder for review. It contains the matching signed package, checksum and receipt. The [gate](../../../tools/june_store.py) checks identity, product and device defines, permissions, scene destination, signer and payload hash. It checks the ARM64 Unity and OpenXR libraries and 16 KiB ELF segment alignment. Check ZIP alignment separately on each delivered APK, including Play splits, using `zipalign -c -P 16 4 app.apk`.
5. Run `python3 tools/test_june_store.py` without a key. The [offline tests](../../../tools/test_june_store.py) exercise each channel, wrong routes, reused previews, mismatched native libraries and unexpected signers. A successful gate does not establish store approval or headset ergonomics.

### June 1.2 headset preview with the microphone off

For the recorded tour on Quest 3 or XREAL Aura, use a separate output folder per headset. The preview compiles the Night Shift scene as a standalone APK, uses the default local Android debug key, leaves the store signing environment untouched and removes `android.permission.RECORD_AUDIO` at manifest merge time. No service address overrides are allowed.

```bash
bash tools/build.sh avatar quest3 Builds/june-preview/quest3 -junePreview -buildNumber 120001
bash tools/build.sh avatar aura Builds/june-preview/aura -junePreview -buildNumber 120001
```

Run those commands sequentially within one checkout. Separate checkouts on one Mac can still share a Gradle daemon. Unity 6000.6.10f1 runs `GradleMain --stop` on exit. During a parallel headset build that stopped the other editor's packaging step. For parallel jobs, give each checkout its own writable `GRADLE_USER_HOME` before starting Unity. Allow space for both caches and access to dependencies on the first build. An example for the Aura job follows.

```bash
GRADLE_USER_HOME="$PWD/Library/june-gradle-aura" \
  bash tools/build.sh avatar aura Builds/june-preview/aura -junePreview -buildNumber 120001
```

If Gradle reports `stop command received`, save the failed build record and log. Wait for the other editor to exit, then retry in the same checkout with its Library intact to reuse native compilation. Verify each build record says `Succeeded` with package `com.companionintelligence.avatar.unity.june12qa`, no microphone permission and no manifest problems.

Install only if that identifier is absent on the intended headset. Recheck the model and serial immediately before using a transport ID. A reconnect can give the other headset a previously valid number. Use the matching Android platform tools and `adb -t TRANSPORT install -R APK` to refuse replacement. Preserve the user’s other Avatar installs, credentials and permissions.

Open **June 1.2 QA**. Accept the AI disclosure on the headset when ready, then open **Recorded tour** or **Settings**. Check Meet June, Tape drives and Green screen with the hand pointer. Test a second clip while the first is playing, dismiss the panel, recenter and resume after suspend. Live microphone input is intentionally unavailable. This build cannot validate speech recognition or qualify a store package. Keep the preview APK private.
