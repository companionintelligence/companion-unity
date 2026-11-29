# Scan app

Companion Scan: capture a room and send it to the Scan server. This folder holds only what the Scan app uses: its scene,
its addresses and its UI. The capture and the detection are in `com.companionintelligence.capture` and
`com.companionintelligence.perception`.

| Path | What |
| --- | --- |
| `Scripts/ScanApp.cs` | The app: reads the build's server address, asks for the room's scene permission, then adds the scene managers to the rig (planes and raycasts; on Quest also Space Setup's bounding boxes and room mesh), the capture (`ScanCapture`), tagging and pins (`DetectionPinner`), the scene recorder, and a world-space panel (Start scan, Stop, Withdraw, Detect, Add tag here, Space Setup, Settings) |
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

**Settings in the headset.** Settings shows where the Scan server's address comes from; "Type the address" opens the
system keyboard (Quest builds declare `oculus.software.overlay_keyboard`) and stores the address as the PlayerPrefs
override, "Use the build's" clears it. Tagging goes to the Scan server's vision model (`POST /infer`, as the web
scanner) by default; Settings can switch to the Grounding DINO service (`POST /detect`).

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
   or delete it (twice). "Add tag here" places a tag where a controller or hand ray meets the room. A scan's own tags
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
