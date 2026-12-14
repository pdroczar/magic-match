#!/bin/bash
# One Bumble pass on the local Android emulator. launchd runs this every 20 minutes (see bumble-install.sh).
#
# Config: ~/.config/magic-match/bumble.env (KEY=value lines; BUMBLE_* filters, schedule switch, active hours,
# BUMBLE_LOCATION=lat,lon for the emulator's GPS).
# Outside BUMBLE_ACTIVE_HOURS it does nothing (and stops the emulator it started, to save battery).
set -uo pipefail

REPO="$(cd "$(dirname "$0")/.." && pwd)"
CONFIG="${MAGIC_MATCH_BUMBLE_ENV:-$HOME/.config/magic-match/bumble.env}"
if [ -f "$CONFIG" ]; then set -a; . "$CONFIG"; set +a; fi

export ANDROID_HOME="${ANDROID_HOME:-/opt/homebrew/share/android-commandlinetools}"
ADB="$ANDROID_HOME/platform-tools/adb"
EMULATOR="$ANDROID_HOME/emulator/emulator"
AVD="${BUMBLE_AVD:-bumble}"
LOG_DIR="${BUMBLE_LOG_DIR:-$HOME/Library/Logs/magic-match}"
STARTED_MARK="$LOG_DIR/.emulator-started-by-bumble-run"
mkdir -p "$LOG_DIR"
export BUMBLE_ADB="$ADB" BUMBLE_SCREENSHOT_DIR="${BUMBLE_SCREENSHOT_DIR:-$LOG_DIR}"

echo "=== $(date '+%Y-%m-%d %H:%M:%S %Z') ==="

if [ "${BUMBLE_SCHEDULE_ENABLED:-false}" != "true" ]; then
  echo "BUMBLE_SCHEDULE_ENABLED is not 'true': skipping."; exit 0
fi

in_window() {  # true when the current hour is inside BUMBLE_ACTIVE_HOURS (e.g. 8-1, wraps midnight), or none is set
  local hours="${BUMBLE_ACTIVE_HOURS:-}"; [ -z "$hours" ] && return 0
  local tz="${BUMBLE_TIMEZONE:-America/New_York}"
  local from=$((10#${hours%-*})) to=$((10#${hours#*-})) h
  h=$((10#$(TZ="$tz" date +%H)))
  if [ "$from" -le "$to" ]; then [ "$h" -ge "$from" ] && [ "$h" -lt "$to" ]
  else [ "$h" -ge "$from" ] || [ "$h" -lt "$to" ]; fi
}

# One run at a time: a pass can take most of the 20 minutes, and two would fight over the same screen.
LOCK="$LOG_DIR/.bumble-run.pid"
if [ -f "$LOCK" ] && kill -0 "$(cat "$LOCK")" 2>/dev/null; then
  echo "Another run is in progress (pid $(cat "$LOCK")): skipping."; exit 0
fi
echo $$ >"$LOCK"
trap 'rm -f "$LOCK"' EXIT

if ! in_window; then
  echo "Outside BUMBLE_ACTIVE_HOURS (${BUMBLE_ACTIVE_HOURS}): idle."
  if [ -f "$STARTED_MARK" ] && "$ADB" get-state >/dev/null 2>&1; then
    echo "Stopping the emulator this script started."; "$ADB" emu kill >/dev/null 2>&1; rm -f "$STARTED_MARK"
  fi
  exit 0
fi

# Emulator: reuse a running one (e.g. the window you opened), otherwise start one without a window.
if ! "$ADB" get-state >/dev/null 2>&1; then
  echo "Starting the emulator ($AVD, no window)..."
  nohup "$EMULATOR" -avd "$AVD" -no-window -no-snapshot-save -no-boot-anim -no-audio >"$LOG_DIR/emulator.log" 2>&1 &
  touch "$STARTED_MARK"
  "$ADB" wait-for-device
  for _ in $(seq 1 90); do
    [ "$("$ADB" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = "1" ] && break
    sleep 2
  done
  sleep 10
fi
"$ADB" shell "svc power stayon true; input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard" >/dev/null 2>&1

# GPS: a fresh emulator sits in Mountain View, California, and Bumble moves the account there. Pin it every run.
if [ -z "${BUMBLE_LOCATION:-}" ]; then
  echo "BUMBLE_LOCATION is not set (lat,lon, e.g. 25.7617,-80.1918): not running, or Bumble would use the emulator's default California location."
  exit 1
fi
"$ADB" emu geo fix "${BUMBLE_LOCATION#*,}" "${BUMBLE_LOCATION%,*}" >/dev/null || { echo "Could not set the emulator location."; exit 1; }

# Build once, and again whenever the sources changed (e.g. after a git pull).
DLL="$REPO/MagicMatch.Bumble/bin/Release/net10.0/MagicMatch.Bumble.dll"
if [ ! -f "$DLL" ] || [ -n "$(find "$REPO/MagicMatch.Bumble" "$REPO/MagicMatch.Core" -name '*.cs' -newer "$DLL" -print -quit)" ]; then
  echo "Building..."
  dotnet build "$REPO/MagicMatch.Bumble/MagicMatch.Bumble.csproj" -c Release -v q -nologo || exit 1
fi

dotnet "$DLL"
