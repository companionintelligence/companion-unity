# Quest 3 UI tests

How the Scan app's panel is tested against the headset's real input path, in the Editor and on a Quest 3, with
Meta's agent tools (`metavr`, Meta XR Operator, Tapedeck).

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
