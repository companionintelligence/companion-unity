using System.Runtime.CompilerServices;

// The PlayMode tests (this package's and the Scan app's) put the scans' folders in a temporary folder
// (DetectionPinner.SessionsRootForTests). The Scan app's PlayMode tests set the last scan's export step
// (DetectionPinner.ExportForTests) to show its upload states without a server.
[assembly: InternalsVisibleTo("Companion.Perception.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
