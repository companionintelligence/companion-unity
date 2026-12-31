# Companion Geo

Geodesy, heading and declination, and labels placed at real-world locations, for Companion Compass in Unity and for
any app here that needs to know where on earth it is.

## Layout

| Folder | Assembly | What |
| --- | --- | --- |
| `Runtime/` | `Companion.Geo` (no engine references) | WGS-84, ECEF and east-north-up, haversine distance and tangent-frame bearing, WMM2025 declination, the sun's position, heading maths, the tracking-frame registration, a JSON reader, and the place sources' requests and parsers (Wikipedia GeoSearch and page summaries, Overpass, CI-Server memories and position trail) |
| `Runtime/History/` | `Companion.Geo` | The user's history in Companion Memory: the GraphQL documents (days, a day's events, "Here, before", one event, the trail, re-signing media links), their parsing, and Memory's media-link rules (`MediaLinks`) |
| `Runtime/Unity/` | `Companion.Geo.Unity` | The session that ties a tracking frame to the earth each frame, anchors, the location and compass sources per platform, the place feed, and the CI-Server connection (history, and photos fetched without credentials) |
| `Plugins/iOS/` | | CoreLocation and CoreMotion for iPhones (double-precision fixes, calibrated magnetometer) |
| `Tests/Editor/` | `Companion.Geo.Tests` | NUnit tests for `Runtime/`, run by Unity's Test Runner and by the .NET runner below |
| `Tests/Fixtures~/geo-vectors/` | | The shared geo test vectors, copied from companion-compass at a known commit (`SOURCE.md`) |
| `Tests/Fixtures~/memory-schema/` | | The slice of Companion Memory's committed GraphQL schema that Compass uses (no descriptions), cut at a named commit: `MemorySchemaTests` checks every document against it |
| `Tests~/DotNet/` | | A runner for the engine-free tests on .NET 8 or later, and the WMM table generator |

`Runtime/` is a port of Companion Compass's `src/utils/geo.ts`, `enu.ts`, `declination.ts` (WMM2025) and `sun.ts`,
held to the same shared vectors, with Compass's own tests ported beside new ones. Unity's axes are x east, y up,
z north (Compass's three.js scene has z = -north).

## How placement works

`TrackingRegistration` links the device's gravity-aligned tracking frame (AR Foundation's session space, a headset's
floor space) to the east-north-up frame of a floating origin near the user: a turn about up (the yaw) and a
translation. North comes from up to three sources, weighed by their information:

- a compass: the magnetometer's field in the device's axes, turned into the tracking frame by the camera's rotation
  and corrected by the WMM2025 declination, through a gated filter that refuses disturbances;
- an aim: the user centres the sun or a place in the view and confirms. That is the only north a headset has. On a
  phone, an aim wins over the compass only while it is better than one compass reading. One that is worse, as
  "I face north" usually is, or one the tracking frame's drift has worn down, sits beside the compass instead;
- the walked track: positions over time against the tracking frame's own path, a weighted 2D Procrustes fit that
  takes over as the user walks.

The position is the weighted mean of what each fix says, older fixes weighing less. Fixes come from a phone's GPS,
the OS's network location, the user's own CI-Server position trail (their phone, for a headset) or a hand-set
position. Heights are real only with a trusted vertical fix; otherwise a place with no height is drawn at eye level.

## What leaves the device

`PlaceFeed` asks Wikipedia and Overpass about the position rounded to 3 decimals, about 100 m, and only the person's own
Memory about the exact one. For a walking route, Compass itself (`WalkingPages`) sends the exact position and the
destination to the public Valhalla service at openstreetmap.de, and asks before each request.

`GeoWeb` follows no redirect with a request that carries a sign-in, a key, a question or a position: another server
than the one checked would get it. Only public pages and pictures without headers are followed where they moved
(`CompassRedirectTests`).

A phone's location permission is asked once each time the session starts. When the person allows it later, in the system
settings, `GeoSession` starts the source as the app comes back.

## Builds

`Companion.Geo.Unity` compiles into the Editor and into builds that define `COMPANION_PRODUCT_COMPASS` only (its
define constraint). Its Android location code and its iOS plug-in would otherwise put location code, and Unity's
location permissions, into Scan's and Avatar's builds. An app that wants it adds its own product define to the
constraint. The iOS plug-in, `Plugins/iOS/CompanionGeoLocation.mm`, carries the define constraint
`COMPANION_PRODUCT_COMPASS` in its import settings (its `.meta`), so Unity compiles it into Compass's iOS builds only;
core's builder lists it in `ProductPlugins` and fails an iOS build whose Xcode project breaks that. An app that wants
the plug-in needs its product define in both constraints. Compass's build hooks (`Assets/Apps/Compass/Editor`) add the
Android permissions and features, CoreLocation and CoreMotion, and the iOS usage string. `Companion.Geo` itself has
no constraint.

## Tests

```bash
cd "Packages/com.companionintelligence.geo/Tests~/DotNet" && dotnet run -c Release
```

The runner compiles `Runtime/` (not `Runtime/Unity/`) and `Tests/Editor/` against the `nunit.framework.dll` inside the
Unity editor (`-p:UnityEditor=<Unity.app>` picks another; on Windows, the folder with `Unity.exe`). In Unity, the same tests are in the Test Runner under
`Companion.Geo.Tests`.

## Licences and sources

- The code is Companion Intelligence's own, ported from Companion Compass (same licensor).
- The WMM2025 coefficients are U.S. Government material, not subject to copyright; the notice 17 U.S.C. 403 asks for
  is in `Runtime/Magnetic/WmmCoefficients2025.cs`. NOAA's test values in the shared vectors are the same.
- No third-party code is included. LAR ("DECA LAR - Locative Augmented Reality", Mário Vairinhos, 2020, in
  CI-AR-Common's `Assets/LAR`) was read for its feature list only: it carries no licence, so none of its code is here.
- Places come from Wikipedia (CC BY-SA text; the app shows titles and links to the articles) and OpenStreetMap through
  Overpass (ODbL: the app must show "© OpenStreetMap contributors"). Memories come from the user's own CI-Server.
- A Wikipedia article's lead image (its page summary's thumbnail, from Wikimedia Commons) is shown with "Wikipedia,
  CC BY-SA" and the article's link. Each Commons file has its own licence on its file page.
- `GeoWeb` names the app and its public repository in its User-Agent, as Wikimedia's policy asks of clients.
