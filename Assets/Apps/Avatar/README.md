# Avatar app

Companion Avatar on every device in the build matrix: talk to the companion, and it answers aloud with lip sync. This
folder holds only what the Avatar app uses: its scene, app UI and config. The intelligence and the avatar rig are in
`Packages/com.companionintelligence.ai`; the rig, devices and world-space UI are in `com.companionintelligence.core`.

| Path | What |
| --- | --- |
| `Scenes/Avatar.unity` | The start scene: the core rig, the avatar (`CI_Companion.glb`), the language model and its reply check, speech in and out, the conversation loop, the app and its settings panel. Made by `Editor/AvatarSceneBuilder.cs`; do not edit it by hand, rebuild it. |
| `build-scenes.txt` | The scenes the builder ships (the first is the start scene). |
| `Config/` | `AvatarLlm` (Ollama at `https://beta-red.capybara-ulmer.ts.net:11443`, llava:7b, `num_ctx` 4096, reply check `granite3-guardian:2b`), `AvatarVoice` (Speaches at `https://beta-red.capybara-ulmer.ts.net:18000`, self-hosted), `AvatarAi` (both, the model names offered before the server's list is read, the report address). |
| `Scripts/AvatarApp.cs` | Start-up: the transport policy, the first-run AI notice, the avatar placed in front of the user, push-to-talk, the main panel. |
| `Scripts/AvatarSettingsPanel.cs` | The settings, on core's world-space UI, from `AiSettingsModel`. |
| `Tests/Editor` | The scene's wiring and the config's presets. |

Rebuild the scene and the config assets:

```
Unity -batchmode -quit -projectPath . -executeMethod Companion.Avatar.EditorTools.AvatarSceneBuilder.Build
```

Build for a device with the core builder, for example `tools/build.sh avatar quest3 Builds/avatar-quest3`.

## Using it

- **Talk:** hold either controller's grip on a headset, hold the panel's "Hold to talk" button (a hand's pinch, a tap
  on a phone), or hold Space on a desktop. Release to send. A phone and a desktop also take a typed question.
- **Settings:** the panel's Settings button, the left controller's menu button, or F1. It opens by itself while the LLM
  or speech server is not usable. The addresses typed there are PlayerPrefs overrides, and Reset removes them.
- **First launch:** the AI notice comes first, whatever the server settings are, and Understood closes it for good.
- Every reply passes the reply check before it is spoken. A withheld reply is replaced by a fixed line, and the
  settings panel's Reply safety check row says why when the check could not run.
