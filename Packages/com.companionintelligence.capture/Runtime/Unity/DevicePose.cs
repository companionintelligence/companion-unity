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
    ///   session is tracking and the camera has a pose (it is not still at the origin, unturned).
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
            return TryGetCameraPose(out pose, out _, out tracked);
        }

        /// The camera's pose this frame, the head (or AR camera) pose it was made from, and whether it is tracked. Unity's
        /// convention; on a phone the two are the same.
        public bool TryGetCameraPose(out PoseF pose, out PoseF head, out bool tracked)
        {
            pose = default;
            head = default;
            tracked = false;
            if (_camera == null || _kind == PoseSourceKind.None) return false;

            Vector3 p = _camera.position;
            Quaternion q = _camera.rotation;
            head = new PoseF(p.x, p.y, p.z, q.x, q.y, q.z, q.w);
            pose = _kind == PoseSourceKind.XrHead && _lensKnown ? CameraExtrinsics.CameraInWorld(head, _headFromCamera) : head;
            tracked = IsTracked();
            // A phone's AR camera still at the origin, unturned, has no pose yet, though the session may already say it is
            // tracking: the tablet's was, for the first picture of every scan from 30 Nov to 2 Dec. A keyframe taken then
            // places everything it sees as if seen from the origin, its tags in one heap.
            if (tracked && _isPhone && PoseMath.IsUnset(head))
            {
                tracked = false;
                UnsetPoses++;
            }
            return true;
        }

        /// The frames whose session said it was tracking while the phone's AR camera had no pose yet (see TryGetCameraPose).
        public int UnsetPoses { get; private set; }

        /// "tracking" (position and rotation), "limited" (one of them, or a phone's limited state) or "none", for the
        /// keyframe record.
        public string TrackingStateName()
        {
            if (_camera == null || _kind == PoseSourceKind.None) return "none";
            if (_isPhone)
            {
                if (ARSession.state == ARSessionState.SessionTracking && ARSession.notTrackingReason == NotTrackingReason.None) return "tracking";
                return ARSession.state == ARSessionState.SessionTracking ? "limited" : "none";
            }
            if (_kind == PoseSourceKind.XrHead)
            {
                InputDevice device = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                if (!device.isValid || !device.TryGetFeatureValue(CommonUsages.trackingState, out InputTrackingState state)) return "none";
                if ((state & Required) == Required) return "tracking";
                return state != InputTrackingState.None ? "limited" : "none";
            }
            return "tracking";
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
