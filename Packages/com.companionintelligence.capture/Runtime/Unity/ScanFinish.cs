using System;
using System.Collections;

namespace Companion.Capture
{
    /// What finishing a scan produced: the GLB the server stored (null when none was uploaded), and the counts finalize
    /// reports with it, as the web client's stream does.
    public struct ScanFinish
    {
        public string GlbFilename;
        public int? DetectionCount;
        public int? PoseCount;
        /// One line for the status panel.
        public string Status;
        /// The HTTP status of the model's upload when it failed; 0 when none failed, or the server gave no answer.
        public long UploadStatus;
        /// The body of that answer. Without it no refusal counts as the Scan server's own (ScanServer.RefusesUpload), and the
        /// model stays to be sent again.
        public string UploadBody;
    }

    /// The step between the last keyframe and finalize: the perception package's DetectionPinner builds the scan's GLB
    /// and sidecar from what the walk found and uploads them (POST /upload-scan). ScanCapture runs it while Finalizing,
    /// then names the stored GLB in the finalize body. It must call `done` exactly once, and never throw.
    public interface IScanFinisher
    {
        IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done);
    }

    /// The scans' models kept on the device until the server holds them: the perception package's DetectionPinner. A model
    /// whose upload failed, or that a cut-off walk left, is recorded as owed (ScanCapture.KeepModel,
    /// PendingFinalize.ModelFile); ScanCapture reads it here and sends it before it finalizes the session.
    public interface IScanModels
    {
        /// The model <paramref name="modelFile"/> of <paramref name="sessionId"/> and its sidecar text. False when either
        /// cannot be read.
        bool TryRead(string sessionId, string modelFile, out byte[] glb, out string sidecar);

        /// The server stored the model as <paramref name="storedFilename"/>.
        void Uploaded(string sessionId, string modelFile, string storedFilename);

        /// The copy the server stored last is deleted there again, as its session could not name it (ScanCapture.ResaveScan):
        /// the device holds the only one now. It must not throw.
        void NotOnServer(string sessionId);
    }
}
