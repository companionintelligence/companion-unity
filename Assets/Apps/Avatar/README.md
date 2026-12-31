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
| `Config/` | `AvatarLlm` (an Ollama server, llava:7b, `num_ctx` 4096, reply check `granite3-guardian:2b`), `AvatarVoice` (a self-hosted speech server with OpenAI-style routes, such as Speaches), `AvatarAi` (both, the model names offered before the server's list is read, the report address). The addresses of the LLM server and the self-hosted speech server are empty. `AvatarVoice` also holds the public addresses of OpenAI's speech service, for the cloud choice below. |
| `Scripts/AvatarApp.cs` | Start-up: the transport policy, the first-run AI notice, the avatar placed in front of the user, push-to-talk, the main panel (a phone's is `AvatarPhoneDock`). |
| `Scripts/AvatarPhoneDock.cs` | A phone's or tablet's main screen: status, transcript, the typed question and the button bar, around the avatar. |
| `Scripts/AvatarSettingsPanel.cs` | The shared GLB/VRM avatar catalog and custom URL, Companion Account, personality and voice rows, then `AiSettingsModel`. |
| `Editor/AvatarBuildHooks.cs` | What an Android build adds: Bluetooth declared as not required (Unity asks for it with the microphone, for a headset's). What an iOS build adds: replies from the loudspeaker after the microphone, a build number, the encryption flag, the local-network text and the app's privacy manifest (`Editor/iOS/PrivacyInfo.xcprivacy`). |
| `Editor/OrbPreviewCapture.cs` | Renders the Green Orb at rest, listening, thinking and speaking to PNG files (Companion > Avatar > Capture orb preview). |
| `Tests/Editor` | Scene wiring, model URL formats, body motion, settings and transcript behavior. |
| `Tests/PlayMode` | Account sign-in, the talk hint, the phone settings layout, and the Quest's and Aura's settings panel (no row, notice or button over another; every word shown, a long server address too; every button takes a ray; a long list scrolls); what the main panel says while the language model's server is silent, out of reach and back; a panel hiding the orb behind it; the museum's controls in a headset. |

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
  have no grip button. On the Aura, which comes without controllers, it names Hold to talk from the start. The transcript
  shows a reply only beside the question it answers; a question that got none keeps a line that says why.
- **Avatar:** Settings' first row cycles the bundled CI Companion, the 24 GLB/VRM models shared with the web app and the
  **Green Orb**, which glows and sends rings as it speaks. Its URL action accepts a custom HTTPS `.glb` or `.vrm`; remote
  downloads are capped at 64 MB and contain no external texture or animation dependencies. The selected avatar source
  stays in PlayerPrefs and Reset clears it. `-companionAvatar orb` chooses the orb at launch. GLB uses glTFast; VRM 0.x/1.0
  uses UniVRM. VRM visemes and blink use expression adapters, while audio playback drives the active face/lip-sync path.
- **Phones and tablets:** they have their own screen, not the headsets' card: the status line at the top; at the bottom
  the transcript, the typed question and a bar with Hold to talk, Settings and Recenter, leaving the middle to the
  avatar. Held sideways, the transcript is a column on the left. The AI notice and Settings are full-screen cards;
  Settings scrolls, and talking is off while either is open. Android's Back closes one thing for each press: a page of
  Settings, the address being typed, Settings; in the museum the exhibit, then the museum. On the main screen it sends
  the app to the background. On a phone without AR the avatar is placed again once, when the view starts to follow the
  phone's own heading (as soon as AR has failed to start, or 20 seconds after the start if it never says).
- **Settings:** the Settings button, the left controller's menu button, or F1. It opens by itself while the LLM or
  speech server is not usable. **No LLM server and no self-hosted speech server is built in:** on a first run, type the
  LLM server (an Ollama) and the speech server there. A release build takes only https addresses. The LLM server's row
  says whether that server has answered; a speech server is not tried until someone talks or a reply is spoken. What is
  typed is kept in PlayerPrefs, which wins
  over `COMPANION_LLM_URL` and `COMPANION_SPEECH_URL` in the environment, and Reset removes it. A speech server's key or
  token that an older build kept there moves at the next start to where core keeps the sign-ins (`SecretSettings`).
- **Cloud speech:** the app contains the addresses of OpenAI's speech service
  (`https://api.openai.com/v1/audio/transcriptions` and `.../speech`). It calls them only when Speech provider is set to
  Cloud, Cloud speech opt-in has been turned on and confirmed, and an API key is stored or in the environment
  (`COMPANION_SPEECH_API_KEY`); Settings has no field for that key. Then recordings and the text of replies go to
  OpenAI. By default the provider is Self-hosted, the opt-in is off, and nothing is sent there.
- **Other built-in addresses:** CI Portal (`hub.ci.computer`) for the Companion Account, and `avatar.ci.computer`, from
  which a model of the shared avatar catalog is downloaded when someone chooses it.
- **The language model's server:** at start the app has it load both models, and the status line says "Loading the
  language model..." until it answers. If that fails, the status line says why, and the app asks again after 5, 10, 20
  and 40 seconds, then every minute, and at once when the person comes back to it.
- **Companion Account:** the second row opens CI Portal device-code sign-in (`AccountPage`; see the core package's README)
  with the shared `companion-unity-avatar` OAuth client. Portal access and refresh tokens stay in memory for this app run;
  sign in again after restart. The account currently supplies profile identity only; avatar, memory, AI and voice settings
  are not synchronized across devices.
- **Personality and voice:** choose the same six personality labels as web; each affects the conversation prompt and body
  gesture energy. The voice row cycles nine common OpenAI-compatible TTS voice IDs. The configured speech service decides
  which IDs it supports, and no live voice inventory is queried.
- **Licences:** the notices of the code and models by others in the app (core's `LicencesPage`), beside Close.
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

## June and the shared facial controls

June raises her brows, softens her eyes and lifts her cheeks during museum narration and spoken answers.
The museum samples those movements from the playing clip. A question ending in `?` gets a stronger
brow lift at the end. The offline camera samples the same curves at each captured audio frame.
These local cues do not wait for a model, require a separate service or alter the voice.

For a custom performance, send one `ci.face.v1` frame to `rig.Expressions.TryApply(json)` on the main
thread when its audio is due. The host supplies timing and transport. Convert a clip position to the
stream clock with `(long)source.timeSamples * FaceFrameReceiver.SampleRate / source.clip.frequency`.
An example pose followed by a release after half a second is shown below.

```jsonl
{"schema":"ci.face.v1","generation":1,"sample":0,"state":"pose","weights":{"browInnerUp":0.22,"cheekSquintLeft":0.1}}
{"schema":"ci.face.v1","generation":1,"sample":12000,"state":"stop","weights":{}}
```

* Use one increasing positive 32-bit generation per utterance and increasing nonnegative 32-bit sample offsets at 24 kHz.
  A stop can share the final pose's sample and retires the generation. Call `rig.Expressions.Stop()` on interruption.
  Call `rig.Expressions.ResetSession()` only when replacing a stream and discarding old messages.
* Use the exact 52 names in [FaceFrameReceiver](../../../Packages/com.companionintelligence.ai/Runtime/AI/Avatar/FaceFrameReceiver.cs).
  Each pose replaces the previous set. Values are finite numbers from 0 to 1. A malformed or late
  frame returns false and leaves the current pose intact.
* The player binds the rig's selected face mesh by name, preferring a direct match over a qualified
  name like `Head.eyeBlinkLeft`. Unsupported shapes are skipped. Inspect `rig.Expressions.BoundChannels`
  when importing another rig. June has 52. VRM presets without matching morphs keep their existing drivers.
* A streamed pose takes priority over the local museum cues. A stronger natural blink still closes
  the eyes. While speech is playing, lip sync owns the mouth, jaw and tongue. The layer never writes
  Oculus visemes. Stop, disable and model changes release the layer without clearing other animation.

## Night Shift

Open `Scenes/NightShift.unity` or use **Companion → Avatar → Build Night Shift**. Pass `-product avatar -nightShift` to the existing build CLI for this scene. A regular Avatar build keeps the default scene. The operator uses an adapted Microsoft Rocketbox Female 07 model with a separate hair primitive, an idle pose and 67 facial controls. See Bay07/NOTICE.txt.

Settings offers three recorded lines with captions and a separate machine-room sound switch. Alt+M also toggles that sound on desktop. The recordings use the speech audio source for lip motion. A conversation takes priority over a recording. Disable motion on TapeRoom in the Inspector to stop the reels.

For live replies, configure the Ollama endpoint and speech service under Settings. Use a trusted service reachable from the device. A desktop loopback address on a headset points back to that headset. The model endpoint must serve both the selected chat model and the configured guardian. The default pair here is `gemma3:4b` and `granite3-guardian:2b`. Check both before testing. Choose a speech service that supports `bf_emma` or select another voice it offers. No service address or account secret is stored in the scene.

## Computer Museum

In Avatar open **Settings → Computer museum → Visit**. This closes the current chat. Press **Avatar** in the museum to start a fresh chat. In the Editor, you can also open [ComputerMuseum.unity](Scenes/ComputerMuseum.unity) and press Play. Use the decade buttons to switch rooms. Each visit starts a fresh session. The arrows select an exhibit and play its explanation. **Room** returns to June, **Tour** introduces the room, and **Quiz** changes to **Answer** after the question. **Stop** interrupts speech or cancels a pending question. In a headset the visitor controls the camera, and the control panel stands within reach, a little to the left. The desktop view moves to the selected machine.

| Gallery | Hands-on demonstration |
| --- | --- |
| The payroll room, 1960s | Wind and stop the IBM 2401 tape reels. |
| Who gets a computer?, 1970s | Run and stop a program on the Altair 8800. |
| Pixels and sound, 1980s | Start and stop an Amiga graphics demo. |
| Going online, 1990s | Connect and disconnect a simulated iMac web page locally. |

The sixteen exhibits, stories, quizzes and 36 narration clips work offline. The room assets and teaching notes come from the [web museum](https://github.com/companionintelligence/open-companion-avatar/blob/f482378cfc383b52c79b402df80794ef6650ec5a/docs/MUSEUM.md). See [Museum/NOTICE.txt](Museum/NOTICE.txt) for credits.

**Live questions in the private simulator.** Start the companion museum bridge locally with its authorized Qwen4 session. Set `COMPANION_MUSEUM_BRIDGE=http://127.0.0.1:53967/museum` in the Unity Editor launch environment. Only the Editor and development players read it. The process must share the bridge's loopback interface. Do not include a token or account in the URL. The new field sends the typed question (up to 500 characters), the room ID and a random visit ID as JSON. The scene never requests microphone access. The bridge manages model credentials and speech synthesis. June accepts live replies only with a Qwen4 model, `served=beta-max`, `live=true` and a nonempty answer that passes the local reply rules. Audio is a base64 mono PCM WAV. An urgent support reply appears immediately as a local safety message without echoing the question or waiting for speech. Failures leave recorded controls available.

**Rebuilding and testing.** Use **Companion → Avatar → Build Computer Museum** after updating the four room GLBs, `museum.json` or clips together. Add `-museum` to a normal `-product avatar` build instead of `-nightShift`. The normal build starts in Avatar with the museum as its second scene. The museum build starts in the galleries with Avatar as its second scene. Run `Companion.Avatar.Tests.MuseumTests` in the Edit Mode test runner to validate the imported parts, spoken lines, morph ranges and bridge restrictions.

**Simulator walkthrough.** Launch Unity with `-batchmode -force-metal -projectPath "$PWD" -executeMethod Companion.Avatar.EditorTools.MuseumCapture.Run` and the environment variables below. Omit `-quit` and keep graphics enabled. The capture exits after Play Mode. Save the output outside the project.

| Environment variable | Purpose |
| --- | --- |
| `COMPANION_MUSEUM_CAPTURE` | A new or empty directory for frames, clip audio and a tab-separated transcript. |
| `COMPANION_MUSEUM_STILLS=1` | Save one overview and four detail shots per room. |
| `COMPANION_MUSEUM_LIVE=1` | Ask two scripted questions per room through the private bridge. A missing live answer or audio fails the run. Omit for a narrated offline tour. |

The offline capture invokes the app’s button callbacks. The live capture drives its tour and question methods directly. It renders 20 frames per second of simulated time, skips inference waits and animates the jaw from the exported speech samples. Each WAV is named for its first frame. Delay it by that number times 50 milliseconds when assembling the video. Use bridge traces for latency measurements.

## Optional on-device Pocket pack

[Build the offline pack](../../../tools/pocket/README.md) for Android ARM64, Quest 3, XREAL Aura, PICO, iPhone or iPad. In a staged player choose **Settings → Visit → Pocket → Start on this device**. A dedicated worker loads the bundled GGUF. The app offers 38 still portraits, four-turn context and caption fallback. Android uses two bundled English voices and Apple uses installed voices. The camera stays off. Optional Android dictation starts only from **Dictate** after permission. Each transcript is a draft until **Ask local**. The separate portrait bridge below remains available in a dedicated scene for animation and photo questions.

## Optional local portrait

**Talking avatar by [Steve Darlow](https://darlow.me), [Pocket Avatar](https://github.com/kerpopule/pocket-avatar).** Keep this credit visible if building your own display.

Add **Companion Avatar → Pocket portrait panel** to an empty GameObject in a dedicated scene. Set **Local Origin** in the Inspector to the bridge on that device, for example `http://127.0.0.1:61773`. Press **Connect** in the running scene. The default field is empty. The panel does not discover servers or open a camera at launch.

- Browse the bridge’s character list with the arrows. Press the character name to switch. Each character uses its configured voice. The catalog can change without rebuilding Unity.
- Type a question of up to 320 characters and press **Ask local**. Ask a follow-up after the reply. The bridge holds the conversation context. Only the text goes into this command, even if you have a photo in the preview. **Reset chat** interrupts the current answer, clears your draft and photo preview, and asks the bridge to clear the conversation. Switching off the panel only disconnects the client. If you share a bridge, the reset affects everyone using that conversation.
- Press **Speak** to hear your text verbatim. **Stop** immediately silences local audio and requests cancellation without a chat reset. Historical audio is skipped on connection and after stopping.
- Press **Take one photo** to request camera permission. The camera closes as soon as it has one frame. Review that still, type your question, then press **Send photo + question**. **Discard**, switching characters or closing the panel clears the preview. On focus loss the app releases the camera and clears the photo. Only use a trusted bridge configured for local processing. Unity cannot control what a separate bridge does after receipt.
- Configure camera permission declarations and usage descriptions for each platform before shipping. Verify camera orientation, focus, permissions, denial and reentry on that device. This path uses Unity’s standard webcam API. An XR passthrough layer alone does not provide access to camera pixels.

**Native bridge contract.** All three text actions accept up to 320 characters. Enable the local model on a trusted bridge on this device. `GET /v1/state` must advertise `"localChat":true`. Without it, both chat buttons stay disabled and speech and photo questions remain available. `PocketAvatarClient.AskLocal(text)` posts `{"op":"chat","text":"…"}` to `/v1/command` when idle or recovering from an error. `ResetChat()` sends `{"op":"reset"}`, including while thinking or speaking. Both return whether the client queued the command. The bridge replies with HTTP 202 on acceptance. Watch `Phase`, `Transcript` and `Notice` for the outcome. Photo review and explicit sending use the separate `ask` command.

**Headset setup.** In a dedicated scene with an existing Companion XR rig, assign its camera to **World Camera** before the panel activates. Position the panel at unit scale about 1.2 m in front of the viewer with its forward axis pointing away from the viewer. This creates a 1.08 × 0.61 m world canvas with tracked and pointer raycasters. The rig provides the XR event system and hand or controller input. Press **What can you do?**, then **Ask local**, wait for the answer and repeat with **Give me an example.** Both shortcuts only fill the field, so the two-turn flow works without a headset keyboard. Free-form typing still needs keyboard support. Leave **World Camera** empty for the screen layout.

On Quest, Android XR, PICO or a phone, loopback refers to that device. A desktop bridge on the same Wi-Fi is unreachable through this client. Verify availability of a trusted on-device companion service, platform HTTP policy, text entry, headset rendering, input and audio on each target before shipping. This optional native panel does not include a browser client, a visionOS immersive scene or a device-specific passthrough camera provider.

For **private Android development** with USB debugging already authorized, a bridge running on the development computer can be reached through a temporary ADB reverse mapping. Use an unused device port and set the panel’s **Local Origin** to `http://127.0.0.1:61773`. The optional commands below set up and remove a mapping for one selected device. During this test inference runs on the computer. Any questions and explicitly sent images cross the USB connection. Use only generated test inputs, a trusted machine and an isolated session. Other apps on that device can access the forwarded port while it is active.

```sh
adb -s "$SERIAL" reverse --no-rebind tcp:61773 tcp:61773
# After disconnecting the panel, remove the mapping you just created.
adb -s "$SERIAL" reverse --remove tcp:61773
```

To put the portrait on a museum display instead, add `PocketAvatarClient`, call `Connect(origin, readOnly: true)` and bind `Portrait` to an unlit material after `FramesReceived` becomes positive. The same texture is updated in place. Read-only mode requests frames, state and the catalog, without issuing commands or downloading audio. Disconnect when the display closes. If custom navigation hides a panel without disabling its GameObject, call `PocketAvatarPanel.Close()` first.

The native HTTP transport accepts only the IPv4 loopback literal and an explicit port. It disables redirects, proxies and cookies. It uses one pending request per poll type, requests a new upright 512 × 512 JPEG at most about 25 times per second, and checks state around six times per second. New spoken clips use 24 kHz signed mono PCM WAV. A submitted still has a maximum edge of 512 pixels and a 350 KiB JPEG limit. This integration does not enable remote HTTP access, install the bridge or include model weights. The normal Avatar scenes and their existing speech paths remain unchanged.

Run Unity Edit Mode tests filtered to `Companion.Avatar.Tests.PocketAvatarTests` and Play Mode tests filtered to `Companion.Avatar.Tests.PlayMode.PocketLocalChatTests`. They use generated data and require no microphone or real camera.
