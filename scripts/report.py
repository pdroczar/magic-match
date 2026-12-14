#!/usr/bin/env python3
"""Report of the Tinder bot runs: start/end, gap since the previous run, likes, passes, matches, messages.

Usage: python3 scripts/report.py [hours=24]
Reads GitHub Actions runs of build.yml with the `gh` CLI. Times are shown in Miami time.
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
from datetime import datetime, timedelta, timezone
from zoneinfo import ZoneInfo

REPO = "pdroczar/magic-match"
MIAMI = ZoneInfo("America/New_York")


def gh(*args: str) -> str:
    return subprocess.run(["gh", *args, "-R", REPO], check=True, capture_output=True, text=True).stdout


def parse(ts: str) -> datetime:
    return datetime.fromisoformat(ts.replace("Z", "+00:00"))


def job_times(run_id: int) -> tuple[datetime | None, datetime | None]:
    """When the job really started and ended (a run can wait in the queue behind the previous one)."""
    jobs = json.loads(gh("run", "view", str(run_id), "--json", "jobs"))["jobs"]
    if not jobs or not jobs[0].get("startedAt"):
        return None, None
    end = jobs[0].get("completedAt")
    return parse(jobs[0]["startedAt"]), parse(end) if end and not end.startswith("0001") else None


def summary(run_id: int) -> dict:
    try:
        log = gh("run", "view", str(run_id), "--log")
    except subprocess.CalledProcessError:
        return {"log": False}

    out = {"log": True, "liked_back": 0, "back_matches": 0}
    if m := re.search(r"\[RECS\] Profiles: (\d+) \| Likes: (\d+) \| Passes: (\d+) \| New matches: (\d+) \| Failed: (\d+)", log):
        out.update(profiles=int(m[1]), likes=int(m[2]), passes=int(m[3]), matches=int(m[4]))
    if m := re.search(r"\[LIKES YOU\] People: (\d+) \| Liked back: (\d+) \| New matches: (\d+)", log):
        out.update(liked_back=int(m[2]), back_matches=int(m[3]))
    if m := re.search(r"\[MATCHES\] Messages (?:sent|that would be sent): (\d+)", log):
        out["messages"] = int(m[1])
    out["dry"] = "DRY RUN" in log
    out["skipped"] = "skipping." in log or "idle tick" in log or "Runs started since" in log and "[RECS]" not in log
    if m := re.search(r"(401 Unauthorized|403 Forbidden)[^\n]*", log):
        out["error"] = m[1]
    return out


def main() -> None:
    hours = float(sys.argv[1]) if len(sys.argv) > 1 else 24
    since = datetime.now(timezone.utc) - timedelta(hours=hours)
    runs = json.loads(gh("run", "list", "-w", "build.yml", "-L", "300",
                         "--json", "databaseId,createdAt,startedAt,updatedAt,status,conclusion,event"))
    runs = [r for r in runs if parse(r["createdAt"]) >= since and r.get("conclusion") != "skipped"]

    timed = []
    for r in runs:
        start, end = job_times(r["databaseId"])
        if start is None:
            continue  # still queued
        timed.append((start.astimezone(MIAMI), end.astimezone(MIAMI) if end else None, r))
    timed.sort(key=lambda t: t[0])

    rows, prev_start = [], None
    tot = dict(likes=0, passes=0, matches=0, liked_back=0, messages=0)
    for start, end, r in timed:
        s = summary(r["databaseId"]) if r["status"] == "completed" else {}

        if r["status"] != "completed":
            note = "rodando"
        elif s.get("skipped") and "likes" not in s:
            continue  # cron fallback that skipped itself: not a real run
        elif s.get("dry"):
            note = "teste (sem envio)"
        elif s.get("error"):
            note = s["error"]
        elif r["conclusion"] != "success":
            note = r["conclusion"]
        else:
            note = ""

        gap = f"{(start - prev_start).total_seconds() / 60:.0f} min" if prev_start else "–"
        prev_start = start
        dur = f"{(end - start).total_seconds() / 60:.0f} min" if end else "–"

        if not s.get("dry"):
            for k in tot:
                tot[k] += s.get(k, 0)

        rows.append([start.strftime("%d/%m %H:%M"), end.strftime("%H:%M") if end else "–", dur, gap,
                     str(s.get("likes", "–")), str(s.get("passes", "–")), str(s.get("liked_back", "–")),
                     str(s.get("matches", 0) + s.get("back_matches", 0)) if "likes" in s else "–",
                     str(s.get("messages", "–")), note])

    print(f"Execuções do robô do Tinder nas últimas {hours:g} h (horário de Miami)\n")
    print("| Início | Fim | Duração | Intervalo | Likes | Pass | Like de volta | Matches | Mensagens | Obs. |")
    print("|---|---|---|---|---|---|---|---|---|---|")
    for row in rows:
        print("| " + " | ".join(row) + " |")
    real = [r for r in rows if r[-1] == ""]
    print(f"\n**Total:** {len(real)} execuções | {tot['likes']} likes | {tot['passes']} pass | "
          f"{tot['liked_back']} likes de volta | {tot['matches']} matches novos | {tot['messages']} mensagens")


if __name__ == "__main__":
    main()
