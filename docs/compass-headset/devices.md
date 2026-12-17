# Four moving layers on four devices

16 December 2026 · [iPhone and XREAL](https://github.com/companionintelligence/companion-compass/blob/codex/compass-native-layers-1216/docs/tracking/iphone-xreal.mp4) · [iPad and Quest](ipad-quest.mp4)

![Side-by-side Compass app views from the Boston bus sequence](ipad-quest.jpg)

Each narrated excerpt runs for 32 seconds. Open the raw file to play it if GitHub shows a download link. The bus starts at 0:00, the train at 0:08, the aircraft at 0:16 and the predicted satellite at 0:24. Each pair shows separate runs. The devices can select different vehicles.

[Latest device status and pause tests](recovery.md)

## Recording session before the sleep fix

| Device | Regular build installed after capture | Bus range | Train range | Flight range | Predicted satellite bearing |
|---|---|---|---|---|---|
| iPhone 17 Pro Max | iOS 0.2.0 (6), launched | 3,227 → 2,953 m | 79 → 558 m | 6,475 → 7,398 m | 5.8° → 6.7° |
| iPad Pro | iOS 0.2.0 (6), compatibility mode | 57 → 63 m | 810 → 1,189 m | 6,380 → 7,299 m | 5.7° → 6.5° |
| Quest 3 | Unity 0.1.0 (9), OpenXR focused | 143 → 232 m | 793 → 786 m | 4,339 → 3,974 m | 170.1° → 169.6° |
| XREAL Puck | Unity 0.1.0 (9), glasses detected and OpenXR focused | 402 → 636 m | 615 → 790 m | 3,885 → 3,842 m | 169.5° → 169.9° |

[Mobile readings](https://github.com/companionintelligence/companion-compass/blob/codex/compass-native-layers-1216/docs/tracking/device-capture.json) · [Headset readings](device-capture.json)

The table gives start and end readings for the same selected ID over each complete take. The video uses an eight-second excerpt of each take. Scripts used the running apps at a fixed viewpoint near Boston South Station. The MBTA and ADSB.lol supplied vehicle updates. The apps calculated satellite positions using a shared CelesTrak GP catalogue fetched at 19:07 UTC. A prediction cannot establish optical visibility.

- **Apple** used the compiled Capacitor shell at `0e34bd9`. The test invoked the feed controls, list and Track button. App-only snapshots show a scripted camera against illustrative panoramas. The native Swift client is a separate target. The test camera now reads raw RGB rows from the bottom up. A level view keeps sky above ground. The iPad sampled about four frames per second.
- **Headsets** used temporary signed Unity build 8 based on `8f18ab7`. The script called the layer selector, then rendered the running label and tracking code into a second, monoscopic camera with a solid background. The video excludes the room and system overlays. Installed build 9 omits the capture code. Both installed APK hashes matched the release files.
- **Media checks** decoded all 3,840 frames across the 16 individual clips. The clips hold samples according to elapsed time at 30 fps. The first Quest orbit take contained blank frames and was replaced. The Quest went to sleep during the second bus take. The video uses the complete first take. The [recovery tests](https://github.com/companionintelligence/companion-unity/pull/106) followed that interruption. Two stationary Apple trains were replaced with moving trains.
- **Still open** are wearer input, physical taps, real GPS, north alignment, through-lens legibility and process restart recovery. The app views are diagnostic evidence. Store release is tracked separately.

## Credits

[MBTA v3](https://api-v3.mbta.com/) · [ADSB.lol aircraft data under ODbL](https://www.adsb.lol/docs/open-data/free-adsb-api) · [CelesTrak GP](https://celestrak.org/NORAD/elements/) · publisher-provided panoramas · *Soft Bearings* score · British English speech synthesized with Kokoro.
