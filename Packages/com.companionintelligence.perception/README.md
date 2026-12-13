# Companion Perception

Detection through `POST /detect`, scene understanding and pins: one tag vocabulary, object tracks that fuse detections
across captures, and the scan extras v2 (a glTF `extras` block) with a v1 reader and a merge by object id.

## Layout

| Folder | Assembly | What |
| --- | --- | --- |
| `Runtime/Core` | `Companion.Perception` (no engine references) | `Geometry`, `Vocabulary`, `Tracking`, `Extras` (from companion-scan-unity #34), `Detection` (the `/detect` contract and the ray from a box into the room) and `Scene` (a session's extras document) |
| `Runtime/Unity` | `Companion.Perception.Runtime` (Editor and Scan builds) | `DetectionClient`, `SceneProbe`, `PinView`, `DetectionPinner`, `TagIcons` |
| `Tests/Editor` | `Companion.Perception.Tests` (EditMode, NUnit) | #34's 600 tests, and the detection tests |
| `Tests/PlayMode` | `Companion.Perception.Tests.PlayMode` (PlayMode) | `DetectionPinnerFolderTests`: a scan's folder on the device, its upload to the capture package's `MockScanServer` |
| `Tests~/DotNet` | (not imported by Unity) | Runs `Tests/Editor` with `dotnet`, outside Unity |
| `Documentation~` | | `CONTRACT.md` and `scan-extras.v2.schema.json`, from #34 |

`Runtime/Core` keeps #34's rules, which `RuntimeRulesTests` checks: no UnityEngine reference, no static mutable state, no
clock and no random numbers. Its dependencies are Newtonsoft.Json (`com.unity.nuget.newtonsoft-json`) and the capture
package's engine-free core (`Companion.Capture`), for the frame's pose and pinhole.

## Where the code comes from

- **companion-scan-unity #34** (local `CI-Spatial-Unity/`, `e7e6ba5`, `Packages/com.companion.spatial`): the whole
  package, copied unchanged except for its names. Namespace `Companion.Spatial` is `Companion.Perception` (so
  `Companion.Spatial.Vocabulary` is `Companion.Perception.Vocabulary`, and so on), the assembly is
  `Companion.Perception`, the tests' environment variable is `COMPANION_PERCEPTION_PACKAGE`, and the Runtime folder is
  `Runtime/Core`. A change made there ports here by the same renames.
- **Companion-Scan `scripts/grounding_dino_server.py`** (#315): the `/detect` request, reply and errors, and its limits.

## Detection

`DetectService` is the contract of the Grounding DINO service, at the app's `CompanionService.Detection` address:

```
POST /detect  {"prompt": "chair . table .", "threshold": 0.3, "text_threshold": 0.25, "max_detections": 50, "image_base64": "..."}
  -> {"frame_width": 1280, "frame_height": 720, "detections": [{"label": "chair", "confidence": 0.61, "bbox": [x, y, w, h]}], ...}
```

The route is `/detect`, not `/v1/detect`: nothing on the tailnet serves `/v1/detect`, and the Scan server answers it with
404. `bbox` is in pixels of the frame as sent, from the top left. `RequestJson` refuses what the service would refuse (an
empty prompt, more than 40 phrases or 1,000 characters, a threshold outside 0 to 1, more than 200 detections),
`TryParseReply` reads a reply and counts the entries it cannot use, and `DescribeError` reads the service's
`{"error": ...}`. `DefaultPrompt` is the Unity scanner's 26 classes (companion-scan-unity's GDino preset); every one is a
tag of the vocabulary.

`DetectionRay` turns a box into a ray: through the box centre, from the camera's own pose (Unity's convention: the camera
looks down +Z with +Y up, and v runs down the image), with the frame's pinhole rescaled if the service decoded the image
at another size. Where the ray meets the room is the engine's job (an AR raycast, or a collider); `ToDetection3D` then
gives the `Detection3D` that `TrackTable.Update` takes.

## What a scan uploads (`Runtime/Core`: `Facts`, `Scene`, `Tagging`, `Export`)

These follow Companion-Scan's wire conventions for the 0.2.2 test release, so the Spatial Editor shows a Unity scan as
it shows a web one:

- **`Detection/InferService`**: the Scan server's own vision model, `POST /infer` (multipart `image`). The reply is a
  list (or `{detections}`) of `{label, bbox [x1, y1, x2, y2] in 0..1, confidence, description, attributes?}`; labels are
  Companion-Scan's words (sofa, tv), which the export keeps; the tracker still folds them with its own vocabulary.
  503 `model-loading`, 502, 504 and no response are worth a later frame; 400, 413 and `model-failed` are not.
- **`Facts`**: Companion Memory's physical facts (`ObjectFacts`: name, category, brand, condition, colours, materials,
  composition, length, width and height in mm, mass in g, volume in mL, value), a port of Companion-Scan's
  `src/shared/object-facts.ts`: `FactsNormalizer` reads the model's words ("200 x 90 x 85 cm", "about 12 kg") the way
  the web does, `ObjectFacts.FromBox` gives a measured box's sizes, and `SourcedFacts` merges by source, a person over a
  measurement over the model. `FactsText` is the editor's one-line summary. After Scan's 17 keys come Memory's other
  fields (`purchasePrice`, `quantity`, `acquiredAt`, `acquisitionMethod`, `acquiredFrom`, `manufacturedAt`,
  `expiresAt`, in Memory's names): the Scan server's `readFacts` leaves keys it does not know, so they travel in the
  GLB's extras and the sidecar for Memory. A fact a person cleared stays empty (`SourcedFacts.ClearedByUser`): the
  model saying it again does not bring it back.
- **`Scene`**: `SceneLabels` ports `src/shared/scene-labels.ts` (COUCH is sofa, SCREEN is tv, STORAGE is cabinet).
  `SceneGraph` holds the room in the scan frame, the contract's `ScenePlane` (the normal on the pose's +Y, the outline
  in the pose's x and z, and in the scan frame), `SceneVolume` (made upright: size.y is the height) and `SceneMesh`;
  `SummaryJson` is the sidecar's `sceneGraph`. `ScanCoordinates` is the mirror into the scan frame: (x, y, -z), and a
  mesh's triangles turned over so their front faces stay front in glTF.
- **`Tagging/TagBook`**: every object of a scan, from vision tracks, Space Setup volumes and a person's hand. Renaming
  keeps the model's label as `aiLabel`; a person's (or confirmed) label is never replaced by a later detection; a
  deleted object stays deleted; a track whose hit falls inside a volume of its kind is adopted onto it. The scan's own
  tags take a person's change while `Recording` is true or `Resavable` is true (the scanner keeps both in step with
  the capture: `Resavable` is true from Stop, once the scan is on the server, until the next Start or a withdrawal,
  when `ScanCapture.ResaveScan` sends the changed scan again); otherwise they take none, since Stop has uploaded
  them. A tag is added only while `Recording`, and moved only then (`Move`): the place becomes the person's, so later
  sightings no longer move it or its box (the track still takes them, so no second object appears), its placement is
  `manual`, a moved track is not adopted onto a volume, and the edit (`move`) holds both places. Volumes never move.
  Volumes take changes at any time. A person also sets facts (`SetFacts`, logged as `fact` edits with the value before
  and after), the description (`SetDescription`) and fields of their own (`SetField`, `RemoveField`, logged as `field`
  edits): `TagFields` is their JSON, `{"<name>": {"type": "string|float|integer|date|boolean", "value": …}}`, kept
  on the tag in the order added (a name is matched without case; Memory's own names are refused), and
  `TagFieldMemory` is what the device remembers of them for the next tag (names and types, by kind of object, and the
  latest texts; it never leaves the device). A track adopted onto a volume brings its fields and a person's
  description. A new scan keeps the volumes without the last scan's
  frame references, and `Withdraw` also takes off them what the vision model said (its label, description and facts),
  keeping measured and a person's facts.
- **`Export`**: `GlbWriter` is a small glTF 2.0 binary writer with per-node extras, which glTFast's exporter cannot write.
  `ScanExport` builds the GLB in the web exporter's layout (`room-scan` > `Floor_Ground` > `Room_Unknown` > camera path,
  `detections`, `scene-planes`, `scene-meshes`, and an estimated floor only without a floor plane), every node stamped
  with `sessionId` and `capturedAt`, detection nodes named by their object's own id (`TaggedObject.ObjectId`, a UUID the
  tag book makes when it first lists the object and keeps for its life, so a rename, a delete or a resave leaves it;
  `<safe label>_NNN` as in gltf.ts for an object without one, and for every Unity scan before 2026-12-05: TAM-4,
  `ScanExportTests`), with that id as `objectId` and gltf.ts's extras plus `facts`,
  `factSources`, `aiLabel`, `labelSource`, `origin`, `placement`, `sceneObjectId` and `obb`, and for what a person
  wrote, `descriptionSource: "user"` and `fields` (their own fields, as `TagFields` writes them; the sidecar's
  detections and `extras.json` carry them too). As in gltf.ts, only a
  usable measured box (`scene-volume`, `scene-mesh`) gives `placeholder: false` and `dimensionsEstimated: false`; a
  `bbox-at-distance` estimate sizes the node and stays a placeholder. Plane and mesh nodes never carry `label`. Meshes
  past 200,000 vertices are in the sidecar only. The sidecar has the web's keys (no `geo*`: a Quest has no GNSS, and
  a phone's location goes to Compass only), the detections in node order with their `objectId`, `sceneGraph` (without
  the volumes a person deleted), and `device`. Its `projectId`, also in the scene's extras, is the Place the Scan app
  chose for the scan (`DetectionPinner.ProjectId`; null for none, as the contract has it), in whose world the server
  files the scan (`ScanSidecarContractTests`).

## The engine layer (`Runtime/Unity`)

- `SceneGraphRecorder` listens to the plane, bounding box and mesh managers and keeps the `SceneGraph`.
- `DeviceSnapshot` is the sidecar's `device`: model and OS build, app and Unity versions, the XR loader, the OpenXR
  runtime and the extensions it enabled, refresh rates, battery, heat, permissions and the runtime's performance
  notifications (`XrPerformanceLog`). Nothing that names the person.
- `InferClient` is `POST /infer` on the Scan server's client. `DetectionPinner.backend` picks it (the default) or
  Grounding DINO's `/detect`.

`DetectionPinner` takes the keyframes a `ScanCapture` sends, one detection request at a time and at most one every 2 s.
On a phone or tablet it looks only at a keyframe whose depth map is at least a quarter measured (`DetectorDepthWait`):
ARCore's first maps after Start hold none, and on a Galaxy Tab S9 Ultra the first measured one came 2 to 10 s after
Start. After 15 s without one it takes the keyframe on offer anyway, and where no depth is expected it never waits. The
scan itself does not wait.
A box a reply gives twice, under two labels or one, is placed once (`OneTagPerBox`): two boxes overlapping by 90% or more
(intersection over union) are one box, and the better score is kept, or the first listed of two scored alike. The vision
model sometimes names one thing two ways, such as a white board as "cabinet" and "picture" (96%), and the tracker joins
only sightings of one tag, so each became a tag. A cabinet against a wall overlapped 85% and stays two tags. Each box set
aside is logged (`[scan] one box under two labels in kf 16: kept "cabinet" 0.88, set aside "picture" 0.88`).
Each box becomes a ray from the camera's pose through its centre. On a phone or tablet the keyframe carries its own depth
map (`CapturedFrame.Depth`), and `DepthPlacement` places the box from it first: the 30th percentile of the measured depths in
the middle of the box (the whole box when the middle has too little), along the ray, as `placement: depth`. Otherwise, or
where the picture has no depth, `SceneProbe` finds where the ray meets the room (AR Foundation's raycast against planes,
feature points and depth; then physics colliders, which the Scan app's plane prefab gives each plane; then the floor: the
XR Origin's height on a headset, or the lowest horizontal plane on a phone). The raycast is made when the detector answers,
about 18 s after the picture, so it can meet the depth of the present, not the picture's. Hits further than 8 m are dropped. The `TrackTable` fuses the hits, and each track is a `PinView`: a label
with its kind's icon that faces the viewer, dimmed while its track is lost. When a session is finalized, `SceneDocument` writes its frames,
objects and planes as scan extras v2 to `scan-sessions/<session>/extras.json` on the device. The Scan server has no
route for it, so it is not uploaded.

`SceneDocument.Plane` maps AR Foundation's plane classifications to tags and Meta labels through the same vocabulary as
the detections (a floor is `floor` and `FLOOR`, a seat `chair` and `OTHER`). `SceneDocument.PlaneFromArFoundation` puts
an AR Foundation plane into the extras' own convention (`ScanPlane`: a rectangle on its pose's x and y, the normal on
+Z): the pose turns by -90° about its x axis and the centre in plane space (x, z) becomes (x, -z). Until 0.2.2 the
pinner wrote AR Foundation's pose and a centre of (0, 0) instead. The objects of the extras now come from the tag book
(`ObjectFromTag`: a person's label is the label text, the model's stays as `ai_label`), with the person's `edits` and
the `consent` they gave.

When it is the capture's finisher, `DetectionPinner` builds the scan with `ScanExport` from the tag book, the scene and
the camera path, writes `extras.json` in `scan-sessions/<session>/`, keeps a copy of the scan there, records it as owed
to the server (`ScanCapture.KeepModel`), and uploads it. It is the capture's `IScanModels` too: when an upload fails, or
the app ends before it lands, the capture reads the copy back and sends it, in this run or at a later launch (the
capture package's README). A change made after Stop while what waits on the device goes first, or while the server may
not be sent to, is kept the same way as a newer copy owed (`KeepChanges`); one made while an earlier change is being sent
waits in memory for that to end, and still counts from when it was made. While a scan records, the pinner also keeps the
scan as it stands, 10 s in, then every 30 s, when the app goes to the background and at Stop, unless nothing changed (the
tags, the room, the camera path): a walk cut off before its model is built at Stop is sent at the next launch with what
it had then. The model Stop builds replaces it. The copy is written beside its files and moved into place
(`SessionFolders.WriteCopy`), so an app ended meanwhile leaves no part of a model under its name.
From before the copy is written until an upload of the scan succeeds (the first, one the capture sends later, or one the
Scan app sends again when a tag changes before the next scan starts), the folder holds a `not-uploaded` file
(`SessionFolders.NotUploadedMarker`): until then the copy may be the only one. The file comes back when the app
deletes that upload from the server again, as the session there could not be updated to name it (`NotOnServer`), not when
someone else deletes it there. Each time it writes a session's `extras.json`, `SessionFolders` deletes the folders of
older scans past the newest `MaxSessions` (10) or last written more than `MaxAgeDays` (30) days ago. It never deletes the
current session's folder, a PICO's `local-…` recording or a folder marked not uploaded, and a marked folder takes none of
the 10 places. An app from before 2026-12-02 marked
nothing and deleted nothing, so before the first deletion on a device `SessionFolders.MarkEarlierCopies` marks each
folder it left that holds a `.glb` (its copy may be the only one) and writes `.not-uploaded-marks-v1` in
`scan-sessions/`; until every such folder is marked, nothing is deleted. On an iPhone a scan's folder and files are
kept out of iCloud and computer backups (iOS's no-backup flag) once the server has the scan, and kept in them while
the folder is marked. `SessionFoldersTests` checks these rules, and `DetectionPinnerFolderTests` the order a scan
takes them in, with its upload refused and taken; `DetectionPinnerResendTests` a model sent again after a failed upload
or a walk cut off, in this run and at the next launch. A pin's card is a button: pressing it raises `PinSelected`, and
the Scan app's panel renames, confirms or deletes the object. With
`holdToMove` (the Scan app sets it on phones and tablets), holding the card for a second (`PinDrag`) moves the pin: it
follows the ray through the finger, with the finger's offset from the point kept, wherever `SceneProbe` meets the room,
and the tag book takes the place where the finger lifts (`TagBook.Move`). The tap that would follow is swallowed, and
`MoveStarted` and `MoveEnded` tell the app what happened. A headset's ray cannot hold a card, so its app arms the move
instead (`BeginRayMove`, from the tag sheet's Move): `AimMove` takes the pin to where each frame's ray meets the room,
`DropMove` gives the tag book the ray's hit point and normal, as a finger's lift does, and `CancelMove` leaves the tag
where it was. The same rules hold: a tag the book will not move (none recording, a measured one) is refused with the
finger's reasons. In `extras.json` a move's edit has `from` and `to` places
(unity-world, as the objects' poses).

## Running the tests

In the Editor: Test Runner > EditMode > `Companion.Perception.Tests`, and PlayMode >
`Companion.Perception.Tests.PlayMode` (its tests are in the `iPhone` category, which `tools/gate.sh` runs; they keep
the scans' folders in a temporary folder, `DetectionPinner.SessionsRootForTests`). Outside Unity, the EditMode tests
only, with the .NET 8 SDK and a Unity 6000.6 install (for its NUnit; Newtonsoft.Json 13.0.1 comes from NuGet):

```
Packages/com.companionintelligence.perception/Tests~/DotNet/run.sh [filter]
```


The sections below are #34's README, with this package's names.

## Tag vocabulary

`TagVocabulary.Default.Normalize(raw)` turns raw detector text (GroundingDINO, Florence, a Meta Space Setup label)
into a canonical lower-case singular tag; `ToSemanticLabel(rawOrCanonical)` gives one of Meta's 16 labels
(`MetaLabels.All`, in the scanner's order), `OTHER` when unknown. It folds case, white space, `_` and `-` and
punctuation, drops a leading "a", "an" or "the", makes simple plurals singular, and folds synonyms ("sofa", "Sofa Bed",
"a loveseat" are all `couch`). Text with no letter in it ("123", ".", "a") is garbage: an empty tag and `OTHER`. All 16 Meta
labels round-trip, including `INVISIBLE_WALL_FACE` and `GLOBAL_MESH`, which no detector class maps to. The whole
table is one list of rows in `Runtime/Core/Vocabulary/DefaultTags.cs`, documented there; add a synonym to a row or add a
row, and the table tests check the result. `new TagVocabulary(rows)` builds one of your own.

Each row is in a group, where a person finds its type: `TagGroup` is Architecture, Furniture, Decor, Devices, Appliances,
Stuff or Other, and `GroupOf(raw)` gives the group of any text (Other for words the table does not know). A synonym can
be in another group than its tag (`TagEntry.With`): a bookcase is furniture and a shelf part of the room, but detectors
use either word for one thing, so both stay `shelf` to the tracker. `TagGroups.Choices(group)` lists the types the
scan app's type page offers in each group, in order; each is a phrase of its group, and every tag a person can choose is
offered in one (the tests check both). A group is only for finding a type: it follows from the tag, so no object, track
or export holds one, and the scan app's type page opens on the group of the tag it shows.

A type has an icon: `TagIcons.For(label)` gives the icon core's `UiIcons` draws for the word itself (every type the
groups offer has one; things alike in life share one, as a washer and a dryer do), else its tag's, so a detector's
other words for a type show the type ("sofa bed" is a couch, "cell phone" a phone), else a plain tag. A pin shows it
beside its label, which for the vision model's objects carries the model's confidence too.

## Track table

`TrackTable.Update(timestamp, detections)` takes the detections of one capture, each already carrying a world
position (`Detection3D`: raw label, score, position, normal, frame id, optional normalized box), and returns
`TrackEvent`s: `Found`, `Updated`, `Lost`, `Revived` (and `Retired`). A detection joins the nearest track of the same
canonical tag within 0.4 m (greedy across the whole capture, deterministic, never two detections to one track); a
track's position is an exponential moving average (alpha 0.5), its confidence the noisy-OR of its scores capped at
0.99, its tag and label text the highest summed score, and it keeps its last 16 observations. A track not seen for
10 s of scan time is reported `Lost` once, by the next `Update` or by `Tick(timestamp)`, and stays in the table, so a
capture ten seconds later revives it with the same id instead of pinning it again. Ids start at 1 and are never reused;
`RetireAfterSeconds` (never, by default) removes a lost track for good.

## Extras v2

`ScanExtras` is the model of the extras block: space (id, frame, created and updated time), consent, device, frames
(id, time, camera pose, intrinsics), objects (id, track id, label text and tag and Meta label, confidence, source,
pose, bounds, observations), planes from the Meta scene, and bounds. `ExtrasReader.Read(json)` (string or `JObject`)
loads v1 files, including the golden file and the shape the exporter really writes, and v2 files into that model;
unknown keys are kept in each part's `Unknown` bag, and a corrupt or non-object document gives a result with an error,
never an exception. `ExtrasWriter.Write(model)` gives the v2 `JObject` with a stable key order and every list as an
array, never null. `ScanObject.FromTrack(track, sessionId)` makes the object a track stands for. `ExtrasMerge` merges
a new export into the earlier one by object id, so a re-export lists each object once, recomputes the time and the
bounds, and replaces a corrupt earlier document with a warning. The schema is
`Documentation~/scan-extras.v2.schema.json`; `Documentation~/CONTRACT.md` lists where v2 differs from v1 and from the
web Scan contract.

## Decisions

Where the plan was ambiguous or the source contradicted it, the simplest behaviour that satisfies the tests was chosen.

Vocabulary
- A TV and a monitor are one tag, `screen`, the word that Meta, the web Scan app and the CV server's default list share;
  the raw text ("TV screen") stays in the object's label text. Likewise sofa, couch, sofa bed and loveseat are `couch`.
- `chair`, `cup`, `laptop` and the other 12 default-prompt classes without a Meta label are `OTHER`, and each is a known
  tag (`IsKnownTag`), so tracking can tell a cup from a chair. `picture frame` is `wall art` (`WALL_ART`); it gave OTHER.
- An unknown compound is its own tag and `OTHER`; the vocabulary does not guess from the last word ("wall art frame").
  Synonyms are listed explicitly instead ("coffee table", "floor lamp", "bookshelf").
- Plurals: `ies` to `y`, `sses`/`ches`/`shes`/`xes`/`zes` drop `es`, otherwise drop `s`, except words that end like a
  singular (`glass`, `cactus`) or are plural by name (`glasses`, `scissors`), and a short list of irregular plurals
  (`shelves`, `knives`, `mice`). Add to those lists when a word is wrong.

Tracking
- A detection is compared with the last observed raw position of a track, as the scanner's tracker always did, not with
  the smoothed one (so an object moved slowly keeps its track).
- Pairs are taken nearest first over the whole capture, ties by detection index then track id, which does not depend on
  the order the detections are listed in. The scanner's per-detection greedy could swap two nearby cups.
- The lost time defaults to 10 s (the pipeline's 2.5 s expiry made a later manual capture pin the object again). A
  track is lost when 10 s have passed, not more than 10. A revival is always preceded by its `Lost` event, even in the
  same call.
- `Retired` is a fifth event kind, so the scanner can remove the pin of a track that left the table.
- Bad input never throws: a detection with a NaN score, a non-finite position or a label with no letter is ignored and
  counted in `RejectedDetections`; a score outside 0..1 (infinity too) is clamped; a NaN or earlier timestamp is taken
  as the latest one. Options are checked once and throw `ArgumentOutOfRangeException`.
- Because detections only join a track of their own tag, a track's tag is always unanimous; the tag vote exists so the
  rule holds if matching is ever widened. The label text is the one that varies (`Sofa`, `couch`): the spelling with the
  highest summed score wins, ties to the earlier.

Extras
- v2 names itself (`schema`, `schema_version: 2` as a number). Positions are `{x,y,z}` objects and rotations are
  `quaternion`, as in the web contract; the reader also takes arrays and `rotation`.
- The coordinate frame is a file-level field, `space.frame` (`unity-world` by default). The v1 docs call the same
  numbers both left- and right-handed.
- Plane extents stay on the plane's own x and y axes, where the web contract has x and z (see CONTRACT.md).
- A v1 pin's `semantic_label` is kept when it names a Meta label other than OTHER, otherwise the vocabulary decides:
  the old OTHER for "picture frame" becomes WALL_ART. A v1 object id is `<session>-track-<n>`, `anchor-<uuid>` or
  `pin-<index>`; the app's track numbers restart in every run, so ids must carry the session
  (`ScanObject.MakeId`).
- What v1 had and v2 has no place for is kept under `"v1"` (see CONTRACT.md); a pin that appears twice in a v1 file
  (the old merge listed each twice) becomes one object, with a warning.
- The reader is lenient and keeps what is written: an empty label text stays empty (only a missing one is filled in
  from the tag), a number where text belongs (`"app_version": 1.4`) is read as its text, a negative track id is 0 and a
  focal length that is not above 0 drops the intrinsics, each with a warning, and a consent without its notice version
  or time warns (the uploader will refuse such a file).
- The writer repairs what JSON and the schema cannot hold: NaN and infinity become 0, a confidence or score is held
  to 0..1, a negative track id is 0, a Meta label that is not one of the 16 becomes OTHER, and an unknown key is never
  written under the name of a part of the document. What it cannot repair is written as it is and the schema flags it
  (a time that is not a time, a consent without its time).
- The merge replaces by id in place, keeps the old objects, takes the new planes whenever there are any, never carries
  consent over (it belongs to the export that recorded it), recomputes the bounds from the content plus the new export's
  own bounds, and refuses to merge two documents of different spaces or coordinate frames (the earlier one is replaced,
  with a warning). `created_at_utc` is the earliest time known, `updated_at_utc` the latest, compared as instants.
- "v1 to v2 to v1-compatible read" is taken to mean: a v1 file read into the model, written as v2 and read back by the
  same reader (which accepts both versions) gives the same document and keeps everything the v1 file said. There is no
  v1 writer: v2 files cannot be read by v1 consumers, and the web Scan app's own glTF extras (`extras.companion_scan`)
  are not read.

Package
- `com.unity.nuget.newtonsoft-json` 3.2.1 is declared; the scratch project resolved it to the 3.2.2 already in its
  cache, so `Packages/manifest.json` was not touched. Unity added the package to `Packages/packages-lock.json`.
- `InternalsVisibleTo("Companion.Perception.Tests")` lets the tests check the score vote directly.
