# Restoring a bus after headset sleep

16 December 2026 · [Original recordings](devices.md) · [Tracking controls](tracking.md)

## What happened on Quest 3

At 13:13:47.521 Pacific time the diagnostic selected a second bus. The headset timed out at 13:13:47.871. Android paused Compass at 13:13:47.873 and resumed the same activity at 13:13:54.598. The app reported the lost selection at 13:13:54.771. Five images were captured before sleep. The earlier video still uses the completed first take.

[`OnApplicationPause`](../../Assets/Apps/Compass/Scripts/CompassApp.cs) calls [`LayerController.Suspend`](../../Assets/Apps/Compass/Scripts/Layers/LayerController.cs). It used to discard the selection along with the labels and coordinates. Now it removes reports, labels and requests, and retains only the vehicle type, ID and timestamps in memory until the original report expires. The first response from the original feed must include a matching ID with an observation at least as recent. A position and range check still applies. Compass cannot recover this selection after process termination.

## Physical rerun

The test used the signed diagnostic variant of `831491e` at the same fixed Boston viewpoint on both headsets. Each run selected one ID per layer and measured it over nine seconds. The vehicle feeds were MBTA and ADSB.lol. Satellite bearings were calculated from the same CelesTrak orbital elements.

| Device | Bus range | Train range | Flight range | Satellite bearing |
|---|---|---|---|---|
| Quest 3 | 58 → 75 m | 500 → 1,064 m | 4,048 → 4,292 m | 113.76° → 115.60° |
| XREAL Puck with glasses | 335 → 382 m | 85 → 146 m | 4,032 → 4,212 m | 358.78° → 359.66° |

| Test | Time paused | Time to restore | Result |
|---|---|---|---|
| Quest 3 sleep | 6.736 s | 724 ms | Bus 7 returned with the same ID. The system boundary paused Compass again 3.131 s later, with tracking still active. |
| Puck background and return | 6.728 s | 491 ms | Bus 505 returned with the same ID and passed the three-second hold check. |

The app cleared all targets and requests on both devices. Each resumed observation was 20 seconds newer. Neither run issued a second selection. On Quest the delayed hold assertion ran on the next wake, before fresh data arrived, and returned false. A separate repeat completed three layers before the boundary interrupted the bus check. The next series repeated this test with a fresh timer after each return.

[Readings, timestamps and build hashes](recovery.json) include the interrupted assertion. The clean 0.1.0 (10) APKs replaced the diagnostic builds in place. Both installed SHA-256 hashes matched the signed files, both started with OpenXR focus, and neither logged a crash during launch. Diagnostic markers were absent in release metadata. The scripts exercised tracking with a fixed position. Controller input, real GPS, wearer alignment and process restart remain separate checks.

[Mobile #163](https://github.com/companionintelligence/companion-compass/pull/163) tracks the iPhone rerun and store submissions. The iPad was excluded from this rerun.

### Horizon and search controls under test

| Surface | Interaction | What to verify on hardware |
|---|---|---|
| Unity headsets | Select a label from the minimized menu or Filters. Drag along the colored strip and release on another mark. | The first press opens the correct card. The preview shows name, range and bearing. Releasing outside cancels. |
| Mobile shell and browser | Tap a place or drag between nearby anchors. On the scale, arrow keys preview and Enter selects. | A drag opens just the final place. Pinch zoom and the map remain available. |
| Search | Use QWERTY or the native keyboard. Try two words in reverse order. | Local labels appear before Find. Check delete, accents, cancellation and resuming the previous query. |
| Follow guide | Turn from 359° to 1° and then face away. | The marker stays on the destination. The separate guide shows distance and a turn instruction. Check that it does not spin when directly behind. |

The scale separates ranges below 250 m, from 250 m to under 2 km, and from 2 km onward. Only marks on the scale move sideways for legibility. The default Unity place limit is 80 and its sky and vehicle overlay draws up to 40 items. Collision and visibility rules still apply. These controls are in the PRs and private Steam Frame kit 11. The installed Quest 10 and Apple and Play builds do not include them.

**Navigation regression check.** In Unity, `HorizonDragCommitsOnlyOnReleaseAndPreservesTheWorldAnchor` turned the viewer 40° after selecting Wiki Palace. The target ID stayed the same and its world position moved less than 5 cm. `HorizonKeepsNorthContinuousAndSeparatesDistanceBands` checks the same turn cue at 179° and −179°. The browser regression first showed a placeholder on selection in Chromium and WebKit. It now checks immediate destination changes, position loss and a turn through north and directly behind the viewer.

**Automated results.** Unity `758cf48` passed 95 EditMode tests and 100 regular PlayMode tests. The capture run passed 106 PlayMode tests including six additional rendering checks, with 20 other opt-in cases skipped. The mobile shell passed 329 focused tests with the physical iPhone landscape test skipped, and passed all 24 Chromium and WebKit checks covering the horizon, map recovery and moving layers. Headset comfort and physical alignment still need a wearer check.

[Mobile horizon tests](https://github.com/companionintelligence/companion-compass/blob/codex/compass-wake-evidence-1216/tests/horizon.test.ts) · [Browser drag and keyboard test](https://github.com/companionintelligence/companion-compass/blob/codex/compass-wake-evidence-1216/tests-e2e/horizon.spec.ts) · [Unity interaction tests](https://github.com/companionintelligence/companion-unity/blob/codex/compass-wake-tracking-1216/Assets/Apps/Compass/Tests/PlayMode/CompassSearchFilterTests.cs) · [Angular spacing tests](https://github.com/companionintelligence/companion-unity/blob/codex/compass-wake-tracking-1216/Assets/Apps/Compass/Tests/Editor/CompassPinsEditTests.cs)

## Multiple interruptions

One scripted selection per run at a fixed Boston viewpoint. Times are milliseconds from Unity pause to resume and from resume to the first matching live MBTA vehicle. A route label alone is insufficient. The probe compares the vehicle ID, report age and timestamp.

| Quest 3 test | Route | Pauses (ms) | Returns (ms) | Final uninterrupted hold |
|---|---|---|---|---|
| Two short sleeps | Bus 751 | 6725, 6709 | 676, 665 | 4.515 s · 108 samples |
| Boundary menu and separate sleeps | Bus 749 | 6757, 1915 | 664, 712 | 4.516 s · 108 samples |
| Extended sleep and extra pause | Bus Shuttle-Generic | 6752, 57622, 125 | 678, 1221, 569 | 4.530 s · 109 samples |

The wearer opened Boundary and returned during the second run. Android did not log a separate Guardian activity for the menu. The second measured pause in that run was a separate sleep. Bus 749 was still selected on entry and its next observation was 52 seconds newer. The extended run covered a 57.622 s interruption and another 125 ms pause. The image after the long sleep showed the card. The last two images after the extra pause were blank and excluded. The last hold is confirmed by telemetry alone. No recorded pause was attributed to an automatic boundary dialog.

The diagnostic at `d564198` waited for the matching response after each wake before measuring the hold. Targets and requests cleared every time. The original signed build 10 from `831491e` was restored, matched by SHA-256 and reached OpenXR focus. These tests predate the new horizon, typing and navigation controls.

[Run timestamps and package hashes](quest-retry.json)

## Steam Frame package

The private 0.1.0 (11) kit contains the signed ARM64 Lepton APK from `758cf48`, a quick start, three Unity Editor reference images and SHA-256 checksums. The standalone target uses Khronos OpenXR. Checks covered the release certificate, 427 package entries, manifest, archive CRC, checksums and absence of the diagnostic markers. Delivery, physical Steam Frame testing and Steam upload are pending. Valve still needs publisher identity documents.

- APK SHA-256 `261cf2a9c0bbaa0c1fb8be6f74ea387c5020184102ac1d53bf3c6f769bc860d6`
- ZIP SHA-256 `84156f4ffdbb7cbfdb29ab001444a5898b53a8d38a16db4e1464c12305b0276c`

These are Editor renders with synthetic places. The actual headset view still needs checking.

| [Horizon](01-explore-simulation.jpg) | [Search](02-search-simulation.jpg) | [Guidance](03-guide-simulation.jpg) |
|---|---|---|
| ![Three ranges under park labels](01-explore-simulation.jpg) | ![QWERTY and two local matches](02-search-simulation.jpg) | ![Rose Garden and separate right turn cue](03-guide-simulation.jpg) |

`BuildMatrixTests.SteamFrame_UsesKhronosOpenXR_WithValveUtilitiesOnlyForCompass` and `SteamFrame_NamesItsApkAndDefines` passed. Test cold launch, controller rays, distance and bearing, orientation after recentering and bus recovery on real hardware.

## Repeat the check

1. Set a fixed test position near South Station in Boston at 42.352, −71.055. Use [the public feeds](tracking.md#live-feeds). Connect buses in Sky and transport, choose Track and pick a moving vehicle.
2. Record its ID, observation time, range and bearing. Two buses on the same route can have the same label.
3. Let the headset sleep for about seven seconds and wake it. Keep the same app process running. No old marker should appear while Compass waits for a report.
4. Check that the same vehicle is selected without another click after a qualifying report. Compare its new observation time. Keep watching for another three seconds.
5. After the first match, pause again and repeat step 4. When the system takes focus, wait for another response before starting the timer. Record the cause of the pause separately.
6. Repeat with the layer disabled or a different feed. No pending selection should reappear.

## Regression tests

[CompassSearchFilterTests.cs](../../Assets/Apps/Compass/Tests/PlayMode/CompassSearchFilterTests.cs) exercises the actual tracking list and pause handler.

- `BusResumeWaitsForTheSameVehicleAfterQuestSleep` failed before the fix. It advances a controlled clock by 6.725 seconds and delays the first response to check that coordinates stay hidden until refresh.
- `BusResumeRejectsSubstitutionsAndCancelledSelections` rejects a different vehicle on the same route, an older report, expiry, disconnect, a provider change and position loss.
- `BusResumeIgnoresAResponseFromBeforeTheSecondPause` delays the first refresh, pauses the app again and delivers the cancelled response before the active one. Only the active request may restore the original bus.
- `BusResumeKeepsTheOriginalSelectionThroughABoundaryAfterRecovery` replays the first successful refresh followed by the recorded 57.584-second pause and a delayed second response.
