# companion-unity

One Unity project for the Unity builds of Companion Scan, Companion Avatar and Companion Compass. The three
apps share one set of packages and one build pipeline, and build for every device in the owner's kit that
Unity supports.

Created on 2026-11-25 by the planning session. It is the private GitHub repo `companionintelligence/companion-unity`, and
#1 to #4 merged into `main` on 2026-11-26. The licence and the final app ids are the owner's calls.

## Unity version

**6000.6.10f1**, the newest supported release (2026-11-19). Until it is installed, the installed 6000.6.9f1
opens the project. Unity 7 is in alpha and 6.7 is in beta, so neither is used.

## Packages

These are the newest releases that run on 6000.6:

- OpenXR 1.19.0
- AR Foundation 6.7.1, ARCore 6.7.1, ARKit 6.7.1
- Meta OpenXR 2.7.0
- Android XR (OpenXR) 1.5.1
- XR Interaction Toolkit 3.7.0, XR Management 4.7.0
- URP 17.6, Input System 1.20.1

CI-AR-Common, the owner's own Unity AR base, uses the same set.

Vendor SDKs that clash when installed together go in only for their device's build:
- **Meta XR SDK 209** (core, MRUK): Quest builds, and only where a feature needs it.
- **PICO**: PICO's OpenXR SDK (release_1.4.0) does not compile on 6000.6. The options are PICO's Integration
  SDK 3.4.0 (2026-03-25), or OpenXR with the Khronos loader. The core session decides by building both.

## Layout

```
Packages/
  com.companionintelligence.core/        devices and rigs, settings, HTTPS-only networking, Portal sign-in, world-space UI
  com.companionintelligence.ai/          LLM (Ollama, with num_ctx), the reply check, speech, the avatar rig and lip sync
  com.companionintelligence.perception/  detection (POST /detect), scene understanding, pins
  com.companionintelligence.capture/     camera frames and poses on each device, keyframes, Scan server sessions
  com.companionintelligence.geo/         geodesy, heading and declination, labels placed at real-world locations
Assets/
  Apps/Scan/      the scanner: capture a room and send it to the Scan server
  Apps/Avatar/    the avatar: talk to the companion
  Apps/Compass/   the compass: places and memories around you, placed in the world
  Build/          the builder (Editor): one entry point for every product and device
```

Shared code goes in a package. An app folder holds only what one product uses: its scenes, app UI and settings.
When a second app needs something, move it into a package.

## Build targets

| Device | XR stack | Scan | Avatar | Compass |
| --- | --- | --- | --- | --- |
| Meta Quest 3 | OpenXR, Meta OpenXR | yes | yes | yes |
| PICO 4 Pro | OpenXR, PICO (see Packages) | yes | yes | yes |
| XREAL Aura | OpenXR, Android XR | yes | yes | yes |
| Android phone or tablet | AR Foundation, ARCore | yes | yes | yes |
| iPhone | AR Foundation, ARKit | yes | yes | yes |
| macOS | none: editor and desktop test builds | viewer only | yes | map only |

One command builds any of them. This is the builder's contract; the core session writes it:

```
Unity -batchmode -quit -projectPath . -buildTarget <Android|iOS|StandaloneOSX> \
  -executeMethod Companion.Build.CLI.Build -product <scan|avatar|compass> \
  -device <quest3|pico4pro|aura|android|ios|macos> -out <dir>
```

The app ids are provisional: `com.companionintelligence.<product>.unity`, one per product. That lets a Unity build
sit beside today's apps on the same device.

## Servers the apps call

All are HTTPS on the tailnet. Release builds refuse plain HTTP.

| What | Address |
| --- | --- |
| Scan server (sessions, keyframes) | `https://beta-glass.capybara-ulmer.ts.net:5173` |
| Detection (`POST /detect`) | `https://beta-glass.capybara-ulmer.ts.net:8010` |
| LLM (Ollama; send `num_ctx` 4096) | `https://beta-red.capybara-ulmer.ts.net:11443` |
| Speech (OpenAI-style `/v1/audio/*`) | `https://beta-red.capybara-ulmer.ts.net:18000` |
| Avatar proxy | `https://liambook.capybara-ulmer.ts.net:18787/api/chat` |

Sign-in goes through CI Portal, and memories come from CI-Server (Companion Memory).

## Where the code comes from

- **Device setup and rigs:** CI-AR-Common (`/Users/liam/devel/UNITY/CI-AR-Common`). It belongs to the owner's
  "LAR workspace setup" session, so read it and copy from it; never edit or build there.
- **Avatar:** companion-agent-unity (local `CI-Spatial-Agent-Unity/`, main f49ab18). The avatar-setup session's
  phase 1 branch adds `num_ctx`.
- **Scanner:**
  - the Aura scaffold's engine-free core (`Companion-Scan/unity/aura-scanner`, uncommitted);
  - companion-scan-unity's #34 package (local `CI-Spatial-Unity/`, e7e6ba5);
  - Companion-Scan's `meta/` and `android-xr/probe`, for how each device gets camera frames.
- **Compass:**
  - Companion-Compass's geo maths and its shared test vectors;
  - LAR (in CI-AR-Common), only if its licence allows it here.

Port code with its tests.

## Working rules

- Each session works in its own git worktree, on its own branch (`unity/core`, `unity/avatar`, `unity/scan`,
  `unity/compass`), never on `main`. The planning session merges.
- Commit as `Liam Broza <mrhegemon@users.noreply.github.com>`. Push only with the owner's yes, as a draft PR.
- Run one heavy Unity, Gradle or Xcode job at a time, and check `uptime` first: this Mac is shared by many
  sessions. Each worktree needs its own `Library/`, so the first import is slow.
- File owners:

  | Owner | Files |
  | --- | --- |
  | Core session | `ProjectSettings/`, `Packages/manifest.json`, `com.companionintelligence.core`, `Assets/Build/` |
  | Avatar session | `com.companionintelligence.ai`, `Assets/Apps/Avatar/` |
  | Scanner session | `com.companionintelligence.capture`, `com.companionintelligence.perception`, `Assets/Apps/Scan/` |
  | Compass session | `com.companionintelligence.geo`, `Assets/Apps/Compass/` |

  Change another owner's files only by asking them, through the planning session.

## Companion Compass QA

- [Current-state review](docs/qa/compass/COMPASS-CURRENT-STATE-REVIEW-2026-12-06.md) — merged account/Memory flow, dirty-checkout UI WIP, current tests, screenshots, and Quest simulator status.
- [Unity UI/UX test report](docs/qa/compass/COMPASS-UI-UX-TEST-REPORT-2026-11-30.md) — 19 stories, 18 flows, screenshots, and device/runtime results.
- [Cross-app data, API, and UX flow audit](docs/qa/compass/COMPASS-CROSS-APP-DATA-AND-FLOW-AUDIT-2026-12-01.md) — Compass, CI Portal, Memory, Atlas, and Scan sources, user journeys, and integration gaps.
- [QA report index](docs/qa/compass/README.md) — screenshots and simulator evidence register.
