# Change and release evidence

Record the tested commit, Unity version, product and target in the PR. Use
shareable or synthetic scenes and inputs when collecting evidence.

| Change | Evidence |
| --- | --- |
| Runtime code, asset pipeline or scene | Link the relevant Unity EditMode results and name any play-mode or target-runtime checks run separately. |
| Compass XR behavior | Record the authorized device, exact artifact and observed interaction. Identify simulator, emulator and editor coverage separately. |
| Native package | Link the [Unity workflow](../.github/workflows/unity.yml). Record whether EditMode ran, the platform, build number, archive digest, signing or installation checks, and any skipped targets. |

Use the [build guide](../Assets/Build/README.md) to identify the build target.
For a release, record the intended installation or store target, approval, and
previous known-good build.
