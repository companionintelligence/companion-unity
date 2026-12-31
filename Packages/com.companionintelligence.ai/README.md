# Companion AI (`com.companionintelligence.ai`)

The companion's intelligence for every Unity app: the language model, the check of every reply, speech, and the avatar
that speaks. Ported from companion-agent-unity (`CI-Spatial-Agent-Unity`, main f49ab18), with the avatar-setup session's
`num_ctx` and server model-list changes of 2026-11-25.

## Assemblies

| Assembly | Folder | Engine | What it holds |
| --- | --- | --- | --- |
| `Companion.AI` | `Runtime/AI` | none | On the core package's engine-free `Companion.Core.Shared` (settings, the transport policy, the HTTP seam). `AiSettings` reads each setting's old `XRScan.*` key and `XRSCAN_*` variable after its current one, and `SettingsMigration` moves the old keys; `LlmSettings`, `OllamaClient` (`/api/generate`, `/api/tags`, warm-up), `GuardianChecker` and `GraniteGuardian` (the reply check), `ReplyGate`, `LocalReplyRules`, `SafetyPrompt`, `SpeechSettings`, `SpeechClient` (`/v1/audio/transcriptions`, `/v1/audio/speech`), `WavCodec`, the `Conversation` loop, `AiDisclosure`, `ReplyReporting`, the settings panel's model (`AiSettingsModel`), the viseme table and a GLB reader; JSON, multipart forms, `CloudProviderHosts` and the permission tracker. |
| `Companion.AI.Unity` | `Runtime/Unity` | Unity | The config assets, `AiRuntime` (core's start-up, then the key migration, and the move of the speech key and token out of PlayerPrefs; core's `UnityHttpTransport` for every component), and the components: the LLM backend, microphone speech-to-text, the speaker, the conversation runner. |
| `Companion.AI.Avatar` | `Runtime/Avatar` | Unity | The avatar rig (`CI_Companion.glb`), lip sync (uLipSync when installed, else an amplitude fallback), gaze, gestures and blinks; and the Green Orb (`OrbAvatar`, shader `Companion/Orb`), drawn in place of the model when Settings chooses it. Its motion (`OrbMotion`) and the choice (`AvatarStyles`) are engine-free, in `Companion.AI`. |

## Every reply is checked

A reply is spoken only after the reply check says it is safe. The on-device rules run first; then Granite Guardian
(`granite3-guardian:2b`) on the language model's own server judges six risks at once. A flagged reply, and one the check
cannot judge, is withheld and replaced by a fixed line. `Tests/Editor/ReplyCheck/cases.json` is the per-category test set;
`Tools~/reply-check` holds the original Python runner and its README.

## Context window

Every Ollama request asks for `options.num_ctx` (4096 by default, `LlmSettings.contextLength` and
`safetyContextLength`). Without it, a server's 32k default made llava:7b and the guardian evict each other on a
10 GB graphics card on every reply. The app also warms both models up at start (`OllamaClient.WarmUp`), at the same size.
When that fails it asks again (`WarmUpRetry`): after 5, 10, 20 and 40 seconds, then every minute, and at once when the
person comes back to the app.

## Tests

- In Unity: Window > General > Test Runner, EditMode, `Companion.AI.Tests` (engine-free) and `Companion.AI.Tests.Unity`.
- Outside Unity, the engine-free tests with Unity's own NUnit, no download (the harness compiles core's
  `Runtime/Shared` sources too):

  ```
  dotnet run --project Packages/com.companionintelligence.ai/Tests~/DotNet
  ```

- Against live servers, with the package's own clients:

  ```
  dotnet run --project Packages/com.companionintelligence.ai/Tests~/DotNet -- --live <llm-url> <speech-url> [model]
  ```

## Third-party

- **glTFast** (`com.unity.cloud.gltfast` 6.14.1, Apache-2.0, Unity Technologies): imports `CI_Companion.glb`. A package
  dependency in `package.json`.
- **uLipSync** (`com.hecomi.ulipsync` 3.1.5, MIT, hecomi): phoneme lip sync. A git package, so it can only be added in
  `Packages/manifest.json`; without it the rig uses the amplitude fallback (`COMPANION_ULIPSYNC` is defined when it is
  installed).
- **IBM Granite Guardian 3.0 2B** (Apache-2.0) runs on the server, not in the app.

`CI_Companion.glb` is first-party: `Tools~/avatar/build_ci_companion.py` generates every vertex, bone and blend shape in
Blender, with no imported meshes or textures. Its glTF asset block carries the LifeScope copyright and the PolyForm
Noncommercial 1.0.0 licence of companion-agent-unity.
