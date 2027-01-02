# Compass app

Companion Compass in Unity: places and the user's own memories around them, labelled where they are in the world.
On a device it is **Compass Unity**, its icon the Compass mark with the UNITY badge, so it can be told from the other
Compass apps (companion-compass's README, "Builds"); the app ids are unchanged.
This folder holds only what the Compass app uses; the geodesy, placement and place sources are in
`Packages/com.companionintelligence.geo`.

| Path | What |
| --- | --- |
| `Scenes/Compass.unity` | The start scene: one GameObject with core's `CompanionRig` and `CompassApp` (made by `Editor/CompassSceneMaker.cs`) |
| `build-scenes.txt` | The builder's scene list |
| `Settings/` | `CompassSettings` (sources, radius, simulated position) and the app's `ServiceEndpoints` (CI-Server address) |
| `Scripts/` | `CompassApp` (per-device sources and the screens), `PlaceLabel`, `CompassUi`, `LaunchOptions`, `SystemKeyboard`, and the Companion Account: `CompassPortal` (the CI Portal sign-in and the Memory it reads) and `PortalAccountPage` |
| `Scripts/History/` | `HistoryPages` (days, a day's events, an event's card, "Here, before", the trail's windows) and `TrailRibbon` (the trail on the ground) |
| `Scripts/Photos/` | `CompassMedia` (Memory's and Wikipedia's pictures, scaled, turned upright and kept in an LRU cache), `ImageHeader` (a PNG's or JPEG's size and EXIF orientation, read before decoding) and `PhotoViewer` |
| `Scripts/Search/` | `CompassFilters` (what shows, kept between launches), `FiltersPages`, `SearchPages` (search and a place's card) and `GuideArrow` |
| `Scripts/Pins/` | `GroundModel` (where the ground is), `EnvironmentDepthSource` and `DepthSnapshot` (environment depth for near pins), `OffscreenArrow` |
| `Editor/` | Build hooks (Android location permissions and optional features; iOS CoreLocation, CoreMotion and usage string) and the scene maker. The geo package's iOS plug-in comes in by its own `COMPANION_PRODUCT_COMPASS` define constraint |
| `Tests/Editor/` | Edit-mode tests for the build hooks, the launch options, the picture cache, headers and EXIF orientation (`CompassMediaTests`), the filters and their credit (`CompassFiltersTests`), which requests follow a redirect (`CompassRedirectTests`), and the pins' bands, stacking, depth reading, a phone's ground and short status line (`CompassPinsEditTests`). The categories' colours and icons, and the cards' size and haze by distance (`CompassPlaceStyleTests`). The Companion Account against an in-memory CI Portal and Memory gateway: the token on Memory calls and its renewal, the Memory found from the token, the pins and the list of kinds where Memory's history scope refuses them (the pins from search) and where it reads them, and the account page's buttons (`CompassPortalTests`) |
| `Tests/PlayMode/` | Play-mode tests on a Quest rig pressed with a controller's ray: the sign-in page (a code, the approval, the Memory read with the sign-in, sign-out), and the position and north (the moves, Forget, a typed position, Home's messages, a recentre, the list fitting the panel, the page before the first request for places, a refused location). The pins' bands, stacking without overlaps, a pin underfoot, a label 60 m away pressed through the panel, and the status band fitting its text (`CompassPinsTests`). The panel minimised and brought back (its button, the Menu chip, the left menu button, the palm-up pinch, a label), and the categories on the cards, the place's page and the Categories legend (`CompassMenuAndCategoryTests`). A phone's layout, sources and start, the page before the first request for places, a refused location and the licences (`CompassOnAPhoneTests`). History, photos and the typed key against `FakeMemoryServer`, a mock Companion Memory in memory (`CompassHistoryTests`), search, select and filter (`CompassSearchFilterTests`), and pictures of the pages (`CompassScreenshotTests`, written as PNGs when `COMPASS_SCREENSHOT_DIR` is set) |

## Per device

| Device | Position | North | Notes |
| --- | --- | --- | --- |
| Android phone or tablet | GPS and network (LocationManager over JNI, double precision) | Magnetometer (Input System) + WMM2025, the walk, an aim | AR Foundation (ARCore) tracks in between |
| iPhone | CoreLocation (geo plug-in) | CoreMotion's calibrated magnetometer + WMM2025, the walk, an aim | AR Foundation (ARKit) |
| Quest 3, PICO 4 Pro, XREAL Aura | The OS's network location if any; the user's phone's trail on their CI-Server; a typed position; "I am at" a place; a launch option; nudges | An aim at the sun or a place, or "I face north" | No GPS on any of them |
| [Steam Frame](#steam-frame) | Controller keypad, saved or launch coordinates, configured phone trail | Face north and confirm | Standalone Lepton preview, opaque VR, hardware validation pending |
| macOS, Editor | The simulated position in `CompassSettings` or `-compassPosition lat,lon` | Straight ahead (+z) | Mouse look; labels all round |

## Headset controls

[Follow the illustrated headset guide](../../../docs/compass-headset.md) for Quest 3 and 3S, XREAL Aura, PICO 4 Pro and Steam Frame.

Home highlights the next step. Start with **Enter coordinates** if the device has no fix. Confirm **I face north** when facing a known north direction. Once aligned, **Show places** collapses the panel to **Menu**, **Search** and **Filters**. Select a pin for details, then choose **Follow guide**. **Menu** restores the card. **Clear** ends guidance. An active guide leaves a single Menu button to the right of the arrow.

## Steam Frame

Build with `tools/build.sh compass steamframe ./out/frame`. The standalone Android APK runs through
[Lepton](https://partner.steamgames.com/doc/steamhardware/steamframe/engines/unity). The controller profile is
covered by `BuildMatrixTests.SteamFrame_UsesKhronosOpenXR_WithValveUtilitiesOnlyForCompass`.

1. Choose **Enter coordinates** on Home or under **Position**. Enter latitude, then longitude in decimal degrees. Use **+/−** for
   south or west. **Set** saves both fields. Launch coordinates or a configured phone trail can supply the position instead.
2. Face a known north direction and press **I face north** on Home. Repeat after recentering. This is a rough
   user alignment. Compass supplies no default position or heading on Frame.
3. Point a controller at a label and select it to open its place card. The view is opaque. Camera passthrough,
   real-world aiming, depth occlusion and hand input are off. Search opens the controller keyboard on the first query. Account text fields use the system keyboard.

Hardware checks remain open for cold launch, both controller rays, signed coordinate entry, north after recentering,
label selection, keyboard access, tracking, readability and sustained frame rate. No SteamVR desktop player or
[Valve compatibility rating](https://partner.steamgames.com/doc/steamhardware/steamframe/compat) is implied.

## The first start

Before Compass asks Wikipedia or OpenStreetMap for places, a page says that it sends them the position, rounded to about
100 m, with a switch for each. The switches are the ones in **Filters > Sources**, and nothing goes to either service
until **Continue**. The page comes once (`Companion.Compass.PlacesNotice`), so also once after an update from a version
without it; the filters stay as they were
(`CompassOnAPhoneTests.OnAPhone_NothingGoesToWikipediaOrOpenStreetMap_BeforeThePersonIsTold`). While Wikipedia is off it
is not asked for a picture either: a place that Compass already had shows none.

A phone asks for the location permission at each start until it is allowed; Android shows no question after two refusals.
While it is refused, Home says so and **Location settings** opens the system's page for the app. Once it is allowed
there, the position starts as Compass comes back.

**Settings > Licences** shows the notices of the code and content by others in the app.

## Your position

**Position** shows the active location. On headsets, **Details** lists sensor estimates, feed state, ground and depth, with a **Refresh** control. Every headset has a controller number pad. **Type position** on phones and supported headsets opens the system keyboard for `latitude, longitude` and optional accuracy in metres. Once there is one, "I am at" the four nearest
places and the moves of 10 m set it by hand too. A position set by hand is remembered for the next launch (the
`Companion.Geo.ManualPosition` setting). Forget set position drops it and the remembered one; a position given at
launch stays, and applies again. A manual position stays active until an automatic fix with higher accuracy arrives.
The automatic fix takes precedence for 60 seconds. The two positions are never averaged, even when the headset
receives repeated network updates. The page names the active source. Accuracy is never better than the best single fix,
since consecutive fixes share their error. The panel grows to fit the screen's list and text, so no button is drawn under
another, and the aiming ring is drawn over it (on a phone the card covers the middle of the view).

**A recentre** (the headset's own, or a new tracking origin) turns the tracking frame, so north from an aim is lost; the
position stays. Before north is found there is nothing to lose, so it says nothing: the XR start-up reports a new
tracking origin just after Compass starts, and every headset launch used to say "The view was recentred". After north
is found, Home says it has to be found again. A page that doesn't aim (Position, Settings, the sign-in, History, Search,
Filters) stays open, so a sign-in in progress isn't hidden; back on Home, its next step asks for north.

## History and photos

Home > History reads the user's own Companion Memory (CI-Server) with the Companion Account's sign-in, or with a
read-only key (Settings or a launch option):

- **The days:** the days with events in the last 30 (`activityTimeline`, events only), newest first, eight to a page.
  The timeline cannot filter by place, so a day may have no event with one.
- **A day:** its events with a place (`search` with `hasLocation`, from local midnight to the next, in time order, 30 at
  a time; More asks for the next 30 with Memory's cursor). Each day is kept until Refresh. A page Memory did not answer
  is asked again with Try again (or More).
- **An event's card:** its title, time, place (and how far from here), source and type, with its thumbnail. Photos opens
  the viewer on its picture, with the day's other pictures before and after it.
- **Here, before:** the memories within 200 m of the user, newest first, and the places they know there (`search` with a
  box, and `placesNear`). A place Memory names that is farther than 200 m (its own area can reach here) is listed as
  Nearby, with its distance, not as here. Photos here shows their pictures, then the lead images of the nearest
  Wikipedia articles within 1 km. An answer is for where it was asked: more than 100 m away, it is asked again. If Memory does not
  answer, the page says so and shows nothing from the last place, and Refresh asks again.
- **The trail:** Trail of the day, or Trail > the last hour, 24 hours, 7 or 30 days, draws `positionTrack` as a ribbon on
  the ground, faint at the window's start and bright at its end. It is at most 2,000 points on one page: the server
  merges points into buckets lined up with its own clock, so a window can touch one bucket more than `maxPoints`, and
  Compass asks for 1,999. The day's events with a place, or a window's newest 30, are put in the world as pins. A jump
  over 300 m or a gap over 30 minutes starts a new strip. A trail asked for before Compass has a position is laid out at
  the first one. Hide trail takes the trail and its pins away. Never `/position/range`, which has no limit.

**Pictures:** Memory's `previewUrl` on cards and `mediaUrl` in the viewer (an iPhone's HEIC and a video show their JPEG
preview). They are fetched from the server's origin under `/static` (never `/api`) with no `Authorization` header and no
key, as Memory requires; a link older than 270 s (Memory's last 300 s) is re-signed with `refreshMediaUrls` first, and
a refused one once more. Wikipedia's pictures are the page summary's thumbnail, shown with "Wikipedia, CC BY-SA" and the
article's link (Open article opens it). Pictures are cut to 256 px for cards and 1,024 px for the viewer and kept in a
least-recently-used cache of about 50 MB, keyed by the file rather than its signature.

A picture is turned upright by its EXIF orientation. Its size is read from its header first: one over 24 MP is never
decoded (a 50 MP original would take about 200 MB as RGBA), and the viewer shows the original's preview instead. The
viewer also falls back to the preview when the original cannot be fetched or decoded. Either way the source line says
a small preview is shown. Originals up to 24 MP are still decoded on the main thread.

The GraphQL documents are in the geo package (`MemoryHistory`), built against Memory's committed schema; its tests
check every field against a pinned slice of it and Memory's limits (complexity 150, depth 12).

## Sky, transport and weather

Open **Filters → Sky & transport**. Set your position and align north first. Select **Stars** or **Planets** for local calculations. **Satellites** requests the public CelesTrak visual group in GP JSON without sending the observer position. **Bearings** lists the angles from true north and the horizon. Minimise the panel to see the labels. Predictions do not account for daylight, clouds or buildings.

After minimising the panel, select a bus, train, plane or satellite label. **Track** also lists moving markers outside the view. The selected label changes colour and the tracking card shows its bearing and range. Select the card to stop. The dotted satellite path shows up to 24 seconds before and after the predicted position. Vehicles move between fresh reports over four seconds and stop at the last observation. The selection clears if the source disconnects, the report expires, the satellite sets or the app pauses. These targets never replace the user's place destination.

See the PlayMode tests in [CompassSearchFilterTests](Tests/PlayMode/CompassSearchFilterTests.cs), [orbit and vehicle tests](Tests/Editor/CompassLayerTests.cs) and [simulated tracking clips](../../../docs/compass-headset/tracking.md).

For **Buses**, **Trains**, **Aircraft** or **Weather**, enter a public HTTPS URL or choose **Paste URL**, check the host and select **Connect**. Select the feed again to disconnect. The app keeps addresses in memory for this session. Use a separate single-mode GTFS Realtime JSON, MBTA or SIRI endpoint for each transit layer. Aircraft accept readsb aircraft.json and ADS-B v2 responses with an `ac` list and a timestamp in seconds or milliseconds. See the [Boston live check](../../../docs/compass-headset/tracking.md#live-feeds). Fixed weather stations supply current.time as Unix seconds, temperature_2m, relative_humidity_2m and wind_speed_10m with current_units in °C and m/s or km/h. Weather expires after 30 minutes, vehicle reports after 120 seconds and aircraft positions after 60 seconds.

[CompassLayerTests](Tests/Editor/CompassLayerTests.cs) checks projection, feed formats, expiry, and the SGP4 reference case. [The Play Mode controls](Tests/PlayMode/CompassSearchFilterTests.cs) check layer selection, disconnect and place filter isolation. [Screenshot tests](Tests/PlayMode/CompassScreenshotTests.cs) exercise the Quest layout. Credits are in [the third-party notices](../../../THIRD_PARTY_NOTICES.md).

## Search, select and filter

**Home > Filters:**
- **Sources:** your memories, Wikipedia, and OpenStreetMap's nature, infrastructure and buildings (Overpass's three
  parts).
- **Categories:** `SelectionOptions.Categories`. Each row shows its category's tile, the icon on the colour its labels
  wear (`PlaceStyle`), so the page is also the legend.
- **Radius:** 0.5 to 20 km. It is how far labels go and how far the sources are asked; Wikipedia's geosearch is asked
  twice as far, up to its 10 km limit.
- **Memories from:** any time, the past year, month, week or day, or a day picked in History (Only this day).
- **Kinds of memory:** the kinds of event your Memory has (`eventTypes`). Memory v2026.12.5 and earlier do not let a
  Companion Account's sign-in read them, so the page says they need a Memory key; later ones list them.

A filter that is on shows a check mark. Each change applies at once and is kept in the shared settings store
(`Companion.Compass.Filter.*`). Show everything puts them all back. The status line credits every source that is on,
and the source of every place on show whatever the filters say: a pin, the selected place, and Search's results.
It says each source shortly, a count or why it failed, with OpenStreetMap's three layers as one
(`PlaceFeed.DescribeShort`), and its band grows to fit, up to seven lines, so the credit on its last line always shows.
The memories' time range and kinds are asked of Memory too (`mapPins`' `startTime`, `endTime` and `eventTypes`; where
a Memory refuses `mapPins` to a sign-in, `search`'s, below). Places
the user knows (not events) have no time and stay. The build's own switches in `CompassSettings` still turn a source off
for good.

**Search** opens letter and number keys on the headset, or returns to the last results. Use **Letters** to edit a query, or **Type** for the system keyboard where available. Phones still start with the system keyboard.
**Find** submits the draft, **Cancel** keeps the previous results. Cached results obey the radius and memory time
and kind settings. A filter change clears the old results. Late places update Search and Aim at a place as they arrive
(`CompassSearchFilterTests`, `CompassPositionAndNorthTests`). Search looks in two places:
- the names of the places around, from every source fetched, even when its labels are hidden, matching the starts of words
  and ignoring accents;
- your Memory: the events at a place whose name holds the words (`search` with `places`), newest first, within the
  filters' time range and kinds. Memory would take an event by its place's name *or* inside a box, so no box goes with
  the words: Compass asks for 100 and keeps those within the filters' radius.

Results say how far and which way (16 points of the compass). Picking one selects it:
- its pin is highlighted, and a memory that had no pin gets one;
- the guide arrow points towards it when the panel is collapsed on a headset,
- its card opens: its category's icon in its colour before the name, the source, the distance and bearing, a picture (an article's lead image, or the memory's photo by
  `event(id)`), Photos, Calibrate (Aim here on a flat screen), and Clear. On a headset it also has Nearby and
  Details, and Walk where it is offered (below).

History's event card has Show on the ground, which selects the event the same way.

## Walking directions and nearby services

On Quest 3 and XREAL Aura, the card of a Wikipedia or OpenStreetMap place has **Walk**. It is not offered on PICO 4 Pro,
Steam Frame or phones. A page asks before it sends the position and destination to Valhalla at openstreetmap.de; then the
steps are listed and the guide arrow follows the route. It needs north set and a position good to 25 m
(`CompassWalkingTests`, `CompassSearchFilterTests.ServiceMoves_CloseConsentAndCancelAnOutstandingRequest`).

The headset's search keyboard has **Water**, **Restroom** and **Pharmacy**. Each lists the OpenStreetMap points already
loaded within 1.5 km (less if the Filters radius is smaller), nearest first, without asking your Memory. They need
**OSM buildings** on in Filters (`CompassSearchFilterTests.ServiceShortcuts_StayLocalSortByDistanceAndRestoreTheDraft`).

## Pins and depth

Each place is drawn by its distance along the ground (`PlaceLabel`):

| Band | Distance | Drawn as |
| --- | --- | --- |
| Near | up to 50 m | A 3D pin at the place: a ring on the ground, a stem, and the card on top, 1° above eye level. A card is never nearer than 2 m: a pin within 2 m, such as one where the person stands, has its card 2 m out on its bearing (north for one exactly underfoot) |
| Mid | up to 2 km | The card pulled in to 60 m on its true bearing, 1° above eye level, with a short stem |
| Far | beyond 2 km | A compact label on the horizon, at eye level, with the distance only |

**Depth:** a card is drawn at a size readable from where it stands, then made smaller by how far its place is: full
size to 20 m, falling evenly with the distance's logarithm to 0.6 of it at 2 km, the far band's edge, where horizon
labels always were (`PlaceLabel.DepthScale`). A bench 30 m away is 0.96 and steps 960 m away 0.66, though the steps' card
stands 60 m out. Past 200 m a card fades as well, to 75 % at 10 km (`HazeAlpha`), which tells far labels apart and stays
far clearer than a pin behind a wall; the selected card never fades. Near and mid cards put their distance first, in
bold.

**Categories:** a card's frame, ring and stem are in its category's colour, and its icon stands on a tile of that colour
at the card's left (`PlaceStyle`): memories gold, Wikipedia white, peaks brown, lakes blue, towns pink, parks green,
historic places violet, hospitals red, airports sky blue, buildings grey. Any two are at least 20 apart in CIELAB (the
old colours' two tans were 12 apart) and clear of the panel's accent, which marks the selected card, and the icons'
dark ink has at least 4.5:1 contrast on each.

**Bearings:** a card is about 13° wide (230 mm at 1 m), so labels closer in bearing than that stack, three deep
(`PlaceLabel.CardWidthDeg`). The first card keeps its place. The next two use rows 4.2° above and below it,
following the native iOS layout (`PlaceLabel.RowOffsetDeg`, `CompassPinsTests`). A crowded bearing keeps the selected place first, then
memories, then Wikipedia, then OpenStreetMap, nearest first (`SelectionOptions.PreferredId`). A selected place the
filters or the radius leave out keeps its pin too, in the first free row
(`PlaceSelection.LowestFreeStack`). Each displaced card has a leader line back toward its original position.

On a headset, selecting a pin from Home or during place guidance opens its card. Choose **Follow guide** to see directions. **Calibrate** uses the real landmark to set north where supported. Cancel leaves the destination selected (see `CalibratingFromACardRequiresAnExplicitNorthConfirmation`). A landmark too close for the current accuracy produces an explanation on Home. A press brings a minimised panel back. The hands' rays reach 70 m in Compass (the
render distance and 10 m, `CompanionRig.RayReach`), so every label can be pressed; the rig's own 20 m stopped short of
every far one. On a headset the panel stands in front of what the person looks at, so only its buttons stop a ray:
its frame, fill and text let a ray through to a label behind them. A phone's tap still stops on the panel.

**The ground** (`GroundModel`, also under the trail):
- on a headset tracked from the floor, the tracking space's floor;
- on a phone, the lowest upward-facing AR plane at least 0.6 m below the camera, among those under the viewer or
  within 3 m of them. AR tracking keeps every plane it found all session, and the lowest could be a lower street or a
  stairwell far behind (Compass adds plane detection, without visuals, on phones);
- otherwise the registration's eye height, 1.6 m, below the eyes.

A place with OpenStreetMap's `ele` keeps its own height where the vertical fix is trusted.

**Occlusion:** a near pin behind a real surface fades to 30 %. Environment depth comes through AR Foundation's occlusion
manager (`EnvironmentDepthSource`), as Scan reads it, and runs only while a near pin shows:
- **Quest 3 and Android XR:** the left eye's depth view is read back a few times a second, with its pose and field of
  view.
- **ARCore phones:** the CPU depth image is resampled onto the screen through the camera frame's display matrix.

Each depth image is copied as it is into one of two buffers used in turn, and a sample is turned into metres only
where a pin asks. A snapshot whose buffer has been filled again gives no depth.

Compass's Quest build doesn't turn on Meta's occlusion feature, which would add the scene permission. Until it does, a
Quest gives no depth and pins are never faded there. Pulled-in cards are never hidden by depth: they stand in for places
far beyond any surface. Headsets show the active ground and depth sources under Position → Details.

**Off-screen arrow:** while the selected place's pin is out of view, an arrow on the panel's edge points the way to turn
(`OffscreenArrow`). The guide arrow below the line of sight stays as well.

The down arrow collapses the panel. **Menu** restores the same page. The left controller menu button and supported left-hand palm-up pinch also toggle the panel. On headsets, the Home dock offers Search and Filters when exploring. During guidance Menu sits to one side. A recenter while exploring or following a place returns to alignment when needed. Other open tasks, including sign-in, stay open.

## Launch options

Android intent extras, command-line arguments, environment variables or PlayerPrefs (core's `CompanionSetting`):

```bash
adb shell am start -n com.companionintelligence.compass.unity/com.unity3d.player.UnityPlayerGameActivity \
  --es position "37.8047,-122.443,20" --es memoryUrl "https://memory.example"
```

The activity is the build's own: `UnityPlayerGameActivity` in the Quest 3, PICO 4 Pro, Steam Frame and Aura builds,
`UnityPlayerActivity` in the phone build. `adb shell cmd package resolve-activity --brief com.companionintelligence.compass.unity`
prints it.

`portalUrl` is the CI Portal to sign in to (see Companion Account below).

`memoryKey` (or `COMPANION_MEMORY_API_KEY`, or PlayerPrefs `Companion.Compass.MemoryApiKey`) is a CI-Server API key with
the Read-only capability and no scopes. Keys never go in an asset.

Settings > Memory address and Memory key type them with the system keyboard instead (the key in its secure mode). They
are used at once and read again at the next launch. The address is kept in the shared settings store
(`ConfigOverrides.Store`: PlayerPrefs on a device) under `Companion.Compass.MemoryUrl`. The key is kept where the sign-in
is (`MemoryKeyStore`): in the Keychain on an iPhone, sealed with a key in the Android Keystore on Android, and in
PlayerPrefs (`Companion.Compass.MemoryApiKey`, plain text) on a Mac. A key that an earlier version left in PlayerPrefs
moves at the next start; an iPhone's backups from before that still hold it. When the Keychain or the Keystore refuses the
key, it stays in PlayerPrefs, the log says why, and the next start tries again (`MemoryKeyStoreTests`). An
intent extra or a command-line argument still wins over them; an environment variable does not (the order is the intent
extra, the command line, then what Settings keeps, then the environment). Settings says whether there is a key and where it came from, never the key, and the
key is never logged. An empty key removes it.

## Companion Account

Home > Settings > Companion Account signs in to the CI Portal with a code (core's `PortalSignIn`, RFC 8628's device
grant; client id `companion-unity-compass`), on Compass's own page (`PortalAccountPage`: core's `AccountPage` draws the
Scan server's sign-in only). The page shows the Portal's address (an https one without `https://`, as it is typed) and
the code and its lifetime, with New code and Cancel. On a phone the QR and Open link are visible right away.
On a headset **QR for cast** is optional for scanning a private mirrored display. **Hide QR**, a replacement code, or
approval removes it (`CompassAccountPageTests`). Quest 3 and XREAL Aura builds, with the public Portal, also offer **Scan
browser QR**: open `hub.ci.computer/device` in a signed-in browser, choose **Compass QR**, scan it from the headset, and
approve only if the letters match (`CompassPortalTests.BrowserQrOnlyBindsThePublicCodeToOurPortal`). Signed in, it
shows the account and the Memory read, with Sign out (and Find my Memory when none was found). Each state's text fits the
panel, which cuts a body off past about nine lines; `CompassScreenshotTests` checks that on a Quest and a phone.

**Which Portal:** the `portalUrl` launch option, else core's order for `Companion.Url.Portal` (PlayerPrefs, where
Settings > Companion Account > Portal address keeps a typed one, then `COMPANION_PORTAL_URL`, then the build's file,
then `CompassEndpoints`, which names none), each through the transport policy. With none, the page says so and offers
Portal address.

**Which Memory:** the person picks one of their Memories on the Portal's page while approving the code, and the access
token's audience names it (`urn:ci:device:<id>`). Compass asks the Portal for the person's Memories
(`GET /api/users/me/apps?slug=ci-memory&include=self-hosted` with the token; a 401 gets one renewal and one retry) and
reads the one whose `resource` is that audience (`MemoryLookup`, `PortalMemoryFinder`), at its gateway: GraphQL at
`<address>/api/graphql`, with only `Authorization: Bearer` (`MemoryConnection.UseBearer`). A sign-in for no Memory, or
one the Portal does not list, says why on the page and in Settings.

**Renewal:** the token is asked of the sign-in before each call and renewed shortly before it runs out. When Memory
refuses one (a 401, or an UNAUTHENTICATED error in a 200 answer, as Memory gives it), it is renewed once and the call
sent once more; a token still refused after that is not renewed again, so the Portal's one-time refresh tokens are not
spent call after call.

**What it can read:** Memory reads a Portal token with its read-only `history` scope: history, places and photos, and
no filter on what the scope may not read, such as `query`, which also looks in descriptions and photos. So Search sends
the words as `places`, which matches place names only. Memory v2026.12.5 and earlier also refuse `mapPins` and
`eventTypes` to it; later ones (with Companion-Memory #3757) read both, `mapPins` only with `hasLocation: true` and
events alone (`includeTypes` left out or `["event"]`), as Compass asks. Compass asks for the places (`placesNear`) and
the pins in documents of their own, so a refusal of one leaves the other; when `mapPins` is refused (FORBIDDEN), the
pins come from `search` (`hasLocation`, the box, newest first, 100 at a time instead of 300) until the credentials
change. Where `eventTypes` is refused, the list of kinds in Filters needs a Memory key. Photos are fetched from
`/static` with no credentials, as with a key.

**With a key as well** — Starting sign-in pauses the manual connection. Pending approval, cancellation,
failed discovery and sign-out never reactivate it. To reconnect while signed out, enter the Memory
address and key in Settings. A changed address requires a fresh key. See
`CompassAccountPageTests.StartingACode_SuspendsThePreviousKey_EvenOnCancelAndSignOut`.

The tokens are kept per Portal and app where core's `SignInStores` says (on an iPhone in the Keychain; on Quest, PICO,
Steam Frame, the Aura and Android phones sealed with a key in the Android Keystore; on a Mac in PlayerPrefs, plain text), and are
never logged or shown. Sign out forgets them here;
the Portal is not called.
