# Where these files come from

Copied unchanged from `companion-compass` (local `Companion-Compass/`), folder `tests/fixtures/geo-vectors/`, at
commit `b4b698d04bad0997926bc0135bbdef7b0aa2b7ae` on main ("Phase 1: green e2e, iOS package pins, notices and
privacy manifest, shared geo vectors, device docs (#126)", 2026-11-25), as the README there asks: "Copy this folder
at a known commit and say which one in the copy".

The first copy came from `f06f531`, on the compass-setup session's branch `phase1/compass` before #126 squash-merged
it. That branch is gone, so the copy is pinned to the merge on main instead; all six files are byte-identical in both
(checked 2026-11-26).

SHA-256 of each file as copied:

| File | SHA-256 |
| --- | --- |
| `README.md` | `12ae810b8cc9331182dcb1c9b5c8f504340cf03e244c158bdbd012ac58066b9d` |
| `distances.json` | `11973ea1dfad42d4071d9a5706bbe06bfba1e33595a18b2cad282830a1a190e0` |
| `bearings.json` | `f04dc664fe2a24a2d32a5d47476793ed8aa56cf60ce0d565273f0eeb420c3f00` |
| `ecef.json` | `6ef582cb526752b8037b8d56131b6927ea4223b7d955fa92b66a3d174e899ee4` |
| `enu.json` | `57e99fd594c6b13e4ce5664621184961ce06966ddde0299bc88e6a6b29a428b9` |
| `wmm2025.json` | `c45b645820f0920ca49c6859bc17739abd0b0bff8928936c2843c4bfb761d0ba` |

`Tests/Editor/GeoVectorTests.cs` checks these sums, so a hand edit here fails. To take a newer copy, copy the
folder at the new commit, then update the commit and the table here and in that test.

The folder name ends in `~`, so Unity does not import it: the tests read the files from disk.
