#!/bin/bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
"$ROOT/scripts/build-app.sh"
TARGET="$HOME/Applications/GPT Pulse.app"
LAUNCH="$HOME/Library/LaunchAgents/com.gptpulse.app.plist"
mkdir -p "$HOME/Applications" "$(dirname "$LAUNCH")"

# Prepare both files before touching a running copy.
STAGE="$(mktemp -d "$HOME/Applications/.gptpulse.XXXXXXXX")"
trap 'rm -rf "$STAGE"' EXIT
ditto "$ROOT/dist/GPTPulse.app" "$STAGE/new.app"
test -x "$STAGE/new.app/Contents/MacOS/GPTPulse"
cat > "$STAGE/agent.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>Label</key><string>com.gptpulse.app</string>
<key>ProgramArguments</key><array><string></string><string>--follow</string></array>
<key>RunAtLoad</key><true/>
</dict></plist>
PLIST
plutil -replace ProgramArguments.0 -string "$TARGET/Contents/MacOS/GPTPulse" "$STAGE/agent.plist"
plutil -lint "$STAGE/agent.plist"

launchctl bootout "gui/$(id -u)/com.gptpulse.app" 2>/dev/null || true
# A manual launch after Quit may no longer be owned by the login agent.
# Match the installed executable, not a process with a similar command line.
while read -r pid; do
    if [[ "$(ps -ww -p "$pid" -o comm= || true)" == "$TARGET/Contents/MacOS/GPTPulse" ]]; then
        kill -TERM "$pid" 2>/dev/null || true
        for _ in {1..25}; do
            if ! kill -0 "$pid" 2>/dev/null; then break; fi
            sleep 0.1
        done
    fi
done < <(pgrep -u "$(id -u)" -x GPTPulse || true)

# Keep the previous pair until launchd accepts the replacement.
rollback() {
    trap - EXIT
    if [[ ! -e "$STAGE/new.app" && -e "$TARGET" ]]; then
        mv "$TARGET" "$STAGE/rejected.app"
    fi
    if [[ -e "$STAGE/previous.app" || -L "$STAGE/previous.app" ]]; then
        mv "$STAGE/previous.app" "$TARGET"
    fi
    if [[ -f "$STAGE/previous.plist" ]]; then
        mv -f "$STAGE/previous.plist" "$LAUNCH"
    elif [[ ! -f "$STAGE/agent.plist" ]]; then
        rm -f "$LAUNCH"
    fi
    if [[ -f "$LAUNCH" ]]; then launchctl bootstrap "gui/$(id -u)" "$LAUNCH" || true; fi
    rm -rf "$STAGE"
}
trap rollback EXIT
if [[ -e "$TARGET" || -L "$TARGET" ]]; then mv "$TARGET" "$STAGE/previous.app"; fi
if [[ -f "$LAUNCH" ]]; then mv "$LAUNCH" "$STAGE/previous.plist"; fi
mv "$STAGE/new.app" "$TARGET"
mv "$STAGE/agent.plist" "$LAUNCH"
launchctl bootstrap "gui/$(id -u)" "$LAUNCH"
trap 'rm -rf "$STAGE"' EXIT
echo "Installed $TARGET"

