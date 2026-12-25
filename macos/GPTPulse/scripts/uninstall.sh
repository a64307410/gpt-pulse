#!/bin/bash
set -euo pipefail
TARGET="$HOME/Applications/GPT Pulse.app"
LAUNCH="$HOME/Library/LaunchAgents/com.gptpulse.app.plist"
launchctl bootout "gui/$(id -u)/com.gptpulse.app" 2>/dev/null || true
# A manual launch after Quit may no longer be owned by the login agent.
# Match the installed executable, not a process with a similar command line.
while read -r pid; do
    if [[ "$(ps -ww -p "$pid" -o comm= || true)" == "$TARGET/Contents/MacOS/GPTPulse" ]]; then
        kill -TERM "$pid" 2>/dev/null || true
    fi
done < <(pgrep -u "$(id -u)" -x GPTPulse || true)
rm -f "$LAUNCH"
rm -rf "$TARGET"
echo "Uninstalled GPT Pulse"
