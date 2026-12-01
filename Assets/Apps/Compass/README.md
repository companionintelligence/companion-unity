# Compass app

Companion Compass in Unity: places and the user's own memories around them, labelled where they are in the world.
This folder holds only what the Compass app uses; the geodesy, placement and place sources are in
`Packages/com.companionintelligence.geo`.

| Path | What |
| --- | --- |
| `Scenes/Compass.unity` | The start scene: one GameObject with core's `CompanionRig` and `CompassApp` (made by `Editor/CompassSceneMaker.cs`) |
| `build-scenes.txt` | The builder's scene list |
| `Settings/` | `CompassSettings` (sources, radius, simulated position) and the app's `ServiceEndpoints` (CI-Server address) |
| `Scripts/` | `CompassApp` (per-device sources and the screens), `PlaceLabel`, `CompassUi`, `LaunchOptions` |
| `Editor/` | Build hooks (Android location permissions and optional features; iOS CoreLocation, CoreMotion and usage string) and the scene maker. The geo package's iOS plug-in comes in by its own `COMPANION_PRODUCT_COMPASS` define constraint |
| `Tests/Editor/` | Edit-mode tests for the build hooks and the launch options |
| `Tests/PlayMode/` | Play-mode tests on a Quest rig pressed with a controller's ray: the sign-in page, and the position and north (the moves, Forget, a typed position, Home's messages, the list fitting the panel) |

## Per device

| Device | Position | North | Notes |
| --- | --- | --- | --- |
| Android phone or tablet | GPS and network (LocationManager over JNI, double precision) | Magnetometer (Input System) + WMM2025, the walk, an aim | AR Foundation (ARCore) tracks in between |
| iPhone | CoreLocation (geo plug-in) | CoreMotion's calibrated magnetometer + WMM2025, the walk, an aim | AR Foundation (ARKit) |
| Quest 3, PICO 4 Pro, XREAL Aura | The OS's network location if any; the user's phone's trail on their CI-Server; a typed position; "I am at" a place; a launch option; nudges | An aim at the sun or a place, or "I face north" | No GPS on any of them |
| macOS, Editor | The simulated position in `CompassSettings` or `-compassPosition lat,lon` | Straight ahead (+z) | Mouse look; labels all round |

## Your position

Home > Position shows where the device is and what says so. Type position (every device but the desktop) opens the
system keyboard for `latitude, longitude` and an optional accuracy in metres, as a map app shows them for a long press:
it is the one way to set a position in the app when there is none yet. Once there is one, "I am at" the four nearest
places and the moves of 10 m set it by hand too. A position set by hand is remembered for the next launch (the
`Companion.Geo.ManualPosition` setting). Forget set position drops it and the remembered one; a position given at
launch stays, and applies again. On a phone with GPS, a position set by hand is set aside while a GPS fix is better
and recent; the page names the source in use and says so. The accuracy shown is never better than the best single fix,
since consecutive fixes share their error. The panel grows to fit the screen's list and text, so no button is drawn under
another, and the aiming ring is drawn over it (on a phone the card covers the middle of the view).

## Launch options

Android intent extras, command-line arguments, environment variables or PlayerPrefs (core's `CompanionSetting`):

```bash
adb shell am start -n com.companionintelligence.compass.unity/com.unity3d.player.UnityPlayerGameActivity \
  --es position "37.8047,-122.443,20" --es memoryUrl "https://memory.example"
```

The activity is the build's own: `UnityPlayerGameActivity` in the Quest 3, PICO 4 Pro and Aura builds,
`UnityPlayerActivity` in the phone build. `adb shell cmd package resolve-activity --brief com.companionintelligence.compass.unity`
prints it.

`memoryKey` (or `COMPANION_MEMORY_API_KEY`, or PlayerPrefs `Companion.Compass.MemoryApiKey`) is a CI-Server API key with
the Read-only capability and no scopes. Keys never go in an asset.

## Companion Account

Home > Settings > Companion Account opens core's sign-in page (`AccountPage`; the core package's README describes the
sign-in with a code) on the panel, against the Scan server's address: `Companion.Url.ScanServer`,
`COMPANION_SCAN_SERVER_URL`, or a build's `-scanServerUrl` (`CompassEndpoints` names none). Without one, the page says
sign-in needs one. The client id is `companion-unity-compass`. Compass sends the token nowhere: CI-Server (Companion
Memory) does not take it and keeps its own key, and the page says so.
