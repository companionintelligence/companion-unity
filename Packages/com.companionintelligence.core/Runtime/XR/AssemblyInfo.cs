using System.Runtime.CompilerServices;

// Play-mode tests build the Quest rig through CompanionRig.TraitsOverrideForTests.
[assembly: InternalsVisibleTo("Companion.Core.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
