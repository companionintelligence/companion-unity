using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Capture
{
    /// The pose a keyframe is taken with, in Unity's convention and the XR Origin's world space, so keyframes, planes and
    /// pins share one frame.
    ///
    /// - A phone: the AR camera's transform, which AR Foundation drives with the camera's own pose. Tracked while the AR
    ///   session is tracking.
    /// - A headset: the rig camera's transform, which is the centre eye. Tracked while OpenXR reports the head's position
    ///   and rotation. The camera's pose is that composed with the lens offset on the head, where Camera2 gives one.
    /// - The Editor and macOS: the rig camera, always tracked.
    public sealed class DevicePose
    {
        private const InputTrackingState Required = InputTrackingState.Position | InputTrackingState.Rotation;

        private readonly Transform _camera;
        private readonly PoseSourceKind _kind;
        private readonly PoseF _headFromCamera;
        private readonly bool _lensKnown;
        private readonly bool _isPhone;

        public DevicePose(Transform camera, CaptureProfile profile, PoseF headFromCamera, bool lensKnown)
        {
            _camera = camera;
            _kind = profile.Pose;
            _isPhone = profile.Pose == PoseSourceKind.ArCamera && profile.Frames == FrameSourceKind.ArCpuImage;
            _headFromCamera = headFromCamera;
            _lensKnown = lensKnown;
            PoseSource = profile.PoseSourceFor(lensKnown);
        }

        /// What the poses this gives are the poses of.
        public PoseSource PoseSource { get; }

        /// The camera's pose this frame, and whether it is tracked.
        public bool TryGetCameraPose(out PoseF pose, out bool tracked)
        {
            pose = default;
            tracked = false;
            if (_camera == null || _kind == PoseSourceKind.None) return false;

            Vector3 p = _camera.position;
            Quaternion q = _camera.rotation;
            var head = new PoseF(p.x, p.y, p.z, q.x, q.y, q.z, q.w);
            pose = _kind == PoseSourceKind.XrHead && _lensKnown ? CameraExtrinsics.CameraInWorld(head, _headFromCamera) : head;
            tracked = IsTracked();
            return true;
        }

        private bool IsTracked()
        {
            if (_isPhone)
            {
                return ARSession.state == ARSessionState.SessionTracking && ARSession.notTrackingReason == NotTrackingReason.None;
            }
            if (_kind == PoseSourceKind.XrHead)
            {
                InputDevice head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                if (!head.isValid) return false;
                if (!head.TryGetFeatureValue(CommonUsages.trackingState, out InputTrackingState state)) return false;
                return (state & Required) == Required;
            }
            return true; // the Editor's and the desktop's camera
        }
    }
}
