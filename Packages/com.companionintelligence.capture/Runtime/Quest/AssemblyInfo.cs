using UnityEngine.Scripting;

// Nothing references this assembly (it compiles only into Quest Scan builds), so without this IL2CPP's managed code
// stripping drops it whole, start-up hook and all, and Scan has no Space Setup button and no display refresh rates.
[assembly: AlwaysLinkAssembly]
