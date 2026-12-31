#!/usr/bin/env bash
# Builds one product for one device: tools/build.sh <scan|avatar|compass> <quest3|pico4pro|aura|steamframe|android|ios|macos> <out-dir> [extra Unity args]
# Runs Companion.Build.CLI.Build, and runs it again when the first run changed the package set (exit code 3).
# A release for Android needs its key in the environment and -versionName 1.2.3 -versionCode 45 here, and takes -appBundle
# for Google Play; a test build takes -debugSigning or -development instead (Assets/Build/README.md, "A release").
# UNITY overrides the editor (default: the version in ProjectSettings/ProjectVersion.txt under /Applications/Unity/Hub/Editor).
set -euo pipefail

if [ $# -lt 3 ]; then
  echo "usage: $0 <product> <device> <out-dir> [extra Unity args]" >&2
  exit 2
fi
product=$1 device=$2 out=$3; shift 3
root=$(cd "$(dirname "$0")/.." && pwd)
version=$(sed -n 's/^m_EditorVersion: //p' "$root/ProjectSettings/ProjectVersion.txt")
unity=${UNITY:-/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity}
case "$device" in
  ios) target=iOS ;;
  macos) target=StandaloneOSX ;;
  quest3|pico4pro|aura|steamframe|android) target=Android ;;
  *) echo "unknown device: $device" >&2; exit 2 ;;
esac
mkdir -p "$out"
out=$(cd "$out" && pwd)

for attempt in 1 2; do
  log="$out/companion-$product-$device.unity-$attempt.log"
  set +e
  "$unity" -batchmode -quit -projectPath "$root" -buildTarget "$target" \
    -executeMethod Companion.Build.CLI.Build -product "$product" -device "$device" -out "$out" \
    -logFile "$log" "$@"
  code=$?
  set -e
  if [ "$code" -ne 3 ]; then
    # A run that failed before the builder could clean up (a vendor SDK that does not compile stops Unity before
    # any of our code runs) would leave that SDK in the manifest and break every later build: put it back.
    backup="$root/Library/CompanionBuild/packages"
    if [ "$code" -ne 0 ] && [ -f "$backup/manifest.json" ]; then
      cp "$backup/manifest.json" "$root/Packages/manifest.json"
      [ -f "$backup/packages-lock.json" ] && cp "$backup/packages-lock.json" "$root/Packages/packages-lock.json"
      # Files the vendor SDK wrote into the project since the inventory (VendorPackages.Prepare) go too.
      if [ -f "$backup/inventory.txt" ]; then
        (
          cd "$root"
          LC_ALL=C sort "$backup/inventory.txt" > "$backup/before.txt"
          { find Assets ProjectSettings -type f; find Assets ProjectSettings -mindepth 1 -type d | sed 's|$|/|'; } \
            | LC_ALL=C sort > "$backup/now.txt"
          LC_ALL=C comm -13 "$backup/before.txt" "$backup/now.txt" | grep -v '/$' | while IFS= read -r f; do rm -f "$f"; done
          LC_ALL=C comm -13 "$backup/before.txt" "$backup/now.txt" | grep '/$' | awk '{ print length, $0 }' | sort -rn \
            | cut -d' ' -f2- | while IFS= read -r d; do rmdir "${d%/}" 2>/dev/null || true; done
        )
      fi
      rm -rf "$backup"
      echo "companion-$product-$device: restored Packages/manifest.json and removed the vendor SDK's files after the failed run"
    fi
    if [ "$code" -ne 0 ] && [ -f "$log" ]; then
      # What the builder said, such as why it refused a release: its own lines start with its name. Unity's command line,
      # which holds an access token, is never printed.
      grep '^\[Companion\.Build\] ' "$log" | grep -viE 'token|hubSessionId' | tail -n 5 | sed 's/^/  /' || true
    fi
    echo "companion-$product-$device: exit $code (log: $log)"
    exit "$code"
  fi
  echo "companion-$product-$device: package set changed for $device; running again"
done
echo "companion-$product-$device: the package set changed twice; see $out" >&2
exit 1
