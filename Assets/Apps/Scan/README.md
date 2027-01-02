# Scan app

Companion Scan: capture a room and send it to the Scan server. This folder holds only what the Scan app uses: its scene,
its addresses and its UI. The capture and the detection are in `com.companionintelligence.capture` and
`com.companionintelligence.perception`.

On a device the app is **Scan Unity**, and the macOS build, which only shows sessions, is **Scan Sessions**; their icons
are the Scan room icon with a UNITY or VIEW badge. Companion-Scan's README, "Builds", lists every Scan app.

| Path | What |
| --- | --- |
| `Scripts/ScanApp.cs` | The app: reads the build's server address, asks for the room's scene permission, then adds the scene managers to the rig (planes and raycasts; on Quest also Space Setup's bounding boxes and room mesh; on an iPhone or iPad with LiDAR, ARKit's room mesh, built only while a scan records), the capture (`ScanCapture`), tagging and pins (`DetectionPinner`), the scene recorder, the Companion Account (core's `CompanionAccount`, whose token goes with each Scan-server request), and a panel (Start scan or Stop scan, Add tag, Detect, Space Setup, Settings, Withdraw), every button with an icon: above a hand on headsets, in front on the desktop, and docked to the screen on phones and tablets (`ScanPhoneDock`: Start or Stop, Add tag, Detect and Settings in a bar along the lower edge, the scan's state in a chip at the top that opens the Status page, the other pages full screen while open; Withdraw is on Settings, and there is no Space Setup) |
| `Scripts/ScanStatusView.cs` | The panel's main page: a state badge (READY, CONNECTING, WAITING, REC 01:23, SAVING, SAVED, CHANGES WAIT, NOT UPDATED, NOT FINALIZED, NOT SAVED, NO PHOTOS (a scan that ended without one), NO AR (a phone without AR tracking, where no scan starts), WITHDRAWING, OFFLINE) and a row for the server, keyframes, tagging, the room and the scan's upload, each with its icon in the colour of its state |
| `Scripts/ScanApp.Place.cs` | The Place page (G20 and G30 of the Scan parity review, 2026-12-06): the Scan server's Places (`GET /projects`) to send the scans to, and where the last scan uploaded from this device is on Earth (`GET /worlds/:slug/scans/:scanId/geo-pose`), with the map editor's address (`Scripts/ScanGeoText.cs` words the pose). Opened from Settings on headsets, from the Status page on a phone or tablet |
| `Scripts/ScanPlaceMemory.cs` | The Place chosen for each Scan server, kept on the device (`Companion.Scan.Places` in PlayerPrefs, never sent): its id and name |
| `Scripts/ScanFeedback.cs` | The scan's cues (`ScanCues`: started, stopped, keyframe sent or failed, objects found, uploaded, finalize failed, server lost or back) as sounds and controller pulses |
| `Scripts/ScanConsent.cs` | The yes to sending camera frames and the room's layout, asked before the first scan and kept per server as the web client keeps it (`src/capture/keyframe-consent.ts`). Version 4 of the words is each device's own: a phone is asked about where the phone was, the flat surfaces it finds, no depth images and its device details (battery and temperature); an iPhone or iPad with LiDAR also about the depth images that go with its photos and the room mesh its LiDAR scanner builds, decided from what ARKit says it measures (`ArSensing`); a Quest 3 about Space Setup, its room mesh and the depth images that go with each keyframe; an Aura about the flat surfaces it finds and its depth images. `Tests/Editor/ScanConsentTests.cs` holds each device's words to the `CaptureProfile` flags the capture, the app and `DeviceStatus` act on (`UploadsKeyframes`, `Pose`, `ScenePermissions`, `RoomMesh`, `EnvironmentDepth`, `SendsArDepth`, `ThermalState`). On `/detect` the words also say that photos go to the detection service, and a scan's extras record the version as `4+detect`. A yes to an older version is asked again (version 3 did not name an iPhone's temperature) |
| `Scripts/SessionViewer.cs` | The macOS build: the Scan server's sessions and four keyframes of the selected one |
| `Editor/ScanSceneBuilder.cs` | Writes `Scenes/Scan.unity`, `Settings/ScanEndpoints.asset` and `build-scenes.txt` (menu Companion > Scan, or `-executeMethod Companion.Apps.Scan.Editor.ScanSceneBuilder.Build`) |
| `build-scenes.txt` | The scenes `Companion.Build.CLI` builds for `-product scan` |

The app's assemblies, and the capture and perception runtimes, compile only in the Editor and in Scan player builds
(`defineConstraints`: `COMPANION_PRODUCT_SCAN || UNITY_EDITOR`), so the camera code and its permissions stay out of the
Avatar and Compass builds. A second product that needs them adds its own define to those constraints.

## Servers

No server address is committed, since this repository is public: `Settings/ScanEndpoints.asset` leaves both empty.
Companion Core's `ServiceEndpoints` resolves each address as PlayerPrefs, then the environment, then the asset, and
release builds refuse plain HTTP.

| Service | Address | Override |
| --- | --- | --- |
| Scan server (`/sessions`) | none committed | `Companion.Url.ScanServer`, `COMPANION_SCAN_SERVER_URL` |
| Detection (`POST /detect`) | none committed | `Companion.Url.Detection`, `COMPANION_DETECTION_URL` |

**Tailscale.** An address under `*.ts.net` is a name on a Tailscale network: a phone or headset reaches it only while
the Tailscale app on it is connected to that tailnet (on an iPhone, with Tailscale's VPN switched on). Without it the
server row says "not reachable" and the badge OFFLINE; once Tailscale connects, the next health check (every 10 s while
idle) finds the server.

Tokens are never in an asset: `Companion.Token.ScanServer` / `COMPANION_SCAN_SERVER_TOKEN` and
`Companion.Token.Detection` / `COMPANION_DETECTION_TOKEN`, sent as `Authorization: Bearer` when set. Sign-in is off on
the team's Scan server, and the detection service runs without a token. The configured Scan-server token goes only to
a typed or built-in Scan server. The Companion Account's token (a CI Portal sign-in, below) goes only to the Scan server
the account lists for it, never to a typed or built-in one (`ScanAccountServerTests`).

**The configured Scan-server token is a pasted session token.** The Scan server has no token of its own for
`Companion.Token.ScanServer` (or `COMPANION_SCAN_SERVER_TOKEN`): besides a CI Portal sign-in addressed to its device
(below), the bearer it takes is a session token of an allowlisted account, the one its own device sign-in hands out,
which is what a Companion Account here got with a code until 2026-12-05. The setting is for a run that does not sign in
with a code (the Editor, the macOS app, an automated test), or a Scan server the Companion Account does not list: it
goes to the typed or built-in server whatever the account's state. To get one without the app, run the device grant
from a terminal with Scan's client id: `POST /authenticate/device/code` with `client_id=companion-unity-scan`, approve its
`verification_uri_complete` in a browser signed in with an allowlisted account, then `POST /authenticate/device/token`
with `grant_type=urn:ietf:params:oauth:grant-type:device_code`, the `device_code` and the same `client_id`, no faster
than every 5 seconds, until the answer carries `access_token`. Paste that. It lasts seven days and outlives a server
restart (the server keeps the key that signs it). It stops working sooner when that key changes (`.session-secret`
deleted or `SESSION_SECRET` changed, which ends every session) or when its account leaves
`PORTAL_OIDC_ALLOWED_EMAILS`, and the app then gets 401s as for any ended sign-in. One token alone cannot be revoked:
the server has no device keys, and whether to build them is the owners' decision (Companion-Scan's README, "A pasted
session token"; review of the iOS clients, 2026-12-02, C-07).

**Setting the Scan server.** On Quest 3 and XREAL Aura, choose **Settings → Scan server → Edit**.
On a phone choose **Settings → Type address**. The app stores the address in PlayerPrefs. Test builds
on Android, iOS and macOS can use `-scanServerUrl` (below). For the Editor, or a macOS app built without it (it has no
Settings page): `COMPANION_SCAN_SERVER_URL` in the environment. Signed in to a Companion Account, the server the account
lists comes first, and the address set here is the fallback (Companion Account, below). Until one is set, a device that
sends keyframes reads OFFLINE, and Start says where to set one, or to sign in, instead of asking consent.

**Setting the detection service.** On Quest 3 and XREAL Aura, select **Use external** beside **Object tags**,
then **Edit** beside **Detector**. On a phone, switch Tagging to `/detect` and select **Detection address**.
The app stores the address in PlayerPrefs. **Clear** removes it. In the Editor, also
`COMPANION_DETECTION_URL`. No build flag sets it. With none, Settings and the status row say that `/detect` has no
address, and a scan runs without tags. Tagging changes only while no scan runs, and each launch starts on `/infer`. On
`/detect` the photos go to the detection service too, so Start asks for consent every time, in words that say so, and
the page names the service under the Scan server; the scan's extras record the yes as version `4+detect`.

**A test build's server.** `Companion.Build.CLI.Build ... -scanServerUrl https://<host>:<port>` (or the builder's
environment variable `COMPANION_BUILD_SCAN_SERVER_URL`) writes the address into the player's streaming assets (the
APK's, the iOS Xcode project's or the macOS app's) as
`companion-build.json`; the app reads it at start and uses it in place of the committed asset's value. The order is
PlayerPrefs (what a person types in Settings), then the environment, then the build's address, then the asset. No
committed file changes, a release build still refuses plain http, and the build record names only the scheme and port.
A development build's own plain-http address counts as allow-listed when it is on the local network (a test server on
the same Wi-Fi, or `127.0.0.1` through `adb reverse`); before, the build refused the very address it was made for.

**Wrist settings on XREAL Aura and Quest 3**

Each row shows the setting, its current value and the action to change it. **Info** shows the full
addresses, their source, connection status and pending upload or deletion notices. Long names in
the table are shortened only for display.

| Setting | What to do |
| --- | --- |
| Account | Choose **Sign in** to connect or **Manage** to review an existing sign-in. |
| AI model | Choose a model and select **Use model**. **Back** leaves the previous choice in place. The picker needs a verified account server. |
| Scan server | **Edit** opens the keyboard. **Reset** clears the typed override. While the account supplies a server, both buttons apply to the fallback address only. |
| Object tags | **Use external** switches from the Scan server's vision model (`/infer`) to a separate detector (`/detect`). **Use Scan** switches back. |
| Detector | Only visible for external tags. **Edit** and **Clear** manage the detector address. |

The upload and tag destinations stay locked while scanning. Check the full addresses on the sharing
screen before allowing an upload. The phone keeps its existing **Type address** and **Use build's** controls.

## Companion Account

**XREAL Aura and Quest 3**

1. On your computer, open [Scan device sign-in](https://hub.ci.computer/device?app=scan) and sign in.
2. On the idle headset, select **Sign in** and allow camera access. Look at the QR on your computer.
   For manual sign-in, select **Use code** and enter the headset's eight letters on the computer.
3. Match the letters on both screens, select your Scan server and approve on the computer.
4. Check the destination in **Settings** before starting the scan. A typed or built-in server can be the fallback
   when your account server is unreachable.

`ScanApp.PortalPair.cs` starts the reader only on request. It reads tickets locally and links the pending device code
to the browser. The Portal still requires approval. The reader is unavailable during capture or saving, on other
Portal origins and on builds without camera support. Manual sign-in remains available. Select **Use code** to
continue manually, **New code** to replace the code or **Cancel** to leave sign-in.

**Device grant**

The Account control in Settings opens core's sign-in page, "Sign in to Companion" (`AccountPage`; the core package's README
has the details): in the hand panel on headsets, full screen on phones. Since 2026-12-05 it signs in to the CI Portal, as
Compass and Avatar do, with Scan's own client id `companion-unity-scan` (LOGIN-01): the device grant of RFC 8628, through
core's `PortalSignIn`, asks for a code (`POST /api/auth/device/code`) and polls for the tokens
(`POST /api/auth/device/token`). The page shows the code grouped `XXXX-XXXX` in large letters, the Portal's address
and the time left. Phones and tablets also show a QR with the Portal's approval address and the code
(`verification_uri_complete`). On the Portal's page the person
approves the code and picks the Scan server the sign-in is for. The polls then bring an access token of about an hour,
addressed to that server's device (`urn:ci:device:<id>` in its `aud`), and a refresh token that renews it before it runs
out; the page shows the account and Sign out. Cancel stops it and goes back to Settings; New code asks for another; Sign
out forgets both tokens. It does not yet revoke them at the Portal (`POST /api/auth/oauth2/revoke`): core's sign-out
sends nothing, and the change is proposed for core. Settings shows the account's state in a line
(`ScanAccountPageTests`). The Portal is `Companion.Url.Portal` or `COMPANION_PORTAL_URL`, else `https://hub.ci.computer`;
Scan's Settings have no field for it.

Until 2026-12-05 the page signed in to the Scan server's own device grant (`/authenticate/device/*`). A token kept from
that sign-in is no longer sent anywhere: a person signed in before signs in once more, on the Portal.

On a phone or tablet the code is approved on the device itself: while a code shows, the page has "Open sign-in page"
in Sign out's place, and says "Tap Open sign-in page to approve on this device, then come back here. Or open this
address on another device and enter the code". The button opens the Portal's address with the code in it
(`verification_uri_complete`) in the device's browser: on iOS that is Safari unless the person chose another default
browser. The page keeps polling, a poll missed while the browser had the screen is tried again, and the person comes
back to the account signed in (review of the iOS clients, 2026-12-02, U-06; `AccountPageTests`, core package, and
`ScanPanelPhoneTouchTests`). The label is the sign-in contract's, on iOS and Android alike; it was "Open in Safari" on
iOS and "Open link" on Android until 2026-12-05. In the page's third column it takes two lines on a phone held upright,
its words whole. The page has no Copy code button yet: that, and a row of its own for the open button, are core's page,
and the change is proposed for core (part 1 of the proposals patch).

- **Which Scan server:** signed in, Scan asks the Portal for the person's Scan servers
  (`GET /api/users/me/apps?slug=ci-web-xr-scan&include=self-hosted`, with the access token; `ScanServerFinder`) and
  takes the entry whose `resource` is the token's `urn:ci:device:<id>`: the Scan app on a Hub, or a Scan server the person
  runs and registered on the Portal. Of two entries for that device, the one reached from anywhere (`reach: public`)
  comes before one on the person's tailnet. Its `url` is where the scans go, under the same transport policy as a typed
  address: https, or plain http to an allowed local host in a development build. An entry whose `reach` is
  `this-machine` answers only on the computer it runs on, so it is not used. A 401 from the Portal gets one renewal and
  one retry. The look-up runs once for each sign-in (at the start for one kept from an earlier run), not at a renewal
  once the server is found, and the device log never names the server's host (`ScanServerFinderTests`;
  `ScanAccountServerTests`, `ScanAccountPageTests`).
- **The first address that answers** (since 2026-12-06; until then the best-ranked was used unasked): before Scan
  switches to the account's server it asks each address listed for the device, best first, who the sign-in is
  (`GET {url}/authenticate/whoami` with the token, 8 s each), as the shells do, and uses the first that answers. Any
  answer of the server's own counts: who the token is, 401 (Settings: "It does not take this sign-in yet, and may need
  an update."), 403 ("It does not let this account in.") or 404, a server with sign-in off ("It has sign-in off."). An
  address the transport policy refuses here is never asked. When none answers, the typed or built-in address stays in
  use and the look-up is asked again in the background as one the Portal gave no answer to. When an address sent an
  HTTP status instead (since 2026-12-06), Settings names it: "Your Scan server (<name>) answered HTTP 500 from here
  instead of checking your sign-in.", or for a 502 to 504, most often a proxy's, "... the server is off, or the proxy in
  front of it cannot reach it." When none sent any and the only address was on the person's tailnet, Settings says
  "this device is not on your tailnet, or the server is off". Start then scans to the typed or built-in address at once
  rather than ask again: off the tailnet, each Start would wait out the 8 s.
  With no such address, Start asks again and waits, as after a Portal that did not answer (`ScanServerFinderTests`,
  `ScanAccountServerTests`).
- **The person's Memory:** with the same token, Scan asks the Portal for `slug=ci-memory` too, ranked the same way, and
  Settings says "Memory: <name>" under the Companion Account's line, as the shells do. A device app's sign-in lists only
  the device it is addressed to, so with none there Settings says "No Memory on <device>." rather than that the account
  has none; a Memory that answers only on its own computer is named as one this device cannot reach. Nothing is said
  while signed out or when the Portal gave no list. The Account page is core's, so the line is in Settings, where Scan
  shows its own status, and core needs no change for it (`ScanServerFinderTests`, `ScanAccountServerTests`).
- **A look-up that finds none is asked again** (until 2026-12-05 it was not, for the rest of the run). When the Portal
  gave no answer (no network, no token to ask with because its renewal failed, a timeout, 408, 429, 5xx, or a page that
  is not JSON, such as a Wi-Fi network's sign-in page), the next look-up is 5 s later, then twice as long each time, up to
  5 minutes, and Settings adds "Scan asks the CI Portal again by itself". When the Portal answered with none to use
  (none listed, not the one picked, `this-machine`, an address this device may not use), the next is 5 minutes later.
  Sooner in three cases:
  - a renewal or a new sign-in for the same server, which changes the token: an app started offline finds its server
    once the account renews the token;
  - the app coming back to the front: a server set up meanwhile is found;
  - Start, after a look-up that got no answer and ended 5 s or more before.

  With no token to ask with, Settings gives the renewal's own words ("Couldn't reach the CI Portal to renew your
  sign-in…"), not "Not signed in" (`ScanAccountServerTests`, `ScanServerFinderTests`).
- **The typed address is the fallback:** when the account gives no server (signed out, no server picked, none listed,
  or none usable here), Settings says why and the address typed in Settings, the environment's or the build's is used.
  One typed while the account gives the server is kept for then, and Settings says so; "Use build's" then says the
  typed address is cleared and the build's is the fallback (`ScanAccountServerTests`).
- **Start waits for the look-up:** while the account's server is being looked up, Start says "finding your Scan server
  through your Companion Account: press Start again in a moment" and starts nothing, so a scan does not go to the typed
  address the person did not pick on the Portal (until 2026-12-05 it did, to the end of the scan). With an address to
  fall back to, it waits 10 s at most: after that a Start goes to the fallback, and a server found later is used from
  the next scan on. Signed in to an account that gives no server, with no address to fall back to, Start says the
  account gives none and that Settings says why, not "sign in" (`ScanAccountServerTests`).
- **A change of server waits for the scan:** a scan keeps the server it started with, so its session, keyframes and
  finalize go to one server. A sign-in made during a scan points the next one at the account's server, and Settings
  says so meanwhile (`ScanAccountServerTests`).
- **Where the token goes:** as `Authorization: Bearer` on every request to the Scan server the account lists, while the
  sign-in is still addressed to its device: sessions, keyframes, finalize, the scan upload, `/infer`, and deletes. It is
  read at each request, so a renewal for the same account reaches its next keyframe. Never to a typed or built-in
  server, which gets the configured token or none; not to `/health`, which is open; never to the detection service.
  The macOS viewer (the session list and keyframe images) reads the typed or built-in server only
  (`ScanAccountServerTests`).
- **Held uploads.** What is left to send of a scan waits for what the scan was made with. For one made with a Companion
  Account, sign back in to that account and choose the same Scan server: a different person on the same server cannot
  resume it. One made with a typed or built-in server belongs to that address and its configured token, whoever is
  signed in. One kept by an older app without an account record is never sent with an account, because signing in
  cannot establish who took those photos: it goes to its own server while that one is typed or built in and in use.
  While scans are held, the panel says how many under its latest message, and Settings (Info on a headset's Settings)
  say what sends them, without naming an account, a server or a session. **Delete held** there deletes them from the
  device in two presses, which makes room when eight waiting scans keep a new one from starting. What a Scan server
  already has of them stays there, and their own sign-in can still withdraw it. A held scan is given up after 90 days,
  but not while a Companion Account is signed in and its Scan server is not found yet: it may be that account's own.
  While the Portal does not say where the account's Scan server is, a scan left by an earlier run waits in the same way:
  it counts as held, and Withdraw cannot delete it until the server is found
  (`ScanQueueOwner`, `ScanCapture.DeleteHeldScans`; `ScanKeptDataTests`, `ScanAccountServerTests`).
- **The Scan server has to take CI Portal sign-ins:** the server checks the token itself (its signature, issuer and
  audience, the client, a verified email, and its allowlist), and one not set up for them refuses it with 401 (the Scan
  parity round's sign-in contract, LOGIN-02, in Companion-Scan). Its own code sign-in and sessions keep working, for the
  pasted token above.
- **A 401:** signed out, a Scan-server request that comes back 401 opens the sign-in page in place of the plain error
  (the Portal always signs in: there is no status route to ask first). Signed in, a 401 from the account's server
  renews the sign-in once and the next request carries the new token; refused again, the panel says the server does
  not take this sign-in, and nothing more is renewed, since each try would spend a refresh token. Each result says which
  token its request carried (its stamp, `ApiResult.TokenStamp`, never the token): a 401 for a request sent before the
  renewal (a keyframe or an `/infer` answered after it) is no refusal of the renewed token, and does nothing. A renewed
  token refused when it has run out, or has a minute or less left (its renewals in the background failed meanwhile), is
  renewed again rather than taken for a refusal of the sign-in. Until 2026-12-05 both said the server does not take the
  sign-in (`ScanAccountServerTests`; `ScanServerTokenTests`, capture package). A refresh token the
  Portal no longer takes (signed out there, or the server no longer the person's) ends the sign-in, and the sign-in page
  opens. A 401 from a typed or built-in server, which never gets the account's token, opens nothing: the panel says the
  sign-in goes only to the account's server (`ScanAccountPageTests`, `ScanAccountServerTests`). A large upload refused
  that way is cut off before the 401 arrives, so a keyframe or scan upload that gets no answer twice asks
  `/authenticate/status`, then whoami: a 401 or 403 there ends the upload and is handled the same way, with no third
  attempt (`ScanServerTokenTests`, capture package).
- **A 401 while a scan records:** the scan goes on. The refused keyframe is kept on the device, and so is each one after
  it, without a try and with no pause (`ScanCapture.HeldForSignIn`): before, each keyframe was tried with the refused
  token, asked for the sign-in again, and paused capture for 10 s. On a phone the sign-in page would cover the view being
  scanned, so the chip says "Sign in at Stop" with the keyframes waiting, the message under it says the frames wait on
  the phone, and the page opens at Stop; signing in meanwhile (Settings > Companion Account) ends the ask. A headset
  opens the page at once, beside the view. Once the token changes (looked at every 0.5 s) the next keyframe goes up and
  the kept ones follow between later keyframes; at Stop they go up before the finalize, or the finalize waits for the
  sign-in with them. The scan's model, built and uploaded at Stop, is refused too while the sign-in waits: it stays on the
  device, and once signed in the app sends it and then finalizes the scan (`ScanCaptureQueueTests` and
  `ScanCaptureModelTests`, capture package, and `ScanPanelPhoneTouchTests`, `ScanAccountPageTests`).
- **An http address from the Portal:** the page shows no code, and says the address is not https
  (`DeviceSignInProblem.InsecureAddress`): an http address would carry the sign-in in the clear (review of the iOS
  clients, 2026-12-02, C-02; `DeviceSignInTests` and `AccountPageTests`, core package).
- **Kept per Portal:** the tokens are kept for this app and the Portal's origin (in the Keychain on an iPhone, sealed
  with an Android Keystore key on Quest, PICO, the Aura and Android phones, in PlayerPrefs on a Mac; see the core
  package's README). A kept sign-in needs no check at the start: its access token is renewed when less than a minute
  of it is left, and its Scan server is looked up at once (`ScanAccountPageTests`).
  An address typed in Settings changes the Scan server only: the sign-in stays as it is.
- **Scans that wait for a sign-in:** the finalize of a scan an earlier run left unfinalized is sent again at each
  launch, and a 401 or 403 uses up none of its tries. A sign-in made here (a code approved) sends it again at once
  (`ScanCapture.RetryPendingNow`), not at the next launch, and with it the keyframes and models a 401 or 403 left waiting on the
  device, and the deletes of a withdrawal the server refused for want of a sign-in. A kept sign-in at the start is no
  such sign-in, since the launch's retry carried its token, and neither is a typed address: the capture's client for a
  new server retries that server's scans by itself (`ScanApp.SignInWatch`; `ScanSignInRetryTests`, and
  `ScanAccountPageTests` in PlayMode).

Compass and Avatar sign in to the same Portal with their own client ids (`companion-unity-compass`,
`companion-unity-avatar`), and their tokens go to their own servers, never to Scan's.

## The headset wrist panel

The Unity panel starts above the left hand by default. It measures 30 × 31.2 cm on headsets with both hand rays.
The extra height extends upward. The lower edge stays 2 cm above the grip and the centre 3 cm beyond the hand
(`ScanApp.PanelLift` and `PanelOutward`). The Settings controls keep 12 mm gaps even with an external detector.
Quest 3 keeps **Space Setup** and **Withdraw** on the main panel. **Ask** and **AI model** appear when
your account supplies a verified Scan server. The PICO 4 Pro and Steam Frame profiles capture poses
locally. Their menus keep the hand switch without offering camera-based Ask, model or floor sync
controls. See `ScanWristColumnTests`, `ScanAskAccountTests` and `CaptureProfile.ForDeviceId`.

| Input | Does |
| --- | --- |
| A controller's grip (the "hand trigger" on the inside of the handle) | Shows the panel above that hand; on the same hand again, hides it; from the other hand, takes it over |
| The left controller's menu button | The same as the left grip |
| Tracked hands: palm up towards the face, then pinch | Meta's in-app menu gesture, on the non-dominant hand: shows or hides the panel there |
| A fingertip of the other hand, or the other controller's tip, touching a button | Presses it, as on a touch screen: push through the button's face and back |
| The trigger, or a pinch, with the other hand's ray | Presses a button; while that hand's fingertip is within 10 cm of a panel its ray stands down |

**Move the menu.** Select **Right hand** or **Left hand** in the header on Main, Settings or Help.
The menu releases its room lock and remembers that wrist. On XREAL, if the main menu disappears when you lower the
wrist, open your other hand, pinch for a second, then release to bring the menu to it.

**Anchor the menu.** Touch the anchor at the top right, or point and pinch or pull the trigger. A mint
button with a check means the menu stays at that position and angle in the room, even when you lower
your hands or open a different page. Either hand can press it. Select the anchor again to return to
the hand it followed. If tracking has dropped, the menu waits in front until that hand returns.
A controller grip or the Quest menu gesture recalls an anchored menu to the hand that requested it.
The lock lasts for this session and does not set a scan alignment point.

While following a hand, the panel holds still while a ray is on it or the other hand reaches for it. The hand holding the panel cannot touch
it (its fingertip sits just below the bottom row). When its hand is not tracked the panel waits out of sight and comes
back with it. Selecting a pin (by ray or by touching its card) shows the panel again if it was hidden. Every press
clicks and pulses the pressing controller; showing and hiding have their own sounds.

**Align a Quest 3 or XREAL walk.** While recording, open **Sync** in the top action row on Quest
or between **Add tag** and **Detect** on XREAL.
Raise the hand holding the menu. With the other hand or a tracked controller, point away from the menu at
a recognizable spot on a measured floor, such as a tile corner. Pinch or pull the trigger when you see
a mint ring. Release, then repeat at a second spot at least 60 cm away on the same floor. An amber
ring means the points are too close. Check the arrow from the first point toward the second.

- Choose **Undo** to replace the last mark, **Retake** to clear both, or **Done** to return to the walk.
- **Stop** saves the walk. Only a complete pair in the current tracking frame can align it. If tracking resets,
  measure the floor again and mark both points before stopping.
- On another device, mark the same two spots in the same order. Verify alignment in the editor.

`Tests/PlayMode/ScanFloorSyncTests.cs` exercises the Unity wrist and input paths with a synthetic measured
floor and checks both points in the GLB upload metadata sent to a local test server after **Stop**.
Hardware checks still need a headset reporting a classified floor with a valid boundary.

**Hands.** While a hand is tracked, its outline is drawn over everything, panels included (core's `HandOutline`, from XR
Hands' joints): a finger reaching for a button stays visible in front of it. A hand holding a controller shows a small
ring at the controller's touch point instead.

**Pages.** The anchor is an icon-only toggle. Page actions pair icons with labels. A tag's type has its own
icon on its chip, title and pin. Buttons
are 30 mm tall (26 mm for the tag pages' rows and chips), 12 mm apart, in a grid along the bottom of the panel, with a
way back in the bottom-left corner. The bottom row, which holds the page's main action (Start scan, Allow, Done), is
33 mm tall: Meta's 60 dp for a headset's primary controls where the hand panel is read, 55 cm away (1 dp is 1 mm seen
from a metre). On a phone the buttons are 52 dp and the tag pages' rows 48 dp, Android's touch target; the dock's chip
is 36 dp with a 48 dp hit area (G5 of the Scan parity review, 2026-12-04):

| Page | Buttons, bottom row first |
| --- | --- |
| Main | Start scan / Stop scan, Add tag (Scan Portal QR on supported headsets while idle and signed out), Detect; Settings, Space Setup, Withdraw (Settings and Withdraw at the row's two ends, an empty place between them where there is no Space Setup) |
| Consent | Allow, Not now |
| Settings | Back, Type address, Use build's; Tagging: /infer or /detect (on /detect with Detection address and Clear beside it); Companion Account and, on headsets, Place. Delete held while scans are held (Held uploads, above): on a headset on Settings' Info page. Use build's and Clear ask first when they would remove a typed address: a second press within four seconds removes it |
| Settings on a headset that sends nothing (PICO 4 Pro, Steam Frame) | Back, Delete latest, Delete all; Account, Place, Licences. The page says how many scans the headset keeps and from when, also after a restart. Both deletes take a second press |
| Licences | Back. The notices of the code and content by others in the app. Opened from Help on a phone, from Settings' Info page on Quest and the Aura, and from Settings on the other headsets |
| Companion Account | Cancel (Back when nothing is under way), New code, Sign out. While a code shows, supported headsets offer Scan Portal QR and phones and tablets offer Open sign-in page |
| Tag (the tag's sheet) | Done, Move (on headsets), Confirm, Delete; above them a row per field: Type, Name, Colour, Size, Memory's other fields and the person's own once they have a value, and + Add field (More fields when they need another page) |
| Tag: type (all the groups) | Back, Other; the groups (Architecture, Furniture, Decor, Devices, Appliances, Stuff), above them the tag's own type and the vision model's, to keep with one tap. The type row opens the tag's own group (next row) instead, and its Back comes here; a type in no group opens here |
| Tag: a type's group | Back (to the groups), (‹, ›,) Other; the group's types as chips with their icons (`TagGroups.Choices`), the tag's type lit and on the page shown, four across, or three where four would break one of the group's words in two (on a phone held upright, "nightstand" would be); a type of two words may take two lines |
| Tag: a field | Back, Clear (Remove for an own field), Type, Done; above them the field's editor (see below) |
| Tag: add a field | Back, (‹, ›,) Own field; the person's own fields this device remembers, then Memory's not yet set |
| Tag: a new field | Back; Text, Number, Whole number, Date, Yes / no |
| Floor sync (XREAL, recording) | Back or Done, Undo, Retake, Stop |
| Placing | Cancel |
| Moving (headsets) | Back: the tag stays where it was. The ray drags the tag's pin; the trigger or a pinch puts it there |
| Place | Back (to Settings, or a phone's Status page), No Place, More (the next Places); above them a row per Place, two at a time, the chosen one ticked |
| Help | On a headset, open Help from Main or Settings. Use Previous and Next to switch topics. Done returns to the page you came from. On phones, open Help from Settings or Status and use Back to return. |

Help opens at **Menu** from the idle wrist, **Scanning** while recording and **Sign in** from Settings.
Use Previous and Next to browse all four pages without affecting a scan. **Menu** shows whether the panel is anchored and how to place it.
**Sign in** covers the Portal QR on supported headsets and entering a code by hand. **Scanning** covers
sharing, room coverage and saving. **Tags & data** covers moving pins, automatic tagging and withdrawal.
The PICO 4 Pro instructions cover the local recording and its tags, which go on the floor. Phone Help covers sign-in, scanning
and touch controls, including holding a pin to move it.

**Moving a tag with a ray** (G21, since 2026-12-06). A finger holds a phone's pin to move it (`DetectionPinner.holdToMove`);
a headset's ray cannot hold one, so on Quest and the Aura the tag's sheet has Move. It arms the ray: the tag's pin
follows the point where the ray meets the room (the scene probe: the AR runtime's planes and mesh, colliders, the
floor), and the trigger or a pinch puts the tag there through the tag book's Move, as a finger's drop does, with the hit's
normal; a ray on the panel neither aims nor drops. Another tag's card does not stop the ray, so a drop on it is a drop
on the room behind it; the trigger is the UI's press too, so the card gets that press, and its click when the trigger
is let go would open that tag's sheet: no card opens a sheet until the dropping trigger is let go. Back, a grip or the
left menu button (the panel stays shown), and any other page leave the tag where it was. Tags move while a scan
records, as on a phone (`ScanPanelQuestInputTests`).

**Place** (G20 and G30, since 2026-12-06). The page lists the Scan server's Places (`GET /projects`, the list the web
scanner's Place picker shows) and keeps the one chosen for that server on the device. A scan takes it at Start and
names it in its sidecar and its glTF scene's extras (`projectId`, the Scan contract's field; null for no Place), so the
server files the uploaded scan in that Place's world (`project-<id>`, made safe as the server's `safeSlug` does; no
Place, or one the server no longer knows, is the `default` world). A Place chosen while a scan records is for the next
scan. The page also shows where the last scan uploaded from this device is on Earth, from the map editor's route
`GET /worlds/:slug/scans/:scanId/geo-pose` (the scan named by its uploaded file name): latitude and longitude, its
heading from true north as the route gives it, and its accuracy, or "not placed on the map yet", with the map editor's
address (`/editor?world=<slug>`). The phone's location is not sent with a scan: only Compass uses location, and the
consent's words do not name it. A PICO 4 Pro sends no scans, so its page says that, offers no Place and asks the
server nothing, and its scans name no Place (`ScanPlacePageTests`, `ScanPanelPhoneTouchTests`).

Start and Allow are filled in the accent colour, Stop in red; Withdraw and Delete have red icons and labels. On the
Aura, light inks on darker fills, since the glasses draw black as nothing, are proposed for core's additive theme (G1,
part 1 of the proposals patch).
Withdraw takes two presses: the first turns it red and makes it read "Confirm withdraw" for 4 seconds, with a line
under the rows (on a phone, on Settings) saying it deletes what this device sent for this scan from the Scan server; a
second press within them withdraws, and any other button, page, panel move, a change of Scan server or the time running
out puts it back; a second press that would delete another scan than the line named asks again
(`ScanApp.OnWithdraw`; `ScanNoticeTests`). With no scan made since the app started, Withdraw is for the newest scan an
earlier run left, and that line says when it began (`ScanCapture.WithdrawsEarlierScan`). Until 2026-12-05 one press on the headsets' main page withdrew. Every
page's text is the panel's body size (9 mm on the hand panel): the consent page and the tag pages were a size
smaller until 2026-12-05 (`ScanConsentPageTests`).

**The tag sheet** (`ScanApp.TagSheet.cs`) is a tag's fields as rows to tap, built for a hand panel and for a phone held
up to the room: on a phone it is a sheet along the screen's lower edge, only as high as the page needs (at most 500 dp),
so the object stays in view above it.
Each row is the field's name on the left and its value on the right, the whole row one target. The type is the tag's
label (what it is: one of a group's types, or Other, which makes it "other" and offers the keyboard to name it). Its
group is not a field: it follows from the type (the vocabulary's `GroupOf`: a chair is Furniture, whether the vision
model or a person said chair), is never kept on the tag or sent with the scan, and is only where the type page finds a
type, so the page opens on the group of the tag's type with that type lit. The name is Memory's
`name` fact, a field of its own, and titles the sheet once given. A value the vision model gave says "· AI" beside its
name, a measurement's "· measured", until a person sets it. Editors avoid the keyboard: − and + in two steps for numbers
in their unit (kg, L, cm; money in its currency), day, month and year steps with Yesterday and Today for dates, chips for
colours (with swatches, up to four, the main one first), materials, condition, how it was acquired and the currency,
and the texts given before on this device for a text. The keyboard is for names, notes and new words. A yes/no field
flips with a tap on its row; a field that can go has a × beside it, which turns into a bin on the first tap and removes
it on the second. A person's own fields (`fields` in the GLB's node extras, the sidecar and `extras.json`) and the texts
they gave are remembered on the device (`Companion.Scan.TagFields` in PlayerPrefs, never sent), and offered on the next
tag, the ones used on that kind of object first.

The main page shows the scan's state at a glance: the badge, then the server (`GET /health` every 10 s while idle, 30 s
while recording, and at once after the address changes; while recording the keyframe uploads speak for the
connection), keyframes sent, waiting on the device for the server, and failed, tagging (asking the vision model,
objects found, the last reply), the room (planes, volumes, meshes) and the scan's upload (building the glTF, uploading,
uploaded as which file, or why not).
On a phone or tablet whose keyframes carry depth (ARCore's, or ARKit's on an iPhone or iPad with LiDAR) a scan starts
with a step: the dock's chip asks the person to move the device slowly from side to side until the AR runtime has
measured depth (`DepthStartStep`, in the capture package), then an arpeggio and a pulse say it has, and the vision
model's first look waits for a picture with depth.
The scan's main events sound and vibrate: a rising chime and a pulse in both hands at start, a soft tick and a faint
pulse per keyframe that lands, a bell when tagging finds new objects, a falling chime at stop, an arpeggio when depth
is measured at the start and when the model is uploaded, and a low double tone with two firm pulses for a failure (a
keyframe upload, the upload, the session's finalize, or the server going away).

The builder renders Quest builds at render scale 1.25 with 4x MSAA (Companion.Build's `BuildMatrix.QuestRender`, set on
the URP asset for the build only): before this the URP mobile asset's 0.8 and no MSAA made everything look soft.

### Check a surface from a second angle

On Quest 3 and XREAL Aura, an amber ring can appear during a walk when a depth reading
differs from the measured room plane. Keep the ring in view. If the area is clear, look
from the suggested side. **Ring obscured** means something appears closer to the sensor.
**Depth missing** means the sensor did not return enough valid readings. A mint ring and
**Depth checked at ring** mean the readings now agree at that spot. This check does not
measure the rest of the wall or repair the 3D model.

While the ring is amber, open **Help → Scanning**. **Retry ring** gives you another
20 seconds on the same spot. **Skip ring** hides that target for 20 seconds.
Either choice keeps the scan running. No pending upload can complete the new check.

The [depth guide](Scripts/ScanDepthGuide.cs) uses depth maps that the server accepted during this walk.
It checks a nearly straight-on view for a consistent 4–12 cm difference over nine central samples.
It can also flag a foreground edge when all five rows of a 5 × 5 patch show three columns
over 12 cm nearer and two adjacent columns within 3 cm of the plane. It suggests the side
that saw the background, subject to known map obstructions. Always check your surroundings.
It then reprojects the original spot using the sensor pose and intrinsics. Confirmation requires at least
12 cm of lateral movement and a 5° change in viewing angle. All 25 samples around the projection must
land inside the measured boundary, avoid openings and agree with the original plane within 3 cm.
Missing depth, an offline queue or a photo alone cannot
confirm a spot. The ring expires after 20 seconds or when the target or tracking changes.
[Replay tests](Tests/Editor/ScanDepthGuideTests.cs) cover walls, floors, ceilings and false confirmations.

### Ask about a selected tag

During a signed-in walk on Quest 3 or XREAL Aura, open a supported tag, choose **Ask AI**,
and check the selected label and number. Choose **Ask Hub** to submit “Which one did I select?”,
type a question or use **Next question**. Changing models keeps the selection. **Back** returns
to the main menu. Opening **Ask** from there starts a room question without a selection.

After the reply, **Inspect** opens the exact tag, lights its pin and suggests a check.
The cue lasts up to 30 seconds from sending the question and disappears if the pin is lost,
moved or no longer matches. Only a person can confirm or edit the tag.

The number counts tags of this type in first-seen order. Two tags can describe the same object.
The client sends a known category, ordinal and temporary random reference with the normal Ask
snapshot. It excludes tag IDs, names, positions and images from these selection fields. The server
must echo the reference, category and ordinal. An older server can still take a room question
through **Ask room**, which clears the selection and lets you review the next question before sending.

Stopping, leaving Ask, losing tracking or changing the selected tag invalidates that reference.
A saved-room question uses the count snapshot taken at Stop. See the editor tests in
`Tests/Editor/ScanAskTests.cs` for two-camera selection, interrupted tracking and late responses.

## What a scan does on Quest 3

1. At start the app asks for `com.oculus.permission.USE_SCENE`, then starts the plane, raycast, bounding box and mesh
   managers, so Meta's providers start with the permission (they check it once). Space Setup's planes, volumes and
   room mesh arrive; each volume (a table, a couch) is listed at once as an object with its measured size. Refused,
   the room stays empty; allowed later in the headset's settings, the managers restart when the app comes back. A
   prompt nobody answers is no refusal: Start asks for it again (below).
2. Start scan asks for consent (version 4), then for the headset camera; the camera manager is restarted after a new
   grant, so frames arrive on the first run.
3. Keyframes go up as before, each with its camera, image and frame timestamps, head pose, lens, tracking state,
   battery and heat. A keyframe goes to `/infer` when none is in flight and 2 s have passed since the last; its objects
   are placed by ray and fused into tracks, with the model's facts (name, colours, materials, size, mass).
   A track whose hit falls inside a Space Setup volume of its kind is adopted onto it: one table is one object.
4. Select a pin to open its sheet: change its type, give it a name, set its colour, size and Memory's other fields or
   fields of the person's own, confirm it (later detections keep that label) or delete it (twice). On a phone or tablet, hold a pin for a second, then drag it, to move its object: the pin
   follows the finger over the room's surfaces and drops where the finger lifts, and a tap still opens the tag. A moved
   tag keeps its place when the vision model sees the object again (its box goes with it), and the move is logged in
   the extras' `edits` with both places. Tags move only while the scan records, as they are added (after Stop the depth
   is off); Space Setup objects do not move. "Add tag" places a tag where a controller or hand ray meets the room. A scan's own tags
   (the vision model's and hand-placed ones) are added only while it records. They can be changed while it records
   and after Stop, until the next Start or a withdrawal: a change after Stop reaches the server by sending the scan
   again, when the person taps Done on the tag (or confirms or deletes it). The scan is built anew from the tag book,
   uploaded as a new copy, the session is finalized naming it, and only then is the earlier copy deleted, so the server
   holds one (a copy that cannot be deleted then is kept in mind while the app runs, and a withdrawal deletes it too).
   If the scan cannot be sent, the change stays on the device and the panel says so: the app sends it by itself, in this
   run or at a later launch, and the next Done sends it too. The badge reads OFFLINE while the server cannot be reached,
   and CHANGES WAIT once it answers, as the scan itself is saved; after a restart the message at the launch says it. A
   change the server will not take (the scan is too large, say) is not sent again by itself: the badge reads NOT UPDATED,
   and the next change goes with it.
   When only the finalize fails, the server holds both copies until a later one lands, with the next change or when the
   app next starts. The earlier copy goes then if the change is less than 10 minutes old and the server has the changed
   copy. Otherwise it stays, as what was done with it on the server since would go with it, or it is the last one there;
   the panel says so. It also stays when a later change was kept for later and given up, as the app then no longer knows
   when this one was made.
   A change made while the scan is being sent again waits and follows it. One made while what waits on the device goes
   first is kept on the device at once, as owed to the server, and goes by itself when it can, also at a later launch if
   the app ends first. So is one on a tag's page whose place the sign-in page takes.
   Outside those times (a withdrawn scan, one kept only on the device, or while the scan is being saved) the panel
   shows the tags but does not change them, and says why. Space Setup objects stay from scan to scan and can be changed
   at any time; a change made while no scan can take it goes into the next scan.
5. Stop waits for the vision model's reply still in flight (at most its 90 s timeout), then builds the scan's GLB and
   sidecar in the web exporter's shape (detections with facts, `scene-planes`, `scene-meshes`, the camera path),
   uploads them with `POST /upload-scan`, then finalizes the session naming that GLB. A copy stays on the headset. If the
   upload fails (the server out of reach, a sign-in), the session is not finalized yet: while the server cannot be
   reached the badge says OFFLINE, and once it answers (also when only the sign-in is missing) NOT FINALIZED. The app
   sends the model by itself and then finalizes the session: while it is idle (less often each time it fails), after a
   sign-in, or at its next launch. The file is named for the device and the time: `quest-scan-<time>.glb` from a Quest 3,
   `android-scan-…`, `aura-scan-…`.
   Withdraw takes two presses within 4 s (the first arms it, and the button then reads Confirm withdraw). It deletes the
   uploaded scan and the session's frames on the server the scan ran on (Settings may point at another one by then), and
   the Space Setup objects forget what the vision model said of them. Until that server confirms the deletes, Settings
   says the withdrawal is not confirmed yet and why, and the app asks again, also after a restart
   (`ScanCapture.WithdrawalStatus`; `ScanWithdrawalTests`). The server is asked only with the sign-in the scan was made
   with: withdrawn after that sign-in ended or changed, the scan is still on the server. The status then says that
   nothing of it is deleted yet, Settings keeps counting it without naming anyone, and the app asks once that account
   is back. After a restart Withdraw also works for a scan an earlier run left: the newest one first, whether the app
   is still to finish it or has finished it, until the next scan records. A server too old to say whether a model made from the
   deleted frames is left is reported in the status line, also when the scan's own delete confirms later. A Withdraw
   also holds what waits on the device for the server Settings name and for the one the withdrawn scan ran on: nothing of
   an earlier scan goes there until scanning is allowed for that server again, at the consent page of a later Start, and
   it is kept meanwhile.
   Pressed while a new scan is still starting (a permission's prompt, or its session opening), Withdraw cancels that
   start only: nothing already saved is deleted, what waits is still sent, and the next Start asks for consent again.
   What an earlier Withdraw holds stays held, also when an Allow released it and no scan has recorded since. Changing the
   server in Settings holds nothing (`ScanConsentTests`, `ScanKeptDataTests`).
6. Space Setup (only while idle: it pauses the app for longer than a scan waits, which would end the scan) runs
   Meta's scene capture; the scene managers restart when the app comes back, so the new layout loads
   (`ScanSpaceSetupTests`).

## What a scan does, per device

| Device | Sends | Keeps on the device | Detection and pins |
| --- | --- | --- | --- |
| Quest 3 | keyframes: the left passthrough camera's image with the head pose, the lens offset and intrinsics, the battery and temperature, and the headset's depth image when it has one; the scan's GLB and sidecar, `quest-scan-<time>.glb` (objects with facts, Space Setup's planes, volumes and room mesh, the camera path) | `extras.json` (frames, objects, planes, consent, edits), a copy of the GLB and sidecar | yes |
| PICO 4 Pro | nothing: no camera frames | `poses.jsonl`, `session.json`, `extras.json` (planes, when a plane subsystem runs) | no |
| XREAL Aura | keyframes: camera 0's image through WebCamTexture with the head pose and intrinsics, the battery and temperature, and Android XR's depth image when the runtime gives one (not yet checked on an Aura); the scan's GLB and sidecar, `aura-scan-<time>.glb` (objects with facts, the planes Android XR finds, the camera path) | `extras.json` (frames, objects, planes, consent, edits), a copy of the GLB and sidecar | yes |
| Android phone or tablet | keyframes: ARCore's image with the camera pose and intrinsics, and the battery and temperature (no depth: ARCore's depth image only places tags on the device, and is not saved or sent); the scan's GLB and sidecar, `android-scan-<time>.glb` (objects with facts, ARCore's planes, the camera path) | `extras.json` (frames, objects, planes, consent, edits), a copy of the GLB and sidecar | yes |
| iPhone | keyframes: ARKit's image with the camera pose and intrinsics, the battery and the temperature (iOS's thermal state); with LiDAR, ARKit's scene depth with each keyframe; the scan's GLB and sidecar, `ios-scan-<time>.glb` (objects with facts, ARKit's planes, the camera path, and with LiDAR ARKit's room mesh) | `extras.json` (frames, objects, planes, consent, edits), a copy of the GLB and sidecar | yes |
| macOS | nothing: the session viewer | nothing | no |

The planes the runtime finds are drawn lightly, so a person can see what the scan has found: a faint mint fill on a
phone, a tablet and a Quest 3, and on an XREAL Aura small dots instead. The PICO 4 Pro build finds no planes. The Aura's display adds light to
the room, so a fill would cover the walls; its planes are a loose grid of round dots (`SurfaceDots`: one every 12 cm
of the plane, about three pixels wide at any distance and round at any slant, fading out where neighbours would be
less than six pixels apart on the screen, so a far wall is clear). The grid is the room's, not the plane's: a runtime
moves a plane's centre as the plane grows, and the dots stay where they were. A plane keeps its mesh and collider
whatever it looks like, and `showPlanes` on `ScanApp` turns the drawing off; a plane that is not drawn has no
renderer, because AR Foundation switches a plane's renderer on while the plane is tracked and a renderer with no
material draws in Unity's error pink (that was the Aura's walls before). `Tests/Editor/ScanPlaneLookTests.cs` and
`SurfaceDotsRenderTests.cs` hold this.

While Start waits for a system permission prompt, the badge says WAITING, Start says "Waiting…", and the message says
what is waited for; on an XREAL Aura it adds that the prompt may be on the puck's own screen (the camera's prompt,
asked for from the immersive view, was drawn there and not in the glasses, 2026-12-03). A prompt nobody answers within
60 s, or that the system closes (the puck's thermal emergency closed one), is not reported as a refusal: without the
camera no scan starts, and the next Start waits for the open prompt or asks again. The room's permissions asked at
launch are treated the same, and asked again at Start after the camera's, so that they are answered before the scan
records. Tests: `ScanPermissionTests`.

On every device that sends keyframes, one whose upload failed waits on the device, in the folder `scan-queue/`, until
the server takes it; the scan is finalized once the server has them all. A scan whose model has not reached the server
is finalized once the model is there too.

Each scan's files on a device are in `scan-sessions/<session id>/`. Both folders are in the app's persistent data folder,
but on an Android phone or tablet they are in the app's internal storage, under `no_backup/`: there, on Android 9 and
older, any app with the storage permission can read the persistent data folder. The first start after an update from a
version that kept them there moves them, before anything is sent (`ScanFolders` in the capture package).

To copy the files off a headset:
`adb pull /sdcard/Android/data/com.companionintelligence.scan.unity/files/scan-sessions/`. From an Android phone, with a
development build only:
`adb exec-out run-as com.companionintelligence.scan.unity tar c no_backup/scan-sessions > scan-sessions.tar`.
On an iPhone the folder is in
the app's Documents: in Xcode, Window > Devices and Simulators, select the phone, then Scan Unity under Installed
Apps, and Download Container from the … menu under the list. The files are in the saved `.xcappdata` (Show Package
Contents) under `AppData/Documents/scan-sessions/`.

The device keeps the folders of the newest 10 scans, none last written more than 30 days ago: when a scan's files are
written, older scans' folders past that go (`SessionFolders` in the perception package holds both numbers). The server
has the model of each of those scans, though not its `extras.json`; pull a copy off the device before it goes. A scan
whose model has not reached the server stays, whatever its age, and takes none of the 10 places: its folder holds a
`not-uploaded` file until the model is sent. When the upload at Stop fails (the badge says OFFLINE while the server
cannot be reached, NOT FINALIZED once it answers or when only the sign-in is missing), the app sends the model by
itself, in this run or at a later launch, and then finalizes the scan; it also sends the scan again when a tag changes
before the next scan starts. The app stops trying after 10 failed tries (a model's failed upload counts once per run of
the app, as does the server's own failure to say whether it has the model's scan; so does a failed send of camera
frames, once they have waited more than 14 days, and the count starts again when some go up), when the server will not
take the model (too large or refused; at Stop the badge says NOT SAVED),
when the server no longer has the session, or when eight newer scans wait to be sent too. Age alone ends nothing: what
waits is tried first, however old, and one error of the Scan server's own never ends it. After 90 days a try that gets
no answer ends it, and so does a web front that says the server is down. A server that asks for a sign-in never ends it.
What waits for a server that Settings no longer name, or for another sign-in (Held uploads, above), cannot be tried, and
is given up after 90 days, though a scan held for another sign-in is not while the signed-in account's Scan server is
still to be found. What a retry gives up is
said on the status line, and on the Settings page, until the next scan starts. Any other answer that is not
the Scan server's own (a network's sign-in page, another machine that has its address now) is none of these: what waits
goes on waiting. A proxy in front of a Scan server that answers is the exception: its 413 gives up the model, or a
camera frame that waits, and its 5xx counts as one of the model's tries. Withdrawing the scan removes its
folder, and so does Delete held; otherwise nothing in the app removes a folder still marked, so pull it off the device. A
PICO's recordings (`local-…`) were never uploaded, so they stay too, until Withdraw in the same run of the app, or
Delete latest or Delete all in Settings at any time. If the
storage fills up during one, the scan ends and says so. On an iPhone the folders and files of scans the server has are kept out of iCloud and
computer backups (iOS's no-backup flag), and a scan not yet sent stays in them.

While a scan records, the app also writes the scan as it stands to the device 10 s in, then every 30 s, when it goes
to the background and at Stop, and records it as owed to the server. A walk cut off before its model is built at Stop
(the app ended by heat, the system or a crash) is sent at the next launch as a scan with its tags and room, as of the
last write. The panel says that a scan from last time waits before anything of it is sent, and Withdraw deletes it
instead.

Until 2026-12-02 every scan stayed on the device, and an iPhone backed them all up.
That app noted no upload, so before it deletes anything the updated app marks each folder left then that holds a
model (its `not-uploaded` file says it came from the earlier app) and keeps it as a scan not sent, whether the server
has the model or not; the app never sends those scans again, so pull them off the device. A folder of then without a
model goes in time as any other, and until every folder of then with a model is marked, nothing goes
(`SessionFoldersTests`, `DetectionPinnerFolderTests`).
