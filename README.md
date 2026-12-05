# companion-unity

One Unity project for the Unity builds of Companion Scan, Companion Avatar and Companion Compass. The three
apps share one set of packages and one build pipeline, and build for every device in the owner's kit that
Unity supports.

Created on 2026-11-25 by the planning session. It is the GitHub repo `companionintelligence/companion-unity`, and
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
- **PICO**: neither of PICO's SDKs compiles on 6000.6 (its OpenXR SDK release_1.4.0, or its Integration SDK 3.4.0,
  2026-03-25), so PICO builds use OpenXR with the Khronos loader, without passthrough or a PICO controller profile.
  The builder refuses the Integration SDK route on this editor.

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

| QA report | Coverage |
| --- | --- |
| [Companion Avatar cross-platform UI, avatar, voice and story QA](Assets/Apps/Avatar/QA-REPORT-2026-12-02.md) | Avatar catalog, account login, voice/personality and 31 user stories; current Unity tests, browser screenshots and XR runtime/device limits |

## Build targets

| Device | XR stack | Scan | Avatar | Compass |
| --- | --- | --- | --- | --- |
| Meta Quest 3 | OpenXR, Meta OpenXR | yes | yes | yes |
| PICO 4 Pro | OpenXR, PICO (see Packages) | yes | yes | yes |
| XREAL Aura | OpenXR, Android XR | yes | yes | yes |
| Android phone or tablet | AR Foundation, ARCore | yes | yes | yes |
| iPhone | AR Foundation, ARKit | yes | yes | yes |
| macOS | none: editor and desktop test builds | viewer only | yes | map only |

The GitHub workflow builds the Android rows (Quest 3, PICO 4 Pro, Aura, phones) on Linux, where Unity's Burst compiler
does not support Android: its Android packages are not ready for a store until a Linux-built one is shown to carry
Burst's library ([builder's README](Assets/Build/README.md#the-github-workflow)).

One command builds any of them. This is the builder's contract; the core session writes it:

```
Unity -batchmode -quit -projectPath . -buildTarget <Android|iOS|StandaloneOSX> \
  -executeMethod Companion.Build.CLI.Build -product <scan|avatar|compass> \
  -device <quest3|pico4pro|aura|android|ios|macos> -out <dir> [-appBundle] [-buildNumber <n>]
```

The manual GitHub workflow (`.github/workflows/unity.yml`) builds any of them, checks them against the stores'
rules and signs them when asked and its secrets are set; nothing is uploaded to a store. Its inputs, secrets and
artifacts are in [the builder's README](Assets/Build/README.md#the-github-workflow).

The app ids are provisional: `com.companionintelligence.<product>.unity`, one per product. That lets a Unity build
sit beside today's apps on the same device.

## Servers the apps call

Release builds refuse plain HTTP. The avatar and the scanner ship with no server address: each one's servers are
typed in its Settings.

| What | Address |
| --- | --- |
| Scan server (sessions, keyframes) | none: set in the app, or a test build's `-scanServerUrl` (Android, iOS or macOS) |
| Detection (`POST /detect`) | none: set in the app, for Tagging on `/detect` |
| LLM (Ollama; send `num_ctx` 4096) | none: set in the app |
| Speech (OpenAI-style `/v1/audio/*`) | none: set in the app |

Sign-in goes through CI Portal, and memories come from CI-Server (Companion Memory).

## Where the code comes from

- **Device setup and rigs:** CI-AR-Common (a separate repository). It belongs to the owner's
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
