# Builder

`Companion.Build.CLI.Build` builds any product for any device (the repo README has the contract):

```
Unity -batchmode -quit -projectPath . -buildTarget <Android|iOS|StandaloneOSX> \
  -executeMethod Companion.Build.CLI.Build -product <scan|avatar|compass> \
  -device <quest3|pico4pro|aura|steamframe|android|ios|macos> -out <dir> \
  [-development | -debugSigning] [-versionName 0.2.4] [-versionCode 32] [-appBundle]
```

`tools/build.sh <product> <device> <out> [options]` runs the same command with the right `-buildTarget`, and runs it a
second time when the first run changed the package set (exit code 3, see below). An Android build needs either its
release key and version ([A release](#a-release)) or, for a test, `-debugSigning` or `-development`.

| Exit code | Meaning |
| --- | --- |
| 0 | Built. |
| 1 | The build failed. `<out>/companion-<product>-<device>.build.json` says why. |
| 2 | Bad arguments, or a release for Android without its key or its version. |
| 3 | This device needs a vendor package the manifest does not hold (or must not hold). The manifest was changed; run again. |

Every run writes `<out>/companion-<product>-<device>.build.json`: the result, the artifact, its size and sha256, the
commit it was built from (with `+changes` when the project differed from it), the package's version and number, who
signed it, the first errors, the XR set-up, the OpenXR validation lines and what the build is known to lack.

## A release

**The key.** A release for Android is signed with the app's own key, which the builder takes from its environment only
(`ReleaseOptions`, `AndroidReleaseTests`):

| Variable | Value |
| --- | --- |
| `COMPANION_ANDROID_KEYSTORE` | The keystore file. Keep it outside the repository. |
| `COMPANION_ANDROID_KEYSTORE_PASSWORD` | The keystore's password. |
| `COMPANION_ANDROID_KEY_ALIAS` | The key's name in the keystore. |
| `COMPANION_ANDROID_KEY_PASSWORD` | The key's password, only when it is not the keystore's. |

Without them the builder stops before it builds and names what is missing. For a test, `-debugSigning` has Android's
debug key sign instead: stores refuse that, and it cannot replace an installed release, which Android updates only with
the same key. A `-development` build always has the debug key.

The builder signs the finished package with Unity's own Android tools (`AndroidSigner`: apksigner for an APK, jarsigner
for an app bundle), which read the passwords from the environment. Unity's own signing stays off, because it writes them,
readable, into the Gradle project it keeps in `Library`.

**The version.** `-versionName 0.2.4 -versionCode 32` set the package's version for one build. The project keeps its
0.1.0 (1), which is no release's, so a signed release without numbers of its own stops. A `ProjectSettings.asset` staged
for a release (companion-compass's `scripts/compass-release.mjs --unity`) counts as its own. A store takes each version
code once, and a device installs none lower than the one it has. An iPhone build takes `-versionName` and
`-buildNumber`.

**Google Play.** `-appBundle` makes the `.aab` that Google Play asks for, with `-device android` or `-device aura`. It
gets an APK's checks, on the APK that bundletool makes from it. A build replaces what the same product and device have in
`-out`, an APK an app bundle too and the other way round: give each its own folder to keep both.

**The record.** `version` and `buildNumber` are read from the package, `signing` is `release` or `debug`, and
`signerSha256` is the certificate's fingerprint, to compare with the store's. The build fails when the package's version
is not the one given, or when a release has another signer than one release key.

## What a build sets

`BuildMatrix` holds the 21 profiles. Per device: the XR loader, the OpenXR feature groups and features, the Android
SDK levels, graphics API and activity; per product: the app id `com.companionintelligence.<product>.unity`, the name
("Avatar Unity", "Compass Unity" and "Scan Unity", told apart from those products' other apps on a device; Scan's macOS
build is "Scan Sessions") and the icon. Android gets the icon as an adaptive icon (`AdaptiveIcon`), Unity 6's only kind
there: Unity does not use the default icon on Android, so without one the APK shows Unity's cube. Each Android build
writes the two layers to `Assets/Build/Icons/Generated/`, which Git ignores. The product and device defines go in
through `extraScriptingDefines`.
`SettingsSnapshot` puts `ProjectSettings.asset` and `Assets/XR` back after every build, so `git status` stays clean.

**Backups.** Every Android build sets `android:allowBackup="false"` and names extraction rules that leave out every file
(`BackupManifestPatcher`), so that neither a cloud backup nor a transfer to a new phone copies what an app keeps, such as
scans that wait for their upload and Compass's positions. The builder reads the finished package and fails one that
allows either (`backup` in the record, `BackupTests`). Meta's Cloud Backup builds on Android's and is on for every app;
[its page](https://developers.meta.com/horizon/documentation/unity/ps-cloud-backup/) does not say whether it respects the
manifest, so switch off **Enable Automatic Cloud Backup** for each Quest app as well (Developer Dashboard > Development >
Cloud Storage).

| Device | Route | Loader | Notes |
| --- | --- | --- | --- |
| quest3 | Meta OpenXR | OpenXR | Meta Quest feature group: session and passthrough only; Touch, Touch Plus, hands. minSdk 32, target 34. |
| pico4pro | Khronos OpenXR (default) | OpenXR | Local testing only. The builder adds the immersive-HMD category, `pvr.app.type` and hands. PICO Store also checks the SDK version. |
| pico4pro | PICO Integration | PXR_Loader | `COMPANION_PICO_ROUTE=integration`: PICO's Integration SDK 3.4.0 is installed for this build only. |
| aura | Android XR | OpenXR | Android XR feature group: support and session; hand interaction, XR Hands joints, Meta hand aim; the project's see-through feature. Resizeable activity, Run Without Focus. minSdk 30. |
| steamframe | Khronos OpenXR (default) | OpenXR | Lepton Android APK with Touch fallback. Compass adds the Steam Frame Controller profile and Lepton Validation. API 29 minimum, automatic target, IL2CPP, ARM64, Vulkan. |
| android | ARCore | ARCore | OpenGL ES 3, classic activity, minSdk 26 (Unity 6.5 and later refuse lower; ARCore alone needs 24). ARCore required, its depth optional. |
| ios | ARKit | ARKit | Unity writes an Xcode project; `COMPANION_IOS_TEAM_ID` sets the signing team. iOS 17.0 and later; ARKit required for Scan, optional for Compass and the avatar (see below). |
| macos | none | none | Mono desktop test build. |

**Quest hands.** The Quest profile enables XR Hands' joint subsystem, `com.unity.openxr.feature.input.handtrackingsubsystem`.
Since OpenXR 1.19 the old id `com.unity.openxr.feature.input.handtracking` is the OpenXR package's Microsoft Hand
Interaction profile, so the list got no hand joints, no Meta hand aim and no HAND_TRACKING permission. The Aura's list
uses the joint subsystem since 2026-11-30, and the Khronos (PICO) list since 2026-12-30. On that route the builder also
declares hands beside controllers in the manifest, as
[PICO's own OpenXR plug-in](https://github.com/Pico-Developer/PICO-Unity-OpenXR-SDK/blob/main/Editor/PICOModifyAndroidManifest.cs)
does. Hands on a PICO 4 Pro are still to be checked on the headset. PICO's runtime asks for the hands by itself when an app
starts with them and lacks the permission. After a no, the apps start without hands and are used with the controllers,
until the permission is allowed in the headset's settings (core's `HandTrackingPermission`).
Compass on Quest sets `android:installLocation="auto"` for Horizon Store validation. Check the signed APK
with `aapt2 dump xmltree --file AndroidManifest.xml <apk>` and look for `installLocation` with value 0. Scan and Avatar
on Quest set it too: [Meta's store requires it](https://developers.meta.com/horizon/resources/publish-mobile-manifest/) of
every app. Google Play, Android XR, PICO and Steam name no value, so the other builds keep the project's `preferExternal`.

Quest development builds also carry the Meta XR Core SDK (for XR Operator), whose own manifest step
(`OVRGradleGeneration`, callback order 99999) removes the hand-tracking permission and feature, and the overlay
keyboard, unless the SDK's project config asks for them: a development build installed on 2026-11-26 had no hands for
that reason. `QuestHandTrackingManifestPatcher`, `QuestKeyboardManifestPatcher` and `QuestOperatorManifestPatcher` run
after it (order 100000) and put them back.

**Meta's store rules.** `QuestStoreManifest` writes `android:excludeFromRecents="true"` on the start activity of every
Quest build, which [Meta's release manifest page](https://developers.meta.com/horizon/resources/publish-mobile-manifest/)
asks for and Unity leaves out. It then reads the finished APK, and fails the build when that attribute or
`installLocation` auto is missing.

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
- **Hands, in every app.** The app asks for HAND_TRACKING shortly after it starts, until the person answers. After a no it
  does not ask again; rays and pinches go on working, without the hands' outlines and the palm-up menu pinch
  (core's `HandTrackingPermission`).
- **What Scan adds.**
  - Android XR's planes, raycasts and occlusion. The occlusion is the environment depth each keyframe carries, read as on
    Quest.
  - The app asks for SCENE_UNDERSTANDING_COARSE and _FINE when it starts. It asks for CAMERA at Start scan.
  - Camera 0's frames come through WebCamTexture (Companion.Capture).
- `tools/android/README.md` has the Aura and phone builds, what they capture, and their first-run checklists.

**Compass on the Android XR internal track.** The standalone Aura APK uses the Unity
package ID. The [dedicated Play track](https://developer.android.com/develop/xr/package-and-distribute)
for the existing Compass listing uses `com.companionintelligence.compass` and the mobile
Play upload certificate. Stage it from a copy of the Aura release Gradle output. Keep the
Unity namespace, change the launcher application ID and label, select the upload signer,
and build `:launcher:bundleRelease` and `:launcher:assembleRelease`. Never install this APK
over a regular Compass installation for a side-by-side test.

Check the release manifests for the required OpenXR feature and full-space launch mode.
Use Companion Compass's `scripts/check-android-release.sh` with `--expect-native` to check
the package, SDK, signatures and 16 KB alignment. Then compare the assets and native code
with the signed Aura reference using the NDK's `llvm-objcopy` on PATH.

```sh
python3 tools/compare_compass_xr_payload.py aura.apk Compass-XR.apk Compass-XR.aab
python3 tools/test_compare_compass_xr_payload.py
```

The comparison maps the bundle's baseline profiles to their APK paths. It ignores only
the linker build ID in the rebuilt GameActivity library. It does not compare Java code,
signatures or manifest entries. Confirm **Android XR only** in Internal testing before
upload. A saved draft does not give testers access.

**Steam Frame** follows [Valve's Unity guide](https://partner.steamgames.com/doc/steamhardware/steamframe/engines/unity).
The Android player uses the Khronos OpenXR loader with Meta and Android XR feature groups off.
`tools/build.sh compass steamframe ./out/frame` resolves
[Valve OpenXR Utilities 1.1.0](https://github.com/ValveSoftware/Unity/tree/7e842352310fc2cb458ac6b127ce1afc233173a1/com.valvesoftware.openxr.utils)
for this profile only. It enables the Steam Frame Controller profile and Lepton Validation alongside Touch.
The APK includes the package licence at `assets/Valve-OpenXR-LICENSE.txt`. No hand profile is enabled.
See [Compass on Steam Frame](../Apps/Compass/README.md#steam-frame) for the in-headset setup and remaining checks.
Scan and Avatar retain the generic Touch route without Valve's package.

To prepare a local Compass preview with Android SDK build-tools on PATH, build it with `-debugSigning` and run
`python3 tools/stage-compass-frame.py ./out/frame ./out/frame-preview --preview`.
This checks the build record, APK digest, manifest, ARM64 runtime, Valve notice and signature. It writes just
the APK to a new directory in [SteamPipe layout](https://partner.steamgames.com/doc/steamhardware/steamframe/apk_upload).
For a build already signed by the publisher, replace `--preview` with `--certificate-sha256` followed by the
expected public signing certificate fingerprint. This rejects Android Debug signatures and development builds.
Staging does not create a Steamworks record or upload anything.

Scan on Steam Frame is pose-only, as on the PICO 4 Pro: `CaptureProfile` reads no camera frames, uploads no keyframes, and
the poses stay on the device (`LocalSessionRecorder`). Valve's docs name no camera feed for apps, so that profile, the
consent words that say the headset gives apps no camera frames, and the display kind are [VERIFY] before a device run. Also
[VERIFY]: hand tracking, the controller profile, and the model string that `BuildIdentity.DetectDevice` would need for a
build made without the builder.

**Compass for PICO Store**

With the publisher's key in the environment ([A release](#a-release)), run
`COMPANION_PICO_ROUTE=integration tools/build.sh compass pico4pro <out-dir> -versionName <version> -versionCode <number>`
in a clean checkout.
This route requires Git. The builder stages PICO Integration 3.4.0 under `.utmp` without its optional
SpatialAudio module, whose editor calls an API removed in Unity 6.6. It uses the SDK's PXR loader and
classic Activity. Without `-versionCode`, the Compass version code is at least 3. The [PICO package rules](https://developer.picoxr.com/document/distribute/app-publish-first-version/)
require SDK metadata for immersive OpenXR builds. The PICO Integration check reads the built APK for
`pvr.sdk.version` or `pxr.sdk.version_code` and a minimum API level no higher than 29.
Compass retains the PXR launcher intent and strips audio recording, system settings writes and
enterprise activation checks from the merged manifest. The builder rejects the APK if any remain.
Use a fresh generated Gradle project when switching from a cached GameActivity build to the classic
Activity. Unity may otherwise retain the previous entry point's Java source.
See `BuildMatrixTests.PicoStore_RequiresAnSdkVersionFromTheIntegrationBuild`.

Before uploading, put the Android build tools on PATH and run this check against the signed APK.
Keep its `.build.json`, which holds the signed APK's SHA-256, beside it. Supply the expected certificate
fingerprint from the publisher's signing record. A successful local Khronos test build lacks the
PICO SDK version required by the store, even when it carries a valid release signature.

```sh
python3 tools/check_compass_pico.py path/to/companion-compass-pico4pro.apk \
  --certificate-sha256 "$PUBLISHER_CERTIFICATE_SHA256"
python3 tools/test_check_compass_pico.py
```

Check the [SDK licence](https://github.com/Pico-Developer/PICO-Unity-Integration-SDK/blob/e0740bf309b26a0b9adae33c506514569bfe5d38/LICENSE.md)
and distribution rights before sharing the APK. Confirm the publisher signature, app ID if present,
controller input and tracking on a PICO 4 Pro before submitting.

**The start-up check.** Unity lists every `[RuntimeInitializeOnLoadMethod]` in the package. Code stripping first drops an
assembly that no scene, asset or other code uses, with its start-up method, and says nothing: Scan's Quest release had no
Space Setup button that way (2026-12-30). Such an assembly needs `[assembly: AlwaysLinkAssembly]`.
`tools/test_start_up_assemblies.py` finds a missing one in the sources, for all 21 builds and without Unity; CI and
`tools/gate.sh` run it. The builder compares the list with the compiled code of every finished Android package and Xcode
project, records our start-up methods in `startUp`, and fails the build when one is gone or the package cannot be
read (`StartUpCodeTests`).

**The shader check.** Avatar loads VRM and GLB files at run time, and UniVRM and glTFast look their shaders up by name.
Unity leaves out a shader that nothing in the build uses, and in the Editor nothing is missing. The avatar's scene
therefore refers to `Assets/Apps/Avatar/Config/AvatarImportMaterials.asset`: one material for each shader and set of
keywords that a VRM, or a GLB with metallic-roughness or unlit materials, can need, written by
`AvatarImportMaterialsWriter`. Three things a GLB can have are left out. In a release, one of the older
specular-glossiness materials is drawn without its textures, clear coat looks like a normal surface, and glass
(transmission) may look opaque on a Mac. The other apps do not refer to the asset. The builder looks for the shaders'
names in every finished Avatar package, records them in `importShaders`, and fails the build when one is missing
(`ImportShadersTests`).

**The manifest check.**
- Every Android build records the APK's SDK levels and features beside its permissions (`aapt2 dump badging`):
  `minSdk`, `targetSdk`, `requiredFeatures`, `optionalFeatures`.
- Scan on the Aura and on phones also has `ManifestExpectations`, which name:
  - the permissions the build must declare, and the ones it must not;
  - the features it must require, and the ones it must not require (the Aura has no XR controllers and no ARCore);
  - the highest minSdk its device installs (the Aura's puck runs API 34).
- A miss fails the build and is listed in `manifestProblems`.

On Windows, `tools/build.ps1` does what `tools/build.sh` does, in the PowerShell 5.1 that every Windows PC has. The
builder's other options go in `-ExtraArgs`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Product <p> -Device <d> -Out <dir> `
  [-Development] [-ScanServerUrl <url>] [-ExtraArgs "-versionName 0.2.4 -versionCode 32"]
```

`tools/test_windows_scripts.py` runs the PowerShell scripts, and the two release checks that start Android's tools,
against stand-ins for Unity, adb and those tools. It needs Windows; elsewhere it checks only that Git gives the shell
scripts the line endings Bash needs.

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
- **Version and build number** (`IosProject.TryVersionAndNumber`). The version is `-versionName`'s, else Player Settings'
  (`0.1.0`, the three apps alike). The build number is `-buildNumber <n>` on the command line (the Unity workflow passes the commit count
  it takes on the runner), else `COMPANION_BUILD_NUMBER` from the builder's environment, else the project's commit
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

Every macOS app gets the licence notices the same way and is signed again, with Unity's own signer. A Mac editor always has it; a Windows or Linux editor only when it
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
- **Licence notices.** Every package carries `third-party-notices.txt` in its streaming assets: the notices of the code
  and content by others that the product has on that device, each read from the code's own file or package
  (`ThirdPartyNoticesWriter.All`). All three apps show it on a page (core's `LicencesPage`): Compass and Avatar from
  Settings, Scan from Help on a phone and from Settings on a headset. The build fails when a notice is missing or the
  package holds other notices than its own (`notices` in the record, `ThirdPartyNoticesTests`). Add an entry there and to
  `THIRD_PARTY_NOTICES.md` with each new piece of third-party code or content.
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
category, then one build (Scan on quest3 unless `GATE_PRODUCT` and `GATE_DEVICE` say otherwise) with the checks above,
signed with Android's debug key.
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
only for its own device's build, and removed again by the run that builds. Examples include PICO's Integration SDK
(`com.unity.xr.picoxr`, from GitHub at `release_3.4.0`) and Valve OpenXR Utilities for Compass on Steam Frame.

## Set-up

`-executeMethod Companion.Build.CLI.Setup` adds AR Foundation's background renderer feature to the URP renderers, makes
the XR settings assets (no active loader: each build assigns its own), and writes the icons and minimal scenes when
they are missing. `Companion.Build.CLI.ListProfiles` logs the matrix.
