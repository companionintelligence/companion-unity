#!/usr/bin/env bash
# Configure the Unity Editor's Standalone OpenXR loader for Meta XR Simulator Play Mode.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
version=$(sed -n 's/^m_EditorVersion: //p' "$root/ProjectSettings/ProjectVersion.txt")
unity=${UNITY:-/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity}
log=${XRSIM_CONFIG_LOG:-/tmp/companion-avatar-xrsim-config.log}

"$unity" -batchmode -quit -projectPath "$root" -buildTarget StandaloneOSX \
  -executeMethod Companion.Build.CLI.ConfigureXrSimulator -logFile "$log"

if ! rg -q 'Meta XR Simulator Standalone profile configured' "$log"; then
  echo "XR Simulator configuration did not complete; see $log" >&2
  exit 1
fi
echo "Meta XR Simulator Standalone OpenXR profile configured (log: $log)."
