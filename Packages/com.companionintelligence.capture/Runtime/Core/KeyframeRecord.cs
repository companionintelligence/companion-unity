using System;
using System.Globalization;
using System.Text;

namespace Companion.Capture
{
    /// What a keyframe's pose is the pose of.
    public enum PoseSource
    {
        /// The camera's own pose, from the AR runtime (ARCore, ARKit): exact by contract.
        Camera,
        /// The head pose composed with the camera's lens offset on the head (Camera2's LENS_POSE_*).
        HeadAndLens,
        /// The head pose alone: the camera's offset on the head is not known, so the pose is off by that offset.
        Head,
    }

    /// The optional fields of a keyframe record beyond the web client's, all of which the server keeps verbatim in the
    /// session's keyframes.jsonl.
    public struct KeyframeContext
    {
        /// What one unit of the pose is worth (Companion-Scan src/world/scale-mode.ts). ARCore, ARKit and OpenXR give
        /// metres by contract: `native-metric`. Null leaves it out, as a web provider with no mode does.
        public string ScaleMode;
        /// The build's device name (`quest3`, `aura`, `android`, `ios`, ...). Null leaves it out.
        public string Device;
        /// What the pose is the pose of.
        public PoseSource PoseSource;
        /// Whether to write PoseSource (false keeps the record exactly the web client's shape).
        public bool HasPoseSource;
        /// Whether to write intrinsics.source.
        public bool WriteIntrinsicsSource;

        // The fields below describe one frame, so the capture sets them on its copy of the context for each keyframe.
        // Each is left out while unset.

        /// Which camera took the frame: `left` or `right` (Quest's passthrough cameras).
        public string Camera;
        /// The camera image's own timestamp, in seconds on the runtime's clock (XRCpuImage.timestamp).
        public double? ImageTimestamp;
        /// The camera frame's timestamp in nanoseconds (ARCameraFrameEventArgs.timestampNs), the latest before the image was read.
        public long? FrameTimestampNs;
        /// The head pose the camera pose was made from, before the lens offset, in the server's convention.
        public PoseF? HeadPose;
        /// The camera's lens facts from Camera2.
        public LensFacts Lens;
        /// `tracking`, `limited` or `none` for the head (or the AR camera).
        public string TrackingState;
        /// Battery charge 0..1, and its state (`charging`, `discharging`, `full`, `not-charging`).
        public double? BatteryLevel;
        public string BatteryStatus;
        /// Android's thermal status (PowerManager: 0 none to 6 shutdown) and headroom (1 means throttling soon).
        public int? ThermalStatus;
        public double? ThermalHeadroom;
        /// The depth map sent with the keyframe, described as the server's contract asks (`depth`). Null when the frame
        /// goes without one, which leaves the record exactly as before.
        public KeyframeDepthRecord Depth;
        /// On a device that measures depth, why this keyframe goes without a depth map (`depthMissing`), so a scan says
        /// so without a device log. Null leaves it out.
        public string DepthMissing;

        public const string NativeMetric = "native-metric";
    }

    /// The facts Camera2 reports about the lens that took a frame, as a keyframe record carries them (`lens`): its pose
    /// on the device (LENS_POSE_*), its calibration (LENS_INTRINSIC_CALIBRATION) and Meta's vendor keys.
    public sealed class LensFacts
    {
        public string CameraId;
        /// LENS_POSE_TRANSLATION, metres.
        public float[] Translation;
        /// LENS_POSE_ROTATION, (x, y, z, w).
        public float[] Rotation;
        /// LENS_POSE_REFERENCE.
        public int? Reference;
        /// LENS_INTRINSIC_CALIBRATION: fx, fy, cx, cy, s in pixels of the sensor's active array.
        public float[] Calibration;
        /// Meta's com.meta.extra_metadata.camera_source and .position.
        public int? MetaSource;
        public int? MetaPosition;
    }

    /// Builds the `meta` field of POST /sessions/:id/keyframes, in the shape the web scanner sends
    /// (Companion-Scan src/capture/keyframes.ts): index, timestamp, capturedAt, pose, epoch and intrinsics.
    public static class KeyframeRecord
    {
        /// The web client's fields only, as the Aura scaffold wrote them.
        public static string ToJson(int index, double timestampMs, double capturedAtMs, int epoch,
                                    PoseF pose, FrameIntrinsics intrinsics)
        {
            return ToJson(index, timestampMs, capturedAtMs, epoch, pose, intrinsics, default);
        }

        /// The record with the optional fields of `context`. `pose` must already be in the server's convention
        /// (PoseConvention.ToRightHanded).
        public static string ToJson(int index, double timestampMs, double capturedAtMs, int epoch,
                                    PoseF pose, FrameIntrinsics intrinsics, KeyframeContext context)
        {
            return Write(index, timestampMs, capturedAtMs, epoch, pose, intrinsics, true, context);
        }

        /// A pose-only record, for a device that gives no camera frames (PICO 4 Pro): the keyframe record's index,
        /// timestamps, epoch and pose, with `"image": null` and no intrinsics, so a later tool can tell it from a keyframe.
        /// These are kept on the device (LocalSessionRecorder): the server's keyframe route needs an image.
        public static string ToPoseJson(int index, double timestampMs, double capturedAtMs, int epoch, PoseF pose,
                                        KeyframeContext context)
        {
            return Write(index, timestampMs, capturedAtMs, epoch, pose, default, false, context);
        }

        /// Reject corrupt geometry before JsonText.Number can substitute a plausible-looking zero.
        public static bool ValidSample(double timestampMs, double capturedAtMs, PoseF pose)
        {
            return timestampMs >= 0 && IsFinite(timestampMs) && capturedAtMs >= 0 && IsFinite(capturedAtMs) &&
                   PoseMath.IsRigid(pose);
        }

        private static string Write(int index, double timestampMs, double capturedAtMs, int epoch, PoseF pose,
                                    FrameIntrinsics intrinsics, bool hasImage, KeyframeContext context)
        {
            if (index < 0 || epoch < 0 || !ValidSample(timestampMs, capturedAtMs, pose))
                throw new ArgumentException("Invalid keyframe identity, time or pose");
            if (hasImage && !intrinsics.IsValid) throw new ArgumentException("Invalid frame intrinsics", nameof(intrinsics));
            if (context.Depth != null && !context.Depth.IsValid) throw new ArgumentException("Invalid depth view", nameof(context));
            var sb = new StringBuilder(448);
            sb.Append('{');
            sb.Append("\"index\":").Append(Int(index));
            sb.Append(",\"timestamp\":").Append(Num(timestampMs));
            sb.Append(",\"capturedAt\":").Append(Num(capturedAtMs));
            sb.Append(",\"epoch\":").Append(Int(epoch));
            sb.Append(",\"pose\":{\"position\":{\"x\":").Append(Num(pose.X))
              .Append(",\"y\":").Append(Num(pose.Y))
              .Append(",\"z\":").Append(Num(pose.Z))
              .Append("},\"rotation\":{\"x\":").Append(Num(pose.Qx))
              .Append(",\"y\":").Append(Num(pose.Qy))
              .Append(",\"z\":").Append(Num(pose.Qz))
              .Append(",\"w\":").Append(Num(pose.Qw))
              .Append("}}");
            if (hasImage)
            {
                sb.Append(",\"intrinsics\":{\"fovYDeg\":").Append(Num(intrinsics.FovYDeg))
                  .Append(",\"aspect\":").Append(Num(intrinsics.Aspect))
                  .Append(",\"width\":").Append(Int(intrinsics.Width))
                  .Append(",\"height\":").Append(Int(intrinsics.Height))
                  .Append(",\"sourceWidth\":").Append(Int(intrinsics.SourceWidth))
                  .Append(",\"sourceHeight\":").Append(Int(intrinsics.SourceHeight));
                if (intrinsics.HasPinhole)
                {
                    sb.Append(",\"fx\":").Append(Num(intrinsics.Fx))
                      .Append(",\"fy\":").Append(Num(intrinsics.Fy))
                      .Append(",\"cx\":").Append(Num(intrinsics.Cx))
                      .Append(",\"cy\":").Append(Num(intrinsics.Cy));
                }
                if (context.WriteIntrinsicsSource)
                {
                    sb.Append(",\"source\":");
                    JsonText.AppendString(sb, IntrinsicsSourceName(intrinsics.Source));
                    // The AR runtime gives every frame its own pinhole (ARKit's focal length moves as the lens refocuses).
                    // Saying so lets the server solve the walk's lens from them instead of holding it to one (Companion-Scan
                    // server/colmap/pose_refine.ts reads intrinsics.perFrame).
                    if (intrinsics.HasPinhole && intrinsics.Source == IntrinsicsSource.Runtime) sb.Append(",\"perFrame\":true");
                }
                sb.Append('}');
            }
            else
            {
                sb.Append(",\"image\":null");
            }
            if (!string.IsNullOrEmpty(context.ScaleMode))
            {
                sb.Append(",\"scaleMode\":");
                JsonText.AppendString(sb, context.ScaleMode);
            }
            if (!string.IsNullOrEmpty(context.Device))
            {
                sb.Append(",\"device\":");
                JsonText.AppendString(sb, context.Device);
            }
            if (context.HasPoseSource)
            {
                sb.Append(",\"poseSource\":");
                JsonText.AppendString(sb, PoseSourceName(context.PoseSource));
            }
            WriteFrameFacts(sb, context);
            sb.Append('}');
            return sb.ToString();
        }

        /// The per-frame fields of the context: the camera, its timestamps, the head pose, the lens, tracking and the
        /// device's battery and heat. Each is written only when set.
        private static void WriteFrameFacts(StringBuilder sb, KeyframeContext context)
        {
            if (!string.IsNullOrEmpty(context.Camera))
            {
                sb.Append(",\"camera\":");
                JsonText.AppendString(sb, context.Camera);
            }
            if (context.ImageTimestamp >= 0 && IsFinite(context.ImageTimestamp.Value))
            {
                sb.Append(",\"imageTimestamp\":").Append(Num(context.ImageTimestamp.Value));
            }
            if (context.FrameTimestampNs >= 0)
            {
                sb.Append(",\"frameTimestampNs\":").Append(context.FrameTimestampNs.Value.ToString(CultureInfo.InvariantCulture));
            }
            if (context.HeadPose.HasValue && PoseMath.IsRigid(context.HeadPose.Value))
            {
                PoseF head = context.HeadPose.Value;
                sb.Append(",\"headPose\":{\"position\":{\"x\":").Append(Num(head.X))
                  .Append(",\"y\":").Append(Num(head.Y))
                  .Append(",\"z\":").Append(Num(head.Z))
                  .Append("},\"rotation\":{\"x\":").Append(Num(head.Qx))
                  .Append(",\"y\":").Append(Num(head.Qy))
                  .Append(",\"z\":").Append(Num(head.Qz))
                  .Append(",\"w\":").Append(Num(head.Qw))
                  .Append("}}");
            }
            if (context.Lens != null)
            {
                LensFacts lens = context.Lens;
                sb.Append(",\"lens\":{");
                bool first = true;
                if (!string.IsNullOrEmpty(lens.CameraId))
                {
                    sb.Append("\"cameraId\":");
                    JsonText.AppendString(sb, lens.CameraId);
                    first = false;
                }
                AppendFloats(sb, "translation", lens.Translation, ref first);
                AppendFloats(sb, "rotation", lens.Rotation, ref first);
                AppendInt(sb, "reference", lens.Reference, ref first);
                AppendFloats(sb, "calibration", lens.Calibration, ref first);
                AppendInt(sb, "metaSource", lens.MetaSource, ref first);
                AppendInt(sb, "metaPosition", lens.MetaPosition, ref first);
                sb.Append('}');
            }
            if (!string.IsNullOrEmpty(context.TrackingState))
            {
                sb.Append(",\"trackingState\":");
                JsonText.AppendString(sb, context.TrackingState);
            }
            if ((context.BatteryLevel.HasValue && IsFinite(context.BatteryLevel.Value)) || !string.IsNullOrEmpty(context.BatteryStatus))
            {
                sb.Append(",\"battery\":{");
                bool first = true;
                if (context.BatteryLevel.HasValue && IsFinite(context.BatteryLevel.Value))
                {
                    sb.Append("\"level\":").Append(Num(context.BatteryLevel.Value));
                    first = false;
                }
                if (!string.IsNullOrEmpty(context.BatteryStatus))
                {
                    if (!first) sb.Append(',');
                    sb.Append("\"status\":");
                    JsonText.AppendString(sb, context.BatteryStatus);
                }
                sb.Append('}');
            }
            if (context.ThermalStatus.HasValue || (context.ThermalHeadroom.HasValue && IsFinite(context.ThermalHeadroom.Value)))
            {
                sb.Append(",\"thermal\":{");
                bool first = true;
                AppendInt(sb, "status", context.ThermalStatus, ref first);
                if (context.ThermalHeadroom.HasValue && IsFinite(context.ThermalHeadroom.Value))
                {
                    if (!first) sb.Append(',');
                    sb.Append("\"headroom\":").Append(Num(context.ThermalHeadroom.Value));
                }
                sb.Append('}');
            }
            if (context.Depth != null) WriteDepth(sb, context.Depth);
            else if (!string.IsNullOrEmpty(context.DepthMissing))
            {
                sb.Append(",\"depthMissing\":");
                JsonText.AppendString(sb, context.DepthMissing);
            }
        }

        /// The `depth` field: the record of the depth map sent with the keyframe, in the server's contract
        /// (Companion-Scan docs/pipelines/keyframe-depth.md). Units and kind are fixed: millimetres along the view's axis.
        private static void WriteDepth(StringBuilder sb, KeyframeDepthRecord depth)
        {
            PinholeIntrinsics k = depth.Intrinsics;
            PoseF pose = depth.Pose;
            sb.Append(",\"depth\":{\"width\":").Append(Int(k.Width))
              .Append(",\"height\":").Append(Int(k.Height))
              .Append(",\"units\":\"mm\",\"kind\":\"z\"")
              .Append(",\"pose\":{\"position\":{\"x\":").Append(Num(pose.X))
              .Append(",\"y\":").Append(Num(pose.Y))
              .Append(",\"z\":").Append(Num(pose.Z))
              .Append("},\"rotation\":{\"x\":").Append(Num(pose.Qx))
              .Append(",\"y\":").Append(Num(pose.Qy))
              .Append(",\"z\":").Append(Num(pose.Qz))
              .Append(",\"w\":").Append(Num(pose.Qw))
              .Append("}},\"intrinsics\":{\"fx\":").Append(Num(k.Fx))
              .Append(",\"fy\":").Append(Num(k.Fy))
              .Append(",\"cx\":").Append(Num(k.Cx))
              .Append(",\"cy\":").Append(Num(k.Cy))
              .Append("},\"source\":");
            JsonText.AppendString(sb, string.IsNullOrEmpty(depth.Source) ? KeyframeDepthRecord.MetaEnvironmentDepth : depth.Source);
            if (depth.TimestampNs.HasValue && depth.TimestampNs.Value >= 0)
            {
                sb.Append(",\"timestampNs\":").Append(depth.TimestampNs.Value.ToString(CultureInfo.InvariantCulture));
            }
            if (depth.NearM.HasValue && IsFinite(depth.NearM.Value) && depth.NearM.Value > 0)
            {
                sb.Append(",\"nearM\":").Append(Num(depth.NearM.Value));
            }
            if (depth.FarM.HasValue && IsFinite(depth.FarM.Value) && depth.FarM.Value > 0)
            {
                sb.Append(",\"farM\":").Append(Num(depth.FarM.Value));
            }
            sb.Append('}');
        }

        private static void AppendFloats(StringBuilder sb, string name, float[] values, ref bool first)
        {
            if (values == null || values.Length == 0) return;
            foreach (float value in values) if (!IsFinite(value)) return;
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(name).Append("\":[");
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Num(values[i]));
            }
            sb.Append(']');
        }

        private static void AppendInt(StringBuilder sb, string name, int? value, ref bool first)
        {
            if (!value.HasValue) return;
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(name).Append("\":").Append(Int(value.Value));
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// The name a record uses for a pose source.
        public static string PoseSourceName(PoseSource source)
        {
            switch (source)
            {
                case PoseSource.HeadAndLens:
                    return "head+lens";
                case PoseSource.Head:
                    return "head";
                default:
                    return "camera";
            }
        }

        /// The name a record uses for an intrinsics source.
        public static string IntrinsicsSourceName(IntrinsicsSource source)
        {
            switch (source)
            {
                case IntrinsicsSource.Runtime:
                    return "runtime";
                case IntrinsicsSource.Calibration:
                    return "camera2-calibration";
                case IntrinsicsSource.FocalLengthEstimate:
                    return "camera2-focal-length-estimate";
                case IntrinsicsSource.AssumedFieldOfView:
                    return "assumed-fov";
                default:
                    return "none";
            }
        }

        private static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Num(double value)
        {
            return JsonText.Number(value);
        }
    }
}
