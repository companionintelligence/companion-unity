using System.Runtime.CompilerServices;

// The perception package's PlayMode tests upload its scans to MockScanServer.
[assembly: InternalsVisibleTo("Companion.Perception.Tests.PlayMode")]
