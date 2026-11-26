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
        /// The session's document: the space (one per session), the device, the frames, an object per track the table
        /// still holds, and the planes. Bounds are computed from the content.
        /// </summary>
        public static ScanExtras Build(string sessionId, string createdAtUtc, string updatedAtUtc, ScanDevice device,
                                       IEnumerable<ScanFrame> frames, TrackTable tracks, IEnumerable<ScanPlane> planes)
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
            if (tracks != null)
            {
                foreach (Track track in tracks.Tracks)
                {
                    extras.Objects.Add(ScanObject.FromTrack(track, sessionId));
                }
            }
            if (planes != null) extras.Planes.AddRange(planes);
            extras.Bounds = extras.ComputeBounds();
            return extras;
        }

        private static double Finite(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? 0 : value;
        }
    }
}
