#!/usr/bin/env bash
# Open the Avatar scene in Unity with the Meta XR Simulator runtime and Quest 3 rig selected.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
version=$(sed -n 's/^m_EditorVersion: //p' "$root/ProjectSettings/ProjectVersion.txt")
unity=${UNITY:-/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity}
sim_runtime=${XRSIM_RUNTIME_JSON:-/Applications/MetaXRSimulator.app/Contents/Resources/MetaXRSimulator/meta_openxr_simulator.json}

if [ ! -f "$sim_runtime" ]; then
  echo "Meta XR Simulator OpenXR runtime manifest not found: $sim_runtime" >&2
  exit 1
fi

export XR_RUNTIME_JSON="$sim_runtime"
export COMPANION_XR_SIMULATOR_DEVICE=quest3
exec "$unity" -projectPath "$root" -buildTarget StandaloneOSX \
  -openfile "$root/Assets/Apps/Avatar/Scenes/Avatar.unity"
