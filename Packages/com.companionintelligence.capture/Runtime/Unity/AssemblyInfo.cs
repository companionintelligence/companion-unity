using System.Runtime.CompilerServices;

// The capture's flow tests refuse permissions through RuntimePermissions.RefusedForTests, and they and the Scan app's
// permission tests put prompts of their own in place of the device's (RuntimePermissions.AskerForTests).
[assembly: InternalsVisibleTo("Companion.Capture.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
// The perception tests that run a capture keep its queued keyframes in a temporary folder (ScanCapture.QueueFolderForTests).
[assembly: InternalsVisibleTo("Companion.Perception.Tests.PlayMode")]
