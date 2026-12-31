#!/usr/bin/env bash
# Copies Companion-Scan's contract fixtures (tests/fixtures/scan-contract) into the capture package, where its tests and
# perception's read them (Tests/Fixtures~/scan-contract), and prints what changed:
#   tools/sync-scan-contract.sh <Companion-Scan checkout>
# The copy has LF line endings whatever the checkout has: Git for Windows checks Companion-Scan's files out with CRLF.
# A file the checkout no longer has is removed from the copy. Run the capture and perception tests afterwards: a
# changed field fails the test that builds that request or reads that reply (capture's ScanContractTests.cs, perception's
# ScanSidecarContractTests.cs).
set -euo pipefail

if [ $# -ne 1 ]; then
  echo "usage: $0 <Companion-Scan checkout>" >&2
  exit 2
fi
root=$(cd "$(dirname "$0")/.." && pwd)
from="$1/tests/fixtures/scan-contract"
to="$root/Packages/com.companionintelligence.capture/Tests/Fixtures~/scan-contract"
if [ ! -f "$from/README.md" ]; then
  echo "$from/README.md not found: is $1 a Companion-Scan checkout?" >&2
  exit 2
fi
from=$(cd "$from" && pwd)

version_of() {
  [ -f "$1/README.md" ] || return 0
  sed -n 's/^Contract version: //p' "$1/README.md" | head -n 1
}
before=$(version_of "$to")
mkdir -p "$to"
lf() { tr -d '\r' < "$1"; }

changed=0
for path in "$from"/*; do
  [ -f "$path" ] || continue
  name=$(basename "$path")
  if [ ! -f "$to/$name" ]; then
    echo "added    $name"
  elif ! lf "$path" | cmp -s - "$to/$name"; then
    echo "changed  $name"
    lf "$path" | diff -u "$to/$name" - | sed -n '3,$p' | sed 's/^/         /' || true
  else
    continue
  fi
  lf "$path" > "$to/$name"
  changed=$((changed + 1))
done
for path in "$to"/*; do
  [ -f "$path" ] || continue
  name=$(basename "$path")
  if [ ! -f "$from/$name" ]; then
    echo "removed  $name"
    rm "$path"
    changed=$((changed + 1))
  fi
done

after=$(version_of "$to")
if [ "$changed" -eq 0 ]; then
  echo "the copy is already the same as $from (contract version $after)"
elif [ "${before:-}" != "$after" ]; then
  echo "$changed file(s) changed; contract version ${before:-none} -> $after: update ScanServer.ContractVersion once the app follows it"
else
  echo "$changed file(s) changed; contract version $after"
fi
