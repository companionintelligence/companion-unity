# Companion Core (`com.companionintelligence.core`)

What every Companion Unity app shares: the device layer, settings, HTTPS-only networking, Portal sign-in, the Companion
Account's sign-in with a code and a world-space UI kit. Owned by the core session (see the repo README).

## Assemblies

| Assembly | Folder | What it holds |
| --- | --- | --- |
| `Companion.Core.Shared` | `Runtime/Shared/` | Engine-free (`noEngineReferences`), so a plain .NET harness can compile it: `ConfigOverrides`, `ISettingsStore`, `MemorySettingsStore`, `CompanionSetting`; `EndpointUrl`, `EndpointCheck`, `CleartextPolicy`; the HTTP seam `IHttpTransport`, `HttpCall`, `HttpReply`; `Pkce`, `SignInReturn`, `ShellSignIn`; the sign-in with a code, `DeviceSignIn`, `DeviceSignInEndpoints` and `SettingsSignInStore`; the CI Portal sign-in for Companion Memory, `PortalSignIn` and `IBearerTokenSource`; where the tokens are kept, `SignInStores`, `KeychainSignInStore` and the `IKeychain` seam (`IosKeychain`, `AndroidKeystore`, `MemoryKeychain`, `CachedKeychain`); the QR encoder `QrCode`; `DeviceCatalog`. |
| `Companion.Core` | `Runtime/` | The engine side: `PlayerPrefsSettingsStore`, `ServiceEndpoints`, `HttpsRequests`, `UnityHttpTransport`, `BuildIdentity`, `CompanionAccount` (an app's Companion Account on Scan or CI Portal), and `CoreRuntime`, which at start makes PlayerPrefs the settings store and `Debug.isDebugBuild` the development flag, and in an iPhone or Android player sets the iOS Keychain or the Android Keystore as where sign-in sessions are kept; `AndroidKeystorePlugin`, the Keystore's JNI call. |
| `Companion.Core.UI` | `Runtime/UI/` | World-space uGUI: `WorldUi`, `WorldPanel` (with `PanelStyle.Wide` and `.Handheld`), `UiTheme`, `UiSounds`; the sign-in page `AccountPage`, `QrTexture`, and `LicencesPage`, the notices of the code by others that the builder puts in each package (`ThirdPartyNotices`). |
| `Companion.Core.XR` | `Runtime/XR/` | `CompanionRig`, `RigInput`, `HandDeviceSelector`, `HandPanelAnchor`, `RigHaptics`, `UiFeedback`, `XrInputDiagnostics`, `PhoneTrackingFallback`, `PhoneBack`, `HandTrackingPermission`, `DesktopLook`, `XrRuntimeInfo`, `ProductInfoPanel`. |
| `Companion.Core.XrOperator` | `Runtime/XrOperator/` | Quest development builds only (compiles when the Meta XR Core SDK is installed): Meta XR Operator's Unity scene tools plus `Companion_InputState`, `Companion_Buttons` and `Companion_Panel`, for agents and `tools/quest/quest-ui-test.ps1`. |
| (native: every product's iOS builds, no define constraint) | `Plugins/iOS/` | `CompanionKeychain.mm`: the Keychain items `IosKeychain` reads, writes and deletes, where an iPhone keeps the sign-in tokens; links Security. `CompanionKeychain.xcprivacy`: its privacy manifest (it reads NSUserDefaults, reason CA92.1), which Unity merges into `UnityFramework/PrivacyInfo.xcprivacy`. |
| (native: every product's Android builds, no define constraint) | `Plugins/Android/` | `CompanionKeystore.java`: the sealed entries `AndroidKeystore` reads, writes and deletes, where an Android device keeps the sign-in tokens, and the key in the Android Keystore that seals them; Gradle compiles it into the APK. |
| `Companion.Core.Tests.Editor` | `Tests/Editor/` | EditMode tests. |
| `Companion.Core.Tests.PlayMode` | `Tests/PlayMode/` | PlayMode tests that press world-panel buttons through the Quest rig with the OpenXR devices a Quest 3 build gets (`QuestInputDriver`). |

Unity assembly references are not transitive: code that uses `Companion.Core` types such as `ServiceEndpoints` also
references `Companion.Core.Shared`, where `EndpointCheck` lives. The namespaces (`Companion.Core.Settings`,
`.Net`, `.Auth`, `.Devices`) span both assemblies.

## Devices and the rig

`DeviceCatalog` lists the seven build devices (`quest3`, `pico4pro`, `aura`, `steamframe`, `android`, `ios`, `macos`) with their
display kind, XR stack and inputs. The builder passes one product define and one device define to every player
(`COMPANION_PRODUCT_SCAN`, `COMPANION_DEVICE_QUEST3`, ...); `BuildIdentity` reads them.

Put `CompanionRig` in a scene and it builds the rig for the device at start:

- **Phones (ARCore, ARKit):** AR Session, XR Origin, camera with AR Camera Manager and AR Camera Background. Touch
  reaches world-space panels through XR Interaction Toolkit's UI input module.
- **Headsets (OpenXR):** XR Origin at floor level, head pose from `<XRHMD>`, a ray interactor on each hand aimed by a
  controller or a tracked hand (OpenXR pointer pose). Passthrough headsets clear to transparent black and have an AR
  Camera Manager, which turns Meta passthrough on. See-through glasses clear to black, which they show as clear.
  The rays reach 20 m (`CompanionRig.DefaultRayReach`). An app that draws something to press farther away sets
  `RayReach` to cover it, as Compass does for its place labels up to 60 m away; the drawn ray keeps its own length.
- **macOS and the Editor:** a camera at eye height; right mouse button to look, WASD to walk.

Input bindings are made in code (`RigInput`), so the package needs no input action asset. A phone without AR tracking
(no ARCore or ARKit support) drops to 3DoF with the camera image behind the scene (`PhoneTrackingFallback`, ported from
CI-AR-Common). Android's Back on a phone comes from `PhoneBack` in every app.

Each hand's actions sit in one map (`RigInput.HandMap`), and `HandDeviceSelector` holds that map on one tracked device
at a time (a Touch or Touch Plus controller, or a tracked hand): left to resolve each action alone, a hand and a
controller present together gave a ray one device's position and the other's rotation. On headsets the rig also adds
`XrInputDiagnostics`, which writes `[xr-input]` lines to the device log: the OpenXR runtime, devices added and
removed, focus changes, each ray's device, tracking, aim and what it is over, every UI click, and warnings when the
UI wiring is wrong. `tools/quest/README.md` describes the device tests that read them.

The same map carries each hand's grip pose (the rig's `LeftGrip` and `RightGrip` transforms), its grip and menu buttons
and its vibration motor. `RigHaptics` pulses one hand's controller through Unity OpenXR's haptic action, on the device
that hand follows (tracked hands have no motor, so a pulse for one is skipped). `UiSounds` plays short synthesized
interface sounds (no audio assets) from the camera; `UiFeedback` gives every UI press a click and a pulse in the
pressing hand, and a faint tick when a ray moves onto a control that can be pressed. After the first three seconds
`XrInputDiagnostics` also writes a `render:` line: the eye buffers' size, scale and MSAA, and the refresh rate.

### Hand panels

`HandPanelAnchor.Attach(panel, rig, PanelHand.Left)` holds a `WorldPanel` above a hand instead of in front of the
person, who could not walk around a panel that always floated in their way:

- **Controllers:** the grip (the "hand trigger" the middle finger squeezes on the inside of the handle) shows the panel
  above that hand, hides it when it is already there, and takes it over from the other hand. The left menu button does
  what the left grip does. The trigger stays for pressing.
- **Tracked hands:** Meta's in-app menu gesture, the palm turned up then an index pinch, on the non-dominant hand (it
  reaches apps as the menu-pressed bit of XR Hands' Meta Aim Hand flags; the other hand's is Meta's own menu). A fist
  is not used, because hands close by accident while walking a room.
- It follows its hand smoothly, faces the eyes and never rolls; it holds still while a ray is on it (Meta's hands
  guidance warns that a menu moving with the wrist while the other hand aims at it gets missed presses), unless its
  hand moves more than 20 cm. When its hand is not tracked it waits out of sight, so it never hangs in the room; a panel
  shown before any hand is tracked starts in front, once.

`PanelStyle.Handheld` measures such a panel for reading at 35 to 60 cm: 7 mm body text (about 0.9° at 45 cm), 9 mm
titles, and text drawn at `WorldUi.PixelsPerMm(0.45)` pixels per millimetre.

## Settings

Every setting resolves in this order: a PlayerPrefs override, then an environment variable, then the value on the
asset (`ConfigOverrides`, ported from companion-agent-unity). Server addresses live in a `ServiceEndpoints` asset that
an app references from its scene (not from `Resources`, which would put every app's asset in every build). Keys:
`Companion.Url.<Service>` and `COMPANION_<SERVICE>_URL`, such as `COMPANION_SCAN_SERVER_URL`.

A setting that is a secret, such as a speech server's token, does not stay in PlayerPrefs on a phone or headset:
`SecretSettings` keeps it with the sign-ins (see "Where the sign-in tokens are kept").

## Networking

`CleartextPolicy` (ported from companion-agent-unity) allows https always, and plain http only to an allow-listed LAN
host in a development build. The address a development build was built with (`-scanServerUrl`, read back through
`ServiceEndpoints.WithBuildValues`) counts as allow-listed when it is on the local network, so a build no longer refuses
the very test server it was made for; another local address someone types still needs the list, and a release build
refuses plain http whatever the list says. A missing or refused endpoint gets a stand-in address that never resolves
(`EndpointCheck.UnavailableUrl`, such as `https://scan-server.endpoint-unavailable.invalid`); show "not set" or "not
usable" for it, not the address. Send requests through `IHttpTransport` (`UnityHttpTransport` in Unity), which checks every
URL again with `CleartextPolicy.CheckRequestUrl`, or make them with `HttpsRequests`, which refuses an endpoint the
policy refused.
The builder sets Player Settings > Allow downloads over HTTP to "Not allowed" for release builds, and its
`HttpBuildGuard` fails a release build that allows it everywhere.

## World-space UI

`WorldPanel.Create(title, sizeMm, display, camera)` makes a titled card in the world that follows the viewer lazily
(on headsets, apps hold it above a hand instead: see Hand panels). Its text density depends on how far away it is
read (`WorldUi.PixelsPerMm`): Unity's dynamic font atlas has no mipmaps, so text drawn far denser than the eye buffer
shows it, as the old fixed 4 pixels per millimetre did on a 1.2 m panel, shimmers and looks jagged.
Canvases are world space with both a `TrackedDeviceGraphicRaycaster` (controller and hand rays) and a
`GraphicRaycaster` (touch and mouse). `WorldUi.EnsureEventSystem` gives the XR UI input module pointer actions
(`<Pointer>/position`, `<Pointer>/press`): on its built-in fallback actions, XR Interaction Toolkit 3.7 reads a
touch's position but takes "pressed" only from a mouse, so a phone's taps pressed nothing. There is no screen-space overlay and no IMGUI: neither reaches a headset's eye
buffers. On additive see-through displays (`DisplayKind.OpticalSeeThrough`) `UiTheme.Additive` draws a bright frame and
text over a fill the glasses show as nearly clear.

Rules the simulator and headset tests keep finding broken (`tools/quest/README.md` has the test set-up):
- **Reach:** whatever can be pressed must be within the rays' reach (`CompanionRig.RayReach`), wherever it is drawn.
- **Don't block the world:** a panel in front of the person sits between their hand and what they point at. If the app
  has things to press in the world behind it, let rays through the panel's own frame, fill and text and stop them only
  at its buttons (Compass does). A hand panel avoids the problem by sitting over a hand.
- **No overlaps:** labels that can be pressed must not cover each other, or the ray takes the front one. Space them by
  angle, as seen from the eyes, not by metres: cards at different distances on one bearing overlapped when each stood
  0.3 m above the eyes.
- **Fit the text:** a part of a panel grows to fit its text, or the end is cut, and the end is often what matters, such
  as a data source's credit. `Text` truncates silently (`VerticalWrapMode.Truncate`).
- **Say why:** a page shows "not set" or why an address was refused, never a stand-in address.
- **Start quietly:** an event at start-up (a new tracking origin, a first focus) must not read as something the person
  did. Text uses Unity's built-in runtime font, so no font assets are
needed yet; Manrope (the CI canon) is a follow-up.

## Portal sign-in through a browser (PKCE)

`ShellSignIn` is the client half of the sign-in Companion-Scan's Quest app uses: PKCE (S256), the system browser,
a one-time code handed back through the app's URL scheme, and an exchange for a bearer token. It is client code with
tests only: the server must know each Unity app's shell value and return scheme, and the deep-link wiring is not done.
A store from `SignInStores` would keep its token as the other sign-ins' are (see "Where the sign-in tokens are kept"),
and its pending verifier, good for 10 minutes, in PlayerPrefs.

## Sign in with a code (Companion Account)

Scan and Compass sign in to a Companion Account through their Companion Scan server. Avatar signs in to CI Portal using
its public OAuth device-grant client. Both flows use RFC 8628: the app shows a short code and the person approves it on
another screen. No browser opens on the headset. The following routes describe the Scan-server contract; the Portal's
routes and renewable token contract are documented in the CI Portal section below.

| Route | Sends | Answers |
| --- | --- | --- |
| `GET /authenticate/status` | | `{"enabled": bool}`. False: this server needs no sign-in, and none is offered. No answer or not 200: "couldn't reach the server". |
| `POST /authenticate/device/code` | `{client_id, device_name, device_platform}` | `{device_code, user_code, verification_uri, verification_uri_complete, expires_in, interval}`; 400 `invalid_client` or `invalid_request`, 429 with `Retry-After`, 503 `temporarily_unavailable`, 404 when sign-in is off |
| `POST /authenticate/device/token` | `{grant_type: "urn:ietf:params:oauth:grant-type:device_code", device_code, client_id}` | 200 `{access_token, token_type: "Bearer", expires_in, email, name}`; 400 `authorization_pending`, `slow_down`, `access_denied`, `expired_token` or `invalid_grant` |
| `GET /authenticate/whoami` | `Authorization: Bearer <token>` | 200 `{sub, email, name, via}` while the token is valid; 401 or 403 once it is not |

- **Client ids** (`DeviceClientIds`): `companion-unity-scan`, `companion-unity-compass` and `companion-unity-avatar`. The
  device name and platform are `SystemInfo.deviceModel` and `SystemInfo.operatingSystem`, trimmed to 64 characters.
- **`DeviceSignIn`** (engine-free) is the client, a state machine: Idle, Checking, NotNeeded, ShowingCode, SignedIn,
  Failed (with a `DeviceSignInProblem`), Expired and Denied. The page calls `Begin`, `NewCode`, `Cancel` and `SignOut`;
  `Tick` runs each frame. Polls go no faster than the interval, measured from the previous poll's reply; `slow_down`
  adds 5 s for the rest of that code; a poll with no answer is tried again on the same interval while the code lives;
  `access_denied`, `expired_token` and `invalid_grant` stop the polls and offer a new code; the code ends once
  `expires_in` has passed. `ValidateStoredSession` checks a kept token with whoami (401 or 403 drops it; no answer
  keeps it), and `HandleUnauthorized` says whether a 401 from another request should open the sign-in page.
- **`SettingsSignInStore`** is an `ISignInStore` per app and server origin (scheme, host and port), on the settings
  store: PlayerPrefs on a device, under `Companion.Account.<client id>.<escaped origin>.Session` (the token, email and
  name). A token is only read back for the origin that issued it. PlayerPrefs is plain text in the app's private
  storage, so an iPhone keeps the session in the Keychain instead, and an Android device seals it with an Android
  Keystore key (see "Where the sign-in tokens are kept").
- **`CompanionAccount`** (engine) is one app's account: it sits on the app's own object and ticks polling while a hand panel
  is put away. Scan-server accounts validate a kept token with whoami and expose `TokenFor(server)` only to that server.
  Portal accounts use `PortalSignIn`, refresh an expiring access token in the background and expose the device-grant state
  to the same `AccountPage`. `UseScanServerOf` and `UsePortalServerOf` read build addresses; Avatar defaults Portal to
  `https://hub.ci.computer`.
- **`AccountPage`** (UI) is the page, "Sign in to Companion", built into a panel's content, so the same page works in a
  headset's hand panel, on a phone's screen card and on a desktop panel. With a code: the code grouped `XXXX-XXXX` in
  large letters; the QR code of `verification_uri_complete` with the code again beside it, the short
  `verification_uri` and the time left; "Approve this code on your phone" and what signing in does in that app.
  Signed in: the account and Sign out, and the page is titled "Companion Account" (`PageTitle`; a host that sets
  `TitleTarget` has its panel's title kept to it). Buttons: Cancel (Back when nothing is under way), New code, Sign out.
- **`QrCode`** encodes the address (byte mode, level M or the boost above it) and **`QrTexture`** draws it one pixel
  per module, point filtered, with the 4-module quiet zone.
- Never logged or shown: the device code and the token. There is no server-side revocation: Sign out discards the
  token on the device.

What each app does with it:

| App | Where | The token goes |
| --- | --- | --- |
| Scan | Settings > Companion Account (and by itself after a 401 when the server has sign-in on) | as `Authorization: Bearer` on every request to that Scan server: sessions, keyframes, finalize, the scan upload, `/infer`, the session list and keyframe images, deletes. Not to `/health`, and never to the detection service. With sign-in off, nothing is sent, as before. |
| Compass | Settings > Companion Account | nowhere yet: places come from Wikipedia and OpenStreetMap, memories from the person's CI-Server with its own key |
| Avatar | Settings, the Companion Account row | profile only; AI and speech server settings stay local. The account uses CI Portal's `companion-unity-avatar` client. |

Compass signs in against the Scan server's address in `ServiceEndpoints` (`Companion.Url.ScanServer`,
`COMPANION_SCAN_SERVER_URL`, or a build's `-scanServerUrl`). Avatar signs in to the CI Portal address in
`Companion.Url.Portal` / `COMPANION_PORTAL_URL`, defaulting to `https://hub.ci.computer`.

**Tests.** `DeviceSignInTests` (the client against an in-memory server, `Tests/PlayMode/FakeSignInServer.cs`, on a test
clock), `SignInStoreTests`, `QrCodeTests` (the golden matrices in `Tests/Fixtures~/qr-golden`) and `AccountPageTests`
in EditMode; each app's PlayMode tests press the page's buttons with the rig's ray, a pinch or a tap.

## Sign in with CI Portal (Companion Memory)

Companion Memory takes CI Portal's access tokens only, so Memory calls need a Portal sign-in. `PortalSignIn`
(engine-free) is that sign-in: the same code and QR flow as above, run against the Portal's device grant, and the
access token's renewal with its refresh token. It is client code with tests against an in-memory Portal; no app uses
it yet (Compass's `MemoryConnection` taking an `IBearerTokenSource` is the next step, and `AccountPage` shows a
`CompanionAccount`, not this). The Portal's routes, under its origin:

| Route | Sends | Answers |
| --- | --- | --- |
| `POST /api/auth/device/code` | `{client_id, scope: "openid profile email", device_name, device_platform}` | `{device_code, user_code, verification_uri, verification_uri_complete, expires_in, interval}`; 400 `invalid_client` or `invalid_scope`, 429 with `Retry-After`. No status route: the Portal always signs in. |
| `POST /api/auth/device/token` | `{grant_type: "urn:ietf:params:oauth:grant-type:device_code", device_code, client_id}` | 200 `{access_token (a JWT), token_type: "Bearer", expires_in, refresh_token, scope}`; 400 `authorization_pending`, `slow_down`, `access_denied`, `expired_token` or `invalid_grant` |
| `POST /api/auth/oauth2/token` | form-encoded `grant_type=refresh_token&refresh_token=…&client_id=…` (a public client: no secret) | 200 with a new access token and a new refresh token; 401 `invalid_grant` or `invalid_client` once the refresh token was used, ran out or was revoked, or the Memory picked for it is no longer the person's |

- **`DeviceSignInEndpoints`** says where a `DeviceSignIn` sends its requests and what its messages call the server.
  `ScanServer`, the default, is the Scan server's table above, unchanged. `Portal` has no status route (so a 404 for a
  code means a wrong address, not "no sign-in needed"), no whoami, and asks for the scope. A token reply's
  `refresh_token`, `expires_in` (kept as a time on the wall clock, `ShellSession.expiresAtUnixMs`) and `scope` are kept
  when it has them; the email and name come from the JWT's claims when the reply has neither field.
- **`PortalSignIn`** wraps a `DeviceSignIn` set up for the Portal (`SignIn`, for the page; `Tick` each frame) with the
  store `SignInStores` gives per Portal origin and client id, under the same keys as above. The session JSON gains
  `refresh_token`, `expires_at_ms` and `scope`, written only when present, so sessions kept before load as they were.
  - `GetAccessTokenAsync` hands out the access token, renewing it first when it has 60 s or less left.
  - `RenewAfterUnauthorizedAsync(refusedToken)` renews once after a Memory 401; true means retry once with the new token.
  - Each refresh token works once. The new pair is kept before the new access token is handed out, only one renewal
    runs at a time (callers who need one meanwhile get the same answer), and a caller who stops waiting does not abort it.
  - `invalid_grant` or `invalid_client` drops both tokens: `SignIn` goes Idle with `SessionEnded`, and `LastRenewal` is
    `SignInNeeded`. No answer, 408, 429 or 5xx keeps them (`Unreachable`), and the next try waits 10 s.
  - `MemoryAudience` is the token's `urn:ci:device:<id>` audience, there when the person picked one of their Memories
    while approving; null otherwise, and a Memory refuses a token addressed to none.
  - The JWT's signature is not checked on the device: Memory checks it.
  - `SignOut` drops both tokens. No revocation route is called.
- **`IBearerTokenSource`** is what a Memory client needs: `GetAccessTokenAsync` and
  `RenewAfterUnauthorizedAsync(refusedToken)`. Call both from the main thread.
- The client ids are the same three (`companion-unity-compass`, `companion-unity-scan`, `companion-unity-avatar`). The
  tokens are kept as the Scan server's are: in the Keychain on an iPhone, sealed with an Android Keystore key on
  Android, in PlayerPrefs on macOS and in the Editor.

**Tests.** `PortalSignInTests` (against `Tests/PlayMode/FakePortal.cs`, which issues JWTs with the Portal's claims and
spends each refresh token once) and `SignInTokensTests` (the profiles, the kept session, token replies and JWTs, the
form body) in EditMode.

## Where the sign-in tokens are kept

Each sign-in gets its store from `SignInStores.For`, one per app (client id) and server origin: `CompanionAccount`
(Scan's account page; Avatar's, a CI Portal account) and `PortalSignIn` (Compass's Memory, and Avatar's account) both
do. A store given to them is kept to: Avatar gives its Portal sign-in one in memory, so that session lasts the run and
is kept nowhere.

| Where | The session: bearer token, a Portal sign-in's refresh token, email, name | The rest: a browser sign-in's pending PKCE verifier, the return codes seen |
| --- | --- | --- |
| iPhone player | the iOS Keychain (`KeychainSignInStore` over `IosKeychain`) | PlayerPrefs |
| Android player (Quest, PICO, the Aura, phones) | sealed with an Android Keystore key, in the app's no-backup files (`KeychainSignInStore` over `AndroidKeystore`) | PlayerPrefs |
| macOS, the Editor, tests | PlayerPrefs (`SettingsSignInStore`) | PlayerPrefs |

- **Why.** PlayerPrefs is NSUserDefaults on iOS: a plain-text plist in the app's Library, which device and iCloud
  backups carry to other phones (review 2026-12-02, U-05). On Android it is SharedPreferences: plain text in the app's
  private storage, which Android's backup carried off the device until the builder turned backups off on 2026-12-30
  (`BackupManifestPatcher`).
- **The Keychain item.** One generic-password item per app and server origin: `kSecAttrService` is the app's bundle id
  (`Application.identifier`, such as `com.companionintelligence.scan.unity`), `kSecAttrAccount` the PlayerPrefs key the
  session had (`Companion.Account.<client id>.<escaped origin>.Session`), and the data the same JSON. It is
  `kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`: readable from the first unlock after the phone starts, so a scan's
  requests in background time still find their token, and never synchronized to iCloud Keychain or restored to another
  phone, so a backup restored there asks for sign-in again.
- **The Android entry.** One AES-256 key in `AndroidKeyStore` under the alias `companion-sign-in`, made at the first
  write, for AES-GCM without padding (in the device's TEE where it has one). It never leaves the Keystore, no backup
  carries it, and Android deletes it with the app. Each session is sealed with it, with a fresh IV from the Keystore at
  every write and the session's PlayerPrefs key as additional authenticated data (so an entry put under another
  account's name does not open), into one file per app and server origin in `noBackupFilesDir/companion-sign-in/`,
  named by that key's SHA-256: app-private, and left out of backups and device-to-device transfers, so a restored or
  moved device asks for sign-in again. A write goes to a file beside the entry and is renamed over it, so a write cut
  short never leaves half an entry.
- **Moving over.** Before the first scene of an iPhone or Android player, once a run (`SignInStores.StartKeychain`,
  from `CoreRuntime`), every session an older build kept in PlayerPrefs, for any app and server, is written to the
  Keychain or the Keystore and its PlayerPrefs key deleted (`SignInStores.MoveAllFromSettings`). The plug-in lists the
  keys: from NSUserDefaults, or on Android from the SharedPreferences file Unity keeps PlayerPrefs in
  (`<package name>.v2.playerprefs`), each as the file has it and URL-decoded; only a key the sign-in store would write
  is moved. If Android's list cannot be read, the log says so and each session moves when its app makes its store. An
  account or a Portal sign-in does the same for its own server when it makes its store, at start and when the server
  changes (`KeychainSignInStore.MoveFromSettings`). Nobody is signed out by the update. `TokenFor` only reads.
  Installing core again (`CoreRuntime.Install`, which the avatar's Awake calls through `AiRuntime.Install`) leaves the
  keychain and the problems already logged as they are.
- **Settings that are secrets** (`SecretSettings`): the avatar's speech key and token, in plain text in PlayerPrefs
  until 2026-12-30. At start the app writes each to the Keychain or the Keystore under its PlayerPrefs key, reads it
  back, and only then deletes it from PlayerPrefs. One that is refused stays there and is read from there, the log says
  why without the value, and the next start tries again. The avatar's Reset deletes them.
- **A new install.** Keychain items outlive the app on iOS, and PlayerPrefs does not. So the first start of an install,
  before it moves anything, deletes what an earlier install of the app left in the Keychain (the items under the bundle
  id whose account starts `Companion.`; `CompanionKeychain_DeleteAll`), then marks the install in
  PlayerPrefs (`Companion.Keychain.Installed`). Deleting and reinstalling the app signs out; an update keeps
  PlayerPrefs, the mark with it, and the sign-in. If the Keychain refuses the delete, the install is not marked, the
  sign-ins stay in PlayerPrefs for that run (nothing is written to the Keychain that a later delete would take), and the
  next start tries again. On Android the key and the entries go with the app, so there the first start's delete finds
  nothing; it runs the same, with the same mark. The Memory key typed in Compass is kept under the same prefix
  (`MemoryKeyStore`), so it goes with the sign-ins.
- **When the Keychain refuses** (`errSecInteractionNotAllowed` before the first unlock, `errSecMissingEntitlement` in a
  build signed without Keychain access, ...): a refused move or write keeps the session in PlayerPrefs, where it is read
  from, and the log says why once per app, origin and run, with the OSStatus in words (`IosKeychain.Describe`); the next
  start tries the move again. A refused read reads as signed out. Neither the token nor the session's JSON is logged.
  On Android the log names the Java exception and its cause (the Keystore's own error is usually the cause), and the
  next sign-in writes a new entry, with a new key if the Keystore lost the old one.
- **Signing out**, or the server ending the session, deletes the Keychain item and any copy in PlayerPrefs. If the
  Keychain refuses the delete, a signed-out item (`{}`, no token) is written in its place; if it refuses that too, a
  signed-out copy is left in PlayerPrefs, which is read before the Keychain, and the next start deletes the item. Either
  way the old token never reads back, and the log says what was refused.
- **Reads** of an item are remembered after the first (`CachedKeychain`), so Scan's `TokenFor` on every request does not
  go to the Keychain each time; writes and deletes go through at once.
- **The plug-in.** `Plugins/iOS/CompanionKeychain.mm` (`SecItemCopyMatching`, `SecItemUpdate` or `SecItemAdd`,
  `SecItemDelete`, and the list of session keys in NSUserDefaults) is compiled into every product's iOS build: iOS only,
  no define constraint, and it links Security (`FrameworkDependencies`). The builder's `ProductPlugins.EveryProduct` and
  `tools/check-isolation.py` fail an iOS build whose Xcode project lacks it. Outside an iPhone player `IosKeychain`
  refuses every call (`errSecUnimplemented`), and `CoreRuntime` leaves `SignInStores.Keychain` null.
- **The Android plug-in.** `Plugins/Android/CompanionKeystore.java` (read, write, delete, delete all under a prefix, and
  the list of session keys in PlayerPrefs) is compiled by Gradle into every product's APK: Android only, no define
  constraint. `AndroidKeystorePlugin` calls it through JNI with the app's context (`AndroidApplication.currentContext`),
  and each call answers with one string: `+` done, `=` and the value read, `-` nothing kept, `!` and why it was
  refused; a reply of any other shape is refused without its text. `ProductPlugins.EveryProduct` stops a build whose
  import settings would leave it out, and the build record fails an APK whose dex lacks its class (`keystorePlugin`,
  `CLI.BuildRecord.CheckKeystorePlugin`), such as a minified build that stripped it. Outside an Android player
  `AndroidKeystore` refuses every call, and `CoreRuntime` picks it only on Android (`CoreRuntime.KeychainFor`).
- **The privacy manifest.** Reading NSUserDefaults is one of the APIs Apple wants a reason for, in the manifest of the
  binary that calls it. The plug-in is compiled into UnityFramework, whose manifest from Unity 6000.6 declares only file
  timestamps (Unity's own UserDefaults reason, CA92.1, is in `UnityRuntime.framework`'s manifest, which does not cover
  UnityFramework's code). So `Plugins/iOS/CompanionKeychain.xcprivacy` declares UserDefaults with CA92.1 (the app's own
  defaults), with no tracking and no data collected; it is iOS only with no define constraint, like the plug-in, and
  Unity merges it into `UnityFramework/PrivacyInfo.xcprivacy`. `ProductPlugins.EveryProduct` stops a build when its
  import settings are wrong, and `tools/check-isolation.py` fails an iOS build whose
  `UnityFramework/PrivacyInfo.xcprivacy` lacks UserDefaults with CA92.1.
- **Not done.** macOS keeps PlayerPrefs (a plist in `~/Library/Preferences`). Backups made before this change still
  hold the token in their PlayerPrefs, and a session the Keychain or the Keystore refused stays there until a later
  start moves it. An Android key the Keystore refuses at every call is not replaced: the sessions then stay in
  PlayerPrefs, with a warning each run, until the app is reinstalled.

**Tests.** `KeychainSignInStoreTests` (the store, the moves at start, refusals and sign-out over a `MemoryKeychain`; a
new install's delete, mark and move, in that order, and a reinstall signing out; a refused sign-out never reading the
token back; starting twice in a run; `DeviceSignIn` and `PortalSignIn` keeping their tokens there; `CachedKeychain`;
`IosKeychain` outside an iPhone; the OSStatus words) and `CompanionAccountKeychainTests` (an app's account with a
keychain set; installing core again) in EditMode. `AndroidKeystoreTests` cover Android in EditMode, over a stand-in
for the Java plug-in that answers as it does: the store each platform gets, the move at the first start and once only,
refused moves, renewals, reads and deletes falling back with a warning and no token in the log, a Portal sign-in's
tokens, the plug-in's replies, and the Java source declaring the methods core calls. The builder's
`ProductPluginTests` check the plug-ins' and the manifest's import settings and the APK's dex check, and
`tools/test_check_isolation.py` the manifest check. The Keychain itself is checked on an iPhone only, the Keystore on an
Android device only, and the merged manifest in an iOS build's Xcode project.

## Third-party code

| Code | Where | Licence |
| --- | --- | --- |
| Project Nayuki's QR Code generator, ported from its TypeScript version (as Companion-Scan vendors it in `src/third-party/qrcodegen/`) | `Runtime/Shared/Qr/QrCode.cs` (the notice is in its header) | MIT |

The repository's list is `THIRD_PARTY_NOTICES.md` at its root. The port keeps byte mode, all four levels, versions 1 to
40, the masks and the format and version bits, and is checked bit for bit against matrices the TypeScript makes
(`Tests/Fixtures~/qr-golden/SOURCE.md` says how they were made).
