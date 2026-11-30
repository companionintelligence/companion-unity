# Companion Core (`com.companionintelligence.core`)

What every Companion Unity app shares: the device layer, settings, HTTPS-only networking, Portal sign-in and a
world-space UI kit. Owned by the core session (see the repo README).

## Assemblies

| Assembly | Folder | What it holds |
| --- | --- | --- |
| `Companion.Core.Shared` | `Runtime/Shared/` | Engine-free (`noEngineReferences`), so a plain .NET harness can compile it: `ConfigOverrides`, `ISettingsStore`, `MemorySettingsStore`, `CompanionSetting`; `EndpointUrl`, `EndpointCheck`, `CleartextPolicy`; the HTTP seam `IHttpTransport`, `HttpCall`, `HttpReply`; `Pkce`, `SignInReturn`, `ShellSignIn`; `DeviceCatalog`. |
| `Companion.Core` | `Runtime/` | The engine side: `PlayerPrefsSettingsStore`, `ServiceEndpoints`, `HttpsRequests`, `UnityHttpTransport`, `BuildIdentity`, and `CoreRuntime`, which at start makes PlayerPrefs the settings store and `Debug.isDebugBuild` the development flag. |
| `Companion.Core.UI` | `Runtime/UI/` | World-space uGUI: `WorldUi`, `WorldPanel` (with `PanelStyle.Wide` and `.Handheld`), `UiTheme`, `UiSounds`. |
| `Companion.Core.XR` | `Runtime/XR/` | `CompanionRig`, `RigInput`, `HandDeviceSelector`, `HandPanelAnchor`, `RigHaptics`, `UiFeedback`, `XrInputDiagnostics`, `PhoneTrackingFallback`, `DesktopLook`, `XrRuntimeInfo`, `ProductInfoPanel`. |
| `Companion.Core.XrOperator` | `Runtime/XrOperator/` | Quest development builds only (compiles when the Meta XR Core SDK is installed): Meta XR Operator's Unity scene tools plus `Companion_InputState`, `Companion_Buttons` and `Companion_Panel`, for agents and `tools/quest/quest-ui-test.ps1`. |
| `Companion.Core.Tests.Editor` | `Tests/Editor/` | EditMode tests. |
| `Companion.Core.Tests.PlayMode` | `Tests/PlayMode/` | PlayMode tests that press world-panel buttons through the Quest rig with the OpenXR devices a Quest 3 build gets (`QuestInputDriver`). |

Unity assembly references are not transitive: code that uses `Companion.Core` types such as `ServiceEndpoints` also
references `Companion.Core.Shared`, where `EndpointCheck` lives. The namespaces (`Companion.Core.Settings`,
`.Net`, `.Auth`, `.Devices`) span both assemblies.

## Devices and the rig

`DeviceCatalog` lists the six build devices (`quest3`, `pico4pro`, `aura`, `android`, `ios`, `macos`) with their
display kind, XR stack and inputs. The builder passes one product define and one device define to every player
(`COMPANION_PRODUCT_SCAN`, `COMPANION_DEVICE_QUEST3`, ...); `BuildIdentity` reads them.

Put `CompanionRig` in a scene and it builds the rig for the device at start:

- **Phones (ARCore, ARKit):** AR Session, XR Origin, camera with AR Camera Manager and AR Camera Background. Touch
  reaches world-space panels through XR Interaction Toolkit's UI input module.
- **Headsets (OpenXR):** XR Origin at floor level, head pose from `<XRHMD>`, a ray interactor on each hand aimed by a
  controller or a tracked hand (OpenXR pointer pose). Passthrough headsets clear to transparent black and have an AR
  Camera Manager, which turns Meta passthrough on. See-through glasses clear to black, which they show as clear.
- **macOS and the Editor:** a camera at eye height; right mouse button to look, WASD to walk.

Input bindings are made in code (`RigInput`), so the package needs no input action asset. A phone without AR tracking
(no ARCore or ARKit support) drops to 3DoF with the camera image behind the scene (`PhoneTrackingFallback`, ported from
CI-AR-Common).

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

## Networking

`CleartextPolicy` (ported from companion-agent-unity) allows https always, and plain http only to an allow-listed LAN
host in a development build. Send requests through `IHttpTransport` (`UnityHttpTransport` in Unity), which checks every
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
text over a fill the glasses show as nearly clear. Text uses Unity's built-in runtime font, so no font assets are
needed yet; Manrope (the CI canon) is a follow-up.

## Portal sign-in

`ShellSignIn` is the client half of the sign-in Companion-Scan's Quest app uses: PKCE (S256), the system browser,
a one-time code handed back through the app's URL scheme, and an exchange for a bearer token. It is client code with
tests only: the server must know each Unity app's shell value and return scheme, the deep-link wiring is not done,
and `PlayerPrefs` is not a secure token store.
