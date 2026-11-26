# Companion.Shared

Engine-free code that every app needs, not only the avatar. It has no `UnityEngine` reference, so the .NET test
harness (`Tests~/DotNet`) compiles it as it is.

- `Settings/`: where a setting comes from (PlayerPrefs, then environment, then the config asset), with the
  legacy `XRScan.*` keys and `XRSCAN_*` variables still read and migrated.
- `Net/`: the HTTPS-only endpoint policy (`EndpointUrl`, `EndpointCheck`, `CleartextPolicy`, `CloudProviderHosts`),
  the HTTP seam (`IHttpTransport`) and a multipart form builder.
- `Json/`: a small JSON writer and reader.
- `Diagnostics/`: a log hook, so engine-free code can warn without `Debug.Log`.

These belong in `com.companionintelligence.core` ("settings" and "HTTPS-only networking" in the repo README). The
avatar session ported them here first, from companion-agent-unity f49ab18, because the ai package needed them before
the core package existed. When core ships them, this folder moves there whole, keeping the assembly name
`Companion.Shared`, and nothing that references it by name changes.
