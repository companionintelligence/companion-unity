# Scan app

Companion Scan: capture a room and send it to the Scan server. This folder holds only what the Scan app uses: its scene,
its addresses and its UI. The capture and the detection are in `com.companionintelligence.capture` and
`com.companionintelligence.perception`.

On a device the app is **Scan Unity**, and the macOS build, which only shows sessions, is **Scan Sessions**; their icons
are the Scan reticle with a UNITY or VIEW badge. Companion-Scan's README, "Builds", lists every Scan app.

| Path | What |
| --- | --- |
| `Scripts/ScanApp.cs` | The app: reads the build's server address, asks for the room's scene permission, then adds the scene managers to the rig (planes and raycasts; on Quest also Space Setup's bounding boxes and room mesh; on an iPhone or iPad with LiDAR, ARKit's room mesh, built only while a scan records), the capture (`ScanCapture`), tagging and pins (`DetectionPinner`), the scene recorder, the Companion Account (core's `CompanionAccount`, whose token goes with each Scan-server request), and a panel (Start scan or Stop scan, Add tag, Detect, Space Setup, Settings, Withdraw), every button with an icon: above a hand on headsets, in front on the desktop, and docked to the screen on phones and tablets (`ScanPhoneDock`: Start or Stop, Add tag, Detect and Settings in a bar along the lower edge, the scan's state in a chip at the top that opens the Status page, the other pages full screen while open; Withdraw is on Settings, and there is no Space Setup) |
| `Scripts/ScanStatusView.cs` | The panel's main page: a state badge (READY, CONNECTING, WAITING, REC 01:23, SAVING, SAVED, CHANGES WAIT, NOT UPDATED, NOT FINALIZED, NOT SAVED, WITHDRAWING, OFFLINE) and a row for the server, keyframes, tagging, the room and the scan's upload, each with its icon in the colour of its state |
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
the team's Scan server, and the detection service runs without a token. A Companion Account signed in with a code
(below) comes before the configured Scan-server token. Portal sign-in for the Scan server (the Quest app's
`shell=quest` route) is not wired in.

**The configured Scan-server token is a pasted session token.** The Scan server has no token of its own for
`Companion.Token.ScanServer` (or `COMPANION_SCAN_SERVER_TOKEN`): the only bearer it takes is a session token of an
allowlisted account, the one its device sign-in hands out, which is what a Companion Account here gets with a code. The
setting is for a run that does not sign in with a code (the Editor, the macOS app, an automated test), and it goes only
while no Companion Account is signed in on that server. To get one without the app, run the device grant from a
terminal with Scan's client id: `POST /authenticate/device/code` with `client_id=companion-unity-scan`, approve its
`verification_uri_complete` in a browser signed in with an allowlisted account, then `POST /authenticate/device/token`
with `grant_type=urn:ietf:params:oauth:grant-type:device_code`, the `device_code` and the same `client_id`, no faster
than every 5 seconds, until the answer carries `access_token`. Paste that. It lasts seven days and outlives a server
restart (the server keeps the key that signs it). It stops working sooner when that key changes (`.session-secret`
deleted or `SESSION_SECRET` changed, which ends every session) or when its account leaves
`PORTAL_OIDC_ALLOWED_EMAILS`, and the app then gets 401s as for any ended sign-in. One token alone cannot be revoked:
the server has no device keys, and whether to build them is the owners' decision (Companion-Scan's README, "A pasted
session token"; review of the iOS clients, 2026-12-02, C-07).

**Setting the Scan server.** On a phone or headset: Settings > Type address, which is kept in PlayerPrefs. For a test
build (Android, iOS or macOS): `-scanServerUrl` (below). For the Editor, or a macOS app built without it (it has no
Settings page): `COMPANION_SCAN_SERVER_URL` in the environment. Until one is set, a device that sends keyframes reads
OFFLINE, and Start says where to set it instead of asking consent.

**Setting the detection service.** Only Tagging on `/detect` needs it. On a phone or headset: in Settings, switch Tagging
to `/detect`, then Detection address, which is kept in PlayerPrefs; Clear removes it. In the Editor, also
`COMPANION_DETECTION_URL`. No build flag sets it. With none, Settings and the status row say that `/detect` has no
address, and a scan runs without tags. Tagging changes only while no scan runs, and each launch starts on `/infer`. On
`/detect` the photos go to the detection service too, so Start asks for consent every time, in words that say so, and
the page names the service under the Scan server; the scan's extras record the yes as version `3+detect`.

**A test build's server.** `Companion.Build.CLI.Build ... -scanServerUrl https://<host>:<port>` (or the builder's
environment variable `COMPANION_BUILD_SCAN_SERVER_URL`) writes the address into the player's streaming assets (the
APK's, the iOS Xcode project's or the macOS app's) as
`companion-build.json`; the app reads it at start and uses it in place of the committed asset's value. The order is
PlayerPrefs (what a person types in Settings), then the environment, then the build's address, then the asset. No
committed file changes, a release build still refuses plain http, and the build record names only the scheme and port.
A development build's own plain-http address counts as allow-listed when it is on the local network (a test server on
the same Wi-Fi, or `127.0.0.1` through `adb reverse`); before, the build refused the very address it was made for.

**Settings, on every device.** Settings shows where the Scan server's address comes from; "Type address" opens the
system keyboard (Quest builds declare `oculus.software.overlay_keyboard`) and stores the address as the PlayerPrefs
override, "Use build's" clears it. With no usable address it says "not set", or "not usable (see below)" followed by
the reason, and never the stand-in address a missing server gets; nor does the consent page, which says "not set" or
"not usable (Settings says why)". Tagging goes to the Scan server's vision model
(`POST /infer`, as the web scanner) by default; Settings can switch to the Grounding DINO service (`POST /detect`), and
then shows Detection address and Clear beside the switch.

## Companion Account (sign in with a code)

Settings > Companion Account opens core's sign-in page, "Sign in to Companion" (`AccountPage`; the core package's README
has the details): in the hand panel on headsets, full screen on phones. It asks the Scan server whether it signs in
(`GET /authenticate/status`), then for a code (`POST /authenticate/device/code`, client id `companion-unity-scan`), and
shows the code grouped `XXXX-XXXX` in large letters, the QR code of the approval address with the code again beside it,
the short address, the time left, and "Approve this code on your phone". Approved on the phone (the address, or the QR
code), the polls (`POST /authenticate/device/token`) bring the token, and the page shows the account and Sign out.
Cancel stops it and goes back to Settings; New code asks for another; Sign out forgets the token (the server keeps no
list to revoke). Settings shows the account's state in a line.

On a phone or tablet the code is approved on the device itself: while a code shows, the page has Open in Safari (Open
link on Android, as on Compass's sign-in page) in Sign out's place, and says "Tap Open in Safari to approve on this device, then come back
here. Or open this address on another device and enter the code". The button opens the address with the code in it
(`verification_uri_complete`) in the device's browser: on iOS that is Safari unless the person chose another default
browser. The page keeps polling, a poll missed while the browser had the screen is tried again, and the person comes
back to the account signed in (review of the iOS clients, 2026-12-02, U-06; `AccountPageTests`, core package, and
`ScanPanelPhoneTouchTests`).

- **Where the token goes:** as `Authorization: Bearer` on every request to that Scan server: sessions, keyframes,
  finalize, the scan upload, `/infer`, the session list and keyframe images (the macOS viewer), and deletes. It is read
  at each request, so a sign-in during a scan reaches its next keyframe. Not to `/health`, which is open, and never to the
  detection service.
- **A 401:** when a Scan-server request comes back 401 and the server says sign-in is on (and a kept sign-in, if any, no
  longer holds at whoami), the sign-in page opens in place of the plain error. A large upload refused that way is cut
  off before the 401 arrives, so a keyframe or scan upload that gets no answer twice asks `/authenticate/status`, then
  whoami: a 401 or 403 there ends the upload and opens the sign-in the same way, with no third attempt
  (`ScanServerTokenTests`, capture package).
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
- **An http address from an https server:** the page shows no code, and says the address is not https and that the
  server's owner sets it (`DeviceSignInProblem.InsecureAddress`). A Scan server behind its Vite proxy without
  `APP_BASE_URL` gave `http://localhost:8000/authenticate/device`, which no phone can open, and an http address would
  carry the sign-in in the clear. A Scan server on plain http may still give an http address (review of the iOS
  clients, 2026-12-02, C-02; `DeviceSignInTests` and `AccountPageTests`, core package).
- **Sign-in off** (`{"enabled": false}`): the page says the server needs no sign-in, and requests go without a token,
  as before.
- **Kept per server:** the token is kept for this app and the server's origin (in the Keychain on an iPhone, sealed
  with an Android Keystore key on Quest, PICO, the Aura and Android phones, in PlayerPrefs on a Mac; see the core
  package's README), so it never goes to another server; changing the address in
  Settings switches to that server's sign-in. At start a kept token is checked with `GET /authenticate/whoami`, and a
  401 or 403 drops it.
- **Scans that wait for a sign-in:** the finalize of a scan an earlier run left unfinalized is sent again at each
  launch, and a 401 or 403 uses up none of its tries. A sign-in made here (a code approved) sends it again at once
  (`ScanCapture.RetryPendingNow`), not at the next launch, and with it the keyframes and models a 401 or 403 left
  waiting on the device, and the deletes of a withdrawal the server refused for want of a sign-in. A kept token
  checked at start is no such sign-in, since the launch's retry carried it, and neither is the sign-in a change of
  server brings (that server's kept token, checked at once): changing the server in Settings retries that server's
  scans by itself, and a code approved there afterwards sends them again as here (`ScanApp.SignInWatch`;
  `ScanSignInRetryTests`, and `ScanAccountPageTests` in PlayMode).

Compass and Avatar have the same page in their settings, against this Scan server's address, but send the token
nowhere: their own servers (Companion Memory, the LLM and speech) do not take it.

## The panel on Quest 3

The panel hovers above the left hand instead of floating in front, so it never stands in the way while the person walks
the room. Since 2026-12-05 its lower edge sits 2 cm above the grip and its centre 3 cm beyond the hand, away from the
body (`ScanApp.PanelLift` and `PanelOutward`, the values Scan for Quest uses), because the owner found it too high and
asked for it closer to the hand. From 2026-11-29 it had core's own placement, 7 cm above the grip and 8 cm beyond the
hand, which Compass and Avatar keep. It is still 30 by 26 cm with 9 mm text. The XREAL Aura has the same panel. Core's
`HandPanelAnchor` places it:

| Input | Does |
| --- | --- |
| A controller's grip (the "hand trigger" on the inside of the handle) | Shows the panel above that hand; on the same hand again, hides it; from the other hand, takes it over |
| The left controller's menu button | The same as the left grip |
| Tracked hands: palm up towards the face, then pinch | Meta's in-app menu gesture, on the non-dominant hand: shows or hides the panel there |
| A fingertip of the other hand, or the other controller's tip, touching a button | Presses it, as on a touch screen: push through the button's face and back |
| The trigger, or a pinch, with the other hand's ray | Presses a button; while that hand's fingertip is within 10 cm of a panel its ray stands down |

The panel holds still while a ray is on it or the other hand reaches for it. The hand holding the panel cannot touch
it (its fingertip sits just below the bottom row). When its hand is not tracked the panel waits out of sight and comes
back with it. Selecting a pin (by ray or by touching its card) shows the panel again if it was hidden. Every press
clicks and pulses the pressing controller; showing and hiding have their own sounds.

**Hands.** While a hand is tracked, its outline is drawn over everything, panels included (core's `HandOutline`, from XR
Hands' joints): a finger reaching for a button stays visible in front of it. A hand holding a controller shows a small
ring at the controller's touch point instead.

**Pages.** Every button has an icon (drawn in code by core's `UiIcons`: filled shapes on Meta's 24 dp grid) and a
label, and a tag's type shows its own (perception's `TagIcons`) on its chip, in the tag's title and on its pin; buttons
are 30 mm tall (26 mm for the tag pages' rows and chips), 12 mm apart, in a grid along the bottom of the panel, with a
way back in the bottom-left corner:

| Page | Buttons, bottom row first |
| --- | --- |
| Main | Start scan / Stop scan, Add tag, Detect; Settings, Space Setup, Withdraw |
| Consent | Allow, Not now |
| Settings | Back, Type address, Use build's; Tagging: /infer or /detect (on /detect with Detection address and Clear beside it); Companion Account |
| Companion Account | Cancel (Back when nothing is under way), New code, Sign out; on a phone or tablet, Open in Safari (Open link on Android) in Sign out's place while a code shows |
| Tag (the tag's sheet) | Done, Confirm, Delete; above them a row per field: Type, Name, Colour, Size, Memory's other fields and the person's own once they have a value, and + Add field (More fields when they need another page) |
| Tag: type (all the groups) | Back, Other; the groups (Architecture, Furniture, Decor, Devices, Appliances, Stuff), above them the tag's own type and the vision model's, to keep with one tap. The type row opens the tag's own group (next row) instead, and its Back comes here; a type in no group opens here |
| Tag: a type's group | Back (to the groups), (‹, ›,) Other; the group's types as chips with their icons (`TagGroups.Choices`), the tag's type lit and on the page shown, four across, or three where four would break one of the group's words in two (on a phone held upright, "nightstand" would be); a type of two words may take two lines |
| Tag: a field | Back, Clear (Remove for an own field), Type, Done; above them the field's editor (see below) |
| Tag: add a field | Back, (‹, ›,) Own field; the person's own fields this device remembers, then Memory's not yet set |
| Tag: a new field | Back; Text, Number, Whole number, Date, Yes / no |
| Placing | Cancel |

Start and Allow are filled in the accent colour, Stop in red; Withdraw and Delete have red icons and labels.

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
   (`ScanCapture.WithdrawalStatus`; `ScanWithdrawalTests`). A server too old to say whether a model made from the
   deleted frames is left is reported in the status line, also when the scan's own delete confirms later. A Withdraw
   also holds what waits on the device for the server Settings name and for the one the withdrawn scan ran on: nothing of
   an earlier scan goes there until scanning is allowed for that server again, at the consent page of a later Start, and
   it is kept meanwhile.
   Pressed while a new scan is still starting (a permission's prompt, or its session opening), Withdraw cancels that
   start only: nothing already saved is deleted, what waits is still sent, and the next Start asks for consent again.
   What an earlier Withdraw holds stays held, also when an Allow released it and no scan has recorded since. Changing the
   server in Settings holds nothing (`ScanConsentTests`, `ScanKeptDataTests`).
6. Space Setup (only while idle: it pauses the app for longer than a scan waits, which would end the scan) runs
   Meta's scene capture; the scene managers restart when the app comes back, so the new layout loads.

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
phone, a tablet, a Quest 3 and a PICO 4 Pro, and on an XREAL Aura small dots instead. The Aura's display adds light to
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

On every device that sends keyframes, one whose upload failed waits in the app's persistent data folder, under
`scan-queue/`, until the server takes it; the scan is finalized once the server has them all. A scan whose model has not
reached the server is finalized once the model is there too.

The files on a device are under the app's persistent data folder, `scan-sessions/<session id>/`. On Android:
`adb pull /sdcard/Android/data/com.companionintelligence.scan.unity/files/scan-sessions/`. On an iPhone the folder is in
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
no answer ends it, and so does a web front that says the server is down. A missing sign-in never ends it. What waits
for a server that Settings no longer name cannot be tried, and is given up after 90 days. What a retry gives up is
said on the status line, and on the Settings page, until the next scan starts. Any other answer that is not
the Scan server's own (a network's sign-in page, another machine that has its address now) is none of these: what waits
goes on waiting. A proxy in front of a Scan server that answers is the exception: its 413 gives up the model, or a
camera frame that waits, and its 5xx counts as one of the model's tries. Withdrawing the scan removes its
folder; otherwise nothing in the app removes a folder still marked, so pull it off the device. A PICO's recordings
(`local-…`) were never uploaded, so they stay too. On an iPhone the folders and files of scans the server has are kept out of iCloud and
computer backups (iOS's no-backup flag), and a scan not yet sent stays in them.

While a scan records, the app also writes the scan as it stands to the device 10 s in, then every 30 s, when it goes
to the background and at Stop, and records it as owed to the server. A walk cut off before its model is built at Stop
(the app ended by heat, the system or a crash) is sent at the next launch as a scan with its tags and room, as of the
last write.

Until 2026-12-02 every scan stayed on the device, and an iPhone backed them all up.
That app noted no upload, so before it deletes anything the updated app marks each folder left then that holds a
model (its `not-uploaded` file says it came from the earlier app) and keeps it as a scan not sent, whether the server
has the model or not; the app never sends those scans again, so pull them off the device. A folder of then without a
model goes in time as any other, and until every folder of then with a model is marked, nothing goes
(`SessionFoldersTests`, `DetectionPinnerFolderTests`).
