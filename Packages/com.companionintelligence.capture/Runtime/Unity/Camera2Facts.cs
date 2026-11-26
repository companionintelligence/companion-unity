using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Companion.Capture
{
    /// The Camera2 characteristics of one camera, read over JNI on Android: what the intrinsics and the lens pose are made
    /// from (Camera2Intrinsics, CameraExtrinsics). The Aura probe's CameraFacts, in C#. Reading characteristics needs no
    /// permission. Everything is optional: a camera that does not report a value leaves it null, and off Android nothing is
    /// read at all.
    public sealed class Camera2Facts
    {
        public string Id;
        public float[] LensPoseTranslation;
        public float[] LensPoseRotation;
        public int? LensPoseReference;
        public float[] IntrinsicCalibration;
        public float[] FocalLengthsMm;
        public float PhysicalWidthMm;
        public float PhysicalHeightMm;
        public int PixelArrayWidth;
        public int PixelArrayHeight;
        public PixelRect? ActiveArray;
        public PixelRect? PreCorrectionActiveArray;
        public int? SensorOrientation;
        public int? LensFacing;
        /// Meta's vendor keys on Quest (com.meta.extra_metadata.camera_source and .position): 0 = passthrough, and 0 = left.
        public int? MetaCameraSource;
        public int? MetaPosition;

        /// True when both halves of the lens pose were reported.
        public bool HasLensPose => LensPoseTranslation != null && LensPoseTranslation.Length >= 3 &&
                                   LensPoseRotation != null && LensPoseRotation.Length >= 4;

        /// The camera's pose on the head (Unity convention), or the identity when the lens pose is not reported.
        public PoseF HeadFromCamera(out bool complete)
        {
            return CameraExtrinsics.HeadFromCamera(LensPoseTranslation, LensPoseRotation, out complete);
        }

        /// The stream's intrinsics from these facts: a plausible calibration, else the focal-length estimate.
        public IntrinsicsSource StreamIntrinsics(int streamWidth, int streamHeight, out PinholeIntrinsics intrinsics)
        {
            return Camera2Intrinsics.Choose(IntrinsicCalibration, PreCorrectionActiveArray, ActiveArray, FocalLengthsMm,
                                            PhysicalWidthMm, PhysicalHeightMm, PixelArrayWidth, PixelArrayHeight,
                                            streamWidth, streamHeight, out intrinsics);
        }

        /// One line for the log, with every value as Camera2 reported it.
        public string Describe()
        {
            var sb = new StringBuilder();
            sb.Append("camera ").Append(Id);
            sb.Append(" facing ").Append(LensFacing.HasValue ? LensFacing.Value.ToString() : "?");
            sb.Append(" orientation ").Append(SensorOrientation.HasValue ? SensorOrientation.Value.ToString() : "?");
            sb.Append(" lensPose t=").Append(Join(LensPoseTranslation)).Append(" q=").Append(Join(LensPoseRotation));
            sb.Append(" ref=").Append(LensPoseReference.HasValue ? LensPoseReference.Value.ToString() : "?");
            sb.Append(" calibration=").Append(Join(IntrinsicCalibration));
            sb.Append(" focal=").Append(Join(FocalLengthsMm)).Append("mm");
            sb.Append(" physical=").Append(PhysicalWidthMm).Append('x').Append(PhysicalHeightMm).Append("mm");
            sb.Append(" pixels=").Append(PixelArrayWidth).Append('x').Append(PixelArrayHeight);
            if (ActiveArray.HasValue) sb.Append(" active=").Append(ActiveArray.Value.Width).Append('x').Append(ActiveArray.Value.Height);
            if (MetaCameraSource.HasValue) sb.Append(" meta.source=").Append(MetaCameraSource.Value);
            if (MetaPosition.HasValue) sb.Append(" meta.position=").Append(MetaPosition.Value);
            return sb.ToString();
        }

        private static string Join(float[] values)
        {
            return values == null ? "none" : "[" + string.Join(", ", values) + "]";
        }

        /// Every camera's facts; empty off Android or when Camera2 cannot be reached.
        public static List<Camera2Facts> ReadAll()
        {
            var all = new List<Camera2Facts>();
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject manager = activity.Call<AndroidJavaObject>("getSystemService", "camera"))
                {
                    if (manager == null) return all;
                    string[] ids = manager.Call<string[]>("getCameraIdList");
                    foreach (string id in ids ?? new string[0])
                    {
                        try
                        {
                            using (AndroidJavaObject characteristics = manager.Call<AndroidJavaObject>("getCameraCharacteristics", id))
                            {
                                all.Add(Read(id, characteristics));
                            }
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning("[scan] Camera2 camera " + id + " could not be read: " + e.Message);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] Camera2 could not be reached: " + e.Message);
            }
#endif
            return all;
        }

        /// The Quest's left passthrough camera, the one Meta OpenXR's mono CPU image comes from: Meta's vendor keys when
        /// they are readable (source 0, position 0), else camera "50", Meta's id for it. Null when none is found.
        public static Camera2Facts QuestLeftPassthrough(List<Camera2Facts> all)
        {
            if (all == null) return null;
            foreach (Camera2Facts f in all)
            {
                if (f.MetaCameraSource == 0 && f.MetaPosition == 0) return f;
            }
            foreach (Camera2Facts f in all)
            {
                if (f.Id == "50") return f;
            }
            return null;
        }

        /// The camera Unity's WebCamTexture opened, by the number in its device name ("Camera 0" is Camera2 id "0").
        public static Camera2Facts ForWebCamName(List<Camera2Facts> all, string webCamName)
        {
            if (all == null || all.Count == 0) return null;
            string digits = "";
            foreach (char c in webCamName ?? "")
            {
                if (char.IsDigit(c)) digits += c;
            }
            foreach (Camera2Facts f in all)
            {
                if (f.Id == digits) return f;
            }
            return all.Count == 1 ? all[0] : null;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static Camera2Facts Read(string id, AndroidJavaObject characteristics)
        {
            var facts = new Camera2Facts { Id = id };
            using (var keys = new AndroidJavaClass("android.hardware.camera2.CameraCharacteristics"))
            {
                facts.LensPoseTranslation = FloatArray(characteristics, keys, "LENS_POSE_TRANSLATION");
                facts.LensPoseRotation = FloatArray(characteristics, keys, "LENS_POSE_ROTATION");
                facts.LensPoseReference = Integer(characteristics, keys, "LENS_POSE_REFERENCE");
                facts.IntrinsicCalibration = FloatArray(characteristics, keys, "LENS_INTRINSIC_CALIBRATION");
                facts.FocalLengthsMm = FloatArray(characteristics, keys, "LENS_INFO_AVAILABLE_FOCAL_LENGTHS");
                facts.SensorOrientation = Integer(characteristics, keys, "SENSOR_ORIENTATION");
                facts.LensFacing = Integer(characteristics, keys, "LENS_FACING");
                facts.ActiveArray = Rect(characteristics, keys, "SENSOR_INFO_ACTIVE_ARRAY_SIZE");
                facts.PreCorrectionActiveArray = Rect(characteristics, keys, "SENSOR_INFO_PRE_CORRECTION_ACTIVE_ARRAY_SIZE");
                using (AndroidJavaObject physical = Value(characteristics, keys, "SENSOR_INFO_PHYSICAL_SIZE"))
                {
                    if (physical != null)
                    {
                        facts.PhysicalWidthMm = physical.Call<float>("getWidth");
                        facts.PhysicalHeightMm = physical.Call<float>("getHeight");
                    }
                }
                using (AndroidJavaObject pixels = Value(characteristics, keys, "SENSOR_INFO_PIXEL_ARRAY_SIZE"))
                {
                    if (pixels != null)
                    {
                        facts.PixelArrayWidth = pixels.Call<int>("getWidth");
                        facts.PixelArrayHeight = pixels.Call<int>("getHeight");
                    }
                }
            }
            ReadMetaKeys(characteristics, facts);
            return facts;
        }

        /// Meta's vendor keys are not constants of CameraCharacteristics, so they are found by name in getKeys().
        private static void ReadMetaKeys(AndroidJavaObject characteristics, Camera2Facts facts)
        {
            try
            {
                using (AndroidJavaObject list = characteristics.Call<AndroidJavaObject>("getKeys"))
                {
                    int count = list.Call<int>("size");
                    for (int i = 0; i < count; i++)
                    {
                        using (AndroidJavaObject key = list.Call<AndroidJavaObject>("get", i))
                        {
                            string name = key.Call<string>("getName");
                            if (name != "com.meta.extra_metadata.camera_source" && name != "com.meta.extra_metadata.position") continue;
                            using (AndroidJavaObject value = characteristics.Call<AndroidJavaObject>("get", key))
                            {
                                int? number = AsInt(value);
                                if (name.EndsWith("camera_source")) facts.MetaCameraSource = number;
                                else facts.MetaPosition = number;
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] Camera2 keys of camera " + facts.Id + " could not be listed: " + e.Message);
            }
        }

        private static AndroidJavaObject Value(AndroidJavaObject characteristics, AndroidJavaClass keys, string field)
        {
            try
            {
                using (AndroidJavaObject key = keys.GetStatic<AndroidJavaObject>(field))
                {
                    return key == null ? null : characteristics.Call<AndroidJavaObject>("get", key);
                }
            }
            catch (Exception)
            {
                return null; // a key this Android version does not have
            }
        }

        private static float[] FloatArray(AndroidJavaObject characteristics, AndroidJavaClass keys, string field)
        {
            using (AndroidJavaObject value = Value(characteristics, keys, field))
            {
                if (value == null) return null;
                try
                {
                    return AndroidJNIHelper.ConvertFromJNIArray<float[]>(value.GetRawObject());
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        private static int? Integer(AndroidJavaObject characteristics, AndroidJavaClass keys, string field)
        {
            using (AndroidJavaObject value = Value(characteristics, keys, field))
            {
                return AsInt(value);
            }
        }

        private static int? AsInt(AndroidJavaObject value)
        {
            if (value == null) return null;
            try
            {
                return value.Call<int>("intValue");
            }
            catch (Exception)
            {
                try
                {
                    byte[] bytes = AndroidJNIHelper.ConvertFromJNIArray<byte[]>(value.GetRawObject());
                    return bytes != null && bytes.Length > 0 ? bytes[0] : (int?)null;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        private static PixelRect? Rect(AndroidJavaObject characteristics, AndroidJavaClass keys, string field)
        {
            using (AndroidJavaObject rect = Value(characteristics, keys, field))
            {
                if (rect == null) return null;
                return new PixelRect(rect.Get<int>("left"), rect.Get<int>("top"), rect.Get<int>("right"), rect.Get<int>("bottom"));
            }
        }
#endif
    }
}
