using System;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.XR;
using Companion.Perception;
using UnityEngine.XR.ARFoundation;

namespace Companion.Apps.Scan
{
    /// Whether a scan can hold anything: a phone without AR tracking gives none of its photos a place in the room, so none is
    /// taken there, and a scan without one photo is not a saved scan.
    public sealed partial class ScanApp
    {
        internal const string NoTrackingNotice =
            "Not started: this phone has no AR tracking, so a scan would have no photos.";
        /// Why, on Android, where the phone may only lack Google's AR service.
        internal const string NoTrackingAndroidNotice =
            NoTrackingNotice + " Scanning needs a phone that supports Google Play Services for AR, with that app installed. Then open Scan again.";
        internal const string TrackingStartsNotice = "AR is still starting on this phone: press Start scan again in a moment";
        internal const string TrackingInstallNotice =
            "Not started: scanning needs Google Play Services for AR. Install or update it, then open Scan again.";

        /// What Start says on a phone that cannot scan now; null when it can.
        internal static string TrackingProblem(PhoneTrackingFallback.Mode mode, ARSessionState state, bool android)
        {
            if (mode == PhoneTrackingFallback.Mode.ThreeDof || state == ARSessionState.Unsupported)
                return android ? NoTrackingAndroidNotice : NoTrackingNotice;
            if (state == ARSessionState.NeedsInstall) return TrackingInstallNotice;
            return state < ARSessionState.Ready ? TrackingStartsNotice : null;
        }

        private string TrackingProblem()
        {
            PhoneTrackingFallback fallback = _dock != null && !_capture.placeholderFrames && CompanionRig.Instance != null
                ? CompanionRig.Instance.Fallback : null;
            return fallback == null ? null
                : TrackingProblem(fallback.Current, ARSession.state, _traits.Device == CompanionDevice.AndroidPhone);
        }

        /// The phone has no AR tracking and will not get any while the app runs: the badge and the chip say that it cannot scan.
        private bool NoTracking => _dock != null && !_capture.placeholderFrames && TrackingFallbackLine() != null;

        /// The scan stopped and its upload is done, but the server has no photo of it and none waits on the device.
        private bool LastScanEmpty =>
            _pinner.Export == DetectionPinner.ExportStep.Uploaded && _capture.SessionId != null && !_capture.IsLocal &&
            _capture.Gate != null && _capture.Gate.Sent == 0 && _capture.Gate.Waiting == 0;

        internal const string EmptyScanMessage = "This scan has no photos, so there is nothing to see in it. Scan again, or press Withdraw to delete it.";
    }
}
