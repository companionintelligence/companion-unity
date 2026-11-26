#!/usr/bin/env python3
"""Writes Runtime/Magnetic/WmmCoefficients2025.cs from Companion-Compass's src/utils/wmm2025-coefficients.ts.

    python3 -I gen-wmm.py <path to wmm2025-coefficients.ts> <path to WmmCoefficients2025.cs>

For WMM2030, point it at the new TypeScript table (Companion Scan's scripts/gen-wmm-coefficients.mjs writes one from
NOAA's WMM.COF), change the names and years below, and replace NOAA's test rows in the shared vectors.
"""
import re
import sys

src, out = sys.argv[1], sys.argv[2]
text = open(src, encoding='utf-8').read()
rows = re.findall(r'^\s*\[(\d+), (\d+), (-?[\d.]+), (-?[\d.]+), (-?[\d.]+), (-?[\d.]+)\],\s*$', text, re.M)
assert len(rows) == 90, len(rows)
sha = re.search(r"WMM_SOURCE_SHA256 = '([0-9a-f]{64})'", text).group(1)
body = "\n".join(
    "            {}, {}, {}, {}, {}, {},".format(*[('0.0' if v == '-0.0' else v) for v in row]) for row in rows)
cs = f'''// Generated from Companion-Compass src/utils/wmm2025-coefficients.ts (90 rows), which Companion Scan's generator
// wrote from NOAA's WMM.COF with SHA-256 {sha}.
// Regenerate rather than edit: Tests~/DotNet/gen-wmm.py.
//
// Notice (17 U.S.C. 403): this package includes the coefficients of the World Magnetic Model, which the U.S. National
// Geospatial-Intelligence Agency and the U.K. Defence Geographic Centre produce and NOAA's National Centers for
// Environmental Information (NCEI) distributes. NCEI says the WMM source code is in the public domain and not licensed
// or under copyright. These coefficients are U.S. Government material and are not subject to copyright protection.
// Source: https://www.ncei.noaa.gov/products/world-magnetic-model

namespace Companion.Geo.Magnetic
{{
    /// <summary>
    /// World Magnetic Model WMM-2025: degree and order 12, epoch 2025.0, valid from 2025-01-01 to, not including,
    /// 2030-01-01. Each row is n, m, g, h (nT at the epoch), then gDot, hDot (nT per year).
    /// </summary>
    public static class WmmCoefficients2025
    {{
        public const string ModelName = "WMM-2025";
        /// <summary>The date on the coefficient file's header line, mm/dd/yyyy.</summary>
        public const string FileDate = "11/13/2024";
        /// <summary>The decimal year the g and h values are for.</summary>
        public const int Epoch = 2025;
        /// <summary>The first decimal year the model is not valid for.</summary>
        public const int ValidUntil = 2030;
        /// <summary>SHA-256 of the coefficient file the rows were read from.</summary>
        public const string SourceSha256 = "{sha}";
        public const int RowCount = 90;
        public const int ColumnCount = 6;

        /// <summary>The rows, flattened: row i is entries 6i to 6i + 5.</summary>
        internal static readonly double[] Rows =
        {{
{body}
        }};
    }}
}}
'''
open(out, 'w', encoding='utf-8', newline='\n').write(cs)
print("wrote", len(rows), "rows")
