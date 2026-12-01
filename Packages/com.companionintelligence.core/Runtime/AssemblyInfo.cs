using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Companion.Core.Tests.Editor")]
// Play-mode tests answer the sign-in from an in-memory server (CompanionAccount.TransportForTests), so nothing is sent.
[assembly: InternalsVisibleTo("Companion.Core.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Compass.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Avatar.Tests.PlayMode")]
