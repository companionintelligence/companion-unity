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

        public const string NativeMetric = "native-metric";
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

        private static string Write(int index, double timestampMs, double capturedAtMs, int epoch, PoseF pose,
                                    FrameIntrinsics intrinsics, bool hasImage, KeyframeContext context)
        {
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
            sb.Append('}');
            return sb.ToString();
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
