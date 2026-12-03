using System.Runtime.CompilerServices;

// Play-mode tests build the Quest rig through CompanionRig.TraitsOverrideForTests and give it hands through
// HandJoints.OverrideForTests; edit-mode tests read the same seams.
[assembly: InternalsVisibleTo("Companion.Core.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Core.Tests.Editor")]
[assembly: InternalsVisibleTo("Companion.Apps.Scan.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Companion.Avatar.Tests.PlayMode")]
