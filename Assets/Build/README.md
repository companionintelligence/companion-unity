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
| aura | Android XR | OpenXR | Android XR feature group: support and session only. |
| android | ARCore | ARCore | OpenGL ES 3, classic activity, minSdk 24. |
| ios | ARKit | ARKit | Unity writes an Xcode project; `COMPANION_IOS_TEAM_ID` sets the signing team. |
| macos | none | none | Mono desktop test build. |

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
