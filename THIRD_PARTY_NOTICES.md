# Third-party code in this repository

Code and content by others that is copied or ported into this repository, or fetched into its builds, with its licence.
Every app carries the notices of what is in it, which Compass and Avatar show under Settings > Licences:
`ThirdPartyNoticesWriter` (`Assets/Build/Editor`) lists them for each build. Add an entry here and there whenever
third-party code or content is added.

## Copied or ported

| Code | Where | Licence | From |
| --- | --- | --- | --- |
| Astronomy Engine | [C# source with license](Assets/Apps/Compass/Scripts/Layers/Vendor/astronomy.cs) | MIT © Don Cross | [cosinekitty/astronomy](https://github.com/cosinekitty/astronomy/blob/865d3da7d8112bbc7911238052c6af4aaf877181/source/csharp/astronomy.cs) |
| SGP4 | [SGP4.cs, ElsetRec.cs and TLE.cs](Assets/Apps/Compass/Scripts/Layers/Vendor/) | [Unlicense](Assets/Apps/Compass/Scripts/Layers/Vendor/SGP4-LICENSE.txt) | [aholinch/sgp4](https://github.com/aholinch/sgp4/tree/552cb1489a52c3023ae70cb6c7e239e84c5950fe/src/csharp) |
| Star positions | [LayerSky.cs](Assets/Apps/Compass/Scripts/Layers/LayerSky.cs) | CC BY | Adapted from the [IAU Catalog of Star Names](https://github.com/mirandadam/iau-starnames/blob/master/catalog_data/IAU-CSN.txt) via Companion Compass. The selection uses J2000 coordinates. |
| Microsoft Rocketbox's Female Adult 07, the guide June | `Assets/Apps/Avatar/Bay07` and `Assets/Apps/Avatar/Museum` | [MIT](Assets/Apps/Avatar/Bay07/NOTICE.txt) © Microsoft | [microsoft/Microsoft-Rocketbox](https://github.com/microsoft/Microsoft-Rocketbox), converted by ch-bas/rocketbox-threejs v0.1.3 |
| Project Nayuki's QR Code generator, ported to C# | `Packages/com.companionintelligence.core/Runtime/Shared/Qr/QrCode.cs` | MIT | The TypeScript version (`nayuki/QR-Code-generator`, `typescript-javascript/qrcodegen.ts`) as Companion-Scan vendors it unchanged in `src/third-party/qrcodegen/` |

## Fetched for the builds

Unity's package manager fetches these. Each package holds its licence. Unity's own packages carry theirs too and are not
listed, except where they are another's library.

| Code | In | Licence | From |
| --- | --- | --- | --- |
| uLipSync | Avatar | MIT © hecomi | [hecomi/uLipSync](https://github.com/hecomi/uLipSync) |
| UniVRM | Avatar; Scan and Compass have its glTF shaders | MIT © ousttrue and the VRM Consortium, its MToon shader MIT © Masataka SUMI | [vrm-c/UniVRM](https://github.com/vrm-c/UniVRM) |
| Unity glTFast | Avatar | Apache 2.0 © Unity Technologies and the glTFast authors | `com.unity.cloud.gltfast` |
| Newtonsoft.Json | Scan and Compass | MIT © James Newton-King | `com.unity.nuget.newtonsoft-json` |
| OpenXR loader | Headset builds | Apache 2.0 © The Khronos Group | `com.unity.xr.openxr` |
| Google ARCore | Android phones | [Google APIs Terms of Service](https://developers.google.com/terms/) © Google | `com.unity.xr.arcore` |
| Valve OpenXR Utilities | Compass on Steam Frame | In its package | [ValveSoftware/Unity](https://github.com/ValveSoftware/Unity) |

## Headset QR reader

Quest 3 and XREAL Aura Scan and Compass builds use [ZXing Core 3.5.3](https://github.com/zxing/zxing/tree/zxing-3.5.3/core)
through Gradle. Copyright ZXing authors. [Apache License 2.0](tools/android/pairing/ZXing-LICENSE.txt), with its
[notice](tools/android/pairing/ZXing-NOTICE.txt).

## AndroidX and Kotlin

Unity's GameActivity, which the headset builds use, brings AndroidX's libraries through Gradle, and with them Kotlin's
standard library and coroutines, JetBrains' annotations and Guava's ListenableFuture. All are under the
[Apache License 2.0](tools/android/java-libraries/Apache-2.0.txt); their copyright lines are in the
[notice](tools/android/java-libraries/NOTICE.txt). The phone builds use the classic activity and have none of them.

## QR Code generator (Project Nayuki)

Ported 2026-11-30 for the Companion Account's sign-in page, which shows the QR code of the approval address. The port
keeps byte mode, all four error correction levels, versions 1 to 40, the automatic mask choice with its penalty score,
and the format and version bits; it leaves out the other segment modes. It is checked bit for bit against matrices the
TypeScript makes (`Packages/com.companionintelligence.core/Tests/Fixtures~/qr-golden/`). The notice below is also at the
top of the C# file.

```
QR Code generator library (TypeScript)

Copyright (c) Project Nayuki. (MIT License)
https://www.nayuki.io/page/qr-code-generator-library

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:
- The above copyright notice and this permission notice shall be included in
  all copies or substantial portions of the Software.
- The Software is provided "as is", without warranty of any kind, express or
  implied, including but not limited to the warranties of merchantability,
  fitness for a particular purpose and noninfringement. In no event shall the
  authors or copyright holders be liable for any claim, damages or other
  liability, whether in an action of contract, tort or otherwise, arising from,
  out of or in connection with the Software or the use or other dealings in the
  Software.
```
