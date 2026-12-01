// Writes the golden QR matrices that Tests/Editor/QrCodeTests.cs checks the C# port (Runtime/Shared/Qr/QrCode.cs)
// against, bit for bit. The matrices come from Project Nayuki's qrcodegen.ts (MIT) as Companion-Scan vendors it
// (src/third-party/qrcodegen/), loaded through Companion-Scan's own loader, scripts/lib/qr-code-compiled.mjs, which
// compiles the TypeScript first (Node 26 has no mode that runs its namespaces as they are).
//
//   node generate.mjs <Companion-Scan checkout> [<output folder>]
//
// Run it with Node 26 from the Companion-Scan checkout, which has the TypeScript compiler the loader imports. It only
// reads that checkout; the loader compiles into the system's temporary folder and removes it. The output is
// golden.txt beside this script unless another folder is given. SOURCE.md records the run that made the committed file.

import { writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const scanRoot = process.argv[2]
if (!scanRoot) {
  console.error('usage: node generate.mjs <Companion-Scan checkout> [<output folder>]')
  process.exit(2)
}
const outDir = process.argv[3] ? resolve(process.argv[3]) : dirname(fileURLToPath(import.meta.url))
const loader = await import(pathToFileURL(join(resolve(scanRoot), 'scripts', 'lib', 'qr-code-compiled.mjs')).href)
const { qrcodegen } = await loader.loadCompiledQrCode()
const { QrCode, QrSegment } = qrcodegen
const Ecc = QrCode.Ecc
const eccByName = { L: Ecc.LOW, M: Ecc.MEDIUM, Q: Ecc.QUARTILE, H: Ecc.HIGH }
const eccName = (ecc) => Object.keys(eccByName).find((k) => eccByName[k] === ecc)

const uri = 'https://scan.example.org:5173/authenticate/device?user_code=WDJBMJHT'
// Byte mode only (the port's mode), from the text's UTF-8 bytes, as the C# port takes them.
const vectors = [
  { name: 'hello-world-m', text: 'HELLO WORLD', ecc: 'M', boost: false, mask: -1 },
  { name: 'verification-uri-m', text: uri, ecc: 'M', boost: false, mask: -1 },
  // Nayuki's default raises the level while the data still fits the version: M becomes Q here.
  { name: 'hello-world-m-boost', text: 'HELLO WORLD', ecc: 'M', boost: true, mask: -1 },
  { name: 'verification-uri-m-boost', text: uri, ecc: 'M', boost: true, mask: -1 },
  { name: 'hello-world-l', text: 'HELLO WORLD', ecc: 'L', boost: false, mask: -1 },
  { name: 'hello-world-q', text: 'HELLO WORLD', ecc: 'Q', boost: false, mask: -1 },
  { name: 'hello-world-h', text: 'HELLO WORLD', ecc: 'H', boost: false, mask: -1 },
  // Every mask pattern, forced, with its format bits.
  ...[0, 1, 2, 3, 4, 5, 6, 7].map((mask) => ({ name: 'hello-world-m-mask' + mask, text: 'HELLO WORLD', ecc: 'M', boost: false, mask })),
  // Non-ASCII text: its UTF-8 bytes.
  { name: 'utf8-m', text: 'Grüße aus Köln, Zoë 🙂', ecc: 'M', boost: false, mask: -1 },
  // Versions 7 and up carry version bits. 121 bytes is version 7 at M (it holds 107 to 122); 213 bytes fills version 10
  // at M exactly (no pad bytes), which has six alignment patterns and five blocks.
  { name: 'version-7-m', text: uri + '&device_name=Meta%20Quest%203&device_platform=Android', ecc: 'M', boost: false, mask: -1 },
  { name: 'version-10-m', text: uri + '&' + 'abcdefghijklmnopqrstuvwxyz0123456789'.repeat(4), ecc: 'M', boost: false, mask: -1 },
]

const lines = [
  '# Golden QR matrices from Project Nayuki\'s qrcodegen.ts (MIT), as Companion-Scan vendors it. Written by generate.mjs;',
  '# do not edit by hand (SOURCE.md has the run and the checksum). Each vector is byte mode from the text\'s UTF-8 bytes.',
  '# Rows run from the top (y = 0); in each row "#" is a dark module and "." a light one, from x = 0.',
]
for (const v of vectors) {
  const bytes = Array.from(new TextEncoder().encode(v.text))
  const seg = QrSegment.makeBytes(bytes)
  const qr = QrCode.encodeSegments([seg], eccByName[v.ecc], 1, 40, v.mask, v.boost)
  lines.push('', 'vector ' + v.name, 'text ' + v.text, 'ecc ' + v.ecc, 'boost ' + v.boost, 'mask ' + v.mask,
    'version ' + qr.version, 'result-ecc ' + eccName(qr.errorCorrectionLevel), 'result-mask ' + qr.mask, 'size ' + qr.size)
  for (let y = 0; y < qr.size; y++) {
    let row = ''
    for (let x = 0; x < qr.size; x++) row += qr.getModule(x, y) ? '#' : '.'
    lines.push(row)
  }
  lines.push('end')
  console.log(v.name.padEnd(26) + ' version ' + String(qr.version).padStart(2) + ' ecc ' + eccName(qr.errorCorrectionLevel) + ' mask ' + qr.mask + ' (' + bytes.length + ' bytes)')
}
const out = join(outDir, 'golden.txt')
writeFileSync(out, lines.join('\n') + '\n')
console.log('wrote ' + out)
