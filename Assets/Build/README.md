# Builder

`Companion.Build.CLI.Build` builds any product for any device (the repo README has the contract):

```
Unity -batchmode -quit -projectPath . -buildTarget <Android|iOS|StandaloneOSX> \
  -executeMethod Companion.Build.CLI.Build -product <scan|avatar|compass> \
  -device <quest3|pico4pro|aura|android|ios|macos> -out <dir> [-development] [-appBundle] [-buildNumber <n>]
```

`tools/build.sh <product> <device> <out>` runs the same command with the right `-buildTarget`, and runs it a second
time when the first run changed the package set (exit code 3, see below).

| Exit code | Meaning |
| --- | --- |
| 0 | Built. |
| 1 | The build failed. `<out>/companion-<product>-<device>.build.json` says why. |
| 2 | Bad arguments, or a build that cannot succeed (the record's result is then `Refused`, and nothing is changed). |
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
| quest3 | Meta OpenXR | OpenXR | Meta Quest feature group: session and passthrough only; Touch, Touch Plus, hands. minSdk 32, target 34 (the Meta Horizon Store's). |
| pico4pro | Khronos OpenXR (default) | OpenXR | No PICO code. Unity OpenXR's Khronos loader; the builder adds the immersive-HMD category and `pvr.app.type`. |
| pico4pro | PICO Integration | PXR_Loader | `COMPANION_PICO_ROUTE=integration`: PICO's Integration SDK 3.4.0, installed for this build only. Refused on Unity 6000.6 and later, which it does not compile on (`BuildRefusals`). |
| aura | Android XR | OpenXR | Android XR feature group: support and session; hand interaction, XR Hands joints, Meta hand aim; the project's see-through feature. Resizeable activity, Run Without Focus. minSdk 30. |
| android | ARCore | ARCore | OpenGL ES 3, classic activity, minSdk 26 (Unity 6.5 and later refuse lower; ARCore alone needs 24), target 36 (Google Play's for phones). ARCore required, its depth optional. |
| ios | ARKit | ARKit | Unity writes an Xcode project; `COMPANION_IOS_TEAM_ID` sets the signing team. iOS 17.0 and later; ARKit required for Scan, optional for Compass and the avatar (see below). |
| macos | none | none | Mono desktop test build, for Apple silicon. |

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

**Store packages.**
- `-appBundle` makes `companion-<product>-<device>.aab` instead of the APK, for `aura` and `android` (Google Play).
  Both carry the app's one package name, so one Google Play app needs a different version code for each.
- `-buildNumber <n>` (else `COMPANION_BUILD_NUMBER`) is also an Android build's version code, a whole number from
  1 to 2100000000, and a macOS app's `CFBundleVersion`. Without it, each keeps Player Settings' own.
- A bundle or APK Unity builds is signed with Android's debug key; the workflow signs it again with the store's key.

On Windows, `tools/build.ps1 -Product <p> -Device <d> -Out <dir> [-Development] [-ScanServerUrl <url>]` does what
`tools/build.sh` does.

**iPhone builds** (`IosProject`, review 2026-12-02 U-16: every iPhone build until then said iOS 16.0, build 0, no
`arkit`, and had no ARKit):
- **ARKit.** The ARKit package compiles its runtime and its build steps with `UNITY_XR_ARKIT_LOADER_ENABLED`. Unity's
  editor adds that define when the iOS ARKit loader is switched on in a window, but never in batch mode, so builds
  left out ARKit's plug-in (`libUnityARKit.a`) and built the player with the package's stand-ins for ARKit's native
  calls. `ProjectSettings.asset` keeps the define in the iPhone scripting defines; the editor must start with
  `-buildTarget iOS` (`tools/build.sh` does), and the builder stops an iPhone build in an editor that did not compile
  the steps (`IosProject.PreflightProblem`).
- **arkit in Info.plist.** Per product, the builder sets the ARKit settings' requirement, and the ARKit package's own
  post-build step writes `arkit` into `UIRequiredDeviceCapabilities` from it: required for Scan (a phone without AR
  tracking scans no camera frames), optional for Compass and the avatar (both drop to 3DoF).
- **iOS 17.0 and later** (`IosProject.MinimumVersion`). Xcode 27's SDK builds for nothing older than 15.0 and recommends
  17.0; nothing the apps call needs 18, and every iPhone that runs 17 has ARKit. IL2CPP compiles the player's C++ for
  iOS 11.0 whatever the project says, which gave 566 "no longer supported by libc++" warnings, so `IosProjectPatcher`
  gives IL2CPP's compile step `--compiler-flags="-mios-version-min=17.0"` and raises every target of the Xcode project
  (GameAssembly's stays at 15.0 otherwise).
- **Version and build number** (`IosProject.TryVersionAndNumber`). The version is Player Settings' (`0.1.0`, the three
  apps alike). The build number is `-buildNumber <n>` on the command line (the Unity workflow passes the number it was
  given, else the commit count), else `COMPANION_BUILD_NUMBER` from the builder's environment, else the project's commit
  count (`git rev-list --count HEAD`). There is no count without git, in a shallow clone (its count is its depth, the
  same for every build) or when git refuses the checkout, and git gets 10 seconds before the builder ends it. With no
  number a release iPhone build stops, since App Store Connect takes each number once per version; a development build
  is number 1, with a warning. The builder sets the variable for the rest of its run, so the avatar's own iOS step
  writes the same number, and puts it back after the run.
- **The record.** Every iPhone build records `version`, `buildNumber`, `minimumOs` and its capabilities
  (`requiredFeatures`), and fails when Info.plist lacks the camera text, asks for `arkit` wrongly, has a version or
  build number of 0, or lets a release build send plain http everywhere (`NSAllowsArbitraryLoads`), or when a target,
  or IL2CPP's compile, builds for an iOS older than 17.0, or the project lacks ARKit's plug-in (`IosProjectTests`).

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
(`tools/test_check_isolation.py`). For an iPhone build it also checks what the record does (above): the camera text,
`arkit` for Scan only, a version and build number that are not 0, every target at iOS 17.0 or later, ARKit's plug-in,
and no `NSAllowsArbitraryLoads` in a release build. `tools/build-matrix.sh` runs it on the whole matrix and
`tools/gate.sh` on the gate's build, and both run `tools/test_check_isolation.py`, which needs no build.

## The gate and the tests

`tools/gate.sh` runs the EditMode tests, then `tools/test_check_isolation.py`, then the PlayMode tests in the `iPhone`
category, then one build (Scan on quest3 unless `GATE_PRODUCT` and `GATE_DEVICE` say otherwise) with the checks above.
The EditMode run has every EditMode test, the iPhone's build checks among them (`IosProjectTests`: a generated
Info.plist and Xcode project). The `iPhone` category is what runs as on an iPhone in the Editor: the phone panel and
dock tests as on an iPhone 15 without LiDAR, and one with LiDAR's depth (`ScanPanelPhoneTouchTests` runs for the
Android phone and for the iPhone), the iPhone's consent page with LiDAR and without (`ScanConsentPageTests`), its camera
refusal (`ScanCaptureFlowTests`), the camera image's hold after the phone turns and its conversion and encoding
(`ArCpuImageFrameSourceTests`, `FrameEncoderTests`), the scene depth a LiDAR iPhone sends with each keyframe
(`ScanCaptureArDepthTests`), the capture's pauses and relaunches (`ScanCaptureLifecycleTests`), and the scans' folders
the phone keeps, around an upload refused and taken (`DetectionPinnerFolderTests`, in the perception package; iOS's
backup flag itself is set only on a phone). A test that runs as on an iPhone carries `[Category("iPhone")]`, or its
fixture does, so the gate runs it. `GATE_PLAYMODE=all` runs every PlayMode test instead, another value runs the category
it names, `GATE_PLAYMODE=0` runs none, and `GATE_BUILD=0` skips the build.
The gate fails when a run leaves no results or runs no test.

The PlayMode tests alone, as the gate runs them (with the project closed in the Editor):

```
Unity -batchmode -projectPath . -runTests -testPlatform PlayMode [-testCategory iPhone] \
  -testResults Builds/playmode-results.xml -logFile Builds/playmode.log
```

In the Editor: Window > General > Test Runner, the PlayMode tab, then Run All, or pick `iPhone` in its category list.

## Scenes

A build uses the scenes its product lists in `Assets/Apps/<Product>/build-scenes.txt` (one path per line, the first is
the start scene, `#` starts a comment). Without that file it uses this folder's minimal scene,
`Assets/Build/Scenes/<Product>Minimal.unity`: the rig and an info panel with the product name and device details.

## Vendor packages

A vendor SDK that clashes with others, or that its licence keeps out of the repo, is added to `Packages/manifest.json`
only for its own device's build, and removed again by the run that builds. Today those are the Meta XR Core SDK, for
Quest development builds, and PICO's Integration SDK (`com.unity.xr.picoxr`, from GitHub at `release_3.4.0`), whose
licence forbids reproducing it and which Unity 6000.6 cannot compile. Release builds need no vendor package.

## The GitHub workflow

`.github/workflows/unity.yml`, run by hand (Actions, Unity, Run workflow). Nothing runs on push, and nothing is
uploaded to a store: download the artifacts and upload them yourself. It plans the builds (`tools/ci/plan.py`), runs
the EditMode tests, then calls `unity-leg.yml` once per build, two at a time: Unity builds on Linux (GameCI), and
iPhone and macOS builds are packaged on a macOS runner.

| Input | Values | Default |
| --- | --- | --- |
| product | scan, avatar, compass, all | scan |
| device | quest3, pico4pro, aura, android, ios, macos, all | quest3 |
| android_format | store (APK for Quest and PICO, app bundle for Aura and phones), apk, aab (Aura and phones only) | store |
| sign | sign with the store key or Apple certificate, when all of its secrets are set | off |
| build_number | build number and Android version code, 1 to 2100000000 | the commit count |
| xcode | Xcode for iOS: 26.6 (`macos-26`), 27.1 or 27.2 (`xcode-27`) | 26.6 |
| tests | run the EditMode tests first | on |

| Build | What it makes | Checks |
| --- | --- | --- |
| Quest, PICO | APK, debug signed or signed with that store's key | 16 KB pages; Burst's library (below); target API (Quest 34); version code; not debuggable; permissions; signature (APK scheme v2 or later: Quest always, PICO once signed) |
| Aura, phones | app bundle (or APK), debug signed or signed with Google Play's upload key | 16 KB pages; Burst's library (below); target API (Aura 34 or later, phones 36); version code; not debuggable; permissions; signature (a signed APK: scheme v2 or later) |
| iPhone | unsigned `.ipa` (proves it compiles; cannot be installed), or an App Store `.ipa` | permissions and plug-ins (`check-isolation.py`); bundle id, build number, launch screen, SDK and minimum iOS, privacy manifest; UIScene and export compliance warnings |
| macOS | ad hoc signed `.zip`, or Developer ID signed, notarized and stapled | bundle id, build number, Apple silicon; signature; notary acceptance; warns unless the certificate is from Apple's G2 authority |

**An Android artifact's records.** `companion-<product>-<device>.unity.build.json` is Unity's build record: its
artifact, size and sha256 are those of the package Unity wrote, debug signed, which an unsigned artifact holds as
`...-debug-signed.<apk|aab>` (or `...-debug-signed-no-burst`). A signed artifact holds `...-signed.<apk|aab>` instead,
and `...-signed.json` records that file: its name, size and sha256, the certificate's SHA-256, and the Unity package it
was signed from. When signing fails, the artifact holds the debug-signed package and its label says `signing-failed`.
The checks run on whichever package the artifact holds. Only a signed one must carry Burst's library, a key other than
Android's debug key and, when its repository variable (below) is set, the expected certificate. APK signature scheme v2
or later is likewise asked only of a signed APK, except on Quest, where a debug-signed APK must have it too.

16 KB pages: every 64-bit library's loadable segments are aligned to 0x4000, an APK passes
`zipalign -c -P 16`, and a bundle's config asks for `PAGE_ALIGNMENT_16K`. Google's stricter note about RELRO is only
reported: some of Unity OpenXR's own libraries do not meet it.

**Burst: no Android package from this workflow is ready for a store yet.** The workflow builds Android on Linux, and
Unity's manual lists no Android target for Burst in a Linux editor: such a build goes ahead without Burst
([Burst: building projects](https://docs.unity.com/en-us/engine/6000.6/manual/programming-environment/script-compilation/burst/building-projects)),
so its jobs run unoptimized, where a package built on a Mac carries them compiled in
`lib/arm64-v8a/lib_burst_generated.so`. The workflow looks for that library. Without it a package is not signed (and
`android_check.py --release` fails it), and an unsigned one is named and labelled `no-burst`. Treat none of its Android
packages as ready for a store until a Linux-built one is shown to carry the library. Android does not move to a macOS
runner: GameCI's builder has a macOS path for it, but GameCI tests and documents only macOS and iOS players there, and
GitHub's standard Apple silicon runner has 7 GB of memory, under the 8 GB Unity recommends.

**Unity's outputs.** A leg's Unity job hands its output to the packaging job as the run artifact
`unity-<product>-<device>-<run id>-<attempt>`; for iPhone it is the whole Xcode export, Unity's engine files included.
It is kept for one day, and the run's last job, the only one with `actions: write`, deletes it once the leg has a
package whose label says nothing failed. Running a packaging job again after it is deleted or has expired fails at the
download: run the whole leg again.

**Secrets.** Unity: `UNITY_LICENSE` (or `UNITY_SERIAL`), `UNITY_EMAIL`, `UNITY_PASSWORD`. A build is signed only with
`sign` on and every secret of its row; otherwise it gets none of them, is built unsigned or debug signed, and says why.
With `sign` off no runner is sent a signing secret: only the `signing_secrets` job, skipped then, looks which are set,
and it passes the plan only true or false.

| Signs | Secrets |
| --- | --- |
| Quest | `QUEST_KEYSTORE_BASE64`, `QUEST_KEYSTORE_PASSWORD`, `QUEST_KEY_ALIAS`, `QUEST_KEY_PASSWORD` |
| PICO | `PICO_KEYSTORE_BASE64`, `PICO_KEYSTORE_PASSWORD`, `PICO_KEY_ALIAS`, `PICO_KEY_PASSWORD` |
| Aura and phones | `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`, `ANDROID_KEY_PASSWORD` (Google Play's upload key) |
| iPhone | `IOS_DIST_CERT_P12_BASE64`, `IOS_DIST_CERT_PASSWORD`, `APPLE_TEAM_ID`, and per app an App Store profile: `IOS_PROVISIONING_PROFILE_SCAN_BASE64`, `..._AVATAR_BASE64`, `..._COMPASS_BASE64` |
| macOS | `APPLE_CERTIFICATE` (base64 .p12, Developer ID Application), `APPLE_CERTIFICATE_PASSWORD`, `APPSTORE_ISSUER_ID`, `APPSTORE_KEY_ID`, `APPSTORE_PRIVATE_KEY` (a notary API key) |

A store takes the same Android certificate for every update, so keep each keystore. Optional repository variables
`QUEST_CERT_SHA256`, `PICO_CERT_SHA256` and `ANDROID_CERT_SHA256` make a signed build fail when its certificate is not
that one. The repository is public: anyone signed in to GitHub can download a run's artifacts, and a signed app
carries its certificate and provisioning profile.

The scripts are tested with stand-in tools: `python3 -I -B -m unittest discover -s tools/ci -p 'test_*.py'`, which
the workflow runs first.

## Set-up

`-executeMethod Companion.Build.CLI.Setup` adds AR Foundation's background renderer feature to the URP renderers, makes
the XR settings assets (no active loader: each build assigns its own), and writes the icons and minimal scenes when
they are missing. `Companion.Build.CLI.ListProfiles` logs the matrix.
