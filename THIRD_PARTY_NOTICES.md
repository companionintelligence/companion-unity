# Third-party code in this repository

Code written by others that is copied or ported into this repository, with its licence. Packages that Unity's package
manager fetches (Unity's own, and git packages such as uLipSync in `Packages/manifest.json`) are not copied here and
carry their own licences. Add an entry whenever third-party code is vendored or ported.

| Code | Where | Licence | From |
| --- | --- | --- | --- |
| Astronomy Engine | [C# source with license](Assets/Apps/Compass/Scripts/Layers/Vendor/astronomy.cs) | MIT © Don Cross | [cosinekitty/astronomy](https://github.com/cosinekitty/astronomy/blob/865d3da7d8112bbc7911238052c6af4aaf877181/source/csharp/astronomy.cs) |
| SGP4 | [SGP4.cs, ElsetRec.cs and TLE.cs](Assets/Apps/Compass/Scripts/Layers/Vendor/) | [Unlicense](Assets/Apps/Compass/Scripts/Layers/Vendor/SGP4-LICENSE.txt) | [aholinch/sgp4](https://github.com/aholinch/sgp4/tree/552cb1489a52c3023ae70cb6c7e239e84c5950fe/src/csharp) |
| Star positions | [LayerSky.cs](Assets/Apps/Compass/Scripts/Layers/LayerSky.cs) | CC BY | Adapted from the [IAU Catalog of Star Names](https://github.com/mirandadam/iau-starnames/blob/master/catalog_data/IAU-CSN.txt) via Companion Compass. The selection uses J2000 coordinates. |
| Project Nayuki's QR Code generator, ported to C# | `Packages/com.companionintelligence.core/Runtime/Shared/Qr/QrCode.cs` | MIT | The TypeScript version (`nayuki/QR-Code-generator`, `typescript-javascript/qrcodegen.ts`) as Companion-Scan vendors it unchanged in `src/third-party/qrcodegen/` |

## Headset QR reader

Quest 3 and XREAL Aura Compass builds use [ZXing Core 3.5.3](https://github.com/zxing/zxing/tree/zxing-3.5.3/core)
through Gradle. Copyright ZXing authors. [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0).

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

## Computer Museum

The Unity museum includes Microsoft Rocketbox guests and a walk cycle. See [source and modifications](Assets/Apps/Avatar/Museum/NOTICE.txt) and the [MIT license](Assets/Apps/Avatar/Bay07/NOTICE.txt).
