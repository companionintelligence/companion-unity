using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Tagging
{
    /// <summary>Who made an object (Companion-Scan's <c>ObjectOrigin</c>): the vision model, a person, or the room's scene model.</summary>
    public enum ObjectOrigin
    {
        Vision,
        User,
        Scene,
    }

    /// <summary>Who chose the label shown now (Companion-Scan's <c>LabelSource</c>).</summary>
    public enum LabelSource
    {
        Vision,
        User,
        Scene,
    }

    /// <summary>The wire names of the origin and label source: "vision", "user", "scene".</summary>
    public static class TagNames
    {
        public static string Of(ObjectOrigin origin)
        {
            return origin == ObjectOrigin.User ? "user" : origin == ObjectOrigin.Scene ? "scene" : "vision";
        }

        public static string Of(LabelSource source)
        {
            return source == LabelSource.User ? "user" : source == LabelSource.Scene ? "scene" : "vision";
        }
    }

    /// <summary>What one sighting of a vision track brings besides its position: the score, the model's facts and words, its box.</summary>
    public sealed class VisionSighting
    {
        /// <summary>This detection's own score, 0..1 (the track's fused confidence is passed separately).</summary>
        public double Score { get; set; }
        /// <summary>The model's facts for this detection, normalised (source vision).</summary>
        public ObjectFacts Facts { get; set; }
        public string Description { get; set; }
        /// <summary>The 2D box, as fractions of the frame.</summary>
        public NormalizedBox? ImageBox { get; set; }
        public string FrameId { get; set; }
        /// <summary>When the frame was taken, Unix milliseconds.</summary>
        public long AtMs { get; set; }
        /// <summary>The 1-based detection request that saw it.</summary>
        public int CaptureIndex { get; set; }
        /// <summary>How the ray found the room (Companion-Scan's <c>ObjectPlacement</c>: scene-plane, scene-mesh, depth, fallback...).</summary>
        public string Placement { get; set; }
        /// <summary>A box estimated from the 2D box at the hit distance (Unity's frame), when one could be had.</summary>
        public OrientedBox? EstimatedBox { get; set; }
    }

    /// <summary>
    /// One object of a scan as the person sees it in the headset and as the export writes it: what found it, its label and
    /// who chose it, its facts and where each came from, its place (Unity's world; the export mirrors it) and whether a
    /// person deleted or confirmed it.
    /// </summary>
    public sealed class TaggedObject
    {
        internal TaggedObject(string key, int order, ObjectOrigin origin, string objectId)
        {
            Key = key;
            Order = order;
            Origin = origin;
            ObjectId = objectId;
            Facts = new SourcedFacts();
            Rotation = Quat.Identity;
        }

        /// <summary>"track-7", "volume-&lt;id&gt;" or "user-&lt;id&gt;": stable for the session.</summary>
        public string Key { get; }

        /// <summary>
        /// The object's id in the scan's GLB and sidecar: the detection node's name, its <c>extras.objectId</c> and the
        /// sidecar's <c>detections[].objectId</c> (ScanExport). Made when the tag book first lists the object (a random UUID
        /// in the scanner, whose tag book is given the source) and kept for its life, so renaming it, deleting another
        /// object or sending the scan again leaves it as it was, and the editor's edits, hides and Thing links keyed to it
        /// still find it (TAM-4). Until 2026-12-05 the export named each object by its label and place ("sofa_001"), which a
        /// rename or a delete changed. Null in a tag book made without ids: the export numbers the object as before.
        /// </summary>
        public string ObjectId { get; }
        /// <summary>The order objects were first seen in; the export numbers them in this order.</summary>
        public int Order { get; }
        public ObjectOrigin Origin { get; internal set; }
        public string Label { get; internal set; } = string.Empty;
        public LabelSource LabelSource { get; internal set; }
        /// <summary>The vision model's label, when the vision model saw it.</summary>
        public string AiLabel { get; internal set; }
        /// <summary>The scene model's own label, for an object from the scene.</summary>
        public string SceneLabel { get; internal set; }
        /// <summary>A person confirmed, renamed, placed or moved it.</summary>
        public bool Reviewed { get; internal set; }
        /// <summary>A person deleted it: it is not shown or exported, and later sightings do not bring it back.</summary>
        public bool Deleted { get; internal set; }
        /// <summary>A person moved it (<see cref="TagBook.Move"/>): its place is theirs, and later sightings leave it there.</summary>
        public bool Moved { get; internal set; }
        public string Description { get; internal set; }
        /// <summary>A person wrote the description (<see cref="TagBook.SetDescription"/>): later sightings leave it.</summary>
        public bool DescriptionByUser { get; internal set; }
        public SourcedFacts Facts { get; internal set; }
        /// <summary>Where it is, in Unity's world.</summary>
        public Vec3 Position { get; internal set; }
        public Quat Rotation { get; internal set; }
        public Vec3? Normal { get; internal set; }
        /// <summary>Its box in Unity's world: measured for a scene volume, estimated for a detection, or none.</summary>
        public OrientedBox? Box { get; internal set; }
        /// <summary>"scene-volume", "scene-mesh", "bbox-at-distance" or "manual" (Companion-Scan's <c>ObjectBox.basis</c>).</summary>
        public string BoxBasis { get; internal set; }
        public string Placement { get; internal set; }
        /// <summary>The scene volume it is, or was adopted onto.</summary>
        public string SceneObjectId { get; internal set; }
        public double Confidence { get; internal set; }
        public long FirstSeenMs { get; internal set; }
        public int? CaptureIndex { get; internal set; }
        public NormalizedBox? ImageBox { get; internal set; }
        public string FrameId { get; internal set; }
        public int? TrackId { get; internal set; }
        /// <summary>The key of the scene volume a vision track was adopted onto; null when it stands on its own.</summary>
        public string MergedInto { get; internal set; }
        /// <summary>The runtime no longer reports this scene volume.</summary>
        public bool Gone { get; internal set; }
        internal double BestScore { get; set; } = -1;
        internal readonly List<TagField> FieldList = new List<TagField>();

        /// <summary>The fields a person added beyond Memory's (<see cref="TagBook.SetField"/>), in the order added.</summary>
        public IReadOnlyList<TagField> Fields => FieldList;

        /// <summary>Shown as a pin and exported: not deleted, not merged into a volume, still reported.</summary>
        public bool IsListed => !Deleted && MergedInto == null && !Gone;

        /// <summary>Some field came from a person.</summary>
        public bool ReviewedByUser => Reviewed || LabelSource == LabelSource.User || Facts.AnyFromUser || DescriptionByUser || FieldList.Count > 0;

        /// <summary>Where the label card goes: on top of a box, else at the object.</summary>
        public Vec3 PinPosition => Box.HasValue && (BoxBasis == "scene-volume" || BoxBasis == "scene-mesh") ? Box.Value.TopCenter() : Position;
    }

    /// <summary>One change a person made, kept in the session's extras (<c>edits</c>).</summary>
    public sealed class TagEdit
    {
        public string ObjectKey { get; set; }
        /// <summary>"confirm", "relabel", "delete", "add", "move", "fact" (one of Memory's fields) or "field" (a person's own).</summary>
        public string Action { get; set; }
        /// <summary>The label before and after; a move, a fact and a field keep it, so both are the label.</summary>
        public string Before { get; set; }
        public string After { get; set; }
        /// <summary>A fact's name (<see cref="ObjectFacts.Keys"/> or "description") or a person's own field's name; null for the other changes.</summary>
        public string Field { get; set; }
        /// <summary>A field change's type before and after: "string", "float", "integer", "date" or "boolean"; null when it had none or is gone.</summary>
        public string FieldTypeBefore { get; set; }
        public string FieldTypeAfter { get; set; }
        /// <summary>A fact's or field's value before and after, as JSON; null when it had none or was cleared.</summary>
        public JToken ValueBefore { get; set; }
        public JToken ValueAfter { get; set; }
        /// <summary>A move's places, from and to (Unity's world, as the object's place); null for the other changes.</summary>
        public Vec3? From { get; set; }
        public Vec3? To { get; set; }
        public string AtUtc { get; set; }
    }

    /// <summary>
    /// Every object of one scan, from the three places objects come from: vision tracks (the track table's tracks, with
    /// the model's facts), the room's scene volumes (Space Setup's boxes, with measured sizes), and tags a person places.
    /// A person can rename, confirm or delete any of them (see <see cref="Recording"/> and <see cref="Resavable"/> for when),
    /// and move the scan's own tags while it records (<see cref="Move"/>); a person's label and place are never replaced
    /// by a later detection, a deleted object stays deleted, and a vision track whose hits fall inside a scene volume of
    /// the same kind is adopted onto it, so one table is one object. Engine-free: the scanner feeds it and reads it back
    /// for pins and the export.
    /// </summary>
    public sealed class TagBook
    {
        /// <summary>The longest label a person may give.</summary>
        public const int MaxLabelChars = 80;

        /// <summary>The longest description a person may write.</summary>
        public const int MaxDescriptionChars = 500;

        private readonly Dictionary<string, TaggedObject> _byKey = new Dictionary<string, TaggedObject>(StringComparer.Ordinal);
        private readonly List<TaggedObject> _ordered = new List<TaggedObject>();
        private readonly List<TagEdit> _edits = new List<TagEdit>();
        private readonly Func<string> _newObjectId;
        private int _nextOrder;

        /// <summary>A tag book whose objects have no <see cref="TaggedObject.ObjectId"/>: the export numbers them by label and
        /// place, as gltf.ts does.</summary>
        public TagBook() : this(null)
        {
        }

        /// <summary>
        /// A tag book whose objects each take an <see cref="TaggedObject.ObjectId"/> from <paramref name="newObjectId"/> when
        /// it first lists them: the scanner gives random UUIDs (DetectionPinner), tests ids they can name. This assembly
        /// reads no random numbers itself, so the same input gives the same output; null gives no ids.
        /// </summary>
        public TagBook(Func<string> newObjectId)
        {
            _newObjectId = newObjectId;
        }

        /// <summary>Every object, in the order first seen, deleted ones too.</summary>
        public IReadOnlyList<TaggedObject> All => _ordered;

        /// <summary>The changes people made, oldest first.</summary>
        public IReadOnlyList<TagEdit> Edits => _edits;

        /// <summary>Bumped by every change.</summary>
        public int Version { get; private set; }

        /// <summary>
        /// Whether the scan is recording. The scan's own objects, its vision tracks and the tags a person places, are
        /// uploaded at Stop and dropped at the next Start, so a person may add them only while it records, and change
        /// them while it records or while the stopped scan can be sent again (<see cref="Resavable"/>): a change at any
        /// other time would never reach the server. The room's scene volumes stay from scan to scan, so they can be
        /// changed at any time; a change made while no scan can take it goes into the next one. True until the scanner
        /// says otherwise.
        /// </summary>
        public bool Recording { get; set; } = true;

        /// <summary>
        /// Whether a scan that has stopped can be sent again with changes: the scanner says so from Stop until the next
        /// Start or a withdrawal, while the scan's tags are still held and its server has the scan. A change after Stop
        /// reaches the server by sending the scan again, so while this is true a person may rename, confirm or delete
        /// the scan's objects after Stop too. Adding a tag still takes a recording scan: it needs the camera.
        /// </summary>
        public bool Resavable { get; set; }

        /// <summary>Whether a person may rename, confirm or delete this object now (see <see cref="Recording"/> and <see cref="Resavable"/>).</summary>
        public bool CanEdit(TaggedObject item)
        {
            return item != null && !item.Deleted && (Recording || Resavable || item.Origin == ObjectOrigin.Scene);
        }

        /// <summary>
        /// Whether a person may move this object now: one of the scan's own tags (a vision track or a person's tag) that is
        /// shown, while the scan records. A tag is moved with the camera, as one is added, so not after Stop: the depth is
        /// off by then, and nothing watches for the tracking to start over. A Space Setup volume never moves: the headset
        /// measured it, and reports it again in every scan.
        /// </summary>
        public bool CanMove(TaggedObject item)
        {
            return item != null && item.IsListed && item.Origin != ObjectOrigin.Scene && Recording;
        }

        public static string TrackKey(int trackId)
        {
            return "track-" + trackId.ToString(CultureInfo.InvariantCulture);
        }

        public static string VolumeKey(string volumeId)
        {
            return "volume-" + volumeId;
        }

        public static string UserKey(string id)
        {
            return "user-" + id;
        }

        /// <summary>The shown and exported objects, in order.</summary>
        public IEnumerable<TaggedObject> Listed()
        {
            foreach (TaggedObject item in _ordered)
            {
                if (item.IsListed) yield return item;
            }
        }

        public bool TryGet(string key, out TaggedObject item)
        {
            return _byKey.TryGetValue(key ?? string.Empty, out item);
        }

        /// <summary>
        /// One sighting of a vision track: its label (the track's winning spelling), its fused confidence and position.
        /// A new track becomes an object; a known one moves and takes the sighting's facts (a more confident sighting
        /// replaces the model's earlier values, never a measured or a person's). One a person moved stays where they put
        /// it: it still takes the words, facts and a better box, set at their place. A track adopted onto a scene volume
        /// passes its words and facts to that volume. Returns the object that holds the sighting.
        /// </summary>
        public TaggedObject ObserveTrack(int trackId, string label, double confidence, Vec3 position, Vec3? normal, VisionSighting sighting)
        {
            string key = TrackKey(trackId);
            if (!_byKey.TryGetValue(key, out TaggedObject item))
            {
                item = Add(key, ObjectOrigin.Vision);
                item.TrackId = trackId;
                item.LabelSource = LabelSource.Vision;
                item.FirstSeenMs = sighting != null ? sighting.AtMs : 0;
                item.CaptureIndex = sighting != null && sighting.CaptureIndex > 0 ? sighting.CaptureIndex : (int?)null;
            }
            string text = Clean(label);
            if (text.Length > 0)
            {
                item.AiLabel = text;
                if (item.LabelSource == LabelSource.Vision) item.Label = text;
            }
            item.Confidence = Clamp01(confidence);
            // A place a person chose (Move) stays: the sighting says where the model sees the object, not where it is.
            if (!item.Moved)
            {
                if (position.IsFinite) item.Position = position;
                if (normal.HasValue && normal.Value.IsFinite) item.Normal = normal;
            }

            bool best = sighting != null && sighting.Score > item.BestScore;
            if (sighting != null)
            {
                if (!item.Moved && sighting.Placement != null && (best || item.Placement == null)) item.Placement = sighting.Placement;
                if (best)
                {
                    item.BestScore = sighting.Score;
                    if (sighting.ImageBox.HasValue) item.ImageBox = sighting.ImageBox;
                    if (sighting.FrameId != null) item.FrameId = sighting.FrameId;
                    if (sighting.EstimatedBox.HasValue)
                    {
                        OrientedBox box = sighting.EstimatedBox.Value;
                        // Moved: the better box keeps its size, set as far from the person's place as it lay from the track's.
                        if (item.Moved && position.IsFinite) box = new OrientedBox(box.Center + (item.Position - position), box.Rotation, box.Size);
                        item.Box = box;
                        item.BoxBasis = "bbox-at-distance";
                    }
                }
                TakeWords(item, sighting, best);
            }

            if (item.MergedInto != null && _byKey.TryGetValue(item.MergedInto, out TaggedObject volume))
            {
                if (text.Length > 0) volume.AiLabel = text;
                if (sighting != null) TakeWords(volume, sighting, best);
                Version++;
                return volume;
            }
            Version++;
            return item;
        }

        /// <summary>
        /// A scene volume the runtime reports (Unity's frame). A new one becomes an object of origin scene with its
        /// measured size and a category from its tag; a known one moves. A person's label and a deletion stay.
        /// </summary>
        public TaggedObject SetVolume(string volumeId, string semanticLabel, string rawLabel, OrientedBox unityBox, long atMs)
        {
            string key = VolumeKey(volumeId);
            if (!_byKey.TryGetValue(key, out TaggedObject item))
            {
                item = Add(key, ObjectOrigin.Scene);
                item.LabelSource = LabelSource.Scene;
                item.FirstSeenMs = atMs;
                item.Confidence = 1;
            }
            item.Gone = false;
            item.SceneObjectId = volumeId;
            item.SceneLabel = SceneLabels.ObjectLabel(semanticLabel, rawLabel);
            if (item.LabelSource == LabelSource.Scene) item.Label = item.SceneLabel;
            item.Box = unityBox;
            item.BoxBasis = "scene-volume";
            item.Placement = "scene-volume";
            item.Position = unityBox.Center;
            item.Rotation = unityBox.Rotation;

            var measured = ObjectFacts.FromBox(unityBox.Size);
            string category = SceneLabels.DefaultCategory(semanticLabel);
            if (category != null) measured.Category = category;
            // Measured values replace earlier measured ones (the box moved); a person's stay.
            item.Facts = item.Facts.MergedWith(SourcedFacts.Of(measured, FactSource.Measured), true);
            Version++;
            return item;
        }

        /// <summary>
        /// The runtime no longer reports a volume (Space Setup was run again). It leaves the listing, and the tracks
        /// adopted onto it stand on their own again.
        /// </summary>
        public void RemoveVolume(string volumeId)
        {
            if (!_byKey.TryGetValue(VolumeKey(volumeId), out TaggedObject volume)) return;
            volume.Gone = true;
            foreach (TaggedObject item in _ordered)
            {
                if (item.MergedInto == volume.Key) item.MergedInto = null;
            }
            Version++;
        }

        /// <summary>
        /// Adopts a vision track onto a scene volume: the volume takes the track's words and facts (its measured size
        /// and category stay), a person's label on the track moves to the volume, and the track is no longer listed on
        /// its own. False when either is unknown, the track is deleted or already adopted, or a person moved it: they put
        /// it somewhere else, so it stays an object of its own.
        /// </summary>
        public bool Adopt(int trackId, string volumeId)
        {
            if (!_byKey.TryGetValue(TrackKey(trackId), out TaggedObject track)) return false;
            if (!_byKey.TryGetValue(VolumeKey(volumeId), out TaggedObject volume)) return false;
            if (track.Deleted || track.MergedInto != null || track.Moved || volume.Gone) return false;
            track.MergedInto = volume.Key;
            track.SceneObjectId = volumeId;
            if (track.AiLabel != null) volume.AiLabel = track.AiLabel;
            if (track.LabelSource == LabelSource.User && volume.LabelSource != LabelSource.User)
            {
                volume.Label = track.Label;
                volume.LabelSource = LabelSource.User;
            }
            volume.Reviewed |= track.Reviewed;
            volume.Facts = volume.Facts.MergedWith(track.Facts, false);
            if (track.DescriptionByUser && !volume.DescriptionByUser)
            {
                volume.Description = track.Description;
                volume.DescriptionByUser = true;
            }
            else if (string.IsNullOrEmpty(volume.Description)) volume.Description = track.Description;
            foreach (TagField field in track.FieldList)
            {
                if (TagFields.IndexOf(volume.FieldList, field.Key) < 0 && volume.FieldList.Count < TagFields.MaxFields) volume.FieldList.Add(field);
            }
            if (!volume.ImageBox.HasValue)
            {
                volume.ImageBox = track.ImageBox;
                volume.FrameId = track.FrameId;
            }
            if (!volume.CaptureIndex.HasValue) volume.CaptureIndex = track.CaptureIndex;
            Version++;
            return true;
        }

        /// <summary>The scene volume (Unity's frame) a track's hit belongs to: inside the box grown by <paramref name="margin"/>, of the same kind; null when none.</summary>
        public string VolumeFor(string label, Vec3 hit, double margin)
        {
            string found = null;
            double nearest = double.MaxValue;
            foreach (TaggedObject item in _ordered)
            {
                if (item.Origin != ObjectOrigin.Scene || item.Gone || !item.Box.HasValue) continue;
                if (!SceneLabels.SameThing(label, item.SceneLabel)) continue;
                if (!item.Box.Value.Contains(hit, margin)) continue;
                double distance = Vec3.Distance(item.Box.Value.Center, hit);
                if (distance < nearest)
                {
                    nearest = distance;
                    found = item.SceneObjectId;
                }
            }
            return found;
        }

        /// <summary>
        /// A tag a person placed at <paramref name="position"/> (Unity's frame). Null when no scan is recording (see
        /// <see cref="Recording"/>), the label is empty or the id is taken.
        /// </summary>
        public TaggedObject AddUser(string id, string label, Vec3 position, Vec3? normal, long atMs, string atUtc)
        {
            string text = Clean(label);
            string key = UserKey(id ?? string.Empty);
            if (!Recording || text.Length == 0 || string.IsNullOrEmpty(id) || _byKey.ContainsKey(key) || !position.IsFinite) return null;
            TaggedObject item = Add(key, ObjectOrigin.User);
            item.Label = text;
            item.LabelSource = LabelSource.User;
            item.Reviewed = true;
            item.Position = position;
            item.Normal = normal;
            item.Placement = "manual";
            item.Confidence = 1;
            item.FirstSeenMs = atMs;
            _edits.Add(new TagEdit { ObjectKey = key, Action = "add", After = text, AtUtc = atUtc });
            Version++;
            return item;
        }

        /// <summary>
        /// A person's label. The vision model's label stays as the AI label, and later detections never replace this one.
        /// False when the label is empty or the object cannot be changed now (<see cref="CanEdit"/>).
        /// </summary>
        public bool Rename(string key, string label, string atUtc)
        {
            string text = Clean(label);
            if (text.Length == 0 || !_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            string before = item.Label;
            if (item.Origin == ObjectOrigin.Vision && item.AiLabel == null) item.AiLabel = before;
            item.Label = text;
            item.LabelSource = LabelSource.User;
            item.Reviewed = true;
            _edits.Add(new TagEdit { ObjectKey = key, Action = "relabel", Before = before, After = text, AtUtc = atUtc });
            Version++;
            return true;
        }

        /// <summary>A person says the label is right: it becomes theirs, so later detections leave it alone. False when it cannot be changed now.</summary>
        public bool Confirm(string key, string atUtc)
        {
            if (!_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            item.Reviewed = true;
            item.LabelSource = LabelSource.User;
            _edits.Add(new TagEdit { ObjectKey = key, Action = "confirm", Before = item.Label, After = item.Label, AtUtc = atUtc });
            Version++;
            return true;
        }

        /// <summary>
        /// A person deletes the object: it is hidden and left out of the export, and stays deleted when seen again. False
        /// when it is already deleted or cannot be changed now.
        /// </summary>
        public bool Delete(string key, string atUtc)
        {
            if (!_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            item.Deleted = true;
            _edits.Add(new TagEdit { ObjectKey = key, Action = "delete", Before = item.Label, AtUtc = atUtc });
            Version++;
            return true;
        }

        /// <summary>
        /// A person moves the object to <paramref name="position"/> (Unity's frame), where their finger's ray met the
        /// room. The place becomes theirs: later sightings of a vision track leave it there (the track still fuses them
        /// where the model sees the object, so they join this object rather than make another), its estimated box moves
        /// with it, its placement becomes "manual", and the move is logged with both places. Its label and who chose it
        /// stay. False when it cannot be moved now (<see cref="CanMove"/>) or the place is not finite.
        /// </summary>
        public bool Move(string key, Vec3 position, Vec3? normal, string atUtc)
        {
            if (!position.IsFinite || !_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanMove(item)) return false;
            Vec3 from = item.Position;
            if (item.Box.HasValue)
            {
                OrientedBox box = item.Box.Value;
                item.Box = new OrientedBox(box.Center + (position - from), box.Rotation, box.Size);
            }
            item.Position = position;
            if (normal.HasValue && normal.Value.IsFinite) item.Normal = normal;
            item.Placement = "manual";
            item.Moved = true;
            item.Reviewed = true;
            _edits.Add(new TagEdit { ObjectKey = key, Action = "move", Before = item.Label, After = item.Label, From = from, To = position, AtUtc = atUtc });
            Version++;
            return true;
        }

        /// <summary>
        /// A person sets some of the object's facts (<see cref="ObjectFacts.Keys"/>): each of <paramref name="factKeys"/>
        /// takes its value in <paramref name="values"/>, or is cleared when that has none. The values become theirs, so a
        /// later sighting or measurement leaves them, and a cleared fact stays empty. Each fact that changed, in value or in
        /// whose it is, is logged as a "fact" edit with its value before and after; its label stays. False when the object
        /// cannot be changed now (<see cref="CanEdit"/>), a key is not a fact, or nothing changed.
        /// </summary>
        public bool SetFacts(string key, ObjectFacts values, IEnumerable<string> factKeys, string atUtc)
        {
            if (factKeys == null || !_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            var keys = new List<string>();
            foreach (string factKey in factKeys)
            {
                if (factKey == null || !IsFactKey(factKey)) return false;
                if (!keys.Contains(factKey)) keys.Add(factKey);
            }
            SourcedFacts facts = item.Facts;
            var changes = new List<TagEdit>();
            foreach (string factKey in keys)
            {
                JToken before = facts.Facts.ValueJson(factKey);
                JToken after = values?.ValueJson(factKey);
                bool theirs = facts.SourceOf(factKey) == FactSource.User && (before != null || facts.ClearedByUser(factKey));
                // Unchanged: the same value, already theirs, or still none (clearing what nobody set says nothing).
                if (JToken.DeepEquals(before, after) && (theirs || before == null)) continue;
                facts = facts.WithUser(factKey, values);
                changes.Add(new TagEdit { ObjectKey = key, Action = "fact", Before = item.Label, After = item.Label, Field = factKey, ValueBefore = before, ValueAfter = after, AtUtc = atUtc });
            }
            if (changes.Count == 0) return false;
            item.Facts = facts;
            _edits.AddRange(changes);
            Version++;
            return true;
        }

        /// <summary>
        /// A person writes the object's description (white space squeezed, at most <see cref="MaxDescriptionChars"/>; empty
        /// clears it). It becomes theirs, so later sightings leave it. Logged as a "fact" edit of "description". False when
        /// the object cannot be changed now or nothing changed.
        /// </summary>
        public bool SetDescription(string key, string text, string atUtc)
        {
            if (!_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            string after = TagFields.Squeeze(text, MaxDescriptionChars);
            string before = item.Description ?? string.Empty;
            if (item.DescriptionByUser && before == after) return false;
            item.Description = after.Length > 0 ? after : null;
            item.DescriptionByUser = true;
            _edits.Add(new TagEdit
            {
                ObjectKey = key, Action = "fact", Before = item.Label, After = item.Label, Field = "description",
                ValueBefore = before.Length > 0 ? new JValue(before) : null, ValueAfter = after.Length > 0 ? new JValue(after) : null, AtUtc = atUtc,
            });
            Version++;
            return true;
        }

        /// <summary>
        /// A person sets one of their own fields (<see cref="TaggedObject.Fields"/>): a new name is added at the end, a known
        /// one (case ignored) takes the new spelling, type and value in its place. The value must fit the type
        /// (<see cref="TagFields.Normalize"/>). Logged as a "field" edit with the type and value before and after. False
        /// when the object cannot be changed now, the name is blank or one of Memory's own fields (those are set with
        /// <see cref="SetFacts"/> and <see cref="SetDescription"/>), the value does not fit, the object already holds
        /// <see cref="TagFields.MaxFields"/> fields, or nothing changed.
        /// </summary>
        public bool SetField(string key, string fieldKey, FieldType type, object value, string atUtc)
        {
            if (!_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            string name = TagFields.CleanKey(fieldKey);
            object normalized = TagFields.Normalize(type, value);
            if (name.Length == 0 || TagFields.IsMemoryKey(name) || normalized == null) return false;
            int index = TagFields.IndexOf(item.FieldList, name);
            TagField old = index >= 0 ? item.FieldList[index] : null;
            if (old == null && item.FieldList.Count >= TagFields.MaxFields) return false;
            var field = new TagField(name, type, normalized);
            if (old != null && old.Key == name && old.Type == type && JToken.DeepEquals(old.ValueJson(), field.ValueJson())) return false;
            if (old != null) item.FieldList[index] = field;
            else item.FieldList.Add(field);
            _edits.Add(new TagEdit
            {
                ObjectKey = key, Action = "field", Before = item.Label, After = item.Label, Field = name,
                FieldTypeBefore = old != null ? TagFields.TypeName(old.Type) : null, FieldTypeAfter = TagFields.TypeName(type),
                ValueBefore = old?.ValueJson(), ValueAfter = field.ValueJson(), AtUtc = atUtc,
            });
            Version++;
            return true;
        }

        /// <summary>A person removes one of their own fields (case ignored). Logged as a "field" edit with nothing after. False when the object cannot be changed now or has no such field.</summary>
        public bool RemoveField(string key, string fieldKey, string atUtc)
        {
            if (!_byKey.TryGetValue(key ?? string.Empty, out TaggedObject item) || !CanEdit(item)) return false;
            int index = TagFields.IndexOf(item.FieldList, TagFields.CleanKey(fieldKey));
            if (index < 0) return false;
            TagField old = item.FieldList[index];
            item.FieldList.RemoveAt(index);
            _edits.Add(new TagEdit
            {
                ObjectKey = key, Action = "field", Before = item.Label, After = item.Label, Field = old.Key,
                FieldTypeBefore = TagFields.TypeName(old.Type), ValueBefore = old.ValueJson(), AtUtc = atUtc,
            });
            Version++;
            return true;
        }

        private static bool IsFactKey(string key)
        {
            foreach (string fact in ObjectFacts.Keys)
            {
                if (fact == key) return true;
            }
            return false;
        }

        /// <summary>
        /// Starts a new scan: the vision tracks and hand-placed tags of the last one go, with their edits. The room's
        /// scene volumes stay, with a person's labels and deletions, and with what adopted tracks taught them, but not the
        /// frame an adopted track was seen in (its image box, frame and capture index): those name the last scan's frames.
        /// </summary>
        public void ClearSession()
        {
            var keep = new List<TaggedObject>();
            foreach (TaggedObject item in _ordered)
            {
                if (item.Origin == ObjectOrigin.Scene) keep.Add(item);
                else _byKey.Remove(item.Key);
            }
            _ordered.Clear();
            _ordered.AddRange(keep);
            foreach (TaggedObject item in keep)
            {
                item.ImageBox = null;
                item.FrameId = null;
                item.CaptureIndex = null;
                item.BestScore = -1;
            }
            _edits.RemoveAll(edit => !_byKey.ContainsKey(edit.ObjectKey ?? string.Empty));
            Version++;
        }

        /// <summary>
        /// Consent for the scan was withdrawn: what <see cref="ClearSession"/> drops goes, and the room's scene volumes also
        /// forget what the vision model told them, which came from frames that are being deleted: its label, the
        /// description and its facts. A volume's measured size and category, and a person's label, facts and deletion, stay.
        /// A fact does not say which scan it came from, so the model's facts from earlier scans go too.
        /// </summary>
        public void Withdraw()
        {
            ClearSession();
            foreach (TaggedObject item in _ordered)
            {
                item.AiLabel = null;
                if (!item.DescriptionByUser) item.Description = null;
                item.Facts = item.Facts.Without(FactSource.Vision);
            }
            Version++;
        }

        /// <summary>The line a pin and the edit panel show: the label, then size, mass, colours and materials as far as known.</summary>
        public static string Summary(TaggedObject item)
        {
            if (item == null) return string.Empty;
            string facts = FactsText.Summary(item.Facts.Facts);
            return facts.Length > 0 ? item.Label + " · " + facts : item.Label;
        }

        private TaggedObject Add(string key, ObjectOrigin origin)
        {
            var item = new TaggedObject(key, _nextOrder++, origin, _newObjectId?.Invoke());
            _byKey[key] = item;
            _ordered.Add(item);
            return item;
        }

        private static void TakeWords(TaggedObject item, VisionSighting sighting, bool best)
        {
            if (sighting.Facts != null && !sighting.Facts.IsEmpty)
            {
                item.Facts = item.Facts.MergedWith(SourcedFacts.Of(sighting.Facts, FactSource.Vision), best);
            }
            string description = sighting.Description != null ? sighting.Description.Trim() : string.Empty;
            if (description.Length > 0 && !item.DescriptionByUser && (best || string.IsNullOrEmpty(item.Description))) item.Description = description;
        }

        private static string Clean(string label)
        {
            if (label == null) return string.Empty;
            string text = string.Join(" ", label.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return text.Length > MaxLabelChars ? text.Substring(0, MaxLabelChars).Trim() : text;
        }

        private static double Clamp01(double value)
        {
            if (double.IsNaN(value)) return 0;
            return value < 0 ? 0 : value > 1 ? 1 : value;
        }
    }
}
