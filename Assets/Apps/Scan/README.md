# Scan app

Companion Scan: capture a room and send it to the Scan server. This folder holds only what the Scan app uses: its scene,
its addresses and its UI. The capture and the detection are in `com.companionintelligence.capture` and
`com.companionintelligence.perception`.

| Path | What |
| --- | --- |
| `Scripts/ScanApp.cs` | The app: adds plane and raycast managers to the rig, the capture (`ScanCapture`), detection and pins (`DetectionPinner`), and a world-space panel (Start scan, Stop, Withdraw, Detect) |
| `Scripts/ScanConsent.cs` | The yes to sending camera frames, asked before the first scan and kept per server, in the web client's words (`src/capture/keyframe-consent.ts`) |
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

## What a scan does, per device

| Device | Sends | Keeps on the device | Detection and pins |
| --- | --- | --- | --- |
| Quest 3 | keyframes: the left passthrough camera, the head pose with the lens offset | `extras.json` (frames, objects, planes) | yes |
| PICO 4 Pro | nothing: no camera frames | `poses.jsonl`, `session.json`, `extras.json` (planes, when a plane subsystem runs) | no |
| XREAL Aura | keyframes: camera 0 through WebCamTexture, the head pose | `extras.json` | yes |
| Android phone or tablet | keyframes: ARCore's image and camera pose | `extras.json` | yes |
| iPhone | keyframes: ARKit's image and camera pose | `extras.json` | yes |
| macOS | nothing: the session viewer | nothing | no |

The files on a device are under the app's persistent data folder, `scan-sessions/<session id>/`. On Android:
`adb pull /sdcard/Android/data/com.companionintelligence.scan.unity/files/scan-sessions/`.
