using System.Runtime.CompilerServices;

// The perception package's and the Scan app's PlayMode tests upload their scans to MockScanServer.
[assembly: InternalsVisibleTo("Companion.Perception.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
