# Shared geodesy test vectors

Compass computes distances, bearings, local east-north-up positions and the magnetic declination in TypeScript
(`src/utils/geo.ts`, `src/utils/enu.ts`, `src/utils/declination.ts`). The native apps compute the same things in
Kotlin (Companion-Compass-XR) and Swift (Companion-Compass-iOS). These files hold the expected values in plain JSON, so
that every implementation is held to the same numbers. `tests/geoVectors.test.ts` and `tests/declination.test.ts`
read them. The Kotlin and Swift test suites can read the same files when they take them up.

## Files

| File | What | Cases | Source |
| --- | --- | --- | --- |
| `distances.json` | Great-circle distance on a sphere of radius 6,371,000 m (the haversine formula) | 10 | Computed |
| `bearings.json` | Direction of a point in the tangent frame of another, on WGS-84, both at height 0 | 43 | Computed |
| `ecef.json` | Earth-centred, earth-fixed coordinates of a geodetic point | 6 | Computed |
| `enu.json` | East, north and up of a point from another, heights included | 8 | Computed |
| `wmm2025.json` | The WMM2025 field: X, Y, Z, H, F, inclination and declination | 12 | NOAA's published test table |

Each file is one JSON object:

- `schema` is `companion-compass/geo-vectors/1`. A change of meaning gets a new number and a file beside the old one.
- `quantity` says what is computed, and `datum` or `conventions` give the units.
- `tolerance` is the largest difference a passing implementation may have, per quantity.
- `cases` holds the inputs and an `expected` object.

## Conventions

- Latitude and longitude are geodetic degrees on WGS-84 (a = 6,378,137 m, f = 1/298.257223563). Heights are metres
  above the ellipsoid, used as given: no geoid.
- A bearing is degrees clockwise from true north, in [0, 360). Compare two bearings by the smaller angle between them,
  not by subtraction: 359.9999999 and 0 are the same direction.
- `bearings.json` is the direction of `to` in the east-north-up frame at `from`: atan2(east, north) of `to`'s position
  in that frame. That is the direction the AR view draws a place in. A sphere's great-circle bearing differs from it
  by up to about 0.2 degrees, so an implementation of the great-circle formula fails these at long range.
- `distances.json` uses a sphere of radius 6,371,000 m, the radius Compass's `haversineDistance` uses. An
  implementation with the mean radius 6,371,008.8 m fails it beyond about 700 m. Companion-Compass-iOS's `Geo.swift`
  uses that radius today.
- In `wmm2025.json`, a date is a decimal year in UTC: 2027.5 is 2027-07-02T12:00:00Z. Height is in kilometres, and a
  longitude of 240 is 120 W, as NOAA writes them.

## Where the numbers come from

- **The computed files** come from `scripts/geo-vectors.mjs`: the WGS-84 constants and closed-form formulas, written
  apart from `src/`, which it never imports. A mistake in the app therefore cannot also be in what its tests expect.
  - Values are rounded to 12 significant digits, far below every tolerance.
  - On 2026-11-25 every value was checked against a separate Python (float64) implementation of the same definitions.
    The largest differences were 0.03 mm for distances, 1e-9 degrees for bearings, 0.005 mm for ECEF and 2e-8 m for
    ENU. All of them are rounding, at least 20 times inside each tolerance.
- **`wmm2025.json`** is NOAA's table, transcribed. NOAA prints 0.1 nT and 0.01 degrees, so the tolerance is half of that.

To add a case, add it to the generator and run `node scripts/geo-vectors.mjs`. `node scripts/geo-vectors.mjs --check`,
which `tests/geoVectors.test.ts` runs, fails when a computed file is not what the generator writes, so these files are
never edited by hand.

## Reading them from another repository

Copy this folder at a known commit and say which one in the copy. Read the JSON with the language's own parser, and
check `schema` before anything else. The TypeScript tests show the comparisons: an absolute difference per number,
the smaller angle for bearings, and `tolerance` from the file, never from the test.
