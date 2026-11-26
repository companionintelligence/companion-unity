#!/usr/bin/env bash
# Builds every product on every device, one at a time, then writes matrix.md and matrix.json:
#   tools/build-matrix.sh <out-dir>
# PRODUCTS and DEVICES narrow the run, e.g. DEVICES="quest3 android" tools/build-matrix.sh Builds/matrix.
# MAX_LOAD (default 150): wait before each build until the one-minute load average is below it.
set -uo pipefail
out=${1:?usage: $0 <out-dir>}
root=$(cd "$(dirname "$0")/.." && pwd)
mkdir -p "$out"
out=$(cd "$out" && pwd)
products=${PRODUCTS:-"scan avatar compass"}
devices=${DEVICES:-"quest3 pico4pro aura android ios macos"}
max_load=${MAX_LOAD:-150}

wait_for_load() {
  while :; do
    load=$(sysctl -n vm.loadavg | awk '{print int($2)}')
    [ "$load" -lt "$max_load" ] && return
    echo "load $load >= $max_load; waiting"
    sleep 60
  done
}

for product in $products; do
  for device in $devices; do
    wait_for_load
    stem="companion-$product-$device"
    echo "== $stem ($(date '+%H:%M:%S'), load $(sysctl -n vm.loadavg | awk '{print $2}'))"
    if "$root/tools/build.sh" "$product" "$device" "$out"; then
      case "$device" in
        ios) "$root/tools/xcode-build.sh" "$out/$stem" "$out" ;;
        macos) (cd "$out" && rm -f "$stem.app.zip" && ditto -c -k --keepParent "$stem.app" "$stem.app.zip") ;;
      esac
    fi
  done
done

python3 "$root/tools/matrix-summary.py" "$out"
