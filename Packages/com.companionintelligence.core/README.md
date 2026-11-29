# Companion Core (`com.companionintelligence.core`)

What every Companion Unity app shares: the device layer, settings, HTTPS-only networking, Portal sign-in and a
world-space UI kit. Owned by the core session (see the repo README).

## Assemblies

| Assembly | Folder | What it holds |
| --- | --- | --- |
| `Companion.Core.Shared` | `Runtime/Shared/` | Engine-free (`noEngineReferences`), so a plain .NET harness can compile it: `ConfigOverrides`, `ISettingsStore`, `MemorySettingsStore`, `CompanionSetting`; `EndpointUrl`, `EndpointCheck`, `CleartextPolicy`; the HTTP seam `IHttpTransport`, `HttpCall`, `HttpReply`; `Pkce`, `SignInReturn`, `ShellSignIn`; `DeviceCatalog`. |
| `Companion.Core` | `Runtime/` | The engine side: `PlayerPrefsSettingsStore`, `ServiceEndpoints`, `HttpsRequests`, `UnityHttpTransport`, `BuildIdentity`, and `CoreRuntime`, which at start makes PlayerPrefs the settings store and `Debug.isDebugBuild` the development flag. |
| `Companion.Core.UI` | `Runtime/UI/` | World-space uGUI: `WorldUi`, `WorldPanel`, `UiTheme`. |
| `Companion.Core.XR` | `Runtime/XR/` | `CompanionRig`, `RigInput`, `HandDeviceSelector`, `XrInputDiagnostics`, `PhoneTrackingFallback`, `DesktopLook`, `XrRuntimeInfo`, `ProductInfoPanel`. |
| `Companion.Core.XrOperator` | `Runtime/XrOperator/` | Quest development builds only (compiles when the Meta XR Core SDK is installed): Meta XR Operator's Unity scene tools plus `Companion_InputState` and `Companion_Buttons`, for agents and `tools/quest/quest-ui-test.ps1`. |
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

`WorldPanel.Create(title, sizeMm, display, camera)` makes a titled card in the world that follows the viewer lazily.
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
