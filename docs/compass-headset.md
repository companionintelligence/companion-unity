# Companion Compass on a headset

Point a controller at an action and press the trigger. The highlighted button on Home tells you what to do next. Public places work without an account.

| Previous Home | Revised Home |
| --- | --- |
| ![Previous Home with small controls and diagnostics](compass-headset/previous.jpg) | ![Home with a bearing dial, heading and Show places](compass-headset/02-home.jpg) |
| Eight actions competed for attention alongside sensor readings. | A single action changes as position, alignment and destination change. Position → Details holds the sensor and feed information. |

## Walking cues in the release candidate

The [guide](../Assets/Apps/Compass/Scripts/Search/GuideArrow.cs) keeps the next manoeuvre on the first line when you glance sideways. The second line says where the path lies relative to your head. For example, a left turn can still be ahead even while the current path is on your right. A missing heading hides the route arrow. A weak fix pauses the route. On a long itinerary, choose **Current step** to return from another page.

The [walking tests](../Assets/Apps/Compass/Tests/Editor/CompassWalkingTests.cs) cover left, right and rear glances, missing orientation, loss of position, arrival drift and the boundary between public walking routes and private Memory bearings.

## Compass 0.2.2 release

Checked December 26, 2026 at 19:34 UTC. [Compass #170](https://github.com/companionintelligence/companion-compass/pull/170) merged as `83f4160` with Axios 1.23.0. [Unity #118](https://github.com/companionintelligence/companion-unity/pull/118) merged as `4edfacb`. It includes [the redirect fix](https://github.com/companionintelligence/companion-unity/commit/a28b7820ec2941887d024034a1c48a21c6af73fd) from Unity #115. Mobile packages use the 0.2.2 settings from [80e4ff7](https://github.com/companionintelligence/companion-compass/commit/80e4ff727bcf42b9e92df2680fae29b821e1a7e8). Unity packages use the merged runtime with isolated Compass version settings. This round uses simulators. The prior physical run covered mobile 13 and headset 16.

| Target | Publishing status | Evidence and next check |
| --- | --- | --- |
| Quest 3 and 3S · [Meta Horizon Store](https://www.meta.com/experiences/companion-compass/1510806912112263/) | **0.2.2 (18) submitted for review.** Replaced 16 in [Meta submission v4](https://developers.meta.com/vr/manage/applications/1510806912112263/submissions/1576798515513102/). Build 15 was live at submission. Meta requires release scheduling after approval. | [Build 18](https://developers.meta.com/vr/manage/applications/1510806912112263/builds/1577137105479243/test-results/) passed malware and security checks. Unity simulation covered input and guidance. No Quest hardware test this round. |
| PICO 4 Pro · [Global Consumer Store](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485) | **0.2.2 (18) under review.** Replaced 16. [PICO Global](https://developer.picoxr.com/newconsole/organization/7718953187985866805/overview/7718980726000402485/7719302654094376965) confirmed the matching package checksum, PICO 4 Pro and full release upon approval. | On the PICO emulator, controller input aligned north, revealed 80 nearby places, selected Waterloo Bridge and started the guide at 323 m and 26° right. |
| Immersive Android XR · [Google Play](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) | **0.2.2 (19) in production review.** Full rollout on the Android XR track, submitted with mobile 18. Google accepted the native symbols. | Android XR emulator loaded 80 public places. Hand input selected Tower Lifeboat Station. A 22° left turn changed the guide from 17° right to 39° right and back. Distance held at 437 m. |
| XREAL Aura with Puck | **Standalone build 18 signed.** No separate XREAL store submission. | Verified XR release signature and 16 KB alignment. Device testing still covers the earlier build. |
| Steam Frame · [Steamworks](https://partner.steamgames.com/newpartner/) | Valve identity verification pending. No app ID or public depot. | Signed build 18 packaged for private compatibility testing. Verified ZIP integrity and the enclosed APK checksum. The package remains private and unsent. |

**Version numbers.** Use one major.minor.patch version across stores. Increment the patch for fixes, the minor version for features and the major version for incompatible changes. Allocate a new pair for a rebuild even when the customer version stays the same. Reserve an even build for Apple, Play mobile and standalone headsets, followed by the next odd code for Play XR on the shared Play listing. This release uses 18 and 19. The next available pair is 20 and 21 unless another upload claims either number first. See the [release procedure](https://github.com/companionintelligence/companion-compass/blob/80e4ff727bcf42b9e92df2680fae29b821e1a7e8/mobile/README.md#version).

- The Axios version embedded in the matching JavaScript asset was 1.23.0 in the IPA, APK and mobile bundle. The generated Unity transport set the redirect limit to zero before sending a request in all four build directories. The native IL2CPP library matched byte for byte across XREAL, the Android XR APK and the Play XR bundle. These are package checks. No live redirect test was run.
- The release helper passed its allocation and Unity staging tests, including a rebuild and an out-of-band upload.
- Unity 6000.6.10f1 passed 105 EditMode checks and all 102 active PlayMode cases across runs. The last full PlayMode run passed 101, skipped 27 optional captures and logged a Burst timeout on Aura search. The isolated rerun passed. The moving-marker test now waits for the selected ID to move. Bus resume passed after the timeout on the prior run.
- Google confirmed both uploaded bundle hashes. All 72 files compared in the XR APK and AAB matched, and four native symbol build IDs matched. Play Console confirmed both changes are in review after automated checks. The new production builds have yet to be confirmed live.
- The first XR emulator lost its network. After restart, Wikipedia and OpenStreetMap returned places for the sample London position. Unity logged an unavailable Play asset pack class and unsupported OpenXR calls. The bundle has only a base module. Rendering, selection and head turns worked. The final crash log was empty.
- Registered checks reported no errors. Compass had 11 OK, two warnings and 41 skips. Unity had six OK, two warnings and 55 skips. The generic Quint runs logged warnings at seed 1 and 10 steps in Compass and reported missing model files in Unity.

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
