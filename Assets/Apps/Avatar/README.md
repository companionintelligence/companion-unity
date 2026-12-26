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

Settings offers three recorded lines with captions and a separate machine-room sound switch. Alt+M also toggles that sound on desktop. The recordings use the speech audio source for lip motion. A conversation takes priority over a recording. Disable motion on TapeRoom in the Inspector to stop the reels.

For live replies, configure the Ollama endpoint and speech service under Settings. Use a trusted service reachable from the device. A desktop loopback address on a headset points back to that headset. The model endpoint must serve both the selected chat model and the configured guardian. The default pair here is `gemma3:4b` and `granite3-guardian:2b`. Check both before testing. Choose a speech service that supports `bf_emma` or select another voice it offers. No service address or account secret is stored in the scene.

## Computer Museum

In Avatar open **Settings → Computer museum → Visit**. This closes the current chat. Press **Avatar** in the museum to start a fresh chat. In the Editor, you can also open [ComputerMuseum.unity](Scenes/ComputerMuseum.unity) and press Play. Use the decade buttons to switch rooms. Each visit starts a fresh session. The arrows select an exhibit and play its explanation. **Room** returns to June, **Tour** introduces the room, and **Quiz** changes to **Answer** after the question. **Stop** interrupts speech or cancels a pending question. In a headset the visitor controls the camera. The desktop view moves to the selected machine.

| Gallery | Hands-on demonstration |
| --- | --- |
| The payroll room, 1960s | Wind and stop the IBM 2401 tape reels. |
| Who gets a computer?, 1970s | Run and stop a program on the Altair 8800. |
| Pixels and sound, 1980s | Start and stop an Amiga graphics demo. |
| Going online, 1990s | Connect and disconnect a simulated iMac web page locally. |

**Walk with June.** Select **Walk** in any of the four rooms. June follows the open aisle, introduces the decade, stops and tells its story. **Stop** or **Room** returns her to the regular pose. The headset keeps control of the view throughout. The flat screen camera follows the guide. The walk uses the recorded tour and story without a Hub connection. It is a prepared route inside each museum, with no real-world navigation or spatial mapping. Turning motion off disables the walk.

The runtime samples Rocketbox start, stroll, stop and speaking poses at 30 Hz with interpolation. In the 1990s room June approaches along a shallow diagonal. Her feet hold their final stance as the upper body changes to speech. The soft boot shadows follow the toe and heel heights. [tools/museum-walk.mjs](../../../tools/museum-walk.mjs) rebuilds the packed clip from the matching female animation GLB and Three.js Meshopt decoder. It writes a fresh file so a comparison can be made before updating `Museum/JuneTour.bytes`. See [the notice](Museum/NOTICE.txt) for the source.

**June’s hair.** Tap **Hair** to cycle through Velvet bob, High ponytail, Long waves and the original bun. The choice carries over between rooms for this visit. **Breeze** toggles a gentle crosswind while a moving style is active. On a flat screen, use **Portrait** to see the hairline and **Wide** to return to the room. A headset keeps its tracked view.

The three new cuts use curved strips with highlights aligned along the hair. The tips respond to acceleration, turns and tilt. Approximate collision surfaces follow the skull and moving shoulder line. Reduced motion removes swing and wind. The original face and eyelash meshes stay intact on disk. The runtime removes only the connected bun and rear hair islands from local copies. Test the fit again if you replace the June model.

The sixteen exhibits, stories, quizzes and 36 narration clips work offline. The room assets and teaching notes come from the [web museum](https://github.com/companionintelligence/open-companion-avatar/blob/f482378cfc383b52c79b402df80794ef6650ec5a/docs/MUSEUM.md). See [Museum/NOTICE.txt](Museum/NOTICE.txt) for credits.

**Live questions in the private simulator.** Start the companion museum bridge locally with its authorized Qwen4 session. Set `COMPANION_MUSEUM_BRIDGE=http://127.0.0.1:53967/museum` in the Unity Editor launch environment. Only the Editor and development players read it. The process must share the bridge's loopback interface. Do not include a token or account in the URL. The new field sends the typed question (up to 500 characters), the room ID and a random visit ID as JSON. The scene never requests microphone access. The bridge manages model credentials and speech synthesis. June accepts live replies only with a Qwen4 model, `served=beta-max`, `live=true` and a nonempty answer that passes the local reply rules. Audio is a base64 mono PCM WAV. An urgent support reply appears immediately as a local safety message without echoing the question or waiting for speech. Failures leave recorded controls available.

**Rebuilding and testing.** Use **Companion → Avatar → Build Computer Museum** after updating the four room GLBs, `museum.json` or clips together. Add `-museum` to a normal `-product avatar` build instead of `-nightShift`. The normal build starts in Avatar with the museum as its second scene. The museum build starts in the galleries with Avatar as its second scene. Run `Companion.Avatar.Tests.MuseumTests` in the Edit Mode test runner to validate the imported parts, spoken lines, morph ranges and bridge restrictions.

**Walking film.** The Editor command below records all four gallery walks and stories in order. Keep graphics and uLipSync enabled. Use a new folder outside the project. Set `UNITY` to the Editor executable. The room order is Velvet bob, High ponytail, Long waves and Original.

```sh
COMPANION_WALK_CAPTURE="$PWD/../june-walk" "$UNITY" -batchmode -force-metal \
  -projectPath "$PWD" -buildTarget StandaloneOSX \
  -executeMethod Companion.Avatar.EditorTools.MuseumWalkCapture.Run \
  -logFile "$PWD/../june-walk.log"
```

The camera follows the actual tour pose, then cuts to a closer angle for each story. For each zero-based room index, combine `0-%04d.jpg` at 24 fps with `0.wav`, starting together. The uncompressed soundtrack feeds the offline uLipSync analysis and the film. `0.tsv` records root position and speech activity. `captions.tsv` lists each room, frame count, intro and story start frames, and both lines. Set `COMPANION_WALK_STILLS=1` to save only every twelfth frame for inspection. This capture never accesses a microphone or a live model.

**Hair comparison.** Run `Companion.Avatar.Tests.MuseumHairTests` in Edit Mode for mesh preservation, collisions, wind and head turns at 24, 60 and 90 simulation steps per second. The Play Mode test `ComputerMuseum_VisitAndReturnFromPhoneSettings` exercises the hair controls, an exhibit and the return to chat.

To record a matched comparison in desktop Play Mode, run these commands from the Unity project. Set `UNITY` to the Editor executable. Use new output folders outside the project.

```sh
for style in 0 1; do
  COMPANION_HAIR_CAPTURE="$PWD/../june-hair-$style" COMPANION_HAIR_STYLE="$style" \
    "$UNITY" -batchmode -force-metal -projectPath "$PWD" -buildTarget StandaloneOSX \
    -executeMethod Companion.Avatar.EditorTools.MuseumHairCapture.Run \
    -logFile "$PWD/../june-hair-$style.log" || exit 1
done
```

Each run writes three ten-second JPEG sequences at 24 frames per simulated second, plus a separate `controls.jpg` from the 1990s gallery. Pair sequences by filename. Style 0 shows the original bun and style 1 shows one new cut per sequence. Use `COMPANION_HAIR_STILLS=1` for one frame per simulated second. This comparison scripts head turns, nods, blinks and the camera orbit. It skips voice and network requests.

**Simulator walkthrough.** Launch Unity with `-batchmode -force-metal -projectPath "$PWD" -executeMethod Companion.Avatar.EditorTools.MuseumCapture.Run` and the environment variables below. Omit `-quit` and keep graphics enabled. The capture exits after Play Mode. Save the output outside the project.

| Environment variable | Purpose |
| --- | --- |
| `COMPANION_MUSEUM_CAPTURE` | A new or empty directory for frames, clip audio and a tab-separated transcript. |
| `COMPANION_MUSEUM_STILLS=1` | Save one overview and four detail shots per room. |
| `COMPANION_MUSEUM_LIVE=1` | Ask two scripted questions per room through the private bridge. A missing live answer or audio fails the run. Omit for a narrated offline tour. |

The offline capture invokes the app’s button callbacks. The live capture drives its tour and question methods directly. It renders 20 frames per second of simulated time, skips inference waits and animates the jaw from the exported speech samples. Each WAV is named for its first frame. Delay it by that number times 50 milliseconds when assembling the video. Use bridge traces for latency measurements.
