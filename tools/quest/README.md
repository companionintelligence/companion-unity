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

**Screenshots** come straight from the display to this PC (`adb exec-out screencap -p`), both eyes side by side, and
leave nothing on the headset. Do not take them with `metavr capture screenshot`: that saves a picture in the headset's
gallery (`/sdcard/Oculus/Screenshots`), as its capture button does, and while photo and video sync is on (Settings >
Camera), Horizon OS uploads the gallery to the Meta account signed in there. The runner used that command until
2026-12-30. If you ran it before then, look through the gallery in the Meta Horizon app and delete what should not be
there.

Verified on a Quest 3 (Horizon OS 2.10, 2026-11-29): `drive` pressed Settings and Back through Meta XR Operator with no
one wearing the headset; each press showed up as an `[xr-input] click` line.

| Mode | What it does | Needs |
| --- | --- | --- |
| `observe` | Launches the app and records the `[xr-input]` trace while a person presses buttons with controllers and hands; reports devices, tracking, whether the ray was ever over the panel, and the clicks. | Any build |
| `drive` | Presses buttons with no one wearing the headset. First the hand panel: the other hand's controller is held in front of the head (its grip pose), `Companion_Panel` must report the panel on that hand, and two squeezes of its grip (XR Operator's `Grip` input, or the tool's `toggle` when XR Operator does not take that component) must hide it and show it again; the eye buffers' render scale must be at least 1.2. Then `Companion_Buttons` gives each button's OpenXR position and an aiming pose, `openxr_set_controller_pose` and `openxr_set_controller_input` move the controller and pull the trigger, and the `[xr-input] click` lines confirm the press. | A development build (Meta XR Core SDK with the XR Operator layer) and `-SetupDevice` |
| `record` / `replay` | Tapedeck records a person's OpenXR input (head, controllers, hands) into a `.vrs` file, then replays it into a fresh launch and checks the same clicks happen. | An APK with the Tapedeck layer: `metavr tapedeck bundle-apk --in <apk> --out <apk>` |

It runs in Windows PowerShell 5.1, which every Windows PC has, and in PowerShell 7 (`pwsh`):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -Mode observe -Seconds 60
powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -Mode drive -Apk <dev apk> -SetupDevice -Press "Settings,Back"
powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -Mode drive -NoLaunch -Touch -Press "Settings,Back"
powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -Mode drive -NoLaunch -Both -PageShots -Press "Settings,Back,Start,Not now"
powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -UndoSetup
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

On a Mac (Apple silicon) step 2 differs, and a shell can drive the whole run: see
[On macOS](#on-macos-apple-silicon-with-the-unity-cli), after the limits below.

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
- It gives the app no camera images. It does describe a room (planes, volumes, a mesh), but Unity's Meta provider reads
  none of it as it is. On macOS, "Reading the simulator's room" below makes it read all of it (not tried on Windows).
- Its hand source draws XR Operator's synthetic hands, but it has no system keyboard (`TouchScreenKeyboard.isSupported` is
  false in the Editor), so apps fall back to their test hooks or say so.
- Version 207.1 has no MP4 recorder (`metavr xrsim record` refuses); capture frames instead.

Captures show only the simulator's synthetic rooms.

### On macOS (Apple silicon), with the Unity CLI

On a Mac, step 2 above has nothing to register or copy (see "No layer to register" below), and a shell can drive the
rest: `unity` (the Unity CLI) drives the Editor, `metavr` the simulator, and XR Operator's MCP server the app. Observed
on 2026-12-13 on macOS 27.2.1 (Apple silicon) with Unity 6000.6.10f1, Meta XR Core SDK 209.0.0, Meta XR Simulator 207.1,
Unity CLI 1.0.1 and `metavr` 1.12; that is what it ran on, not a list of supported versions. Steps 6 and 7 were run on
2026-12-14 with the same Editor, SDK and simulator, and Unity CLI 1.3.0.

For a person at the keyboard, `tools/configure-xrsim.sh` and `tools/launch-xrsim-editor.sh` are shorter (see the
[Avatar's README](../../Assets/Apps/Avatar/README.md#meta-xr-simulator-in-unity-editor)). They add no Core SDK, so they
give no XR Operator.

1. **A scratch worktree with a cloned `Library/`.** From a checkout that has been opened in Unity before, with no Editor
   open on it:

   ```
   git worktree add --detach <scratch> origin/main
   cp -cR Library <scratch>/Library
   ```

   `cp -c` makes an APFS clone: 14 GB took about 13 s, and takes no space until files change. Everything below changes
   tracked files (`Packages/manifest.json`, `Assets/XR/`, `ProjectSettings/`; the Console also shows Meta's Project
   Setup Tool fixing settings, as `[Project Setup Tool] Fixed task …`), so never commit from it. Run the `unity`
   commands from `<scratch>`, or add `--project-path <scratch>`, so that they cannot reach an Editor open on another
   checkout.
2. **Add the Meta XR Core SDK before the Editor starts**: `"com.meta.xr.sdk.core": "209.0.0"` under `dependencies` in
   `<scratch>/Packages/manifest.json` (`BuildMatrix.MetaXrCoreSdk`). Meta's 207.1 release notes list a known issue:
   updating the Unity OpenXR package while the Editor is open leaves the simulator unable to connect until the Editor
   restarts. `com.unity.pipeline` is already declared in that manifest (1.0.1); it is the package that lets the Unity
   CLI reach a running Editor.
3. **Start the Editor binary** with the simulator as the OpenXR runtime of that process only, as in step 4 above:

   ```
   SIM=/Applications/MetaXRSimulator.app/Contents/Resources/MetaXRSimulator/meta_openxr_simulator.json
   XR_RUNTIME_JSON=$SIM XR_SELECTED_RUNTIME_JSON=$SIM OTHER_XR_RUNTIME_JSON=$SIM \
     /Applications/Unity/Hub/Editor/6000.6.10f1/Unity.app/Contents/MacOS/Unity \
     -projectPath <scratch> -logFile <editor log> &
   ```

   The version in the path is the one in `ProjectSettings/ProjectVersion.txt`. (`unity open` was not tried.)
4. **Wait with the CLI, don't poll**: `unity status --until-ready --timeout 900`. Adding the Core SDK causes a compile
   of about 2,350 steps. While it runs, `unity status` says "unreachable" and `unity command script eval` times out.
   Both are normal here. A new worktree also opens a modal dialog from the Core SDK, "Enable Meta XR Feature Set", and
   until it is answered the Editor's main thread is blocked: `unity status` stays `starting`, and `unity command` says
   that main-thread commands are not serviceable. A stack sample of the Editor then shows `NSAlert runModal`. Answer
   "Not Now" in the Editor, or stop the Editor, set `metaXrFeaturePromptDeclined: 1` in
   `<scratch>/Assets/Oculus/OculusProjectConfig.asset` (the SDK writes it at the first start) and start it again. Give
   `--until-ready` a short `--timeout` (a few minutes) so that a blocked Editor is noticed.
5. **Configure once, in the live Editor.** Note the console cursor first (`unity command console status`), so that you
   read only your own entries later. Then:

   ```
   unity command script eval --code \
     'System.Environment.SetEnvironmentVariable("COMPANION_XR_SIMULATOR_DEVICE","quest3")'
   unity command script eval --code 'Companion.Build.XrConfigurator.ApplyMetaXrSimulator()'
   ```

   `ApplyMetaXrSimulator()` applies the project's own simulator profile (`BuildMatrix.MetaXrSimulator`): OpenXR becomes
   the only Standalone loader, exactly that profile's standard controller and hand profiles are on and every other
   visible OpenXR feature is off, Standalone renders Multi Pass, and OpenXR's project validation runs with its automatic
   fixes (it throws if errors remain). It returns what it did. `COMPANION_XR_SIMULATOR_DEVICE=quest3` makes
   `BuildIdentity` report a Quest 3, so that the scene builds the world-space Quest rig and controls instead of the
   desktop rig; it has to be in the Editor's own environment, set here or exported before the Editor starts, as
   `tools/launch-xrsim-editor.sh` does. Do not call `Companion.Build.CLI.ConfigureXrSimulator` here: it is the batch
   entry point behind `tools/configure-xrsim.sh`, and it ends in `Exit`, which quits an Editor that was started with
   `-batchmode`.
6. **Reading the simulator's room** (Scan). As step 5 leaves it, Unity's Meta provider reads no plane or volume from the
   simulator (see "Seen on macOS"). Apply the room configuration as well:

   ```
   unity command script eval --code 'Companion.Build.XrConfigurator.ApplyMetaXrSimulatorRoom()'
   ```

   It is `ApplyMetaXrSimulator()` and then Meta's session, planes, bounding boxes, mesh and raycast features (with Space
   Setup's plane provider, as on a Quest build) and the Editor-only feature "Companion: Meta XR Simulator room"
   (`Companion.Build.XrSimulator.SimulatorRoomFeature`), which answers the two faults described under "Seen on macOS".
   When the Core SDK is installed it also switches on Meta's own OpenXR feature, "Meta XR Feature", which XR Operator's
   tools need (step 7); without the SDK it leaves that out and goes on. For Scan it can stand in for step 5's call. It
   sets exactly that list of features, so running it again changes nothing, and `ApplyMetaXrSimulator()` switches them
   off again.

   The feature is for the Editor's Play mode alone. Its assembly is Editor-only, it declares only the Standalone build
   target group, it acts only when the OpenXR runtime's name contains `Simulator` and forwards every call untouched on
   any other runtime, and a build fails while it is switched on (`SimulatorRoomBuildGuard`). The committed settings have
   it switched off; switching it on changes tracked settings like the rest of this list, so never commit that. A player
   build leaves its entry out: Unity lists the feature in the Standalone OpenXR settings, which a macOS build reads, and
   the feature's script exists only in the Editor, so `SimulatorRoomPlayerExclusion` marks the entry
   `HideFlags.DontSaveInBuild` while a build runs (in memory, no file changes; a Library whose cached player data
   already holds the entry needs one step, see "Seen on macOS"). It has two options, both on and serialized on the
   feature (Project Settings > XR Plug-in Management > OpenXR, the feature's settings icon): set the status
   structure's type, and pad an empty plane boundary. It logs one `[sim-room]` line per Play, and
   `Companion.Build.XrSimulator.SimulatorRoomFeature.Report()` (through `script eval`) gives its counts.
7. **Open the scene and play**, with the simulator's frontend started as in step 3 above (or one that is already
   running):

   ```
   unity command scene open --path Assets/Apps/Scan/Scenes/Scan.unity
   unity command editor.playmode start
   ```

   In Scan's panel the Room row then reads `18 planes, 14 volumes, 1 meshes (10309 vertices)` in the simulator's living
   room (`ScanApp.SceneLine`'s own words). XR Operator's `openxr_list_spatial_entities` lists 30 entities there: the 18
   planes and the 14 volumes, with the couch and the table among both. That held with Meta's own OpenXR feature
   ("Meta XR Feature", the Core SDK's) off and on.

   That feature matters for XR Operator's tools, so `ApplyMetaXrSimulatorRoom()` switches it on when the Core SDK is
   installed. With it on, the first Play logged none of the 13 `[MetaXRFeature] Feature is unavailable.` errors and XR
   Operator listed 54 tools, among them the four `Companion_*` tools and seven `unity_*` scene tools.
   `ApplyMetaXrSimulator()` leaves it off, like every feature outside its list, and with it off Play logs those 13
   errors and XR Operator lists no `Companion_*` and no `unity_*` tool. The project plays without reloading the domain,
   and `XrOperatorTools` registers its tools once per domain, from the first Play, so a second Play after switching the
   feature on does not add them: switch it on before the first Play, or restart the Editor.
8. **Stop what you started**: `unity command editor.playmode stop`, `unity close <scratch>`, and, for a frontend you
   started and no other, `metavr xrsim --port <port> app quit`. In the run described here, the adb server that had been
   running during Play was gone after the Editor closed, and a stopped adb server drops its ADB forwards, so make again
   any you still need. Then `git worktree remove --force <scratch>`.

**No layer to register.** On Windows the XR Operator layer goes into OpenXR's API Layers list (step 2 above). The Core
SDK's source says Unity's API Layers feature has no macOS support, so it does this another way, and Meta's setup page
says there is nothing to register by hand: when Play mode starts and the Editor preference
`Meta.XR.MetaXROperator.Activated` is true, it sets `XR_API_LAYER_PATH` (to the SDK's `Editor/MetaXROperator/mac-arm64`
folder, hence Apple silicon) and `XR_ENABLE_API_LAYERS=XR_APILAYER_METAX_operator` in the Editor's process, and clears
them when Play ends. The Console says `[MetaXROperator] XR_APILAYER_METAX_operator enabled for Play Mode.` at each
start; without that line XR Operator is not on for that run. Unity keeps an Editor preference per user (on macOS in
`~/Library/Preferences/`), not in the project, so this one is set once: **Activate XR Operator** in the AI Tools panel
(Window > Meta > Meta XR SDK, then AI Tools), or Window > Meta > Meta XR Operator > Activate.

**Talking to XR Operator.** Meta's setup page connects an agent through an MCP proxy (`metavr mcp install <agent>`) and
documents the SSE endpoint, `/sse`, for direct use. This run used the streamable HTTP endpoint, `POST /mcp`: a client
sends `initialize`, then `notifications/initialized`, then `tools/list` and `tools/call`, passes back the
`Mcp-Session-Id` header if a reply has one, and reads a reply as JSON or as a `text/event-stream`. The layer binds
`127.0.0.1:8720` and `[::1]:8720`. When something else already holds `127.0.0.1:8720`, such as the ADB forward that
**Set up headset** makes (see [The AI Tools panel and port 8720](#the-ai-tools-panel-and-port-8720)), the IPv4 bind
fails and the Editor answers on `[::1]:8720` alone, while `127.0.0.1:8720` reaches whatever holds it, which for an ADB
forward is the headset. So address the Editor as `[::1]`, which is right in both cases, not as the `127.0.0.1` at the
top of this section, and do not use `localhost` or `metavr xroperator` for the Editor while a headset is plugged in:
they may reach the IPv4 address.

```
curl -sS -i -X POST 'http://[::1]:8720/mcp' \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05",
      "capabilities":{},"clientInfo":{"name":"curl","version":"0"}}}'
```

That is the request a small Python client sent in the run (the layer logged `POST /mcp` from `::1`, protocol
2024-11-05); the curl form of it has not been run against an Editor. The layer's own log says which addresses it bound
(`Failed to bind server on 127.0.0.1:8720`, `MCP server IPv6 started successfully at [::1]:8720`): it is `api_layer.log`
in a folder under `~/Library/Logs/meta-xr-operator/`, and the Console prints its path at the start of Play.

**The panel moves.** The hand panel hangs in front of the wearer (`panel infront` in the `[xr-input]` state line) until
its hand is tracked, then it sits above that hand (`panel onhand (left)`). In the simulator that happens about a second
after the session starts, and again when the simulated hands give way to controllers (here right after XR Operator's
first controller call). Aim poses read before then are stale: a press aimed with them landed on the panel's background
(`[xr-input] click …/Fill`), and the next one, aimed from a fresh read, landed on the button. So read
`Companion_Buttons` again once the controllers are there, set the right controller from `aimRight`
(`openxr_set_controller_pose`, `hand` `right`, `pose_type` `aim`, `base_space` `local_floor`), check that
`Companion_InputState` says the ray is over the button, then press with `openxr_set_controller_input` (`component`
`Trigger`, `value` 1, `auto_release` true).

**Seen on macOS:**
- No camera images: the simulator offers none.
- Without the room feature, AR Foundation read 0 planes and 0 volumes in a room that XR Operator lists with 30 spatial
  entities (`openxr_list_spatial_entities`), also with the Meta plane, bounding-box, session, raycast and anchor OpenXR
  features switched on for Standalone. Two things in Unity's Meta provider (`com.unity.xr.meta-openxr` 2.7.0) cause it:
  - The provider passes `xrGetSpaceComponentStatusFB` a status structure that it never initialised. The OpenXR
    specification requires its `type` to be `XR_TYPE_SPACE_COMPONENT_STATUS_FB`, and the simulator checks it, so
    every call returned `XR_ERROR_VALIDATION_FAILURE` (the simulator's log repeats `status should have type
    'XR_TYPE_SPACE_COMPONENT_STATUS_FB'`). No space was ever reported locatable, so no plane or volume was created.
  - Once those calls succeed, a plane whose space has a bounding rectangle but no boundary polygon (the living room's
    couch and table) makes the provider's `GetBoundary` throw a `NullReferenceException`, and AR Foundation stops that
    update: the planes after it in the batch are never created, and `trackablesChanged` is not raised for the ones
    before it, so Scan's recorder hears of none.
- With the room feature on (step 6), Scan read every entity the simulator lists in the living room: 18 planes, 14
  volumes and, with Meshing on, one mesh of 10,309 vertices. The planes and 13 of the 14 volumes match the simulator's
  own list to 0.0001 m.
  - Still open: the couch's volume was 0.29 m from the simulator's list, as if one in-plane offset of its box were
    mirrored. Only one box has such an offset, so this is one sample.
  - No headset was used, so whether a Quest's runtime ignores the unset field is not known. The Windows route was not
    run.
- A macOS player build (`tools/build.sh scan macos`, the "Scan Sessions" viewer) of this project matches one built from
  `main`: both succeed with 0 errors and the same 3 warnings and 242 files, the build logs hold the same warning lines,
  and the app logs the same start-up lines. Without `SimulatorRoomPlayerExclusion` the player was 512 bytes larger and
  logged at every start `The referenced script (Unknown) on this Behaviour is missing!` and `A scripted object (probably
  Companion.Build.XrSimulator.SimulatorRoomFeature?) has a different serialization layout when loading`. With it the
  player is 16 bytes larger and the app's log is the same as `main`'s, in a fresh Library and in one that had built
  `main` before. Builds from the Editor's Build Settings window were not tried; they run the same build steps.
  - One case needs a step. Unity reuses a Library's cached player data when only Editor code changed, so a Library that
    had already built a player from a commit that lists the feature but has no `SimulatorRoomPlayerExclusion` (an
    earlier commit of this branch) keeps the entry: a build there was the same size as one without the exclusion and
    logged the same lines. Deleting `Library/PlayerDataCache/OSXUniversal2`, the macOS cache, once with the Editor
    closed gave the result above. Other platforms keep theirs in a sibling directory.
- The mesh path logged `Failed setting triangles. Some indices are referencing out of bounds vertices. IndexCount:
  45138, VertexCount: 0` (twice in one Play). The mesh still ended with 10,309 vertices, as the Room row shows.
- One OpenXR error per Play run: `Failed to suggest bindings for interaction profile
  '/interaction_profiles/microsoft/hand_interaction' with result 'XR_ERROR_HANDLE_INVALID'`. The session still reached
  `FOCUSED`, the simulated hands and controllers appeared, and controller presses reached the buttons.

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
