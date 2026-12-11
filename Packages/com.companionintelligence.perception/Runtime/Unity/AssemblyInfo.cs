using System.Runtime.CompilerServices;

// The PlayMode tests (this package's and the Scan app's) put the scans' folders in a temporary folder
// (DetectionPinner.SessionsRootForTests).
[assembly: InternalsVisibleTo("Companion.Perception.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
