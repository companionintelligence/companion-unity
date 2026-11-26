namespace Companion.Net
{
    /// <summary>
    /// What kind of build is running, for the transport policy. The Unity layer sets it from <c>Debug.isDebugBuild</c>
    /// (true in the Editor and in development players) before the first scene loads. Until then it is false: release
    /// rules, https only, so engine-free code that runs first can never allow plain http.
    /// </summary>
    public static class BuildInfo
    {
        public static bool IsDevelopmentBuild { get; set; }

        /// <summary>The app version a report names (the Unity layer sets <c>Application.version</c>).</summary>
        public static string AppVersion { get; set; } = "unknown";
    }
}
