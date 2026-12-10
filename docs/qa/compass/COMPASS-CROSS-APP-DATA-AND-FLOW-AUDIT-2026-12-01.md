# Companion Compass cross-app data, API, and UX flow audit

**Audit date:** 2026-12-01 (America/Los_Angeles)  
**Companion report:** [Unity Compass UI/UX test report](COMPASS-UI-UX-TEST-REPORT-2026-11-30.md)  
**Scope:** location, maps, personal history, media, sign-in, search/filter/select, spatial pins, and scene/runtime testing across Unity Compass, web Compass, CI Portal, Companion Memory, Companion Atlas, and Companion Scan.

> **Current-state update (2026-12-06):** For merged Unity Compass, Portal device-code sign-in, Memory history/media, current UI gaps, tests, and simulator evidence, see the [current-state review](COMPASS-CURRENT-STATE-REVIEW-2026-12-06.md). This audit remains the broader cross-product source/API inventory from its dated review. Its Unity rows describing Portal login as unwired and Compass photos as absent are superseded by merged source; no live API or personal Memory data was accessed in the newer review.

## What this audit covers

The main report inventories all 19 Unity Compass stories and 18 Unity screen/input flows. This companion document inventories the cross-app flows that touch the requested map, location, sign-in, history, media, and XR-overlay journey. It does not attempt to list unrelated Memory workflows such as planning, jobs, or chat.

Evidence labels are deliberately narrow:

| Label | Meaning |
| --- | --- |
| **Observed** | A screenshot or runtime/tool output from this run shows the stated result. |
| **Source-backed** | The current checked-out code or README contains the behavior; it has not passed an end-to-end runtime test here. |
| **Partial** | A subset of the flow is visible or works, with at least one requested step missing or blocked. |
| **Gap** | The code is absent, disconnected, placeholder-only, or does not meet the acceptance criteria. |
| **Not tested** | No runtime result was collected for the flow. |

Source inspection, a successful build, an installed APK, or a focused XR session are not treated as a UI pass by themselves.

## Device and build evidence

| Target | Current evidence | Result and limit |
| --- | --- | --- |
| Physical Quest 3 | The earlier 2026-11-30 report contains a stereo home screenshot and log evidence. The current `metavr device list` reports only `emulator-5554` (Android XR AVD), not a physical Quest. | Prior **home smoke pass** only. Hand tracking, clicks, and the map/navigation screens remain unverified. |
| Meta XR Simulator, Quest 3 profile | Unity 6000.6.10f1 has a Compass project process open, but `metavr xrsim runtime status` says no app is connected. All nine installed Meta synthetic rooms accepted selection; `LivingRoom` was restored. | **9/9 environment selections**, not app rendering or walking. See [room-selection record](evidence/xrsim-room-selection-smoke-2026-12-01.txt) and screenshots E06–E08 in the main report. No in-app video was produced. |
| Android XR `XR_Glasses` AVD | Installed Aura APK SHA-256 `310e44cf5d2a3a0fb4489ca75ddf0674830ffbbd7feb3bee2f05f7676e544d96` (53,556,244 bytes); `UnityPlayerGameActivity` launched behind a system hand/controller gate. Tapping **Go to Settings** left the gate visible. | **Install/launch smoke only.** No Compass input was available. This generic Google XR glasses AVD is not physical XREAL hardware. |
| Android XR headset AVD | `emulator -list-avds` lists `XR_Glasses` and phone AVDs, but no XR headset profile. | No Google XR headset AVD or its immersive environment was available to run. |

Google documents Unity as an Android XR OpenXR target, while explicitly stating that the Android XR Emulator does not support Unity/OpenXR apps. The AVD therefore cannot be used to validate this Unity XR build’s immersive input/rendering. The currently installed AVD is a glasses profile, not a headset profile. Android XR spatial environments are app-provided assets; the developer preview’s environment guide does not describe a generic walkable room library. See [Android XR AVD profiles](https://developer.android.com/develop/xr/jetpack-xr-sdk/run/create-avds/xr-headsets-glasses), [OpenXR support and emulator limits](https://developer.android.com/develop/xr/openxr), and [spatial environments](https://developer.android.com/design/ui/xr/guides/environments).

Meta XR Simulator is a separate Quest simulator. Meta documents its built-in synthetic rooms as test scenes whose scene data can expose walls, floors, ceilings, furniture, doors, windows, and anchors. The room picker is not a Compass capture. With no Compass app attached, there is no valid screenshot or video of a virtual tester walking through those rooms. See [Meta XR Simulator built-in test rooms](https://developers.meta.com/vr/documentation/unity/xrsim-heroscenes).

### Captured screenshots

The [main report’s screenshot register](COMPASS-UI-UX-TEST-REPORT-2026-11-30.md#screenshot-register) contains E01–E08 with capture purpose and limits. The follow-up screenshots show the AVD gate and Meta room picker, not a successful app flow.

![Aura Unity build behind Android XR glasses input gate](screenshots/androidxr-glasses-launch-gate-2026-12-01.png)

![Meta XR Simulator room picker, upper portion](screenshots/meta-xr-simulator-room-picker-top-2026-12-01-w896.png)

![Meta XR Simulator room picker, lower portion](screenshots/meta-xr-simulator-room-picker-bottom-2026-12-01-w896.png)

No video was captured. A video synthesized from thumbnails or a system gate would falsely imply that the app rendered and a tester moved inside it.

## Cross-app source and API inventory

“Observed use” below means source code/documentation inspection, not a live request made during this audit. Runtime API health and production configuration require a separate service test.

| Data/source | Consumer and API | Auth, proxy, and attribution | Current state / gap |
| --- | --- | --- | --- |
| OpenStreetMap POIs | Unity Geo package `Overpass`; web Compass `src/api/osm.ts` uses Overpass queries for buildings, parks, nature, historic sites, medical locations, airports, cities, and other OSM features. | Direct client requests today; OSM attribution is shown in web Compass. No CI Portal Overpass proxy was found in the inspected routes. | Source exists. In the prior Unity simulator log, Overpass returned HTTP 502/timeouts and the feed reported zero labels. It was not re-requested in this audit. |
| Wikipedia geotagged articles | Unity `WikipediaGeoSearch`; web Compass `src/api/wikipedia.ts` GeoSearch and article summaries. | Direct public API calls; no Portal proxy found. | Source exists. The prior Unity run received 50 articles in the simulator log. Not re-run here. |
| CI-Server / Companion Memory places and located events | Unity `CiServerMemories.MemoriesQuery` calls `placesNear` and `mapPins` at `{memory-server}/graphql`, with a bounded radius/bbox, optional time lower-bound, and result cap. Web Compass has a GraphQL client and position-history queries. | GraphQL accepts a read-only API key (`x-api-key`) or CI-Server bearer token. Unity also contains a direct Memory `/authenticate/csrf` + `/authenticate` credential flow in `MemoryConnection`. The Unity Portal OIDC token is held separately by `PortalAccount`. | Metadata pins, place names, event types, dates, location links, truncation, and a recent phone-position trail are modeled. The Unity query does not request image/media fields. **Portal sign-in is not wired to `MemoryConnection` in the inspected Unity call graph**: Compass builds Memory connection from URL + launch API key; no call passes `PortalAccount.AccessToken` or invokes `MemoryConnection.SignInAsync`. Thus Portal sign-in alone does not currently unlock Memory history in Unity. |
| Companion Memory event images and videos | Memory GraphQL has located event records and media references. `FileResolver.refreshMediaUrls(urls)` can re-sign authorized media links in batches of up to 100; the web client retries after an expired signed URL. Atlas `LOCATED_MEDIA_QUERY` selects `previewUrl`, `mediaUrl`, media type, dimensions, time provenance, and coordinates. | The user’s authenticated Memory API call returns URLs. Signed media links are temporary; refresh through the authenticated GraphQL resolver. Do not put bearer tokens in image URLs. | Memory and Atlas have source-backed media flows. Unity Compass does not query these media URLs or render an image inspector on its pins. |
| Open-Meteo current weather | Web Compass `src/api/weather.ts`; updates every 10 minutes. | Direct client request; no Portal proxy found. | Present in web Compass. Not present in the Unity Compass place feed/API list. |
| OpenSky Network aircraft | Web Compass `src/api/opensky.ts`; filtered by nearby bounding box and altitude/on-ground status. | Direct client request; README notes free-tier CORS/availability constraints and non-commercial terms. No Portal proxy found. | Present in web Compass. Not present in Unity Compass. Not live-tested here. |
| OpenTopoData elevation (ASTER 30 m) | Web Compass `src/api/elevation.ts`. | Direct API module; no Portal proxy found. | The module exists, but the current app flow does not use it for the map UI. Treat as available code, not a visible source layer. |
| Web Compass raster/vector basemaps | Default OSM raster; configurable MapTiler, Stadia, Thunderforest, or a custom HTTPS tile/style URL. MapLibre applies dark tint to raster tiles and retains provider attribution. | Provider URLs/keys are client config. Restrict keys to allowed origins/APIs. | Current web map configuration. Not the basemap implementation in Unity’s headset UI. |
| Companion Atlas imagery, terrain, buildings, and location | Cesium ion imagery/terrain/OSM Buildings in the globe renderer; optional Google Maps JS and Mapbox tokens; Story-based scene data in Cesium or R3F/WebXR. | Build-time tokens are documented. These are provider credentials/config, not Portal server-side data proxies. | Source-backed Atlas capability. Not exercised in a headset during this task. |
| CI Portal Google Maps JS config | `GET /api/config/maps` returns `{configured, apiKey}` to an authenticated Hub/Memory client. | `deviceOrUserAuthMiddleware`; the key is intentionally delivered to the browser and must be restricted in Google Cloud. This endpoint supplies the Maps JS SDK key; it is not a generic server-side map-data proxy. | Route exists. No request was made by Unity Compass in this audit. |
| CI Portal address geocoding | `POST /api/geocode` batches address→coordinate lookups. `POST /api/geocode/reverse` batches coordinate→address. Both use Google Geocoding upstream, device auth, device-scoped rate limits, and a shared cache. Reverse geocoding coarsens coordinates before cache/upstream use. | Device key (`x-device-key`), not the current Unity Portal bearer flow. Provider key stays server-side. | Real proxy capability in Portal source. Unity Position screen still shows a GIS proxy placeholder and does not call these endpoints; the current auth contract would need an authorized device-key or user-auth integration. |
| Google Maps / Mapbox in Unity Compass | No Google Maps or Mapbox integration was found in the Unity Compass geo source inspected for this audit. | N/A | Not a current Unity data source. Atlas has optional build-time Google/Mapbox settings; Portal Maps config is specifically for browser Maps JS. |
| User’s GPX/GeoJSON layers | Web Compass importer parses local GPX/GeoJSON and persists imported layers on the current device. | Local-only imported data; file parser and category drawer. | Existing web Compass feature; Unity Compass does not share these imported layers automatically. |
| Companion Scan capture artifacts | Scan captures camera frames, poses, keyframes and scene metadata; its documented flows structure a Place, export GLB, submit reconstruction work, and share a Place artifact. | Scan server upload/API and account setup are separate from map-provider APIs. | A spatial-media producer, not a current Compass basemap source. No automatic Scan→Memory→Unity Compass pin path was verified. |

### Source and credential boundaries

| Boundary | Current contract | Audit implication |
| --- | --- | --- |
| Unity Compass → CI Portal | `PortalAccount` implements system-browser Authorization Code + PKCE for `companion-compass`, callback `companion://oidc/callback`, scopes `openid profile email`, timeout/cancel/sign-out, and in-memory access token. | The CI Portal client entry exists only in the local dirty CI-Portal working tree; it is not evidence of a deployed registration. No live authorize/callback/token test occurred. |
| Unity Compass → Companion Memory | `MemoryConnection` creates from Memory URL and optional API key. It has an independent direct username/password sign-in helper that holds credentials in memory and renews the five-minute token. | This is a separate auth path from `PortalAccount`; no hand-off from the Portal token into the Memory GraphQL request was found. Add a documented resource-audience/token-exchange contract before calling this unified account access. |
| Web Compass → Companion Memory | Browser settings connect directly to CI-Server. `ciserverAuth.ts` fetches CSRF then posts the username/password, stores the short-lived bearer in `sessionStorage`, and retains credentials in memory for re-sign-in. | This is not CI Portal OIDC. It is a legacy direct login path, even though it reads the same GraphQL history API. |
| Companion Atlas → Companion Memory | Atlas has optional Portal OIDC/PKCE when `VITE_OIDC_*` is configured, plus an embedded Memory sign-in recovery path; its `LOCATED_MEDIA_QUERY` reads located events and their preview/media fields. | The viewer README says Portal sign-in still depends on the Portal client/deployment configuration. Direct Memory sign-in is a separate fallback. Neither path was exercised here. |
| CI Portal → geocoding | Device-authenticated Portal handlers call Google Geocoding and shared cache. | This is the existing credential-proxy pattern to extend carefully. Current handlers do not prove that Compass user OIDC bearer can call them directly. |
| CI Portal → map keys | Authenticated config delivers Google Maps JS key to browser. | Treat as public client configuration after delivery; constrain referrer/API usage and quotas. Do not describe it as a secret proxy. |

## Cross-app UI/UX flow inventory

These are the in-scope user journeys found in code/docs. The status column reports runtime coverage for this audit, not feature existence. The Unity-only F-01–F-18 screen matrix remains in the [main report](COMPASS-UI-UX-TEST-REPORT-2026-11-30.md#screen-and-flow-test-matrix).

| ID | App | User journey | Expected user-visible result | Current evidence/status |
| --- | --- | --- | --- | --- |
| WC-01 | Web Compass | Open map → load basemap → pan/zoom → center on location | The map follows the chosen/current position and keeps scale/center visible. | **Source-backed; not runtime-tested here.** |
| WC-02 | Web Compass | Open categories → enable/disable source/category rows → return to map | POI classes appear/disappear and legend/color identify their source. | **Source-backed; not runtime-tested here.** |
| WC-03 | Web Compass | Select map pin/AR reticle item → open POI card → align on place or navigate | Selection feedback, source, distance, detail, and target action are clear. | **Source-backed.** Unity equivalent is covered by F-04/F-07/F-08 and was not run. |
| WC-04 | Web Compass | Open Settings → connect CI-Server URL → sign in → retry/renew → sign out | Connected/expired/zero-memory/error states are distinct; same filter window applies to fetched memories. | **Source-backed; no live login/API call in this audit.** Uses direct CI-Server credentials rather than Portal OIDC. |
| WC-05 | Web Compass | Choose “Memories from” date window → browse memory pins and the position trail | The selected time bound affects memory pins; location trail is scoped to the current map view and carries time/source confidence. | **Source-backed; not runtime-tested here.** |
| WC-06 | Web Compass | Select a CI-Server memory pin → open its record or the Memory map around it | The destination preserves the selected event/place identity and useful bbox context. | **Source-backed.** No cross-app link was opened in this audit. |
| WC-07 | Web Compass | Import GPX/GeoJSON → name/toggle/delete imported layer → export current history | Imported features are locally available with a visible layer name; GPX/GeoJSON export has explicit format. | **Source-backed; not runtime-tested here.** |
| WC-08 | Web Compass | Change basemap → source API times out/rate-limits → continue map browsing | Provider attribution remains visible; last good points/error state do not make the map appear empty without explanation. | **Source-backed design, runtime unverified in this run.** |
| CP-01 | CI Portal | User authorizes Compass in system browser → consent as required → return to `companion://oidc/callback` | State and PKCE protect callback; errors/cancel/timeout allow retry; no token persists to PlayerPrefs. | **Source-backed, blocked end-to-end.** `companion-compass` registration is uncommitted locally and deployment status is unknown. |
| CP-02 | CI Portal | Authenticated client requests `GET /api/config/maps` | Browser receives either configured=false or a restricted Maps JS key. | **Source-backed; no request performed.** This returns a client key, not a server-side tile/geospatial feed. |
| CP-03 | CI Portal | Device-authenticated client submits address batch to `POST /api/geocode` | Each normalized address has status/cache metadata; invalid and zero-result rows remain explicit. | **Source-backed; not connected to Unity UI.** |
| CP-04 | CI Portal | Device-authenticated client submits points to `POST /api/geocode/reverse` | Coarsened coordinates are sent upstream and cached; each result has clear success/failure. | **Source-backed; not connected to Unity UI.** |
| CM-01 | Companion Memory | Sign in/cloud-connect → open `/memory` or `/memory/events` | The Memory explorer loads with a stable URL representing its view/filter state. | **Source-backed; not runtime-tested in this task.** |
| CM-02 | Companion Memory | Set query/What/Who/Where/time/location filters → switch List/Gallery/Map/Graph/Timeline | Every view uses the same URL-backed result filters; view-unsupported filters remain marked instead of silently changing the result set. | **Source-backed** in `MemoryPage.tsx`; no cross-view run in this task. |
| CM-03 | Companion Memory | Select a history item → open event detail → inspect map, attachments, photos/video | Event title/date/source/location and authorized media are available from the record. | **Source-backed**; no actual account data was accessed. |
| CM-04 | Companion Memory | Open expired signed photo/video → refresh media URLs → retry rendering | The resolver re-signs authorized URLs in bounded batches and image/video view recovers or explains failure. | **Source-backed** in Memory web media-link refresh; not tested. |
| CM-05 | Companion Memory | Filter history to located photos/events and produce a shareable map/bbox link | The same location/time filters survive reload and deep link; private data remains behind account auth. | **Source-backed components**, but Unity does not yet present this complete media flow. |
| AT-01 | Companion Atlas | Open default Story/URL → choose Cesium or XR renderer | The same Story model opens in the desktop/mobile globe or WebXR renderer and reports demo/offline state. | **Source-backed** by Atlas README; no Atlas runtime launched in this task. |
| AT-02 | Companion Atlas | Sign in via configured Portal OIDC or Memory fallback → import located Memory | Memory search is authenticated, paginated, bbox/time filtered, and maps GeoJSON `[lng,lat]` locations. | **Source-backed; not live-tested.** Portal login is optional and deployment/client configuration remains open. |
| AT-03 | Companion Atlas | Toggle source/layers → search/select a place or pin → inspect image/details | Selected item has title/source/time/media inspector and remains spatially anchored. | **Source-backed** in viewer README/source; not tested on Quest or Android XR. |
| AT-04 | Companion Atlas | Scrub/play time → move through located photos → open lightbox | The timeline reveals and selects temporally ordered media without treating import time as event time. | **Source-backed**; Atlas reads `timeSource`; no media records loaded in this run. |
| AT-05 | Companion Atlas | Enter WebXR → grab to rotate/squeeze to zoom → open wrist menu/Street View peek | Spatial controls are discoverable and do not obscure or destabilize the globe. | **Source-backed; no headset XR runtime test in this task.** |
| AT-06 | Companion Atlas | Curate a scrapbook → save it to Memory → download/share sanitized Story | Save/reopen round-trip preserves story items, provenance, and intentional sharing controls. | **Source-backed** in project docs/source; not exercised. |
| SC-01 | Companion Scan | Onboard → choose/create Place and optional Area → grant camera/motion → Start AR | Permission timing and current Place are clear before capture begins. | **Source-backed** in Scan UX flow docs; not tested here. |
| SC-02 | Companion Scan | Choose manual/auto/keyframe/WebRTC capture → move around while frames/poses collect | Coverage and tracking status are visible; loss/stall errors are recoverable. | **Source-backed** in Scan UI manual; no capture was made. |
| SC-03 | Companion Scan | Finish → align/structure → upload/reconstruct → review result | World artifact is tied to the selected Place, and upload/processing statuses are explicit. | **Source-backed**; no Scan-to-Compass connection was verified. |
| SC-04 | Companion Scan | Export/share a Place/GLB/world artifact | The user can retrieve a scene artifact and understand whether it is local, uploaded, or processed. | **Source-backed**; not run in this audit. |

## Requested stories and acceptance criteria

| ID | User story | Acceptance criteria | Current state |
| --- | --- | --- | --- |
| US-20 | As a Compass user, I want one Companion Intelligence sign-in to unlock my account-backed Memory history. | Portal OIDC is configured for Compass; callback is accepted; its access token has the correct resource audience/scope for Memory GraphQL; history loads without a second Memory password or embedded API key. | **Gap / not tested.** Portal UI and the local Portal client-list entry exist, but Unity `CompassApp` constructs `MemoryConnection` from Memory URL + launch API key and never passes `PortalAccount.AccessToken` or calls `MemoryConnection.SignInAsync`. Production Portal registration is unverified. |
| US-21 | As a user, I want to see nearby photos, videos, and located memories as pins. | Pins have event/place ID, coordinates, provenance, preview/media handle, and an authorized way to open the source event. | **Partial.** Unity fetches located event metadata and links but not media fields. Atlas has a located-media query selecting preview/media fields. |
| US-22 | As a user, I want a photo to open from a pin without exposing my bearer token. | Authenticated media URL refresh is available after expiry; token remains in the request header; media can open in a panel/lightbox or source app. | **Gap in Unity.** Memory owns URL refresh; Atlas consumes media; Unity has no image query/detail/lightbox flow. |
| US-23 | As a user, I want dates on pins to distinguish the actual event time from an import timestamp. | `timeSource=ingest` is shown as date unknown/low confidence and excluded from chronological playback; real source/user/repaired timestamps remain visible. | **Partial/source-backed.** Unity mapper labels ingest-only dates as unknown; timeline behavior is not implemented in its Compass UI. Atlas has time-aware story handling. |
| US-24 | As a user, I want to search memories and places together by text and refine results by source, type, date, distance, and map bounds. | Search is debounced, removable filter chips reflect the active query, sort/count/truncation are visible, and map/list/picker share a predictable result set. | **Gap in Unity.** Web Compass has category/radius/memory-window controls; Memory and Atlas have richer query/filter concepts. There is no single cross-source Unity search/filter surface. |
| US-25 | As a user, I want to select a pin and inspect source, date, distance, and photo before navigating. | Selected/hover/pressed/closed states are visually distinct; double-eye placement is stable; detail card includes “open in Memory.” | **Partial.** Unity has place selection and memory record links in source, but input was not exercised and media inspector is absent. |
| US-26 | As a user, I want pins at meaningful world scale and depth. | World pin has horizontal coordinates, elevation/altitude source and uncertainty, depth scaling, eye-safe size, occlusion/overlap policy, clustering, and a distance label. | **Gap/partial.** Unity Memory pins are coordinates with unknown altitude; no per-pin media/depth model was verified. Atlas globe uses terrain/buildings but is a separate renderer and data pipeline. |
| US-27 | As a user, I want the minimap, address search, and AR arrows to agree on one position. | Portal geocode resolves typed address; map crosshair and nudge arrows update the same position; AR bearing and minimap position share the same coordinate and uncertainty. | **Gap.** Unity minimap/arrows exist in source, but address search is a placeholder and not connected to Portal’s device-authenticated geocode endpoints. |
| US-28 | As a user, I want weather, aircraft, elevation, and OSM/Wikipedia layers to have visible source and failure states. | Each layer has attribution, age/staleness, loading/error state, filter/toggle, and privacy-aware request behavior. | **Partial.** Web Compass has several live sources and source colors; Unity feed is smaller; no shared Portal proxy registry or all-source health surface was found. |
| US-29 | As a user, I want Companion Scan scenes and photos to appear as located items when linked to Memory. | Scan artifact upload or Memory record has a durable ID, location/time provenance, thumbnail, and explicit source link; map clients consume it with account authorization. | **Gap / not verified.** Scan outputs and Memory media are separate flows; no automatic bridge was identified. |
| US-30 | As a user, I want a long history to remain browsable in XR. | API paging/time window and viewport filters bound memory; XR clusters at far scale, expands as I approach, and reports truncation rather than hiding omitted pins. | **Partial.** Unity caps pins at 300 and reports truncation; no clustering/near-far expansion for Memory pins was verified. Web/Atlas support richer map and time views in their own clients. |
| US-31 | As a user, I want the source map and location data to be audited for privacy and quality. | Every API documents provider, request fields, precision, auth, cache, rate limit, attribution, retention/logging, and fallback; exact location is not sent to unnecessary providers. | **Partial.** Portal reverse geocode coarsens coordinates, but web Compass calls several providers directly with coordinates; no unified source catalog/policy exists in the inspected app README set. |

## Map/API scene audit and implementation order

| Priority | Work item | Definition of done |
| --- | --- | --- |
| P0 | Complete Portal→Memory credential hand-off in Unity. | Agree on the OIDC resource audience/scopes or token exchange accepted by CI-Server; pass the resulting authorized credential to `MemoryConnection`; remove the need for a second password/API-key path in the normal Portal flow; verify sign-in, denial, cancel, expiry, retry, and sign-out. |
| P0 | Wire the Position address field to the Portal geocode contract. | Define a user/device auth route the Unity public client is allowed to use; resolve a valid address, no-result, malformed input, rate limit, offline, and partial batch; update crosshair, manual position, north/AR bearings consistently. |
| P1 | Add an authenticated lazy media detail path for Memory pins. | Query only the selected event’s media metadata, refresh expired links via Memory resolver, keep credentials out of URLs/logs, show image/video loading/error states, and deep-link to the Memory record. |
| P1 | Add cross-source search and filters. | Place, Memory, and source-provider results share debounced text search, removable facets (source/type/time/distance), sort, count, and truncation; empty/error states state which source failed. |
| P1 | Define the world-scale pin model. | Capture coordinate datum/altitude/provenance and uncertainty; add far-distance clustering and near selection expansion; test pin overlap, depth, comfort, double-eye alignment, occlusion, and accessible hover/pressed/selected feedback. |
| P1 | Make a source/API ledger part of the product docs. | For every source, document endpoint/fields/auth/quota/cache/attribution/location precision/retention/fallback and UI owner; add proxy status and last-live-check date. |
| P2 | Decide whether to proxy third-party GIS feeds through Portal. | Evaluate licensing, CORS, cost/quotas, rate limits, user consent, coordinate privacy, and provider terms for OSM/Overpass, Wikipedia, weather, aircraft, elevation, basemap tiles, Google Maps, and Mapbox before consolidating any requests. |
| P2 | Connect Scan/Atlas media to Compass through stable Memory IDs. | A created Scan scene or Atlas Story appears as a Memory-backed located pin with provenance and preview only after its authenticated source record exists. |

## Next simulator/device run

| Step | Target | Actions | Evidence to save | Pass condition |
| --- | --- | --- | --- | --- |
| 1 | Meta XR Simulator + Unity Compass Editor | Resolve Editor/Desktop rig selection and `XR_ERROR_PATH_UNSUPPORTED`; enter Play Mode with Compass scene and confirm the simulator runtime is connected. | Unity rig/log extract, runtime status, visible left/right eye capture. | Compass Home renders under the Quest 3 profile; focus alone is insufficient. |
| 2 | Each of the nine Meta synthetic rooms | Walk or teleport the virtual tester through calibrated left-hand, controller, map, pin, and navigation scenarios in each selected scene. | One labeled screenshot per flow per scene; a single continuous video per room with room name and build hash in the run record. | App output remains visible; hand pin placement, selection feedback, location/depth, and recovery are usable in every room. |
| 3 | Android XR `XR_Glasses` AVD | Use only for install/activity/2D launch and permission smoke unless Google adds Unity/OpenXR emulator support. | Package version, activity, screenshot/logcat. | Launch/system-gate behavior is recorded accurately; do not claim immersive Unity input. |
| 4 | Physical XREAL hardware and Quest 3 | Install the target build and repeat input, positioning, media, sign-in, and navigation stories with the real platform runtime. | Per-device APK hash, OS/runtime version, hand/controller mode, screenshots, video, and failure logs. | Real-device interaction passes after emulator/source findings are addressed. |
| 5 | Companion Memory + CI Portal test account | Complete OIDC sign-in and load a non-sensitive located test event with an image, then expire/refresh its signed URL. | Redacted request/response status, non-secret event ID, screenshots, token audience/scope metadata without token value. | One Portal session yields authorized Memory history and photo viewing; no second credential prompt or token in URL. |

## Source files inspected

| Repo | Primary files/docs inspected |
| --- | --- |
| `companion-unity` | `Assets/Apps/Compass/Scripts/CompassApp.cs`, `CompassUi.cs`, `PortalAccount.cs`, `Packages/com.companionintelligence.geo/Runtime/Places/CiServerMemories.cs`, `Packages/com.companionintelligence.geo/Runtime/Unity/MemoryConnection.cs`, Compass README, current UI/UX report. |
| `Companion-Compass` | `README.md`, `src/app.ts`, `src/api/{ciserver,queries,ciserverAuth,ciserverMapper,osm,wikipedia,weather,opensky,elevation}.ts`, `src/gis/layers.ts`, basemap and state files. |
| `CI-Portal` | `domains/core/handlers/GetMapsConfig.ts`, `routes/api/config.ts`, `domains/geocode/handlers/{Geocode,ReverseGeocode}.ts`, `services/oidcClients.ts`. The Compass client addition is a dirty local change, not a verified deployment. |
| `Companion-Memory` | Web `App.tsx`, `pages/MemoryPage/MemoryPage.tsx`, event page, `lib/mediaLinkRefresh.ts`, GraphQL media URL resolver contract. |
| `CI-Spatial-Atlas` | Root/viewer README, `packages/story-schema/src/memory.ts`, `viewer-react/src/memory/{client,import}.ts`, `auth/portal*.ts`, Atlas app and XR renderer. |
| `Companion-Scan` | Root/docs README, `docs/product/UX_FLOW.md`, `docs/product/UI_MANUAL.md`, target and upload documentation. |

No account credentials, access tokens, private image content, or exact personal coordinates were used for this source/API audit. No API request or sign-in to the user’s Companion Memory account was made.
