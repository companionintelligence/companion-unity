using System.Runtime.CompilerServices;

// The capture's flow tests refuse permissions through RuntimePermissions.RefusedForTests.
[assembly: InternalsVisibleTo("Companion.Capture.Tests.PlayMode")]
