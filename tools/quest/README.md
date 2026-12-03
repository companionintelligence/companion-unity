# Quest 3 UI tests

How the apps' panels are tested against the headset's real input path, in the Editor (play-mode rigs and Meta XR
Simulator) and on a Quest 3, with Meta's agent tools (`metavr`, Meta XR Operator, Tapedeck). The rules these tests keep
finding broken are in the core package's README, under "World-space UI".

## What the app writes

On headsets `CompanionRig` adds `XrInputDiagnostics`, which writes `[xr-input]` lines to the device log:

| Line | Meaning |
| --- | --- |
| `start: OpenXR runtime …` | Runtime name and version, the Input System's background behaviour, focus at start. |
| `device added: <layout> [RightHand] …` | A device Unity OpenXR created: `OculusTouchController`, `QuestTouchPlusController`, `HandInteraction`. |
| `right hand follows <layout>` | `HandDeviceSelector` moved that hand's ray to this tracked device (or to "any device" when none is tracked). |
| `state: focused=yes \| Right Hand: QuestTouchPlusController (pose from …) tracking=3 at … aim … over Start select=up` | Each hand's device, pose source, tracking (3 = position and rotation), ray pose, the UI element under the ray, select. Written when it changes, and every 5 s for the first 90 s. |
| `click <path> by <ray>` | A UI click, with the element's path and what made it: `Right Hand` (that hand's ray) or `Right Poke` (its touch). |
| `… ; poke controller at x,y,z touching UI outline=off tip=on` | Each hand's touch point in the state line: what it follows (`handjoint`, `handprofile`, `controller`, or `off`, also `(holds the panel)`), `touching UI` or `pressing` while it is on a panel, and whether the hand's outline (`outline=on`) or its controller's touch point (`tip=on`) is drawn. |
| `panel shown on the left hand` / `panel hidden by the right hand` | A grip, the left menu button or the palm-up pinch showed, moved or hid the hand panel. The state line also names where the panel is (`panel onhand (left)`, `infront`, `parked`, `hidden`, `held` while a ray is on it) and how many pulses were sent (`haptics=`). |
| `render: eye texture 2100x2200, scale 1.25, MSAA 4x, display scale 1.25, render target … 72 Hz` | The eye buffers about 3 s after start: what the build's render scale and MSAA came to on the headset. |
| `wiring: …` (warning) | The UI is wired wrong: not exactly one EventSystem, no XR UI module, or a ray the module does not know. |
| `focus lost` | The session lost focus; an unfocused XR session gets no hand or controller input. |

Stream them while the app runs: `adb logcat -v time -s Unity:V`. Horizon OS logs so much that the device's buffer
keeps only seconds of history, so `metavr log` after the fact usually misses the start-up lines; the runner streams the
log to `unity.log` for the whole run.

## Editor tests (no headset)

`Companion.Core.Tests.PlayMode` (`QuestRigUiInputTests`) and `Companion.Apps.Scan.Tests.PlayMode`
(`ScanPanelQuestInputTests`) build the Quest rig through its own `Awake`, add the Input System devices a Quest 3 build
gets from Unity OpenXR (Oculus Touch, Meta Quest Touch Plus, Hand Interaction, registered with OpenXR's own layout
registration), aim the ray with the pointer pose and press the trigger or pinch. The Scan test loads `Scan.unity` as on
a Quest and presses Settings and Back. `QuestInputDriver` is the reusable part.

```
unity test . --mode PlayMode --filter "QuestRigUiInputTests|ScanPanelQuestInputTests"
```

## On the headset: `quest-ui-test.ps1`

Needs `metavr` and a Quest 3 on USB in developer mode. Results go to `build/device-tests/<mode>-<time>/` (git ignores
`build/`): `summary.md`, `results.json`, `run.log` (every metavr call), `unity.log`, `xr-input*.log`, screenshots.
Keep result folders local: screenshots show the room (and anyone in it) through passthrough, and the Settings panel
shows the Scan server's address.

Verified on a Quest 3 (Horizon OS 2.10, 2026-11-29): `drive` pressed Settings and Back through Meta XR Operator with no
one wearing the headset; each press showed up as an `[xr-input] click` line.

| Mode | What it does | Needs |
| --- | --- | --- |
| `observe` | Launches the app and records the `[xr-input]` trace while a person presses buttons with controllers and hands; reports devices, tracking, whether the ray was ever over the panel, and the clicks. | Any build |
| `drive` | Presses buttons with no one wearing the headset. First the hand panel: the other hand's controller is held in front of the head (its grip pose), `Companion_Panel` must report the panel on that hand, and two squeezes of its grip (XR Operator's `Grip` input, or the tool's `toggle` when XR Operator does not take that component) must hide it and show it again; the eye buffers' render scale must be at least 1.2. Then `Companion_Buttons` gives each button's OpenXR position and an aiming pose, `openxr_set_controller_pose` and `openxr_set_controller_input` move the controller and pull the trigger, and the `[xr-input] click` lines confirm the press. | A development build (Meta XR Core SDK with the XR Operator layer) and `-SetupDevice` |
| `record` / `replay` | Tapedeck records a person's OpenXR input (head, controllers, hands) into a `.vrs` file, then replays it into a fresh launch and checks the same clicks happen. | An APK with the Tapedeck layer: `metavr tapedeck bundle-apk --in <apk> --out <apk>` |

```
pwsh tools/quest/quest-ui-test.ps1 -Mode observe -Seconds 60
pwsh tools/quest/quest-ui-test.ps1 -Mode drive -Apk <dev apk> -SetupDevice -Press Settings,Back
pwsh tools/quest/quest-ui-test.ps1 -Mode drive -NoLaunch -Touch -Press Settings,Back
pwsh tools/quest/quest-ui-test.ps1 -Mode drive -NoLaunch -Both -PageShots -Press Settings,Back,Start,Not now
pwsh tools/quest/quest-ui-test.ps1 -UndoSetup
```

Pressing Start opens the consent page (with its Not now button) only when a Scan server is set: build with
`-ScanServerUrl`, or type the address in Settings first. No Scan server address is committed.

**Touch.** With `-Touch` (or `-Both`, ray first, then touch), `drive` presses each button by touching it: `Companion_Buttons`
gives each button a `pokeRight`/`pokeLeft` path (the controller's aim pose with its tip 5 cm in front of the button's
face, and 1 cm through it), and the runner moves the simulated controller along it in six steps and back, as a
fingertip would. The click line must say `by Right Poke`. After the presses it saves `Companion_Hands` (each hand:
tracked, outline or tip drawn, what its touch point follows, touching or pressing) to `hands.json`. XR Operator drives
controllers here; a real hand's touch and its outline need someone wearing the headset (`observe`).

Device changes are opt-in. `-SetupDevice` keeps the headset awake off the face (`prox_close`) and turns on XR
Operator's experimental tools (`debug.oculus.experimentalEnabled`); none of it survives a reboot, and `-UndoSetup`
reverses it. It leaves Meta's `debug.meta_xr_operator.request_capture_permission` off on purpose: with it on, a
screen-share dialog appears at app start, takes the session's focus (no input reaches the app) and holds later launches
("Launch is blocked because: a Reprojected OS dialog is currently showing") until someone in the headset answers it.
The Guardian boundary prompt does the same after the headset has been moved; clear it in the headset. `-GrantPermissions` grants the app's runtime permissions at install,
so no permission dialog takes focus during a run.

A Tapedeck APK is re-signed with metavr's own key, so it cannot install over a build signed with Unity's debug key:
uninstalling first deletes the app's data on the headset.

## In Meta XR Simulator (no headset)

The Editor's Play mode runs an app against Meta XR Simulator, and Meta XR Operator inside the Editor answers on
`http://127.0.0.1:8720/mcp` with the same tools as a headset build (below). It is the fastest check of a UI change, and
it found the 2026-12-01 Compass bugs (far labels out of the rays' reach, the panel blocking pins, overlapping cards, the
status band cutting the credit, a recentre message at every launch).

The set-up changes project files that must never be committed, so make it in a scratch worktree:

1. Add the Meta XR Core SDK the Quest development build uses (`BuildMatrix.MetaXrCoreSdk`, `com.meta.xr.sdk.core`), so
   `Companion.Core.XrOperator` compiles.
2. In XR Plug-in Management, turn on OpenXR for Standalone with the Meta XR and API Layers features, and register the XR
   Operator layer (Meta's Project Setup Tool does both). If the first Play fails with
   `xrCreateInstance: XR_ERROR_API_LAYER_NOT_PRESENT`, copy the layer's JSON and DLL from the SDK into
   `Assets/XR/APILayers~/WindowsLayers/x64`.
3. Start the simulator's frontend (`metavr xrsim app launch`). To change rooms, run `metavr xrsim env set --id <room>`,
   then quit and launch the frontend again.
4. Start the Editor with the simulator as the OpenXR runtime of that process only: set `XR_RUNTIME_JSON`,
   `XR_SELECTED_RUNTIME_JSON` and `OTHER_XR_RUNTIME_JSON` to the simulator's `meta_openxr_simulator.json` in the Editor's
   environment. Unity OpenXR's Play mode runtime selector rewrites `XR_RUNTIME_JSON`, hence the other two. The system's
   active OpenXR runtime stays as it is.
5. Give launch options as environment variables of the Editor, for example `COMPANION_COMPASS_POSITION=37.8029,-122.4484,20`
   or `COMPANION_MEMORY_URL`, and enter Play mode.

Drive it as on a headset: `Companion_Buttons` gives each button's aiming pose, `openxr_set_controller_pose` and
`openxr_set_controller_input` press it, `openxr_capture_composited_image` takes the picture, and the `[xr-input] click`
line confirms each press. A label in the world is pressed the same way, by aiming at its card.

The simulator has limits:
- It gives the app no camera images, planes or volumes.
- Its hand source draws XR Operator's synthetic hands, but it has no system keyboard (`TouchScreenKeyboard.isSupported` is
  false in the Editor), so apps fall back to their test hooks or say so.
- Version 207.1 has no MP4 recorder (`metavr xrsim record` refuses); capture frames instead.

Captures show only the simulator's synthetic rooms.

## The AI Tools panel and port 8720

Meta XR SDK > AI Tools > XR Operator > **Set up headset** does four things on the device:
- forwards this computer's port 8720 to it (`adb forward tcp:8720 tcp:8720`);
- sets `debug.oculus.experimentalEnabled`;
- sets `debug.meta_xr_operator.request_capture_permission`;
- turns the proximity sensor off (`prox_close`).

**While an Editor on this computer is in Play mode with XR Operator active, that Editor already listens on 8720.** The
forward then fails with "adb forward tcp:8720 exited 1", although the panel shows XR Operator as activated and the
Editor's own tools answer. Either of these fixes it:
- Stop Play mode, then set up the headset.
- Forward another port, `adb -s <serial> forward tcp:8721 tcp:8720`, and point the client at
  `http://127.0.0.1:8721/mcp`. The panel and `metavr xroperator` keep using 8720, so they reach the Editor.

A development build must be running on the headset for its end of the forward to answer.

**Undo setup** (or `quest-ui-test.ps1 -UndoSetup`) turns the sensor back on and clears the properties. None of the
settings survive a reboot. If Unity's Android preference to kill the adb server on exit is on, quitting any Editor drops
every forward.

Meta's in-Editor AI features (the AI Agent Bridge behind the Device Readiness check and the Immersive Debugger
assistant) start Claude Code with its permission prompts turned off (`--dangerously-skip-permissions`). Prefer an
ordinary agent session that calls XR Operator, through `metavr` or any MCP client.

## Meta XR Operator in development builds

`Companion.Core.XrOperator` compiles only when the Meta XR Core SDK is installed, which only a Quest development build
does. It registers Meta's Unity scene tools (`unity_find_canvases`, `unity_find_interactables`, `unity_get_world_pose`,
`convert_unity_position_to_openxr` and the rest), which the SDK otherwise registers from `OVRManager` (this rig has
none), plus `Companion_InputState` (the `[xr-input]` state line), `Companion_Buttons` (each button's label, icon, whether
it can be pressed, its OpenXR position, an aiming pose for each hand and a touch path for each hand), `Companion_Panel`
(the hand panel: shown, hand, placement, held, toggles, its distance from the eyes and how far beyond the hand it sits,
and the render settings; `{"toggle":"left"}` does what the left grip does) and `Companion_Hands` (each hand's tracking,
outline, touch point and touch state). List what a running build offers with
`metavr xroperator detect`, and call one with `metavr xroperator call <tool> --args '<json>'`.
