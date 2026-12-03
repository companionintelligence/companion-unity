using System;
using System.Collections.Generic;

namespace Companion.Capture
{
    /// What CameraConfigurationChoice.Choose says to do with the camera configurations a runtime lists.
    public enum ConfigurationStep
    {
        /// It lists none yet, and its camera has given no frame: ask again later. A runtime may list them only once its
        /// camera runs.
        AskAgain,
        /// It lists none, though its camera runs: keyframes are taken at the size it gives.
        NoneListed,
        /// Keep the configuration it runs: it has the size FrameSize.PickConfiguration picks (or none could be picked).
        Keep,
        /// Ask for the configuration Choose names, then tell Asked once the runtime has taken it.
        Switch,
    }

    /// What to do with a camera image while a switch of configuration is waited for (CameraConfigurationChoice.Check).
    public enum ConfigurationWait
    {
        /// Take it: no switch is waited for, or it has the size asked for.
        Take,
        /// Skip it: it is an image of another size, and the wait is not over.
        Skip,
        /// Take it, though the size asked for has not come within the wait: say so in the log.
        GaveUp,
    }

    /// The camera configuration a scan's frames are taken with: chosen once, when the frame source starts (before the
    /// scan's session is opened), and the wait for its images after a switch. Keyframes wait until Chosen, so none is
    /// taken at the size the runtime started with and the next at another.
    ///
    /// Pure, with the clock passed in: ArCpuImageFrameSource reads the runtime's list, does what this says, and tells it
    /// what the runtime took.
    public sealed class CameraConfigurationChoice
    {
        /// How long images of another size are skipped after a configuration is asked for, seconds. ARCore reconfigures
        /// its session for it, and the images of the new size come some frames later. Not measured: when they have not
        /// come by then, keyframes go on at the size the camera gives.
        public const double DefaultSwitchWaitSeconds = 2.0;

        private FrameDimensions? _switchingTo;
        private double _askedAt;

        public CameraConfigurationChoice(double switchWaitSeconds = DefaultSwitchWaitSeconds)
        {
            if (!(switchWaitSeconds >= 0) || double.IsInfinity(switchWaitSeconds)) throw new ArgumentOutOfRangeException(nameof(switchWaitSeconds));
            SwitchWaitSeconds = switchWaitSeconds;
        }

        public double SwitchWaitSeconds { get; }

        /// True once the configuration is settled: kept, asked for, none listed, or none can be chosen.
        public bool Chosen { get; private set; }

        /// The size asked for, until its images come or the wait is over; null while no switch is waited for.
        public FrameDimensions? SwitchingTo => _switchingTo;

        /// The runtime lets no configuration be chosen, or asking for one failed: keyframes go on with the images it gives.
        public void NoChoice()
        {
            Chosen = true;
        }

        /// What to do with the configurations the runtime lists, `sizes`, of which it runs the one at `currentIndex` (-1
        /// when that is not known: FrameSize.RunningIndex). `cameraHasRun` says whether its camera has given a frame yet.
        /// `pick` is the index to ask for on Switch, the running one on Keep, else -1. Only before Chosen.
        public ConfigurationStep Choose(IList<FrameDimensions> sizes, int currentIndex, bool cameraHasRun, int targetLongEdge, out int pick)
        {
            if (Chosen) throw new InvalidOperationException("the camera configuration is chosen already");
            pick = -1;
            if (sizes == null || sizes.Count == 0)
            {
                if (!cameraHasRun) return ConfigurationStep.AskAgain;
                Chosen = true;
                return ConfigurationStep.NoneListed;
            }
            int current = currentIndex >= 0 && currentIndex < sizes.Count ? currentIndex : -1;
            pick = FrameSize.PickConfiguration(sizes, targetLongEdge, current);
            if (pick < 0 || pick == current)
            {
                pick = current;
                Chosen = true;
                return ConfigurationStep.Keep;
            }
            return ConfigurationStep.Switch;
        }

        /// The runtime took the configuration of `size` asked for (Switch) at `now`, seconds on a monotonic clock: from
        /// here images of another size are skipped until its own come, for up to SwitchWaitSeconds.
        public void Asked(FrameDimensions size, double now)
        {
            Chosen = true;
            _switchingTo = size;
            _askedAt = now;
        }

        /// What to do with a camera image of `image`'s size at `now`. The first image of the size asked for ends the
        /// wait, and so does the first of another size after SwitchWaitSeconds (GaveUp).
        public ConfigurationWait Check(FrameDimensions image, double now)
        {
            if (!_switchingTo.HasValue) return ConfigurationWait.Take;
            FrameDimensions target = _switchingTo.Value;
            if (image.Width == target.Width && image.Height == target.Height)
            {
                _switchingTo = null;
                return ConfigurationWait.Take;
            }
            if (now - _askedAt < SwitchWaitSeconds) return ConfigurationWait.Skip;
            _switchingTo = null;
            return ConfigurationWait.GaveUp;
        }
    }
}
