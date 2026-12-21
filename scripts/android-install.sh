#!/bin/bash
# Installs (or with --uninstall removes) the launchd job that checks every minute whether a pass of
# scripts/android-run.sh is due (one every ANDROID_MIN_GAP_MINUTES, default 9, so about every 10 minutes):
# Bumble, Hinge and Tinder take turns on the one emulator. Also creates ~/.config/magic-match/bumble.env and hinge.env with
# the default filters if they do not exist yet, and removes the older Bumble-only job.
set -euo pipefail

LABEL="com.magic-match.android"
OLD_LABEL="com.magic-match.bumble"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
REPO="$(cd "$(dirname "$0")/.." && pwd)"
CONFIG_DIR="$HOME/.config/magic-match"
LOG_DIR="$HOME/Library/Logs/magic-match"
INTERVAL="${ANDROID_INTERVAL_SECONDS:-60}"

launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
launchctl bootout "gui/$(id -u)/$OLD_LABEL" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/$OLD_LABEL.plist"

if [ "${1:-}" = "--uninstall" ]; then
  rm -f "$PLIST"; echo "Removed $LABEL."; exit 0
fi

mkdir -p "$CONFIG_DIR" "$LOG_DIR" "$(dirname "$PLIST")"
if [ ! -f "$CONFIG_DIR/bumble.env" ]; then
  cat >"$CONFIG_DIR/bumble.env" <<'EOF'
# Magic Match: Bumble on the local Android emulator (read by scripts/android-run.sh)
BUMBLE_SCHEDULE_ENABLED=true
BUMBLE_MIN_AGE=18
BUMBLE_MAX_AGE=60
BUMBLE_MIN_PHOTOS=3
BUMBLE_MIN_NAME_LENGTH=0
BUMBLE_BIO_EXCLUDE_KEYWORDS="trans;onlyfans"
BUMBLE_MAX_PROFILES_PER_EXECUTION=20
BUMBLE_MAX_LIKES_PER_EXECUTION=0
# Emulator-wide, for every app on it:
ANDROID_ACTIVE_HOURS=8-1
ANDROID_TIMEZONE=America/New_York
ANDROID_LOCATION=25.7617,-80.1918
EOF
  echo "Wrote $CONFIG_DIR/bumble.env"
fi
if [ ! -f "$CONFIG_DIR/hinge.env" ]; then
  cat >"$CONFIG_DIR/hinge.env" <<'EOF'
# Magic Match: Hinge on the local Android emulator (read by scripts/android-run.sh). Unset HINGE_* filters use BUMBLE_*.
HINGE_SCHEDULE_ENABLED=true
HINGE_MAX_PROFILES_PER_EXECUTION=30
HINGE_MAX_LIKES_PER_EXECUTION=0
EOF
  echo "Wrote $CONFIG_DIR/hinge.env"
fi

dotnet build "$REPO/MagicMatch.Bumble/MagicMatch.Bumble.csproj" -c Release -v q -nologo
dotnet build "$REPO/MagicMatch.Hinge/MagicMatch.Hinge.csproj" -c Release -v q -nologo

cat >"$PLIST" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$LABEL</string>
  <key>ProgramArguments</key><array><string>/bin/bash</string><string>$REPO/scripts/android-run.sh</string></array>
  <key>StartInterval</key><integer>$INTERVAL</integer>
  <key>RunAtLoad</key><false/>
  <key>StandardOutPath</key><string>$LOG_DIR/android.log</string>
  <key>StandardErrorPath</key><string>$LOG_DIR/android.log</string>
  <key>EnvironmentVariables</key>
  <dict>
    <key>PATH</key><string>/opt/homebrew/bin:/usr/local/share/dotnet:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin</string>
    <key>DOTNET_CLI_TELEMETRY_OPTOUT</key><string>1</string>
  </dict>
</dict>
</plist>
EOF

launchctl bootstrap "gui/$(id -u)" "$PLIST"
echo "Installed $LABEL: checks every ${INTERVAL} s, a pass about every 10 min, Bumble, Hinge and Tinder taking turns. Logs: $LOG_DIR/{bumble,hinge,tinder,android}.log"
