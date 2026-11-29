namespace Companion.Capture
{
    /// What only one vendor's XR provider can do, reached without referencing it, so the Scan app and the iOS build
    /// compile without Meta's assembly. The Quest build's Companion.Capture.Quest assembly fills XrPlatform.Extras when
    /// the player starts (Android and the Editor only); everywhere else it stays null and the app hides those controls.
    public interface IXrPlatformExtras
    {
        /// Who provides it ("Meta OpenXR").
        string Name { get; }

        /// True when the runtime can run its room setup now: Meta's Space Setup through scene capture.
        bool CanRequestSceneCapture { get; }

        /// Asks the runtime to run its room setup. The app pauses while it runs and resumes afterwards. False when it
        /// could not be asked; never throws.
        bool RequestSceneCapture();

        /// The display refresh rates the headset supports (Hz); empty when it does not say.
        float[] SupportedRefreshRates();
    }

    /// The vendor extras of the running build, or null.
    public static class XrPlatform
    {
        public static IXrPlatformExtras Extras { get; set; }
    }
}
