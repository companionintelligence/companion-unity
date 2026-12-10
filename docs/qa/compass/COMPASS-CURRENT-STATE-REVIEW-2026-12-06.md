# Companion Compass current-state review

**Review date:** 2026-12-06 (America/Los_Angeles)

**Reviewed surfaces:** Unity Companion Compass, CI Portal and Companion Memory auth contract, current Quest simulator/runtime state, prior cross-app source inventory.

**Evidence boundary:** source review, local edit-mode tests, synthetic UI screenshots, GitHub workflow status, and live simulator status. No live Companion Account or Memory data was accessed.

## Executive review

The merged Unity main now has the Companion Account device-code flow and a Memory-scoped bearer-token path. Memory history, located pins, photos, search/filter pages, source attribution, and straight-line AR bearings are present in source. The Compass and Geo edit-mode suites passed 226 tests in total.

The primary Unity checkout is an older, dirty branch with separate UI experiments. It contains the requested left-hand panel adjustments, a 3D cardinal display, a grid/crosshair positioning panel, arrow buttons, and a place-address field. Those files are uncommitted and were not covered by the current test run. Its new PortalAccount implementation uses an older client ID and PKCE flow that conflicts with the merged device-code implementation. Its address handler still displays a GIS-proxy placeholder.

A current screenshot of the merged position screen shows crowded controls overlapping. The local UI experiment is aimed at this problem, but it has no current screenshot or runtime validation. The active Meta XR Simulator session is attached to a Unity Avatar scene; the Quest 3 simulator reports hand inputs, but Compass is not the app in that session. No physical Android device is attached over ADB. No Compass walk-through video was captured.

## Revisions and source confidence

| Surface | Ref observed | Review result |
| --- | --- | --- |
| Unity Compass source | companion-unity origin/main at 844b672, 2026-12-05 | Current merged implementation includes PR #64’s device sign-in and Memory integration. |
| Compass feature branch | 0ed0d98 | The Compass app and Geo package source match origin/main for the tested surfaces. Main adds spec/workflow files after this feature head. |
| Unity primary checkout | c9de046, branch codex/avatar-body-motion-review | Dirty and behind the current main source; contains uncommitted UI and account code. Preserved without checkout or cleanup. |
| CI Portal | origin/dev at 14a793a, 2026-12-05 | Source registers companion-unity-compass as a public device-authorization client. Deployment and live contract were not checked. |
| Companion Memory | origin/main at d46eee48b, observed 2026-12-06 | Its history scope constrains fields and inputs. Compass code separates placesNear from mapPins and retries located pins through the allowed search query. No live account query was sent. |
| Web Companion Compass | origin/main at 01d44d0e6, observed 2026-12-06 | Ref was refreshed; this review did not rerun the web app’s data-source or UI tests. The detailed source inventory remains in the Dec 1 cross-app audit. |
| Companion Scan | origin/main at c735c21f, observed 2026-12-06 | No Scan-to-Compass or Scan-to-Memory data flow was runtime-tested in this review. |
| Companion Atlas | Not refreshed in this pass | The Dec 1 audit remains the source inventory; Atlas is a separate client and renderer. |

PR [#64](https://github.com/companionintelligence/companion-unity/pull/64) was merged. The newer main workflow run [47596928187](https://github.com/companionintelligence/companion-unity/actions/runs/47596928187) passed the build and test steps, then failed the frozen spec check because 33 spec changes were unaccepted. Treat this as an outstanding spec-signoff gate, not an app test failure.

## Current product and data paths

| Capability or source | Merged Unity main | Evidence and current limit |
| --- | --- | --- |
| Companion Account | Uses CI Portal device authorization with the public Compass client. The user approves on the Portal and picks a Memory. Compass resolves that Memory and uses the resource-addressed token for its Memory connection. | Source-backed; Quest-rig screenshots cover code, signed-in, error, and settings states with a fake Portal. No live sign-in was performed. |
| Memory history and trail | History pages, located events, place lookup, time/type filters, refresh, and the recent location trail are wired through MemoryConnection. | Source-backed; screenshots use FakeMemoryServer. No production or personal Memory data was requested. |
| Memory photos | CompassMedia loads Memory media and Wikipedia lead images; Memory media links can be refreshed before fetching. | Source-backed; synthetic photo viewer screens exist. Real signed media URLs were not requested. |
| Memory pins under history scope | The direct mapPins document may be refused by the restricted history scope. Compass asks placesNear separately and retries located pins using search. | Source-backed and covered by the Geo edit-mode suite. No live scope-denial request was made. |
| OpenStreetMap places | Unity uses Overpass for nature, infrastructure, and building categories, with server failover and backoff. Attribution is part of the UI. | Source-backed and covered by Geo tests; no live Overpass request was made in this review. |
| Wikipedia places and images | Unity uses Wikipedia GeoSearch and page summaries. | Source-backed; fake fixtures back the screenshots. No live query was sent. |
| Weather, aircraft, elevation, basemaps | The Dec 1 cross-app audit found web Compass modules for Open-Meteo, OpenSky, OpenTopoData, and map basemaps. The Unity feed reviewed here contains Memory, Wikipedia, and OSM. | These web sources have no verified Unity integration or shared Portal proxy in this review. See the [cross-app inventory](COMPASS-CROSS-APP-DATA-AND-FLOW-AUDIT-2026-12-01.md). |
| Google Maps and Mapbox | No Unity source feed or central tile/data proxy was identified in the reviewed Compass code. Portal’s maps configuration/geocoding routes are separately documented in the Dec 1 audit. | Routes were source-backed there, but not called or verified live here. |
| Address lookup | Merged main has no connected geocoder in the position flow. The dirty local UI adds an address field, whose SearchAddress handler reports that lookup will be available after the Companion GIS proxy is connected. | No address resolves to coordinates today. The Portal geocode route is not wired to the Compass position state. |
| Companion Scan and Atlas | Scan capture and Atlas world-viewer flows remain separate from the Unity Compass feed. | No automatic Scan scene or Atlas layer import was found in the reviewed Compass path; see the dated cross-app audit for its broader inventory. |

## Updated user-story status

The IDs retain the earlier 19-story UI/UX report. “Synthetic” means a Unity screenshot test using the Quest display rig and fake Portal/Memory data; it does not mean a Meta XR Simulator or physical Quest interaction.

| ID | User story | Current source status | Latest evidence / gate |
| --- | --- | --- | --- |
| US-01 | Open Compass and understand position, north, and place-source readiness. | Implemented. | Synthetic home image 01; no current device run. |
| US-02 | Set or recover headset position. | Manual coordinates, nearby-place selection, nudges, and phone trail paths exist. | Synthetic position image 26; current main layout is crowded. |
| US-03 | Aim at the sun to calibrate north. | Implemented in source. | No Compass runtime input captured. |
| US-04 | Aim at a visible known place. | Implemented in source. | Synthetic place-selection flow; no live XR aiming. |
| US-05 | Set coarse north with “I face north.” | Implemented in source. | No Compass runtime input captured. |
| US-06 | Show N, E, S, and W in the air. | The new CompassCardinalDisplay component is only in the dirty primary checkout; absent from merged main. | No current screenshot or runtime evidence for the WIP markers. |
| US-07 | Browse nearby places and memories. | Memory, Wikipedia, and OSM feeds are present, with source attribution and failure messages. | Synthetic list/search screens; external data sources were not queried live. |
| US-08 | Refresh nearby places. | Refresh path and Overpass retry/backoff are present. | Source/test evidence only; no live refresh. |
| US-09 | Choose a nearby destination. | Picker, selection, highlight, and distance details exist. | Synthetic images 20–21; no headset input test. |
| US-10 | Follow distance, bearing, and a left/right/ahead cue. | Direct-line bearing navigation and a spatial waypoint are implemented; it does not route on roads or around obstacles. | Synthetic images 21–25; no moving-headset test. |
| US-11 | Change or stop a destination. | Source flow clears or replaces the selected destination. | No live XR interaction captured. |
| US-12 | Use a minimap crosshair and N/E/S/W movement arrows. | The merged main position page has a text/button layout. The grid/crosshair minimap is only in the dirty UI work. | Image 26 is the merged-main baseline and shows overlapping position controls; the WIP layout has no captured screenshot. |
| US-13 | Search an address and use the resolved position. | No geocoder is connected. The dirty checkout’s field displays a GIS-proxy placeholder. | Not implemented end to end. |
| US-14 | Nudge position north/east/south/west. | Main has manual movement actions; the dirty UI adds dedicated arrow controls. | Synthetic image 26 shows the main action list; the new arrow layout is untested. |
| US-15 | Move the cardinal ring closer or farther. | The radius-based cardinal ring and depth controls are only in the dirty WIP component. | Not merged or runtime-tested. |
| US-16 | Place the UI in front of the left hand. | Shared core contains HandPanelAnchor support for left-hand following and a view fallback. | Source-backed only. Current simulator hand inputs belong to the Avatar scene, not Compass. |
| US-17 | Recover direction after recentering. | Recenter handling is present in Compass source. | No recenter event was injected into Compass this pass. |
| US-18 | Sign in to the Companion Intelligence account and load its Memory. | Implemented in merged main through device authorization and the Memory token path. | Synthetic images 27–33 use a fake Portal. No real account login or Memory query was performed. |
| US-19 | Distinguish idle, hover, press, and selected states with icons and color. | Base icons/theme exist in main. Additional CompassButtonFeedback and CompassIconGraphic changes are only in the dirty checkout. | Static synthetic screens show idle states; hover and pinch states were not exercised. |

## Current flow-by-flow coverage

Full step sequences and expected UX remain in the [18-flow matrix](COMPASS-UI-UX-TEST-REPORT-2026-11-30.md#screen-and-flow-test-matrix). This table refreshes its status against current source and available evidence.

| Flow | Flow name | Current status | Evidence / open check |
| --- | --- | --- | --- |
| F-01 | Launch and home | Synthetic UI only | Image 01; body/status readability and physical focus still need device review. |
| F-02 | Hand-panel placement and recovery | Source-backed, runtime unverified | HandPanelAnchor exists; no Compass hand attach/loss/reacquire interaction. |
| F-03 | Aim at sun | Source-backed, runtime unverified | No Compass input flow captured. |
| F-04 | Aim at a place | Source-backed, runtime unverified | No real aim/select input captured. |
| F-05 | Coarse north | Source-backed, runtime unverified | No Compass input flow captured. |
| F-06 | Nearby places | Synthetic fixtures only | Images 01 and 19–20; no live OSM, Wikipedia, or Memory request. |
| F-07 | Navigation picker | Synthetic screen only | Images 20–21; no headset selection. |
| F-08 | Active navigation | Synthetic screen only | Images 21–25; no movement/turn update in a runtime. |
| F-09 | Change or stop destination | Source-backed, runtime unverified | No selection/stop interaction captured. |
| F-10 | Position page and minimap | WIP layout only | Main baseline image 26 has overlapping controls and no minimap. |
| F-11 | Address lookup | Placeholder | UI WIP does not call the Portal geocode API. |
| F-12 | Manual position movement | Main action list; WIP arrow controls | Image 26 shows overlapping main buttons; WIP arrow controls need a fresh screenshot. |
| F-13 | Cardinal depth adjustment | WIP only | Radius and depth controls are not in merged main. |
| F-14 | Account entry, approval, retry, sign-out | Merged source plus fake screenshots | Images 27–33; real Portal device approval and Memory API access untested. |
| F-15 | Refresh and source failure recovery | Source-backed and edit-mode covered | No live provider failure/recovery run. |
| F-16 | Recenter handling | Source-backed, runtime unverified | No Compass recenter event. |
| F-17 | Android XR input gate | Historical AVD evidence only | ADB has no current Android XR AVD or XREAL device attached. |
| F-18 | Action icons and interaction feedback | Static UI evidence only | Hover/pinch/press/selection states remain unverified; WIP changes are untested. |

## Test, build, and runtime evidence

| Evidence | Result | Boundary |
| --- | --- | --- |
| Companion.Apps.Compass.Tests edit-mode suite | **71/71 passed** with Unity 6000.6.10f1. | Run on clean feature worktree 0ed0d98. Compass and Geo source match origin/main; the test did not include the primary checkout’s uncommitted WIP. |
| Companion.Geo.Tests edit-mode suite | **155/155 passed** with Unity 6000.6.10f1. | Same clean feature worktree and boundary. |
| Combined focused suites | **226/226 passed.** | Unit/edit-mode evidence; does not establish XR rendering, hand input, live services, or UI layout correctness on a headset. |
| Compass synthetic screenshots | 32 PNGs copied under screenshots/2026-12-05-unity-quest. | Unity test harness, Quest display rig, fake Portal and fake Memory. The image set contains no real account data. |
| Meta XR Simulator | Meta Quest 3 profile, 72 Hz, IPD 60 mm, active OpenXR session. Latest status: average 67.7 FPS, minimum 37.2 FPS; left and right input sources report hand; point-and-click is false. | The attached Unity process opens the Avatar scene from a separate worktree. Compass has no session in this runtime; no Compass screenshots or video were captured. |
| Physical devices / ADB | metavr device list: no devices; adb devices: empty. | No physical Quest 3 or XR_Glasses AVD was connected during this review. The Dec 1 AVD gate record remains historical. |
| Dec 5 Unity APK | Earlier sign-in-branch APK build succeeded; artifact SHA-256 e3950da9f5207015ee2169f6370f03e33b654b92bdf99683a0a7fd6dafec9538. | Build manifest says “Not run on a device.” The current origin/main app was not built or installed in this review. |
| Google Android XR environments | No attached Google Android XR headset runtime or XREAL hardware was available. | The existing XR_Glasses AVD is an Android XR glasses emulator. The earlier audit documents Unity/OpenXR emulator limits and why it cannot provide a Compass immersive walkthrough. |
| Walk-through video | None captured. | The simulator session was occupied by the Avatar Unity scene. A video of that scene or environment previews would not evidence Compass flows. |

## Screenshot register

The image files are copied into this repository under screenshots/2026-12-05-unity-quest. Images 01–26 cover home, settings, Memory history/photos/trail, filters/search, place selection, AR guidance, and the merged-main positioning baseline. Images 27, 28, and 30–33 are newer device-code account states from the feature branch; older account images showing the prior layout were excluded.

| Image range | Example flow | Provenance |
| --- | --- | --- |
| 01–02 | Home and settings | Synthetic Unity screenshot harness. |
| 03–11 | History days, event details, Memory and Wikipedia photos, trail | Fake Memory and public-landmark fixtures. |
| 12–19 | Search and source/category/time/radius filters | Synthetic UI and fake Memory fixtures. |
| 20–25 | Place details, selection, guidance, pin spacing, crowded bearings, off-screen arrows | Quest display rig; no actual room or headset movement. |
| 26 | Position and depth status | Merged-main baseline; overlapping action buttons are visible. |
| 27–28, 30–33 | Account code, sign-in, settings, Memory lookup error | Fake Portal; account details and codes are test data. |

![Synthetic Quest-rig image of the merged-main position page with overlapping controls](screenshots/2026-12-05-unity-quest/26-position-with-ground-and-depth.png)

![Synthetic Quest-rig sign-in code screen using a fake Portal](screenshots/2026-12-05-unity-quest/28-account-code.png)

![Synthetic Quest-rig signed-in screen using fake Portal and Memory fixtures](screenshots/2026-12-05-unity-quest/31-account-signed-in.png)

For the historical physical Quest, Android XR gate, and Meta room-picker images, see the [older screenshot register](COMPASS-UI-UX-TEST-REPORT-2026-11-30.md#screenshot-register). Those captures remain useful for their dated device results and should not be read as evidence for the current merged build.

## Local WIP review and recommended next work

| Priority | Finding | Recommended next action |
| --- | --- | --- |
| P0 | The dirty primary checkout’s PortalAccount uses PKCE client ID companion-compass. Merged main uses CompassPortal with device client companion-unity-compass and a selected-Memory token. | Port the visual changes onto current main while keeping its CompassPortal flow. Do not carry the stale PortalAccount implementation into an integration. |
| P0 | The main position controls visibly collide in image 26. The local redesign has no current capture. | Rebuild the position view from the updated layout, then rerun the synthetic screenshot cases at the Quest display size and check every label/button bound. |
| P0 | Address search still shows a placeholder and is disconnected from the Portal geocode route. | Connect the UI to an approved GIS endpoint, handle no-result/offline/rate-limit cases, and ensure the result updates the same position used by the map, pins, and bearings. |
| P1 | Floating N/E/S/W markers, ring depth controls, minimap arrows, and button feedback exist only in dirty local files. | Move the intended components to the current Compass branch; add focused edit-mode coverage and fresh screenshots before device validation. |
| P1 | Memory photos/history and device authorization are source-backed but have only fake-service screenshots here. | Verify approval, selected Memory, history scope fallback, signed-media refresh, sign-out, and retry against a test account with no production personal data. |
| P1 | Current simulator runtime belongs to Avatar and has point-and-click disabled. | When the runtime is free, launch the Compass Android/OpenXR build in the Quest 3 simulator, record the app session, then exercise controller and hand sources. |
| P1 | The main workflow fails its frozen spec gate with 33 unaccepted changes. | Review/accept the intended spec changes and rerun the main workflow. |
| P2 | Web Compass, Portal geocode/maps, Atlas, and Scan source inventories span separate repositories. | Refresh the source/API matrix and document endpoint, auth, precision, quota, caching, attribution, retention, fallback, and owner in the cross-app audit. |
