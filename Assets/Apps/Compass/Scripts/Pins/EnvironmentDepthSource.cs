using System;
using System.Collections;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Environment depth for hiding near pins behind real surfaces, through AR Foundation's occlusion manager, as Scan reads
    /// it (Companion.Capture's EnvironmentDepthCapture, which Compass builds do not carry):
    /// <list type="bullet">
    /// <item><b>Quest 3 and Android XR</b> give each depth frame as a texture with the eyes' poses and fields of view. The
    /// left eye's view is read back from the GPU (directly, or through the capture package's slice shader where the
    /// runtime's texture has no readable format) a few times a second, and turned into metres.</item>
    /// <item><b>ARCore phones</b> give a CPU depth image (millimetres) in the camera sensor's orientation. It is resampled
    /// onto the screen through the camera frame's display matrix, and seen through the camera's own projection.</item>
    /// </list>
    /// It runs only while <see cref="Active"/> (near pins are showing), since depth costs the device power. A device
    /// without depth, or a build without the occlusion feature, gives none, and pins are never hidden there.
    /// </summary>
    public sealed class EnvironmentDepthSource : MonoBehaviour, IDepthSource
    {
        /// <summary>How often a new snapshot is read.</summary>
        public const float ReadEvery = 0.25f;

        /// <summary>The phone's screen-aligned resample, pixels on its long side.</summary>
        public const int PhoneSamples = 96;

        private const string SliceShaderResource = "CompanionEnvironmentDepthSlice";
        private const string LinearDepthKeyword = "XR_LINEAR_DEPTH";
        private static readonly int EnvironmentDepthTextureId = Shader.PropertyToID("_EnvironmentDepthTexture");
        private static readonly int DepthArrayId = Shader.PropertyToID("_DepthArray");
        private static readonly int SliceId = Shader.PropertyToID("_Slice");

        private AROcclusionManager _manager;
        private ARCameraManager _cameraManager;
        private Camera _camera;
        private Transform _trackingSpace;
        private bool _ownsManager;
        private bool _active;
        private float _nextRead;
        private bool _reading;
        private string _why = "not started";

        // The newest GPU frame (headsets).
        private Texture _texture;
        private Pose _pose;
        private XRFov _fov;
        private XRNearFarPlanes _planes;
        private bool _linear;
        private bool _hasGpuFrame;
        private Material _slice;
        private RenderTexture _copy;
        private bool _readCopy;

        // The camera's display matrix (phones).
        private Matrix4x4? _display;

        public DepthSnapshot Latest { get; private set; }

        /// <summary>Runs the occlusion manager while near pins show, and stops it otherwise.</summary>
        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value) return;
                _active = value;
                if (_ownsManager && _manager != null) _manager.enabled = value;
                if (!value) Latest = null;
            }
        }

        public string Describe()
        {
            if (Latest != null) return "environment depth " + Latest.Width + "x" + Latest.Height;
            return _why;
        }

        /// <summary>The source for the rig's camera; null where AR Foundation has no occlusion here (the Editor, a desktop).</summary>
        public static EnvironmentDepthSource Create(Camera camera, Transform trackingSpace)
        {
            if (camera == null) return null;
            var source = camera.gameObject.AddComponent<EnvironmentDepthSource>();
            source._camera = camera;
            source._trackingSpace = trackingSpace;
            source._manager = camera.GetComponent<AROcclusionManager>();
            if (source._manager == null)
            {
                source._manager = camera.gameObject.AddComponent<AROcclusionManager>();
                source._manager.enabled = false;
                source._ownsManager = true;
            }
            source._manager.requestedEnvironmentDepthMode = EnvironmentDepthMode.Fastest;
            // Compass draws no occlusion of its own into the depth buffer: pulled-in labels must never be hidden by it.
            source._manager.requestedOcclusionPreferenceMode = OcclusionPreferenceMode.NoOcclusion;
            source._manager.frameReceived += source.OnFrame;
            source._cameraManager = camera.GetComponent<ARCameraManager>();
            if (source._cameraManager != null) source._cameraManager.frameReceived += source.OnCameraFrame;
            return source;
        }

        private void OnDestroy()
        {
            if (_manager != null) _manager.frameReceived -= OnFrame;
            if (_cameraManager != null) _cameraManager.frameReceived -= OnCameraFrame;
            if (_copy != null) _copy.Release();
            if (_slice != null) Destroy(_slice);
        }

        private void OnCameraFrame(ARCameraFrameEventArgs args)
        {
            if (args.displayMatrix.HasValue) _display = args.displayMatrix.Value;
        }

        private void OnFrame(AROcclusionFrameEventArgs args)
        {
            if (!_active) return;
            try
            {
                Texture texture = null;
                var textures = args.externalTextures;
                for (int i = 0; i < textures.Count; i++)
                {
                    if (textures[i].propertyId == EnvironmentDepthTextureId || texture == null) texture = textures[i].texture;
                }
                if (texture == null || !args.TryGetPoses(out var poses) || poses.Count == 0 || !args.TryGetFovs(out var fovs) || fovs.Count == 0 ||
                    !args.TryGetNearFarPlanes(out XRNearFarPlanes planes))
                {
                    // A phone's frames carry no poses: its depth is read from the CPU image instead.
                    _hasGpuFrame = false;
                    return;
                }
                _texture = texture;
                _pose = poses[0];
                _fov = fovs[0];
                _planes = planes;
                _linear = false;
                var keywords = args.shaderKeywords.enabledKeywords;
                if (keywords != null)
                {
                    for (int i = 0; i < keywords.Count; i++)
                    {
                        if (keywords[i] == LinearDepthKeyword) _linear = true;
                    }
                }
                _hasGpuFrame = true;
            }
            catch (Exception e)
            {
                _why = "reading a depth frame failed: " + e.GetType().Name;
            }
        }

        private void Update()
        {
            if (!_active || _reading || Time.unscaledTime < _nextRead) return;
            _nextRead = Time.unscaledTime + ReadEvery;
            if (_manager == null || _manager.subsystem == null || !_manager.subsystem.running)
            {
                _why = "no environment depth on this device or build";
                return;
            }
            if (_hasGpuFrame && SystemInfo.supportsAsyncGPUReadback) StartCoroutine(ReadGpuFrame());
            else ReadCpuImage();
        }

        // ---- Headsets: the left eye's view, read back from the GPU -------------------------------------------------------

        private IEnumerator ReadGpuFrame()
        {
            _reading = true;
            try
            {
                Texture texture = _texture;
                Pose pose = _pose;
                XRFov fov = _fov;
                XRNearFarPlanes planes = _planes;
                bool linear = _linear;
                int width = texture.width, height = texture.height;
                GraphicsFormat format = texture.graphicsFormat;
                AsyncGPUReadbackRequest request = default;
                bool read = false;
                if (format != GraphicsFormat.None && !_readCopy)
                {
                    request = AsyncGPUReadback.Request(texture, 0, 0, width, 0, height, 0, 1);
                    while (!request.done) yield return null;
                    read = !request.hasError;
                }
                if (!read)
                {
                    if (!CopySlice(texture, width, height))
                    {
                        _why = "the depth texture cannot be read here";
                        yield break;
                    }
                    request = AsyncGPUReadback.Request(_copy, 0);
                    while (!request.done) yield return null;
                    if (request.hasError)
                    {
                        _why = "reading the depth back failed";
                        yield break;
                    }
                    _readCopy = true;
                    format = _copy.graphicsFormat;
                }
                float[] metres = ToMetres(request, format, width, height, linear, planes.nearZ, planes.farZ);
                if (metres == null)
                {
                    _why = "unsupported depth format " + format;
                    yield break;
                }
                Vector3 position = _trackingSpace != null ? _trackingSpace.TransformPoint(pose.position) : pose.position;
                Quaternion rotation = _trackingSpace != null ? _trackingSpace.rotation * pose.rotation : pose.rotation;
                Latest = new DepthSnapshot(width, height, metres, position, rotation, Mathf.Tan(fov.angleLeft), Mathf.Tan(fov.angleRight),
                    Mathf.Tan(fov.angleUp), Mathf.Tan(fov.angleDown), Time.realtimeSinceStartup);
            }
            finally
            {
                _reading = false;
            }
        }

        private bool CopySlice(Texture texture, int width, int height)
        {
            if (_slice == null)
            {
                // The capture package's shader (its Resources ship in every build that has the package).
                Shader shader = Resources.Load<Shader>(SliceShaderResource);
                if (shader == null || !shader.isSupported) return false;
                _slice = new Material(shader);
            }
            if (_copy == null || _copy.width != width || _copy.height != height)
            {
                if (_copy != null) _copy.Release();
                _copy = new RenderTexture(width, height, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                _copy.Create();
            }
            _slice.SetTexture(DepthArrayId, texture);
            _slice.SetFloat(SliceId, 0f);
            Graphics.Blit(null, _copy, _slice);
            return true;
        }

        /// <summary>The readback as metres, rows flipped so row 0 is the top; null for a format it cannot read.</summary>
        private static float[] ToMetres(AsyncGPUReadbackRequest request, GraphicsFormat format, int width, int height, bool linear, float near, float far)
        {
            var metres = new float[width * height];
            switch (format)
            {
                case GraphicsFormat.R16_SFloat:
                {
                    NativeArray<ushort> halves = request.GetData<ushort>();
                    for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        metres[y * width + x] = Metres(Mathf.HalfToFloat(halves[(height - 1 - y) * width + x]), linear, near, far);
                    return metres;
                }
                case GraphicsFormat.R32_SFloat:
                case GraphicsFormat.D32_SFloat:
                {
                    NativeArray<float> floats = request.GetData<float>();
                    for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        metres[y * width + x] = Metres(floats[(height - 1 - y) * width + x], linear, near, far);
                    return metres;
                }
                case GraphicsFormat.R16_UNorm:
                case GraphicsFormat.D16_UNorm:
                {
                    NativeArray<ushort> units = request.GetData<ushort>();
                    for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        metres[y * width + x] = Metres(units[(height - 1 - y) * width + x] / 65535f, linear, near, far);
                    return metres;
                }
                default:
                    return null;
            }
        }

        /// <summary>A sample as metres: as it is when linear, else from a depth-buffer value (Meta's infinite far plane too).</summary>
        public static float Metres(float value, bool linear, float near, float far)
        {
            if (linear) return value;
            float invDepthFactor, depthOffset;
            if (far < near || float.IsInfinity(far))
            {
                invDepthFactor = -2f * near;
                depthOffset = -1f;
            }
            else
            {
                invDepthFactor = -2f * far * near / (far - near);
                depthOffset = -(far + near) / (far - near);
            }
            float metres = invDepthFactor / (value * 2f - 1f + depthOffset);
            return float.IsNaN(metres) || float.IsInfinity(metres) || metres < 0f ? 0f : metres;
        }

        // ---- Phones: ARCore's CPU depth image, resampled onto the screen -------------------------------------------------

        private void ReadCpuImage()
        {
            if (!_manager.TryAcquireEnvironmentDepthCpuImage(out XRCpuImage image))
            {
                _why = "no depth image yet";
                return;
            }
            using (image)
            {
                if (_camera == null || !_display.HasValue)
                {
                    _why = "no camera frame to place the depth";
                    return;
                }
                XRCpuImage.Plane plane = image.GetPlane(0);
                bool millimetres = image.format == XRCpuImage.Format.DepthUint16;
                if (!millimetres && image.format != XRCpuImage.Format.DepthFloat32)
                {
                    _why = "unsupported depth image " + image.format;
                    return;
                }
                NativeArray<byte> data = plane.data;
                int iw = image.width, ih = image.height;
                float aspect = _camera.aspect;
                int w = aspect >= 1f ? PhoneSamples : Mathf.Max(8, Mathf.RoundToInt(PhoneSamples * aspect));
                int h = aspect >= 1f ? Mathf.Max(8, Mathf.RoundToInt(PhoneSamples / aspect)) : PhoneSamples;
                var metres = new float[w * h];
                Matrix4x4 display = _display.Value;
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        // The screen's viewport (0 at the bottom), through the display matrix, to the image's texture
                        // coordinates, as AR Foundation's camera background maps them.
                        float vx = (x + 0.5f) / w, vy = 1f - (y + 0.5f) / h;
                        Vector2 uv = ImageUv(display, vx, vy);
                        int ix = Mathf.Clamp((int)(uv.x * iw), 0, iw - 1);
                        int iy = Mathf.Clamp((int)(uv.y * ih), 0, ih - 1);
                        int at = iy * plane.rowStride + ix * plane.pixelStride;
                        metres[y * w + x] = millimetres
                            ? (data[at] | (data[at + 1] << 8)) / 1000f
                            : BitConverter.ToSingle(new[] { data[at], data[at + 1], data[at + 2], data[at + 3] }, 0);
                    }
                }
                Matrix4x4 p = _camera.projectionMatrix;
                float tanRight = (1f + p.m02) / p.m00, tanLeft = (p.m02 - 1f) / p.m00;
                float tanUp = (1f + p.m12) / p.m11, tanDown = (p.m12 - 1f) / p.m11;
                Transform view = _camera.transform;
                Latest = new DepthSnapshot(w, h, metres, view.position, view.rotation, tanLeft, tanRight, tanUp, tanDown, Time.realtimeSinceStartup);
            }
        }

        /// <summary>
        /// A viewport point's texture coordinates in the camera image: the row vector (x, y, 1) times the display matrix's
        /// upper 3 x 3, as AR Foundation's ARCore background shader does it.
        /// </summary>
        public static Vector2 ImageUv(Matrix4x4 display, float vx, float vy) =>
            new Vector2(vx * display.m00 + vy * display.m10 + display.m20, vx * display.m01 + vy * display.m11 + display.m21);
    }
}
