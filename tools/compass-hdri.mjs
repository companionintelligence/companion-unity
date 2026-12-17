// Use the Compass camera simulator's tone mapper without importing any source photos into Unity.
import { mkdirSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [compass, garden, square, night] = process.argv.slice(2);
const output = process.env.COMPASS_HDR_DIR;
if (!compass || !garden || !square || !output) {
  throw new Error('Set COMPASS_HDR_DIR and pass a Companion-Compass checkout, a garden EXR and a square EXR.');
}
const decoder = resolve(compass, 'tests-e2e/ar-sim/panorama.ts');
const { readPanorama } = await import(pathToFileURL(decoder).href);
mkdirSync(output, { recursive: true });
const scenes = [
  [garden, 'symmetrical_garden_02.rgb', -0.1],
  [square, 'buikslotermeerplein.rgb', 0],
];
if (night) scenes.push([night, 'night.rgb', -2.3]);
for (const [source, name, exposure] of scenes) {
  const texture = readPanorama(source, exposure);
  if (texture.width !== 4096 || texture.height !== 2048) throw new Error('Expected a 4096 × 2048 panorama');
  writeFileSync(resolve(output, name), texture.pixels, { flag: 'wx' });
}
