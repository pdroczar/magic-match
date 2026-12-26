# magic-match

Dating bots for your own accounts, one per app, sharing the same filters:

| Bot | Project | Workflow | How it talks to the app |
| --- | --- | --- | --- |
| Tinder | `MagicMatch.Tinder` | `build.yml` | Web API with your token |
| Bumble | `MagicMatch.Bumble` | local (launchd) | Drives the Android app on an emulator on your Mac |
| Hinge | `MagicMatch.Hinge` | local (launchd) | Drives the Android app on the same emulator, taking turns with Bumble |
| Tinder (app) | `MagicMatch.TinderApp` | local (launchd) | Drives the Tinder Android app on the same emulator: no token to renew |

## Tinder

The Tinder bot, each run:

1. Likes back people who already liked you ("Likes You", needs Gold): every like there is a match.
2. Fetches recommendations (`GET /v2/recs/core`) and likes or passes each profile against your filters.
3. Greets new matches that have no messages yet (`GET /v2/matches?message=0`, `POST /user/matches/{id}`).

It runs on GitHub Actions (`ENVIRONMENT=production`, one pass per run) or locally in a loop.
Triggers, around the clock, all only while the variable `TINDER_SCHEDULE_ENABLED` is `true`:
- chain: every successful run dispatches the next one, `BOT_MIN_GAP_MINUTES + 1` minutes after it started (a failed run breaks the chain on purpose);
- fallback: GitHub cron every 5 minutes, which skips itself if any run started in the last `BOT_MIN_GAP_MINUTES` minutes (default 4; `9` gives a run every ~10 minutes), so the volume never doubles. It also restarts the chain after a failure and each morning;
- active hours (optional): `BOT_ACTIVE_HOURS` such as `8-1` (08:00 to 01:00) in `BOT_TIMEZONE` (default `America/New_York`). Outside it runs don't swipe, but the chain keeps ticking idle so it is alive when the window opens (GitHub cron fires too rarely to restart it).

> Automated swiping is against Tinder's Terms of Use and can get the account banned. Keep the delays human-like, cap likes per run, and stop if Tinder shows a challenge.

## API shapes (Dec 2026)

Based on the current web client, as documented in [bahriy-dev/tinder-api-docs](https://github.com/bahriy-dev/tinder-api-docs):

| Action | Request |
| --- | --- |
| Likes You (Gold) | `GET /v2/fast-match?count=100&page_token=…` (shape not publicly documented; skipped if unavailable) |
| Recommendations | `GET /v2/recs/core?locale=pt` |
| Like | `POST /like/{id}` with `{"s_number", "liked_content_id", "liked_content_type": "photo"}` → `match`, `likes_remaining` |
| Pass | `GET /pass/{id}?s_number=…` (falls back to the older `POST` on 404/405) |
| New matches | `GET /v2/matches?message=0&count=60` |
| Message | `POST /user/matches/{matchId}` with `{"message": "…"}` |

Error handling:

| Status | Behavior |
| --- | --- |
| `401` | Stops at once: the token expired or was rotated. Get a new one (below). |
| `403` | Stops at once: CAPTCHA, flagged traffic or premium feature. Open tinder.com and check. |
| `429`, `5xx` | Retries up to 3 times (2 s, 4 s, 8 s, or `Retry-After`). |
| Out of likes | Stops swiping for the run (`likes_remaining: 0` / `rate_limited_until`). |
| Empty deck | Stops requesting recommendations for the run. |

## Getting the token

1. Sign in at [tinder.com](https://tinder.com).
2. DevTools → **Application → Local Storage → https://tinder.com**.
3. Copy `TinderWeb/APIToken` → secret `TINDER_AUTH_TOKEN`, and `TinderWeb/uuid` → secret `TINDER_PERSISTENT_DEVICE_ID`.

The web token is short-lived, and the tinder.com tab refreshes (rotates) it in the background. If you keep that tab open after copying, the copied token can stop working within minutes and the bot gets `401`. Copy it, then close the tab.

When a run gets `401`, the workflow opens an issue labelled `tinder-token`, assigned to the repo owner (GitHub notifies them), with these steps. The next good run closes it.

Optional: from the Network tab, copy the `tinder-version` / `app-version` header into `TINDER_APP_VERSION` and your browser `User-Agent` into `TINDER_USER_AGENT`, so the requests match the web client.

## Configuration

Secrets: `TINDER_AUTH_TOKEN`, `TINDER_PERSISTENT_DEVICE_ID`. Everything else is a repository/environment variable.

| Variable | Default | Meaning |
| --- | --- | --- |
| `ENVIRONMENT` | – | `production` runs once and exits; anything else loops |
| `TINDER_SCHEDULE_ENABLED` | – | `true` lets the 20-minute dispatcher start runs (on/off switch) |
| `TINDER_DRY_RUN` | `false` | Read only: log decisions, send no like/pass/message |
| `TINDER_LOCALE` | `pt` | `locale` query parameter |
| `TINDER_APP_VERSION`, `TINDER_USER_AGENT` | – | Optional client identity headers |
| `TINDER_MIN_AGE` / `TINDER_MAX_AGE` | `20` / `50` | Age range |
| `TINDER_MAX_DISTANCE_KM` | `15` | Max distance |
| `TINDER_MIN_PHOTOS` | `6` | Min photos |
| `TINDER_MIN_NAME_LENGTH` | `2` | Min name length |
| `TINDER_REQUIRE_BIO` | `false` | Pass on empty bios |
| `TINDER_BIO_EXCLUDE_KEYWORDS` | – | `;`-separated, case-insensitive |
| `TINDER_LIKE_BACK` | `true` | Like back "Likes You" before swiping (same filters; never passes them) |
| `TINDER_MAX_LIKE_BACKS_PER_EXECUTION` | `50` | Like-back cap per run (separate from the swipe cap) |
| `TINDER_RECS_REQUESTS_PER_EXECUTION` | `3` | Recs batches per run |
| `TINDER_MAX_LIKES_PER_EXECUTION` | unlimited | Like cap per run |
| `TINDER_MESSAGE` | `😊` | First message; `{{NAME}}` is replaced by the match's name. Several openers, one per line: one is picked at random per match |
| `TINDER_MESSAGE_SEPARATOR` | `.` | Splits `TINDER_MESSAGE` into several messages (use `\|` to keep periods) |
| `TINDER_MATCHES_PAGE_SIZE` | `60` | Matches fetched per run (1–100) |
| `TINDER_MAX_ERRORS` | `3` | Consecutive failures before the loop stops (dev mode) |
| `TINDER_DELAY_RECS_MIN_MS` / `_MAX_MS` | `10000` / `30000` | Delay between swipes |
| `TINDER_DELAY_MESSAGES_MIN_MS` / `_MAX_MS` | `3000` / `7000` | Delay between message parts |
| `TINDER_DELAY_MATCHES_MIN_MS` / `_MAX_MS` | `8000` / `12000` | Delay between matches |
| `TINDER_DELAY_BETWEEN_EXECUTIONS_MIN_MINUTES` / `_MAX_MINUTES` | `30` / `120` | Pause between loops (dev mode) |

## Bumble

Bumble discontinued its web app, so this bot drives the **official Android app** on an Android emulator on your Mac (Android SDK from Homebrew, AVD `bumble`, Google Play build). You sign in to Google Play and Bumble yourself, once, in the emulator window; the bot never touches credentials.

It works the deck like a person: for the card on top it scrolls through the whole profile (main photo, bio, photos, prompts, location), applies the filters, then taps the card's own **Like** or **Not for me** button. A vote counts only once the card is gone from the screen. It never talks to Bumble's servers itself and never bypasses anything: a dialog it does not know, a verification, a paywall or any other unexpected screen stops the run and saves a screenshot next to the log.

How a card is read (`CardReading`): the deck holds two card views and the UI dump does not say which is on top, so the card being read is the one that is scrolled. Each 600 px scroll is lined up with the previous frame by the block edges both frames share, so every block gets an absolute position and photos are counted once.

**Messages.** Bumble ended "Opening Moves" in December 2026: either person can write first, and you get one message to start. Before swiping, each run opens **Chats** and, for each match in the "Your matches" row (nobody wrote yet), checks the chat that opened is theirs and empty, types a random opener (see [Openers](#openers-bumble--hinge--tinder)), checks the typed text, sends and checks it went. Anything unexpected skips that match; messaging never stops the swiping. Chats where she already wrote are left to you.

The schedule is shared with Hinge: see [Android schedule](#android-schedule-bumble--hinge--tinder).

| Variable (in `bumble.env`) | Default | Meaning |
| --- | --- | --- |
| `BUMBLE_SCHEDULE_ENABLED` | – | `true` lets the scheduled runs work (on/off switch) |
| `BUMBLE_DRY_RUN` | `false` | Read and evaluate the top card without voting |
| `BUMBLE_MAX_LIKES_PER_EXECUTION` | `0` | Like cap per run (0 = none) |
| `BUMBLE_MAX_PROFILES_PER_EXECUTION` | `20` | Cards per run (~50 s each) |
| `BUMBLE_DELAY_VOTES_MIN_MS` / `_MAX_MS` | `2000` / `6000` | Pause after each vote |
| `BUMBLE_SEND_MESSAGES` | `true` | Send an opener to new matches at the start of each run |
| `BUMBLE_MAX_MESSAGES_PER_EXECUTION` | `10` | Openers per run |
| `BUMBLE_DELAY_MESSAGES_MIN_MS` / `_MAX_MS` | `3000` / `8000` | Pause after each opener |
| `BUMBLE_OPENERS_FILE` | `ANDROID_OPENERS_FILE`, else `~/.config/magic-match/openers.txt` | Openers file |
| `BUMBLE_ADB`, `BUMBLE_DEVICE` | from `ANDROID_HOME`, – | Emulator plumbing |
| `BUMBLE_MIN_AGE`, `BUMBLE_MAX_AGE`, `BUMBLE_MIN_PHOTOS`, `BUMBLE_MIN_NAME_LENGTH`, `BUMBLE_REQUIRE_BIO`, `BUMBLE_BIO_EXCLUDE_KEYWORDS` | the `TINDER_*` value | Filters (the app shows a city, not a distance: distance comes from Bumble's own filters) |

## Hinge

Hinge is app-only too, so this bot drives the **official Android app** on the same emulator. You sign in yourself; the bot never touches credentials.

For the person on the Discover card it scrolls through the whole card (name, age, gender, hometown, prompts), applies the filters (prompts and gender are the "bio" the keyword filter checks; Hinge makes every profile show six photos, so photos are not counted), then:

- **like**: taps the heart on a photo or prompt and **Send like** with no comment. With HingeX the button reads "Send priority like". If Hinge offers "Send a Rose instead?", it taps **Send Like anyway**. It never sends a Rose;
- **skip**: taps the card's own **Skip** button.

**Waiting replies.** Hinge refuses every like while 8 or more matches wait for your reply ("Too many people are waiting for your reply"). The run then ends with a warning in the log and leaves the card as it is; each later run tries again, so likes resume once enough chats under **Your turn** are answered or ended.

A vote counts only once another card (or an empty Discover) is on screen. Unknown screens stop the run with a screenshot. Distance and age limits also live in the app (Dating Preferences), so keep them in line with the filters. Hinge does not show an incomplete profile (it needs six photos and three written prompts), so likes get no matches until the profile is complete.

**Messages.** Before liking, each run opens **Matches** and, for each row marked **Start chat**, checks the chat that opened is theirs and still says "Start the chat with …", types a random opener (see [Openers](#openers-bumble--hinge--tinder)), checks the typed text, sends and checks it shows as sent. Anything unexpected skips that match. Chats already going are left to you.

| Variable (in `hinge.env`) | Default | Meaning |
| --- | --- | --- |
| `HINGE_SCHEDULE_ENABLED` | – | `true` lets the scheduled runs work (on/off switch) |
| `HINGE_DRY_RUN` | `false` | Read and evaluate one card without voting |
| `HINGE_MAX_LIKES_PER_EXECUTION` | `0` | Like cap per run (0 = none) |
| `HINGE_MAX_PROFILES_PER_EXECUTION` | `30` | Cards per run (~1 min each) |
| `HINGE_DELAY_VOTES_MIN_MS` / `_MAX_MS` | `2000` / `6000` | Pause after each vote |
| `HINGE_SEND_MESSAGES` | `true` | Send an opener to new matches at the start of each run |
| `HINGE_MAX_MESSAGES_PER_EXECUTION` | `10` | Openers per run |
| `HINGE_DELAY_MESSAGES_MIN_MS` / `_MAX_MS` | `3000` / `8000` | Pause after each opener |
| `HINGE_OPENERS_FILE` | `ANDROID_OPENERS_FILE`, else `~/.config/magic-match/openers.txt` | Openers file |
| `HINGE_MIN_AGE`, `HINGE_MAX_AGE`, `HINGE_MIN_NAME_LENGTH`, `HINGE_REQUIRE_BIO`, `HINGE_BIO_EXCLUDE_KEYWORDS` | the `BUMBLE_*`, then `TINDER_*` value | Filters |

## Tinder on the emulator

The token-based bot above stops every few days when the web token expires. `MagicMatch.TinderApp` drives the
**official Tinder Android app** on the same emulator instead, taking turns with Bumble and Hinge. You sign in once,
yourself; the bot never touches credentials.

For the card on top of the deck it reads the name, age, photo count and the lines under the name ("3 miles away"),
opens the full profile and scrolls it to the end ("Report …") for the bio filter, then taps the profile's own
**Like** or **Pass**. A vote counts only once another card is on top. Double Date pairs and Group Hangouts squads are
passed without opening them.

The deck mixes in cards that are not people: promos ("It's Peak Time: Boost now / No thanks", "Share your favorite
places: Add to profile / Skip") and "Reply to …?" reminders. The card behind the top one is in the screen dump too,
hidden under it, so the bot only ever taps the **top** card's buttons, and only the decline (**No thanks**,
**Maybe later**, **Skip**) or the reminder's X, after the card has stopped moving. The reminder's X sits over the
deck's **Rewind** button (which undoes the last vote), so it taps only the part of the X above Rewind. Tip bubbles are
left to go away by themselves; one about a paid feature is never tapped. It never taps Boost, Super Like or First
Impression. Unknown screens stop the run with a screenshot.

**Messages.** Before swiping, each run opens **Chat** and, for each tile in **New Matches** (except "Likes"), checks
the chat that opened is theirs, says "You matched with …" and has no messages, types a random opener (see
[Openers](#openers-bumble--hinge--tinder)), checks the text, sends and checks it shows. Anything else is skipped.

| Variable (in `tinder.env`, local only) | Default | Meaning |
| --- | --- | --- |
| `TINDER_SCHEDULE_ENABLED` | – | `true` adds Tinder to the emulator's turns |
| `TINDER_DRY_RUN` | `false` | Read and evaluate one card without voting |
| `TINDER_MAX_LIKES_PER_EXECUTION` | `0` | Like cap per run (0 = none) |
| `TINDER_MAX_PROFILES_PER_EXECUTION` | `40` | Cards per run (~18 s each) |
| `TINDER_DELAY_VOTES_MIN_MS` / `_MAX_MS` | `1500` / `4000` | Pause after each vote |
| `TINDER_SEND_MESSAGES` | `true` | Send an opener to new matches at the start of each run |
| `TINDER_MAX_MESSAGES_PER_EXECUTION` | `10` | Openers per run |
| `TINDER_OPENERS_FILE` | `ANDROID_OPENERS_FILE`, else `~/.config/magic-match/openers.txt` | Openers file |
| `TINDER_MIN_AGE`, `TINDER_MAX_AGE`, `TINDER_MAX_DISTANCE_KM`, `TINDER_MIN_PHOTOS`, `TINDER_MIN_NAME_LENGTH`, `TINDER_REQUIRE_BIO`, `TINDER_BIO_EXCLUDE_KEYWORDS` | the `BUMBLE_*` value | Filters (a hidden age is a pass) |

These are read from the local file only; the GitHub Actions bot keeps its own `TINDER_*` variables. When the app bot
is on, turn the Actions one off (`TINDER_SCHEDULE_ENABLED=false` in the repo's `production` variables, or disable the
workflow), so the two do not swipe the same account at once.

## Openers (Bumble + Hinge + Tinder)

`~/.config/magic-match/openers.txt`: one opener per line, `{{NAME}}` is replaced by her name, one line is picked at random per match; blank lines and lines starting with `#` are ignored. The emulator types through `adb shell input text`, which only takes plain ASCII, so emoji and other symbols are dropped (and `—` becomes `-`): write the openers without them. With no file (or an empty one) the bots send nothing.

## Android schedule (Bumble + Hinge + Tinder)

One launchd job checks every minute and starts a pass once `ANDROID_MIN_GAP_MINUTES` (default 9) have passed since the last one started, so about every 10 minutes. Each pass runs **one** app, taking turns, since they share the emulator, and stops after `ANDROID_PASS_MINUTES` (default 9): with three apps, each one comes back about every 30 minutes. (A plain 10-minute launchd interval would drop the ticks that land while a pass is still running.) It starts a windowless emulator when none is running, pins its GPS before every pass, and stops the emulator off-hours.

```bash
scripts/android-install.sh            # writes ~/.config/magic-match/{bumble,hinge}.env on first run
scripts/android-install.sh --uninstall
```

Logs: `~/Library/Logs/magic-match/bumble.log`, `hinge.log`, `tinder.log` (each app's runs) and `android.log` (which app ran). The Mac must be awake (launchd skips runs while it sleeps).

| Emulator-wide variable (either file) | Default | Meaning |
| --- | --- | --- |
| `ANDROID_ACTIVE_HOURS` / `ANDROID_TIMEZONE` | – / `America/New_York` | Window like `8-1` (wraps midnight); outside it runs are idle |
| `ANDROID_LOCATION` | – (required) | Emulator GPS as `lat,lon`, set before every run. A fresh emulator sits in Mountain View, CA, and the apps move the account there |
| `ANDROID_AVD` | `bumble` | The emulator to start |
| `ANDROID_MIN_GAP_MINUTES` | `9` | Minutes between pass starts |
| `ANDROID_PASS_MINUTES` | `9` | Longest a pass may use the emulator (1–60) before the next app's turn |

The older `BUMBLE_ACTIVE_HOURS`, `BUMBLE_TIMEZONE`, `BUMBLE_LOCATION` and `BUMBLE_AVD` names still work.

## Running

```bash
export TINDER_AUTH_TOKEN=... TINDER_PERSISTENT_DEVICE_ID=... TINDER_DRY_RUN=true
dotnet run --project MagicMatch.Tinder
```

```bash
BUMBLE_ADB=$ANDROID_HOME/platform-tools/adb BUMBLE_DRY_RUN=true dotnet run --project MagicMatch.Bumble
```

```bash
HINGE_ADB=$ANDROID_HOME/platform-tools/adb HINGE_DRY_RUN=true dotnet run --project MagicMatch.Hinge
```

```bash
dotnet test
```

Run report (start, end, gap between runs, likes, passes, matches, messages; Miami time):

```bash
python3 scripts/report.py 24
```

On GitHub, **Actions → Run Magic Match → Run workflow** has a *dry run* checkbox.

## Layout

```
MagicMatch.Core/             shared: ProfileFilter (like/pass + reason), criteria, env, delays
MagicMatch.Android/          shared by the app bots: Adb (dumps, taps, drags, screenshots), Bounds
MagicMatch.Tinder/
  Program.cs                 entry point: config, logging, exit codes
  Configuration/BotOptions   env parsing and validation
  Bot/RecFilter              Tinder card → shared filter
  Bot/MessageComposer        {{NAME}} + message splitting
  Bot/MagicMatchBot          likes-you, recs and matches flows
  Services/                  Refit client, headers, retry, error mapping
MagicMatch.Bumble/
  BumbleScreen               parses the app's UI dump: card views, blocks, dialogs
  CardReading                puts a card together from scrolled frames (photos, bio, city)
  AndroidBumblePage          the app via adb: open deck, read card, vote, stop checks
  BumbleBot                  the run: filter, caps, vote confirmation, dry run
MagicMatch.Hinge/
  HingeScreen                parses the app's UI dump (Compose labels): card, prompts, facts, like sheet
  HingeProfile               puts a card together from scrolled frames
  AndroidHingePage           the app via adb: open Discover, read card, like/skip, stop checks
  HingeBot                   the run: filter, caps, vote confirmation, dry run
MagicMatch.TinderApp/
  TinderScreen               parses the app's UI dump: top card of the stack, open profile, promos, reminders
  AndroidTinderPage          the app via adb: open the deck, read card + profile, like/pass, stop checks
  TinderAppBot               the run: filter, caps, vote confirmation, dry run
  TinderGreeter              openers for New Matches
scripts/android-run.sh       one scheduled pass: window, emulator, GPS, whose turn, build, run
scripts/android-install.sh   launchd job + default config
MagicMatch.Tests/            xUnit tests (fake Tinder API, fake Bumble, Hinge and Tinder screens)
```
