# Companion Capture

Camera frames with poses on each device, keyframe selection, and Scan server sessions. The scanner
(`Assets/Apps/Scan`) is its first user; anything else that needs a posed camera frame uses it too.

## Layout

| Folder | Assembly | What |
| --- | --- | --- |
| `Runtime/Core` | `Companion.Capture` (no engine references) | Poses and their conventions, camera extrinsics and intrinsics, the keyframe image's size, scale and turn, the camera configuration and where its images are converted, the keyframe schedule and gate, tracking epochs, the keyframe record, the Scan server contract, the per-device capture table |
| `Runtime/Unity` | `Companion.Capture.Runtime` (Editor and Scan builds: `COMPANION_PRODUCT_SCAN \|\| UNITY_EDITOR`) | The frame sources, the Camera2 facts, the device pose, the Scan server client, the on-device recorder and `ScanCapture` |
| `Tests/Editor` | `Companion.Capture.Tests` (EditMode, NUnit) | The tests of `Runtime/Core` |
| `Tests~/DotNet` | (not imported by Unity) | Runs `Tests/Editor` with `dotnet`, outside Unity |
| `Tests/Fixtures~/scan-contract` | (not imported by Unity) | Companion-Scan's contract fixtures: the calls a phone makes for one scan, as data both sides test against |
| `Plugins/iOS` | (native: Scan's iOS builds only, `COMPANION_PRODUCT_SCAN`) | `CompanionCapture.mm`: the UIKit background task `BackgroundTask` holds for a scan's requests, the camera's authorization from AVFoundation, which `RuntimePermissions` reads and asks for, and the thermal state `DeviceStatus` reads (`NSProcessInfo.thermalState`) |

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
  (`native-metric`: ARCore, ARKit and OpenXR give metres), `device`, `poseSource` (`camera`, `head+lens` or `head`),
  `intrinsics.source` and `intrinsics.perFrame`. The server keeps them in `keyframes.jsonl` as sent. `perFrame` is
  `true` when the pinhole comes from the AR runtime, which gives each frame its own (ARKit's focal length moves as the
  lens refocuses): Companion-Scan's `server/colmap/pose_refine.ts` then lets the frames' focal lengths differ instead of
  holding them to one lens (`KeyframeRecordTests`, `ScanContractTests`).
- **A Quest keyframe carries a depth map.** It is the headset's environment depth of the moment, the left eye's view, as a
  16-bit greyscale PNG (`Png16`) in millimetres along the view's axis, 0 for no data, row 0 at the top. It goes beside
  the image as the upload's `depth` file, and `meta.depth` (`KeyframeDepthRecord`) gives the view's own pose, pinhole
  intrinsics (`DepthMath.FromFov`), time and near plane. The view is the depth sensor's, not the camera's: the server
  lines the two up. Values become metres as AR Foundation linearises them to draw occlusion
  (`DepthMath.DepthBufferToMetres`), and nearer than 0.2 m is no data. The build removes the person's hands from the
  depth. Companion-Scan's `docs/pipelines/keyframe-depth.md` is the contract.
- **A phone or tablet keyframe keeps a depth map on the device.** `CaptureProfile.ArDepthImage` (Android) makes each
  keyframe also take ARCore's environment depth image (`DepthUint16`, millimetres) beside the camera image, as a
  `FrameDepth` on the `CapturedFrame`: turned upright with the picture, 0 for no data, nearer than 0.2 m dropped, row 0 at
  the top. It is not uploaded. The detector answers about 18 s after the picture, when ARCore holds only the depth of the
  present, so the picture keeps its own, and the perception package's `DepthPlacement` places each box from it. A
  depth image of another shape than the camera image, or more than 0.25 s from it, is not used; a keyframe without
  depth is placed from the planes as before.
- **An iPhone or iPad with LiDAR sends its depth map.** Where ARKit says it has scene depth (`ArSensing` reads AR
  Foundation's `XROcclusionSubsystemDescriptor` when the app starts; `DeviceSensing`), the iOS profile reads ARKit's
  scene depth the same way (`ArDepthImage`), and each keyframe also sends it (`SendsArDepth`): the same 16-bit PNG and
  `meta.depth` record a Quest 3 sends, with `source` `arkit-scene-depth`. ARKit registers scene depth to the camera
  image, so the record's view is the keyframe camera's own: its pose, and the picture's pinhole scaled to the map
  (`FrameDepth.RegisteredRecord`). A map of another shape or from another frame, or one that measured nothing, does not
  go, and `depthMissing` says why. Where ARKit also meshes the room (`XRSessionSubsystem` configuration descriptors with
  `Feature.Meshing`), the profile asks for its room mesh (`RoomMesh`), which the Scan app builds with an
  `ARMeshManager` only while a scan records: scene reconstruction costs the phone CPU, memory and heat. An iPhone
  without LiDAR scans as before. Tests: `FrameDepthTests`, `ScanCaptureArDepthTests` (what a keyframe sends with its
  map, without one, and with one from another frame), and the Scan app's `ScanConsentPageTests` (the mesh's manager, and
  when it runs).
- **Epochs also move on a tracking jump** (0.30 m or 25° between samples less than 100 ms apart), the Quest app's rule,
  not only after a loss, and they start at 0 in each session.
- **No address handling here.** Addresses come from Companion Core's `ServiceEndpoints`, whose cleartext policy keeps a
  release build on HTTPS.

## Choosing frames for reconstruction

The camera schedule still requires the minimum interval and a move or turn. It skips a quick
return to the view from two frames ago if the camera is within a tenth of both thresholds
(3 cm and 2° by default) and less than three intervals have passed since that view (3.6 s).
A later revisit can help close a loop. A configured maximum interval takes precedence.
Pose-only recorders keep the original schedule. A tracking reset clears both remembered views.

Only a delivered image establishes the next baseline. A stale callback, repeated sensor time,
invalid pose or lens, or a JPEG whose header disagrees with the upright image consumes no index
and reaches neither upload nor detection. The app clock must advance throughout a session.
The camera clock may restart after a tracking reset. JPEG checks cover the frame and scan headers,
dimensions and end marker. They do not decode the image. A field of view without a calibrated
pinhole stays an estimate. Invalid depth or a depth readback across a reset leaves the RGB frame
usable on its own.

## The capture path on each device

`CaptureProfile.ForDeviceId` is the table, keyed by Companion Core's device ids:

| Device | Frames | Pose | Intrinsics | Depth | Uploads |
| --- | --- | --- | --- | --- | --- |
| `quest3` | AR Foundation CPU image from Meta OpenXR 2.7 (the left passthrough camera; "Camera Image Support" on, API 32+) | OpenXR head pose with the lens offset from Camera2 `LENS_POSE_*` | Meta OpenXR's `TryGetIntrinsics` | environment depth through "Meta Quest: Occlusion", hands removed | yes |
| `pico4pro` | none: PICO gives a consumer app no camera frames (Camera Pack is for its enterprise headsets) | OpenXR head pose | none | none | no: poses and scene data stay on the headset |
| `aura` | `WebCamTexture` on camera 0 (Unity's Android XR camera subsystem has no image capture) | OpenXR head pose; the HAL reports no lens pose | Camera2 focal-length estimate | environment depth through "Android XR: Occlusion" (not checked on a device) | yes |
| `steamframe` | none, unverified: Valve's docs name no camera feed for apps, so the profile reads none [VERIFY] | OpenXR head pose | none | none | no: poses only, kept on the device (`LocalSessionRecorder`) |
| `android` | ARCore CPU image | the AR camera's pose | ARCore's | ARCore's depth image of each keyframe, kept on the device to place its tags (`ArDepthImage`); not uploaded | yes |
| `ios` | ARKit CPU image | the AR camera's pose | ARKit's | with LiDAR, ARKit's scene depth of each keyframe, uploaded as its depth map (`SendsArDepth`), and ARKit's room mesh (`RoomMesh`); none without | yes |
| `macos` | none: the viewer | none | none | none | no |

Two more flags say what a scan records. `RoomMesh` is set on `quest3` only: the Scan app adds AR Foundation's mesh
manager there, and the scan's GLB carries Space Setup's room mesh. `ThermalState` is set on the Android devices
(`quest3`, `pico4pro`, `aura`, `steamframe` [VERIFY], `android`): `ScanCapture.Configure` passes it to `DeviceStatus`, which reads the thermal
state only where it is set. The reading goes with each keyframe and into the scan's device details; the PICO 4 Pro
sends no frames, so its reading stays in the `extras.json` kept on the headset. On each device that sends frames, the
Scan app's consent words name the room mesh and the temperature exactly where these flags are set (`ScanConsentTests`);
a device that sends none is told that nothing is sent.

## The engine layer (`Runtime/Unity`)

- **`EnvironmentDepthCapture`** reads the depth map a keyframe carries where the profile says the device has one
  (`CaptureProfile.EnvironmentDepth`: the Quest 3, and the Aura, whose Android XR occlusion frames carry the same parts,
  read in the package source on 2026-11-30). It runs an `AROcclusionManager` on the rig camera only while a scan records,
  keeps the newest occlusion frame (the depth texture array, each eye's pose and field of view, the near and far
  planes), and on each keyframe reads the left eye's slice back from the GPU. The view's pose is taken into world space
  by the camera's parent, as the camera's own pose is. A device without depth, a frame not yet received or a readback
  that fails sends the keyframe without it.

- **`ArDepthReader`** is the phone's counterpart (`CaptureProfile.ArDepthImage`): ARCore's depth on Android, ARKit's scene
  depth on an iPhone or iPad with LiDAR (`CaptureProfile.ArDepthSource` names which). It runs an `AROcclusionManager` on
  the rig camera only while a scan records, with occlusion off so nothing is drawn behind the depth, and
  `ArCpuImageFrameSource` asks it for the newest depth image as it takes each camera image. It checks the shape and the
  time against the camera image, copies the plane out (`FrameDepth.ReadPlane`) and turns it with the picture. The log
  says why a keyframe went without depth, and at Stop how many carried one. ARCore's first maps after Start hold no
  measurements (on a Galaxy Tab S9 Ultra the first measured one came 2 to 10 s after Start), so the detector waits for
  a keyframe whose map is measured (`DepthExpected`, `ScanCapture.KeyframesCarryDepth`, and `DetectorDepthWait` in the
  perception package). The scan itself does not wait.
- **The step at the start of a phone's scan** (`DepthStartStep`, `ScanCapture.DepthStep`). ARCore works depth out from
  the camera's motion, so a device held still gets none; an iPhone's or iPad's LiDAR scanner measures it, so there the
  step should end soon after Start (not yet checked on a device). While a scan's keyframes should carry depth,
  `ScanCapture` asks the person to move the device slowly from side to side, and reads how much of the newest map is
  measured (`ArDepthReader.MeasuredShareNow`) every 0.2 s until it is a quarter (`FrameDepth.ReadyShare`, the share a
  box's placement needs): then the status says depth is measured, and the log how long it took. After 15 s without it
  the status says depth is slow here, and the step still watches. Nothing is held back meanwhile: keyframes go up as
  before.

- **`ArSensing`** reads, once when the app starts, what the AR runtime measures besides the camera (`DeviceSensing`): on
  iOS, scene depth from the occlusion subsystem's descriptor and meshing from the session's configuration descriptors.
  Elsewhere it answers nothing, and the profiles are as before.

- **`ScanCapture.ResaveScan`** sends a stopped scan again with the changes made to its tags since Stop
  (`HasScanToResave`, `CanResave`, `IsResaving`). The `Finisher` builds and uploads the scan anew, the session is
  finalized again naming the new copy, and only then is the earlier copy deleted (`DELETE /scans/:filename`: the server
  keeps a session another scan still names). A step that fails leaves the session as it was and the changes to be sent
  later (`LastChangesWait`). The finisher records the changed model as owed before it uploads it, which makes a finalized
  session pending again, so a model the server has not taken goes by itself or at the next launch (below). When only the
  finalize fails, the server keeps both copies until the next launch finalizes the session with the new one.
  Two things keep the earlier copy on the server, and the status says so. One is a change made more than 10 minutes ago
  (`PendingFinalizeStore.ReplaceMinutes`), counted from when the person made it, however long it took to go up: deleting
  a scan also deletes what was done with it on the server since, such as its place and its comments, and the server does
  not say whether anything was. A change whose time is not known counts as that old: the record keeps one time, and that
  of a later change, kept for later and then given up, had taken its place. The other is a server that does not say it
  has the changed copy (`ScanServerClient.HasScan`: `HEAD /scans/:filename`, where only the GLB's own answer counts). It
  finalizes a session without looking for the copy it is to name, and someone may have deleted that one there: the
  earlier copy is then the last, and the session's camera frames go with the last.
  What the server refuses for good is not sent again, and the scan stays as it was; an earlier change that is uploaded
  but not in the scan yet goes into it then. A copy the resave itself cannot delete is remembered while the app runs,
  and a withdrawal of the scan deletes it too (no other scan's); one a later launch replaces is asked to go once, and
  stays on the server if that fails or the app ends first. Start waits for a resave; a withdrawal during it deletes the
  copy it was sending. It waits while kept keyframes or models go up, and while the scan's own keyframes wait for their
  next try or a sign-in (`CanResave`); a change made then is kept as a newer copy owed (`KeepChangedModel`, below).
  When the server no longer has the session, or refuses that finalize for good and has an earlier copy, the new copy is
  deleted again, and the device goes on keeping its own as the only one (`IScanModels.NotOnServer`).

- **`ScanCapture`** runs one scan: Start (after the app's consent step) opens a Scan server session, each frame asks
  `KeyframeGate` whether to take a keyframe, the frame source encodes it off the main thread, and `ScanServerClient`
  uploads it (one in flight, the web client's retries and its 10 s pause after a failure; a keyframe that still fails
  is kept on the device, below). An upload that gets no answer twice (`UploadPolicy.NoResponsesBeforeSignInCheck`) asks
  `/authenticate/status`, then `/authenticate/whoami`: with sign-in on, the server refuses before it reads the body and
  cuts a large one off, so a 401 or 403 there ends the upload and the app asks for a sign-in. Each result names the
  token its request carried by a stamp (`ApiResult.TokenStamp`, from `ScanServerClient.StampOf`; never the token), so
  a 401 that comes back after a renewal can be told from a refusal of the renewed token
  (`ScanServerClient.RefusedAnEarlierToken`; the Scan app ignores those). Every attempt of a scan
  upload carries the same `Idempotency-Key` (`ScanServer.UploadKey`: the session id and the GLB's SHA-256), so a retry
  whose first reply was lost gets that reply and is not stored twice (`ScanServerTokenTests`, `ScanContractTests`).
  Stop lets its `Finisher`
  (`IScanFinisher`, the perception package's `DetectionPinner`) build and upload the scan's GLB and sidecar
  (`POST /upload-scan`), then finalizes the session with `{glbFilename, detectionCount, poseCount}` (a model that did not
  get there is sent later, below, and the finalize follows it). Withdraw while a Start is still under way (Preparing or
  Opening) cancels only that start: no scan records, a session it had opened is deleted, and the stopped scan before it,
  with what it keeps on the device, is left as it is. Otherwise Withdraw cancels the
  keyframe upload in flight and deletes the uploaded scan (`DELETE /scans/:filename`) and the session's frames with
  every scan made from the session (`DELETE /sessions/:id?withScans=1`) on the server the session ran on, even when
  `SetClient` has since pointed the capture at another one (that one takes the next scan). A scan upload whose body is
  all sent is let finish, and the deletes wait for it: the server may have stored the scan under a name only the reply
  carries. A scan that lands while the withdrawal runs is deleted once its name comes back, and one whose reply never
  comes goes with the session's delete. Each delete is kept until that server confirms it (below). With no scan of this
  run, Withdraw is for the newest scan an earlier run left on the server in use (`WithdrawsEarlierScan`, below). Leaving
  the app pauses the walk (below). Where the device gives no frames, `LocalSessionRecorder` keeps
  pose-only records on the device instead, each in a folder named for its start time (`local-20261214-101500`, then
  `-2`, `-3` for more in the same second), so none is written over another. When one cannot be written (the storage is full), the walk ends and the status
  says so, and Withdraw still deletes what was written. Its `KeyframeCaptured` event hands each keyframe to the perception package.
  From the Aura scaffold's `AuraScanController`.
  - A headset camera permission granted at Start restarts the camera manager: Meta's provider checks it once, when it
    starts, and the rig started it before anyone asked (on Quest the restart drops passthrough for a frame).
  - While Start waits for a permission's prompt, `AwaitingPermission` names it and the status line says so, with where
    the prompt may be when that is out of the wearer's sight (`CaptureProfile.PromptElsewhere`: an XREAL Aura drew the
    camera's prompt, asked for from the immersive view, on the puck's built-in screen, 2026-12-03). A prompt nobody
    answers within 60 s, or that the system closes, is unanswered rather than refused (`PermissionAsker`): no session
    opens, the status says it was not answered, and the next Start waits for the prompt still open, or asks again.
    `AlsoAsk` adds permissions asked after the camera's (the Scan app's room permissions nobody has answered), and
    `PermissionsAnswered` says what came of them. Tests: `PermissionAskerTests` (EditMode, also in `Tests~/DotNet`),
    and in `ScanCaptureFlowTests` `ACameraPromptTheSystemCloses_IsNotARefusal_AndStartAsksAgain`,
    `OnAnAura_TheWaitSaysWhereThePromptMayBe_AndAPromptThatTimedOutIsWaitedForAgain` and
    `WhatStartAlsoAsks_ComesAfterTheCamera_AndTheScanStartsWhateverItComesTo`.
  - It samples the camera path (every 0.25 s while tracked, and at each keyframe) for the scan's GLB.
  - A recentre (`XRInputSubsystem.trackingOriginUpdated`) starts a new epoch (`KeyframeGate.OriginChanged`). A phone's
    screen turning does not (`KeyframeGate.DisplayTurned`): AR Foundation gives the AR camera's pose for the screen's
    orientation, so it turns a quarter turn about the view axis between two frames (read from AR Foundation's code;
    device check 2 looks for it), and for half a second after a turn only a jump in position moves the epoch on.
  - Each keyframe record carries its own facts beside the session's (`KeyframeContext`): `camera`, `imageTimestamp`
    (`XRCpuImage.timestamp`), `frameTimestampNs` (the latest `frameReceived`), `headPose` (before the lens offset),
    `lens` (Camera2's lens pose and calibration, Meta's vendor keys), `trackingState`, `battery` and `thermal`
    (`DeviceStatus`: SystemInfo, and the thermal state where the profile's `ThermalState` is set, on the Android
    devices and the iPhone, read at most every 10 s). On Android it is PowerManager's, over JNI. The server keeps them
    in `keyframes.jsonl` as sent. An iPhone's `thermal.status` is iOS's thermal state (`NSProcessInfo.thermalState`,
    through `Plugins/iOS/CompanionCapture.mm`) on Android's scale (`ThermalScale`: nominal is none, fair light, serious
    severe, critical critical), so the server reads both alike; iOS gives no headroom. Tests: `ThermalScaleTests`,
    `ContractTests.TheRoomMesh_IsRecordedOnQuest3_AndTheThermalState_ReadOnAndroidAndTheIPhone`, and
    `ScanCaptureQueueTests.TheIPhonesThermalState_GoesWithEachKeyframe_OnAndroidsScale` through the Editor's stand-in
    for the plug-in.
  - A keyframe whose upload failed after its tries is kept on the device (`KeyframeQueue`), as it was to go up: its
    JPEG, its meta and its depth map, in a folder per session under `Application.persistentDataPath/scan-queue`, which
    iOS leaves out of iCloud and computer backups (`Device.SetNoBackupFlag`). On an Android phone that folder and
    `scan-sessions` are in the app's internal storage instead (`ScanFolders`), as other apps can read
    `persistentDataPath` there on Android 9 and older. The first start after an update moves what an earlier version
    left there, all of it or, without the room for it, nothing (`FolderMove`), before anything is counted or sent.
    The move first copies missing files into a sibling `.part` folder, then renames it to `.ready`. On restart,
    only files still in that batch are moved into use. The empty `.ready` folder stays until the external originals
    are renamed for deletion, so a failed cleanup cannot put withdrawn or sent scans back in the queue.
    Tests: `FolderMoveTests`, and the perception package's `ScanFoldersTests`. The meta is kept as written, so a kept
    keyframe goes up with the same record (`intrinsics.source`, `perFrame`, `depth`) as it would have the first time
    (`ScanCaptureArDepthTests.AKeptKeyframe_GoesUpAsItWasToGo_WithItsIntrinsicsAndDepth`). It waits until the server has
    it, which only the contract's reply for that keyframe says (`ScanServer.IsKeyframeReply`), or refuses it for good
    (`ScanServer.RefusesUpload`): its own "Session not found", or another 4xx with an `error` in JSON, but no other 404,
    no 405, and not the 421 it gives for a host name it does not take. No answer, a 5xx, 408 or 429, a sign-in (401, 403)
    and an answer that is not the server's own (a network's sign-in page, a file server's 405, another machine that has
    the address now) keep it. A 413 in other words than the server's may be a proxy's in front of it, which would give it
    each time, so a kept keyframe that meets one has the server asked for its session: once the server itself answers,
    the keyframe is dropped. The queue holds at most 300 keyframes or 128 MB across scans; past that a failed keyframe is
    lost, as before.
    A server held back (`SendingAllowed`, below) counts only against itself.
    A pending session stores an opaque owner key alongside its server. For Portal sign-ins the key binds the
    Portal origin, subject and selected device. A manually configured token must match, and a public walk stays
    public. A later sign-in cannot claim a session missing its owner key. A client can take over other owners' records
    for its server (`ScanServerClient`'s `inherits`): the Scan app's client for a typed or built-in server does so for
    records without a key, and, while the same account is signed in, for those kept under it on 2026-12-29 and 30.
    What the owner in use may not send is held (`HeldUploads`, and `HeldScansStatus` with what sends it). It takes room in
    the queue until it is sent, deleted from the device (`DeleteHeldScans`), or given up after 90 days, which the app can
    put off (`HeldMayEnd`: the Scan app does while the signed-in account's Scan server is not in use yet). See
    `ScanCaptureQueueTests` for the relaunch and account-switch cases.
    Kept keyframes go up oldest first: between later keyframes, in the upload's slot; at Stop, before the scan's model;
    while the capture is idle, 30 s after the last try ended (a server that does not answer holds each keyframe of a
    try for about a minute), and at once when the app is back; and at the next launch (`Configure`). Kept for a sign-in
    (401, 403), they are not tried again on that server while the capture is idle until the token changes or the app is
    back. A sign-in made in the app retries uploads for the same owner and server
    (`RetryPendingNow`: the last scan's first, which is then finalized, then earlier scans'). While an earlier scan's
    kept keyframes go up, a resave waits, and so does Start while they land on the server it would use (one within
    `UploadPolicy.DrainSeconds`): it says how many are left ("an earlier scan is still being sent to the server (N
    keyframes to go)"), and the stopped scan is finalized once they are all there. A try that lands none, or that
    sends to another server, does not hold Start back: Start stops it, and what it has not sent waits on the device
    for an idle try after the new scan; a scan whose keyframes are all on the server is finalized even so. Two scans'
    uploads never overlap on one client: a cancel (a withdrawal, Stop's drain running out, Start stopping a try)
    aborts every upload on its way. A session is finalized only once its keyframes are all on the server, which
    counts them then: until that, Stop leaves it pending (`LastFinalizeFailed`, "not finalized yet: N keyframes wait
    on this device"), and its pending record says how many wait (`queued`, which also keeps the record from ageing out
    while they go). A withdrawal deletes the session's kept keyframes, and none of them is sent after it: one a
    cut-off left beside a kept withdrawal is deleted, not sent (`SendQueued`, `RetryPending`). Giving a record up
    deletes its keyframes too, and so does a scan nothing waits to finalize any more, whichever server it is on. The
    gate counts a kept keyframe as failed (`KeyframeGate.Waiting`) until it is sent. Tests: `KeyframeQueueTests`,
    `PendingFinalizeTests`, `KeyframeGateTests`, and `ScanCaptureQueueTests` against `MockScanServer.Offline` (no answer
    at all), `HoldKeyframes` (an answer that has not come back) and `RequiredToken` (a sign-in), and a second `MockScanServer`
    for a change of server; among them `AWithdrawal_DeletesTheKeyframesWaitingOnTheDevice`,
    `KeyframesOfAWithdrawnScan_AreNeverSent_WhateverACutOffLeft` and
    `ASignIn_SendsTheKeyframesKeptForIt_AndAsksAgainForTheDeletesThatWaitedForIt`.
  - Leaving the app (Control Center, a notification, a call, the screen locking, the Home gesture; on Android the
    permission dialog too) pauses the walk: no keyframe is taken while the app is away (`PausePolicy`). Back within
    `pauseGraceSeconds`, the same session goes on; away longer, the walk ends as Stop ends it, with the frames it sent.
    The grace is 60 s, not measured: Control Center, a notification, Siri or a short call are over well within it.
    iOS and Android stop the player loop while the app is away, so the walk ends when the app is back. The away time
    is the wall clock's; the 5 s drain before the finalize counts only time the app runs. Tests: `PausePolicyTests`,
    and in `ScanCaptureLifecycleTests` `AShortPause_GoesOnWithTheSameSession`,
    `ALongPause_EndsTheWalk_AndTheScanIsSaved`, `APauseForThePermissionDialog_LeavesTheStartGoing` and
    `TheLastKeyframesDrain_DoesNotRunOut_WhileTheAppIsAway`.
  - The screen stays on (`Screen.sleepTimeout`) from Start until the capture is idle, except while the app is away: a
    scan is hands-off for long stretches, and a phone that locks itself pauses the app
    (`TheScreen_StaysOn_FromStartUntilIdle`).
  - A request in flight as the app leaves gets background time on iOS: the capture's own (a session opening, a
    keyframe, the scan's model, a finalize, a delete) and any other sent through its clients, which count what they
    have in flight (`ScanServerClient.RequestsInFlight`). `BackgroundTask` holds a UIKit background task
    (`Plugins/iOS/CompanionCapture.mm`, listed in `ProductPlugins.ProductOnly`) until the app is back or iOS's time
    runs out. Elsewhere it does nothing (`ARequestInFlight_GetsBackgroundTime_WhileTheAppIsAway`,
    `ARequestOnTheCapturesClient_GetsBackgroundTime_WhicheverCodeSentIt`).
  - A scan's model that the server does not have is kept on the device and sent by the app (`IScanModels`, which the
    perception package's `DetectionPinner` implements; `Models`). Before it uploads a model, the finisher records it as
    owed in the session's pending record (`KeepModel`, the record's `model`), and the perception package does the same
    for a walk as it records. So an upload that fails, an app ended meanwhile, or a walk cut off before Stop sends it
    later: while the capture is idle (30 s after the last try ended, and at once when the app is back, though a model
    whose sends keep failing waits out its backoff, below), after a sign-in, and at the next launch, after the session's
    kept keyframes. The finalize naming it follows, and until then the session stays pending (`LastFinalizeFailed`, "not
    finalized yet: ..."; for a change to a scan finalized already, `LastChangesWait` and "your changes wait on this
    device ..."). A session finalized without a model (the server refused it at Stop) has no scan to change: what waits
    for it is the scan's model. Before it sends, it asks `GET /sessions/:id`: a session the server no longer has gets no
    model, and an answer that is not the session's record waits. A failed send (a 5xx, 408 or 429) counts one of the
    model's tries once per run of the app, and so does that question failed by the server itself (a 5xx, 408 or 429
    with an `error`); no other answer counts one, nor does none. Each of these also puts the next one off for twice as
    long, up to 30 minutes; a sign-in, a change of server, a newer copy or the next launch
    sends it at once. A model the server itself refuses (as a keyframe, above, though a 404 is no refusal here), one it
    answers 413 for in whatever words, one that cannot be read, one out of its 10 tries, or one whose server is not
    reached when it has waited too long (below) is given up, and the status says so. Its files stay on the device, and
    the session is finalized without it, or stays as it was when it is finalized already. A model that lands takes the
    place of an earlier copy the record named, which is deleted once a finalize names the new one, as after a resave
    (above). No model of a withdrawn session is sent, and one that lands while the withdrawal runs is deleted; a
    Withdraw also cuts off an earlier scan's model going up with another client. None goes while a resave uploads. A
    resave while a model is owed records the newer copy in its
    place, and one the server refuses for good releases both, and finalizes the session then, unless that would change
    nothing. A change made to the last scan while no resave can run (what waits is going up, the scan's keyframes wait
    for their next try or a sign-in, or its server may not be sent to, below) is kept as a newer copy owed
    (`KeepChangedModel`, which `DetectionPinner.KeepChanges` calls). It brings the next try of what waits at once,
    unless the server is held back or waits for a sign-in, and goes right after it. A session already finalized is
    pending again, and its record notes the copy the session names (`PendingFinalize.Named`). A newer copy kept while an
    older one goes up is sent after it, and the finalize waits for the newer one; the older one is replaced once that
    finalize lands.
    Tests: `ScanCaptureModelTests`, in the perception package `DetectionPinnerResendTests`, and in the Scan app
    `ScanKeptDataTests`.
  - `SendingAllowed` says which servers what is kept on the device may go to. While it says no (the Scan app: a server
    the person withdrew from, until scanning is allowed for it again), the kept keyframes and models wait on the device,
    no earlier scan is finalized there, and `CanResave` is false (`ResaveWithheld`). What waits for such a server does not
    age meanwhile, and has its whole time to go up once it may (`SendingResumes`); its keyframes take none of another
    server's room in the queue.
  - Each session it opens is kept in the settings store (`PendingFinalizeStore`, PlayerPrefs on a device) with what is
    left to do: its id, its server, the model owed for it, the GLB name and counts once the finisher gave them, any
    earlier copy a newer one replaced, which is deleted once a finalize names the newer one (as after a resave, above),
    and, for a scan changed after it was finalized, the copy the session names and when the change was made. A finalize
    of the session that lands clears it, unless it still owes a model, whichever code sent it
    (`ScanServerClient.FinalizeSession`), so a later finalize naming another copy of the scan is not overwritten at the
    next launch. A withdrawal clears it too, and so does the server's own "Session not found". A record cleared because the
    session is finalized or given up moves to a second list (`Withdrawable`), with nothing to send in it, so that Withdraw
    can still delete that scan after a restart. The next scan of the same owner clears its records there. Only the session's own
    finalized record in the reply says that a finalize landed (`ScanServer.IsFinalizedRecord`). A 2xx without it,
    another 404, a 405, a 421, and any 4xx or 5xx without an `error` in JSON may come from something else at the
    address, or from the server's web front while the server behind it is down: they wait, as no answer does.
    A session the system cut off, or whose finalize failed in a way worth trying again, is finalized at the next launch
    (`Configure`, or `SetClient` for a session on another server), or once the person signs in (`RetryPendingNow`,
    which the Scan app calls when its Companion Account signs in). A retry asked for while one runs follows it. This
    run's own scans are left to Stop. A failure the server itself reports (a 5xx, 408 or 429 with an `error`) uses one
    of 10 tries, and only the tenth gives anything up, however old the record is; no answer, one not its own or a
    sign-in (401, 403) uses none, as the server may be out of reach or the person signed out. A finalize or a model
    uses a try at any age, and for a model's upload any 5xx, 408 or 429 counts, whoever's words it is in (above). A
    send of the waiting keyframes uses one only past 14 days after the record's last write (`MaxAgeDays`), and once in
    a run of the app at most, as an idle capture tries again every 30 seconds (`SettleKeyframes`); when some go up, or
    the server refuses them, or their files are gone, the count starts again. Age alone gives nothing
    up: what waits for the server the app points at is tried first, however old. Past 90 days (`MaxUnansweredDays`), a
    try that gets no answer, or a 5xx, 408 or 429 in words not the server's (its web front, while the server is down),
    ends it (`GiveUpAfterTry`): what waits takes room from new scans, so it does not wait for ever. A sign-in never
    ends a record, and neither does anything else something answers in the server's place, such as a network's sign-in
    page. A record on a server the app no longer points at, or of another owner, cannot be tried, and is given up after
    those 90 days. A
    record given up takes the keyframes it kept on the device with it. One still owing its model gives up the model
    alone, and has as long again to be finalized without it, unless its session names the copy it had already: then
    nothing is left to do. While its keyframes wait, the model is not sent again, as they go first; it is still the
    first to go, and they have their days and tries again after it. The status says what a retry gives up, and how many
    kept keyframes of an earlier scan were refused or unreadable, and goes on saying it, before what follows, until the
    next Start (a refusal of Start itself comes first); what is given up while a scan runs is said once it has ended.
    The Scan app shows this beside its own notices (`GivenUp`). The queue keeps up to eight pending records.
    At capacity, a new scan can replace only the oldest record for the same owner with no local model or waiting
    keyframes. The queue checks the frame files as well as the count, since a write can be interrupted between them.
    If all slots are protected, Start refuses a new scan. Finish pending uploads on the original accounts and servers first,
    or delete the held ones (`DeleteHeldScans`).
    Existing sessions can still update their records while the queue is full.
    Tests: `PendingFinalizeTests`, in
    `ScanCaptureQueueTests` the `AScanThatWaited…` and `AScanTheServerFails…` ones, `AScanGivenUpAtItsTenthTry_…`,
    `ManyTriesInOneRun_…` and `KeyframesThatGoUp_…`, and in `ScanCaptureLifecycleTests`
    `AScanCutOffByTheSystem_IsFinalizedAtTheNextLaunch`, `AFinalizeThatFails_IsSentAgainAtTheNextLaunch_NamingItsModel`,
    `AFinalizeThatLandsLater_LeavesNothingForTheNextLaunch_WhicheverCodeSentIt`,
    `AResaveAfterAFinalizeRefusedForASignIn_LeavesNoFinalizeForTheNextLaunch`,
    `ASessionTheServerNoLongerHas_IsForgotten`, `ASessionOnAnotherServer_WaitsForThatServer`,
    `ARetryDuringARun_LeavesThatRunsOwnScanAndItsFailedFinalize`,
    `RetryPendingNow_AfterASignIn_FinalizesWhatTheLaunchCouldNot`,
    `ARetryAskedForWhileOneRuns_RunsOnceMore_WhenThatOneEnds` and `AWithdrawnScan_IsNotFinalizedAtTheNextLaunch`.
    Which changes of the account are a sign-in that retries is the Scan app's (`ScanApp.SignInWatch`):
    `ScanSignInRetryTests` (EditMode), and in `ScanAccountPageTests`
    `ASignIn_AsksTheCaptureToRetry_AndASignInOnAnotherServerAsksAgain` and
    `AKeptSignIn_CheckedAtStart_AsksTheCaptureForNoRetry`. `ScanCaptureLifecycleTests` and `ScanAccountPageTests` are
    PlayMode tests: `tools/gate.sh` runs the first, which is in the iPhone category, and both with `GATE_PLAYMODE=all`
    (Running the tests, below).
  - A withdrawal keeps each delete in the settings store (`PendingWithdrawalStore`, PlayerPrefs on a device) before it
    sends it, and asks again until the delete route's own answer confirms it: 200 with `ok` and what it deleted, or 404
    naming what is not there ("Scan not found", "Session not found"). Any other 2xx or 404, a 405, a 421, and a 4xx
    without the server's `error` in JSON (a server without the route, or one older than that answer's shape, something
    else at the address) confirm nothing: the delete is kept and asked again only at a launch, a change of server, a
    sign-in or when the app is back, and the status says so. A session's delete answered without the list of its scans (a server
    from before that list) deleted the frames only: it is not asked again, and the status says the server is too old to
    say whether a model made from them is left, also when that scan's other deletes confirm later. A delete may take
    30 s (`UploadPolicy.DeleteTimeoutSeconds`): the Scan server first asks the jobs working on the scan to stop and
    waits 5 s for them. A 202 means the server took the delete and deletes once those jobs have ended, so it is asked
    again until the answer is 404. A 409 with `restored: true` means the server put back the scan that a recent upload
    replaced. Withdrawal keeps asking until deletion is confirmed, including after restart
    (`ScanContractTests.RestoringAReplacedScan_KeepsTheWithdrawalAcrossRestart_UntilDeletionIsConfirmed`).
    The app retries on no answer, 408, 409, 429 and 5xx. The first retry comes after 0.5 s and the wait doubles up to a
    minute while the app runs. It also retries at the next
    launch (`Configure`, or `SetClient` for a delete on another server). A delete waiting for a sign-in (401, 403) is
    asked only then, when the app is back, and once the person signs in (`RetryPendingNow`, which also ends the wait of a
    loop asking that server's other deletes), as each 401 may open the sign-in page; any other 4xx of the server's own is
    not asked again, and the status says so.
    None is given up for its age or its number of asks; past 64 kept, the oldest is dropped and the log says so. A
    finalize left for a withdrawn session is never sent. Until its server confirms, `WithdrawalStatus` (on the Scan
    app's Settings) says what waits and why, and no status says the scan is deleted. A delete is asked only for the owner
    that kept it. Withdrawn after the sign-in changed, the status says that nothing is deleted yet and which sign-in it
    takes, and `WithdrawalStatus` counts the deletes of other owners without naming them. A delete kept before deletes had
    an owner (2026-12-29) is asked for with whatever uses its server now: the server refuses a sign-in that may not
    delete the scan, and the delete waits on. Tests: `PendingWithdrawalTests`,
    and in `ScanCaptureLifecycleTests` `AWithdrawalRightAfterStop_IsConfirmedOnlyOnceTheUploadsJobsHaveEnded`,
    `AWithdrawalRefusedWhileAJobRuns_IsAskedAgainUntilItGoesThrough`,
    `AWithdrawalSomethingElseAnswers_IsKept_UntilTheServerConfirmsIt`,
    `AWithdrawalSomethingElseAnswers_IsAskedAgain_WhenTheAppIsBack`,
    `AWithdrawalAsTheScansReplyComes_DeletesTheScanTheServerStored`,
    `AWithdrawalWhileOffline_GoesThrough_WhenTheServerAnswersAgain`, `AWithdrawalWhileOffline_IsSentAtTheNextLaunch`,
    `AWithdrawalWhoseScansReplyIsLost_DeletesTheScanWithTheSession`, `ADeleteOnAnotherServer_WaitsForThatServer`,
    `AFinalizeLeftBesideAWithdrawal_IsNeverSent`, and in `ScanCaptureQueueTests`
    `ASignIn_SendsTheKeyframesKeptForIt_AndAsksAgainForTheDeletesThatWaitedForIt` (`MockScanServer` answers 202 while
    `HoldJobs` is set, 409 after `RefuseNextDeletes`, 401 to a token other than `RequiredToken`, and nothing while
    `Offline`; it holds a stored scan's reply while `HoldUploadReplies` is set, and with `?withScans=1` a session's
    delete takes the scans whose sidecar names the session).
  - On an iPhone, Start asks AVFoundation for the camera (`CaptureProfile.IosCamera`, through
    `Plugins/iOS/CompanionCapture.mm`) before a session opens: a refused camera opens none, and the status says how to
    allow it. Unity's `Application.HasUserAuthorization` is not used: it answers for the camera only in a player that
    uses `WebCamTexture`. Tests: `ContractTests.TheIphone_AsksForItsCamera_BeforeASessionOpens` and
    `ScanCaptureFlowTests.ARefusedCameraOnAnIphone_OpensNoSession_AndSaysWhy`, which stand in for the plug-in's
    answer; device check 11 is the plug-in's own.
- **`XrPlatform`** reaches what only one vendor's provider does without referencing it. `Runtime/Quest`
  (`Companion.Capture.Quest`: Android and the Editor, Quest Scan builds only) fills it with Meta OpenXR's scene capture
  (Space Setup, `MetaOpenXRSessionSubsystem.TryRequestSceneCapture`) and display refresh rates, so the iOS and other
  Android builds compile without Meta's assembly.
- **`CaptureProfile.ScenePermissions`** is what the room's scene model needs:
  - Quest: `com.oculus.permission.USE_SCENE`;
  - Aura: `android.permission.SCENE_UNDERSTANDING_COARSE` and `_FINE`. The rig asks for `HAND_TRACKING`, as in the other
    apps.

  The app asks for them before it starts the scene managers, and again at Start, after the camera, for any nobody
  answered. The Aura asks for `CAMERA` at Start scan, as the other devices do.
- **Frame sources** (`IFrameSource`):
  - `ArCpuImageFrameSource`: AR Foundation's CPU image. The runtime converts it whole to RGBA off the main thread
    (`XRCpuImage.ConvertAsync`), and a worker averages it down to a 1280 px long edge (`FrameResampler`: the runtime's
    own downscale takes the nearest pixel), turns it upright for a phone's orientation and encodes it, in buffers kept
    from one keyframe to the next. Where a runtime has no `ConvertAsync`, or three of its conversions in a row fail,
    take over 2 s of the app's running time or give data that cannot be read, the rest of the scan converts on the main
    thread (`ConversionPolicy`). Its intrinsics are `ARCameraManager.TryGetIntrinsics`, rescaled and turned with the
    pixels (`CpuImageFrame`). When it starts, before the session is opened, it asks for the camera configuration
    `CameraConfigurationChoice` picks with `FrameSize.PickConfiguration`: the sensor's aspect, then the smallest image
    that reaches 1280 px, keeping the one that runs when it has that size. ARKit keeps its 4:3 1920 x 1440 (its 16:9
    formats are crops); ARCore's default CPU image can be 640 x 480. Keyframes wait until the choice is made, and after
    a switch skip images of the old size for up to 2 s. A phone takes no keyframe for half a second after it turns
    (`OrientationSettle`), and the screen still turns with it.
  - `WebCamFrameSource`: `WebCamTexture` (the Aura's camera 0), turned the right way, intrinsics from Camera2. Its
    `WebCamTexture` code is compiled only into Aura builds and the Editor (`UNITY_EDITOR || COMPANION_DEVICE_AURA`):
    Unity adds the CAMERA permission and the camera features to any Android player that uses `WebCamTexture`, and its
    webcam code to any iOS player, so the PICO build, which opens no camera, would otherwise declare one.
  - `PlaceholderFrameSource` (`PlaceholderFrameSource.cs`): generated frames, for the Editor and for checking the upload path.
    The whole file is compiled only into the Editor (`UNITY_EDITOR`), so no player build has the source.
- **`Camera2Facts`** reads a camera's Camera2 characteristics over JNI (lens pose, calibration, focal lengths, sensor
  sizes, and Meta's `com.meta.extra_metadata.*` keys), for the Quest's lens offset and the Aura's intrinsics.
- **`DevicePose`** is the camera's pose in the XR Origin's world: the AR camera on a phone, the centre eye composed with
  the lens offset on a headset. Tracked while ARCore or ARKit tracks, or while OpenXR reports the head's position and
  rotation.
- **`ScanServerClient`** takes its address from Companion Core's `ServiceEndpoints`, so a release build only sends to
  https. A `POST /sessions` reply without a `sessionId` is refused: the Scan server's web front answers unknown routes
  with its `index.html` and a 200. For the Scan app's Place page it also reads the server's Places (`ListPlaces`:
  `GET /projects`) and where a scan is on Earth (`GetScanGeoPose`: `GET /worlds/:slug/scans/:scanId/geo-pose`, the map
  editor's route, the scan named by its uploaded file name). `ScanServer.TryParsePlaces` and `TryParseScanGeoPose` read
  the replies into `ScanPlace` and `ScanGeoPose` (the heading from true north, as the route gives it), and
  `ScanServer.WorldSlug` names a Place's world as the server does (`ScanPlaceTests`, `ScanPlaceRequestsTests`).
  Neither route is in the contract fixtures yet: the Place itself goes in the sidecar's `projectId`, which is.

The Quest lens maths was checked against Meta's MR Utility Kit 209 (`PassthroughCameraAccess.MakeLensOffset` and
`GetCameraPose`, read from another project's package cache): the same Z mirror, inverse and half turn about X, and the
same head-then-lens composition. One difference stays: MRUK pairs each image with the head pose at the image's own
timestamp, which Unity's Meta OpenXR CPU image path does not expose, so the scanner takes the head pose of the frame in
which it reads the image. The lag is a few tens of milliseconds of head motion.

## Device checks

None of this has run on a device. Each check answers what the code cannot.

1. **Quest 3, frames.** With "Camera Image Support" on, the log shows `[scan] CPU image WxH, converted ... off the main
   thread ...` (expect 1280 x 960 or 1280 x 1280; "on the main thread" with a warning before it means Meta's provider
   has no `ConvertAsync`, which costs frame time but not frames; a later warning that the conversion off the main
   thread "failed 3 times in a row" names the last failure) and `[scan] passthrough camera: camera 50 ...` with a
   lens pose. Without it, Start reports "no CPU image yet". A keyframe JPEG must be upright and the colours right (Meta
   notes a one-time RGB swap after a fresh OS flash: reboot).
2. **Phones, orientation.** Scan in portrait and in landscape: every keyframe upright, and `fx`/`fy` swapped between
   the two. A tablet whose camera is mounted another way needs its own `CpuImageRotationDegrees` entry. Turn the phone
   while it scans: the log shows `[scan] the phone turned (Portrait to LandscapeLeft): keyframes wait 0.5 s` (the
   orientations it turned between), and the first keyframe after it is upright with a pose turned the same way. If it
   is not, `OrientationSettle.DefaultSeconds` is too short. In `keyframes.jsonl` the keyframes before and after the
   turn have the same `epoch`; one that goes up at the turn means the pose turned outside the half second
   `TrackingEpochs.DisplayTurned` allows for it (the iPhone plan's UT-13).
3. **Aura, camera 0.** The log shows `[scan] camera ... of N` and `[scan] frame WxH, rotation R, mirrored M`, and the
   Camera2 facts line. If WebCamTexture lists no camera, the next step is a Camera2 plugin behind `IFrameSource`, as the
   Aura probe reads it.
4. **Pose sign, all headsets.** Walk toward a wall: `pose.position.z` in `keyframes.jsonl` decreases. Turn right 90°:
   the forward (-Z) swings toward +X.
5. **Lens offset, Quest.** A keyframe's pose should be about 5 cm forward of and below the head; `poseSource` is
   `head+lens`. A wrong sign shows as a reconstruction that drifts with head rotation.
6. **PICO 4 Pro.** Start keeps `poses.jsonl` under `scan-sessions/local-*/`; nothing is uploaded.
7. **Withdraw.** The session's frames are deleted on the server (200), and a repeat returns 404. After a finished scan,
   the uploaded scan is deleted too (`DELETE /scans/:filename`). Withdraw right after Stop, while the server's jobs
   still work on the scan (UT-11's second case): the deletes answer 202, Settings says the withdrawal is not confirmed
   yet, and once the jobs have ended the next ask gets 404 and the status says the server confirms the frames and model
   are deleted; the server then holds no GLB, sidecar or frames of the session. In flight mode, the same once the phone
   is back online, or at the next launch.
8. **Quest 3, first run.** With the headset camera granted at the first Start scan, frames arrive without restarting
   the app (`[scan] restarted the camera after the headset camera permission was granted`), and passthrough comes back.
9. **Quest 3, keyframe facts.** `keyframes.jsonl` lines carry `camera: "left"`, `imageTimestamp`, `frameTimestampNs`,
   `headPose`, `lens`, `trackingState`, `battery` and `thermal`; check the thermal values change on a warm headset.
10. **Recentre.** Holding the Meta button to recentre during a scan moves `epoch` on by one in the next keyframe.
11. **iPhone, camera refused.** Refuse the camera at the first Start scan: the status asks to allow the camera, and the
    server has no new session.
12. **iPhone, screen on.** With Auto-Lock at 30 s, a scan left hands-off for 60 s is still recording; once it is
    stopped, the phone locks as usual.
13. **iPhone, leaving the app.** Control Center for 3 s, or a short call: the scan goes on in the same session ("back
    after N s"). In the background for more than a minute: the scan ends when the app is back, and is saved. Swipe the
    app away while the scan is being saved: the next launch finalizes the session ("finalized now: session ...").
14. **Quest 3, headset off.** Take the headset off for 10 s during a scan and put it back on: the scan goes on in the
    same session (`[scan] back after N s` in the log). Off for 90 s: the scan ends when it is back on, and is saved.
15. **Aura, first run.** With the camera not yet allowed, Start scan says in the glasses that it waits for the camera
    permission and that the prompt may be on the puck's own screen; allowed there, the scan starts. Left unanswered for
    60 s, it says the permission was not answered (not refused), and the next Start waits for it again.
    Both assume that taking the headset off pauses the app (`OnApplicationPause`); with no "back after" line, it only
    lost focus, and the walk was not paused.
15. **Android phone, Home.** The Home gesture for 3 s during a scan: the same session goes on ("back after 3 s"), and
    the screen stays on while the scan records once the app is back.
16. **Aura (`WebCamTexture`), away and back.** Leave the app for a few seconds during a scan: the camera gives frames
    again when it is back, and the keyframes go on in the same session.
17. **iPhone, intrinsics per frame.** The session's `keyframes.jsonl` lines carry `intrinsics.source: "runtime"` and
    `intrinsics.perFrame: true`, and `fx` moves a little from frame to frame as the lens refocuses.
18. **Scene source, each device.** The uploaded scan's sidecar (`scans/<file>.json` on the server) has
    `sceneGraph.source` `arkit` from an iPhone, `arcore` from an ARCore phone and `meta-openxr` from a Quest 3, and each
    plane's `source` says the same (the perception package's `SceneGraph.SourceForLoader` reads the active XR loader).
19. **Sign-in ended before a large upload.** With sign-in on, stop a scan whose GLB is tens of megabytes, and before
    its upload starts restart the server with the account off `PORTAL_OIDC_ALLOWED_EMAILS` (whoami then answers 403)
    or with another `SESSION_SECRET` (401). Whether the upload sees the guard's 401 or gets no answer twice (the app then
    asks `/authenticate/status` and `/authenticate/whoami`), the sign-in page opens and there is no third attempt.
20. **A scan upload whose reply is lost.** Turn Wi-Fi off just after the server has stored a large scan (its GLB is in
    `scans/`) and before the phone has the reply, and on again a few seconds later: the retry gets the first reply, the
    server logs `... was sent again with the same key and bytes: answered as before, nothing stored`, and `scans/` holds
    one copy.
21. **macOS viewer, a session with a gap.** Delete one `kf-NNNNN.jpg` from a session's folder on the server, as a
    failed upload leaves it, and open the session in the viewer: every thumbnail shows a frame, none is left empty.
22. **Phones, camera configuration.** At Start scan the log lists the camera configurations. On a recent iPhone it is
    `[scan] camera configuration kept: ...` with 1920x1440 marked running, then `[scan] CPU image 1920x1440, converted
    at 1920x1440 off the main thread, averaged down to 1280x960`; the keyframe JPEGs are 960 x 1280 in portrait and show
    as much of the room above and below as the camera view does. On an ARCore phone, `[scan] camera configuration ...
    asked for` names one of at least 1280 px, 4:3 where there is one, before the first keyframe. Fine detail (a
    bookshelf, a tiled floor) shows no jagged edges or moiré.
23. **iPhone, network lost.** Turn on Airplane mode for 30 s during a scan: the status says keyframes are kept on this
    device, and the walk goes on. Turn it off: they go up, and `keyframes.jsonl` has every index once. Stop with
    Airplane mode on: "not finalized yet"; turn it off and come back to the app: the scan is finalized. Swipe the app
    away instead: the next launch sends them, then finalizes. Stop with the Mac asleep (no answer at all), then point
    Settings at another server and press Start: a session opens there at once, and the kept keyframes wait for the
    first server. With sign-in on, end the phone's sign-in on the server during a scan (restart it with another
    `SESSION_SECRET`): the keyframes are kept, the sign-in page opens once, and Stop says "once the server takes your
    sign-in"; sign in again in the app: they go up at once and the scan is finalized, without waiting 30 s.
24. **iPhone, heat.** `keyframes.jsonl` lines carry `thermal.status` (0 on a cool phone) and no `headroom`; on a phone
    warm enough for iOS's "serious" state the status is 3.
25. **iPhone or iPad with LiDAR.** The log says `[scan] the AR runtime measures: scene depth and room mesh`; each
    keyframe goes with a `depth` PNG (256 x 192, turned with the picture) whose `meta.depth.source` is
    `arkit-scene-depth`, and the scan's sidecar carries the room mesh, built only while the scan records (`[scan]
    building the room mesh: a scan records`, then `no longer building` at Stop). The map is 4:3, so it goes only with
    a 4:3 camera image: with a 16:9 ARKit camera format every keyframe goes without it, and its `depthMissing` says the
    map is not the picture's shape. An iPhone without LiDAR says `camera only` and sends neither.
26. **Quest 3, Space Setup.** A release build shows Space Setup on the main panel (code stripping left it out until
    2026-12-30). Press it while no scan runs: the log shows `[scan] Space Setup requested` and the headset's own set-up
    opens. Add a table there, delete another piece of furniture and come back: the real room and the panel are in view
    again, the log shows `[scan] restarted the scene managers after Space Setup`, the panel no longer says that Space
    Setup is starting, and its Room line counts the new layout without a restart of the app. Leave the set-up half-way
    as well: the panel works and the room is the one the headset kept. While a scan records the button is grey. The
    next scan's sidecar has `sceneGraph.roomSetup.started: true` and `xr.supportedRefreshRatesHz`.

## Running the tests

In the Editor: Test Runner > EditMode > `Companion.Capture.Tests`. Outside Unity, with the .NET 8 SDK and a Unity 6000.6
install (for its NUnit):

```
Packages/com.companionintelligence.capture/Tests~/DotNet/run.sh [filter]
```

`TestRunner.cs` there is a small NUnit runner that uses the NUnit the Editor ships, so both runs use the same framework.

`Tests/PlayMode` (`Companion.Capture.Tests.PlayMode`) runs in the Editor against `MockScanServer`, a Scan server on a
loopback port: `ScanCaptureFlowTests`, `ScanCaptureLifecycleTests`, `ScanCaptureQueueTests` and
`ScanCaptureArDepthTests` run `ScanCapture`, and `ScanServerTokenTests` and `ScanPlaceRequestsTests` send
`ScanServerClient`'s requests themselves. The Scan
app's `Tests/PlayMode` (`Companion.Apps.Scan.Tests.PlayMode`) loads the app's scene as each device and goes through its
pages, among them the consent page (`ScanConsentPageTests`, which also checks that the longer `/detect` page fits the
Quest 3 hand panel) and the Companion Account page (`ScanAccountPageTests`). After the EditMode tests `tools/gate.sh`
runs the PlayMode tests in the `iPhone` category, and every one with `GATE_PLAYMODE=all` (`Assets/Build/README.md`, The
gate and the tests). To run these two assemblies alone: Test Runner > PlayMode, or, with no Editor open on the project
and no other Unity job running on the Mac,

```
"$UNITY" -batchmode -projectPath . -runTests -testPlatform PlayMode \
  -assemblyNames "Companion.Capture.Tests.PlayMode;Companion.Apps.Scan.Tests.PlayMode" \
  -testResults Builds/scan-playmode-results.xml -logFile Builds/scan-playmode.log
```

where `UNITY` is the Editor that `ProjectSettings/ProjectVersion.txt` names, as `tools/gate.sh` finds it.
`-assemblyNames` takes a list separated by semicolons. The project's other PlayMode assemblies
(`Companion.Core.Tests.PlayMode`, `Companion.Avatar.Tests.PlayMode` and `Companion.Apps.Compass.Tests.PlayMode`) run the
same way, by name.

`ScanContractTests` (here) and perception's `ScanSidecarContractTests` build each request of a scan with the app's own
code and hold it to `Tests/Fixtures~/scan-contract`, a copy of Companion-Scan's `tests/fixtures/scan-contract`, field by
field; they read the contract's replies with the app's parsers. Companion-Scan tests its server against the same files.
After a change there, `tools/sync-scan-contract.sh <Companion-Scan checkout>` copies the folder and prints what changed.
With `COMPANION_SCAN_DIR` set to a Companion-Scan checkout, the capture tests also check that the copy is the checkout's,
byte for byte but for line endings: the copy has LF, and Git for Windows gives the checkout CRLF. To check from the other direction, run the following from the Unity root with the same variable set.

```sh
export COMPANION_UNITY_DIR="$PWD"
(cd "$COMPANION_SCAN_DIR" && node --test tests/unit/server/scan_contract.test.ts)
```
