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

## Per device

| Device | Position | North | Notes |
| --- | --- | --- | --- |
| Android phone or tablet | GPS and network (LocationManager over JNI, double precision) | Magnetometer (Input System) + WMM2025, the walk, an aim | AR Foundation (ARCore) tracks in between |
| iPhone | CoreLocation (geo plug-in) | CoreMotion's calibrated magnetometer + WMM2025, the walk, an aim | AR Foundation (ARKit) |
| Quest 3, PICO 4 Pro, XREAL Aura | The OS's network location if any; the user's phone's trail on their CI-Server; "I am at" a place; a launch option; nudges | An aim at the sun or a place, or "I face north" | No GPS on any of them; Quest and Aura panels follow the left hand when tracked, otherwise stay in front |
| macOS, Editor | The simulated position in `CompassSettings` or `-compassPosition lat,lon` | Straight ahead (+z) | Mouse look; labels all round |

## AR navigation

Choose **Navigate** and select one of the loaded nearby places. Compass highlights its place label, shows distance and
bearing, gives a left/right/ahead cue relative to the viewer's calibrated heading, and places a waypoint card in the air
on that bearing. The waypoint and place label follow the live position estimate. Navigation is a straight-line bearing:
it does not follow roads, avoid obstacles, or provide turn-by-turn routing. It needs both a position and calibrated north
to place the AR cue; without north, the screen prompts the user to aim at the sun or a visible place.

This adapts the coordinate-anchored AR idea in [ARKit-CoreLocation](https://github.com/AndrewHartAR/ARKit-CoreLocation)
to Unity's geodetic anchors. Compass does not use ARKit-CoreLocation itself, which is an iOS/ARKit library.

Android XR builds enable the XR Hands subsystem and request `android.permission.HAND_TRACKING` at runtime. If the user
denies it or tracking is unavailable, the panel remains in front of the viewer.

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

## QA and cross-app data flows

- [Current-state review](../../../docs/qa/compass/COMPASS-CURRENT-STATE-REVIEW-2026-12-06.md)
- [Compass UI/UX test report](../../../docs/qa/compass/COMPASS-UI-UX-TEST-REPORT-2026-11-30.md)
- [Cross-app data, API, and UX flow audit](../../../docs/qa/compass/COMPASS-CROSS-APP-DATA-AND-FLOW-AUDIT-2026-12-01.md)
- [QA evidence index](../../../docs/qa/compass/README.md)
