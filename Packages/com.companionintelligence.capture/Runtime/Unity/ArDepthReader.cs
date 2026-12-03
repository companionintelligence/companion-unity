using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Capture
{
    /// A phone's or tablet's environment depth (ARCore's, or ARKit's scene depth on an iPhone or iPad with LiDAR, through
    /// AR Foundation's occlusion manager), read once per keyframe while a scan records, so what the detector finds in that
    /// picture is placed from it (FrameDepth, DepthPlacement). An iPhone's also goes up with the keyframe
    /// (CaptureProfile.SendsArDepth).
    ///
    /// - The occlusion manager runs only while a scan records (SetActive), so depth costs nothing the rest of the time.
    ///   Its occlusion preference is off: the depth is read, never drawn, so no pin or label is hidden behind it.
    /// - The depth image comes in the camera image's orientation (the sensor's) and covers its view at a lower
    ///   resolution. It is turned with the picture (FrameDepth.Turned). One whose shape does not match the camera
    ///   image's is not used: a map that does not cover the picture's view would place tags from the wrong place.
    /// - A device without depth, ARCore not yet having an image, or a read that fails gives no depth: the keyframe goes
    ///   without it and its tags are placed from the planes, as before. Why says which, and the log says it once in a while.
    /// - ARCore's first depth maps after its depth starts hold no measurements, and on a Galaxy Tab S9 Ultra the first
    ///   measured one came 2 to 10 s after Start. The detector waits for a keyframe whose map is measured (DepthExpected;
    ///   DetectorDepthWait, in the perception package); the scan itself does not wait. Meanwhile the scan asks the person
    ///   to move the device, which is what ARCore measures depth from, and watches the newest map (MeasuredShareNow,
    ///   DepthStartStep).
    public sealed class ArDepthReader : IDisposable
    {
        /// How far apart in time the depth image and the camera image may be, seconds. Each is the newest ARCore has;
        /// further apart than this, the person has moved enough for the map not to lie over the picture.
        public const double MaxSkewSeconds = 0.25;

        private readonly AROcclusionManager _manager;
        private readonly bool _ownsManager;
        private readonly string _source;
        private bool _active;
        private bool _loggedFirst;
        private int _asked;
        private int _got;
        private string _why;
        private float _nextWarning;
        private byte[] _buffer = new byte[0];

        private ArDepthReader(AROcclusionManager manager, bool ownsManager, string source)
        {
            _manager = manager;
            _ownsManager = ownsManager;
            _source = string.IsNullOrEmpty(source) ? FrameDepth.ArCoreSource : source;
        }

        /// Why the last Create gave no reader, or null.
        public static string WhyNotCreated { get; private set; }

        /// The reader for the rig camera <paramref name="camera"/>: its occlusion manager, added (disabled) when it has
        /// none, asking for the runtime's environment depth with occlusion off. <paramref name="source"/> names what
        /// measures it in the maps it reads (CaptureProfile.ArDepthSource). Null when there is no camera (WhyNotCreated
        /// says so).
        public static ArDepthReader Create(Camera camera, string source = FrameDepth.ArCoreSource)
        {
            WhyNotCreated = camera == null ? "the rig has no camera" : null;
            if (WhyNotCreated != null)
            {
                Debug.Log("[scan] no depth reader: " + WhyNotCreated);
                return null;
            }
            var manager = camera.GetComponent<AROcclusionManager>();
            bool owns = false;
            if (manager == null)
            {
                manager = camera.gameObject.AddComponent<AROcclusionManager>();
                manager.enabled = false;
                owns = true;
            }
            manager.requestedEnvironmentDepthMode = EnvironmentDepthMode.Fastest;
            manager.requestedOcclusionPreferenceMode = OcclusionPreferenceMode.NoOcclusion;
            return new ArDepthReader(manager, owns, source);
        }

        /// Whether the reader is running (a scan is recording).
        public bool Active => _active;

        /// Whether keyframes should carry depth: the reader runs, and AR Foundation does not say the device has no depth
        /// image (Unsupported, once it knows). A scan's first keyframes still go without while ARCore's depth starts.
        public bool DepthExpected
        {
            get
            {
                if (!_active || _manager == null) return false;
                XROcclusionSubsystemDescriptor descriptor = _manager.descriptor;
                return descriptor != null && descriptor.environmentDepthImageSupported != Supported.Unsupported;
            }
        }

        /// The keyframes asked for a depth map, and those that got one, since the scan started.
        public int KeyframesAsked => _asked;
        public int KeyframesWithDepth => _got;

        /// Why the last keyframe got no depth, or null when it got one.
        public string Why => _why;

        /// One line for the log when a scan ends.
        public string Summary =>
            "depth for tags: " + _got + " of " + _asked + " keyframes carried a depth map" + (_got < _asked && _why != null ? " (last miss: " + _why + ")" : "");

        /// Runs the occlusion manager while a scan records, and stops it otherwise.
        public void SetActive(bool active)
        {
            if (active && !_active)
            {
                _asked = 0;
                _got = 0;
                _why = null;
            }
            _active = active;
            if (_ownsManager && _manager != null) _manager.enabled = active;
        }

        /// The depth map of the newest depth image, turned by <paramref name="rotationDegrees"/> as the picture is, for a
        /// camera image of <paramref name="imageWidth"/> x <paramref name="imageHeight"/> (sensor orientation, before it
        /// is turned) taken at <paramref name="imageTimestamp"/> (seconds, the runtime's clock). Null, with Why, when there
        /// is none to give.
        public FrameDepth ReadFor(int imageWidth, int imageHeight, double imageTimestamp, int rotationDegrees)
        {
            _asked++;
            if (!_active) return Missing("the depth reader is not recording");
            if (_manager == null) return Missing("the occlusion manager is gone");
            XROcclusionSubsystem subsystem = _manager.subsystem;
            if (subsystem == null || !subsystem.running) return Missing("the occlusion subsystem is not running" + Modes());

            XRCpuImage image;
            try
            {
                if (!_manager.TryAcquireEnvironmentDepthCpuImage(out image)) return Missing("no depth image yet" + Modes());
            }
            catch (Exception e)
            {
                return Missing("the depth image could not be taken: " + e.GetType().Name + ": " + e.Message);
            }

            try
            {
                if (!FrameDepth.SameView(image.width, image.height, imageWidth, imageHeight))
                {
                    return Missing("the depth image (" + image.width + "x" + image.height + ") is not the camera image's shape (" +
                                   imageWidth + "x" + imageHeight + ")");
                }
                double skew = image.timestamp - imageTimestamp;
                if (image.timestamp > 0 && Math.Abs(skew) > MaxSkewSeconds)
                {
                    return Missing("the depth image is " + skew.ToString("0.00") + " s from the camera image");
                }

                ushort[] map = Map(image, out string why);
                if (map == null) return Missing(why);

                var depth = new FrameDepth(image.width, image.height, map, _source, image.timestamp > 0 ? image.timestamp : (double?)null)
                    .Turned(rotationDegrees);
                if (!_loggedFirst)
                {
                    _loggedFirst = true;
                    Debug.Log("[scan] depth image " + image.width + "x" + image.height + " " + image.format + ", turned " + rotationDegrees +
                              "°, " + depth.ValidCount + " of " + map.Length + " samples measured, " + skew.ToString("0.000") +
                              " s from the camera image; " + (_manager.environmentDepthTemporalSmoothingEnabled ? "smoothed" : "raw"));
                }
                _got++;
                _why = null;
                return depth;
            }
            catch (Exception e)
            {
                return Missing("the depth image could not be read: " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                image.Dispose();
            }
        }

        /// How much of ARCore's newest depth image is measured, 0 to 1, without taking it for a keyframe or counting it:
        /// 0 while there is none. The step at the start of a scan watches it (DepthStartStep).
        public double MeasuredShareNow()
        {
            if (!_active || _manager == null) return 0;
            XROcclusionSubsystem subsystem = _manager.subsystem;
            if (subsystem == null || !subsystem.running) return 0;
            XRCpuImage image;
            try
            {
                if (!_manager.TryAcquireEnvironmentDepthCpuImage(out image)) return 0;
            }
            catch (Exception)
            {
                return 0;
            }
            try
            {
                ushort[] map = Map(image, out _);
                return map == null ? 0 : new FrameDepth(image.width, image.height, map, FrameDepth.ArCoreSource).MeasuredShare;
            }
            catch (Exception)
            {
                return 0;
            }
            finally
            {
                image.Dispose();
            }
        }

        /// The samples of a depth image's first plane, row 0 first, in the sensor's orientation. Null, with why, when its
        /// format or its rows cannot be read.
        private ushort[] Map(XRCpuImage image, out string why)
        {
            DepthSampleFormat format;
            switch (image.format)
            {
                case XRCpuImage.Format.DepthUint16:
                    format = DepthSampleFormat.Uint16Millimetres;
                    break;
                case XRCpuImage.Format.DepthFloat32:
                    format = DepthSampleFormat.Float32Metres;
                    break;
                default:
                    why = "the depth image's format is " + image.format;
                    return null;
            }
            if (image.planeCount < 1)
            {
                why = "the depth image has no plane";
                return null;
            }

            XRCpuImage.Plane plane = image.GetPlane(0);
            NativeArray<byte> data = plane.data;
            if (_buffer.Length != data.Length) _buffer = new byte[data.Length];
            data.CopyTo(_buffer);
            ushort[] map = FrameDepth.ReadPlane(_buffer, image.width, image.height, plane.rowStride, plane.pixelStride, format);
            why = map == null
                ? "the depth image's rows are not laid out as " + format + " (row " + plane.rowStride + " bytes, sample " + plane.pixelStride + " bytes)"
                : null;
            return map;
        }

        private string Modes()
        {
            return " (depth requested " + _manager.requestedEnvironmentDepthMode + ", current " + _manager.currentEnvironmentDepthMode + ")";
        }

        private FrameDepth Missing(string why)
        {
            _why = why;
            if (Time.realtimeSinceStartup >= _nextWarning)
            {
                _nextWarning = Time.realtimeSinceStartup + 15f;
                Debug.LogWarning("[scan] a keyframe goes without depth: " + why);
            }
            return null;
        }

        public void Dispose()
        {
            _active = false;
            if (_ownsManager && _manager != null) _manager.enabled = false;
        }
    }
}
