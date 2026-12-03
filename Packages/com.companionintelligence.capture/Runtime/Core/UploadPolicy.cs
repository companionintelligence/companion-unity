namespace Companion.Capture
{
    /// Which failed keyframe uploads are worth another attempt, and how long to wait. The same rule as
    /// keyframeUploadRetryable in Companion-Scan src/capture/keyframes.ts: a network error (status 0) or a 5xx is retried,
    /// and so are 408 and 429, which HTTP defines as "try again later". Any other 4xx means the request itself is wrong, so
    /// a retry would only repeat the failure. Only meaningful for a failed response.
    public static class UploadPolicy
    {
        /// Attempts per keyframe, the web client's UPLOAD_RETRIES.
        public const int Attempts = 3;
        /// Seconds an upload attempt may take, the web client's UPLOAD_TIMEOUT_MS.
        public const int UploadTimeoutSeconds = 20;
        /// Seconds a session request (open, finalize) may take.
        public const int ControlTimeoutSeconds = 10;
        /// Seconds a delete (`DELETE /scans/:filename`, `DELETE /sessions/:id`) may take. The Scan server first asks the jobs
        /// working on the scan to stop and waits 5 s for them (it waited up to 15 s for the upload's optimize job before
        /// 2026-12-02), so 10 s gave up before the answer came (review 2026-12-02, C-01).
        public const int DeleteTimeoutSeconds = 30;
        /// Seconds the scan upload may take: a room mesh makes the GLB a few megabytes, which a slow tailnet hop needs time
        /// for. Every attempt of one upload, with the waits between them, ends within the 15 minutes the server answers a
        /// repeat from the first reply (the contract's uploadReplayWindowMs).
        public const int ScanUploadTimeoutSeconds = 180;
        /// Attempts of one upload that ended without any response, in a row, before the client asks the server whether it
        /// wants a sign-in. With sign-in on, the server answers a request without a valid session with 401 before it reads
        /// the body, and stops reading: a scan, or a keyframe on a slow link, is cut off, and the client sees no response
        /// instead of the 401.
        public const int NoResponsesBeforeSignInCheck = 2;
        /// After a keyframe finally fails, capture pauses this long (the web client's OFFLINE_RETRY_MS).
        public const float FailurePauseSeconds = 10f;
        /// How long a stop lets the last upload land before it is cancelled (the web client drains for 5 s).
        public const float DrainSeconds = 5f;

        public static bool IsRetryable(long status)
        {
            if (status == 408 || status == 429) return true;
            return !(status >= 400 && status < 500);
        }

        /// True when the upload that has had <paramref name="noResponsesInARow"/> attempts end without a response should ask
        /// the server (`/authenticate/status`, then `/authenticate/whoami`) whether a sign-in is what is missing. Asked once
        /// per upload.
        public static bool ShouldCheckSignIn(int noResponsesInARow)
        {
            return noResponsesInARow == NoResponsesBeforeSignInCheck;
        }

        /// True when `/authenticate/whoami` refused the token: 401 (no session, or an expired one) or 403 (an account this
        /// server does not take). Either way the upload stops with that answer, and the app asks for a sign-in
        /// (ScanServerClient.Unauthorized); another attempt would be cut off the same way.
        public static bool IsSignInRefusal(long whoAmIStatus)
        {
            return whoAmIStatus == 401 || whoAmIStatus == 403;
        }

        /// The wait before attempt `attempt` + 1 (0-based), doubling from half a second.
        public static float BackoffSeconds(int attempt)
        {
            if (attempt < 0) return 0f;
            return 0.5f * (1 << System.Math.Min(attempt, 10));
        }
    }
}
