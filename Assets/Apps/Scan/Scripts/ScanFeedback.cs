using System.Collections;
using System.Collections.Generic;
using Companion.Capture;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using UnityEngine;

namespace Companion.Apps.Scan
{
    /// The main events of a scan, as the person should hear and feel them.
    public enum ScanCue
    {
        /// Recording began (the session opened).
        ScanStarted,
        /// The person stopped, or the server's keyframe limit did: the scan is being finished.
        ScanStopped,
        /// Start was pressed but no session opened (no server, no frames, a refused permission).
        CouldNotStart,
        /// A keyframe reached the server.
        KeyframeSent,
        /// A keyframe upload failed (capture pauses a few seconds).
        KeyframeFailed,
        /// Tagging placed new objects.
        ObjectsFound,
        /// A tagging request failed.
        TaggingFailed,
        /// The scan's model reached the server.
        ScanUploaded,
        /// The scan's model could not be built or uploaded.
        ScanUploadFailed,
        /// The session's finalize did not reach the server: it does not name its model.
        FinalizeFailed,
        /// The server stopped answering /health.
        ServerLost,
        /// It answers again.
        ServerBack,
        /// Consent was withdrawn: sending stopped and the scan is being deleted, or a scan still starting was cancelled.
        Withdrawn,
        /// The step at the start of a scan is done: depth is measured, so the person can scan normally.
        DepthReady,
    }

    /// What the scan looks like at one moment, as far as its cues care.
    public struct ScanSnapshot
    {
        public ScanCapture.Phase Phase;
        public int Sent;
        public int Failed;
        public int Objects;
        public int TaggingFailures;
        public DetectionPinner.ExportStep Export;
        /// The last scan's finalize failed (ScanCapture.LastFinalizeFailed).
        public bool FinalizeFailed;
        /// Null until the server's health is known.
        public bool? ServerReachable;
        /// The step at the start of the scan saw depth measured (ScanCapture.DepthStep is Ready).
        public bool DepthReady;
        /// The scan's keyframes are kept on the device until the server takes a sign-in (ScanCapture.HeldForSignIn).
        public bool HeldForSignIn;
        /// Withdraw cancelled the start before it opened a session (ScanCapture.StartCancelled).
        public bool StartCancelled;
    }

    /// Turns a stream of snapshots into cues: each cue is a change from the last snapshot (a count that went up, a phase
    /// or step reached), so a burst of refreshes never repeats one. Plain C#, so the rules are tested without a scene.
    public sealed class ScanCues
    {
        private ScanSnapshot? _last;

        public List<ScanCue> Observe(ScanSnapshot now)
        {
            var cues = new List<ScanCue>();
            if (!_last.HasValue)
            {
                _last = now;
                if (now.ServerReachable == false) cues.Add(ScanCue.ServerLost);
                return cues;
            }
            ScanSnapshot was = _last.Value;
            _last = now;

            if (now.Phase != was.Phase)
            {
                if (now.Phase == ScanCapture.Phase.Recording) cues.Add(ScanCue.ScanStarted);
                else if (was.Phase == ScanCapture.Phase.Recording && now.Phase == ScanCapture.Phase.Finalizing) cues.Add(ScanCue.ScanStopped);
                else if (now.Phase == ScanCapture.Phase.Withdrawing) cues.Add(ScanCue.Withdrawn);
                else if (now.Phase == ScanCapture.Phase.Idle && (was.Phase == ScanCapture.Phase.Preparing || was.Phase == ScanCapture.Phase.Opening))
                    cues.Add(now.StartCancelled ? ScanCue.Withdrawn : ScanCue.CouldNotStart);
            }
            // Counts restart with each session: only a rise within one is news.
            if (now.DepthReady && !was.DepthReady && now.Phase == ScanCapture.Phase.Recording) cues.Add(ScanCue.DepthReady);
            if (now.Sent > was.Sent && now.Phase == ScanCapture.Phase.Recording) cues.Add(ScanCue.KeyframeSent);
            // Held for a sign-in, each keyframe counts as failed: the refusal that starts the hold is heard, the ones held
            // after it are not (review of the iOS clients, 2026-12-02, U-11).
            if (now.Failed > was.Failed && !(was.HeldForSignIn && now.HeldForSignIn)) cues.Add(ScanCue.KeyframeFailed);
            if (now.Objects > was.Objects && now.Phase == ScanCapture.Phase.Recording) cues.Add(ScanCue.ObjectsFound);
            if (now.TaggingFailures > was.TaggingFailures) cues.Add(ScanCue.TaggingFailed);
            if (now.Export != was.Export)
            {
                if (now.Export == DetectionPinner.ExportStep.Uploaded) cues.Add(ScanCue.ScanUploaded);
                else if (now.Export == DetectionPinner.ExportStep.Failed) cues.Add(ScanCue.ScanUploadFailed);
            }
            if (now.FinalizeFailed && !was.FinalizeFailed) cues.Add(ScanCue.FinalizeFailed);
            if (now.ServerReachable.HasValue && now.ServerReachable != was.ServerReachable)
            {
                if (now.ServerReachable == false) cues.Add(ScanCue.ServerLost);
                else if (was.ServerReachable == false) cues.Add(ScanCue.ServerBack);
            }
            return cues;
        }
    }

    /// Plays each cue as a short sound (UiSounds) and a pulse (RigHaptics): both hands for the scan's big moments and
    /// errors, the panel's hand for small ones (a keyframe, objects found), a double pulse for a failure. Tracked hands
    /// have no motor, so there the sound carries it.
    public sealed class ScanFeedback
    {
        private readonly CompanionRig _rig;
        private readonly MonoBehaviour _host;
        private readonly ScanCues _cues = new ScanCues();

        /// Cues played since start, and the last one (tests read them).
        public int Played { get; private set; }
        public ScanCue? Last { get; private set; }
        public readonly List<ScanCue> History = new List<ScanCue>();

        public ScanFeedback(CompanionRig rig, MonoBehaviour host)
        {
            _rig = rig;
            _host = host;
        }

        public void Observe(ScanSnapshot snapshot)
        {
            foreach (ScanCue cue in _cues.Observe(snapshot)) Play(cue);
        }

        public void Play(ScanCue cue)
        {
            Played++;
            Last = cue;
            if (History.Count >= 64) History.RemoveAt(0);
            History.Add(cue);
            if (cue != ScanCue.KeyframeSent) Debug.Log("[scan] cue " + cue);
            UiSounds sounds = _rig != null ? _rig.Sounds : null;
            if (sounds != null) sounds.Play(Sound(cue));
            Pulse(cue);
        }

        public static UiSound Sound(ScanCue cue)
        {
            switch (cue)
            {
                case ScanCue.ScanStarted: return UiSound.Start;
                case ScanCue.ScanStopped: return UiSound.Stop;
                case ScanCue.KeyframeSent: return UiSound.Tick;
                case ScanCue.ObjectsFound: return UiSound.Found;
                case ScanCue.ScanUploaded:
                case ScanCue.DepthReady: return UiSound.Success;
                case ScanCue.ServerBack:
                case ScanCue.TaggingFailed: return UiSound.Notice;
                case ScanCue.Withdrawn: return UiSound.Hide;
                default: return UiSound.Error;
            }
        }

        private void Pulse(ScanCue cue)
        {
            RigHaptics haptics = _rig != null ? _rig.Haptics : null;
            if (haptics == null) return;
            bool panelLeft = HandPanelAnchor.Active == null || HandPanelAnchor.Active.Hand == PanelHand.Left;
            switch (cue)
            {
                case ScanCue.ScanStarted:
                    haptics.PulseBoth(0.5f, 0.08f);
                    break;
                case ScanCue.ScanStopped:
                case ScanCue.Withdrawn:
                    haptics.PulseBoth(0.4f, 0.06f);
                    break;
                case ScanCue.KeyframeSent:
                    haptics.Pulse(panelLeft, 0.1f, 0.012f);
                    break;
                case ScanCue.ObjectsFound:
                case ScanCue.TaggingFailed:
                case ScanCue.DepthReady:
                    haptics.Pulse(panelLeft, 0.3f, 0.04f);
                    break;
                case ScanCue.ScanUploaded:
                    haptics.PulseBoth(0.5f, 0.12f);
                    break;
                case ScanCue.ServerBack:
                    break;
                default:
                    // A failure: two firm pulses on both hands.
                    haptics.PulseBoth(0.65f, 0.09f);
                    if (_host != null && _host.isActiveAndEnabled) _host.StartCoroutine(Again(haptics, 0.18f));
                    break;
            }
        }

        private static IEnumerator Again(RigHaptics haptics, float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            if (haptics != null) haptics.PulseBoth(0.65f, 0.09f);
        }
    }
}
