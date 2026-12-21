# Compass 360° Editor capture

Use the Unity Editor to exercise Compass without a headset, account or camera. The explicit PlayMode tests in `CompassHdriTests.cs` use the real Compass rig, application, place feed, button handlers, filters, search, guide, sign-in and trail renderer. The location, public places, Portal approval and private Memory responses are fixtures. The park and square are visual backgrounds, independent of the San Francisco test coordinates. Neither scene has depth or walking parallax.

## Camera isolation

Before the first frame, the screenshot harness disables the phone tracking fallback, live camera background, camera manager and AR session. This keeps an Editor run that exceeds the 20 second fallback timeout from opening the host webcam. The capture camera uses the local skybox or an opaque clear color. Per-frame checks reject active camera sources or a world card outside the visible rectangle. The test waits for the panel to settle after an XR origin height change and looks toward its current bearing after panning. If any test fails, discard its partial output.

## Prepare local textures

Use trusted 4096 × 2048 equirectangular EXRs. The optional third photo supplies the night sky for the four `Moving_` tests. Keep source files, textures and output outside the repository. With Node 24 and a Companion-Compass checkout that provides `tests-e2e/ar-sim/panorama.ts` and its installed dependencies, run these commands from this repo's root.

```bash
export COMPASS_HDR_DIR="$(mktemp -d)"
export COMPASS_SCREENSHOT_DIR="$(mktemp -d)"
export COMPASS_FFMPEG="$(command -v ffmpeg)"
node --experimental-transform-types tools/compass-hdri.mjs ../Companion-Compass \
   "$HOME/Downloads/360HDRI/symmetrical_garden_02_4k.exr" \
   "$HOME/Downloads/360HDRI/buikslotermeerplein_4k.exr" \
   "$HOME/Downloads/360HDRI/rogland_moonlit_night_4k.exr"
```

The local RGB textures are 8 bits per channel with the southernmost row first. The web simulator's tone mapper sets the garden exposure to −0.1 stops, the square to zero and the optional `night.rgb` to −2.3 stops. You can supply your own photos or write those RGB files directly. Only the opaque scenes run without textures.

## Render

Close the Editor on this checkout before opening it in batch mode. Keep graphics enabled. The macOS encoder uses ffmpeg with VideoToolbox. Other platforms select libx264. Still captures work without ffmpeg.

```bash
/Applications/Unity/Hub/Editor/6000.6.10f1/Unity.app/Contents/MacOS/Unity \
  -batchmode -job-worker-count 3 -projectPath "$PWD" -runTests -testPlatform PlayMode \
  -testFilter 'Hdri_' -testResults "$COMPASS_SCREENSHOT_DIR/results.xml" \
  -logFile "$COMPASS_SCREENSHOT_DIR/editor.log"
```

Choose a new output folder per run. For the four moving layer videos, change the filter to `CompassScreenshotTests.Moving_` and use a separate empty `COMPASS_SCREENSHOT_DIR` to avoid overwriting the headset walkthroughs. For a subset, use a narrower test filter like `Hdri_Stills_Quest`, `Hdri_Video_Android` or `Hdri_Opaque_`. A complete run requests 22 tests, each covering one walkthrough in one output mode. Check the XML result before using any captures.

| Test suffix | Profile | PNG resolution |
| --- | --- | --- |
| Quest | Quest 3, shared 3S layout | 2560 × 1440 |
| Pico | PICO 4 Pro | 2560 × 1440 |
| Frame | Steam Frame | 2560 × 1440 |
| Aura | XREAL Aura | 2560 × 1440 |
| MacOS | Desktop QA, opaque background only | 2560 × 1440 |
| IPhone | Unity iPhone | 1320 × 2868 |
| IPad | Unity iPhone rig at a tablet viewport | 2064 × 2752 |
| Android | Unity Android phone | 1080 × 1920 |
| Tablet | Unity Android tablet | 1600 × 2560 |

The `public` folder contains 360° scenes using public sample points before sign-in. It is a local folder. The `opaque` folder provides two additional headset controls, a dark green Frame background matching the Compass player and a black PICO background for a build without a camera provider. The macOS test build uses its opaque desktop background, automatically aligns north and demonstrates moving a manual position 10 metres east. Use the opaque controls when the player lacks passthrough. The 360° scenes on those two rigs demonstrate a hypothetical view for readability tests only.

Each headset profile produces 19 PNGs and a 30 fps silent H.264 walkthrough. Phone and desktop profiles produce 14 PNGs. The headset run begins without a saved fix, enters both signed coordinates, verifies the resulting position, aligns north, opens the dock and uses its Search shortcut. The opaque PICO and Frame paths revisit Position instead of aiming through an opaque view. The final Settings screen introduces the optional Companion Account.

For a headset film, use the cumulative frame counts in the Editor log. File prefixes preserve older external links. The opening order is `00-start`, `00-latitude`, `00-longitude`, `00-align`, `02-home`, `01-explore`. The six `key-*` segments correspond to `03-keyboard`. Exclude everything after the final frame of `09-account` through the final frame of `11-connected` from shared films. This leaves 17 publishable stages per headset for editorial review.

The [illustrated headset guide](../docs/compass-headset.md) shows the flow. The headset master is 1920 × 1080. The mobile master is 1080 pixels wide at the profile aspect. The isolated camera pans through world labels, performs a keypad search, chooses the Rose Garden, verifies the guide, toggles a category, visits calibration or position controls, approves the simulated Portal login, loads history and shows the day trail. Unity updates the simulated application between camera steps. These test timings cannot measure hardware frame rate.

## Review boundaries

Login and connection shots 10 and 11 show a **fake** account and QR code. Keep them out of public material. Review listing media against the submitted binary, distribution rights and applicable store rules. Editor renders cannot verify a headset compositor, visibility through glasses, device tracking, real-world camera permissions, actual sign-in or a running store build. The Unity phone rig is separate from Swift and Capacitor.

## Quest field stories

Use the same graphics-enabled PlayMode runner and a fresh output directory for each story. Supply local 4096 × 2048 RGB8 files with the south pole first. Keep these assets outside the repository. The fixtures exercise Compass with a scripted viewpoint and XR pointer. Distances and locations are invented.

| Filter | Extra environment | Textures | Journey |
| --- | --- | --- | --- |
| `Hdri_GameNight_Quest` | None | `games_room.rgb` | Four synthetic Memory places. Look around from the sofa, drag from Maple Arcade to Puzzle Club, release, read Friday’s note and follow the bearing. Neither card may offer external walking directions for this private place. |
| `Hdri_Video_Quest` | `COMPASS_WALK=1 COMPASS_FIELD_STORY=1` | `games_room.rgb`, `symmetrical_garden_02.rgb`, `garden_lawn.rgb`, `pavilion.rgb` | Set the sample position, compare public places, check hours, search for the pavilion, consent, retry a failed request, follow turns, recover and finish. |

For the second story the garden path faces forward. The view changes at cuts to the lawn and pavilion. Those cuts do not demonstrate continuous tracking or a safe physical route. Keep the full uncut recording for QA. Label social edits as simulations and review any real faces, voices or private locations before publishing.
