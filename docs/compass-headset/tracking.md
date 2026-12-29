# Moving targets in Compass

[Bus recovery after sleep](recovery.md) · [Earlier four-device measurements](devices.md) · [Quest and iPad app captures](ipad-quest.mp4) · [XREAL and iPhone app captures](https://github.com/companionintelligence/companion-compass/blob/codex/compass-native-layers-1216/docs/tracking/iphone-xreal.mp4)

`CompassLayerTests.NearbyVehicleMotionIsVisiblePastOneKilometre` covers distance precision. The physical runs measured movement with scripted selection. The older clips below use simulated data.

## Editor recordings

[Watch XREAL Aura](Aura-tracking.mp4) · [Watch Quest 3](Quest-tracking.mp4)

![Bus 35, train M52, flight KL 614 and a satellite selected in Compass](tracking.jpg)

Both 20-second recordings use the Unity app in PlayMode with local panoramas, scripted views and synthetic feeds. They show simulated headset profiles. See [the capture tests](../../Assets/Apps/Compass/Tests/PlayMode/CompassHdriTests.cs) and [input tests](../../Assets/Apps/Compass/Tests/PlayMode/CompassSearchFilterTests.cs).

| Start | Action | Check |
|---|---|---|
| 0:00 | Select bus 35 | The range falls as the marker crosses the square. |
| 0:05 | Turn to train M52 | The bearing and range change as the train approaches. |
| 0:10 | Look up and select KL 614 | The card shows the aircraft's altitude. |
| 0:15 | Follow Aurora 7 | The dotted curve shows the fictional satellite's predicted path. |

For a device check, set a position and align north. In **Filters → Sky & transport**, enable satellites and connect public vehicle feeds. Minimise the panel, select a label, turn away and look back. Confirm the correct target stays selected and its card updates. Use **Track** to reach overlapping markers. Select the card to stop. Disconnect each feed and check that its markers disappear.

The four optional Moving_ tests use the [panorama setup](../../tools/compass-hdri.md) with 4096 × 2048 RGB24 files named buikslotermeerplein.rgb and night.rgb. They run separately from the ordinary offline suite. Set a new output directory on each run.

## Live feeds

Set a test position near Boston South Station (42.352, −71.055). Connect the [MBTA bus](https://api-v3.mbta.com/vehicles?filter%5Broute_type%5D=3), [MBTA rail](https://api-v3.mbta.com/vehicles?filter%5Broute_type%5D=0,1,2) and [ADSB.lol fixed area](https://api.adsb.lol/v2/point/42.352/-71.055/25) feeds separately. [ADSB.lol publishes its data under ODbL](https://www.adsb.lol/docs/open-data/free-adsb-api). The viewpoint is a public test location. Do not add a private key or use a personal address.

Enable satellites and use **Track**. Keep a vehicle selected across two position reports. Check for a changing range with the same target identity. Turn away, look back and tap the card to stop. Repeat for all three modes. A stationary vehicle is inconclusive. For satellites, check the predicted range and bearing against a second time sample. The prediction uses current orbit elements and does not establish visibility.

[CompassLayerTests](../../Assets/Apps/Compass/Tests/Editor/CompassLayerTests.cs) exercises the ADS-B v2 timestamp units, six-digit GP satellite identifiers against a reference trajectory, stale reports and the 200-marker limit. [Physical device status](https://github.com/companionintelligence/companion-compass/blob/codex/compass-native-layers-1216/docs/DEVICE-TESTING.md#live-layer-checks) distinguishes a diagnostic selection from wearer input.

## Physical headset run on 16 December 2026

Both units ran in parallel at a fixed Boston viewpoint. The temporary signed diagnostic build 7 used the production layer controller with scripted selection. Each test required a matching target ID and a change in range. The vehicle inputs were current MBTA and ADSB.lol reports. Satellite positions were local predictions from the same CelesTrak GP download as the Apple run. The satellites were not observed optically.

| Device | Plane | Bus | Train | Satellite | Final build 8 |
|---|---|---|---|---|---|
| Quest 3 | 9.07 m | 7.46 m | 14.53 m | 3,404.65 m | 178 ms activity start, OpenXR focused |
| XREAL Puck with glasses | 7.82 m | 2.75 m | 22.40 m | 3,658.31 m | 202 ms activity start, OpenXR focused |

Values are absolute range changes over short samples. They do not measure vehicle speed or accuracy. The [per-device record](live-checks.json) includes the observation times, revisions and installed SHA-256 digests. Both devices were updated in place. The final APKs used the XR release key and passed 16 KB alignment and signature checks. A metadata check confirmed that the diagnostic selector and its launch option were absent.

Both standalone APKs logged a Google Play `AssetPackManager` class lookup failure at startup. The base APKs contain the Unity assets, the generated Gradle projects have no Play asset packs, and neither application crashed in the measured run. Recheck this separately for any future Play asset delivery configuration. The device run did not validate wearer alignment, controller aiming or optical contrast.

### Checking nearby and walking captures

Use [the journey checker](../../tools/check_compass_xr_journey.py) on one app process and a single launch at a time. Feed it a local, app-only logcat window in `-v time` format. Keep individual device logs private. For example, after confirming that the standalone APK contains all its assets and does not use Play asset delivery, run

```sh
python3 tools/check_compass_xr_journey.py --standalone regular < regular.events
python3 tools/check_compass_xr_journey.py --standalone services < services.events
python3 tools/check_compass_xr_journey.py --standalone walking < walking.events
```

A regular launch needs observed OpenXR focus and a non-empty place refresh. This says nothing about uninterrupted focus or lens visibility. The two isolated test journeys additionally use their own `[Discovery25]` begin, ordered action checks and completion records with sample places. The [test fixtures](../../tools/test_check_compass_xr_journey.py) show the expected markers. A completed test cannot hide a fatal error, another process, a missing step or a reported failure.

The standalone check reports two specific diagnostics separately, the absent Play asset pack manager and the unsupported Meta hand tracking frequency hint. Both occurred on these standalone headsets. Omit `--standalone` for an asset delivery build. Keep the [resume test](../../tools/check_compass_xr_resume.py) separate because the journey check does not test sleep cycles.
