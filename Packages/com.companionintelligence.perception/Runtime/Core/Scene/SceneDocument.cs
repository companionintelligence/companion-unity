using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Capture;
using Companion.Perception.Extras;
using Companion.Perception.Tracking;
using Companion.Perception.Vocabulary;

namespace Companion.Perception.Scene
{
    /// <summary>
    /// The bits of AR Foundation 6's <c>PlaneClassifications</c> (UnityEngine.XR.ARSubsystems), restated so the engine-free
    /// core can read them: the engine passes <c>(uint)plane.classifications</c>.
    /// </summary>
    public static class PlaneClasses
    {
        public const uint None = 0;
        public const uint Ceiling = 1u << 0;
        public const uint DoorFrame = 1u << 1;
        public const uint Floor = 1u << 2;
        public const uint WallArt = 1u << 3;
        public const uint WallFace = 1u << 4;
        public const uint WindowFrame = 1u << 5;
        public const uint Couch = 1u << 6;
        public const uint Seat = 1u << 7;
        public const uint Table = 1u << 8;
        public const uint InvisibleWallFace = 1u << 9;
        public const uint InnerWallFace = 1u << 10;
        public const uint Other = 1u << 31;

        /// <summary>
        /// The tag a plane's classification stands for, most specific first (a wall with art on it is wall art). The Meta
        /// label is then the vocabulary's, so planes and detections share one set of words. "other" when unclassified.
        /// </summary>
        public static string Tag(uint classifications)
        {
            if ((classifications & Floor) != 0) return "floor";
            if ((classifications & Ceiling) != 0) return "ceiling";
            if ((classifications & DoorFrame) != 0) return "door";
            if ((classifications & WindowFrame) != 0) return "window";
            if ((classifications & WallArt) != 0) return "wall art";
            if ((classifications & InvisibleWallFace) != 0) return "invisible wall";
            if ((classifications & (WallFace | InnerWallFace)) != 0) return "wall";
            if ((classifications & Table) != 0) return "table";
            if ((classifications & Couch) != 0) return "couch";
            if ((classifications & Seat) != 0) return "chair";
            return "other";
        }
    }

    /// <summary>
    /// Builds the scan extras v2 document of one capture session from what the scanner saw: its keyframes, the tracks the
    /// detections made, and the planes the XR runtime found. Poses are Unity's (<see cref="ScanSpace.UnityWorldFrame"/>),
    /// the XR Origin's world space. Times come in as text, so the core reads no clock.
    /// </summary>
    public static class SceneDocument
    {
        /// <summary>The frame record of one keyframe: its id is the server's file stem (<c>kf-00003</c>), its image the server path.</summary>
        public static ScanFrame Frame(string sessionId, int index, string timestampUtc, PoseF cameraPose, PinholeIntrinsics? pinhole)
        {
            string name = ScanServer.KeyframeFileName(index);
            var frame = new ScanFrame
            {
                Id = FrameId(index),
                TimestampUtc = timestampUtc,
                Image = string.IsNullOrEmpty(sessionId) ? name : "sessions/" + sessionId + "/keyframes/" + name,
                Pose = new ScanPose(new Vec3(cameraPose.X, cameraPose.Y, cameraPose.Z), new Quat(cameraPose.Qx, cameraPose.Qy, cameraPose.Qz, cameraPose.Qw)),
            };
            if (pinhole.HasValue && pinhole.Value.IsValid)
            {
                PinholeIntrinsics k = pinhole.Value;
                frame.Intrinsics = new ScanIntrinsics { Fx = k.Fx, Fy = k.Fy, Cx = k.Cx, Cy = k.Cy, Width = k.Width, Height = k.Height };
            }
            return frame;
        }

        /// <summary>The id a keyframe's frame and its detections share: the server's file stem.</summary>
        public static string FrameId(int index)
        {
            return "kf-" + index.ToString("D5", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A plane the runtime found: its trackable id, its classification bits, its pose (Unity convention: the plane's
        /// normal is its pose's +Y, its size on its own X and Z), its size in metres, and its outline in world space.
        /// </summary>
        public static ScanPlane Plane(string id, uint classifications, PoseF pose, double width, double length, IEnumerable<Vec3> boundaryWorld)
        {
            string tag = PlaneClasses.Tag(classifications);
            var plane = new ScanPlane
            {
                Id = string.IsNullOrEmpty(id) ? "plane" : "plane-" + id,
                Label = tag,
                Semantic = TagVocabulary.Default.ToSemanticLabel(tag),
                Pose = new ScanPose(new Vec3(pose.X, pose.Y, pose.Z), new Quat(pose.Qx, pose.Qy, pose.Qz, pose.Qw)),
                Center = new Vec2(0, 0),
                Size = new Vec2(Finite(width), Finite(length)),
            };
            if (boundaryWorld != null)
            {
                foreach (Vec3 point in boundaryWorld)
                {
                    if (point.IsFinite) plane.Boundary.Add(point);
                }
            }
            return plane;
        }

        /// <summary>
        /// A plane AR Foundation reports, in the extras' own convention (<see cref="ScanPlane"/>: a rectangle on its pose's
        /// x and y, the normal along the pose's +Z). AR Foundation puts the normal on the plane's +Y and its extents on x
        /// and z, so the pose turns by -90° about its x axis (<c>arRotation * Euler(-90, 0, 0)</c>: the old +Y becomes the
        /// new +Z and the old +Z the new -Y), the centre in plane space (x, z) becomes (x, -z), and the size stays.
        /// </summary>
        public static ScanPlane PlaneFromArFoundation(string id, uint classifications, PoseF arPose, Vec2 centerInPlaneSpace, double width,
                                                      double length, IEnumerable<Vec3> boundaryWorld)
        {
            Quat turned = SceneMath.Multiply(SceneMath.Normalized(SceneMath.RotationOf(arPose)), SceneMath.AxisAngle(new Vec3(1, 0, 0), -90));
            var pose = new PoseF(arPose.X, arPose.Y, arPose.Z, (float)turned.X, (float)turned.Y, (float)turned.Z, (float)turned.W);
            ScanPlane plane = Plane(id, classifications, pose, width, length, boundaryWorld);
            if (centerInPlaneSpace.IsFinite) plane.Center = new Vec2(centerInPlaneSpace.X, -centerInPlaneSpace.Y);
            return plane;
        }

        /// <summary>
        /// The session's document: the space (one per session), the device, the frames, an object per track the table
        /// still holds, and the planes. Bounds are computed from the content.
        /// </summary>
        public static ScanExtras Build(string sessionId, string createdAtUtc, string updatedAtUtc, ScanDevice device,
                                       IEnumerable<ScanFrame> frames, TrackTable tracks, IEnumerable<ScanPlane> planes)
        {
            var objects = new List<ScanObject>();
            if (tracks != null)
            {
                foreach (Track track in tracks.Tracks) objects.Add(ScanObject.FromTrack(track, sessionId));
            }
            return BuildWithObjects(sessionId, createdAtUtc, updatedAtUtc, device, frames, objects, planes);
        }

        /// <summary>The session's document with the objects given (the tag book's, <see cref="ObjectFromTag"/>), the planes and the frames.</summary>
        public static ScanExtras BuildWithObjects(string sessionId, string createdAtUtc, string updatedAtUtc, ScanDevice device,
                                                  IEnumerable<ScanFrame> frames, IEnumerable<ScanObject> objects, IEnumerable<ScanPlane> planes)
        {
            if (string.IsNullOrEmpty(sessionId)) throw new ArgumentException("a session id is required", nameof(sessionId));
            var extras = new ScanExtras
            {
                Space = new ScanSpace
                {
                    Id = sessionId,
                    Frame = ScanSpace.UnityWorldFrame,
                    CreatedAtUtc = createdAtUtc,
                    UpdatedAtUtc = updatedAtUtc ?? createdAtUtc,
                },
                Device = device,
            };
            if (frames != null) extras.Frames.AddRange(frames);
            if (objects != null)
            {
                foreach (ScanObject item in objects)
                {
                    if (item != null) extras.Objects.Add(item);
                }
            }
            if (planes != null) extras.Planes.AddRange(planes);
            extras.Bounds = extras.ComputeBounds();
            return extras;
        }

        /// <summary>
        /// A tag book's object as an extras object (Unity's world, as the rest of the document): a vision track is
        /// <c>cv</c> with its track's id, a scene volume <c>device</c> with its anchor id and box, a hand-placed tag
        /// <c>manual</c>. A person's label is the label text; the vision model's stays in <c>ai_label</c>.
        /// </summary>
        public static ScanObject ObjectFromTag(Tagging.TaggedObject item, string sessionId)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            string tag = TagVocabulary.Default.Normalize(item.Label);
            var result = new ScanObject
            {
                Id = item.TrackId.HasValue ? ScanObject.MakeId(sessionId, item.TrackId.Value)
                    : item.SceneObjectId != null && item.Origin == Tagging.ObjectOrigin.Scene ? ScanObject.MakeAnchorId(item.SceneObjectId)
                    : (string.IsNullOrEmpty(sessionId) ? item.Key : sessionId + "-" + item.Key),
                TrackId = item.TrackId ?? 0,
                Label = new ScanLabel(item.Label, tag, TagVocabulary.Default.ToSemanticLabel(tag)),
                Confidence = item.Confidence,
                Source = item.Origin == Tagging.ObjectOrigin.Scene ? ObjectSource.Device
                    : item.Origin == Tagging.ObjectOrigin.User || item.ReviewedByUser ? ObjectSource.Manual
                    : ObjectSource.Cv,
                Pose = new ScanPose(item.Position, item.Rotation),
                Normal = item.Normal,
                AnchorUuid = item.Origin == Tagging.ObjectOrigin.Scene ? item.SceneObjectId : null,
            };
            if (item.Box.HasValue && (item.BoxBasis == "scene-volume" || item.BoxBasis == "scene-mesh"))
            {
                result.Bounds = WorldBounds(item.Box.Value);
            }
            if (item.ImageBox.HasValue)
            {
                result.Observations.Add(new ScanObservation { FrameId = item.FrameId ?? string.Empty, Box = item.ImageBox, Score = item.Confidence });
            }
            if (!string.IsNullOrEmpty(item.AiLabel) && item.AiLabel != item.Label) result.Unknown["ai_label"] = item.AiLabel;
            if (!item.Facts.Facts.IsEmpty) result.Unknown["facts"] = item.Facts.Facts.ToJson();
            if (!string.IsNullOrEmpty(item.Description)) result.Unknown["description"] = item.Description;
            if (item.DescriptionByUser && !string.IsNullOrEmpty(item.Description)) result.Unknown["description_source"] = "user";
            if (item.Fields.Count > 0) result.Unknown["fields"] = Tagging.TagFields.ToJson(item.Fields);
            return result;
        }

        private static ScanBounds WorldBounds(OrientedBox box)
        {
            Vec3 min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
            Vec3 max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
            for (int i = 0; i < 8; i++)
            {
                var local = new Vec3((i & 1) == 0 ? -box.Size.X / 2 : box.Size.X / 2,
                                     (i & 2) == 0 ? -box.Size.Y / 2 : box.Size.Y / 2,
                                     (i & 4) == 0 ? -box.Size.Z / 2 : box.Size.Z / 2);
                Vec3 corner = SceneMath.Transform(box.Center, SceneMath.Normalized(box.Rotation), local);
                min = Vec3.Min(min, corner);
                max = Vec3.Max(max, corner);
            }
            return new ScanBounds((min + max) * 0.5, max - min);
        }

        private static double Finite(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? 0 : value;
        }
    }
}
