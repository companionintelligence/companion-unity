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

For Android phones and tablets, Quest 3, XREAL Aura and PICO, set `ANDROID_NDK_HOME` to NDK r27 or newer, `ANDROID_HOME` to the Android SDK and `JAVA_HOME` to a JDK. Use an ARM64 IL2CPP build with API 26 or later. Follow the instructions in `packages/pocket-native/speech/README.md` in your matching Avatar checkout to obtain the pinned Flite archive. Set FLITE_TARBALL to its absolute path. Build the current C API with APK asset-offset support. Leave the default portable ARM64 target enabled when packaging for other devices.

```bash
bash "$native/build-android.sh" "$OUT/arm64"
python3 "$native/speech/build.py" "$FLITE_TARBALL" "$OUT/speech" arm64-v8a
# Optional offline English dictation. Omit EARS_INPUT to leave dictation out.
dictation=()
if [[ -n "${EARS_INPUT:-}" ]]; then
  bash "$native/ears/stage-android.sh" "$EARS_INPUT" "$OUT/ears"
  dictation=(--ears "$OUT/ears" --ear-source "$AVATAR/apps/mobile/android/app/src/main/java/computer/ci/avatar/OfflineEar.java")
fi
python3 tools/pocket/stage.py "${common[@]}" --library "$OUT/arm64/libpocket_native.so" \
  --android-jar "$ANDROID_HOME/platforms/android-35/android.jar" --javac "$JAVA_HOME/bin/javac" \
  --speech "$OUT/speech" "${dictation[@]}"
```

The recognition staging script checks the SHA-256 hashes of the English Vosk model, Android AAR and license in EARS_INPUT. Stage exactly one matching model in PocketEars. Prefer en.voskpack with uncompressed entries. The Avatar Gradle hook prevents another compression pass in Android packaging so recognition can start without inflating the model. The legacy en.zip remains accepted for older packs. Keep the bundled Flite, Vosk and speech model notices. For manual builds with this option, add `COMPANION_POCKET_EARS` together with `COMPANION_POCKET_DEVICE`. The CLI detects the staging marker automatically.

For an iPhone or iPad use a separate checkout and the iPhone device archive. The plugin source links AVFoundation and uses ARC.

```bash
bash "$native/build-apple.sh" iphoneos "$OUT"
python3 tools/pocket/stage.py "${common[@]}" --ios --library "$OUT/libpocket-iphoneos.a"
```

The staging tool writes explicit [Unity plugin import settings](https://docs.unity3d.com/6000.0/Documentation/Manual/plug-in-inspector.html) for each target and limits each plugin to the Avatar product. Build Avatar with the existing Unity CLI builder, the normal platform profile and both scenes in `Assets/Apps/Avatar/build-scenes.txt`. The builder checks that the model, catalog and plugins match the target and adds `COMPANION_POCKET_DEVICE` only for a staged Avatar player. When building manually, add that player define after staging. The ordinary unbundled player has no dependency on these native symbols. A staged install adds a Pocket control to the museum. Avoid changing products or platforms in the staged checkout. The staged Android builder stores the GGUF and Unity Data files ending in `.dat` uncompressed. This includes IL2CPP metadata, which the engine reads before managed code can run. Expect a larger APK. Verify that the final archive contains a stored, nonempty `assets/bin/Data/Managed/Metadata/global-metadata.dat` entry. On opening Pocket the app resolves its signed base or split APK and passes the asset offset to the worker. This avoids installing a second 229 MB model. If Android cannot provide a direct file descriptor, the worker uses a digest-verified file in the app's private no-backup directory. Allow extra room for this fallback and for extracting the optional speech recognizer on first use. iOS reads the signed file directly.

## Start a local guide

The Unity 6 CLI temporarily disables the optional splash while building Android Avatar players with a complete Pocket pack. The builder restores the editor setting after the build. Other products and non-Pocket builds keep their existing startup behavior.

Android launchers with an explicit local-mode choice can open the model while Unity starts. In the native host, before creating the Unity player, call the following once for the opted-in launch.

```java
// Use the same CPU budget as PocketDeviceBrain.ThreadBudget.
// Use the saved guide index from this build's Pocket catalog. The two-argument overload uses index 0.
computer.ci.avatar.PocketDevice.prepare(applicationContext, threads, portraitIndex);
```

Use one thread on emulators. Other Android builds use half the reported core count rounded down and clamped to one through three threads. This hook starts a worker and returns immediately. The worker opens the signed, uncompressed model and prepares the selected guide's system prompt. The build hook generates `Pocket/launch.txt` from the same catalog and compiled safety instructions as the player. Only the bundled guide prefix is eligible. The hook takes no visitor text or chat history, generates no answers and requests no camera or microphone access.

To test Android storage contention, replace that call with
`PocketDevice.prepareWithReadAhead(applicationContext, threads, portraitIndex)`.
Use the same explicit opt-in and call only once per launch. A separate worker
requests read-ahead of up to 24 MiB per extracted Unity library, uncompressed
IL2CPP metadata and five known large files in the installed English speech pack.
Only app-owned files are eligible. The hints skip unavailable packs and unsupported
layouts. They never extract files, drop pages or wait on the UI thread. Rebuild
the AAR including the native launch library. Older packs still open normally.
Compare CPU, frame times, memory and cold input readiness before shipping.

On a private emulator build, test Unity's `-job-worker-count 2` separately
against the default. Pass this fixed setting via the Unity player command
line before startup and verify the actual job threads. Keep the local model
at one thread. This is a Unity scheduling experiment independent of the
model thread count. Other players and hardware require their own trials.

With an Android speech pack that provides `OfflineEar.prepare(Context)`, the same explicit native launch also starts the English recognizer model on a separate worker. The first speech worker can claim that handle while it loads. An unclaimed model expires 30 seconds after opening. Recognition still needs an explicit start. The preload opens no microphone and creates no decoder. Older speech packs keep their usual lazy behavior. To measure this change, restage the AAR with the updated `--ear-source` and rebuild the Android player. Compare `ear-ready` and `panel-frame` separately. The additional worker can contend with Unity on low-core targets.

For scheduling experiments, the four-argument Android overload
`PocketDevice.prepare(activity, threads, portrait, speechDelayMs)` asks a
compatible speech pack to wait up to 350 ms before opening the recognizer.
An early claim wakes its worker. The language model launches independently.
The existing overloads use zero delay, and older packs retain their normal
immediate or lazy path. Compare process-cold launches, cache probes and first
active replies together before changing an app default.

The Unity chat worker adopts a single fresh model with the matching APK path, offset and thread count. It always prepares the current system prompt again. The native runtime skips decoding only for an exact token match, so a different selection or stale pack cannot change which instructions the visitor receives. An unavailable guide prefix leaves ordinary model-only preparation in place. An unclaimed model closes 30 seconds after preparation. An absent hook, failed preload or incompatible source keeps the normal Unity open path. The staged Android library does not install a startup service or intent handler. Do not infer user consent from an untrusted launch intent.

The staged Unity Android museum panel offers **Preload on open**. It starts off. Enable it to prepare the local model and, when bundled, the offline recognizer each time you open the museum's Pocket panel. The panel saves a single preference on the device. This does not start a conversation or prepare the model at application launch. Toggle it off to stop future preparation. An already-opened, unused model expires after 30 seconds. The museum panel keeps its explicit **Start on this device** action. A custom Unity host can overlap an opted-in model load with scene construction. Call these methods on the Unity thread. Pass the catalog ID for the desired guide so the first portrait and voice use the same profile as the prepared prompt.

```csharp
// Only after the user has chosen local mode. Dispose on cancellation or scene exit.
using var pending = PocketAvatarClient.PrepareDevice("nia");
if (pending == null) yield break; // No pack for this player.
while (!panelReady()) {
    pending.Poll();
    yield return null;
}
if (!client.ConnectDevice(pending)) yield break;
```

The host supplies `panelReady` and an active `PocketAvatarClient`. After binding, the client owns the local model and releases it on disconnect. Use `CanAskLocal` for input availability. `PromptReady` signals that the current generation completed optional prompt preparation. A question may arrive sooner, and older native libraries can answer without reporting this signal. Do not wait for it to enable the UI. Microphone and camera access remain separate actions.

If you supply your own Android speech input, create `PocketEar` on the Unity thread after offline voice opt-in, call `WarmAsync()` while the scene loads and await it before `Transcribe(pcm)`. The warmup worker only initializes the local recognizer. It shares the recognizer lock with transcribe and dispose. Keep the same instance for the first turn, handle unavailable packs and dispose it after the pending operations finish. The museum's built-in Dictate flow already owns a separate worker. Do not create a second recognizer for that flow.

Measure launch, panel rendering, input availability, prompt preparation and first voice separately. Use a device clock for launch and record whether the installation and filesystem caches are cold. A Unity end-of-frame marker indicates rendering work and an AudioSource playback state indicates scheduled sound. Verifying actual display and sound requires independent capture.

## Verify Android packaging

Run `python3 tools/pocket/check_apk.py /path/to/player.apk --ears` on the final ARM64 APK. Omit `--ears` for a build without dictation. The check verifies the offset and hash of the uncompressed GGUF, required runtime symbols, speech files, notices and alignment of the Pocket ELF libraries. Also use Android's zipalign and apksigner for the whole package. These checks cover packaging only.

### Keep the Android model eligible for memory mapping

An uncompressed GGUF can still take the buffered path if the local ZIP payload offset is not divisible by 64. That makes the process allocate and copy the model at launch. Use the final signed APK for verification because signing can rewrite alignment. Keep the independent 16 KiB native-library page alignment check.

For private QA, use a fresh output name. The helper checks the original signer against the standard local Android debug key, preserves that identity, compares the contents of every application payload and checks the signed result. It does not install or publish the APK. Set `ANDROID_NDK_HOME` as for staging and put the JDK and Android build-tools 36.1.0 on `PATH`.

```bash
python3 tools/pocket/align_debug_apk.py player.apk player-aligned.apk
python3 tools/pocket/check_apk.py player-aligned.apk --ears --require-mmap
```

To test the compression cost separately, pass `--store-startup` to the debug
helper. It stores early manager, scene and resource entries without compression
and preserves all other payload compression modes. It verifies the SHA-256
of every uncompressed payload. Budget extra disk space for the larger APK
and temporary files. The default keeps the existing layout policy.

For a separately signed distribution APK, use the existing signing pipeline. Run `zipalign -P 16 64 unsigned.apk aligned.apk` before signing, pass `--alignment-preserved true` to a supporting `apksigner sign`, and verify the final signed file with `zipalign -c -P 16 64` and `check_apk.py --require-mmap`. Store-generated split APKs can differ. Inspect the actual delivered APK before relying on alignment. The ordinary buffered path stays available for unaligned assets. Eligibility does not prove a mapped load or a latency bound. On Android, compare the APK mapping and native heap rows from `dumpsys meminfo -d` after a real first turn.

### Optional precompiled prompts for a private Android player

For a separate experiment on Apple Silicon, prepare both the CPU-only Mac and baseline Android ARM64 build trees with the pinned web repository's native build scripts. Use the same clean llama.cpp sources and fresh build directories. The `compile_guide.py` helper consumes a trusted local QA APK generated by the existing Unity build. Use a player containing the same guide catalog and safety prompt. Set `LLAMA_CPP_DIR`, `ANDROID_NDK_HOME`, and put `apksigner` on `PATH`.

```bash
bash "$native/build-macos.sh" "$OUT/mac-host"
bash "$native/build-android.sh" "$OUT/android-arm64"
python3 tools/pocket/compile_guide.py --native "$native" --model "$MODEL" \
  --apk player.apk --host "$OUT/mac-host/mac" --device "$OUT/android-arm64" \
  --out "$OUT/compiled" --test-guides
```

For a separate Android QA comparison, add `--bound-prefetch` and choose a fresh output directory. This builds one source-pinned loader object in a temporary directory and links it before the static library. The APK mapping keeps its original offsets. The loader excludes the surrounding archive from eager reads when at least 1 MiB lies outside the tensor span on either side. Existing lazy ranges stay intact. The source tree, host compiler and normal player build are unchanged. Run `python3 tools/pocket/test_bound_prefetch.py` to check range handling and pin rejection. Validate the installed candidate using the matching provenance and APK alignment check. Measure process startup, actual file residency and time to first scheduled audio separately. Device and host caches can survive a force stop.

In a fresh Avatar checkout stage the Android player with `--library "$OUT/compiled/libpocket_native.so"` in place of the baseline library. Keep the original notices. Build, align and check the actual signed package.

```bash
python3 tools/pocket/align_debug_apk.py candidate.apk aligned.apk
python3 tools/pocket/check_apk.py aligned.apk --ears --require-mmap \
  --guide "$OUT/compiled/provenance.json"
```

The builder embeds the token prefix common to **every** shipped launch instruction. No user question, pending response or conversation state is an input. It also disables the CPU backend's optional weight repacking so the model can be read from its aligned signed mapping. This may trade steady-state generation throughput for faster loading. The native extension and the two compile flags are opt-in. An ordinary Pocket library continues to do full runtime preparation.

The chat worker still prepares the selected guide's current prompt. On a fresh context, the library accepts its own compiled state only for a strict token-for-token prefix and decodes the remainder. Changed instructions and a failed restore use full preparation. Use `--qa-trace` only on a private emulator build to log the restored byte count without tokens or text. Time the actual interactive panel and final selected prompt separately. Keep compilation outputs private and rebuild for every runtime, model, catalog or prompt change. The serialized state depends on the pinned native implementation. Keep this library paired with the verified model in the signed app. Do not feed it alternate models.

## Test locally

Run `python3 tools/pocket/test_apk_alignment.py` for the host-side alignment and signer checks.

Run the Android launch handoff test with a host C compiler and JDK. Select the JDK platform include directory for your system. The test supplies a fake native model to cover concurrent adoption, ownership transfer, expiry, failed open and mismatched path or CPU count. APK timing requires a separate player test.

```bash
cc -std=c11 -D_DARWIN_C_SOURCE -D_DEFAULT_SOURCE -pthread -I"$JAVA_HOME/include" \
    -I"$JAVA_HOME/include/$(uname -s | tr '[:upper:]' '[:lower:]')" tools/pocket/test_launch.c -o "$OUT/test_launch"
"$OUT/test_launch"
```

1. With networking off, select **Settings → Visit → Pocket → Start on this device**. The guide stops, the panel opens and the model loads on a worker thread. The camera, microphone and bridge start off. Model loading prepares the default guide prompt. Android balances inference against rendering with up to three worker threads. XR users can fill the field with the two prompt buttons and press **Ask local**.
2. Ask a general question, then ask a related follow-up. Try **Stop** mid-response, **Reset chat**, a different portrait and **Back to tour**. Reset, portrait changes and closing the panel invalidate prior output. Stopping an active generation clears its history.
3. Check spoken words against the captions. The pack uses 38 credited still portraits. Android includes two offline US English voices, SLT and RMS. Switch voice using the Voice button. Each reply plays through the scene's Unity audio mixer. Missing audio falls back to captions. Apple uses installed voices. If dictation is included, tap **Dictate** to ask for microphone access, then tap it after granting access. Tap **Finish** to review a local draft, or **Stop** to discard. Capture ends after 12 seconds. Only **Ask local** submits the text. This test requires user consent and a microphone. An automated PCM test does not verify an actual headset microphone. The separate local bridge provides animated portraits and photo questions.
4. Compare first install, process restart and subsequent turns. Measure launch to interactive, question to first generated phrase and question to audible speech separately. A reply marked **Museum label** comes from a curated exhibit description. Exclude it from generative model timings.
5. Run Unity Edit Mode `PocketAvatarTests` and Play Mode `PocketLocalChatTests`. For a separate Mac check with .NET 8, run `python3 tools/pocket/smoke.py /path/to/libpocket_native.dylib "$MODEL"`. This uses the real C# worker and includes native generation, follow-up, cancellation and a character switch. For voice coverage, link the Mac Flite static archive with `xcrun clang -O3 -dynamiclib tools/pocket/PocketSpeech.c "$OUT/speech/macosx/libpocket_speech.a" -o "$OUT/libpocket_speech.dylib"` and pass the resulting dylib as the third argument to smoke.py. The test also checks samples for both voices and drops a canceled request. It exercises neither the player UI nor physical audio output.

The app includes its fixed Unity safety prompt on each model call. This experimental local path has no server-side reply checker. Verify policy and device-specific safety behavior before distribution. Never count a cross-compiled plugin or the Mac harness as headset validation.

**Talking avatar by [Steve Darlow](https://darlow.me), [Pocket Avatar](https://github.com/kerpopule/pocket-avatar).**

### Auditing recognizer preload on Android

For a trace build that emits the PocketQA speech markers, add
`--require-speech-handoff` to `cold_gate.py`. The checker requires exactly
one each of `speech-begin`, `speech-loaded` and `speech-adopted` in that order
before `ear-ready` and `heard`. A `speech-lazy` fallback fails the check even
if it happened to meet the latency target. Baseline players without these
diagnostic markers use the default checks. This verifies reuse in a fresh
process. Proving a full disk miss also requires independent file residency
evidence across the guest and host.
