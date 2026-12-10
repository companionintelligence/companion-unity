# Companion Compass QA

| Document | Coverage |
| --- | --- |
| [Current-state review](COMPASS-CURRENT-STATE-REVIEW-2026-12-06.md) | Current Unity main and dirty-checkout comparison, 19 user stories, 18 flows, data-source scope, 226 edit-mode tests, Quest simulator status, and synthetic screenshots. |
| [UI/UX test report](COMPASS-UI-UX-TEST-REPORT-2026-11-30.md) | Historical Unity Compass report: 19 user stories, 18 flows, device/build matrix, and physical/simulator screenshots E01–E08. |
| [Cross-app data, API, and flow audit](COMPASS-CROSS-APP-DATA-AND-FLOW-AUDIT-2026-12-01.md) | Cross-product source inventory and journeys across Unity/web Compass, CI Portal, Companion Memory, Companion Atlas, and Companion Scan. The current-state review supersedes its older Unity account/media findings. |
| [XR simulator room-selection record](evidence/xrsim-room-selection-smoke-2026-12-01.txt) | Historical selection of all nine Meta XR Simulator synthetic rooms; no Compass app was attached during that run. |
| [Quest simulator Unity log excerpt](evidence/quest3-simulator-editor-log-extract.txt) | Historical focused OpenXR session selected the Unity Editor/Desktop rig and rendered no Compass UI. |

## Current coverage

| Target | Result |
| --- | --- |
| Physical Quest 3 | No device is attached over ADB in the current review. The earlier home-screen capture remains the only physical Compass screenshot. The Dec 5 APK build manifest records no device run. |
| Meta XR Simulator, Quest 3 profile | Active 72 Hz session with left/right hand inputs. Its Unity process opens the Avatar scene from a separate worktree. Compass has no session, app screenshot, or video in this runtime. |
| Android XR glasses AVD | ADB currently lists no attached Android device. The earlier XR_Glasses input-gate run is historical; the emulator is not XREAL hardware and does not provide Unity/OpenXR immersive app validation. |
| Synthetic Unity Quest-rig screenshots | 32 screenshot files use FakePortal and FakeMemory fixtures. They document UI states and layout; they are not headset or simulator captures. |
| Unity edit-mode tests | Companion.Apps.Compass.Tests passed 71/71 and Companion.Geo.Tests passed 155/155 on a clean feature worktree whose Compass/Geo source matches current main. The dirty primary-checkout UI changes were not tested. |
| Unity CI | Main build and test steps passed in run 47596928187. Its frozen spec check failed on 33 unaccepted spec changes. |

The reports distinguish runtime observations, source inspection, synthetic UI output, historical device evidence, and blocked flows. Runtime availability, hand-source status, room selection, source code, and APK installation are recorded separately from Compass UI interaction results.
