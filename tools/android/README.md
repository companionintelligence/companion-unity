# Android builds: XREAL Aura and phones

The Scan app's two Android AR builds besides the Quest's:

- **`aura`**: the XREAL Aura. It uses Android XR through OpenXR.
- **`android`**: a phone or tablet. It uses ARCore through AR Foundation.

Both are built from one project and one scene, `Assets/Apps/Scan/Scenes/Scan.unity`. The rig in that scene adapts to the device. `Assets/Build/README.md` describes the profiles.

## Build (Windows)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Product scan -Device aura -Out Builds/aura -Development
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Product scan -Device android -Out Builds/android -Development
```

These scripts run in Windows PowerShell 5.1, which every Windows PC has, and in PowerShell 7 (`pwsh`).

- **Options.**
  - `-ScanServerUrl https://<host>:<port>` sets the Scan server for this build only.
  - `-ExtraArgs "<options>"` hands the builder's other options on. A build without `-Development` needs the release key and version, or `-debugSigning` ([A release](../../Assets/Build/README.md#a-release)).
  - `$env:COMPANION_HEAVY_GATE` names a gate script. The build then runs inside it.
- **Requirements.** Unity 6000.6.10f1 with Android Build Support. Its own Android SDK has build-tools 36 and platforms 34, 36 and 37, and the builds use it.
- **Output.**
  - `Builds/<device>/companion-scan-<device>.apk`.
  - `companion-scan-<device>.build.json`, the build record. It holds the APK's size and sha256, its SDK levels, permissions and features, and what the build is known to lack.
  - The builder checks the manifest against what the scanner needs on that device (`ManifestExpectations`). A miss fails the build, with the reason in the record's `manifestProblems`.
- **The manifest.** `powershell -NoProfile -ExecutionPolicy Bypass -File tools/android/apk-manifest.ps1 <apk>` prints it and saves it as `<apk>.manifest.txt`.

## What each build captures

| | Aura | Phone or tablet |
| --- | --- | --- |
| XR | OpenXR with Unity's Android XR 1.5.1. Hand interaction (rays and pinch), XR Hands joints, Meta's hand aim. Planes, raycasts and occlusion. The project's see-through feature (additive blend mode). | AR Foundation 6.7.1 with ARCore 6.7.1. ARCore is required. Its depth is optional. |
| Camera frames | Camera 0 through `WebCamTexture` (Camera2). Unity's Android XR camera feature has no image capture. | AR Foundation's CPU image, at a 1280 px long edge. |
| Pose | OpenXR head pose. The camera reports no lens pose. | The AR camera's pose. |
| Intrinsics | An estimate from Camera2's focal length and sensor size. No calibration is reported. | ARCore's. |
| Depth | Android XR's environment depth, read per keyframe like the Quest's. Not checked on a device. | None yet. |
| Scene | Planes, plus depth and plane raycasts for tags. | Planes, plus plane, feature-point and depth raycasts. |
| Input | Hands: a ray and pinch per hand. The panel floats above the left hand. | Touch. The main actions sit in a bar along the screen's lower edge and the scan's state in a chip at the top. The other pages fill the screen while they are open. |
| Permissions | Asked for at start: `SCENE_UNDERSTANDING_COARSE`, `SCENE_UNDERSTANDING_FINE`, then `HAND_TRACKING` until it is answered. Asked for at Start scan: `CAMERA`. | `CAMERA`. ARCore asks at start, and the app again at Start scan. |
| SDK | minSdk 30, targetSdk 36 (Unity's automatic target). The puck is API 34. | minSdk 26 (Unity 6.5 and later refuse lower), targetSdk 36. |

## Simulators (no device)

**The Aura build does not run in Google's Android XR emulator on an Intel or AMD PC.** The emulator's image is x86-64
there and has an OpenXR runtime for x86-64 apps, but the ARM64 build gets none (`XR_ERROR_RUNTIME_UNAVAILABLE`): the app
says that OpenXR did not start, and it may crash. On a Mac with an Apple processor the image is ARM64, and an Aura build
of Avatar has run in it. Google supports neither: its
[OpenXR page](https://developer.android.com/develop/xr/openxr) says the emulator is not for Unity or OpenXR apps. Its XR
Headset and XR Glasses devices also need a Canary build of Android Studio.

The Aura build's simulator is therefore the Editor: `Assets/Apps/Scan/Tests/PlayMode/ScanPanelAuraInputTests.cs`.
- It loads the Scan scene as the Aura, with the see-through rig and the hand panel.
- A simulated hand (the Hand Interaction profile, as the Aura build enables it) pinches Settings, then Back.
- Run it with the Scan PlayMode tests.

**The phone build runs in the Android emulator:** `powershell -NoProfile -ExecutionPolicy Bypass -File tools/android/phone-emulator.ps1 -Apk <apk> -Out <dir>`.
- **The AVD.** The script creates one from an installed x86_64 Android 15 Google APIs image. It runs on the host GPU,
  with the virtual room as its back camera.
- **What the script does.** It boots the emulator, installs and starts the app, and saves the log lines and a
  screenshot. `-Stop` stops the emulator.
- **What works there:**
  - the start-up;
  - the ARCore rig;
  - the fallback to 3DoF when ARCore is missing;
  - the screen controls, and touch (a held press);
  - the server's status line.
- **Limits:**
  - **ARM translation.** Unity's ARCore plugin has ARM libraries only, so the arm64 APK runs through the image's ARM
    translation. Unity warns that the device does not match its hardware requirements, and the app runs slowly.
  - **No ARCore.** ARCore needs Google Play Services for AR on the emulator (Google's `…_x86_for_emulator.apk`, a
    download). Without it there are no camera frames and no planes. Google's ARCore emulator page supports x86 apps
    only, so ARCore through translation may still fail.
  - **No tailnet names.** The emulator's network does not resolve `*.ts.net` names, even with `-dns-server`, so a Scan
    server on a tailnet shows as unreachable.
  - **Taps.** `adb shell input tap` is too quick for the translated app. Use `input swipe X Y X Y 300`.
  - **OpenGL ES.** Unity needs ES 3.1, so the emulator must use the host GPU (`-gpu host`). Its software renderer
    gives 3.0, and Unity then cannot start its graphics.

## First run on an XREAL Aura

Each install needs the owner's yes. The app id is `com.companionintelligence.scan.unity`. An install neither replaces nor touches these apps on the puck:

- the WebXR Scan app (`com.companionintelligence.scan`);
- the Android XR probe (`com.companionintelligence.scan.androidxr.probe`);
- Companion Compass.

Keep `adb logcat -v time -s Unity:V` running throughout. The app's lines start with `[scan]`, `[see-through]`, `[depth]`, `[xr-input]` and `[CompanionRig]`.

1. **Connect.**
   - Developer mode on.
   - adb over the puck's Charging Port (Companion-Scan's `docs/targets/xreal-aura.md`), or over wireless debugging.
2. **Install and start.**
   - `adb install -r companion-scan-aura.apk`
   - `adb shell am start -n com.companionintelligence.scan.unity/com.unity3d.player.UnityPlayerGameActivity`
3. **Display.**
   - The app opens immersive (Full Space), and the room stays visible.
   - `[see-through] ...` says which blend mode the runtime gave.
   - Dark lenses mean the additive request was refused. Record the line.
4. **Permissions at start.**
   - Prompts appear for spatial data and for hand tracking, and a pinch answers them.
   - Check: `adb shell dumpsys package com.companionintelligence.scan.unity` (the `granted=true` lines).
5. **Hands.**
   - A ray comes from each hand, and a pinch presses Settings, then Back.
   - The palm-up pinch shows and hides the panel.
   - `[xr-input]` lines name the device that pressed.
6. **The panel.** Can it be read on the additive display, at the clearest and darkest dimming levels?
7. **The Scan server.**
   - No Scan server address is committed: build with `-ScanServerUrl`, or type it in Settings (Type address).
   - The status row reads the server as reachable. A server on a tailnet needs Tailscale on the puck.
8. **Camera.**
   - Start scan, allow the consent, then the camera.
   - The log shows `[scan] camera ... of N`, the Camera2 facts line, and `[scan] frame WxH, rotation R, mirrored M`.
   - If `WebCamTexture` lists no camera, or no frame arrives, the Full Space app cannot read camera 0 this way. The next step is a Camera2 plugin, as the Android XR probe reads it.
9. **Keyframes.**
   - They upload, and the JPEGs on the server are upright and not mirrored.
   - The pose sign is right: walk toward a wall and `pose.position.z` decreases. Turn right and the forward swings toward +X.
10. **Depth.**
    - `[depth] environment depth WxH ...` appears once.
    - Keyframes carry `kf-NNNNN.depth.png` on a server that stores depth (Companion-Scan #330).
11. **Tags.** "Add tag here" puts a tag where the hand ray meets a surface. Its placement is `depth` or `plane`.
12. **Stop and Withdraw.**
    - Stop uploads the GLB and finalizes the session.
    - Withdraw takes two presses within 4 s: the first arms it (the button reads "Confirm withdraw"), the second deletes
      the session.
13. **After 5 minutes.** Record the frame rate and the puck's warmth.

## First run on an Android phone or tablet

The app id is the same as the older companion-scan-unity phone builds' (`com.companionintelligence.scan.unity`). An install replaces such a build if one is on the device. A build signed with another machine's debug key must be uninstalled first.

1. **ARCore.**
   - The device is on Google's ARCore list.
   - `adb shell pm list packages com.google.ar.core` shows Google Play Services for AR.
2. **Install and start.**
   - `adb install -r companion-scan-android.apk`
   - `adb shell am start -n com.companionintelligence.scan.unity/com.unity3d.player.UnityPlayerActivity`
   - ARCore's camera prompt appears, then the camera feed, with the bar along the lower edge.
   - The log shows `[CompanionRig] Built the Android phone or tablet rig (ARCore, Screen)`.
3. **Touch.** Tap Settings, then Back. Tap the chip at the top: Status opens. Set the Scan server's address if the build
   has none (Settings > Type address). Then tap Start scan, then Allow.
4. **Frames.**
   - `[scan] CPU image WxH ...` shows a 1280 px or larger long edge.
   - Keyframes are upright in portrait and in landscape, and `fx` and `fy` swap between the two.
5. **Planes and tags.** Planes draw. "Add tag here" places a tag where the camera looks.
6. **The view.** While scanning, the middle of the camera view stays clear in portrait and in landscape.
7. **Stop and Withdraw**, as on the Aura. On a phone, Withdraw is in Settings.
