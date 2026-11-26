# Companion Capture

Camera frames with poses on each device, keyframe selection, and Scan server sessions. The scanner
(`Assets/Apps/Scan`) is its first user; anything else that needs a posed camera frame uses it too.

## Layout

| Folder | Assembly | What |
| --- | --- | --- |
| `Runtime/Core` | `Companion.Capture` (no engine references) | Poses and their conventions, camera extrinsics and intrinsics, the keyframe schedule and gate, tracking epochs, the keyframe record, the Scan server contract, the per-device capture table |
| `Runtime/Unity` | `Companion.Capture.Runtime` (Editor and Scan builds: `COMPANION_PRODUCT_SCAN \|\| UNITY_EDITOR`) | The frame sources, the Camera2 facts, the device pose, the Scan server client, the on-device recorder and `ScanCapture` |
| `Tests/Editor` | `Companion.Capture.Tests` (EditMode, NUnit) | The tests of `Runtime/Core` |
| `Tests~/DotNet` | (not imported by Unity) | Runs `Tests/Editor` with `dotnet`, outside Unity |

## Where the code comes from

- **The Aura scaffold's engine-free core** (`Companion-Scan/unity/aura-scanner`, untracked): `PoseConvention`,
  `KeyframeSchedule`, `KeyframeRecord`, `UploadPolicy`, `FrameOrientation`, and its 1,054 harness checks, which are
  NUnit tests here (`PoseConventionTests`, `KeyframeScheduleTests`, `KeyframeRecordTests`, `UploadPolicyTests`,
  `FrameOrientationTests`; the 500 random rotations are 500 cases). The rules of its `AuraScanController.Update` are
  `KeyframeGate`.
- **Companion-Scan `meta/`** (the Quest app, Kotlin): the lens extrinsics (`CoordinateConversions.headFromCamera`), the
  stream intrinsics (`intrinsicsForStream`, rule A3), the pose ring buffer and its interpolation, and the epoch rules
  (`EpochTracker`). Their Kotlin test vectors are kept (`CameraExtrinsicsTests`, `Camera2IntrinsicsTests`).
- **Companion-Scan `android-xr/probe`**: the focal-length estimate (`FocalLengthIntrinsics`), the plausibility check
  for a reported calibration (`CameraFacts.isPlausible`), with the Aura's camera-0 numbers, and the tracking gate.
- **Companion-Scan's web client** (`src/capture/keyframes.ts`, `frame-image.ts`): the keyframe thresholds, the retry
  rule, the long edge (1280 px) and the JPEG quality (0.8).

## Changes from the sources

- **WebCamTexture frames turned the wrong way in the Aura scaffold.** Its `WebCamFrameSource` passed
  `videoRotationAngle` to `FrameOrientation.Upright`, which reads rows top-down, while `GetPixels32` gives them
  bottom-up. A mirror reverses a turn, so a quarter-turned, unmirrored texture came out turned the other way.
  `FrameOrientation.TextureRowsUpright` fixes it, and `FrameOrientationTests` simulates every angle and mirror.
- **Intrinsics carry the pinhole.** The Scan server reads `fx`, `fy`, `cx`, `cy` when they are there
  (`normaliseIntrinsics`); the scaffold sent only a guessed 60° field of view. `PinholeIntrinsics` follows the frame
  when it is turned upright and scaled down.
- **The record says what it is.** Beside the web client's fields, a keyframe record can carry `scaleMode`
  (`native-metric`: ARCore, ARKit and OpenXR give metres), `device`, `poseSource` (`camera`, `head+lens` or `head`) and
  `intrinsics.source`. The server keeps them in `keyframes.jsonl` as sent.
- **Epochs also move on a tracking jump** (0.30 m or 25° between samples less than 100 ms apart), the Quest app's rule,
  not only after a loss, and they start at 0 in each session.
- **No address handling here.** Addresses come from Companion Core's `ServiceEndpoints`, whose cleartext policy keeps a
  release build on HTTPS.

## The capture path on each device

`CaptureProfile.ForDeviceId` is the table, keyed by Companion Core's device ids:

| Device | Frames | Pose | Intrinsics | Uploads |
| --- | --- | --- | --- | --- |
| `quest3` | AR Foundation CPU image from Meta OpenXR 2.7 (the left passthrough camera; "Camera Image Support" on, API 32+) | OpenXR head pose with the lens offset from Camera2 `LENS_POSE_*` | Meta OpenXR's `TryGetIntrinsics` | yes |
| `pico4pro` | none: PICO gives a consumer app no camera frames (Camera Pack is for its enterprise headsets) | OpenXR head pose | none | no: poses and scene data stay on the headset |
| `aura` | `WebCamTexture` on camera 0 (Unity's Android XR camera subsystem has no image capture) | OpenXR head pose; the HAL reports no lens pose | Camera2 focal-length estimate | yes |
| `android` | ARCore CPU image | the AR camera's pose | ARCore's | yes |
| `ios` | ARKit CPU image | the AR camera's pose | ARKit's | yes |
| `macos` | none: the viewer | none | none | no |

## The engine layer (`Runtime/Unity`)

- **`ScanCapture`** runs one scan: Start (after the app's consent step) opens a Scan server session, each frame asks
  `KeyframeGate` whether to take a keyframe, the frame source encodes it off the main thread, and `ScanServerClient`
  uploads it (one in flight, the web client's retries and its 10 s pause after a failure). Stop finalizes; Withdraw
  cancels the upload in flight and deletes the session's frames (`DELETE /sessions/:id`); leaving the app finalizes.
  Where the device gives no frames, `LocalSessionRecorder` keeps pose-only records on the device instead. Its
  `KeyframeCaptured` event hands each keyframe to the perception package. From the Aura scaffold's `AuraScanController`.
- **Frame sources** (`IFrameSource`):
  - `ArCpuImageFrameSource`: AR Foundation's CPU image, converted to RGBA at a 1280 px long edge, turned upright for a
    phone's orientation, intrinsics from `ARCameraManager.TryGetIntrinsics`. It asks once for the camera
    configuration closest above 1280 px, since ARCore's default CPU image can be 640 x 480.
  - `WebCamFrameSource`: `WebCamTexture` (the Aura's camera 0), turned the right way, intrinsics from Camera2. Its
    `WebCamTexture` code is compiled only into Aura builds and the Editor (`UNITY_EDITOR || COMPANION_DEVICE_AURA`):
    Unity adds the CAMERA permission and the camera features to any Android player that uses `WebCamTexture`, and its
    webcam code to any iOS player, so the PICO build, which opens no camera, would otherwise declare one.
  - `PlaceholderFrameSource`: generated frames, for the Editor and for checking the upload path.
- **`Camera2Facts`** reads a camera's Camera2 characteristics over JNI (lens pose, calibration, focal lengths, sensor
  sizes, and Meta's `com.meta.extra_metadata.*` keys), for the Quest's lens offset and the Aura's intrinsics.
- **`DevicePose`** is the camera's pose in the XR Origin's world: the AR camera on a phone, the centre eye composed with
  the lens offset on a headset. Tracked while ARCore or ARKit tracks, or while OpenXR reports the head's position and
  rotation.
- **`ScanServerClient`** takes its address from Companion Core's `ServiceEndpoints`, so a release build only sends to
  https. A `POST /sessions` reply without a `sessionId` is refused: the Scan server's web front answers unknown routes
  with its `index.html` and a 200.

The Quest lens maths was checked against Meta's MR Utility Kit 209 (`PassthroughCameraAccess.MakeLensOffset` and
`GetCameraPose`, read from another project's package cache): the same Z mirror, inverse and half turn about X, and the
same head-then-lens composition. One difference stays: MRUK pairs each image with the head pose at the image's own
timestamp, which Unity's Meta OpenXR CPU image path does not expose, so the scanner takes the head pose of the frame in
which it reads the image. The lag is a few tens of milliseconds of head motion.

## Device checks

None of this has run on a device. Each check answers what the code cannot.

1. **Quest 3, frames.** With "Camera Image Support" on, the log shows `[scan] CPU image WxH ...` (expect 1280 x 960 or
   1280 x 1280) and `[scan] passthrough camera: camera 50 ...` with a lens pose. Without it, Start reports "no CPU image
   yet". A keyframe JPEG must be upright and the colours right (Meta notes a one-time RGB swap after a fresh OS flash:
   reboot).
2. **Phones, orientation.** Scan in portrait and in landscape: every keyframe upright, and `fx`/`fy` swapped between
   the two. A tablet whose camera is mounted another way needs its own `CpuImageRotationDegrees` entry.
3. **Aura, camera 0.** The log shows `[scan] camera ... of N` and `[scan] frame WxH, rotation R, mirrored M`, and the
   Camera2 facts line. If WebCamTexture lists no camera, the next step is a Camera2 plugin behind `IFrameSource`, as the
   Aura probe reads it.
4. **Pose sign, all headsets.** Walk toward a wall: `pose.position.z` in `keyframes.jsonl` decreases. Turn right 90°:
   the forward (-Z) swings toward +X.
5. **Lens offset, Quest.** A keyframe's pose should be about 5 cm forward of and below the head; `poseSource` is
   `head+lens`. A wrong sign shows as a reconstruction that drifts with head rotation.
6. **PICO 4 Pro.** Start keeps `poses.jsonl` under `scan-sessions/local-*/`; nothing is uploaded.
7. **Withdraw.** The session's frames are deleted on the server (200), and a repeat returns 404.

## Running the tests

In the Editor: Test Runner > EditMode > `Companion.Capture.Tests`. Outside Unity, with the .NET 8 SDK and a Unity 6000.6
install (for its NUnit):

```
Packages/com.companionintelligence.capture/Tests~/DotNet/run.sh [filter]
```

`TestRunner.cs` there is a small NUnit runner that uses the NUnit the Editor ships, so both runs use the same framework.
