using System.Runtime.CompilerServices;

// The scan app's tests turn its server health checks off (ScanApp.HealthChecksOffForTests).
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.Editor")]
