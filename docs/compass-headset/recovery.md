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

The app cleared all targets and requests on both devices. Each resumed observation was 20 seconds newer. Neither run issued a second selection. On Quest the delayed hold assertion ran on the next wake, before fresh data arrived, and returned false. A separate repeat completed three layers before the boundary interrupted the bus check. A continuous hold through a second system interruption remains unverified.

[Readings, timestamps and build hashes](recovery.json) include the interrupted assertion. The clean 0.1.0 (10) APKs replaced the diagnostic builds in place. Both installed SHA-256 hashes matched the signed files, both started with OpenXR focus, and neither logged a crash during launch. Diagnostic markers were absent in release metadata. The scripts exercised tracking with a fixed position. Controller input, real GPS, wearer alignment and process restart remain separate checks.

[Mobile #163](https://github.com/companionintelligence/companion-compass/pull/163) tracks the iPhone rerun and store submissions. The iPad was excluded from this rerun.

## Repeat the check

1. Set a fixed test position near South Station in Boston at 42.352, −71.055. Use [the public feeds](tracking.md#live-feeds). Connect buses in Sky and transport, choose Track and pick a moving vehicle.
2. Record its ID, observation time, range and bearing. Two buses on the same route can have the same label.
3. Let the headset sleep for about seven seconds and wake it. Keep the same app process running. No old marker should appear while Compass waits for a report.
4. Check that the same vehicle is selected without another click after a qualifying report. Compare its new observation time. Keep watching for another three seconds.
5. Repeat with the layer disabled or a different feed. No pending selection should reappear.

## Regression tests

[CompassSearchFilterTests.cs](../../Assets/Apps/Compass/Tests/PlayMode/CompassSearchFilterTests.cs) exercises the actual tracking list and pause handler.

- `BusResumeWaitsForTheSameVehicleAfterQuestSleep` failed before the fix. It advances a controlled clock by 6.725 seconds and delays the first response to check that coordinates stay hidden until refresh.
- `BusResumeRejectsSubstitutionsAndCancelledSelections` rejects a different vehicle on the same route, an older report, expiry, disconnect, a provider change and position loss.
- `BusResumeIgnoresAResponseFromBeforeTheSecondPause` delays the first refresh, pauses the app again and delivers the cancelled response before the active one. Only the active request may restore the original bus.
