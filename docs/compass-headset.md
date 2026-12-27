# Companion Compass on a headset

Point a controller at an action and press the trigger. The highlighted button on Home tells you what to do next. Public places work without an account.

| Previous Home | Revised Home |
| --- | --- |
| ![Previous Home with small controls and diagnostics](compass-headset/previous.jpg) | ![Home with a bearing dial, heading and Show places](compass-headset/02-home.jpg) |
| Eight actions competed for attention alongside sensor readings. | A single action changes as position, alignment and destination change. Position → Details holds the sensor and feed information. |

## Walking cues in the release candidate

The [guide](../Assets/Apps/Compass/Scripts/Search/GuideArrow.cs) keeps the next manoeuvre on the first line when you glance sideways. The second line says where the path lies relative to your head. For example, a left turn can still be ahead even while the current path is on your right. A missing heading hides the route arrow. A weak fix pauses the route. On a long itinerary, choose **Current step** to return from another page.

The [walking tests](../Assets/Apps/Compass/Tests/Editor/CompassWalkingTests.cs) cover left, right and rear glances, missing orientation, loss of position, arrival drift and the boundary between public walking routes and private Memory bearings.

## Compass 0.2.3 release

Checked December 27, 2026 at 00:56 UTC. [Compass #174](https://github.com/companionintelligence/companion-compass/pull/174) merged at 3ae22fd and [Unity #123](https://github.com/companionintelligence/companion-unity/pull/123) at ff126c7.

| Target | Publishing status | Evidence and next check |
| --- | --- | --- |
| Quest 3 and 3S · [Meta Horizon Store](https://www.meta.com/experiences/companion-compass/1510806912112263/) | **Submitted for review.** [Meta v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/build/) uses 0.2.3 (20). The live channel still serves 0.1.0. Schedule the update after approval. | Quest 3 installed APK matched the signed file. OpenXR reached focus and rendered 76 public labels. Meta passed both automated security tests. No 3S hardware run. The isolated run passed 44 scripted checks including QR display, Memory, search, route retry, turns, resume, arrival and Finish. Removed the temporary app and verified the original package list, release checksum and OpenXR relaunch. |
| PICO 4 Pro · [Global Consumer Store](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485) | **Under review.** [PICO 4 Pro global release](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485/7719302654094376965) is under review for 0.2.3 (20). Signature passed and checksum matched. Release upon approval. | PICO emulator aligned north, showed 80 places and selected Waterloo Bridge. The live route preview showed 866 m and about 11 minutes on foot. No PICO hardware or arrival test. |
| Immersive Android XR · [Google Play](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) | **In review.** [Play submission 9](https://play.google.com/console/u/0/developers/6572821238491971082/app/4972625800646979815/publishing/submission-activity/9/details) includes 0.2.3 (21) for a full rollout after approval. Managed publishing is off. | The Android XR emulator reached OpenXR focus after confirming the system input prompt. A simulated hand aligned north and showed 80 nearby places. Play accepted the matching native symbols. |
| XREAL Aura with Puck | **Installed.** Standalone 0.2.3 (20) signed with the XR release key. Separate from Play XR. | Previously verified the installed APK, OpenXR focus and 76 public labels. The Puck was absent over USB and refused four wireless connections. The simulated Aura completed the 147 m walk in Unity. A physical walk in the glasses remains unverified. |
| Steam Frame · [Steamworks](https://partner.steamgames.com/newpartner/) | **Identity verification pending.** No public depot confirmed. | Rebuilt private build 20 package. Checked the signing certificate, ZIP integrity and enclosed APK checksum. No Frame hardware test or external distribution. |

- **Physical iPad retest.** The 12.9-inch iPad Pro and 10th-generation iPad each logged all 26 checkpoints using isolated build 20. Both withheld the route request until consent, handled a simulated HTTP 503, fetched a live route to the London Eye, left and rejoined the route, reached arrival and returned to Explore with Finish. Both temporary apps were removed. The original apps reopened on builds 20 and 7 respectively. These tests used scripted movement. The iPhone and Puck hardware runs remain unverified.
- **Physical coverage.** Installed regular build 20 on the iPhone 17 Pro Max, iPad Pro, Quest 3 and XREAL Puck without removing existing app data. The Apple devices used development signing for the same revision as the distribution archive. Both headsets used the signed release APKs with a public San Francisco sample position. The owner confirmed live sign-in and Memory places on both Apple devices and successful browser QR scans and Memory loading on both headsets. Earlier automated logs stopped before seeing the scans. The Apple apps display a QR for a second device. The headsets scan a QR displayed by the browser.
- **Live services.** The Portal issued a device code and reported pending approval. The protected Memory query rejected anonymous access. From the test host, the three read-only store profiles each returned 14 synthetic pins. The London sample has zero nearby demo pins and the San Francisco sample has seven. Use San Francisco to verify Memory. Use the public London route for walking.
- **Walking retry.** The live service returned a 346 m London route with five maneuvers. Mobile and Unity agreed on all 124 simulated positions through arrival. The iPhone simulator completed a separate off-route and recovery test. A separate Unity PlayMode test on the simulated XREAL Aura used a 147 m fixture. It searched for Garden Pavilion, waited for consent, retried a failed route, advanced through left and right turns, went off course, resumed, arrived and returned to Explore after Finish. The earlier Quest test used a scripted route and test servers. No real location was sent and no outdoor walk was performed.
- **Scripted journeys.** Isolated builds on both physical iPads and the iPhone 17 Pro Max and iPad Pro simulators (iOS 27) exercised a scripted grant, a rejected switch that preserved the existing grant, sign-out, search, live route retrieval, leaving and rejoining the route, arrival and Finish. The final code request, pending response and cancellation used the live sign-in service. Synthetic QR checks do not verify an optical scan.
- **Earlier release checks.** 323 focused unit tests passed, as did type checking, lint on the changed files, the production build, 15 cross-origin preflights and eight synthetic QR frame checks. Two release numbering tests and 35 mobile shell tests also passed. The first Chromium and WebKit run passed 50 of 53. Three Chromium map checks passed separately without source changes. All 32 compiled native assets matched before and after the web optimization. The lazy-loading regression in tests-e2e/location-egress.spec.ts failed on the original import and passed with the fix.
- **Build inputs.** Mobile release revision 5d8cad9 includes the protected Memory access check and the fix that keeps Finish available after arrival. Unity #122 changed documentation. The standalone headset packages were rebuilt with Gradle from existing exports after checking that Assets, Packages, ProjectSettings and tools matched the merged revision. This was not a clean IL2CPP compilation. The app payload check accounted for the new manifest and the native linker build ID.
- **Next build pair.** Use 22 for Apple, Play mobile and standalone headset builds and 23 for the shared Play XR listing, subject to a new check of the highest uploaded code.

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

**Version numbers.** Use one major.minor.patch version across stores. Increment the patch for fixes, the minor version for features and the major version for incompatible changes. Allocate a new pair for a rebuild even when the customer version stays the same. Reserve an even build for Apple, Play mobile and standalone headsets, followed by the next odd code for Play XR on the shared Play listing. Release 0.2.2 used 18 and 19. Release 0.2.3 uses 20 and 21. See the [release procedure](https://github.com/companionintelligence/companion-compass/blob/80e4ff727bcf42b9e92df2680fae29b821e1a7e8/mobile/README.md#version).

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
- **Aim at a place** starts calibration on supported headsets. Pick a real landmark you can identify. Centre the crosshair on the landmark and select **Set**. In an opaque view use known north instead.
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
