# Companion Compass on a headset

Point a controller at an action and press the trigger. The highlighted button on Home tells you what to do next. Public places work without an account.

| Previous Home | Revised Home |
| --- | --- |
| ![Previous Home with small controls and diagnostics](compass-headset/previous.jpg) | ![Home with a bearing dial, heading and Show places](compass-headset/02-home.jpg) |
| Eight actions competed for attention alongside sensor readings. | A single action changes as position, alignment and destination change. Position → Details holds the sensor and feed information. |

## Store builds checked on December 22 UTC

| Target | Store status | Next check |
| --- | --- | --- |
| Quest 3 and 3S | [Free release](https://www.meta.com/experiences/companion-compass/1510806912112263/) with code 2. Meta lists code 15 as submitted. | Schedule the update after approval. |
| PICO 4 Pro | The global store accepted the signed build 14 with PICO Integration 3.4.0 and shows it under review. | Check approval and validate the controller and runtime on hardware. |
| Android XR | The existing [Play listing](https://play.google.com/store/apps/details?id=com.companionintelligence.compass) has immersive code 15 for the internal Beta group. | Check an eligible tester’s install before expanding distribution. |
| XREAL Aura | Signed standalone code 15 uses the Unity ID. The Play test uses the mobile ID. | Confirm the Play variant on the Puck with glasses attached. |
| Steam Frame | Private ARM64 package and draft depot for code 14. Steamworks requires organization verification. | Complete onboarding and verify the Lepton launch on a headset. |

See [Android packaging checks](../Assets/Build/README.md) and the [public device guide](https://docs.ci.computer/docs/companion-compass/devices). Store acceptance does not establish that a build ran on hardware. No new physical tests were performed for this release pass.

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
