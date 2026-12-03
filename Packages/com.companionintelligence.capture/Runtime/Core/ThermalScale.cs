namespace Companion.Capture
{
    /// The device's heat on one scale for every device: Android's thermal status (PowerManager.getCurrentThermalStatus),
    /// the scale a keyframe record's `thermal.status` uses. Android reports it as it is. iOS reports its own thermal state
    /// (NSProcessInfo.thermalState, read through the capture package's iOS plug-in), which is put on this scale here.
    public static class ThermalScale
    {
        /// Not throttled.
        public const int None = 0;
        /// Light throttling that the person does not notice.
        public const int Light = 1;
        /// Moderate throttling.
        public const int Moderate = 2;
        /// Severe throttling that the person notices.
        public const int Severe = 3;
        /// The system has done all it can to cut power.
        public const int Critical = 4;
        /// Parts of the device are shutting down.
        public const int Emergency = 5;
        /// The device shuts down now.
        public const int Shutdown = 6;

        /// iOS's thermal state (NSProcessInfoThermalState: 0 nominal, 1 fair, 2 serious, 3 critical) on Android's scale.
        /// Nominal is none and fair is light. Serious is severe: Apple says performance suffers there and work should be cut,
        /// which is where Android's severe sits. Critical is critical. iOS has no step between fair and serious, so moderate
        /// is never given. Null for any other value: the plug-in's stand-in gives -1 where nothing was read.
        public static int? FromIos(int state)
        {
            switch (state)
            {
                case 0: return None;
                case 1: return Light;
                case 2: return Severe;
                case 3: return Critical;
                default: return null;
            }
        }

        /// The name a record uses for a status: none, light, moderate, severe, critical, emergency or shutdown, and
        /// "unknown" for any other value.
        public static string Name(int status)
        {
            switch (status)
            {
                case None: return "none";
                case Light: return "light";
                case Moderate: return "moderate";
                case Severe: return "severe";
                case Critical: return "critical";
                case Emergency: return "emergency";
                case Shutdown: return "shutdown";
                default: return "unknown";
            }
        }
    }
}
