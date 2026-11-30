# Scan app

Companion Scan: capture a room and send it to the Scan server. This folder holds only what the Scan app uses: its scene,
its addresses and its UI. The capture and the detection are in `com.companionintelligence.capture` and
`com.companionintelligence.perception`.

| Path | What |
| --- | --- |
| `Scripts/ScanApp.cs` | The app: reads the build's server address, asks for the room's scene permission, then adds the scene managers to the rig (planes and raycasts; on Quest also Space Setup's bounding boxes and room mesh), the capture (`ScanCapture`), tagging and pins (`DetectionPinner`), the scene recorder, and a world-space panel (Start scan or Stop scan, Add tag, Detect, Space Setup, Settings, Withdraw), every button with an icon: above a hand on headsets, in front on phones |
| `Scripts/ScanStatusView.cs` | The panel's main page: a state badge (READY, CONNECTING, REC 01:23, SAVING, SAVED, NOT FINALIZED, OFFLINE) and a row for the server, keyframes, tagging, the room and the scan's upload, each with its icon in the colour of its state |
| `Scripts/ScanFeedback.cs` | The scan's cues (`ScanCues`: started, stopped, keyframe sent or failed, objects found, uploaded, finalize failed, server lost or back) as sounds and controller pulses |
| `Scripts/ScanConsent.cs` | The yes to sending camera frames and the room's layout, asked before the first scan and kept per server, in the web client's words (`src/capture/keyframe-consent.ts`). Version 2 of the words covers Space Setup's layout, the device details and depth |
| `Scripts/SessionViewer.cs` | The macOS build: the Scan server's sessions and four keyframes of the selected one |
| `Editor/ScanSceneBuilder.cs` | Writes `Scenes/Scan.unity`, `Settings/ScanEndpoints.asset` and `build-scenes.txt` (menu Companion > Scan, or `-executeMethod Companion.Apps.Scan.Editor.ScanSceneBuilder.Build`) |
| `build-scenes.txt` | The scenes `Companion.Build.CLI` builds for `-product scan` |

The app's assemblies, and the capture and perception runtimes, compile only in the Editor and in Scan player builds
(`defineConstraints`: `COMPANION_PRODUCT_SCAN || UNITY_EDITOR`), so the camera code and its permissions stay out of the
Avatar and Compass builds. A second product that needs them adds its own define to those constraints.

## Servers

`Settings/ScanEndpoints.asset` names the kit's two servers. Companion Core's `ServiceEndpoints` resolves each one as
PlayerPrefs, then the environment, then the asset, and release builds refuse plain HTTP.

| Service | Address | Override |
| --- | --- | --- |
| Scan server (`/sessions`) | `https://beta-glass.capybara-ulmer.ts.net:5173` | `Companion.Url.ScanServer`, `COMPANION_SCAN_SERVER_URL` |
| Detection (`POST /detect`) | `https://beta-glass.capybara-ulmer.ts.net:8010` | `Companion.Url.Detection`, `COMPANION_DETECTION_URL` |

Tokens are never in an asset: `Companion.Token.ScanServer` / `COMPANION_SCAN_SERVER_TOKEN` and
`Companion.Token.Detection` / `COMPANION_DETECTION_TOKEN`, sent as `Authorization: Bearer` when set. Sign-in is off on
beta-glass's Scan server, and the detection service runs without a token. Portal sign-in for the Scan server (the Quest
app's `shell=quest` route) is not wired in yet.

**A test build's server.** `Companion.Build.CLI.Build ... -scanServerUrl https://<host>:<port>` (or the builder's
environment variable `COMPANION_BUILD_SCAN_SERVER_URL`) writes the address into the APK's streaming assets as
`companion-build.json`; the app reads it at start and uses it in place of the committed asset's value. The order is
PlayerPrefs (what a person types in Settings), then the environment, then the build's address, then the asset. No
committed file changes, a release build still refuses plain http, and the build record names only the scheme and port.

**Settings in the headset.** Settings shows where the Scan server's address comes from; "Type address" opens the
system keyboard (Quest builds declare `oculus.software.overlay_keyboard`) and stores the address as the PlayerPrefs
override, "Use build's" clears it. Tagging goes to the Scan server's vision model (`POST /infer`, as the web
scanner) by default; Settings can switch to the Grounding DINO service (`POST /detect`).

## The panel on Quest 3

The panel hovers above the left hand instead of floating in front, so it never stands in the way while the person walks
the room. Since 2026-11-29 it sits 8 cm beyond the hand, away from the body (it was 2 cm towards the head: 10 cm farther
out, as the owner asked), and is read from about 55 cm instead of 45; it grew with the distance, to 30 by 26 cm with
9 mm text, so it looks as large as before. Core's `HandPanelAnchor` places it:

| Input | Does |
| --- | --- |
| A controller's grip (the "hand trigger" on the inside of the handle) | Shows the panel above that hand; on the same hand again, hides it; from the other hand, takes it over |
| The left controller's menu button | The same as the left grip |
| Tracked hands: palm up towards the face, then pinch | Meta's in-app menu gesture, on the non-dominant hand: shows or hides the panel there |
| A fingertip of the other hand, or the other controller's tip, touching a button | Presses it, as on a touch screen: push through the button's face and back |
| The trigger, or a pinch, with the other hand's ray | Presses a button; while that hand's fingertip is within 10 cm of a panel its ray stands down |

The panel holds still while a ray is on it or the other hand reaches for it. The hand holding the panel cannot touch
it (its fingertip sits just below the bottom row). When its hand is not tracked the panel waits out of sight and comes
back with it. Selecting a pin (by ray or by touching its card) shows the panel again if it was hidden. Every press
clicks and pulses the pressing controller; showing and hiding have their own sounds.

**Hands.** While a hand is tracked, its outline is drawn over everything, panels included (core's `HandOutline`, from XR
Hands' joints): a finger reaching for a button stays visible in front of it. A hand holding a controller shows a small
ring at the controller's touch point instead.

**Pages.** Every button has an icon (drawn in code by core's `UiIcons`: filled shapes on Meta's 24 dp grid) and a
label; buttons are 30 mm tall (26 mm for the quick labels), 12 mm apart, in a grid along the bottom of the panel, with a
way back in the bottom-left corner:

| Page | Buttons, bottom row first |
| --- | --- |
| Main | Start scan / Stop scan, Add tag, Detect; Space Setup, Settings, Withdraw |
| Consent | Allow, Not now |
| Settings | Back, Type address, Use build's; Tagging: /infer or /detect |
| Tag | Done, Type, Confirm, Delete; the twelve quick labels, each with its object's icon |
| Placing | Cancel |

Start and Allow are filled in the accent colour, Stop in red; Withdraw and Delete have red icons and labels.

The main page shows the scan's state at a glance: the badge, then the server (`GET /health` every 10 s while idle, 30 s
while recording, and at once after the address changes; while recording the keyframe uploads speak for the
connection), keyframes sent and failed, tagging (asking the vision model, objects found, the last reply), the room
(planes, volumes, meshes) and the scan's upload (building the glTF, uploading, uploaded as which file, or why not).
The scan's main events sound and vibrate: a rising chime and a pulse in both hands at start, a soft tick and a faint
pulse per keyframe that lands, a bell when tagging finds new objects, a falling chime at stop, an arpeggio when the
model is uploaded, and a low double tone with two firm pulses for a failure (a keyframe upload, the upload, the
session's finalize, or the server going away).

The builder renders Quest builds at render scale 1.25 with 4x MSAA (Companion.Build's `BuildMatrix.QuestRender`, set on
the URP asset for the build only): before this the URP mobile asset's 0.8 and no MSAA made everything look soft.

## What a scan does on Quest 3

1. At start the app asks for `com.oculus.permission.USE_SCENE`, then starts the plane, raycast, bounding box and mesh
   managers, so Meta's providers start with the permission (they check it once). Space Setup's planes, volumes and
   room mesh arrive; each volume (a table, a couch) is listed at once as an object with its measured size. Refused,
   the room stays empty; allowed later in the headset's settings, the managers restart when the app comes back.
2. Start scan asks for consent (version 2), then for the headset camera; the camera manager is restarted after a new
   grant, so frames arrive on the first run.
3. Keyframes go up as before, each with its camera, image and frame timestamps, head pose, lens, tracking state,
   battery and heat. A keyframe goes to `/infer` when none is in flight and 2 s have passed since the last; its objects
   are placed by ray and fused into tracks, with the model's facts (name, colours, materials, size, mass).
   A track whose hit falls inside a Space Setup volume of its kind is adopted onto it: one table is one object.
4. Select a pin to rename it (the editor's quick list, or the keyboard), confirm it (later detections keep that label)
   or delete it (twice). "Add tag" places a tag where a controller or hand ray meets the room. A scan's own tags
   (the vision model's and hand-placed ones) are added and changed only while it records: Stop uploads them and the
   next Start drops them, so outside a recording the panel shows them but does not change them, and says why. Space
   Setup objects stay from scan to scan and can be changed at any time; a change made while no scan records goes into
   the next scan.
5. Stop waits for the vision model's reply still in flight (at most its 75 s timeout), then builds the scan's GLB and
   sidecar in the web exporter's shape (detections with facts, `scene-planes`, `scene-meshes`, the camera path),
   uploads them with `POST /upload-scan`, then finalizes the session naming that GLB. A copy stays on the headset.
   Withdraw deletes the uploaded scan and the session's frames on the server the scan ran on (Settings may point at
   another one by then), and the Space Setup objects forget what the vision model said of them.
6. Space Setup (only while idle: it pauses the app, which ends a scan) runs Meta's scene capture; the scene managers
   restart when the app comes back, so the new layout loads.

## What a scan does, per device

| Device | Sends | Keeps on the device | Detection and pins |
| --- | --- | --- | --- |
| Quest 3 | keyframes: the left passthrough camera, the head pose with the lens offset; the scan's GLB and sidecar (objects with facts, Space Setup's planes, volumes and room mesh) | `extras.json` (frames, objects, planes, consent, edits), a copy of the GLB and sidecar | yes |
| PICO 4 Pro | nothing: no camera frames | `poses.jsonl`, `session.json`, `extras.json` (planes, when a plane subsystem runs) | no |
| XREAL Aura | keyframes: camera 0 through WebCamTexture, the head pose | `extras.json` | yes |
| Android phone or tablet | keyframes: ARCore's image and camera pose | `extras.json` | yes |
| iPhone | keyframes: ARKit's image and camera pose | `extras.json` | yes |
| macOS | nothing: the session viewer | nothing | no |

The files on a device are under the app's persistent data folder, `scan-sessions/<session id>/`. On Android:
`adb pull /sdcard/Android/data/com.companionintelligence.scan.unity/files/scan-sessions/`.
