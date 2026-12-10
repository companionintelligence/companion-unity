# Companion Compass UI/UX Test Report

**Run dates:** 2026-11-30 and 2026-12-01 (America/Los_Angeles)  
**Scope:** Companion Compass Unity UI, hand-first panel behavior, position controls, cardinal markers, place browsing, AR bearing navigation, and Companion Account entry flow.  
**Primary requested target:** Quest 3 in Meta XR Simulator.  
**Coverage:** 19 Unity Compass user stories and 18 screen/input flows are inventoried below. The companion [cross-app data, API, and flow audit](COMPASS-CROSS-APP-DATA-AND-FLOW-AUDIT-2026-12-01.md) extends this to web Compass, CI Portal, Companion Memory, Companion Atlas, and Companion Scan. Physical Quest evidence, Meta XR Simulator evidence, Android XR AVD evidence, source inspection, and blocked work are labeled separately.

> **Current-state update (2026-12-06):** The merged-main status and fresh test/runtime evidence are in the [current-state review](COMPASS-CURRENT-STATE-REVIEW-2026-12-06.md). This report preserves the dated 2026-11-30/12-01 device observations; its source and account-status claims reflect that earlier code snapshot.

## Executive summary

On 2026-11-30, the Quest 3 release APK launched on the attached physical headset and rendered the Compass home panel in both eye views. The screenshot shows a six-action home grid with no visible button overlap. The headset had no tracked hand or active controller during the capture, so the panel appeared in its front-of-view fallback; hand-follow behavior was not verified. The visible body/status text is small and difficult to read at the captured view scale.

During the 2026-11-30 initial Meta XR Simulator run, no app was connected at first. After restarting its frontend and opening the exact Compass project, Unity Play Mode attached to the Quest 3 profile at 72 Hz; OpenXR reported `XR_SESSION_STATE_FOCUSED`. The simulator inputs were briefly switched to hand (synced L/R) and then restored to controller. The captured compositor output (E03) is a flat dark-teal frame with no Compass UI. Unity logs show that `BuildIdentity` selected **Unity Editor**, and `CompanionRig` built `(None, Screen)` rather than the Quest headset rig. The run therefore did not exercise Quest UI or hand anchoring; the cause of the blank compositor output remains unresolved. Unity also reported `XR_ERROR_PATH_UNSUPPORTED` while suggesting interaction-profile bindings. Native simulator MP4 recording is unavailable in this runtime build; E03 is a direct left-eye compositor capture. See the [selected Unity log evidence](evidence/quest3-simulator-editor-log-extract.txt).

The initial Android XR glasses AVD run launched the Aura build and rendered Compass behind Android XR’s **“Switch to hands or controllers to continue”** system gate. It is an Android XR glasses emulator, not a Quest 3 emulator and not branded XREAL hardware. App interaction remained blocked, so it is recorded as a cross-check only. The 2026-12-01 follow-up uses a separately identified APK/build hash below.

The test matrix below inventories every current Compass screen and user-facing story. It distinguishes device observations, source-backed behavior, blocked tests, and the address lookup placeholder.

## Follow-up run — 2026-12-01

| Target | Build / setup | Observed result | Coverage boundary |
| --- | --- | --- | --- |
| Meta XR Simulator, Quest 3 profile | Unity 6000.6.10f1; nine built-in synthetic room IDs. Each accepted `metavr xrsim env set --id <id>`; `LivingRoom` was restored. | Room selection succeeded **9/9**. The runtime status still says no XR application is connected. The visible Unity window belongs to the already-open Avatar project; the Compass editor did not enter Play Mode or attach. See [room-selection record](evidence/xrsim-room-selection-smoke-2026-12-01.txt) and E06–E08. | **Room-selection smoke only.** No Compass render, hand/controller input, virtual walking, per-room UI screenshots, or video was captured. |
| Android XR glasses AVD (`XR_Glasses`) | Android XR API 34 preview image, `Android_XR_SDK_built_for_arm64`; installed Aura APK SHA-256 `310e44cf5d2a3a0fb4489ca75ddf0674830ffbbd7feb3bee2f05f7676e544d96`, 53,556,244 bytes. | Package installed and `UnityPlayerGameActivity` launched. Compass rendered behind Android XR’s “Switch to hands or controllers to continue” gate. Tapping **Go to Settings** left the gate in place. Screenshots E04–E05. | **Install/launch smoke only.** No app button input or scene navigation. This generic XR glasses AVD is not physical XREAL hardware. Google’s documentation says the Android XR Emulator does not support Unity/OpenXR apps, even though Unity/OpenXR can target Android XR devices. |
| Android XR headset AVD | `emulator -list-avds` showed `XR_Glasses` plus phone AVDs; no XR headset AVD was installed. | No Google XR headset AVD environment could be selected or walked. | **Unavailable in this setup.** The Meta XR Simulator room list is a separate runtime and is not the Android XR environment catalogue. |

Google’s Android XR guidance describes headset and wired-glasses AVD profiles. Its built-in Android XR spatial-environment guidance is for app-provided `.gltf`/`.glb` environments, and the current preview does not provide teleportation/interactivity as a generic room-walk simulator. Meta XR Simulator separately supplies the nine built-in synthetic rooms listed in the evidence record. Sources: [Android XR AVD profiles](https://developer.android.com/develop/xr/jetpack-xr-sdk/run/create-avds/xr-headsets-glasses), [Android XR OpenXR support and emulator limits](https://developer.android.com/develop/xr/openxr), [Android XR spatial environments](https://developer.android.com/design/ui/xr/guides/environments), and [Meta XR Simulator built-in test rooms](https://developers.meta.com/vr/documentation/unity/xrsim-heroscenes).

The requested virtual-tester walk-through videos were **not produced**: there was no Compass app connected to the Meta simulator, and the Android XR glasses AVD is not a supported Unity/OpenXR XR runtime. Creating a video from room thumbnails or the system gate would misrepresent it as an app walk-through.

## Initial run fixtures and build identity — 2026-11-30

| Fixture | Build / runtime | Evidence | Run result |
| --- | --- | --- | --- |
| Physical Quest 3 | Release APK, package `com.companionintelligence.compass.unity`, Unity `6000.6.10f1`, Meta OpenXR; SHA-256 `b9c0b3f6aef004cfc7b1e8ef1afd8e32e7194a4655feac16aad0453fd4752b61` | `E01`; Unity log showed focused Compass activity and no Compass exception | **Pass:** launch and home panel render. **Partial:** no tracked hand/controller, so panel anchoring and button input were not exercised. |
| Quest 3 development build | APK built with XR Operator bundled; SHA-256 `e8a0458fb12f3c74d7114994b56c6dec2b15062ab6b3c6a93c9c2d297d506713` | The original build-record and APK paths are no longer present in the current workspace. | **Pass at the time:** build succeeded with zero errors. This APK was not used in the simulator Play Mode run. |
| Meta XR Simulator | Meta Quest 3 profile, IPD 60 mm, 72 Hz; OpenXR session reached `FOCUSED`; initial runtime status read about 62 FPS average | `E03`; [selected Unity log evidence](evidence/quest3-simulator-editor-log-extract.txt) | **Fail:** OpenXR attached, but the app output was flat dark teal with no UI. The Editor device identity selected the desktop rig, so Quest-specific UI/hand flows could not be exercised; the blank output cause is unresolved. The log also contains `XR_ERROR_PATH_UNSUPPORTED` for interaction-profile bindings. |
| Android XR glasses AVD | Aura APK, SHA-256 `fc5c54e1000869f96250dd1e0d4bb70dc48c66d5797ec074aaf27baf5b3caa93`; AVD profile `XR_Glasses`, model `Android_XR_SDK_built_for_arm64` | `E02` and Android XR / Unity logs | **Partial:** launch and render pass; system input gate blocks app input. This is not the Quest 3 simulator or a physical XREAL device. |

## User story coverage

Status vocabulary: **Observed** means this run has screenshot or log evidence; **Partial** means only part of the story was visible; **Blocked** means the needed simulator/input/backend precondition was unavailable; **Not run** means behavior was not exercised; **Not implemented** means the current UI shows a deliberate placeholder.

| ID | User story | Acceptance criteria | Run status / evidence |
| --- | --- | --- | --- |
| US-01 | As a user opening Compass, I want a home panel that tells me whether position, north, and nearby places are ready, so I know what to do next. | Home status is visible; missing position/north explains the next action; place-source attribution is shown. | **Partial — E01:** panel and missing-north guidance are visible. Source status reports 30 labels, but small body text is hard to read. |
| US-02 | As a headset user without GPS, I want to set or recover my position, so the map can place nearby points. | Explain headset location limits; support launch position, nearby-place selection, manual nudges, and paired phone trail when configured. | **Not run:** Quest Play Mode reached focus, but no Compass UI rendered, so the position flow could not be exercised. |
| US-03 | As a user without a usable compass heading, I want to aim at the sun and calibrate north. | Show reticle and safe aiming instruction; Set commits aim; Cancel returns home. | **Not run:** no input session. |
| US-04 | As a user, I want to aim at a visible known place, so labels and bearings align with the physical world. | Pick a loaded place, highlight it, aim at the place itself, Set or Cancel. | **Not run:** no input session. |
| US-05 | As a user who knows my orientation, I want a quick “I face north” fallback. | The choice creates a coarse heading and returns home with its uncertainty reflected. | **Not run:** no input session. |
| US-06 | As a user, I want N, E, S, and W floating in the air, so direction is readable without opening the panel. | Cardinal markers appear only after position and north are calibrated; colors and labels remain distinct; depth controls move them. | **Not observed:** physical Quest capture has no calibrated north, so markers are hidden. Quest simulator output rendered no Compass UI. |
| US-07 | As a user, I want nearby places and memories around me, so I can orient and choose a destination. | Nearby labels render, selected labels highlight, source attribution is present, and empty/error states explain what happened. | **Partial — E01/logs:** source reports labels; Wikipedia returned places. Overpass timed out or returned HTTP 502 in the run. Individual labels were not tested. |
| US-08 | As a user, I want to refresh nearby places, so I can retry transient source failures. | Refresh restarts the place feed and leaves the panel responsive while sources load or fail. | **Not run:** no input session. |
| US-09 | As a user, I want to choose a nearby destination, so Compass can point me toward it. | Picker lists the nearest loaded places with distance; selecting one highlights its label and starts guidance. | **Not run:** no input session. |
| US-10 | As a user navigating, I want distance, bearing, and a left/right/ahead cue, so I can turn toward the target. | Bearing updates from current position; turn cue uses calibrated viewer heading; waypoint follows the target bearing. | **Not run:** no input session. Navigation is direct-line only; it does not route on roads or avoid obstacles. |
| US-11 | As a user, I want to change or stop my destination, so I can recover from a wrong selection. | Choose destination returns to the nearest-place list; Stop navigation clears target highlight/waypoint and returns home. | **Not run:** no input session. |
| US-12 | As a user with an uncertain position, I want a minimap with a crosshair and N/E/S/W movement arrows, so I can refine the location. | Position screen shows address row, map grid, crosshair, four directional buttons, and a stated movement step. | **Not run:** UI is present in source; no screenshot or button input was captured. |
| US-13 | As a user, I want to search an address, so I can place myself without GPS. | Address resolves to coordinates and updates the current manual position, with a clear not-found state. | **Not implemented:** Find currently displays “Address lookup will be available when the Companion GIS proxy is connected.” |
| US-14 | As a user, I want to move the map position north/east/south/west, so I can correct a rough fix. | Each arrow nudges by the displayed step; attempting to move without a fix asks the user to set a position first. | **Not run:** handlers are present; no UI interaction evidence. |
| US-15 | As a user, I want to bring the cardinal ring closer or farther, so the floating markers fit my viewing space. | Closer/farther changes ring radius in 0.5 m steps, clamped to 2.5–8.0 m; displayed depth matches. | **Not run:** code sets 4.2 m initially and updates depth; no visual comparison captured. |
| US-16 | As a user, I want the panel in front of my left hand, so I can reach it naturally. | Tracked left-hand panel anchor is used when available; fallback is readable and reachable when the hand is lost or unavailable. | **Partial — E01:** front-of-view panel is visible. The Quest log reported `NoHand SEARCHING` and controllers inactive; hand placement itself was not verified. |
| US-17 | As a user, I want the app to recover after I recenter the headset, so the direction cue does not silently drift. | Recenter invalidates north, preserves position when appropriate, and prompts recalibration. | **Not run:** handler is present; no recenter event was injected. |
| US-18 | As a user, I want to sign in to my Companion Intelligence account, so Compass can access my account-backed services. | System browser authorization uses OAuth authorization code + PKCE, validates state, handles callback/cancel/timeout, keeps access token session-only, and supports sign out; code/QR login is available or clearly identified as unavailable. | **Blocked:** the `companion-compass` client is present only in the dirty local CI Portal source; deployment and live sign-in were not verified. Source inspection also shows `PortalAccount.AccessToken` is not passed to Unity's `MemoryConnection`, which is separately created from a Memory URL/API key and has an unused direct credential sign-in method. No device-code or QR login UI is present. |
| US-19 | As a user, I want actions and selected places to have clear icons, colors, and highlight feedback, so I can scan and confirm interactions in XR. | Icons match actions; idle, hover, pressed, and selected states remain distinct and readable; color is not the only feedback cue. | **Partial — E01:** idle action icons and colors are visible. Hover/press/selection highlights were not exercised because simulator UI was blank and physical Quest input was unavailable. |

## Screen and flow test matrix

| Flow | Steps / screen sequence | Expected UX | Actual outcome | Status |
| --- | --- | --- | --- | --- |
| F-01 Launch and home | Launch Compass → Home | Branded panel, status, source attribution, six headset actions; no overlapping controls. | Physical Quest rendered Home in both eyes. Six actions are separated into two columns; no overlap is visible in E01. Status/body copy is small. Meta XR Simulator attached but produced no UI in E03. | **Partial: physical Home pass; simulator render fail** |
| F-02 Hand panel placement | Launch with left hand tracked → move hand → lose/reacquire hand | Panel remains in front of left palm; on hand loss it falls back to view and reattaches smoothly. | Physical Quest reported `NoHand SEARCHING`. Simulator input was briefly synced to `hand` on both sides, but Compass ran the Editor/Desktop rig and rendered no panel. | **Blocked** |
| F-03 Aim at sun | Home → Aim at the sun → align sun in ring → Set or Cancel | Reticle appears; safety instruction visible; Set updates north and reveals N/E/S/W; Cancel returns Home without revealing uncalibrated markers. | Not exercised. | **Not run** |
| F-04 Aim at place | Home → Aim at a place → select visible place → aim → Set or Cancel | Selected label highlights; reticle prompts aiming at the place, not its label; north updates on Set. | Not exercised. | **Not run** |
| F-05 Coarse north | Home → Aim at a place → I face north | Coarse north is set, uncertainty is communicated, and the cardinal markers become visible. | Not exercised. | **Not run** |
| F-06 Nearby places | Home → wait for sources or Refresh → tap a world label | Loading/failure state remains legible; labels respond and highlight. | Physical Quest status reported 30 labels. In the Editor simulator run, Wikipedia returned 50 places, OpenStreetMap infrastructure/buildings returned HTTP 502, nature timed out, and the feed logged 0 labels. No label tap tested. | **Partial; simulator feed degraded** |
| F-07 Navigation picker | Home → Navigate → choose one of nearest 12 places | List rows show place and distance; selecting starts navigation. Empty state explains missing position/data. | Not exercised in simulator or headset. | **Not run** |
| F-08 Active navigation | Choose destination → turn viewer → update position | Distance and compass bearing are visible; cue changes among Ahead/Behind/Turn left/Turn right; waypoint card follows bearing. | Not exercised. | **Not run** |
| F-09 Change / stop destination | Active navigation → Choose destination or Stop navigation | Destination can be replaced; Stop removes waypoint/highlight and restores Home. | Not exercised. | **Not run** |
| F-10 Position and minimap | Home → Position | Address field, Find, map grid, center crosshair, N/E/S/W arrow buttons, and movement/depth values do not overlap. | UI structure is present in source. No screenshot was captured; layout remains unverified on device. | **Not run** |
| F-11 Address search | Position → enter address → Find | Resolved result updates position; invalid result is explained. | Current implementation displays the GIS proxy placeholder. | **Not implemented** |
| F-12 Manual movement | Position → North/East/South/West arrows | Position nudges by displayed increment; missing-fix state is clear. | Not exercised. | **Not run** |
| F-13 Cardinal depth | Position → Depth closer → Depth farther | N/E/S/W ring changes in 0.5 m steps and remains within the 2.5–8 m range. | Not exercised. | **Not run** |
| F-14 Account entry | Home → Account → Sign in → browser callback / cancel / timeout → Sign out | Account state and errors are clear; callback state is checked; access token is not persisted; a successful Portal session authorizes Memory queries. | Not exercised. Portal client registration is only a local dirty source change; Portal token → MemoryConnection hand-off is not present in the inspected call graph. | **Blocked** |
| F-15 Refresh and source failures | Home → Refresh → run with Wikipedia/Overpass unavailable | Panel stays usable and reports source states without exposing private coordinates. | Source failures were seen in logs; Refresh button itself was not pressed. | **Partial** |
| F-16 Recentering | Recenter headset during a placed session | North is invalidated and user is prompted to recalibrate. | Not exercised. | **Not run** |
| F-17 Android XR input gate | Launch Aura build on XR_Glasses AVD → continue / Go to Settings | App input becomes available through configured hand/controller mode. | App renders, but Android XR shows a system gate asking to switch to hands or controllers. Go to Settings did not open the input settings page in this AVD session. | **Blocked at system input** |
| F-18 Action icons and highlight feedback | Home → hover/pinch each action; select and release a place label | Icons and colors distinguish idle/hover/pressed/selected states, selection confirms the target, and cancel restores the prior state. | Idle action icons/colors are visible in E01. No hover, pinch, selected-place, or release state was exercised; simulator output was blank. | **Not run for interaction states** |

## Initial device-specific results — 2026-11-30

| Device | Launch/render | UI input | Hand/panel | AR content | Verdict |
| --- | --- | --- | --- | --- | --- |
| Physical Quest 3 | Compass foregrounded; home panel visible in left/right eye capture; no Compass exception observed. | No click flow executed in this run. | Controller status inactive and `NoHand SEARCHING`; panel uses front fallback. | Home status visible; cardinal markers absent because north was not calibrated. | **Home smoke pass; interaction coverage incomplete.** |
| Meta XR Simulator, Quest 3 profile | Play Mode attached; Meta Quest 3, 72 Hz; OpenXR session `FOCUSED`; compositor capture is blank dark teal. Unity logs identify `Unity Editor` device traits and `(None, Screen)` rig. | No visible Compass surface to target; synced input was briefly set to hand and restored to controller. No app hand pose or UI response was verified. | Editor rig, no hand anchor. | No labels or cardinal markers in output. The Editor feed logged 0 labels after OpenStreetMap errors/timeouts. `xrSuggestInteractionProfileBindings` returned `XR_ERROR_PATH_UNSUPPORTED`. | **Render failed; Quest-specific UI flows blocked.** |
| Android XR AVD, XR_Glasses profile | Aura build starts and renders behind system input gate. | App controls blocked by system gate. | No AVD hand input observed; emulator settings launch failed. | Compass status and panel render behind gate. | **Render smoke pass; input blocked.** |

## Visual and interaction review

| Area | Observation | Follow-up |
| --- | --- | --- |
| Home layout | Two-column action grid is visibly separated on Quest; no home-button collision appears in E01. | Verify every screen at normal head distance, especially Navigation Picker and Position where list and controls switch visibility. |
| Typography | Body/status copy is tiny relative to the panel in E01; perspective and lens view make the status difficult to scan. | Increase handheld status/body type and check line wrapping/height before adjusting world panel size. |
| Color and icons | Dark teal frame, cyan accents, and per-action idle icons are visible in E01; selected/highlight state was not captured. | Check color/contrast in passthrough and on both eye captures; verify selected/highlight state rather than only idle colors. |
| Hand anchor | Screenshot proves a view fallback, not the requested left-hand anchor. | Run with left hand tracked, move wrist through near/far and lateral poses, then test brief tracking loss and reacquisition. |
| N/E/S/W | Hidden when the registration estimate lacks calibrated north; this avoids presenting untrusted direction. | After calibration, verify all four labels float 10% higher as requested, remain readable from both eyes, and change depth with controls. |
| Address input | Field and Find button are present. | Wire the field to the Companion GIS proxy before calling address search complete. |
| Account screen | PKCE/browser/deep-link implementation exists, but external account flow is not device-verified. Unity's Memory GraphQL connection is not wired to the PortalAccount token. | Deploy/register the `companion-compass` client in CI Portal, define the Portal-token-to-Memory API audience contract, connect the token to the Memory client, then test authorize, callback, wrong state, cancel, timeout, query, and sign out on a non-production account. |

## Screenshot register

| ID | File | Capture | What it proves | What it does not prove |
| --- | --- | --- | --- | --- |
| E01 | [`quest3-physical-home-stereo.png`](screenshots/quest3-physical-home-stereo.png) | Physical Quest 3, release build; resized stereo capture from 4128×2208 original | Home panel rendered in both eyes; visible six-action grid; no apparent overlap; source/status copy is present. | Not a Quest emulator screenshot; no hand tracking, button clicks, navigation, minimap, or calibrated cardinal markers. |
| E02 | [`androidxr-glasses-home-input-gate.png`](screenshots/androidxr-glasses-home-input-gate.png) | Android XR `XR_Glasses` AVD, Aura build, 1200×1200 | Compass renders behind Android XR’s hand/controller compatibility gate. | Not Quest 3 or XREAL hardware; cannot show successful input or screen flows. |
| E03 | [`quest3-simulator-output-blank.jpg`](screenshots/quest3-simulator-output-blank.jpg) | Meta XR Simulator, Meta Quest 3 profile, focused Unity Editor Play Mode session; left-eye compositor image, 840×880 | OpenXR session reached focus, but the actual compositor output contained only the dark-teal clear color and no Compass UI. | Does not demonstrate Quest rig, hand anchoring, buttons, or any app screen. Unity logs show Editor/Desktop traits. |
| E04 | [`androidxr-glasses-launch-gate-2026-12-01.png`](screenshots/androidxr-glasses-launch-gate-2026-12-01.png) | Current Aura APK on Android XR `XR_Glasses` AVD, 1200×1200 | APK launches and renders behind the XR input gate. | Does not prove usable input, XREAL hardware compatibility, or immersive Unity/OpenXR support in this emulator. |
| E05 | [`androidxr-glasses-settings-action-2026-12-01.png`](screenshots/androidxr-glasses-settings-action-2026-12-01.png) | Same AVD after tapping **Go to Settings** | The system gate remained visible; no app screen became interactive. | Does not prove the Android settings flow or Compass controls. |
| E06 | [`meta-xr-simulator-awaiting-app-2026-12-01-w896.png`](screenshots/meta-xr-simulator-awaiting-app-2026-12-01-w896.png) | Meta XR Simulator desktop window | Simulator is enabled and waiting for an application. | Does not show Compass running. |
| E07 | [`meta-xr-simulator-room-picker-top-2026-12-01-w896.png`](screenshots/meta-xr-simulator-room-picker-top-2026-12-01-w896.png) | Meta XR Simulator synthetic-environment picker | Shows the first group of built-in room choices. | Room previews are not screenshots of Compass in those rooms. |
| E08 | [`meta-xr-simulator-room-picker-bottom-2026-12-01-w896.png`](screenshots/meta-xr-simulator-room-picker-bottom-2026-12-01-w896.png) | Same picker, lower portion | Shows the remaining room choices; together E07–E08 expose all nine names. | Does not show the app, spatial tracking, or a virtual walk. |

### Screenshot previews

**E01 — physical Quest 3 home**

![Physical Quest 3 home panel in both eyes](screenshots/quest3-physical-home-stereo.png)

**E02 — Android XR glasses input gate**

![Android XR app blocked by the system hand/controller gate](screenshots/androidxr-glasses-home-input-gate.png)

**E03 — Meta XR Simulator compositor output**

![Quest simulator compositor output with no Compass UI rendered](screenshots/quest3-simulator-output-blank.jpg)

**E04 — Android XR `XR_Glasses` launch gate**

![Aura build launched behind the Android XR input gate](screenshots/androidxr-glasses-launch-gate-2026-12-01.png)

**E07–E08 — Meta XR Simulator room picker**

![Top portion of the Meta XR Simulator room picker](screenshots/meta-xr-simulator-room-picker-top-2026-12-01-w896.png)

![Bottom portion of the Meta XR Simulator room picker](screenshots/meta-xr-simulator-room-picker-bottom-2026-12-01-w896.png)

## Recommended iteration and retest order

| Priority | Work | Retest and exit criteria |
| --- | --- | --- |
| P0 | Add a test-only way for Unity Editor Play Mode to build Quest `DeviceTraits` and the headset rig when Meta XR Simulator is active; investigate the blank compositor output and `XR_ERROR_PATH_UNSUPPORTED`. | Quest profile renders the Compass Home screen through OpenXR, with a screenshot and a clean runtime/Unity log. |
| P0 | Exercise left-hand UI anchor and actual hand/controller clicks after the Quest rig renders. | Panel visibly follows left palm; button ray/pinch selects every action once; tracking loss/reacquisition does not strand the panel. |
| P1 | Improve handheld text scale and spacing based on E01. | Home, position, picker, and navigation copy readable without leaning; no truncation or overlap at normal viewing distance. |
| P1 | Capture screenshots for F-03 through F-18 after input is connected. | One named screenshot for each screen state, plus a result row and log excerpt for each transition. |
| P1 | Complete GIS address proxy integration. | Valid address resolves; unknown address/error/network timeout have clear states; successful result updates the minimap position. |
| P1 | Enable and verify the CI Portal Companion Compass PKCE client. | Full sign-in, bad-state rejection, cancel, timeout, return deep link, session-only token, and sign-out all pass on a test account. |
| P2 | Retest data source degradation and geographic calibration. | Wikipedia and OpenStreetMap success/timeout states remain legible; north and position uncertainty are clearly communicated; recenter forces re-aim. |

## Reproduction notes

1. In Meta XR Simulator, enable the runtime and select the Meta Quest 3 profile.
2. Open `Assets/Apps/Compass/Scenes/Compass.unity` in Unity 6000.6.10f1 and enter Play Mode. Confirm both that the OpenXR session reaches `FOCUSED` and that the app renders a visible panel; session focus alone did not prove UI rendering in this run.
3. Check the Unity log for `[CompanionRig] Built the ... rig` and `[Compass] Started on ...`. This run reported the Editor/Desktop rig, which cannot validate the headset-specific UI path.
4. Use the development Quest APK only when testing XR Operator on the physical Quest; it is a separate path from Meta XR Simulator.
5. For every flow, record: device/profile, build SHA, initial state, action sequence, expected state, observed state, screenshot ID, and any Unity/OpenXR error.
6. Do not mark a flow passed from source inspection alone. Re-run address and account stories after their service dependencies are available.

## References

- [Meta XR Simulator: getting started](https://developers.meta.com/vr/documentation/unity/xrsim-getting-started/)
- [Meta XR Simulator: built-in test rooms](https://developers.meta.com/vr/documentation/unity/xrsim-heroscenes)
- [Android XR emulator: XR headsets and glasses](https://developer.android.com/develop/xr/jetpack-xr-sdk/run/emulator/xr-headsets-glasses)
- [Android XR OpenXR support and emulator limits](https://developer.android.com/develop/xr/openxr)
- [Android XR spatial environments](https://developer.android.com/design/ui/xr/guides/environments)
- [Companion Compass AR navigation adaptation notes](../../../Assets/Apps/Compass/README.md)
- [Cross-app data, API, and UX flow audit](COMPASS-CROSS-APP-DATA-AND-FLOW-AUDIT-2026-12-01.md)
- [ARKit-CoreLocation reference](https://github.com/AndrewHartAR/ARKit-CoreLocation)
