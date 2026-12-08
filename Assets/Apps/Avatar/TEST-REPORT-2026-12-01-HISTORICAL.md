# Historical Quest 3 Simulator UI/UX and Avatar QA

**Date:** 2026-12-01
**Project:** Companion Avatar Unity app
**Checkout:** `companion-unity-avatar-parity`, branch `codex/avatar-web-parity`
**Evidence class:** Historical report from `codex/avatar-web-parity`; results below do not prove current branch behavior. **Decision:** **Do not call this build ready.** Earlier Quest 3 simulator captures show the default avatar but no first-run, main, or Settings UI pixels. The current simulator frontend has no connected OpenXR app runtime, so those visual failures are historical and cannot be rechecked in this pass. The importer contract remains automated evidence only.

**Update, 2026-12-08.** The missing panels are explained and fixed on `fix/avatar-xrsim-panels`; see [Missing panels in the XR Simulator](QA-REPORT-2026-12-02.md#missing-panels-in-the-xr-simulator-2026-12-08) for the cause and the captures. The simulator was rendering single pass instanced, which in this setup does not draw the panels' shader. Which way the panels faced was never the cause, and turning them round ("World-panel face direction" below) mirrors them. The rest of this report is left as it was written.

## Evidence summary

| Area | Result | Evidence |
|---|---|---|
| Earlier Quest 3 simulator startup | Historical pass | Earlier session reported Quest 3, 72 Hz, with a connected runtime. The current recheck has no connected app runtime; see below. |
| Earlier simulator frame rate | Historical, scene-specific observation | Earlier session reported 70.16 average FPS, 71.06 current, 66.49 minimum. This is not current or physical-device performance evidence. |
| Default avatar render | Historical visual pass | Earlier Quest simulator capture shows a visible, skinned full-body avatar. |
| All supplied avatar models | Automated importer/mixer contract pass | 24/24 GLB/VRM fixtures imported; body, face capability and mixer binding checked by `AvatarCatalogImportPlayModeTests`. This is not a rendered per-avatar screenshot pass. |
| First-run notice, main controls, settings panel | **Fail (visual)** | The app reported the panels active/front-facing, but simulator captures show only the avatar. |
| Quest hand input | Historical automated pass | 31/31 focused Core/XR PlayMode cases passed, including controller tip, hand-profile poke and the XR Hands fingertip. This is not a physical controller/hand observation. |
| iOS, Android phone, desktop, web | Not run in this Unity simulator pass | The web counterpart was source-reviewed for parity. Native builds/devices were not exercised here. |
| Android XR glasses AVD | Not a valid Unity/OpenXR target | Google documents that its XR AVD does not support Unity, Unreal, Godot, or OpenXR apps. |
| XREAL Aura | Not tested | No Aura-specific Unity package/emulator was present in this checkout, and no Aura hardware render was performed. |
| Physical Quest 3 | Not tested in this recheck | No physical-device run is claimed. |
| OIDC/OAuth/QR account login | Gap | No OIDC, OAuth, QR, or account sign-in implementation was found in the Avatar Unity app/package sources. |

## Test environment and limits

| Item | Observed |
|---|---|
| Unity | 6000.6.10f1 |
| Meta XR Simulator | 207.1.0, standalone simulator runtime |
| Simulated device | Meta Quest 3 profile, 72 Hz |
| Input sources | Simulated left and right controllers active; no simulated gaze/pinch pass was captured. |
| Unity XR setting | A prior simulator attempt temporarily enabled the Standalone OpenXR loader, then restored it. At this report's current recheck the loader list is empty and automatic XR startup is off, as recorded below. |
| Screenshots | Unity `ScreenCapture` output from the simulator's rendered view. They are not headset-camera photos or physical-device captures. |
| Simulator recorder | Native recording service was unavailable in this simulator installation; still screenshots were retained instead. |

Meta describes its simulator as editor-based input/layout testing and says to validate a device build on the actual headset before release. See [Meta's Deploy and Test guide](https://developers.meta.com/vr/documentation/unity/unity-deploy-and-test/) and [Meta XR Simulator setup guide](https://developers.meta.com/vr/documentation/unity/xrsim-getting-started/).

## Current simulator runtime recheck

| Check | Result | Interpretation |
|---|---|---|
| Physical Meta device inventory | `metavr device list --format json` lists `emulator-5554`, model `Android XR SDK built for arm64`. | No physical Quest device is listed by the current Meta device query. |
| Meta XR Simulator frontend | `metavr xrsim app ensure-running` reports `already running`, port `33794`. | The frontend process is available. |
| Connected OpenXR app runtime | `metavr xrsim runtime list --format json --timeout 3` returns `[]`. | No Unity app is connected, so Quest profile rendering, input, screenshots, and video cannot be produced now. |
| Unity editor OpenXR activation | In `Assets/XR/XRGeneralSettingsPerBuildTarget.asset`, Standalone Providers has `m_Loaders: []`; Standalone Settings has `m_InitManagerOnStart: 0`. | The active editor target currently has no XR loader/startup configured. This is a concrete simulator setup blocker; this documentation pass did not alter project XR settings. |
| Connected Android XR AVD | `adb -s emulator-5554 emu avd name` returns `XR_Glasses`. | This is Google's Android XR glasses emulator, not Meta XR Simulator and not an XREAL Aura runtime. |
| Selected Meta simulator room | Restored from the earlier probe to `LivingRoom`; `metavr xrsim env list --port 33794 --timeout 5` confirms it is current. | Restores the original room selection; it does not establish an attached app runtime. |

The current [Meta XR Simulator Unity guide](https://developers.meta.com/vr/documentation/unity/xrsim-getting-started/) says to run a supported OpenXR app from Unity Play Mode and connect it before selecting a device profile. The current environment has no attached app runtime. Google's [Android XR AVD guide](https://developer.android.com/develop/xr/jetpack-xr-sdk/run/create-avds/xr-headsets-glasses) explicitly says its Android XR emulator does not support Unity or OpenXR apps. The AVD therefore cannot be used to claim a Unity Quest or XREAL build pass.

The current Standalone XR settings are a separate, actionable configuration gate: without a configured OpenXR loader and startup, the Unity editor cannot register its Play Mode application with Meta XR Simulator. Enable the intended editor-simulator profile, confirm that `metavr xrsim runtime list` reports the Avatar app, then repeat the visible UI and input captures before calling the Quest simulator lane tested. No Unity A* obstacle-walk route or Quest video was produced in this run; the browser A* capture is in the Companion-Avatar workspace at `Companion-Avatar/docs/qa/avatar-ux-2026-12-01/` and is not headset evidence.

## Screenshots

| Capture | What the test requested | What the rendered frame proves |
|---|---|---|
| [Baseline before the UI fixes](Tests/Artifacts/Quest3/00-pre-ui-fix-baseline.png) | Existing Quest 3 simulator scene | Avatar is visible; no UI is visible. |
| [First-run notice attempt](Tests/Artifacts/Quest3/01-first-run-ui-missing.png) | `ShowNotice()` was invoked, then screenshot captured | The saved simulator preferences had already acknowledged first run, so the notice was forced through the private method for this capture. It still does not render. This is not a fresh-install flow pass. |
| [Main avatar screen attempt](Tests/Artifacts/Quest3/02-main-ui-missing.png) | Notice dismissed; main panel should be visible | Only avatar is visible. |
| [Settings open attempt](Tests/Artifacts/Quest3/03-settings-open-ui-missing.png) | `AvatarSettingsPanel.Open()` called and `IsOpen == true` | Only avatar is visible; the settings UI is not visually usable. |
| [First-run notice, fresh capture](Tests/Artifacts/Quest3/04-first-run-after-face-fix.png) | In Play Mode, forced the first-run notice open and waited 1.5 seconds before capture | Notice Canvas and seven UI graphics were active and in front of the camera; the captured frame still shows only the avatar. **Fail (visual).** |
| [Main screen, fresh capture](Tests/Artifacts/Quest3/05-main-after-face-fix.png) | Acknowledged notice, closed auto-open Settings, waited 1.5 seconds | Main Canvas and 15 graphics were active; the captured frame still shows only the avatar. **Fail (visual).** |
| [Settings, fresh capture](Tests/Artifacts/Quest3/06-settings-after-face-fix.png) | Opened Settings and waited 1.5 seconds | Settings Canvas and 56 graphics were active; the captured frame still shows only the avatar. **Fail (visual).** |

The final three captures came from an automatic Play Mode run against the Quest 3 simulator. The camera mask was all layers; notice, main and settings were inside the camera view; the panels were world-space, front-facing, enabled when requested; their visible graphics were enabled with nonzero alpha and were not marked culled. The screenshots still show no panel pixels. This confirms a render-path failure, but the fault inside Canvas generation, CanvasRenderer/material submission or XR composition is still unidentified. The capture artifacts are useful failure evidence; they are not successful UI screenshots. **Identified 2026-12-08:** the stereo rendering mode, as in the update at the top.

## User story and flow matrix

Status labels are evidence-specific: **Sim pass** means the visual outcome appeared in the simulator; **EditMode pass** means model/state/unit tests only; **Source reviewed** means no flow was executed; **Blocked** means the panel render defect prevented interaction; **Fail** means an executed assertion or screenshot outcome did not match expectation.

| ID | User story / flow | Expected UX | Evidence and outcome |
|---|---|---|---|
| AV-01 | As a first-time user, I understand the AI-answer disclosure before continuing. | About-the-answers card, readable text, clear acknowledgement action. | **Fail (visual).** Notice was forced open for capture; no card rendered. Disclosure state logic is present in `AvatarApp`. |
| AV-02 | As a returning user, I land on the companion avatar with its controls. | Avatar, conversation/status panel and Talk, Settings, Recenter controls. | **Partial.** Avatar rendered; panel and controls did not. |
| AV-03 | As a user, I can see whether the companion is idle, listening, thinking or speaking. | Status changes in the panel with the current transcript/reply. | **Blocked.** State and transcript fields exist, but the panel is absent; no live backend conversation was run. |
| AV-04 | As a user, I can start and stop voice input comfortably. | A clear Talk action; controller hold/grip starts capture and release ends it, with status feedback. | **Blocked.** UI is invisible. Runtime mic permission, recording, transcription and cancellation were not tested. |
| AV-05 | As a screen user, I can type a question and submit it. | Ask field, keyboard, submit-on-enter and visible transcript. | **Source reviewed.** `AvatarApp` creates the field for screen displays only. No mobile/desktop flow was run in this pass. |
| AV-06 | As a user, I receive a spoken answer and see the avatar respond. | Reply text, audible TTS and face/body movement stay in sync. | **Source reviewed / not runtime tested.** No successful end-to-end backend/TTS turn was observed in the simulator. |
| AV-07 | As a user, I can reopen and close Settings. | A visible panel, stable placement and a working close action. | **Fail (visual).** Programmatic open state was true; screenshot had no settings panel. Panel placement and lifecycle EditMode tests pass. |
| AV-08 | As a user, I can edit the LLM server URL. | URL keyboard, HTTPS validation, save/error feedback, reconnect. | **EditMode pass / blocked visually.** Endpoint validation/state tests pass; no XR field interaction was possible. |
| AV-09 | As a user, I can choose a model available from the LLM server. | Server models populate; unsafe/safety models are excluded; selected model reconnects. | **EditMode pass / backend not live-checked.** Model-list state is covered; no successful service response was recorded in this run. |
| AV-10 | As a user, I can edit the speech server. | HTTPS URL entry with helpful validation and provider-specific detail. | **EditMode pass / blocked visually.** Endpoint policy is tested; the panel cannot be used in XR yet. |
| AV-11 | As a user, I choose self-hosted or cloud speech with a clear privacy explanation. | Provider toggle says where audio/text go; cloud use requires a confirming second action. | **EditMode pass / blocked visually.** Consent state machine has unit coverage; no UI action was exercised. |
| AV-12 | As a user, I can report the last reply with a reason and confirm before sending. | Report reason can be selected; submission/cancel state is clear. | **EditMode pass / blocked visually.** Settings model covers report state; no email/post side effect was triggered. |
| AV-13 | As a user, I can reset settings and avatar choices. | Reset returns providers, model, URL and avatar source/style to defaults. | **EditMode pass / blocked visually.** Reset model behavior is tested; not executed through a rendered UI. |
| AV-14 | As a user, I can recenter the companion after moving my head. | Panel and avatar return to a readable forward placement. | **Source reviewed.** Recenter action is wired; no simulator control-flow screenshot confirms it. |
| AV-15 | As a user, I can switch between the model avatar and Green Orb. | Character control changes the avatar without losing conversation controls. | **Source reviewed / blocked visually.** Orb and style cycling exist; settings are not rendered. |
| AV-16 | As a user, I can load an HTTPS Ready Player Me GLB. | Validate link, show loading/errors, swap to the new model, keep the prior model visible on failure. | **EditMode + PlayMode importer pass.** RPM/Mixamo sample GLBs are included in the 24-model catalog. The in-app URL edit flow was not possible. |
| AV-17 | As a user, I can load VRM 0.x or VRM 1.0. | Load humanoid body and supported VRM expressions; give a useful invalid-file error. | **Importer/mixer contract pass for supplied VRM fixtures.** `UniVRM10.Vrm10.LoadBytesAsync(... canLoadVrm0X: true)` is wired. External URL download/error UX was not exercised. |
| AV-18 | As a user, invalid/insecure URLs cannot silently replace my avatar. | Reject HTTP in release, unsupported extensions and invalid URLs; report download/import/size errors. | **EditMode pass.** `.glb`/`.vrm`, HTTPS and editor-only local-fixture validation are tested; runtime error presentation is blocked by missing UI. |
| AV-19 | As a user, I see natural idle breathing and a responsive upper-body gesture. | Smooth, state-driven body motion without camera-billboarding. | **Automated contract pass / visual motion not fully confirmed.** Every catalog model bound to the mixer and speaking changed an arm rotation. A still screenshot cannot establish motion quality. |
| AV-20 | As a user, the face follows spoken phonemes and emotion. | Mouth movement follows audio and supported expressions; unsupported faces disclose their limits. | **Model capability check pass; audio turn not run.** 23/24 supplied models have face morphs. Scout has no facial morph targets or jaw bone, so only body/gaze motion is available. |
| AV-21 | As a user, the avatar looks toward me and blinks naturally. | Eye/head gaze follows the viewer and blink animation uses available face controls. | **Source + importer contract reviewed.** Gaze/blink components bind where available; not visually verified across all models in a live conversation. |
| AV-22 | As a user, I can press panel buttons with a Quest controller tip. | Poke hits the card/button and gives click feedback. | **PlayMode pass for controller tip and left controller tip.** Simulator UI itself remains visually absent. |
| AV-23 | As a user, I can press a button using the tracked hand's index fingertip. | XR Hands joint pose selects before the fallback hand-poke pose and activates the button. | **Focused PlayMode pass.** `AnXrHandsFingertip_PressesAButton_AndIsPreferred` is green after correcting the test fixture's initial pose to approach from the front of the target; this is not a physical hand-tracking observation. |
| AV-24 | As a user, I can use the hand-profile poke pose. | Tracked hand pokes the target and gives click audio (no controller haptic). | **PlayMode pass.** Test asserts the click and sound; no user-visible Quest simulator panel was captured. |
| AV-25 | As an account holder, I can sign in to Companion Intelligence with OIDC/OAuth or scan a QR code. | Device starts a short-lived pairing code/QR, browser completes CI Portal login, app receives a scoped session and clear success/cancel/error state. | **Gap.** No auth/QR/account flow exists in Avatar Unity sources. Do not claim the earlier CI Portal login request is implemented here. |
| AV-26 | As a signed-in user, I can sync profile, memory and settings across web, mobile, desktop and headsets. | Same identity/backend session and predictable sync/conflict behavior across platforms. | **Gap / not verified.** No Avatar account session, sync contract or shared-backend test was found in this app. Scene builder has LLM/speech endpoint values, but that does not establish a shared authenticated Companion Intelligence backend. |
| AV-27 | As a web user, I can complete first-run onboarding, type/chat, collapse controls and enter XR. | Web HUD includes onboarding, avatar, chat log/input, dock and XR controls. | **Reference only.** The web README documents these flows and screenshots; web runtime was not launched in this Unity session. |
| AV-28 | As an iOS or Android user, I can use the same avatar and login flows with a touch-sized UI. | Native shell, safe-area layout, touch targets, keyboard/mic and login handoff work. | **Not tested here.** Capacitor apps are present in the web repo; no native phone build was launched. |
| AV-29 | As a desktop user, I can chat with keyboard/mouse and use the same account. | Tauri shell, keyboard controls, endpoint settings and sign-in callback work. | **Not tested here.** Desktop shell was source-reviewed only; no desktop package was built or launched. |
| AV-30 | As a Quest 3 user, I can enter/exit XR and retain readable, reachable UI. | Comfortable card size, interaction, recenter and clear session exit. | **Fail (UI render).** Quest profile and runtime work, but all panels are invisible. Exit/session behavior was not separately exercised. |
| AV-31 | As an XREAL Aura user, I get compact optical-see-through UI and suitable input. | High contrast, small panel layout, glasses input, gaze/pinch or supported controller path. | **Not tested.** Aura display traits and compact layout have source coverage; no Aura simulator/device rendering. |

## Reproducible UI flow scripts

These scripts describe how to repeat each primary user-facing flow. **Blocked** means the flow cannot be honestly marked passed while the panels are invisible. Programmatic state changes and unit tests do not substitute for visible controls or real backend responses.

| Flow | Repeatable steps | Pass condition | Current result |
|---|---|---|---|
| First run / disclosure (AV-01) | Clear the app's disclosure preference; start the Avatar scene with Quest 3 simulation; wait for the notice. | Readable disclosure and a visible Understood button; selecting it dismisses the card. | **Fail (visual).** Notice state is created and its Canvas/graphics are enabled, but the frame has no card pixels. |
| Continue to main companion (AV-02) | Select Understood; wait for the main world panel to settle. | Status/transcript and Talk, Settings and Recenter controls are readable and reachable. | **Blocked.** The automated runner acknowledged the notice and main content became active; no card pixels rendered. |
| Conversation status and reply (AV-03, AV-06) | Start a text or voice turn; follow Listening → Thinking → Speaking; wait for the completed reply. | Transcript, state, audible response and avatar face/body motion correspond to one turn. | **Not run end to end.** UI blocks interaction; backend/TTS response and latency were not observed. |
| Push to talk (AV-04) | Grant microphone access; hold a controller grip or Talk control, speak, release; repeat with cancel. | Listening appears while held; release sends audio once; cancel stops capture without sending. | **Blocked.** The visible Talk control is absent; mic permission and capture were not requested. |
| Typed chat (AV-05) | On screen platforms, focus Ask, type a prompt, submit with Enter/send; then test empty and multiline input. | Keyboard appears, prompt is sent once, transcript scrolls and input clears. | **Source reviewed only.** Mobile and desktop keyboard flows were not launched; this is not a Quest headset input. |
| Settings lifecycle (AV-07) | Open from the Settings button / supported shortcut; close; reopen; then repeat with auto-open setup state. | The card appears in front, close removes it, reopening restores controls and focus. | **Fail (visual).** Open/close state changes; Settings Canvas and 56 graphics were active in capture, but no pixels rendered. |
| LLM and speech endpoint setup (AV-08–10) | Edit each HTTPS endpoint; enter valid and invalid URLs; save; refresh model choices; reconnect. | Validation and connection state are visible; models are populated or errors are actionable. | **EditMode only.** Validation/model state is covered; XR UI and live service response were not observed. |
| Provider consent and reply report (AV-11–12) | Switch self-hosted/cloud speech; read destination disclosure; confirm/cancel; open report, choose a reason, submit/cancel. | Consent is explicit before cloud use; report confirmation is clear; cancel sends nothing. | **Model-level only.** UI was not visible; no external report action was triggered. |
| Reset settings and avatar (AV-13) | Change endpoint/provider/model/avatar; invoke Reset; restart the scene. | Defaults return and persist after restart; reset feedback is visible. | **EditMode only.** Reset model behavior is covered; UI and restart persistence were not exercised. |
| Recenter (AV-14) | Move simulated head away; invoke Recenter; turn again past the follow threshold. | Avatar and panel return to a comfortable forward position without camera billboard behavior. | **Source reviewed.** No executed recenter flow or screenshot was captured. |
| Switch model and Green Orb (AV-15) | Open Settings; switch model → Green Orb → model; trigger speaking. | The chosen representation updates without losing controls; orb animates to the same speech audio. | **Blocked visually.** The mixer/import contract is tested; the choice cannot be made through rendered UI. |
| Import Ready Player Me GLB / VRM (AV-16–17) | Enter an HTTPS `.glb` or `.vrm` URL; start load; observe loading and completion; repeat with VRM 0.x and 1.0. | Avatar swaps only after valid import; body rig and supported face expressions bind; previous avatar survives failures. | **Catalog contract pass only.** All 24 local fixtures imported and bound; network URL, loading UX and failure recovery were not exercised. |
| Reject bad avatar URL (AV-18) | Try HTTP, malformed URL, unsupported extension, oversized model and import failure. | Clear error appears, no silent replacement, download is cancelled safely. | **Validation EditMode pass.** Runtime error UX is blocked by the missing panel render. |
| Body, face, gaze and blink (AV-19–21) | For each available rig, observe Idle; force Listening/Thinking/Speaking; play audio with vowels and plosives; wait for blink; shift viewer position. | State blends naturally; face follows playback where supported; eyes/head track viewer; avatar body yaw stays stable. | **Mixer contract pass; visual/voice pass not established.** Scripted arm deltas were asserted for all 24 fixtures. Scout lacks facial morphs/jaw; no live TTS audio was used. |
| Controller poke and hand fingertip (AV-22–24) | Simulate each controller tip; switch both sides to hands; poke with hand-profile pose and XR Hands fingertip joint. | The visible target receives one click, with appropriate audio/haptic feedback and no duplicate trigger. | **31/31 Core/XR PlayMode suite pass.** Automated coverage only; invisible production panels prevented in-app simulator interaction. |
| OIDC/OAuth QR login and account sync (AV-25–26) | Start sign-in on Quest, scan/enter short code on CI Portal, complete callback; repeat on web/iOS/Android/desktop; update a setting and verify sync. | Pairing expires safely, handles cancel/retry, stores scoped session and syncs through the same backend. | **Gap.** Pairing, account session and cross-platform sync are absent/unverified in Avatar app. |
| Web, phone and desktop parity (AV-27–29) | Run first launch, chat, settings, avatar selection, login and mic/keyboard flow on each shell. | Same account and conversation behavior with touch-safe, keyboard-safe layout. | **Not run in this Unity simulator pass.** Web/native/desktop runtimes were not launched. |
| Enter, exit and platform comfort (AV-30–31) | Enter Quest 3 simulation; verify card distance/size, recenter, controller/hand input, then exit; repeat on Aura hardware. | UI remains readable and reachable; app exits cleanly; Aura uses optical display/input traits. | **Quest UI fail; Aura not tested.** Android XR AVD is not a Unity/OpenXR substitute. |

## Avatar catalog: GLB, Ready Player Me and VRM

All 24 supplied files passed the PlayMode importer/mixer contract: visible mesh, body/head/arm rig discovery, face capability discovery, mixer binding and speaking-state arm change. This does not mean every model has equivalent facial detail or that the Settings URL flow was tested.

| Asset | Format | Result / note |
|---|---|---|
| `25-1-3_CI_model_female_Ash.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_female_Brit.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_female_Cara.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_female_Courtney.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_female_Shanee.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_female_glasses_short_hair.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_male_Brad.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_male_Greg.glb` | GLB | Import + body/mixer pass |
| `25-1-3_CI_model_male_Jack.glb` | GLB | Import + body/mixer pass |
| `LiamCES.glb` | GLB | Import + body/mixer pass |
| `LiamCES2.glb` | GLB | Import + body/mixer pass |
| `rpm-mixamo-t-posed.glb` | GLB | Ready Player Me/Mixamo rig sample; import + mixer pass |
| `unbranded-woman-short-hair.glb` | GLB | Ready Player Me-style GLB sample; import + mixer pass |
| `humgen-aria-01.vrm` | VRM | Import + body/mixer pass |
| `vrm/casualman.vrm` | VRM | Import + body/mixer pass |
| `vrm/casualperson.vrm` | VRM | Import + body/mixer pass |
| `vrm/erik.vrm` | VRM | Import + body/mixer pass |
| `vrm/kenji.vrm` | VRM | Import + body/mixer pass |
| `vrm/maya.vrm` | VRM | Import + body/mixer pass |
| `vrm/scout.vrm` | VRM | Body/mixer pass; no facial morphs or jaw bone |
| `vrm/sportboy.vrm` | VRM | Import + body/mixer pass |
| `vrm/sportwoman.vrm` | VRM | Import + body/mixer pass |
| `vrm/workboy.vrm` | VRM | Import + body/mixer pass |
| `vrm/yuki.vrm` | VRM | Import + body/mixer pass |

**Catalog totals:** 13 GLB and 11 VRM; 23 have facial morph targets. The test proves import/binding and a scripted mixer delta, not network download, visual expression quality, or TTS-driven lip-sync playback for each asset.

## UI and avatar architecture review

| Layer | Current implementation | Review finding |
|---|---|---|
| Device and display traits | `CompanionRig` resolves screen/headset/optical-see-through traits and builds the XR origin/input rig. | Device-specific values drive panel size, offset, text and theme. Aura rendering is unverified. |
| App orchestration | `AvatarApp` builds first-run disclosure and main world panel, controls avatar style/source, conversation and recenter. | Flow is present in source; critical panels do not appear in the simulator render. |
| Settings | `AvatarSettingsPanel` renders `AiSettingsModel` rows, URL editor and action buttons. | Privacy disclosures, endpoint policy, provider opt-in, report, reset and model discovery have model-level coverage; UI interactivity is blocked. |
| UI toolkit | Shared `WorldUi` creates world-space canvases, card frame/fill, text, button and both graphic raycasters. `WorldPanel` owns placement and visibility. | Fixed back-face orientation and hide/show raycaster teardown. Active canvas rendering remains the principal defect. |
| Avatar loader | `AvatarModelUrlLoader` validates HTTPS `.glb`/`.vrm`; GLB uses glTFast, VRM 0.x/1.0 uses UniVRM; downloads cap at 64 MB and cancel by generation. | Supplied catalog passes importer contract. Download UX and oversized/failure states lack runtime proof. |
| Rig and face | `AvatarRig`, `AvatarLipSync`, VRM viseme/expression drivers, `BlinkController` and `GazeController`. | Face drivers support available morphs/expressions; some assets cannot provide facial motion. Audio-driven pass is outstanding. |
| Body mixer | `AvatarAnimationMixer` binds named skeleton bones and procedurally blends Idle, Listening, Thinking, Speaking and greeting offsets. | Removes the prior static/unbound behavior and has per-model contract coverage. It does **not** yet match the web clip catalog's crossfade/queue/personality/VRMA retarget pipeline. |

### Reference comparison

| Reference | Useful design/technical lesson | Current parity status |
|---|---|---|
| [Companion-Avatar web app](https://github.com/companionintelligence/Companion-Avatar) | Reference HUD: avatar stage, chat log/input, dock, onboarding, XR actions; GLB/VRM loader and a 24-avatar model catalog. | Unity has analogous character, transcript/status, Talk, Settings and Recenter controls, but the rendered UI is absent. |
| [chat-avatar-ai](https://github.com/danieloquelis/chat-avatar-ai) | Demonstrates a full web chat/voice avatar with visible controls, TTS and phoneme-driven lip-sync; its README describes an experimental demo, not a production template. | Use as a visual/interaction and phoneme-timing reference. Unity's runtime UI and live speech interaction are not yet demonstrated. |
| [rhubarb-lip-sync-wasm](https://github.com/danieloquelis/rhubarb-lip-sync-wasm) | Produces timed mouth cues from 16 kHz PCM for JavaScript/TypeScript and returns Rhubarb mouth shapes. | It is a WebAssembly/web package, not a direct Unity dependency. A native/managed adapter or another Unity-compatible phoneme source is needed to reproduce timed visemes. |
| [Unity-QuestConversationalAI](https://github.com/danieloquelis/Unity-QuestConversationalAI) | Unity package/prefab examples for real-time OpenAI and ElevenLabs speech-to-speech on Quest. | Reference for a low-latency voice option. This app currently composes LLM, STT and TTS services separately; do not describe it as equivalent realtime speech-to-speech. |

The web reference documents 14 Ready Player Me/Oculus GLB visemes and five VRM mouth expressions, plus a larger clip mixer and VRMA retargeting path. Unity's body mixer is a procedural fallback, not a port of that animation catalog. The [chat-avatar-ai README](https://github.com/danieloquelis/chat-avatar-ai#overview) describes phoneme inference through a server-side wav2vec2 model; the separate Rhubarb WASM README describes its own 16 kHz PCM and timed-cue API. Those are alternative reference approaches, not code proven to be used in this Unity build.

## Fixes made in this worktree

| Fix | Change | Verification |
|---|---|---|
| World-panel face direction | `WorldPanel.ComputeTarget` rotates the Canvas front toward the viewer. | New `WorldPanel_FacesTheViewerAfterPlacement` EditMode check passes. **Wrong direction** (2026-12-08): it mirrors the panel. |
| Safe panel hide/show | Hide Canvas content while keeping the panel and XR raycasters active; preserve child activation state. Settings/main/disclosure now use `SetContentVisible`. | New `WorldPanel_HidesWithoutDisablingRaycastersOrChangingChildActivation` EditMode check passes. |
| XR origin startup order | Set requested tracking-origin mode after enabling the XR Origin, preventing coroutine startup on an inactive object. | Full EditMode suite passes; avoids the previously observed inactive-origin failure. |
| Avatar compatibility | GLB/VRM source selection, VRM face drivers and per-avatar animation mixer contract. | 24/24 catalog import/mixer PlayMode case passes. |

The first two fixes address real lifecycle/orientation defects, but the historical simulator screenshots after those changes still show no Canvas pixels. The current recheck has no connected app runtime. Do not mark UI rendering as fixed until a new Quest 3 simulator screenshot visibly contains the disclosure, main panel and settings. (Those exist since 2026-12-08: captures 10–12 in the QA report.)

## Automated test results

| Suite | Result | Notes |
|---|---:|---|
| Unity EditMode assemblies | **437 passed, 0 failed** | Includes SettingsModel, avatar source/format validation and the two new WorldPanel regression tests. |
| Focused Core/XR PlayMode suite | **31 passed, 0 failed / 31** | Includes the XR Hands fingertip case; its test fixture now initializes the poke pose on the target's front side. This pass is automated, not a physical-hand observation. |
| Avatar catalog import/mixer case | **1 passed / 1 case; 24/24 assets** | Exercises every supplied model and verifies visible mesh, rig/face capability discovery, mixer binding and a speaking-state arm delta. |
| Aggregate PlayMode run (`-nographics`) | **56 passed, 8 failed / 64** | Seven Scan phone cases require RenderTexture targets unavailable in headless mode; the avatar catalog case lacked its fixture-directory environment variable. These are environment/setup failures, not a green aggregate run. |
| Physical-device checks | **Not run** | No physical Quest, iPhone, Android phone or Aura validation is claimed. |

## Release blockers and next iteration

| Priority | Gap | Required exit evidence |
|---|---|---|
| P0 | XR panels do not render even when active/front-facing and in the camera culling mask. | **Found and captured 2026-12-08** (see the update at the top). Still open: exercise each control with mouse/controller and capture states. |
| P1 | Automated XR input tests do not establish physical controller or hand tracking behavior. | On a physical Quest 3, poke a visible UI control with controller and tracked index fingertip after P0 is fixed; record each interaction and verify one click plus correct feedback. |
| P1 | OIDC/OAuth/QR sign-in and account session are absent from Avatar app. | Define CI Portal pairing flow, callback/deep-link contracts, expiry/cancel/error UX and token storage; add the same backend/session integration to web, iOS, Android, desktop and Unity XR. |
| P1 | Shared account/backend behavior is unverified. | Demonstrate one account/session reaching the same approved backend from web, mobile, desktop and Quest; verify profile/settings persistence without claiming it from static endpoint config. |
| P1 | Web animation parity is incomplete. | Port or intentionally scope the web clip mixer/VRMA retargeting and timed viseme schedule; add runtime clips/screenshots for idle, listening, thinking, speaking, greeting, blend transitions and at least one GLB and one VRM. |
| P1 | Quest voice loop was not exercised. | With rendered UI fixed, run mic permission → capture → STT → LLM → TTS → face/body response; record service errors, audio latency and a short simulator clip. |
| P1 | XREAL Aura and Android XR glasses are not validated. | Use an Aura-compatible SDK/device path. Android's XR AVD is explicitly unsupported for Unity/OpenXR; do not substitute it for Aura coverage. |
| P2 | The current capture set proves panel absence but not visual state differences. | After P0 is fixed, recapture first run, main, Settings, listening, reply, avatar switch/import, endpoint validation, report/consent and recenter states. |

## Platform coverage

| Platform | Current evidence | Gate |
|---|---|---|
| Web | Web counterpart docs/readme and image references reviewed. | Re-run browser QA separately; OIDC and account sync are not established by this Unity report. |
| iOS | Capacitor shell exists in web repository; no native build launched. | Build, install and test onboarding, keyboard, mic, auth handoff and model loading on iPhone. |
| Android phone | Capacitor shell exists in web repository; no phone build launched. | Build/install and repeat touch, auth, microphone, model and backend tests on Android. |
| Desktop | Tauri shell exists in web repository; no desktop package launched. | Exercise keyboard/mouse, local endpoint configuration, login callback and update/restart. |
| Quest 3 | Historical Meta XR Simulator capture showed the avatar and missing UI. Current simulator runtime list is empty. | Fix UI and obtain a fresh simulator session; rerun inputs and then validate the signed APK on physical Quest 3 before release. |
| Android XR glasses AVD | `XR_Glasses` AVD is connected, but it does not support Unity/OpenXR applications. | Use only for supported Android XR app paths; not a Unity/Quest/XREAL test result. |
| XREAL Aura | No Aura simulator/runtime/device test was available in this pass. | Confirm supported XREAL SDK/device combination, then test its optical display, hand/gaze input and see-through contrast on target hardware. |

Google's [XR headset/glasses AVD guidance](https://developer.android.com/develop/xr/jetpack-xr-sdk/run/create-avds/xr-headsets-glasses) explicitly excludes Unity/OpenXR apps. XREAL currently publishes a separate [Unity SDK](https://developer.xreal.com/download/); this project checkout contains no XREAL/NREAL Unity package, so the Quest simulator result does not imply Aura support.
