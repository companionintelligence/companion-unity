#!/usr/bin/env bash
# Compiles the Xcode project Unity wrote for an iOS build into a signed .app and a development .ipa:
#   tools/xcode-build.sh <unity-xcode-project-dir> <out-dir>
# COMPANION_IOS_TEAM_ID picks the signing team. Without a team, or when signing fails, it builds unsigned
# (CODE_SIGNING_ALLOWED=NO), which proves the project compiles but cannot be installed.
set -uo pipefail
project=$1 out=$2
name=$(basename "$project")
mkdir -p "$out"
out=$(cd "$out" && pwd)
derived="$out/$name.xcode-derived"
log="$out/$name.xcodebuild.log"
team=${COMPANION_IOS_TEAM_ID:-}

build() {
  xcodebuild -project "$project/Unity-iPhone.xcodeproj" -scheme Unity-iPhone -configuration Release \
    -sdk iphoneos -destination 'generic/platform=iOS' -derivedDataPath "$derived" "$@" build >"$log" 2>&1
}

signed=no
if [ -n "$team" ] && build CODE_SIGN_STYLE=Automatic DEVELOPMENT_TEAM="$team"; then
  signed=yes
else
  [ -n "$team" ] && echo "$name: signed build failed (see $log); building unsigned"
  mv -f "$log" "$log.signed-attempt" 2>/dev/null || true
  if ! build CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO; then
    echo "$name: xcodebuild failed; see $log"
    exit 1
  fi
fi

app=$(find "$derived/Build/Products/Release-iphoneos" -maxdepth 1 -name "*.app" | head -1)
if [ -z "$app" ]; then
  echo "$name: no .app in $derived"
  exit 1
fi
staging=$(mktemp -d)
mkdir -p "$staging/Payload"
cp -R "$app" "$staging/Payload/"
ipa="$out/$name.ipa"
rm -f "$ipa"
(cd "$staging" && zip -qry "$ipa" Payload)
rm -rf "$staging"
echo "$name: $ipa (signed: $signed) $(stat -f %z "$ipa") bytes sha256 $(shasum -a 256 "$ipa" | cut -d' ' -f1)"
