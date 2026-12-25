#!/bin/bash
# Local validation only. Do not install an app, modify launchd, or use a live profile.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
for script in scripts/*.sh; do /bin/bash -n "$script"; done
FIXTURES="$(mktemp -d "${TMPDIR:-/tmp}/gptpulse-test.XXXXXXXX")"
trap 'rm -rf "$FIXTURES"' EXIT
CODEX_HOME="$FIXTURES" swift test
bash scripts/build-app.sh
APP="$ROOT/dist/GPTPulse.app"
test -x "$APP/Contents/MacOS/GPTPulse"
test "$(plutil -extract CFBundleIdentifier raw -o - "$APP/Contents/Info.plist")" = com.gptpulse.app
test "$(plutil -extract CFBundleShortVersionString raw -o - "$APP/Contents/Info.plist")" = "$(plutil -extract version raw -o - release.json)"
echo "Swift tests and signed app checks passed."
