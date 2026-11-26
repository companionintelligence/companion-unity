using System.Runtime.CompilerServices;

// Engine-free: settings, transport policy, sign-in and the device table. A plain .NET harness can compile these
// sources directly; the engine assembly (Companion.Core) adds PlayerPrefs, UnityWebRequest and the build defines.
[assembly: InternalsVisibleTo("Companion.Core")]
[assembly: InternalsVisibleTo("Companion.Core.Tests.Editor")]
