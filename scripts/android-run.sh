#!/bin/bash
# One pass of the Android bots on the local emulator, every ~10 minutes (launchd checks every minute; see android-install.sh).
# Bumble, Hinge and Tinder share the one emulator, so each pass runs ONE of them, taking turns.
#
# Config (KEY=value lines, all optional files):
#   ~/.config/magic-match/bumble.env   BUMBLE_* filters, BUMBLE_SCHEDULE_ENABLED
#   ~/.config/magic-match/hinge.env    HINGE_* filters (unset ones fall back to BUMBLE_*), HINGE_SCHEDULE_ENABLED
#   ~/.config/magic-match/tinder.env   TINDER_* filters (unset ones fall back to BUMBLE_*), TINDER_SCHEDULE_ENABLED.
#                                      Local only: the GitHub Actions Tinder bot keeps its own variables.
# Emulator-wide (in either file): ANDROID_ACTIVE_HOURS (e.g. 8-1), ANDROID_TIMEZONE, ANDROID_LOCATION=lat,lon for the
# emulator's GPS, ANDROID_MIN_GAP_MINUTES (9) between pass starts, ANDROID_PASS_MINUTES (9) per pass. The older BUMBLE_ACTIVE_HOURS / BUMBLE_TIMEZONE / BUMBLE_LOCATION names still work.
# Outside the active hours it does nothing (and stops the emulator it started, to save battery).
set -uo pipefail

REPO="$(cd "$(dirname "$0")/.." && pwd)"
CONFIG_DIR="${MAGIC_MATCH_CONFIG_DIR:-$HOME/.config/magic-match}"
for f in "$CONFIG_DIR/bumble.env" "$CONFIG_DIR/hinge.env" "$CONFIG_DIR/tinder.env"; do
  if [ -f "$f" ]; then set -a; . "$f"; set +a; fi
done
ACTIVE_HOURS="${ANDROID_ACTIVE_HOURS:-${BUMBLE_ACTIVE_HOURS:-}}"
TIMEZONE="${ANDROID_TIMEZONE:-${BUMBLE_TIMEZONE:-America/New_York}}"
LOCATION="${ANDROID_LOCATION:-${BUMBLE_LOCATION:-}}"

export ANDROID_HOME="${ANDROID_HOME:-/opt/homebrew/share/android-commandlinetools}"
ADB="$ANDROID_HOME/platform-tools/adb"
EMULATOR="$ANDROID_HOME/emulator/emulator"
AVD="${ANDROID_AVD:-${BUMBLE_AVD:-bumble}}"
LOG_DIR="${ANDROID_LOG_DIR:-${BUMBLE_LOG_DIR:-$HOME/Library/Logs/magic-match}}"
STARTED_MARK="$LOG_DIR/.emulator-started-by-android-run"
LAST_APP="$LOG_DIR/.android-last-app"
mkdir -p "$LOG_DIR"
export BUMBLE_ADB="$ADB" BUMBLE_SCREENSHOT_DIR="${BUMBLE_SCREENSHOT_DIR:-$LOG_DIR}"
export HINGE_ADB="$ADB" HINGE_SCREENSHOT_DIR="${HINGE_SCREENSHOT_DIR:-$LOG_DIR}"
export TINDER_ADB="$ADB" TINDER_SCREENSHOT_DIR="${TINDER_SCREENSHOT_DIR:-$LOG_DIR}"

# launchd wakes this every minute; a pass starts only once ANDROID_MIN_GAP_MINUTES have passed since the last
# one started. (A plain 10-minute launchd interval would drop every tick that lands while a pass is still running.)
# Each app stops by itself after ANDROID_PASS_MINUTES (default 9), so the next one's turn starts on time.
GAP_MINUTES="${ANDROID_MIN_GAP_MINUTES:-9}"
LAST_START="$LOG_DIR/.android-last-start"
NOW=$(date +%s)
if [ -f "$LAST_START" ] && [ $((NOW - $(cat "$LAST_START"))) -lt $((GAP_MINUTES * 60)) ]; then
  exit 0
fi

echo "=== $(date '+%Y-%m-%d %H:%M:%S %Z') ==="

APPS=()
[ "${BUMBLE_SCHEDULE_ENABLED:-false}" = "true" ] && APPS+=(bumble)
[ "${HINGE_SCHEDULE_ENABLED:-false}" = "true" ] && APPS+=(hinge)
[ "${TINDER_SCHEDULE_ENABLED:-false}" = "true" ] && APPS+=(tinder)
if [ ${#APPS[@]} -eq 0 ]; then
  echo "None of BUMBLE_SCHEDULE_ENABLED, HINGE_SCHEDULE_ENABLED, TINDER_SCHEDULE_ENABLED is 'true': skipping."; exit 0
fi

in_window() {  # true when the current hour is inside ACTIVE_HOURS (e.g. 8-1, wraps midnight), or none is set
  [ -z "$ACTIVE_HOURS" ] && return 0
  local from=$((10#${ACTIVE_HOURS%-*})) to=$((10#${ACTIVE_HOURS#*-})) h
  h=$((10#$(TZ="$TIMEZONE" date +%H)))
  if [ "$from" -le "$to" ]; then [ "$h" -ge "$from" ] && [ "$h" -lt "$to" ]
  else [ "$h" -ge "$from" ] || [ "$h" -lt "$to" ]; fi
}

# One run at a time: a pass can take most of the 10 minutes, and two would fight over the same screen.
LOCK="$LOG_DIR/.android-run.pid"
if [ -f "$LOCK" ] && kill -0 "$(cat "$LOCK")" 2>/dev/null; then
  echo "Another run is in progress (pid $(cat "$LOCK")): skipping."; exit 0
fi
echo $$ >"$LOCK"
trap 'rm -f "$LOCK"' EXIT
echo "$NOW" >"$LAST_START"

if ! in_window; then
  echo "Outside the active hours ($ACTIVE_HOURS): idle."
  if [ -f "$STARTED_MARK" ] && "$ADB" get-state >/dev/null 2>&1; then
    echo "Stopping the emulator this script started."; "$ADB" emu kill >/dev/null 2>&1; rm -f "$STARTED_MARK"
  fi
  exit 0
fi

# Take turns: the enabled app after the one that ran last.
APP="${APPS[0]}"
LAST="$(cat "$LAST_APP" 2>/dev/null || true)"
for i in "${!APPS[@]}"; do
  if [ "${APPS[$i]}" = "$LAST" ]; then APP="${APPS[$(((i + 1) % ${#APPS[@]}))]}"; fi
done
echo "$APP" >"$LAST_APP"
APP_LOG="$LOG_DIR/$APP.log"
echo "Running $APP (log: $APP_LOG)."
echo "=== $(date '+%Y-%m-%d %H:%M:%S %Z') ===" >>"$APP_LOG"

# Emulator: reuse a running one (e.g. the window you opened), otherwise start one without a window.
if ! "$ADB" get-state >/dev/null 2>&1; then
  echo "Starting the emulator ($AVD, no window)..."
  # In a process group of its own (set -m): when a pass ends, launchd kills whatever is left in the job's group.
  set -m
  nohup "$EMULATOR" -avd "$AVD" -no-window -no-snapshot-save -no-boot-anim -no-audio >"$LOG_DIR/emulator.log" 2>&1 </dev/null &
  set +m
  touch "$STARTED_MARK"
  "$ADB" wait-for-device
  for _ in $(seq 1 90); do
    [ "$("$ADB" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = "1" ] && break
    sleep 2
  done
  sleep 45  # right after a boot the system is still busy, and opening an app then ends in "isn't responding" boxes
fi
"$ADB" shell "svc power stayon true; input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard" >/dev/null 2>&1

# GPS: a fresh emulator sits in Mountain View, California, and the apps move the account there. Pin it every run.
if [ -z "$LOCATION" ]; then
  echo "ANDROID_LOCATION is not set (lat,lon, e.g. 25.7617,-80.1918): not running, or the apps would use the emulator's default California location." | tee -a "$APP_LOG"
  exit 1
fi
"$ADB" emu geo fix "${LOCATION#*,}" "${LOCATION%,*}" >/dev/null || { echo "Could not set the emulator location." | tee -a "$APP_LOG"; exit 1; }

# Build once, and again whenever the sources changed (e.g. after a git pull).
case "$APP" in bumble) PROJECT=MagicMatch.Bumble ;; hinge) PROJECT=MagicMatch.Hinge ;; tinder) PROJECT=MagicMatch.TinderApp ;; esac
DLL="$REPO/$PROJECT/bin/Release/net10.0/$PROJECT.dll"
if [ ! -f "$DLL" ] || [ -n "$(find "$REPO/$PROJECT" "$REPO/MagicMatch.Core" "$REPO/MagicMatch.Android" -name '*.cs' -newer "$DLL" -print -quit)" ]; then
  echo "Building $PROJECT..."
  dotnet build "$REPO/$PROJECT/$PROJECT.csproj" -c Release -v q -nologo >>"$APP_LOG" 2>&1 || { echo "Build failed (see $APP_LOG)."; exit 1; }
fi

dotnet "$DLL" >>"$APP_LOG" 2>&1
