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
    }

    /// The step between the last keyframe and finalize: the perception package's DetectionPinner builds the scan's GLB
    /// and sidecar from what the walk found and uploads them (POST /upload-scan). ScanCapture runs it while Finalizing,
    /// then names the stored GLB in the finalize body. It must call `done` exactly once, and never throw.
    public interface IScanFinisher
    {
        IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done);
    }
}
