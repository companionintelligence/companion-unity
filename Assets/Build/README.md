# Builder

`Companion.Build.CLI.Build` builds any product for any device (the repo README has the contract):

```
Unity -batchmode -quit -projectPath . -buildTarget <Android|iOS|StandaloneOSX> \
  -executeMethod Companion.Build.CLI.Build -product <scan|avatar|compass> \
  -device <quest3|pico4pro|aura|android|ios|macos> -out <dir> [-development]
```

`tools/build.sh <product> <device> <out>` runs the same command with the right `-buildTarget`, and runs it a second
time when the first run changed the package set (exit code 3, see below).

| Exit code | Meaning |
| --- | --- |
| 0 | Built. |
| 1 | The build failed. `<out>/companion-<product>-<device>.build.json` says why. |
| 2 | Bad arguments. |
| 3 | This device needs a vendor package the manifest does not hold (or must not hold). The manifest was changed; run again. |

Every run writes `<out>/companion-<product>-<device>.build.json`: the result, the artifact, its size and sha256, the
first errors, the XR set-up, the OpenXR validation lines and what the build is known to lack.

## What a build sets

`BuildMatrix` holds the 18 profiles. Per device: the XR loader, the OpenXR feature groups and features, the Android
SDK levels, graphics API and activity; per product: the app id `com.companionintelligence.<product>.unity`, the name
("Companion Scan") and the icon. The product and device defines go in through `extraScriptingDefines`.
`SettingsSnapshot` puts `ProjectSettings.asset` and `Assets/XR` back after every build, so `git status` stays clean.

| Device | Route | Loader | Notes |
| --- | --- | --- | --- |
| quest3 | Meta OpenXR | OpenXR | Meta Quest feature group: session and passthrough only; Touch, Touch Plus, hands. minSdk 32, target 34. |
| pico4pro | Khronos OpenXR (default) | OpenXR | No PICO code. Unity OpenXR's Khronos loader; the builder adds the immersive-HMD category and `pvr.app.type`. |
| pico4pro | PICO Integration | PXR_Loader | `COMPANION_PICO_ROUTE=integration`: PICO's Integration SDK 3.4.0 is installed for this build only. |
| aura | Android XR | OpenXR | Android XR feature group: support and session; hand interaction, XR Hands joints, Meta hand aim; the project's see-through feature. Resizeable activity, Run Without Focus. minSdk 30. |
| android | ARCore | ARCore | OpenGL ES 3, classic activity, minSdk 26 (Unity 6.5 and later refuse lower; ARCore alone needs 24). ARCore required, its depth optional. |
| ios | ARKit | ARKit | Unity writes an Xcode project; `COMPANION_IOS_TEAM_ID` sets the signing team. |
| macos | none | none | Mono desktop test build. |

**Quest hands.** The Quest profile enables XR Hands' joint subsystem, `com.unity.openxr.feature.input.handtrackingsubsystem`.
Since OpenXR 1.19 the old id `com.unity.openxr.feature.input.handtracking` is the OpenXR package's Microsoft Hand
Interaction profile, so the list got no hand joints, no Meta hand aim and no HAND_TRACKING permission. The Aura's list
uses the joint subsystem since 2026-11-30. The Khronos (PICO) list still names the old id and needs its own check.
Quest development builds also carry the Meta XR Core SDK (for XR Operator), whose own manifest step
(`OVRGradleGeneration`, callback order 99999) removes the hand-tracking permission and feature, and the overlay
keyboard, unless the SDK's project config asks for them: a development build installed on 2026-11-26 had no hands for
that reason. `QuestHandTrackingManifestPatcher`, `QuestKeyboardManifestPatcher` and `QuestOperatorManifestPatcher` run
after it (order 100000) and put them back.

**Scan on Quest** adds, beyond planes and raycasts: Space Setup's bounding boxes and room mesh, environment depth
(occlusion), display utilities and `XR_EXT_performance_settings`. Feature settings are bools or enums
(`FeatureSetting.Enum`, set by name through reflection): the camera's `cameraImageSupportEnabled` and the planes'
`m_PlaneProviderType = XrFbScene` (Space Setup's planes, with furniture and door and window frames). Meta OpenXR 2.7
decides depth timestamps itself from the extension's version, so there is no setting for them. Quest builds of the
apps that take typing (Scan, Avatar's server addresses in Settings, Compass's typed position) also declare
`oculus.software.overlay_keyboard` (not required) for the system keyboard.

**The Aura.**
- **What every Aura build carries.**
  - The project's own OpenXR feature, `com.companionintelligence.openxr.feature.see-through`
    (`Companion.Core.OpenXR.SeeThroughDisplayFeature`). When the runtime reports the opaque blend mode, the feature asks
    for additive.
  - Without it, Unity OpenXR takes the Aura runtime's first mode, opaque, and the Aura opens the app as VR, with dimmed
    lenses.
  - Android XR's camera feature stays off. Its only uses are passthrough, light estimation and dimming. It has no image
    capture. While no AR Camera Manager runs, it sets opaque.
- **What Scan adds.**
  - Android XR's planes, raycasts and occlusion. The occlusion is the environment depth each keyframe carries, read as on
    Quest.
  - The app asks for SCENE_UNDERSTANDING_COARSE and _FINE, and for HAND_TRACKING, when it starts. It asks for CAMERA at
    Start scan.
  - Camera 0's frames come through WebCamTexture (Companion.Capture).
- `tools/android/README.md` has the Aura and phone builds, what they capture, and their first-run checklists.

**The manifest check.**
- Every Android build records the APK's SDK levels and features beside its permissions (`aapt2 dump badging`):
  `minSdk`, `targetSdk`, `requiredFeatures`, `optionalFeatures`.
- Scan on the Aura and on phones also has `ManifestExpectations`, which name:
  - the permissions the build must declare, and the ones it must not;
  - the features it must require, and the ones it must not require (the Aura has no XR controllers and no ARCore);
  - the highest minSdk its device installs (the Aura's puck runs API 34).
- A miss fails the build and is listed in `manifestProblems`.

On Windows, `tools/build.ps1 -Product <p> -Device <d> -Out <dir> [-Development] [-ScanServerUrl <url>]` does what
`tools/build.sh` does.

**A build's own server.** `-scanServerUrl https://<host>:<port>` (or `COMPANION_BUILD_SCAN_SERVER_URL` in the builder's
environment) writes `companion-build.json` where the player reads its streaming assets, so the build carries the
address and no committed file changes. `BuildOverridesWriter` writes it for each target:

| Target | Where | When |
| --- | --- | --- |
| Android | The Gradle project's `unityLibrary/src/main/assets`, which the APK carries as `assets/` | After Unity generates the Gradle project |
| iOS | The Xcode project's `Data/Raw`, which Xcode copies into the app | After Unity writes the Xcode project |
| macOS | The app's `Contents/Resources/Data/StreamingAssets` | After Unity writes the app. Unity has signed the app (ad hoc) by then, so the builder signs it again; if it cannot, the build fails |

Plain http is refused for a release build. Unity keeps the Gradle project between builds, so a build given no address
removes the file an earlier build wrote. The build record lists the address without its host (`overrides`) and whether
the package carries the file (`overridesInPackage`). It fails the build when the package lacks the address it was
given, holds another, or carries a file the build was not given. Only a build Unity finished is checked, and on
Android only an APK; an exported Gradle project is not.

A macOS app is signed again with Unity's own signer. A Mac editor always has it; a Windows or Linux editor only when it
starts with `-buildTarget StandaloneOSX`, as `tools/build.ps1` does. When the signing fails, the app's signature no
longer covers its files and macOS calls a downloaded copy damaged, so the build fails. Unity only logs an exception
from a post-build step and still reports the build as built, so the builder fails the record for such a problem itself
(`BuildContext.PostBuildProblems`).

Until 2026-12-02 only Android builds got the file, so an iPhone build given `-scanServerUrl` used the committed server,
and the record's field was `overridesInApk`. `BuildOverridesTests` (`Tests/Editor/BuildMatrixTests.cs`) cover each
target's place for the file, the signing again, and the record's checks.

## What each product carries

All three apps build from one project, so code, plug-ins, permissions and purpose strings that one product uses are
kept out of the others' builds:

- **Assemblies.** Product code carries `UNITY_EDITOR || COMPANION_PRODUCT_<X>` as its asmdef define constraint.
  `ProductAssemblyFilter` leaves out of the other players a package assembly that only one product uses (today
  uLipSync, the avatar's).
- **Native plug-ins.** A plug-in that one product uses carries `COMPANION_PRODUCT_<X>` as a define constraint in its
  import settings (its `.meta`), and is listed in `ProductPlugins.ProductOnly`. Unity's player build leaves out a
  native plug-in whose define constraints the build's defines don't meet, and the builder passes the product define
  through `extraScriptingDefines`, so nothing is toggled for a build. Today those are the geo package's
  `Plugins/iOS/CompanionGeoLocation.mm` (Compass) and the capture package's `Plugins/iOS/CompanionCapture.mm` (Scan:
  background time for uploads, camera authorization and thermal state). `ProductPluginGuard` stops any build when a
  listed plug-in has lost its constraint. Every iOS build checks its Xcode project too: the build fails when it names
  another product's plug-in or lacks its own (`productPlugins` in the build record; `ProductPluginTests`).
  Core's `Plugins/iOS/CompanionKeychain.mm`, where every app keeps its sign-in tokens on an iPhone, is the other kind
  (`ProductPlugins.EveryProduct`): it carries no define constraint, the guard stops a build when it has gained one, and
  an iOS build whose Xcode project lacks it fails. Its privacy manifest, `CompanionKeychain.xcprivacy` (it reads
  NSUserDefaults: UserDefaults, CA92.1), is listed there too: the guard checks its import settings the same way, and
  Unity merges it into `UnityFramework/PrivacyInfo.xcprivacy` rather than naming it in the Xcode project.
- **Purpose strings and permissions.** iOS: the location text is Compass's only and the microphone text the avatar's
  only (`UsageText`). Android: Compass's build hooks add the location permissions, and `ProductPermissionPatcher`
  removes RECORD_AUDIO from Scan and Compass.

`tools/check-isolation.py <out-dir>` reads the artifacts of a run and fails when a product carries another's
plug-in (the geo plug-in outside Compass, the capture plug-in outside Scan), purpose string or permission, when
Compass or Scan lacks its own plug-in, when any product lacks the Keychain plug-in, or when an iOS build's
`UnityFramework/PrivacyInfo.xcprivacy` lacks UserDefaults with CA92.1, the Keychain plug-in's reason
(`tools/test_check_isolation.py`). `tools/build-matrix.sh` runs it on the whole matrix and `tools/gate.sh` on the
gate's build, and both run `tools/test_check_isolation.py`, which needs no build.

## Scenes

A build uses the scenes its product lists in `Assets/Apps/<Product>/build-scenes.txt` (one path per line, the first is
the start scene, `#` starts a comment). Without that file it uses this folder's minimal scene,
`Assets/Build/Scenes/<Product>Minimal.unity`: the rig and an info panel with the product name and device details.

## Vendor packages

A vendor SDK that clashes with others, or that its licence keeps out of the repo, is added to `Packages/manifest.json`
only for its own device's build, and removed again by the run that builds. Today that is PICO's Integration SDK
(`com.unity.xr.picoxr`, from GitHub at `release_3.4.0`), whose licence forbids reproducing it.

## Set-up

`-executeMethod Companion.Build.CLI.Setup` adds AR Foundation's background renderer feature to the URP renderers, makes
the XR settings assets (no active loader: each build assigns its own), and writes the icons and minimal scenes when
they are missing. `Companion.Build.CLI.ListProfiles` logs the matrix.
