#!/usr/bin/env bash
# The local gate: EditMode tests, the tests of tools/check-isolation.py (tools/test_check_isolation.py, which need no
# build), one target's build, a check that the build left the tracked settings as they were, and
# tools/check-isolation.py on that build (only its own product's plug-ins and permissions). It runs no PlayMode tests:
# each Tests/PlayMode assembly (Companion.Capture.Tests.PlayMode, Companion.Apps.Scan.Tests.PlayMode and the core's,
# Avatar's and Compass's) is run by hand for now, with the command in the capture package's README, Running the tests.
#   tools/gate.sh                      # tests, then scan on quest3
#   GATE_PRODUCT=compass GATE_DEVICE=android tools/gate.sh
#   GATE_DEVICE=ios tools/gate.sh      # the iOS Xcode project: no Compass plug-in or location text in Scan
#   GATE_BUILD=0 tools/gate.sh         # tests only
# Run one heavy Unity, Gradle or Xcode job at a time on a shared machine.
set -uo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
version=$(sed -n 's/^m_EditorVersion: //p' "$root/ProjectSettings/ProjectVersion.txt")
unity=${UNITY:-/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity}
out=${GATE_OUT:-$root/Builds/gate}
product=${GATE_PRODUCT:-scan}
device=${GATE_DEVICE:-quest3}
mkdir -p "$out"
status=0

tracked="ProjectSettings Assets/XR Assets/Settings Packages/manifest.json Packages/packages-lock.json"
before=$(cd "$root" && git status --porcelain -- $tracked)

echo "== EditMode tests"
"$unity" -batchmode -projectPath "$root" -runTests -testPlatform EditMode \
  -testResults "$out/editmode-results.xml" -logFile "$out/editmode.log"
tests=$?
python3 - "$out/editmode-results.xml" <<'PY'
import sys, xml.etree.ElementTree as ET
try:
    root = ET.parse(sys.argv[1]).getroot()
except Exception as e:
    print("no test results:", e); sys.exit(0)
print("EditMode: %s passed, %s failed, %s skipped of %s" % (root.get("passed"), root.get("failed"), root.get("skipped"), root.get("total")))
for case in root.iter("test-case"):
    if case.get("result") == "Failed":
        print("  FAILED", case.get("fullname"))
PY
if [ "$tests" -ne 0 ]; then echo "EditMode tests failed (exit $tests); see $out/editmode.log"; status=1; fi

echo "== Isolation checker tests"
if ! python3 -I -B "$root/tools/test_check_isolation.py"; then status=1; fi

if [ "${GATE_BUILD:-1}" != "0" ]; then
  echo "== Build $product on $device"
  if ! "$root/tools/build.sh" "$product" "$device" "$out"; then status=1; fi
  after=$(cd "$root" && git status --porcelain -- $tracked)
  if [ "$after" != "$before" ]; then
    echo "The build changed tracked settings:"
    echo "$after"
    status=1
  fi
  echo "== Product isolation"
  if ! python3 "$root/tools/check-isolation.py" "$out" "companion-$product-$device"; then status=1; fi
fi

[ "$status" -eq 0 ] && echo "gate: passed" || echo "gate: FAILED"
exit $status
