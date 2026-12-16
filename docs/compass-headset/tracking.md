# Moving targets in Compass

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
