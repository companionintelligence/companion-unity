# Companion Compass on a headset

Point a controller at an action and press the trigger. On the first start, choose which public services may get your position, rounded to about 100 m, then **Continue**. The highlighted button on Home tells you what to do next. Public places work without an account.

| Previous Home | Revised Home |
| --- | --- |
| ![Previous Home with small controls and diagnostics](compass-headset/previous.jpg) | ![Home with a bearing dial, heading and Show places](compass-headset/02-home.jpg) |
| Eight actions competed for attention alongside sensor readings. | A single action changes as position, alignment and destination change. Position → Details holds the sensor and feed information. |

## Walking cues in the release candidate

The [guide](../Assets/Apps/Compass/Scripts/Search/GuideArrow.cs) keeps the next manoeuvre on the first line when you glance sideways. The second line says where the path lies relative to your head. For example, a left turn can still be ahead even while the current path is on your right. A missing heading hides the route arrow. A weak fix pauses the route. On a long itinerary, choose **Current step** to return from another page.

The [walking tests](../Assets/Apps/Compass/Tests/Editor/CompassWalkingTests.cs) cover left, right and rear glances, missing orientation, loss of position, arrival drift and the boundary between public walking routes and private Memory bearings.

## Compass distribution and device status · December 30, 2026 UTC

Merged [Compass #198](https://github.com/companionintelligence/companion-compass/pull/198) · [Unity #139](https://github.com/companionintelligence/companion-unity/pull/139) · [Marketplace #2090](https://github.com/companionintelligence/CI-Marketplace/pull/2090)

Compass update 7 passed backup and restore on all three test Hubs. Apple and Google API checks ran on December 29 at 23:59 UTC. Meta checks ran December 30 at 00:00 UTC. Dashboard results carry their last confirmation times. Google Play published mobile 30 and Android XR 27. Apple 30 is waiting for review. The last dashboard checks showed Meta 25 submitted, PICO 25 under review and Steamworks identity verification pending. No store settings changed. Native device and simulator results are from earlier runs.

| Target | Publishing status | Device evidence and remaining checks |
| --- | --- | --- |
| Quest 3 and 3S · [Meta Horizon Store](https://www.meta.com/experiences/companion-compass/1510806912112263/) | **Last confirmed submitted.** [Meta v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/build/) contains 0.2.3 [build 25](https://developers.meta.com/vr/manage/applications/1510806912112263/builds/1581827188343568/test-results/). Meta reported no reviewer feedback. Validation found 43 passes, 27 inapplicable checks and zero warnings or blockers. Release scheduling follows approval. Live and RC remain 0.1.0 (15). The December 29 dashboard showed this status at 23:49 UTC. The refresh timed out. | Quest 3 passed simulated Nearby search and all 15 walking milestones. The earlier physical Quest 3 run passed 41/41. No 3S hardware test. |
| PICO 4 Pro · [Global Consumer Store](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485) | **Last confirmed under review.** The [Global Consumer Store release](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485/7719302654094376965) lists 0.2.3 (25) for PICO 4 Pro with release upon approval. PICO verified the signature and the uploaded checksum matched. The December 29 dashboard showed this status at 23:49 UTC. The refresh timed out. | Signed build 25 on emulator 6.3.1 returned 22 drinking water results within 1.5 km of the London sample. The nearest free refill was 284 m away. No physical PICO run. |
| Immersive Android XR · [Google Play](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) | **Published.** [Google Play submission 12](https://play.google.com/console/u/1/developers/6572821238491971082/app/4972625800646979815/publishing/submission-activity/12/details) completed the full production rollout of immersive 0.2.3 (27). | The production track completed alongside mobile 30. The separate XR internal test track still lists build 15. |
| XREAL Aura with Puck | **Standalone 0.2.3 (25) installed previously.** Verified against the signed APK on XREAL Puck. | The Aura profile passed simulated Nearby search and all 15 walking milestones. The earlier physical run passed 41/41. Optical fit remains unverified. |
| Steam Frame · [Steamworks](https://partner.steamgames.com/newpartner/) | **Identity verification pending at last check.** Valve lists December 23 as the latest document date. Verification still blocks a Steam submission. The December 29 dashboard showed this status at 23:49 UTC. The refresh timed out. | Steam Frame passed Nearby, coordinate entry and alignment in Unity. No physical Frame run or Steam upload. |
| [Hub Marketplace](https://hub.ci.computer/api/store/ci-compass) · [film](https://hub.ci.computer/api/store/ci-compass/demo-video/ci-compass-ac7a507d473714-portrait.mp4) | **Live.** Hub update 7 serves the [published image](https://github.com/companionintelligence/companion-compass/actions/runs/52611492816) sha-ce49a8a for AMD64 and ARM64. [Marketplace #2090](https://github.com/companionintelligence/CI-Marketplace/pull/2090) pins its digest. | **Backup and restore passed on 3/3 test Hubs.** All nine browser launches passed. Each installation retained its settings, port and pinned image. All eight previous backups and three new archives are intact. |

[Image build](https://github.com/companionintelligence/companion-compass/actions/runs/52611492816) · [Published web app](https://xr.ci.computer/) · [Hub listing](https://hub.ci.computer/api/store/ci-compass)

### Test Hub backup and restore

We created three backups in parallel through the Hub app backup API. Each contained its own synthetic record and the original Compass configuration. We removed only those test records, confirmed they were missing and restored each Hub from its own fresh archive. All three recovered the expected bytes. The backups took about 12 seconds in parallel and the restores took another 12 seconds.

All three apps restarted on update 7 with the same image, configuration bytes, file ownership, permissions and local-only access. We removed the restored test records and temporary safety copies. The original app data matched on each Hub. All eight older archives also matched their original hashes. The three new backups remain on their Hubs.

Compass stores imported layers and preferences in the browser. We checked them separately using a copy of each existing Chromium profile, without adding the data again. Each retained its two hidden GPX waypoints, 7 km range, 23° offset, Lakes off, Mountains on and the test Memory connection.

All nine browser runs passed the [landmark regression](https://github.com/companionintelligence/companion-compass/blob/c738d46f5fff2c467c73dcae4fdaefe710455a88/tests-e2e/map-layers.spec.ts#L408-L445) using the real Hub app, sample coordinates and simulated Memory replies. We tested once per Hub before backup and twice after restore. One popup stayed open as eight pins cleared and closed when the selected landmark disappeared. All eight pins returned. No page errors occurred.

The [signed production catalog](https://github.com/companionintelligence/CI-Marketplace/actions/runs/52639678641) still lists Compass update 7. Both signatures and both file hashes verified. Production, staging and development pin the same Compass files. All 12 development-only apps remain excluded. All 560 other public listings matched the previous post-deployment snapshot. On every test Hub, 68 static assets matched the image and the generated telemetry configuration was valid.

The public listing, catalog and two searches returned update 7. Both AMD64 and ARM64 use the image index at `sha256:089440b284373ca4153c2a41271dc4eeb949cd6195cab2635746e0b42e0bddae`.

The Hub checks covered the web app. The headset binaries are unchanged.

### Earlier simulator evidence

[Search and route regressions](../Assets/Apps/Compass/Tests/PlayMode/CompassSearchFilterTests.cs) · [Profile journeys](../Assets/Apps/Compass/Tests/PlayMode/CompassScreenshotTests.cs)

All 19 Unity PlayMode tests passed with 83 screenshots across Quest, XREAL, PICO and Steam Frame. Quest and XREAL each reached all 15 walking steps using scripted input and a fixture route. Each profile exercised Nearby.

The PICO 4 Pro APK matched signed build 25 by SHA-256 and passed Android signature verification. After a cold launch using the London sample on emulator 6.3.1, north alignment showed 80 places within 5 km. Search opened the keyboard with Water, Restroom and Pharmacy shortcuts. Water returned 22 results within 1.5 km. The nearest free refill point was 284 m south-southeast. The three controller actions each took one attempt. The emulator has been stopped.

Earlier build 25 testing passed 111 PlayMode and 108 EditMode checks. The earlier physical runs used scripted headset input, sample places and a local route. Controller aim, optical fit and outdoor walking remain unverified.

**Parallel Android packaging.** The initial Quest DEX merge referenced a class under a previous checkout. The Puck build lost its Gradle daemon. Both rebuilt successfully from the existing native outputs with separate Gradle caches. For each generated Unity project, use a separate Gradle user home and a single-use daemon. When reusing an isolated build workspace, set aside only its generated Gradle state and module outputs before rebuilding. Keep the generated source, ARM64 libraries and unrelated workspaces intact. Verify the manifest, signing certificate, version and APK digest before treating a package as ready.

**Isolated build configuration.** [CompassBuildHooks](../Assets/Apps/Compass/Editor/CompassBuildHooks.cs) matches an exact application ID. The first temporary build missed ZXing and the manifest changes. Match the temporary ID only inside the disposable project, then check camera and location declarations, backup protection and scanner linkage. Keep the release ID unchanged.

**Release APK evidence.** Version 0.2.3 (25) used the XR signer and the standalone Unity application ID. Both installed APKs matched the signed hashes below. The [log checker](compass-headset/tracking.md#checking-nearby-and-walking-captures) reports the two standalone startup diagnostics separately. All 45 Python tooling tests passed.

- Quest 3 SHA-256 64cb15bdfc4d670eef5f62e649cce0367bb77d9d5b744ea93d16d9e1fa267dfa
- XREAL Aura SHA-256 2738cb0a76cbc213f17f872133426d0052a1db3796e57696b85c6bbd7039b196

## Finding water, restrooms and pharmacies · December 28 local build

Open **Search** and choose **Water**, **Restroom** or **Pharmacy**. The shortcuts use the OpenStreetMap buildings feed. The list shows the closest four mapped matches first, within the smaller of the selected radius and 1.5 km. Choose **Next** for more. **Back** restores any unfinished typing. The shortcut does not send that draft to Memory. See [controller and draft tests](../Assets/Apps/Compass/Tests/PlayMode/CompassSearchFilterTests.cs).

Choose a place to compare the bearing and distance with any mapped level, fee, opening hours and access notes. **Follow guide** points toward it. **Walk**, on headsets that show the surroundings, asks before requesting a route. A missing access tag leaves access unknown. A mapped service may be unavailable in person. The [place tests](../Packages/com.companionintelligence.geo/Tests/Editor/PlacesTests.cs) cover access restrictions, broken fixtures, different kinds of water point and distance limits.

| Target | Evidence in the local build | Physical check still needed |
| --- | --- | --- |
| Quest 3 | A simulated ray selected a service, paged through more than four matches and started a guide. | Try both controllers and two real sleep cycles with a service selected. |
| XREAL Aura with Puck | The same journey passed with the optical panel checked inside a 30° vertical field. | Confirm text size, aim and edge visibility through the glasses. |
| PICO 4 Pro | The simulated ray selected a restroom and a water point and opened their details. | Check controller aim and return from system overlays. |
| Steam Frame | The simulated ray followed the same flow. | Confirm input and panel scale on hardware. |

[NearbyServices tests](../Assets/Apps/Compass/Tests/PlayMode/CompassScreenshotTests.cs) rendered four screens per profile with synthetic places. The Unity 6000.6.10f1 Compass rerun passed 108 PlayMode and 108 EditMode tests, with 27 optional PlayMode captures skipped. The four profile journeys are included in PlayMode. The separate .NET geography suite passed 189 checks. These changes have no physical install or store submission in this run.

## Compass 0.2.3 release

Store checks ran December 27, 2026 from 23:55 to 23:59 UTC. Hardware retries continued through December 28 at 00:05 UTC. No submissions or release settings changed.

| Target | Publishing status | Evidence and next check |
| --- | --- | --- |
| Quest 3 and 3S · [Meta Horizon Store](https://www.meta.com/experiences/companion-compass/1510806912112263/) | **Submitted.** [Meta v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/build/) uses the [live v2 listing](https://developers.meta.com/vr/manage/applications/1510806912112263/store-metadata/1575957008930586/) and [0.2.3 build 20](https://developers.meta.com/vr/manage/applications/1510806912112263/builds/1577514975441456/). The LIVE channel still reports 0.1.0. | **Quest 3 passed 44/44 scripted checks on build 20.** Two full sleep cycles on the regular app reproduced XR_ERROR_LAYER_INVALID. No Quest 3S hardware run. Build 23 rejected a frame on wake one and logged no frame error on wake two. Removed the test copy. Build 24 (Unity 40dc1f6) passed the local provider shutdown test. Its two physical wake cycles are pending. |
| PICO 4 Pro · [Global Consumer Store](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485) | **Under review.** The [PICO 4 Pro global release](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485/7719302654094376965) is a full release of 0.2.3 (20). | Verified directly in the signed-in PICO consumer console. The earlier device checks used an emulator. |
| Immersive Android XR · [Google Play](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) | **Published.** [Play submission 9](https://play.google.com/console/u/0/developers/6572821238491971082/app/4972625800646979815/publishing/submission-activity/9/details) lists 0.2.3 (21) for a full Android XR production rollout. | The Google Play release uses the shared mobile package. The standalone XREAL APK below has a separate package and release signer. |
| XREAL Aura with Puck | **Standalone 0.2.3 (20).** Verified the signed release and installed APK against the recorded digest. | **44/44 scripted checks passed on the Puck.** Reconnected by USB, recovered the same process and removed the isolated test app. The original package list and signed release APK matched. Regular Compass regained focus and showed 80 public labels. |
| Steam Frame · [Steamworks](https://partner.steamgames.com/newpartner/) | **Identity verification pending.** Confirmed in Steamworks onboarding. | The private Frame package is separate from Steam distribution. No public release confirmed. |

- **Meta listing.** [Submission v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/) shows Submitted and the store metadata shows Live in Store. The listing and the submitted update have separate statuses.
- **Quest 3 resume.** Isolated 0.2.3 (24) from Unity 40dc1f6 removed the old layer before each restart. From OpenXR READY, passthrough returned in 19 ms both times and focus in 44 ms and 41 ms. A third, shorter interruption also recovered. All used one process. The original package list and release digest matched after cleanup. No visual inspection through the lenses was performed.
- **Quest comparison.** Build 20 passed its 44-step walkthrough but rejected a layer on both wakes. Build 23 rejected one on the first wake. The corrected checker ignores a startup restart before passthrough exists. It rejected both older captures and passed the untrimmed build 24 log and each commanded cycle separately.
- **XREAL Puck.** Signed build 20 and its test copy were based on Unity 57082b5. The Puck used a different ADB server from the Quest. The scripted journey recorded 44 successful checks and DONE, covering synthetic QR approval and Memory, sign-out, north alignment, search, route retry, turns, off-route recovery and finish. The test app logged nonfatal SDK messages about optional Play asset packs and an unsupported Meta hand-tracking hint.
- **Place selection.** Four one-second samples dropped to 14, 12, 24 and 16 FPS during the London run. Indexing names across sources reduced selection time for 14,779 synthetic places from 2,885 ms to 18 ms on the Mac (median of seven runs). Both implementations selected the same 80 labels. Hardware performance remains unverified for the change.
- **Regression results.** All 41 Python tooling cases and 164 geography tests passed. The local benchmark also matched the prior ordered results in 1,000 randomized cases. Unity passed 105 Edit Mode and 104 Play Mode tests including Quest and XREAL walking. Another 27 Play Mode tests were skipped. Isolated Quest build 25 (Unity 85d4499) passed local package and debug signature checks. It has not been installed or submitted.
- **Physical test scope.** Live account approval, optical QR scanning and outdoor walking remain unverified on this retry. No personal location was sent. The 10th-generation iPad was left untouched.
- **Previous route comparison.** The live London request returned 346 m and five maneuvers. The mobile and Unity engines agreed through arrival on all 124 simulated fixes on the Mac.
- **Release numbering.** Build 22 is a local Apple device build. Check the highest accepted code on each store track before the next upload.

### Recover a Puck connection on macOS

When macOS sees the Puck but the default ADB server lists only Quest, check which local ADB process owns USB. Use \`lsof -nP -a -c adb -iTCP -sTCP:LISTEN\` to identify the listening ports. Run \`adb -P "$PORT" devices -l\` against the active local server and confirm the target serial with \`adb -P "$PORT" -s "$PUCK" shell getprop ro.serialno\`. The port can change. Leave the other server running during parallel headset tests.

If a test loses its connection, confirm the same device and process before collecting the earlier log. Before cleanup, verify that the isolated package was created by this run and that its APK digest matches. Confirm that the original packages and signed release digest match after removal.

### Quest 3 resume regression

The regular app on build 20 rejected a layer during both wakes. In Unity OpenXR 1.19, normal removal dequeues the active layer, while provider disposal frees its native arrays directly. The first fix depended on the application pause callback, which can arrive after session teardown. Compass now listens for OpenXRLayerProvider.Stopped on both paths. It removes only initialized passthrough entries from the native frame queue by their current order. Disabling the component detaches the listener. Meta retains ownership of the layer and recreates it. This only runs in the Compass Android Quest build.

Use the regular standalone build with a sample position. Start the following capture while Compass is focused. Let the headset sleep, wake it and return to Compass. Repeat for a second full sleep cycle. Leave it visible for another 15 seconds, then stop the capture with Ctrl+C. Use the same process throughout. A changed PID or missing transition requires a new capture.

```sh
pid=$(adb -s "$QUEST" shell pidof com.companionintelligence.compass.unity | tr -d '\r')
test -n "$pid" && adb -s "$QUEST" logcat --pid="$pid" -v time -T 1 OpenXR_SessionImpl:I OpenXR_Passthrough:I RuntimeTelemetryThread:W Unity:V AndroidRuntime:E libc:F '*:S' > "$LOG"
python3 tools/check_compass_xr_resume.py --sleep-cycles 2 --require-dequeue < "$LOG"
```

Set QUEST to the selected device and LOG to a fresh private local file. Keep logs off the PR. The checker requires a runtime focus loss and return, and fails on invalid layers or a crash even when a later line reports focus. Inspect the headset for blank or frozen frames separately. A startup interruption before passthrough is created cannot count as a sleep. Once passthrough is present, the checker requires the removal event before READY. Check the headset power state separately to distinguish sleep from a runtime restart. Omit --require-dequeue when evaluating earlier builds. Both 20 and 23 failed the frame check. A menu interruption alone cannot count as sleep. Use a fresh PID and capture from before sleep through both returns, including the first frame after each wake.

## Compass 0.2.2 release (historical)

Checked December 26, 2026 at 21:26 UTC. [Compass #172](https://github.com/companionintelligence/companion-compass/pull/172) and [Unity #121](https://github.com/companionintelligence/companion-unity/pull/121) merged. Google Play published both production tracks.

| Target | Publishing status | Evidence and next check |
| --- | --- | --- |
| Quest 3 and 3S · [Meta Horizon Store](https://www.meta.com/experiences/companion-compass/1510806912112263/) | **0.2.2 (18) submitted for review.** Replaced 16 in [Meta submission v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/). Meta still lists 0.1.0 on LIVE. Meta requires release scheduling after approval. | **Quest 3.** Reopened 18, confirmed OpenXR focus and 80 public labels. The headset slept before a scan. Camera permission remained off. No QR decode or authenticated read was recorded. Earlier isolated run passed 44 scripted checks. Quest 3S was outside this run. |
| PICO 4 Pro · [Global Consumer Store](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485) | **0.2.2 (18) under review.** Replaced 16. [PICO Global](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485/7719302654094376965) confirmed the matching package checksum, PICO 4 Pro and full release upon approval. | On the PICO emulator, controller input aligned north, revealed 80 nearby places, selected Waterloo Bridge and started the guide at 323 m and 26° right. |
| Immersive Android XR · [Google Play](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) | **0.2.2 (19) published.** [Play submission 8](https://play.google.com/console/u/0/developers/6572821238491971082/app/4972625800646979815/publishing/submission-activity/8/details) records the full rollout on the dedicated Android XR track. | Android XR emulator loaded 80 public places. Hand input selected Tower Lifeboat Station. A 22° left turn changed the guide from 17° right to 39° right and back. Distance held at 437 m. |
| XREAL Aura with Puck | **0.2.2 (18) signed and installed.** Standalone Unity package. The Google Play XR listing uses a separate application ID and code 19. | **Puck unavailable on retry.** USB did not enumerate and the paired wireless endpoint refused the connection. The earlier physical run verified the signed APK and 44 scripted checks. Android confirmed relaunch after cleanup. The last focus check, camera scan and authenticated read remain open. |
| Steam Frame · [Steamworks](https://partner.steamgames.com/newpartner/) | Valve identity verification pending. No app ID or public depot. | Signed build 18 packaged for private compatibility testing. Verified ZIP integrity and the enclosed APK checksum. The package remains private and unsent. |

### Live service and device checks

- Valhalla returned a 346 m London walk with five instructions using public sample coordinates. The mobile and Unity route engines agreed on 124 replayed fixes, including weak accuracy, leaving the path, rejoining and arrival. The pin was 16.7 m from the last walkable point. No real location was sent for routing.
- Both signed headset APKs contained the scanner and the platform camera permission. Eight decoder checks passed on synthetic frames. Mobile displays an approval QR for a second device. Quest and XREAL can scan a browser QR. Live optical pairing, account approval, Memory places and outdoor walking remain unverified on all four devices.
- Demo 1 returned a public GraphQL type without authentication and rejected a protected read with UNAUTHENTICATED. The reviewer profile had 14 geolocated events in a read-only aggregate. Those checks do not establish a successful app sign-in or authorized read.
- Play Console marked both 0.2.2 production updates Published on December 26 at 12:36 PM, as displayed in the console. Meta v4 and PICO Global still show build 18 submitted. Apple still shows build 18 waiting for review. Steamworks identity verification remains pending.

**Version numbers.** Use one major.minor.patch version across stores. Increment the patch for fixes, the minor version for features and the major version for incompatible changes. Allocate a new pair for a rebuild even when the customer version stays the same. Reserve an even build for Apple, Play mobile and standalone headsets, followed by the next odd code for Play XR on the shared Play listing. Release 0.2.2 used 18 and 19. Release 0.2.3 used 25 on the standalone headsets, 27 for Play XR and 30 for Apple and Play mobile, as listed above. See the [release procedure](https://github.com/companionintelligence/companion-compass/blob/80e4ff727bcf42b9e92df2680fae29b821e1a7e8/mobile/README.md#version).

### Checks for 0.2.2

- Earlier physical run. Both installed headset packages matched their signed release files. The regular builds used a sample London position. The Puck reconnected over USB with its glasses attached after wireless debugging refused the connection. The Puck logged an unavailable Play asset pack class and an unsupported Meta hand frequency hint. It reached OpenXR focus and displayed 80 public labels from Wikipedia and OpenStreetMap.
- The headset test copies used scripted pointer events, simulated QR approval, synthetic Memory history and sample coordinates. They tested sign-out, typed search, pin selection, walking consent, retry, both turns, leaving the route, rejoining, arrival and finish. Physical camera scanning, live SSO approval, live private data and outdoor walking remain unverified.
- Unity 6000.6.10f1 passed all 102 active PlayMode tests in one rerun, with 27 optional capture tests skipped. Coverage included the simulated Aura and Quest rigs, Memory, search, maintaining a selected pin during a drag and turning the guide arrow.
- The Axios version embedded in the matching JavaScript asset was 1.23.0 in the IPA, APK and mobile bundle. The generated Unity transport set the redirect limit to zero before sending a request in all four build directories. The native IL2CPP library matched byte for byte across XREAL, the Android XR APK and the Play XR bundle. These are package checks. No live redirect test was run.
- Google confirmed both uploaded bundle hashes. All 72 files compared in the XR APK and AAB matched, and four native symbol build IDs matched. Play Console has since marked both production changes Published.
- The first XR emulator lost its network. After restart, Wikipedia and OpenStreetMap returned places for the sample London position. Unity logged an unavailable Play asset pack class and unsupported OpenXR calls. The bundle has only a base module. Rendering, selection and head turns worked. The final crash log was empty.
- Registered checks on the merged revisions reported 11 OK, two warnings and 41 skips for Compass, and six OK, two warnings and 55 skips for Unity. The generic Quint runs warned at seed 1 and 10 steps in Compass. Unity has no matching Quint models. The Compass consent check timed out under load. All 23 checks passed with a longer timeout, including 20,000 traces of 30 steps at seed 0x1c0. The original command then passed the consent check in 72.7 seconds with its default limits.

## Earlier headset builds · December 26 UTC

[Unity #114](https://github.com/companionintelligence/companion-unity/pull/114) merged at `1dfc1e0`. Unity 6000.6.10f1 passed 105 Compass EditMode and 102 PlayMode cases, with 27 optional captures skipped. Seven package-checker tests passed. The specification tool reported missing Quint files for Scan and Compass. Physical checks followed the simulator run. The first non-PICO exports contained a stale 4 KB PICO library. The replacement Quest, XREAL and Steam Frame packages passed the 16 KB check after a clean export. Play XR matched 72 Unity assets and libraries and all four native symbol tables.

The XR emulator reported an unavailable Play Asset Delivery class and hand frequency hint. OpenXR retried without texture arrays. A test helper clicked the enabled Proceed button in the system dialog and was removed. A simulated right hand then selected a landmark at 17 m. The cue changed from 24° right to Straight ahead on the return turn. The crash buffer was empty.

| Target | Publishing status | Evidence and next check |
| --- | --- | --- |
| Quest 3 and 3S · [Meta Horizon Store](https://www.meta.com/experiences/companion-compass/1510806912112263/) | Published v3 with build 15, the new cover, copy and trailer. Meta confirmed [v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/) **submitted for review** with code 16, SHA-256 prefix `93d40d15941b`. | Updated Quest 3 in place from 15. The hash matched the Meta upload. No 3S hardware run. The signed app reached OpenXR focus. All 44 scripted account, Memory, search and walking checks passed with OpenXR focus. Test copy removed. |
| PICO 4 Pro · [Global Consumer Store](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485) | Global Consumer Store build 16 replaced 15 and is **under review**. PICO verified the signature and the upload matched the tested APK. Release on approval, subject to the store’s batch schedule. | The PICO emulator showed 80 places. The right controller aligned north, selected Waterloo Bridge and opened Follow guide at 323 m and 26° right. Short taps initially missed under load. Retest on hardware. |
| Immersive Android XR · [Google Play](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) | Build 17 **in production review** for full rollout. Google finished the automated checks and confirmed review on the dedicated XR track. Managed publishing is off. Mobile production stayed on 16. | The API 34 emulator reached OpenXR focus. Simulated hands aligned north, selected a pin and followed it through a 22° turn and return. Confirm short taps and the guidance display on hardware. |
| XREAL Aura with Puck | Standalone build 16 signed with the XR release key. ARM64, target SDK 36. SHA-256 starts with `a47f6fe29e2d`. Uses the Unity package ID. | Installed standalone 16 over 15 and verified the installed digest. This uses the Unity ID, separate from Play XR 17. The signed app reached OpenXR focus. All 44 scripted account, Memory, search and walking checks passed with OpenXR focus. Test copy removed. |
| Steam Frame · [Steamworks](https://partner.steamgames.com/newpartner/) | Private preview 16 packaged. APK SHA-256 starts with `444fb948e241`. The signed-in Steamworks publisher page shows **Identity Verification Pending**. Valve received the latest document December 23 and advises allowing up to 45 business days. | Checked the ARM64 signature, 16 KB compatibility, ZIP integrity and checksum. Confirm the app ID after verification and test Lepton on hardware. No public depot or tester distribution. |

### Hardware follow-up

[Compass #169](https://github.com/companionintelligence/companion-compass/pull/169) merged at `f2ec093` and [Unity #117](https://github.com/companionintelligence/companion-unity/pull/117) at `d094e00`. Both changed only documentation. The installed builds use Compass `14bedb7` and Unity `1dfc1e0`.

Both Android 14 headsets received signed Unity 0.1.0 (16) updates in place. Both device SHA-256 digests matched the release artifacts. Android reported 1,020 ms for the Quest 3 activity to launch and 276 ms for the Puck. These measurements exclude OpenXR readiness.

The Quest 3 initially lost focus. Bringing the same test activity to the foreground let the journey finish. The tests use scripted Unity pointer events, simulated Portal and Memory responses and a fixed route. They check QR display and renewal, approval, authenticated history, sign-out, search, detail selection, consent, retry, turning, going off path, rejoining and arrival. This does not exercise controller accuracy, camera QR scanning or live navigation.

The Puck first lost USB, then paused before the script started because Android detected the glasses were off (`xr_doff`). With the glasses awake, the same build completed the same 44 checks as the Quest. Both devices reported OpenXR focus during the tests. After cleanup the signed apps regained focus, their hashes matched again and the original Compass package lists were intact.

Both devices logged a missing Play Asset Delivery class and an unsupported Meta hand-tracking frequency hint during startup. The installed release APKs use embedded assets. The older Quest QA app and the Puck’s panel and diagnostic apps were left in place.

**Version scope.** Unity [#115](https://github.com/companionintelligence/companion-unity/pull/115) added a redirect limit of zero to the shared HTTP client used for Companion Account sign-in after build 16 was packaged. The signed headset tests do not cover that change. Include it in the next build and verify sign-in against the intended endpoint.

**Unity simulator rerun on `d094e00`.** 102 PlayMode passed, 27 skipped. 105 EditMode passed, 0 skipped. The simulated Aura rig passed sign-in, Memory, search and filters. Fake services covered account behavior. Live redirects and hand or controller accuracy remain unverified.

See [Android packaging checks](../Assets/Build/README.md) and the [public device guide](https://docs.ci.computer/docs/companion-compass/devices). Store acceptance does not establish that a build ran on hardware.

## Get oriented

1. **Enter coordinates** appears when Compass needs a fix. Enter latitude, select **Next**, then enter longitude and select **Set**. Choose **+/−** for south or west. For this example, use 37.8029 and −122.4484. Cancel leaves the previous position unchanged.
2. **I face north** records a rough heading. Face a known north direction before confirming. An empty dial means the heading is unknown. If you recenter, Compass keeps your position and may ask for north again.
3. **Show places** makes room for pins. **Menu** brings Home back. **Search** and **Filters** in the dock open directly.

On Quest, PICO and XREAL, a valid sample supplied at launch can run without asking for location access. If you already granted permission, Compass can still use a more accurate device fix. Launch normally to request device location. Entering coordinates on Home is also available without a location grant.

Leave **Search** open as places arrive. A result from one layer can appear while another layer is still loading. **Position → Details** shows which providers answered. If a layer timed out, its previously loaded places can remain visible.

| Explore | Search |
| --- | --- |
| ![Pins above a three-button dock](compass-headset/01-explore.jpg) | ![Controller letters and numbers with a Find action](compass-headset/03-keyboard.jpg) |

## Pick a place and follow its bearing

Select a pin to see what it is. To search, spell a place name with the controller and choose **Find**. If earlier results are visible, choose **Letters** to edit the query. Choose a result to see its source, distance and bearing.

| Place details | Follow guide |
| --- | --- |
| ![Rose Garden card with a Follow guide action](compass-headset/05-place.jpg) | ![Direction arrow and distance with Menu at the side](compass-headset/06-guide.jpg) |

Choose **Follow guide** to reveal the arrow and distance. The arrow gives a straight-line bearing. It cannot check roads, paths or obstacles. **Menu** restores the place card, **Back** keeps the destination, and **Clear** ends guidance. You can select a different pin during place guidance.

## Adjust the view

| Which pins appear | Where north is |
| --- | --- |
| ![Categories with Parks unchecked](compass-headset/07-categories.jpg) | ![Crosshair above the landmark confirmation panel](compass-headset/09-alignment.jpg) |

- **Filters → Categories** shows the color and icon for each category. Checked entries appear on the horizon. Select **All** to bring them back.
- **Position → Details** shows the active fix and feed information. If the view is empty, check the radius and sources, then use **Refresh**.
- **Aim at a place** starts calibration on supported headsets. Pick a real landmark you can identify. Centre the crosshair on the landmark and select **Set**. On PICO and Steam Frame, which do not show the surroundings, Compass offers neither this nor **Walk**; use **I face north** instead.
- **Settings → Companion Account** starts optional sign-in. Approve the code on your own device. Keep mirrored QR codes and keys private. With a connected Memory, open **History**, choose a day and select **Trail of the day** to see recorded visits.

## Reproduce the walkthrough

The images above are scaled Unity Editor renders of the Quest profile with a licensed 360° background and synthetic data. The sample coordinates and panoramas are independent. See [the capture instructions](../tools/compass-hdri.md) to render the full-resolution PNG and H.264 sequences. Each film exercises real Compass controls, a simulated Portal approval and synthetic Memory results. Exclude the private sign-in and account screens from shared edits.

| Profile | Example scene | Checks still needed on hardware |
| --- | --- | --- |
| Quest 3 and shared 3S layout | Quest 3 rig and garden panorama | Both controllers, hand menu, readability, recenter and sustained tracking |
| XREAL Aura | Optical palette over a panorama | Outdoor contrast, Puck input and alignment |
| PICO 4 Pro | Opaque black | Controller ray, keyboard, location and runtime camera support |
| Steam Frame | Opaque green | Standalone startup under Lepton, both controllers and recenter |

These checks apply to the revised interface. Existing signed builds, submitted store screenshots and earlier hardware results are separate.
