#!/usr/bin/env bash
# Builds every product on every device, one at a time, then writes matrix.md and matrix.json and runs
# tools/check-isolation.py on the results (exit 1 when a product carries another's plug-in or permission), and that
# script's own tests (tools/test_check_isolation.py):
#   tools/build-matrix.sh <out-dir>
# PRODUCTS and DEVICES narrow the run, e.g. DEVICES="quest3 android" tools/build-matrix.sh Builds/matrix.
# Before each build it waits until no other session's Unity, xcodebuild or Gradle job runs (WAIT_FOR_OTHERS=0 skips
# that) and until the one-minute load average is below MAX_LOAD (default 150). Extra Unity arguments: UNITY_ARGS (default
# -debugSigning: the Android packages are for tests, signed with Android's debug key).
set -uo pipefail
out=${1:?usage: $0 <out-dir>}
root=$(cd "$(dirname "$0")/.." && pwd)
mkdir -p "$out"
out=$(cd "$out" && pwd)
products=${PRODUCTS:-"scan avatar compass"}
devices=${DEVICES:-"quest3 pico4pro aura steamframe android ios macos"}
max_load=${MAX_LOAD:-150}

wait_for_load() {
  while :; do
    load=$(sysctl -n vm.loadavg | awk '{print int($2)}')
    [ "$load" -lt "$max_load" ] && return
    echo "load $load >= $max_load; waiting"
    sleep 60
  done
}

# On a shared Mac, also wait (up to WAIT_MINUTES, default 45) until no other Unity editor, xcodebuild or Gradle
# wrapper runs, the same rule other sessions' queue scripts use. WAIT_FOR_OTHERS=0 turns it off.
others_busy() {
  ps -axo pid,command | grep -E "Unity.app/Contents/MacOS/Unity |/usr/bin/xcodebuild|xcodebuild |gradlew|GradleWrapperMain" \
    | grep -v -E "grep|unity-queue|AssetImportWorker" >/dev/null
}
wait_for_others() {
  [ "${WAIT_FOR_OTHERS:-1}" = "0" ] && return
  local start=$(date +%s) limit=$(( ${WAIT_MINUTES:-45} * 60 ))
  while others_busy; do
    if [ $(( $(date +%s) - start )) -gt "$limit" ]; then echo "waited ${WAIT_MINUTES:-45} min for other jobs; starting anyway"; return; fi
    sleep 20
  done
}

for product in $products; do
  for device in $devices; do
    wait_for_others
    wait_for_load
    stem="companion-$product-$device"
    echo "== $stem ($(date '+%H:%M:%S'), load $(sysctl -n vm.loadavg | awk '{print $2}'))"
    # shellcheck disable=SC2086
    if "$root/tools/build.sh" "$product" "$device" "$out" ${UNITY_ARGS--debugSigning}; then
      case "$device" in
        ios) "$root/tools/xcode-build.sh" "$out/$stem" "$out" ;;
        macos) (cd "$out" && rm -f "$stem.app.zip" && ditto -c -k --keepParent "$stem.app" "$stem.app.zip") ;;
      esac
    fi
  done
done

python3 "$root/tools/matrix-summary.py" "$out"
status=$?
# Each product carries only its own plug-ins, purpose strings and permissions (Compass's location, the avatar's
# microphone). A build that breaks this fails the matrix run.
python3 "$root/tools/check-isolation.py" "$out" || status=1
# The checker's own tests, on made-up Xcode projects: a check that always passed would pass the line above too.
python3 -I -B "$root/tools/test_check_isolation.py" || status=1
exit $status
