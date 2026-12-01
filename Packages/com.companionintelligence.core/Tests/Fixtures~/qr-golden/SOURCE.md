# Where these files come from

`golden.txt` holds QR Code module matrices made by Project Nayuki's QR Code generator (MIT), TypeScript version, as
Companion-Scan vendors it unchanged in `src/third-party/qrcodegen/qrcodegen.ts` (git blob
`6959a5959ef407fd2a89deb00ce192a38f06b663`, last changed in Companion-Scan's "feat(viewer): add QR codes to the world
share menu (#214)", `23b401b`). `Tests/Editor/QrCodeTests.cs` checks the C# port (`Runtime/Shared/Qr/QrCode.cs`)
against every module of every vector.

`generate.mjs` wrote it on 2026-11-30, run with Node 26.13.1 from a Companion-Scan checkout at `d294eb1`:

```
node <this folder>/generate.mjs <Companion-Scan checkout>
```

It loads the encoder through Companion-Scan's own `scripts/lib/qr-code-compiled.mjs`, which compiles the TypeScript with
the checkout's TypeScript compiler (6.0.3) into a temporary folder, imports it, and removes the folder: Node 26 strips
types but cannot run the file's namespaces as they are. Nothing in the checkout is written.

Every vector is byte mode, from the text's UTF-8 bytes (the port's only mode), encoded with
`QrCode.encodeSegments([QrSegment.makeBytes(bytes)], ecl, 1, 40, mask, boostEcl)`:

| Vectors | What they cover |
| --- | --- |
| `hello-world-m`, `verification-uri-m` | The two named in the task: `HELLO WORLD` and `https://scan.example.org:5173/authenticate/device?user_code=WDJBMJHT`, level M, no boost (versions 1 and 5) |
| `hello-world-m-boost`, `verification-uri-m-boost` | Nayuki's default boost (M becomes Q for the first) |
| `hello-world-l`, `-q`, `-h` | The other levels |
| `hello-world-m-mask0` to `-mask7` | Every mask pattern, forced, with its format bits |
| `utf8-m` | Non-ASCII text |
| `version-7-m`, `version-10-m` | The version bits; version 10 filled exactly (213 bytes, no pad bytes), six alignment patterns, five blocks |

| File | SHA-256 (LF line ends) |
| --- | --- |
| `golden.txt` | `59d91771d6b1529ff28d13cd0dd1c0233601b723cc2a081c676899c78e92cdaa` |

`QrCodeTests.GoldenSha256` checks the sum (after turning CRLF into LF, so a Windows checkout passes too), so a hand edit
fails. To change the vectors, edit `generate.mjs`, run it again, and update the sum here and in that test.

The folder name ends in `~`, so Unity does not import it: the tests read the files from disk (`Support/QrGolden.cs`).
