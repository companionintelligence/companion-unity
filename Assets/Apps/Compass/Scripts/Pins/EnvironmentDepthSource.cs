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
    /// runtime's texture has no readable format) a few times a second.</item>
    /// <item><b>ARCore phones</b> give a CPU depth image (millimetres) in the camera sensor's orientation. It is seen on a
    /// screen-aligned grid through the camera frame's display matrix, and through the camera's own projection.</item>
    /// </list>
    /// Either is copied as it is into one of two buffers kept for it, filled in turn (the newest snapshot's is never
    /// overwritten under it), and a sample is turned into metres only when a pin asks for it.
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
        private bool _listening;
        private uint _generation;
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

        // Two buffers for each kind of image, filled in turn.
        private readonly TextureDepthSamples[] _textureSamples = { new TextureDepthSamples(), new TextureDepthSamples() };
        private readonly CpuImageDepthSamples[] _imageSamples = { new CpuImageDepthSamples(), new CpuImageDepthSamples() };
        private int _nextTextureSamples, _nextImageSamples;

        public DepthSnapshot Latest { get; private set; }

        /// <summary>Runs the occlusion manager while near pins show, and stops it otherwise.</summary>
        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value) return;
                _active = value;
                // AR Foundation dispatches a final frame from OnDisable. It asks
                // the subsystem for keywords even on headsets without a provider.
                // Detach before stopping and subscribe only once depth is running.
                if (!value)
                {
                    StopListening();
                    _generation++;
                    _hasGpuFrame = false;
                    _texture = null;
                    Latest = null;
                }
                if (_ownsManager && _manager != null) _manager.enabled = value;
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
            source._cameraManager = camera.GetComponent<ARCameraManager>();
            if (source._cameraManager != null) source._cameraManager.frameReceived += source.OnCameraFrame;
            return source;
        }

        private void StopListening()
        {
            if (_listening && _manager != null) _manager.frameReceived -= OnFrame;
            _listening = false;
        }

        private void OnDestroy()
        {
            StopListening();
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
                StopListening();
                _why = "no environment depth on this device or build";
                return;
            }
            if (!_listening)
            {
                _manager.frameReceived += OnFrame;
                _listening = true;
            }
            if (_hasGpuFrame && SystemInfo.supportsAsyncGPUReadback) StartCoroutine(ReadGpuFrame());
            else ReadCpuImage();
        }

        // ---- Headsets: the left eye's view, read back from the GPU -------------------------------------------------------

        private IEnumerator ReadGpuFrame()
        {
            uint generation = _generation;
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
                    if (generation != _generation) yield break;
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
                    if (generation != _generation) yield break;
                    if (request.hasError)
                    {
                        _why = "reading the depth back failed";
                        yield break;
                    }
                    _readCopy = true;
                    format = _copy.graphicsFormat;
                }
                TextureDepthSamples samples = _textureSamples[_nextTextureSamples];
                if (!samples.Fill(request, format, width, height, linear, planes.nearZ, planes.farZ))
                {
                    _why = "unsupported depth format " + format;
                    yield break;
                }
                _nextTextureSamples ^= 1;
                Vector3 position = _trackingSpace != null ? _trackingSpace.TransformPoint(pose.position) : pose.position;
                Quaternion rotation = _trackingSpace != null ? _trackingSpace.rotation * pose.rotation : pose.rotation;
                Latest = new DepthSnapshot(width, height, samples, position, rotation, Mathf.Tan(fov.angleLeft), Mathf.Tan(fov.angleRight),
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
                float aspect = _camera.aspect;
                int w = aspect >= 1f ? PhoneSamples : Mathf.Max(8, Mathf.RoundToInt(PhoneSamples * aspect));
                int h = aspect >= 1f ? Mathf.Max(8, Mathf.RoundToInt(PhoneSamples / aspect)) : PhoneSamples;
                CpuImageDepthSamples samples = _imageSamples[_nextImageSamples];
                samples.Fill(plane.data, image.width, image.height, plane.rowStride, plane.pixelStride, millimetres, _display.Value, w, h);
                _nextImageSamples ^= 1;
                Matrix4x4 p = _camera.projectionMatrix;
                float tanRight = (1f + p.m02) / p.m00, tanLeft = (p.m02 - 1f) / p.m00;
                float tanUp = (1f + p.m12) / p.m11, tanDown = (p.m12 - 1f) / p.m11;
                Transform view = _camera.transform;
                Latest = new DepthSnapshot(w, h, samples, view.position, view.rotation, tanLeft, tanRight, tanUp, tanDown, Time.realtimeSinceStartup);
            }
        }

        /// <summary>
        /// A viewport point's texture coordinates in the camera image: the row vector (x, y, 1) times the display matrix's
        /// upper 3 x 3, as AR Foundation's ARCore background shader does it.
        /// </summary>
        public static Vector2 ImageUv(Matrix4x4 display, float vx, float vy) =>
            new Vector2(vx * display.m00 + vy * display.m10 + display.m20, vx * display.m01 + vy * display.m11 + display.m21);
    }

    /// <summary>
    /// A headset's depth texture as read back from the GPU: half floats, floats or 16-bit unorm, bottom row first (a
    /// texture's order), copied as they are into a buffer that grows only when a larger image comes. A sample is turned
    /// into metres when it is read (<see cref="EnvironmentDepthSource.Metres"/>).
    /// </summary>
    public sealed class TextureDepthSamples : DepthSamples
    {
        private enum Encoding
        {
            Half,
            UNorm16,
            Float,
        }

        private ushort[] _units = new ushort[0];
        private float[] _floats = new float[0];
        private Encoding _encoding;
        private int _width, _height;
        private bool _linear;
        private float _near, _far;

        /// <summary>The buffer the image is kept in, for tests to see it reused.</summary>
        internal Array BufferForTests => _encoding == Encoding.Float ? (Array)_floats : _units;

        /// <summary>Takes a finished readback; false, and nothing taken, for a format it cannot read or too little data.</summary>
        public bool Fill(AsyncGPUReadbackRequest request, GraphicsFormat format, int width, int height, bool linear, float near, float far)
        {
            switch (format)
            {
                case GraphicsFormat.R16_SFloat:
                    return Fill(request.GetData<ushort>(), true, width, height, linear, near, far);
                case GraphicsFormat.R16_UNorm:
                case GraphicsFormat.D16_UNorm:
                    return Fill(request.GetData<ushort>(), false, width, height, linear, near, far);
                case GraphicsFormat.R32_SFloat:
                case GraphicsFormat.D32_SFloat:
                    return Fill(request.GetData<float>(), width, height, linear, near, far);
                default:
                    return false;
            }
        }

        /// <summary>Takes 16-bit values, half floats or unorm, bottom row first.</summary>
        public bool Fill(NativeArray<ushort> data, bool halfFloats, int width, int height, bool linear, float near, float far)
        {
            int count = width * height;
            if (width <= 0 || height <= 0 || !data.IsCreated || data.Length < count) return false;
            if (_units.Length < count) _units = new ushort[count];
            NativeArray<ushort>.Copy(data, _units, count);
            Take(halfFloats ? Encoding.Half : Encoding.UNorm16, width, height, linear, near, far);
            return true;
        }

        /// <summary>Takes 32-bit floats, bottom row first.</summary>
        public bool Fill(NativeArray<float> data, int width, int height, bool linear, float near, float far)
        {
            int count = width * height;
            if (width <= 0 || height <= 0 || !data.IsCreated || data.Length < count) return false;
            if (_floats.Length < count) _floats = new float[count];
            NativeArray<float>.Copy(data, _floats, count);
            Take(Encoding.Float, width, height, linear, near, far);
            return true;
        }

        private void Take(Encoding encoding, int width, int height, bool linear, float near, float far)
        {
            _encoding = encoding;
            _width = width;
            _height = height;
            _linear = linear;
            _near = near;
            _far = far;
            Fills++;
        }

        public override float MetresAt(int column, int row)
        {
            if (column < 0 || row < 0 || column >= _width || row >= _height) return 0f;
            Conversions++;
            // Row 0 is the top of the view; the texture's data starts at its bottom row.
            int i = (_height - 1 - row) * _width + column;
            float value;
            switch (_encoding)
            {
                case Encoding.Half:
                    value = Mathf.HalfToFloat(_units[i]);
                    break;
                case Encoding.UNorm16:
                    value = _units[i] / 65535f;
                    break;
                default:
                    value = _floats[i];
                    break;
            }
            return EnvironmentDepthSource.Metres(value, _linear, _near, _far);
        }
    }

    /// <summary>
    /// An ARCore CPU depth image (millimetres in 16 bits, or float metres) in the camera sensor's orientation, seen on a
    /// screen-aligned grid: a cell's sample is the image's pixel under the cell's middle, through the camera frame's
    /// display matrix as AR Foundation's camera background maps it. The image's bytes are copied as they are into a buffer
    /// that grows only when a larger image comes.
    /// </summary>
    public sealed class CpuImageDepthSamples : DepthSamples
    {
        private byte[] _bytes = new byte[0];
        private int _count, _imageWidth, _imageHeight, _rowStride, _pixelStride, _gridWidth, _gridHeight;
        private bool _millimetres;
        private Matrix4x4 _display;

        /// <summary>The buffer the image is kept in, for tests to see it reused.</summary>
        internal byte[] BufferForTests => _bytes;

        /// <summary>Takes an image's plane (its rows <paramref name="rowStride"/> bytes apart) for a grid of the given size.</summary>
        public void Fill(NativeArray<byte> data, int imageWidth, int imageHeight, int rowStride, int pixelStride, bool millimetres,
            Matrix4x4 display, int gridWidth, int gridHeight)
        {
            _count = data.IsCreated ? data.Length : 0;
            if (_bytes.Length < _count) _bytes = new byte[_count];
            if (_count > 0) NativeArray<byte>.Copy(data, _bytes, _count);
            _imageWidth = imageWidth;
            _imageHeight = imageHeight;
            _rowStride = rowStride;
            _pixelStride = pixelStride;
            _millimetres = millimetres;
            _display = display;
            _gridWidth = gridWidth;
            _gridHeight = gridHeight;
            Fills++;
        }

        public override float MetresAt(int column, int row)
        {
            if (column < 0 || row < 0 || column >= _gridWidth || row >= _gridHeight || _imageWidth <= 0 || _imageHeight <= 0) return 0f;
            Conversions++;
            // The cell's middle in the screen's viewport (0 at the bottom), through the display matrix, to the image.
            float vx = (column + 0.5f) / _gridWidth, vy = 1f - (row + 0.5f) / _gridHeight;
            Vector2 uv = EnvironmentDepthSource.ImageUv(_display, vx, vy);
            int ix = Mathf.Clamp((int)(uv.x * _imageWidth), 0, _imageWidth - 1);
            int iy = Mathf.Clamp((int)(uv.y * _imageHeight), 0, _imageHeight - 1);
            int at = iy * _rowStride + ix * _pixelStride;
            if (at < 0 || at + (_millimetres ? 2 : 4) > _count) return 0f;
            return _millimetres ? (_bytes[at] | (_bytes[at + 1] << 8)) / 1000f : BitConverter.ToSingle(_bytes, at);
        }
    }
}
