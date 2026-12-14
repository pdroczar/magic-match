#!/bin/bash
# Installs (or with --uninstall removes) the launchd job that runs scripts/bumble-run.sh every 20 minutes.
# Also creates ~/.config/magic-match/bumble.env with the default filters if it does not exist yet.
set -euo pipefail

LABEL="com.magic-match.bumble"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
REPO="$(cd "$(dirname "$0")/.." && pwd)"
CONFIG="$HOME/.config/magic-match/bumble.env"
LOG_DIR="$HOME/Library/Logs/magic-match"
INTERVAL="${BUMBLE_INTERVAL_SECONDS:-1200}"

launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true

if [ "${1:-}" = "--uninstall" ]; then
  rm -f "$PLIST"; echo "Removed $LABEL."; exit 0
fi

mkdir -p "$(dirname "$CONFIG")" "$LOG_DIR" "$(dirname "$PLIST")"
if [ ! -f "$CONFIG" ]; then
  cat >"$CONFIG" <<'EOF'
# Magic Match: Bumble on the local Android emulator (read by scripts/bumble-run.sh)
BUMBLE_SCHEDULE_ENABLED=true
BUMBLE_ACTIVE_HOURS=8-1
BUMBLE_TIMEZONE=America/New_York
BUMBLE_LOCATION=25.7617,-80.1918
BUMBLE_MIN_AGE=18
BUMBLE_MAX_AGE=60
BUMBLE_MIN_PHOTOS=3
BUMBLE_MIN_NAME_LENGTH=0
BUMBLE_BIO_EXCLUDE_KEYWORDS="trans;onlyfans"
BUMBLE_MAX_PROFILES_PER_EXECUTION=20
BUMBLE_MAX_LIKES_PER_EXECUTION=0
EOF
  echo "Wrote $CONFIG"
fi

dotnet build "$REPO/MagicMatch.Bumble/MagicMatch.Bumble.csproj" -c Release -v q -nologo

cat >"$PLIST" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$LABEL</string>
  <key>ProgramArguments</key><array><string>/bin/bash</string><string>$REPO/scripts/bumble-run.sh</string></array>
  <key>StartInterval</key><integer>$INTERVAL</integer>
  <key>RunAtLoad</key><false/>
  <key>StandardOutPath</key><string>$LOG_DIR/bumble.log</string>
  <key>StandardErrorPath</key><string>$LOG_DIR/bumble.log</string>
  <key>EnvironmentVariables</key>
  <dict>
    <key>PATH</key><string>/opt/homebrew/bin:/usr/local/share/dotnet:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin</string>
    <key>DOTNET_CLI_TELEMETRY_OPTOUT</key><string>1</string>
  </dict>
</dict>
</plist>
EOF

launchctl bootstrap "gui/$(id -u)" "$PLIST"
echo "Installed $LABEL: every $((INTERVAL / 60)) min. Log: $LOG_DIR/bumble.log"
