#!/bin/bash
# Run once per target architecture after setting the version in release.json.
# The updater accepts only these three regular files and no links or extra data.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
"$ROOT/scripts/build-app.sh"
VERSION="$(plutil -extract version raw -o - release.json)"
ARCH="$(uname -m)"
case "$ARCH" in arm64|x86_64) ;; *) echo "Unsupported architecture" >&2; exit 1 ;; esac
lipo dist/GPTPulse.app/Contents/MacOS/GPTPulse -verify_arch "$ARCH"
mkdir -p releases
FILE="$ROOT/releases/GPTPulse-$VERSION-$ARCH.tar"
COPYFILE_DISABLE=1 /usr/bin/tar --format=ustar -cf "$FILE" -C "$ROOT/dist/GPTPulse.app/Contents" \
    Info.plist MacOS/GPTPulse _CodeSignature/CodeResources
SHA="$(shasum -a 256 "$FILE" | awk '{print $1}')"
[[ "$SHA" =~ ^[a-f0-9]{64}$ ]] || exit 1
# Keep the sibling only if its previously published digest still matches.
OTHER=arm64
if [[ "$ARCH" == arm64 ]]; then OTHER=x86_64; fi
PEER="$ROOT/releases/GPTPulse-$VERSION-$OTHER.tar"
OLD="$(plutil -extract "files.$OTHER" raw -o - release.json 2>/dev/null || true)"
TEMP="$(mktemp "$ROOT/.release.XXXXXXXX")"
trap 'rm -f "$TEMP"' EXIT
plutil -convert xml1 -o "$TEMP" release.json
if [[ ! -f "$PEER" ]] || [[ "$(shasum -a 256 "$PEER" | awk '{print $1}')" != "$OLD" ]]; then
    plutil -remove "files.$OTHER" "$TEMP" 2>/dev/null || true
fi
plutil -remove "files.$ARCH" "$TEMP" 2>/dev/null || true
plutil -insert "files.$ARCH" -string "$SHA" "$TEMP"
plutil -convert json "$TEMP"
chmod 644 "$TEMP"
mv -f "$TEMP" release.json
echo "Packaged $FILE"
echo "Publish release.json and its matching archives together."
