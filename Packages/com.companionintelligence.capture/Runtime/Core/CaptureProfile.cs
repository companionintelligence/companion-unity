using System;

namespace Companion.Capture
{
    /// Where a device's camera frames come from.
    public enum FrameSourceKind
    {
        /// No camera frames: the device gives an app none, so only poses and scene data are captured, kept on the device.
        None,
        /// AR Foundation's CPU image (XRCpuImage): ARCore and ARKit on phones, and Meta OpenXR's passthrough camera image
        /// on Quest 3 (the left camera, with "Camera Image Support" on the Meta Quest: Camera feature).
        ArCpuImage,
        /// Unity's WebCamTexture, which is Camera2 on Android: the Aura's camera 0, which Unity's Android XR camera
        /// subsystem does not expose (it supports passthrough and light estimation, not image capture).
        WebCam,
#if UNITY_EDITOR
        /// Generated frames, to test the upload path without a camera. They show no room. The Editor's only (this member is
        /// compiled out of player builds): a player has no placeholder profile, so no device can send generated frames.
        Placeholder,
#endif
    }

    /// Where a device's pose comes from.
    public enum PoseSourceKind
    {
        /// The AR camera's tracked pose (the XR Origin's camera): the camera's own pose on a phone.
        ArCamera,
        /// The head pose from OpenXR (the XR Origin's camera, which is the centre eye on a headset).
        XrHead,
        /// No pose (the macOS viewer).
        None,
    }

    /// What the capture layer does on one device: the capture path, decided once, in one table. Keyed by Companion Core's
    /// device ids (Companion.Core.Devices.DeviceCatalog: quest3, pico4pro, aura, steamframe, android, ios, macos, and editor
    /// in the Editor only), so there is one device list in the project.
    public sealed class CaptureProfile
    {
        /// Companion Core's device id.
        public string DeviceId { get; }
        public FrameSourceKind Frames { get; }
        public PoseSourceKind Pose { get; }
        /// True when the camera's offset on the head is read from Camera2 (LENS_POSE_*) and composed with the head pose.
        public bool UsesLensPose { get; }
        /// What the keyframe pose is the pose of, when the lens pose is used as planned (Head where it is not known).
        public PoseSource RecordedPoseSource { get; }
        /// Where the frame's intrinsics come from first.
        public IntrinsicsSource Intrinsics { get; }
        /// Permissions to request before the camera starts: Android runtime permissions, and on an iPhone the camera
        /// (IosCamera), which RuntimePermissions asks AVFoundation for.
        public string[] Permissions { get; }
        /// Android runtime permissions the room's scene model needs, asked for when the app starts, before the scene
        /// managers run: Meta's providers check theirs once, when they start (Quest: USE_SCENE for planes, boxes, the
        /// room mesh, depth and environment raycasts). On the Aura: Android XR's scene understanding (coarse for planes,
        /// fine for depth raycasts and environment depth; Unity's Android XR docs say to start those managers only after
        /// the grant), and HAND_TRACKING, because XR Hands' subsystem starts with OpenXR and the runtime logs an error
        /// every frame until it is granted.
        public string[] ScenePermissions { get; private set; } = new string[0];
        /// True where the headset measures environment depth for the scan to read: each keyframe then carries the depth
        /// map of the moment it was taken (Companion-Scan docs/pipelines/keyframe-depth.md). Quest 3 and 3S do this through
        /// "Meta Quest: Occlusion", which USE_SCENE covers. The Aura does it through "Android XR: Occlusion", which
        /// SCENE_UNDERSTANDING_FINE covers. Android XR's occlusion frame has the same parts as Meta's: a depth texture
        /// array, each view's pose and field of view, and the near and far planes. This is not yet checked on an Aura.
        public bool EnvironmentDepth { get; private set; }
        /// True where each keyframe also takes AR Foundation's environment depth image (ARCore's on an Android phone or
        /// tablet, ARKit's scene depth on an iPhone or iPad with LiDAR) and keeps it with the picture: what the detector
        /// finds in that picture is placed from it (FrameDepth), at what the camera saw, and not where a ray meets a plane
        /// behind or under it. A device that gives no depth keeps placing as before. On iOS only where the runtime says it
        /// has scene depth (DeviceSensing): an iPhone without LiDAR reads none.
        public bool ArDepthImage { get; private set; }
        /// True where that depth image also goes to the Scan server with its keyframe, as the keyframe's depth map (the
        /// PNG and `depth` record Quest 3 and the Aura send): an iPhone or iPad with LiDAR, whose scene depth ARKit
        /// registers to the camera image, so its view is the keyframe camera's. ARCore's stays on the phone.
        public bool SendsArDepth { get; private set; }
        /// What measured the AR depth image, as its records name it (FrameDepth.ArCoreSource, FrameDepth.ArKitSource).
        public string ArDepthSource { get; private set; } = FrameDepth.ArCoreSource;
        /// True where the Scan app records the room mesh: it adds AR Foundation's mesh manager, and the scan's GLB and
        /// sidecar carry the mesh. On Quest 3 the mesh is Space Setup's (USE_SCENE covers it), and the Scan app adds it
        /// with Space Setup's volumes. On an iPhone or iPad with LiDAR it is ARKit's scene reconstruction, where the
        /// runtime says it meshes (DeviceSensing.Meshing); an iPhone without LiDAR records none. On each device that sends
        /// frames, the Scan app's consent words name the room mesh exactly where this is set (ScanConsentTests).
        public bool RoomMesh { get; private set; }
        /// True where DeviceStatus reads the thermal state: the Android devices (Android's PowerManager) and the iPhone
        /// (iOS's thermal state through the capture package's plug-in, put on Android's scale). ScanCapture.Configure sets
        /// DeviceStatus.ReadsThermalState from it, so the iPhone's read is gated as Android's is. The reading goes with
        /// each keyframe and into the scan's device details; the PICO 4 Pro sends no frames, so its reading stays in the
        /// extras.json kept on the headset. On each device that sends frames, the Scan app's consent words name the
        /// temperature exactly where this is set (ScanConsentTests); a device that sends none is told that nothing is sent.
        public bool ThermalState { get; private set; }
        /// What the AR runtime said the device measures, where the profile depends on it (an iPhone's); DeviceSensing.None
        /// elsewhere.
        public DeviceSensing Sensing { get; private set; }
        /// The permission without which the camera gives no frames (null where none is asked for): a scan that would send
        /// frames does not start when it is refused. A phone with the camera refused recorded a scan that sent nothing,
        /// under "walk slowly, look around" (phone emulator, 2026-12-01).
        public string CameraPermission { get; private set; }
        /// Where a system permission prompt may show out of the wearer's sight, as the app's messages put it; null where it
        /// shows where they look. XREAL Aura: the camera's prompt, asked for from the immersive view, was drawn on the
        /// puck's built-in screen and not in the glasses (Companion Scan on an Aura, 2026-12-03).
        public string PromptElsewhere { get; private set; }
        /// True when frames go to the Scan server's session routes. False where there are no frames: the server's
        /// keyframe route needs an image, so poses and scene data are kept on the device.
        public bool UploadsKeyframes { get; }
        /// One line for the log and the status panel.
        public string Summary { get; }

        private CaptureProfile(string deviceId, FrameSourceKind frames, PoseSourceKind pose, bool usesLensPose,
                               PoseSource recordedPoseSource, IntrinsicsSource intrinsics, string[] permissions,
                               bool uploadsKeyframes, string summary)
        {
            DeviceId = deviceId;
            Frames = frames;
            Pose = pose;
            UsesLensPose = usesLensPose;
            RecordedPoseSource = recordedPoseSource;
            Intrinsics = intrinsics;
            Permissions = permissions;
            UploadsKeyframes = uploadsKeyframes;
            Summary = summary;
        }

        public const string AndroidCamera = "android.permission.CAMERA";
        /// The iPhone's camera: not an Android permission, but the name a profile gives AVFoundation's camera access, which
        /// RuntimePermissions reads and asks for through the capture package's iOS plug-in. iOS asks once; after a refusal
        /// only the Settings app changes it.
        public const string IosCamera = "ios.camera";
        /// Meta Horizon OS's permission for the passthrough cameras (the Passthrough Camera API, Horizon OS v74 or later).
        public const string HorizonHeadsetCamera = "horizonos.permission.HEADSET_CAMERA";
        /// Meta's permission for Space Setup data: planes, bounding boxes, the room mesh, depth and environment raycasts
        /// (Meta OpenXR adds it to the manifest with those features; the app must still ask for it).
        public const string MetaUseScene = "com.oculus.permission.USE_SCENE";
        /// Android XR's scene-understanding permission for planes, anchors and raycasts against trackables (Google's
        /// Android XR permissions page). The Aura probe also asked for android.permission.HEAD_TRACKING, which ARCore for
        /// Jetpack XR needs for its device pose. Google's list of Android XR permissions does not name HEAD_TRACKING, and
        /// OpenXR's head pose, which this app reads, needs no permission.
        public const string AndroidXrSceneUnderstandingCoarse = "android.permission.SCENE_UNDERSTANDING_COARSE";
        /// Android XR's finer scene understanding: depth textures (the keyframe's depth) and depth raycasts.
        public const string AndroidXrSceneUnderstandingFine = "android.permission.SCENE_UNDERSTANDING_FINE";
        /// Android XR's hand joints (XR Hands). The hand interaction profile's aim and pinch need no permission.
        public const string AndroidXrHandTracking = "android.permission.HAND_TRACKING";

        /// The profile for a Companion Core device id. An unknown id is refused with an ArgumentException that names it: no
        /// profile means no capture and no upload, and a device this table does not know never gets placeholder frames.
        /// Nothing besides the camera is taken to be measured (DeviceSensing.None): an iPhone's profile is one without LiDAR.
        public static CaptureProfile ForDeviceId(string deviceId)
        {
            return ForDeviceId(deviceId, DeviceSensing.None);
        }

        /// The profile for a Companion Core device id on a device whose AR runtime measures <paramref name="sensing"/>
        /// (ArSensing.Read when the app starts). Only an iPhone's profile depends on it: with LiDAR, its keyframes carry
        /// ARKit's scene depth and the scan records ARKit's room mesh.
        public static CaptureProfile ForDeviceId(string deviceId, DeviceSensing sensing)
        {
            string id = (deviceId ?? "").Trim().ToLowerInvariant();
            switch (id)
            {
                case "quest3":
                    return new CaptureProfile("quest3", FrameSourceKind.ArCpuImage, PoseSourceKind.XrHead, true,
                        PoseSource.HeadAndLens, IntrinsicsSource.Runtime, new[] { HorizonHeadsetCamera, AndroidCamera }, true,
                        "Quest 3: the left passthrough camera through Meta OpenXR's CPU image, the head pose with the lens offset from Camera2")
                    {
                        ScenePermissions = new[] { MetaUseScene },
                        EnvironmentDepth = true,
                        RoomMesh = true,
                        ThermalState = true,
                        CameraPermission = HorizonHeadsetCamera,
                    };
                case "pico4pro":
                    return new CaptureProfile("pico4pro", FrameSourceKind.None, PoseSourceKind.XrHead, false,
                        PoseSource.Head, IntrinsicsSource.None, new string[0], false,
                        "PICO 4 Pro: no camera frames (Camera Pack is for PICO's enterprise headsets), so poses and scene data only, kept on the headset")
                    {
                        ThermalState = true,
                    };
                case "aura":
                    // The camera is asked for at Start scan. Scene understanding and hand tracking are asked for when the
                    // app starts, before the plane and raycast managers run.
                    return new CaptureProfile("aura", FrameSourceKind.WebCam, PoseSourceKind.XrHead, true,
                        PoseSource.HeadAndLens, IntrinsicsSource.FocalLengthEstimate,
                        new[] { AndroidCamera }, true,
                        "XREAL Aura: camera 0 through WebCamTexture (Camera2) and the head pose (the HAL reports no lens pose, " +
                        "so the pose is the head's), with Android XR's environment depth when the runtime gives it")
                    {
                        ScenePermissions = new[] { AndroidXrSceneUnderstandingCoarse, AndroidXrSceneUnderstandingFine, AndroidXrHandTracking },
                        EnvironmentDepth = true,
                        ThermalState = true,
                        CameraPermission = AndroidCamera,
                        PromptElsewhere = "the prompt may be on the puck's own screen, not in the glasses",
                    };
                case "steamframe":
                    // [VERIFY] Valve's Steam Frame docs name no camera feed for apps, and no run on the hardware has read one. Until
                    // one does, Steam Frame is pose-only, as the PICO 4 Pro is: no frames are read, nothing is uploaded, and the poses
                    // stay on the device. Its thermal reading is the PICO's too, kept in the extras on the device [VERIFY] that it works.
                    return new CaptureProfile("steamframe", FrameSourceKind.None, PoseSourceKind.XrHead, false,
                        PoseSource.Head, IntrinsicsSource.None, new string[0], false,
                        "Steam Frame (unverified): no camera frames read, so poses only, kept on the device")
                    {
                        ThermalState = true,
                    };
                case "android":
                    return new CaptureProfile("android", FrameSourceKind.ArCpuImage, PoseSourceKind.ArCamera, false,
                        PoseSource.Camera, IntrinsicsSource.Runtime, new[] { AndroidCamera }, true,
                        "Android: ARCore's CPU image and camera pose through AR Foundation")
                    {
                        CameraPermission = AndroidCamera,
                        ArDepthImage = true,
                        ThermalState = true,
                    };
                case "ios":
                    // With LiDAR, ARKit's scene depth comes with each camera frame and its scene reconstruction meshes the
                    // room. Without it the scan is the camera's only, as before.
                    return new CaptureProfile("ios", FrameSourceKind.ArCpuImage, PoseSourceKind.ArCamera, false,
                        PoseSource.Camera, IntrinsicsSource.Runtime, new[] { IosCamera }, true,
                        "iPhone: ARKit's CPU image and camera pose through AR Foundation" +
                        (sensing.SceneDepth ? ", LiDAR's scene depth with each keyframe" : "") +
                        (sensing.Meshing ? ", ARKit's room mesh" : ""))
                    {
                        CameraPermission = IosCamera,
                        ArDepthImage = sensing.SceneDepth,
                        SendsArDepth = sensing.SceneDepth,
                        ArDepthSource = FrameDepth.ArKitSource,
                        RoomMesh = sensing.Meshing,
                        ThermalState = true,
                        Sensing = sensing,
                    };
                case "macos":
                    return new CaptureProfile("macos", FrameSourceKind.None, PoseSourceKind.None, false,
                        PoseSource.Head, IntrinsicsSource.None, new string[0], false,
                        "macOS: the viewer only (sessions and keyframes on the Scan server); no capture");
#if UNITY_EDITOR
                case "editor":
                    return new CaptureProfile("editor", FrameSourceKind.Placeholder, PoseSourceKind.ArCamera, false,
                        PoseSource.Camera, IntrinsicsSource.AssumedFieldOfView, new string[0], true,
                        "Editor: generated frames and the scene camera's pose, to test the upload path");
#endif
                default:
                    throw new ArgumentException("No capture profile for the device id " + (id.Length == 0 ? "(none)" : "'" + id + "'") +
                                                ": the scan refuses to run here rather than send placeholder frames. Give the device a profile in CaptureProfile.ForDeviceId.",
                                                nameof(deviceId));
            }
        }

        /// The pose source a keyframe records, given whether the lens pose was actually read.
        public PoseSource PoseSourceFor(bool lensPoseKnown)
        {
            if (Pose == PoseSourceKind.ArCamera) return PoseSource.Camera;
            return UsesLensPose && lensPoseKnown ? PoseSource.HeadAndLens : PoseSource.Head;
        }

        public override string ToString()
        {
            return Summary;
        }
    }
}
