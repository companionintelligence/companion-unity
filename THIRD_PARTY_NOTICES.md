# Third-party code in this repository

Code written by others that is copied or ported into this repository, with its licence. Packages that Unity's package
manager fetches (Unity's own, and git packages such as uLipSync in `Packages/manifest.json`) are not copied here and
carry their own licences. Add an entry whenever third-party code is vendored or ported.

| Code | Where | Licence | From |
| --- | --- | --- | --- |
| Project Nayuki's QR Code generator, ported to C# | `Packages/com.companionintelligence.core/Runtime/Shared/Qr/QrCode.cs` | MIT | The TypeScript version (`nayuki/QR-Code-generator`, `typescript-javascript/qrcodegen.ts`) as Companion-Scan vendors it unchanged in `src/third-party/qrcodegen/` |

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
