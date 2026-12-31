# Pocket on Unity mobile and standalone headsets

Use a fresh Unity build checkout dedicated to Avatar. Other products share this project, so keep generated plugins and model assets out of their builds. The ordinary checkout continues to use the optional loopback portrait client.

## Prepare

Use the Companion Avatar web repository's `packages/pocket-native` runtime, llama.cpp revision `1579b02545274244eb159d204218d8dfab37baf0`, and [LiquidAI LFM2.5-VL-450M-GGUF](https://huggingface.co/LiquidAI/LFM2.5-VL-450M-GGUF) Q4_K_M text weights. The installer verifies the exact 229,313,568-byte model against SHA-256 `1093f1331319199bbcacdbd7ecc9aa6e5678db6b55073948d0f508be90c8ab68`. No projector, remote API or additional inference server is needed. The text engine uses the CPU. Confirm distribution rights, third-party attribution, device support and moderation before release.

Run from the Unity checkout with the editor closed. Set these absolute paths first.

```bash
export AVATAR=/path/to/open-companion-avatar
export LLAMA_CPP_DIR=/path/to/llama.cpp
export MODEL=/path/to/model.gguf
export MODEL_LICENSE=/path/to/LIQUID-LICENSE
export OUT=/path/to/new-build-directory
native="$AVATAR/packages/pocket-native"
common=(--project "$PWD" --model "$MODEL" --catalog "$AVATAR/apps/web/public/pocket-sdk"
        --license "$MODEL_LICENSE" --llama-license "$LLAMA_CPP_DIR/LICENSE")
```

For Android phones and tablets, Quest 3, XREAL Aura and PICO, set `ANDROID_NDK_HOME` to NDK r27 or newer, `ANDROID_HOME` to the Android SDK and `JAVA_HOME` to a JDK. Use an ARM64 IL2CPP build with API 26 or later.

```bash
bash "$native/build-android.sh" "$OUT/arm64"
python3 tools/pocket/stage.py "${common[@]}" --library "$OUT/arm64/libpocket_native.so" \
  --android-jar "$ANDROID_HOME/platforms/android-35/android.jar" --javac "$JAVA_HOME/bin/javac"
```

For an iPhone or iPad use a separate checkout and the iPhone device archive. The plugin source links AVFoundation and uses ARC.

```bash
bash "$native/build-apple.sh" iphoneos "$OUT"
python3 tools/pocket/stage.py "${common[@]}" --ios --library "$OUT/libpocket-iphoneos.a"
```

The staging tool writes explicit [Unity plugin import settings](https://docs.unity3d.com/6000.0/Documentation/Manual/plug-in-inspector.html) for each target and limits each plugin to the Avatar product. Build Avatar with the existing Unity CLI builder, the normal platform profile and both scenes in `Assets/Apps/Avatar/build-scenes.txt`. The builder checks that the model, catalog and plugins match the target and adds `COMPANION_POCKET_DEVICE` only for a staged Avatar player. When building manually, add that player define after staging. The ordinary unbundled player has no dependency on these native symbols. A staged install adds a Pocket control to the museum. Avoid changing products or platforms in the staged checkout. Android needs an extra 230 MB of private storage on first use. It copies the packaged GGUF to the app's no-backup directory, verifies its digest, then renames the completed file. Subsequent runs reuse the installed copy. iOS reads the signed file directly.

## Test locally

1. With networking off, select **Settings → Visit → Pocket → Start on this device**. The guide stops, the panel opens and the model loads on a worker thread. The camera, microphone and bridge remain off. XR users can fill the field with the two prompt buttons and press **Ask local**.
2. Ask a general question, then ask a related follow-up. Try **Stop** mid-response, **Reset chat**, a different portrait and **Back to tour**. Reset, portrait changes and closing the panel invalidate prior output. Stopping an active generation clears its history.
3. Check spoken words against the captions. This pack uses 38 credited still portraits and installed English system voices. A missing offline voice gives captions. Some devices have only a single usable voice. The separate local bridge provides animated portraits and photo questions.
4. Compare first install, process restart and subsequent turns. Measure launch to interactive, question to first generated phrase and question to audible speech separately. A reply marked **Museum label** comes from a curated exhibit description. Exclude it from generative model timings.
5. Run Unity Edit Mode `PocketAvatarTests` and Play Mode `PocketLocalChatTests`. For a separate Mac check with .NET 8, run `python3 tools/pocket/smoke.py /path/to/libpocket_native.dylib "$MODEL"`. This uses the real C# worker and includes native generation, follow-up, cancellation and a character switch. It exercises neither the player UI nor the OS speech engine.

The app includes its fixed Unity safety prompt on each model call. This experimental local path has no server-side reply checker. Verify policy and device-specific safety behavior before distribution. Never count a cross-compiled plugin or the Mac harness as headset validation.

**Talking avatar by [Steve Darlow](https://darlow.me), [Pocket Avatar](https://github.com/kerpopule/pocket-avatar).**
