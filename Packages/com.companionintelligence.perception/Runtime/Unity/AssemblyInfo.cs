using System.Runtime.CompilerServices;

// The PlayMode tests put the scans' folders in a temporary folder (DetectionPinner.SessionsRootForTests). The Scan app's
// PlayMode tests set the last scan's export step (DetectionPinner.ExportForTests) to show its upload states without a server.
[assembly: InternalsVisibleTo("Companion.Perception.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
