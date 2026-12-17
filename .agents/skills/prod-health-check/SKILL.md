---
name: prod-health-check
description: >
  Daily read-only health check of the production stream PC (DESKTOP-8SJEK72): the machine, the
  four HeroesReplay roles and the supervisor, OBS and the Twitch stream, spectate, downloads and
  YouTube uploads. Judges RED/AMBER/GREEN against the measured baseline, files or updates
  `prod-health` GitHub issues, and hands code defects to a TOWER-DEV session. Use for a scheduled
  prod check, "is prod healthy", or /prod-health-check.
---

# Production health check

Production is DESKTOP-8SJEK72, the 24/7 Twitch stream (`saltysadism`) and YouTube uploader. This
check finds what is wrong there before a viewer does, records it as a GitHub issue, and gets a fix
started on TOWER-DEV. It never fixes anything on production.

## Hard safety rule (copy it verbatim into any agent you start on prod)

PRODUCTION IS READ-ONLY for this check. Do not stop, kill, restart or start a process. Do not change
OBS: no `obs arm`, `disarm`, `apply`, `restore`, `backup`, `pages`, no `StopStream`, `StartStream`,
`SetCurrentProgramScene`. Do not run `services start|stop|ensure|reset|refresh|shutdown|install-task`,
`storage report --apply`, `youtube library` (spends quota), `deps install`, `calculators`, any
`update` subcommand other than `update check`, or any `aspire`/`otel` query against the prod
dashboard (two such queries took aspire-managed from 4.4 to 8.5 GB on 2026-10-08). Write nothing
outside `%TEMP%`. Never print a token, stream key, websocket password or secret. A broken thing is
reported, not fixed: any action on prod needs the owner and a scheduled downtime (AGENTS.md).

## Reaching production

Use whichever the harness offers, in this order:

1. **T3 Code:** DESKTOP-8SJEK72 is a linked environment. Start one thread there
   (`t3_thread_launch` with its `environmentId` and the `heroesreplay` project) with the safety
   rule and the Collect section below, ask for the structured result in Report shape, and wait for it.
2. **Claude Desktop / Claude Code Remote Control:** a session on the stream PC (ListAgents,
   SendMessage), or the owner pastes the Collect section into one.
3. **Running on the stream PC itself:** do the Collect section directly.

SSH to the stream PC was retired on 2026-10-22: do not recreate keys or enable WinRM. If prod cannot
be reached at all, retry once after 5 minutes; still unreachable is a RED finding `prod.unreachable`.

## Collect (on the stream PC, read-only)

Paths on prod: install `C:\SaltySadism\app`, data `C:\SaltySadism\Data`, state
`C:\Users\heroesreplay\AppData\Local\HeroesReplay` (`%LOCALAPPDATA%\HeroesReplay`), role logs under its
`logs` folder. Since 2026-12-17 (#645) the stack runs as the local admin account `heroesreplay`, which
Windows logs on by itself; `patri` is no longer used there, and agent sessions reach the box through the
T3 that runs as `heroesreplay`. Find them again from `services status` if they ever move.

PowerShell, from the install folder, `$env:HEROES_REPLAY_ENV='prod'`, each command with `2>$null`
(HttpClient `info:` lines on stderr make Windows PowerShell report a false NativeCommandError).

### 1. `heroesreplay doctor -o json` first

`.\heroesreplay.exe doctor -o json 2>$null` (#634) is this whole section and the Judge below as one
read-only command, safe while the stream is live (5 to 60 s). It prints the shared envelope:
`details.verdict` GREEN, AMBER or RED (exit 0, 1, 2), `details.metrics` (roles ready, stream state,
commit, lowest disk, uptime, spectate sessions and failures, downloads, uploads in 24 h), and
`details.checks[]`, each `{area, name, code: doctor.<area>.<check>, status: ok|warn|fail, summary,
evidence}`, plus `details.logs[]` per role (WRN/ERR counts, top messages, loops, event markers). Use
its verdict as the starting verdict and its `fail` and `warn` checks as the findings; their `code` is
the finding id. Thresholds are `Doctor:*` in `appsettings.json`, with the baseline below as defaults.
A `doctor.machine.sources` warning names a read that failed or timed out: collect that one by hand.

It already covers every row of the table, the files list, the role logs, throughput and the machine
reads below. Collect by hand only what it does not:

- The newest `.mp4` in `Data\Contexts` (under 1 h while matches play).
- The same `replayId` in one `status.json` phase for over 30 min (a stall).
- A WRN message that is new, rather than a role's WRN count over its baseline: compare
  `details.logs[].top` with yesterday's report.
- Discards rising day over day: `doctor.machine.network` shows today's counts; compare.
- `supervisor.json` `telemetry`.

### 2. Without `doctor`

A release older than #634 has no `doctor` (`doctor` is an unknown command): collect everything below
by hand, and judge it by the Judge section.

| Command | Unhealthy when |
| --- | --- |
| `.\heroesreplay.exe services status -o json` | exit not 0; a role not ready; `budgetExhausted`; a heartbeat over 45 s old; spectate work age over 20 min; any `causeCode`; `machine.commitPercent` 85+ (AMBER) or 95+ (RED). From another logon session it can say the supervisor is not running: trust `supervisor.json` instead |
| `check connectivity -o json` | not ok |
| `check storage -o json` | not ok, or housekeeping's last pass over 3 h old |
| `check autostart -o json` | `check.autostart.no_auto_logon` (known, AMBER) or a missing `HeroesReplay-live` task (RED) |
| `check ffmpeg -o json`, `check runtime -o json`, `check config -o json` | not ok |
| `update check` | installed older than the latest release for 24 h with no line in `updates\skipped-releases.txt` |
| `obs status` (files only) | not armed, or the stream not Live |
| `obs inspect -o json` (Get requests only) | `ok` false; stream not active, or reconnecting; dropped frames over 0.5%; `selection.ok` false |

Files:

- `status.json`: `updatedAt` under 15 min; `obsStreamState` Live; `streamHoldSince` and
  `obsStreamStuckSince` null; `clips.failed`; the same `replayId` in one phase over 30 min is a stall.
- `supervisor.json`: `updatedAt` under 2 min and its pid alive; no `roles[].exhausted`; OBS watchdog
  restarts and exhaustion; telemetry up.
- `housekeeping.json`: last run ok and under 24 h old.
- `logs\apply-release*.log` in the last 24 h: an install, a rollback, or a skipped tag.
- `Data\youtube-quota-units.json` (`UploadsPausedUntil` null), `Data\youtube-upload-retries.json`
  (`{}`), `Data\publication-status.txt` (pending, stuck-private), `Data\requests.json`,
  `Data\failed-requests.json` (modified time).
- The newest file in `Data\Standard` (under 1 h old; about 55 a day) and the newest `.mp4` in
  `Data\Contexts` (under 1 h while matches play).

Role logs, today and yesterday: `logs\<role>-<yyyy-MM-dd>[.N].log` and `supervisor-<date>.log`.
A log still open for writing shows 0 bytes in a directory listing: read it with `Get-Content` or
`Select-String`, never trust `Length`. Count ERR, FTL and WRN per role and the five most repeated
WRN/ERR messages with counts (collapse ids and numbers). Look for: supervisor `restart`,
`restart_budget_exhausted`, `untracked_role_killed`, `role_adopted`, `runtime_serviced`, `obs.`
watchdog events; spectate `launch_stalled`, `no_match_progress`, `Game not responding`, stalls and
desyncs.

Throughput, last 24 h: spectate sessions and their outcomes, replays downloaded, YouTube full
videos and clips uploaded, Twitch requests waiting and failed.

Machine:

- System events 1074, 6008, 41 and 1001 in the last 24 h; Application errors and crashes for
  heroesreplay, obs64, HeroesOfTheStorm_x64, `.NET Runtime`, `Application Error`, WER.
- Uptime; pending reboot (`HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending`
  and `...\WindowsUpdate\Auto Update\RebootRequired`).
- `Get-Volume` free space; `Get-NetAdapter` link speed and `Get-NetAdapterStatistics` discards.
- Commit percent and the five processes with the most private bytes (`PrivateMemorySize64`, not
  working set: a paged-out 13 GB Edge renderer once hid behind a 10 MB working set).
- Process counts: heroesreplay.exe, HeroesOfTheStorm_x64, HeroesSwitcher_x64, Battle.net
  `Agent.exe`, conhost, obs64, aspire-managed (and its private bytes).

## Judge

Normal on prod (measured 2026-12-17, v1.2.1): four roles ready, 0 restarts in 8 days, no ERR in any
role log; about 40 supervisor WRN a day, all the MachineHealth commit warning; 10 to 15 download WRN
a day ("replay is N h old"); about 5 twitch WRN a day ("EventSub reward listener stopped.
Reconnecting."); 50 to 55 spectate sessions a day, nearly all `VerifiedCompleted`; about 55
downloads and 50 uploads a day; spectate 0.6 to 1 GB private bytes; 5 or 6 heroesreplay.exe, at
most 1 Heroes client, 1 or 2 Battle.net agents, 15 to 17 conhost; OBS dropped frames near 0.005%.

**RED** (file and hand off): prod unreachable; a role failed, not ready, out of budget, or degraded
with a cause code; supervisor missing or stale; `status.json` over 15 min old; stream not Live,
reconnecting, stuck, or a stream hold over 30 min; dropped frames over 0.5%; no new replay
downloaded for 3 h; under 30 spectate sessions in 24 h, or more than 3 failed sessions in a row;
no YouTube upload in 24 h, or uploads paused; a new ERR or FTL message; a role restart, adoption,
untracked kill, or OBS watchdog restart; an unexpected shutdown or an application crash; commit 95%
or more; a process outside HeroesReplay over 4 GB private bytes; a disk under 8 GB free; a release
rollback, or a release not installed after 24 h; more than 5 Battle.net agents; more than one
Heroes client.

**AMBER** (record; file only when it is a code defect, new, or worse): commit 85 to 95%; reboot
pending; uptime over 30 days; no auto-logon; Ethernet under 1 Gbps or discards rising; a WRN
message over 3 times its baseline, or new; the same message for the same id repeating for over
24 h (a loop); publication pending rising day over day; `clips.failed` above 0.

**GREEN**: nothing above.

## Act

1. Make sure the label exists: `gh label create prod-health --color B60205 --description "Found by the daily production health check"` (ignore "already exists").
2. Look before filing: `gh issue list --state open --label prod-health` and a search of open
   issues for the message or cause code. One issue per root cause, not per symptom or per day.
   When an open issue covers it, comment today's evidence (dated counts, the trend) instead.
3. File a new RED finding, or an AMBER finding that is a code defect, as
   `prod-health: <the problem>` with label `prod-health` (plus `bug` for a code defect). The body
   has what was seen and when, the exact evidence (log lines with timestamps, counts, JSON fields,
   secrets redacted), the baseline it breaks, the owning slice from AGENTS.md, and what is safe and
   unsafe to do on prod. Write the body to a file and pass `--body-file`.
4. Hand off each new or worsened code defect or RED issue to ONE session on TOWER-DEV, in a fresh
   worktree from `origin/develop` (T3: `t3_thread_launch` in the HeroesReplay project with
   `workspaceStrategy` worktree; elsewhere: a new Claude Code session in a worktree). Its brief:
   work issue #n through the AGENTS.md dev loop, unit tests first, PR to `develop` with auto-merge,
   comment the outcome on the issue, and treat production as read-only. A problem only a person
   can fix on the box (stream down, a reboot, the network cable, a stuck role) gets the issue and
   no session; say so in the report so the owner sees it.
5. At most 3 new issues and 3 sessions a run: the most severe first, the rest listed in the report.
6. GREEN, or nothing new: file nothing, start nothing.

## Report

Under 30 lines: the verdict; five lines of numbers (roles, stream, sessions, downloads and uploads
in 24 h, commit and disk); new findings with their issue links; issues commented on; sessions
started; known conditions still present. A structured result from the prod agent has this shape:

```json
{ "verdict": "GREEN|AMBER|RED",
  "findings": [{ "id": "stream.reconnecting", "severity": "info|warn|critical",
                 "area": "machine|roles|obs|spectate|download|youtube|twitch|release",
                 "summary": "...", "evidence": "..." }],
  "metrics": { "commitPercent": 0, "spectateSessions24h": 0, "downloads24h": 0, "uploads24h": 0 } }
```

From `doctor -o json`: `verdict` is `details.verdict`; each `fail` check is a `critical` finding and
each `warn` one a `warn` finding, with `id` its `code`; the metrics are `details.metrics`
(`commitPercent`, `spectateSessions`, `downloads`, `uploads`).

## Known conditions (update this list when one is fixed or accepted)

As of 2026-12-17, all AMBER and known to the owner (#635):

- Commit 85 to 94% while a match plays (16 GB RAM). The box restarts only by hand, so a reboot
  has been pending since 2026-11-16.
- No Windows auto-logon (`check.autostart.no_auto_logon`): after a restart the stack waits for
  someone to sign in.
- The Ethernet link negotiated 100 Mbps on a gigabit card, with receive discards.
- Open code defect #633: the YouTube uploader re-polls 58 replays every pass ("already has YouTube
  video ... It is not inserted again.") and inflates publication pending. Comment there, do not
  file it again.
