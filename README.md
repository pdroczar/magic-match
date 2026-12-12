# magic-match

A small .NET 10 bot for your own Tinder account. Each run it:

1. Likes back people who already liked you ("Likes You", needs Gold): every like there is a match.
2. Fetches recommendations (`GET /v2/recs/core`) and likes or passes each profile against your filters.
3. Greets new matches that have no messages yet (`GET /v2/matches?message=0`, `POST /user/matches/{id}`).

It runs on GitHub Actions every 30 minutes from 08:07 to 23:37 Miami time (32 runs a day) (`ENVIRONMENT=production`, one pass per run) or locally in a loop.
Scheduled runs are off unless the variable `TINDER_SCHEDULE_ENABLED` is `true`; manual runs always work.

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

Optional: from the Network tab, copy the `tinder-version` / `app-version` header into `TINDER_APP_VERSION` and your browser `User-Agent` into `TINDER_USER_AGENT`, so the requests match the web client.

## Configuration

Secrets: `TINDER_AUTH_TOKEN`, `TINDER_PERSISTENT_DEVICE_ID`. Everything else is a repository/environment variable.

| Variable | Default | Meaning |
| --- | --- | --- |
| `ENVIRONMENT` | – | `production` runs once and exits; anything else loops |
| `TINDER_SCHEDULE_ENABLED` | – | `true` lets the cron schedule run the bot (workflow only) |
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
| `TINDER_MESSAGE` | `😊` | First message; `{{NAME}}` is replaced by the match's name |
| `TINDER_MESSAGE_SEPARATOR` | `.` | Splits `TINDER_MESSAGE` into several messages (use `\|` to keep periods) |
| `TINDER_MATCHES_PAGE_SIZE` | `60` | Matches fetched per run (1–100) |
| `TINDER_MAX_ERRORS` | `3` | Consecutive failures before the loop stops (dev mode) |
| `TINDER_DELAY_RECS_MIN_MS` / `_MAX_MS` | `10000` / `30000` | Delay between swipes |
| `TINDER_DELAY_MESSAGES_MIN_MS` / `_MAX_MS` | `3000` / `7000` | Delay between message parts |
| `TINDER_DELAY_MATCHES_MIN_MS` / `_MAX_MS` | `8000` / `12000` | Delay between matches |
| `TINDER_DELAY_BETWEEN_EXECUTIONS_MIN_MINUTES` / `_MAX_MINUTES` | `30` / `120` | Pause between loops (dev mode) |

## Running

```bash
export TINDER_AUTH_TOKEN=... TINDER_PERSISTENT_DEVICE_ID=... TINDER_DRY_RUN=true
dotnet run --project MagicMatch
```

```bash
dotnet test
```

On GitHub, **Actions → Run Magic Match → Run workflow** has a *dry run* checkbox.

## Layout

```
MagicMatch/
  Program.cs                 entry point: config, logging, exit codes
  Configuration/BotOptions   env parsing and validation
  Bot/RecFilter              like/pass decision (with reason)
  Bot/MessageComposer        {{NAME}} + message splitting
  Bot/MagicMatchBot          recs and matches flows
  Services/                  Refit client, headers, retry, error mapping
MagicMatch.Tests/            xUnit tests against an in-memory fake API
```
