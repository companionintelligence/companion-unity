#!/usr/bin/env bash
# The local gate: EditMode tests, the tests of tools/check-isolation.py (tools/test_check_isolation.py) and the check of
# the start-up code in the sources (tools/test_start_up_assemblies.py), which need no build, the iPhone's PlayMode tests,
# one target's build, a check that the tests and the build left the tracked settings as they were, and
# tools/check-isolation.py on that build (only its own product's plug-ins and permissions).
#   tools/gate.sh                      # tests, then scan on quest3
#   GATE_PRODUCT=compass GATE_DEVICE=android tools/gate.sh
#   GATE_DEVICE=ios tools/gate.sh      # the iOS Xcode project: no Compass plug-in or location text in Scan
#   GATE_BUILD=0 tools/gate.sh         # tests only
#   GATE_PLAYMODE=all tools/gate.sh    # every PlayMode test, not only the iPhone category
#   GATE_PLAYMODE=0 tools/gate.sh      # no PlayMode tests
# The build is for tests: Android's debug key signs it.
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

# Prints a run's counts and failed tests from its results; fails when there are none, or no test ran (a category that
# names no test).
summarize() {
  python3 - "$1" "$2" <<'PY'
import sys, xml.etree.ElementTree as ET
try:
    root = ET.parse(sys.argv[1]).getroot()
except Exception as e:
    print("no test results:", e); sys.exit(1)
print("%s: %s passed, %s failed, %s skipped of %s" % (sys.argv[2], root.get("passed"), root.get("failed"), root.get("skipped"), root.get("total")))
for case in root.iter("test-case"):
    if case.get("result") == "Failed":
        print("  FAILED", case.get("fullname"))
sys.exit(0 if int(root.get("total") or 0) > 0 else 1)
PY
}

echo "== EditMode tests"
rm -f "$out/editmode-results.xml"
"$unity" -batchmode -projectPath "$root" -runTests -testPlatform EditMode \
  -testResults "$out/editmode-results.xml" -logFile "$out/editmode.log"
tests=$?
if ! summarize "$out/editmode-results.xml" EditMode; then status=1; fi
if [ "$tests" -ne 0 ]; then echo "EditMode tests failed (exit $tests); see $out/editmode.log"; status=1; fi

echo "== Isolation checker tests"
if ! python3 -I -B "$root/tools/test_check_isolation.py"; then status=1; fi

echo "== Start-up code"
if ! python3 -I -B "$root/tools/test_start_up_assemblies.py"; then status=1; fi

# PlayMode: the iPhone category by default (the phone panel and dock as on an iPhone, its consent page and camera refusal,
# its camera images' conversion and encoding, a LiDAR iPhone's depth with each keyframe, the app's pauses and
# relaunches, the scans' folders kept on the phone), every test with GATE_PLAYMODE=all, another category by its name,
# none with 0.
playmode=${GATE_PLAYMODE:-iPhone}
if [ "$playmode" != "0" ]; then
  echo "== PlayMode tests ($playmode)"
  filter=()
  if [ "$playmode" != "all" ]; then filter=(-testCategory "$playmode"); fi
  rm -f "$out/playmode-results.xml"
  "$unity" -batchmode -projectPath "$root" -runTests -testPlatform PlayMode ${filter[@]+"${filter[@]}"} \
    -testResults "$out/playmode-results.xml" -logFile "$out/playmode.log"
  tests=$?
  if ! summarize "$out/playmode-results.xml" PlayMode; then status=1; fi
  if [ "$tests" -ne 0 ]; then echo "PlayMode tests failed (exit $tests); see $out/playmode.log"; status=1; fi
fi

if [ "${GATE_BUILD:-1}" != "0" ]; then
  echo "== Build $product on $device"
  if ! "$root/tools/build.sh" "$product" "$device" "$out" -debugSigning; then status=1; fi
  after=$(cd "$root" && git status --porcelain -- $tracked)
  if [ "$after" != "$before" ]; then
    echo "The tests or the build changed tracked settings:"
    echo "$after"
    status=1
  fi
  echo "== Product isolation"
  if ! python3 "$root/tools/check-isolation.py" "$out" "companion-$product-$device"; then status=1; fi
fi

[ "$status" -eq 0 ] && echo "gate: passed" || echo "gate: FAILED"
exit $status
