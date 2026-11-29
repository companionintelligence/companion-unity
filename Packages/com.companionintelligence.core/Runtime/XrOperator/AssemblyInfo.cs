using UnityEngine.Scripting;

// Nothing references this assembly (it compiles only when the Meta XR Core SDK is installed), so without this IL2CPP's
// managed code stripping drops it whole, start-up hook and all, and the XR Operator tools never register.
[assembly: AlwaysLinkAssembly]
