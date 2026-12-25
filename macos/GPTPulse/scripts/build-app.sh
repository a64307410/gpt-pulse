#!/bin/bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
VERSION="$(plutil -extract version raw -o - release.json)"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Invalid release.json version" >&2; exit 1; }
swift build -c release
BIN="$(swift build -c release --show-bin-path)"
APP="$ROOT/dist/GPTPulse.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN/GPTPulse" "$APP/Contents/MacOS/GPTPulse"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleName</key><string>GPT Pulse</string>
<key>CFBundleDisplayName</key><string>GPT Pulse</string>
<key>CFBundleIdentifier</key><string>com.gptpulse.app</string>
<key>CFBundleExecutable</key><string>GPTPulse</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$VERSION</string>
<key>CFBundleVersion</key><string>$VERSION</string>
<key>LSMinimumSystemVersion</key><string>13.0</string>
<key>LSUIElement</key><true/>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
plutil -lint "$APP/Contents/Info.plist"
if [[ -n "${GPTPULSE_SIGN_IDENTITY:-}" ]]; then
    codesign --force --options runtime --timestamp --sign "$GPTPULSE_SIGN_IDENTITY" "$APP"
else
    codesign --force --sign - "$APP"
fi
codesign --verify --strict --all-architectures "$APP"
echo "Built $APP ($VERSION)"

