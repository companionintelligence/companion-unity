using System;
using System.Collections;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Capture
{
    /// The depth map a keyframe carries, read from the headset's environment depth (Meta Quest 3 and 3S, through AR
    /// Foundation's occlusion and Unity OpenXR: Meta's "Meta Quest: Occlusion" feature, which the Quest build turns on).
    /// Companion-Scan docs/pipelines/keyframe-depth.md is the contract it writes to.
    ///
    /// - The occlusion manager runs only while a scan records (SetActive), so a headset that is not scanning makes no depth.
    /// - Each depth frame comes as a texture array with one slice per eye, the eyes' poses and fields of view, and the
    ///   near and far planes (AROcclusionFrameEventArgs). The left eye's slice is the one nearest the left passthrough
    ///   camera that takes the keyframes.
    /// - Its values are depth-buffer values in [0, 1], or metres when the provider enables XR_LINEAR_DEPTH; either way
    ///   they become millimetres the way AR Foundation linearises them to draw occlusion (DepthMath).
    /// - The texture's row 0 is the bottom of the view, as Unity's textures run; the map's row 0 is the top, so rows are
    ///   flipped.
    /// - The view's pose is in tracking space: it is taken into world space by the camera's parent, exactly as the
    ///   camera's own tracked pose is, so the depth and the keyframe share one frame.
    ///
    /// A device without environment depth, a frame not yet received or a readback that fails gives no depth: the
    /// keyframe goes without it, as before.
    public sealed class EnvironmentDepthCapture : IDisposable
    {
        private const string LinearDepthKeyword = "XR_LINEAR_DEPTH";
        private static readonly int EnvironmentDepthTextureId = Shader.PropertyToID("_EnvironmentDepthTexture");

        private readonly AROcclusionManager _manager;
        private readonly bool _ownsManager;
        private readonly Transform _trackingSpace;

        private Texture _texture;
        private Pose _pose;
        private XRFov _fov;
        private XRNearFarPlanes _planes;
        private long? _timestampNs;
        private bool _linear;
        private bool _hasFrame;
        private bool _active;
        private bool _loggedFormat;
        private string _problem;
        private int _framesReceived;
        private int _framesIncomplete;
        private string _incompleteWhy;
        /// Set once reading the runtime's texture directly has failed and reading a copy of it worked: the copy is read
        /// from then on.
        private bool _readCopy;
        private RenderTexture _copy;

        private EnvironmentDepthCapture(AROcclusionManager manager, bool ownsManager, Transform trackingSpace)
        {
            _manager = manager;
            _ownsManager = ownsManager;
            _trackingSpace = trackingSpace;
            _manager.frameReceived += OnFrame;
        }

        /// Why the last Create gave no reader, or null.
        public static string WhyNotCreated { get; private set; }

        /// The reader for the rig camera `camera`: its occlusion manager, added (disabled) when it has none. Null when
        /// this player cannot read back GPU textures (WhyNotCreated says which).
        public static EnvironmentDepthCapture Create(Camera camera)
        {
            WhyNotCreated = camera == null ? "the rig has no camera"
                : !SystemInfo.supportsAsyncGPUReadback ? "this player cannot read GPU textures back" : null;
            if (WhyNotCreated != null)
            {
                Debug.LogWarning("[depth] no depth reader: " + WhyNotCreated);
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
            return new EnvironmentDepthCapture(manager, owns, camera.transform.parent);
        }

        /// Whether a depth frame has arrived since the scan started recording.
        public bool HasFrame => _hasFrame && _texture != null;

        /// Why the last capture gave no depth, or null.
        public string Problem => _problem;

        /// Why there is no depth frame to read, while HasFrame is false: the reader is stopped, no occlusion frame came
        /// (with the occlusion subsystem's state), or frames came without a part the map needs. Each keyframe that goes
        /// without depth carries this as `depthMissing`, so a scan says why without a device log.
        public string WhyNoFrame
        {
            get
            {
                if (!_active) return "the depth reader is not running";
                if (_framesReceived == 0)
                {
                    var subsystem = _manager != null ? _manager.subsystem : null;
                    string state = subsystem == null ? "no occlusion subsystem"
                        : (subsystem.running ? "occlusion subsystem running" : "occlusion subsystem not running") +
                          ", depth mode requested " + _manager.requestedEnvironmentDepthMode + ", current " + _manager.currentEnvironmentDepthMode;
                    return "no occlusion frame received (" + state + ", manager " + (_manager != null && _manager.enabled ? "enabled" : "disabled") + ")";
                }
                return "occlusion frames came without " + _incompleteWhy + " (" + _framesIncomplete + " of " + _framesReceived + ")";
            }
        }

        /// Runs the occlusion manager while a scan records, and stops it otherwise.
        public void SetActive(bool active)
        {
            _active = active;
            if (_ownsManager && _manager != null) _manager.enabled = active;
            if (!active) _hasFrame = false;
        }

        private void OnFrame(AROcclusionFrameEventArgs args)
        {
            if (!_active) return;
            _framesReceived++;
            Texture texture = null;
            var textures = args.externalTextures;
            for (int i = 0; i < textures.Count; i++)
            {
                if (textures[i].propertyId == EnvironmentDepthTextureId || texture == null) texture = textures[i].texture;
            }
            bool hasPoses = args.TryGetPoses(out var poses) && poses.Count > 0;
            bool hasFovs = args.TryGetFovs(out var fovs) && fovs.Count > 0;
            bool hasPlanes = args.TryGetNearFarPlanes(out XRNearFarPlanes planes);
            if (texture == null || !hasPoses || !hasFovs || !hasPlanes)
            {
                _framesIncomplete++;
                string missing = (texture == null ? "a texture, " : "") + (hasPoses ? "" : "poses, ") + (hasFovs ? "" : "fields of view, ") +
                                 (hasPlanes ? "" : "near and far planes, ");
                missing = missing.TrimEnd(' ', ',');
                if (missing != _incompleteWhy) Debug.LogWarning("[depth] an occlusion frame came without " + missing + " (" + textures.Count + " textures)");
                _incompleteWhy = missing;
                return;
            }
            _texture = texture;
            _pose = poses[0];
            _fov = fovs[0];
            _planes = planes;
            _timestampNs = args.TryGetTimestamp(out long ns) ? ns : (long?)null;
            _linear = false;
            var keywords = args.shaderKeywords.enabledKeywords;
            for (int i = 0; i < keywords.Count; i++)
            {
                if (keywords[i] == LinearDepthKeyword) _linear = true;
            }
            _hasFrame = true;
        }

        /// Reads the newest depth frame's left-eye view, and calls back once with its PNG and record, or with nulls when
        /// there is none to give (Problem says why).
        public IEnumerator Capture(Action<byte[], KeyframeDepthRecord> done)
        {
            _problem = null;
            if (!HasFrame)
            {
                _problem = "no depth frame yet";
                done(null, null);
                yield break;
            }
            // The frame's facts as of the moment it is read: a newer frame may arrive while the readback runs.
            Texture texture = _texture;
            Pose pose = _pose;
            XRFov fov = _fov;
            XRNearFarPlanes planes = _planes;
            long? timestampNs = _timestampNs;
            bool linear = _linear;
            int width = texture.width;
            int height = texture.height;
            GraphicsFormat format = texture.graphicsFormat;
            if (!_loggedFormat)
            {
                _loggedFormat = true;
                Debug.Log("[depth] environment depth " + width + "x" + height + " " + format + (linear ? " (metres)" : " (depth buffer)") +
                          ", near " + planes.nearZ + " m, far " + planes.farZ);
            }

            // The runtime's texture is read directly. Where that fails (the texture array is the runtime's own), its left
            // slice is copied on the GPU into a texture of the same format that this reader owns, and that is read.
            AsyncGPUReadbackRequest request = default;
            bool read = false;
            if (!_readCopy)
            {
                request = AsyncGPUReadback.Request(texture, 0, 0, width, 0, height, 0, 1);
                while (!request.done) yield return null;
                read = !request.hasError;
                if (!read) Debug.LogWarning("[depth] reading the depth texture directly failed (" + format + "); trying a copy of it");
            }
            if (!read)
            {
                string copyProblem = null;
                try
                {
                    if (_copy == null || _copy.width != width || _copy.height != height || _copy.graphicsFormat != format)
                    {
                        if (_copy != null) _copy.Release();
                        _copy = new RenderTexture(new RenderTextureDescriptor(width, height, format, 0));
                        _copy.Create();
                    }
                    Graphics.CopyTexture(texture, 0, 0, _copy, 0, 0);
                }
                catch (Exception e)
                {
                    copyProblem = e.GetType().Name + ": " + e.Message;
                }
                if (copyProblem != null)
                {
                    _problem = "the depth readback failed (" + format + ") and so did copying it: " + copyProblem;
                    Debug.LogWarning("[depth] " + _problem);
                    done(null, null);
                    yield break;
                }
                request = AsyncGPUReadback.Request(_copy, 0);
                while (!request.done) yield return null;
                if (request.hasError)
                {
                    _problem = "the depth readback failed (" + format + "), directly and from a copy";
                    Debug.LogWarning("[depth] " + _problem);
                    done(null, null);
                    yield break;
                }
                if (!_readCopy) Debug.Log("[depth] reading a copy of the depth texture works; using it from now on");
                _readCopy = true;
            }

            var samples = new ushort[width * height];
            if (!TryToMillimetres(request, format, width, height, linear, planes, samples))
            {
                _problem = "unsupported depth format " + format;
                Debug.LogWarning("[depth] " + _problem);
                done(null, null);
                yield break;
            }

            Vector3 position = _trackingSpace != null ? _trackingSpace.TransformPoint(pose.position) : pose.position;
            Quaternion rotation = _trackingSpace != null ? _trackingSpace.rotation * pose.rotation : pose.rotation;
            var unityPose = new PoseF(position.x, position.y, position.z, rotation.x, rotation.y, rotation.z, rotation.w);
            var record = new KeyframeDepthRecord
            {
                Intrinsics = DepthMath.FromFov(width, height, fov.angleLeft, fov.angleRight, fov.angleUp, fov.angleDown),
                Pose = PoseConvention.ToRightHanded(unityPose),
                TimestampNs = timestampNs,
                NearM = planes.nearZ > 0 ? planes.nearZ : (double?)null,
                FarM = float.IsInfinity(planes.farZ) || planes.farZ <= planes.nearZ ? (double?)null : planes.farZ,
            };
            done(Png16.Encode(width, height, samples), record);
        }

        /// The readback's samples as millimetres, rows flipped so row 0 is the top. False for a format it cannot read.
        private static bool TryToMillimetres(AsyncGPUReadbackRequest request, GraphicsFormat format, int width, int height,
                                             bool linear, XRNearFarPlanes planes, ushort[] samples)
        {
            double near = planes.nearZ;
            double far = planes.farZ;
            switch (format)
            {
                case GraphicsFormat.R16_SFloat:
                {
                    NativeArray<ushort> halves = request.GetData<ushort>();
                    for (int y = 0; y < height; y++)
                    {
                        int source = (height - 1 - y) * width;
                        for (int x = 0; x < width; x++)
                        {
                            double value = Mathf.HalfToFloat(halves[source + x]);
                            samples[y * width + x] = DepthMath.ToMillimetres(linear ? value : DepthMath.DepthBufferToMetres(value, near, far));
                        }
                    }
                    return true;
                }
                case GraphicsFormat.R32_SFloat:
                case GraphicsFormat.D32_SFloat:
                {
                    NativeArray<float> floats = request.GetData<float>();
                    for (int y = 0; y < height; y++)
                    {
                        int source = (height - 1 - y) * width;
                        for (int x = 0; x < width; x++)
                        {
                            double value = floats[source + x];
                            samples[y * width + x] = DepthMath.ToMillimetres(linear ? value : DepthMath.DepthBufferToMetres(value, near, far));
                        }
                    }
                    return true;
                }
                case GraphicsFormat.R16_UNorm:
                case GraphicsFormat.D16_UNorm:
                {
                    NativeArray<ushort> units = request.GetData<ushort>();
                    for (int y = 0; y < height; y++)
                    {
                        int source = (height - 1 - y) * width;
                        for (int x = 0; x < width; x++)
                        {
                            double value = units[source + x] / 65535.0;
                            samples[y * width + x] = DepthMath.ToMillimetres(linear ? value : DepthMath.DepthBufferToMetres(value, near, far));
                        }
                    }
                    return true;
                }
                default:
                    return false;
            }
        }

        public void Dispose()
        {
            if (_manager != null)
            {
                _manager.frameReceived -= OnFrame;
                if (_ownsManager) _manager.enabled = false;
            }
            if (_copy != null)
            {
                _copy.Release();
                _copy = null;
            }
            _hasFrame = false;
        }
    }
}
