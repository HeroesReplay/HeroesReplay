---
name: release-install
description: >
  Move a HeroesReplay machine from a git clone and local build onto the GitHub
  Release zip. Use when installing production, migrating off source, or /release-install.
---

# Release install

Production runs the zip attached to a GitHub Release. It does not clone the repo and it does not run `dotnet build`. TOWER-DEV keeps compiling from the `develop` worktree. A push to `master` runs `.github/workflows/release.yml`: Unit and Smoke tests, `tools/package-release.ps1` (publish `win-x64`, the `obs/bundle.manifest` assets and the schema 2 manifest with their sizes, SHA-256, and the scene and source contract, `version.txt`, `runtime.txt`, no secrets or `service.json`), `tools/verify-release.ps1`, then upload `heroesreplay-win-x64.zip` with release notes that name the .NET runtime and SDK (`Runtime: .NET 10.0.13`, `SDK: 10.0.402`). `ci.yml` builds and checks the same zip on every pull request and push. The check extracts it, runs `heroesreplay.exe --help`, requires every bundle asset and what the update reads, checks every bundle hash and the contract (and the packaged `obs bundle`), and fails on `service.json`, `appsettings.secrets.json`, `client_secrets.json`, or a token file. `tools/next-version.ps1` names the `master` release with semantic versioning: the tag and `version.txt` are `vMAJOR.MINOR.PATCH`, such as `v1.1.0`. A release is a patch bump of the newest `vX.Y.Z` tag unless the release PR carries the label `release:minor` or `release:major` (or its merge commit says `+semver: minor|major`). The assemblies carry the same version (`-p:Version`), so the exe's product version and the services' reported version match the tag. The old `v1.0.0-NNNN` tags (through `v1.0.0-1137`) are 1.0.0 prereleases: every semantic release orders above them, so production moves onto the first one by itself. `runtime.txt` is the .NET runtime the packaged exe ran on in CI (`heroesreplay check runtime`, #462); `version.txt` stays the tag alone, because the update compares it to the tag. `develop` is not published; a source build reports `0.0.0-dev+<commit>`.

## Layout

| Path | What |
| --- | --- |
| `C:\heroesreplay\app` | The published exe, `appsettings.json`, `appsettings.prod.json`, `apply-release.ps1`, `version.txt`, `runtime.txt`, and `obs\`. This is the directory that gets replaced. The update keeps the previous copy at `C:\heroesreplay\app.previous`. |
| `C:\heroesreplay\Data` | Queue, replays, `spectated-ids.txt`, `requests.json`, contexts. Not in the zip. An update must not delete or rewrite it. |
| `C:\heroesreplay\secrets\appsettings.secrets.json` | Tokens. Not in the zip. The helper copies it back to `appsettings.secrets.json` beside the exe. |
| `C:\heroesreplay\tools\ffmpeg` | `ffmpeg.exe` and `ffprobe.exe` for clips, from `heroesreplay deps install` (`Dependencies:Directory`). Not in the zip, and outside `app`, so an update or a rollback leaves it alone. |

`HEROES_REPLAY_ENV=prod` when starting services from that folder. `Release:Enabled` is true only in `appsettings.prod.json`. A source build under `src` or `worktrees` never replaces itself.

## First install

Stop any source-built `heroesreplay` and close Heroes of the Storm. OBS should be closed so the scene collection can be copied.

1. Download `heroesreplay-win-x64.zip` from the latest release.
2. Extract it to `C:\heroesreplay\app`.
3. Put secrets at `C:\heroesreplay\secrets\appsettings.secrets.json`.
4. On the stream PC only, run `heroesreplay obs arm`. Twitch ingest needs this machine-local arm (`%LOCALAPPDATA%\HeroesReplay\stream-armed`) as well as `OBS:StreamingEnabled` from `appsettings.prod.json`. A first install has no previous install to migrate from, so nothing arms it for you.
5. From `C:\heroesreplay\app`, run `heroesreplay deps install`, then `heroesreplay check ffmpeg`. Clips need ffmpeg and ffprobe; the zip does not ship them. `deps install` downloads the build pinned in `src/HeroesReplay.Core/Dependencies/dependencies.json` (ffmpeg 9.0.2), checks its SHA-256, and puts the two exes in `C:\heroesreplay\tools\ffmpeg`. Later updates run it for you.
6. From `C:\heroesreplay\app`, run `heroesreplay services start` with `HEROES_REPLAY_ENV=prod`.

Do not point the install at the git worktree. The OBS profile (`basic.ini`) belongs to the machine: if `%APPDATA%\obs-studio\basic\profiles\{OBS:ProfileName}\basic.ini` already exists it is kept. Otherwise copy `app\obs\Default\basic.ini` there as a starting template and tune it in OBS.

## Later updates

When a match ends, before the next replay is picked, the spectator compares `version.txt` with the latest release (the GitHub lookup gives up after 30 s and the current build keeps going). A tag listed in `%LOCALAPPDATA%\HeroesReplay\updates\skipped-releases.txt` is never staged again. Only a release whose tag is newer than `version.txt` is installed (`v1.0.0-1138` over `v1.0.0-1137`): when GitHub's latest release is an older build, the install stays, unless `Release:AllowDowngrade` is true. The downloaded zip must have the SHA-256 GitHub recorded for the asset (its `digest`), or it is deleted and not installed. A newer zip is downloaded and prepared under `%LOCALAPPDATA%\HeroesReplay\updates\<version>` (secrets and the higher `MinReplayId` carried over) while the report scenes play. A staged release launches no next replay: the report plays out, OBS shows the waiting scene, and a live stream stays up on it through the install (with no `OBS:WaitingSceneName` the stream stops, as on any stop); the new stack finds the stream live and keeps it. Then the spectator starts `apply-release.ps1 -Version <tag>` (plus `-Supervise` when a supervisor runs, since the stop file ends it too), writes `services.stop` so every service exits, and the script waits until `heroesreplay.exe` has exited. Every update first mirrors `C:\heroesreplay\app` into `app.previous` (that build just finished a replay, so it is the known-good rollback); if that backup fails, nothing is installed and the current install starts again. The script then copies the new files over the install, copies secrets back, and starts the stack again: scheduled task `HeroesReplay-live` if it exists (`heroesreplay services install-task --environment prod` creates it, supervised, with no administrator rights), else `%LOCALAPPDATA%\HeroesReplay\start-live.cmd`, else `heroesreplay services start --supervise`. The stack always comes back supervised: when the task or `start-live.cmd` starts it without a supervisor, the script waits until every role is ready (up to 5 min) and starts `heroesreplay services supervise`. A failed copy restores `app.previous`. Before that start, the new build rewrites an existing `start-live.cmd` to `services start --supervise` with every role (`update launcher`; its `set HEROES_REPLAY_…` lines are kept), because a hand-made one that started roles in `cmd /k` windows, or only some roles, hid the stack from the health gate. The replaced launcher is kept as `start-live.cmd.previous`, and a rollback puts it back with `app.previous`. The new build launches the next unplayed file.

Health gate: the new exe runs `update release-health --wait`. Healthy means every role in `services.json` runs with a fresh `ready\<nonce>.json` heartbeat from a process started after the install, and spectate reached a match clock (or the award screen) after it, within `Release:HealthWindow` (20 min). Spectate counts how each replay session ended (`sessionOutcomes` in its heartbeat), so when the window closes without a clock the gate splits three ways:

- Healthy (exit 0): mirrors the install into `app.previous`.
- Inconclusive (exit 4): every role is up, but spectate had nothing it could play: no session (empty queue, Heroes Profile or network outage) or only `BuildNotInstalled` (including a build Blizzard did not download through HeroesSwitcher), `VersionMismatch`, or `RegionUnavailable`. The install stays, `app.previous` is not refreshed, the tag is not skipped, and the log says `INCONCLUSIVE`.
- Unhealthy (exit 2): a role is down or stale, or spectate tried a replay and none reached a clock (`LoadTimedOut`, `ClientCrashed`, `ClientHung`, `Canceled`, `Error`), or the check crashed or hung.

Unhealthy appends the tag to `skipped-releases.txt`, runs `services stop` (then kills any `heroesreplay` left), puts back `start-live.cmd.previous` and the OBS scene collection the restored build ran with (`update restore-obs`, run by the failed exe: the backup from before the release first wrote the collection, written back while OBS is closed or swapped in live through `{collection}-next` while it runs, so the stream stays up; it waits and shows in `services status` when neither can run, and does nothing when the release never wrote the collection), mirrors `app.previous` back, keeps the higher `MinReplayId`, runs `update install-obs` from the restored exe, and starts the stack the same way. A `services.stop` during the window is no verdict: nothing is rolled back. Delete a line from `skipped-releases.txt` to allow that release again. Every step is in `logs\apply-release.log`.

Clip tools: after the copy and `update launcher`, and before the stack starts, the new exe runs `heroesreplay deps install`. It installs the ffmpeg build pinned in `src/HeroesReplay.Core/Dependencies/dependencies.json` (ffmpeg 9.0.2: `ffmpeg.exe` and `ffprobe.exe`, SHA-256 checked) into `C:\heroesreplay\tools\ffmpeg` once per machine, and on later updates finds it in place and does nothing, unless a release pins a new build. It is bounded by `Dependencies:DownloadTimeout` (5 min). A failure (no network, a hash mismatch, a locked exe) is a `WARNING` line in the log: the release still starts, is still judged only by the health gate, and is never rolled back for it. Spectate then logs one error at start that ffmpeg or ffprobe is missing, and the next update or a manual `heroesreplay deps install` fixes it. `heroesreplay check ffmpeg` shows what clips will run.

OBS files: after the copy, the new exe runs `update install-obs`, which reads `OBS:SceneCollectionName` and `OBS:ProfileName` from the install. It first checks `app\obs` against `obs\bundle.manifest` (each size and SHA-256): a mismatch is `obs.bundle_invalid`, it exits 1, and nothing is written to OBS's folders (the log line says which file). If OBS is open, scene files stay in `app\obs` and are not copied over the live collection; when the template changed, the new stack's first replay swaps it in live through the spare collection `{collection}-next`, without stopping the stream (`OBS:LiveCollectionSwap`, `docs/obs-operations.md`). If OBS is closed, `Default.json` replaces `scenes\{collection}.json`. The profile `basic.ini` is copied only when the machine has no profile of that name; an existing profile is kept and the log says so. `service.json` is never copied.

Stream arm migration: before the files are replaced, the staged exe runs `update migrate-stream-arm --previous C:\heroesreplay\app`. It reads the effective settings of the install being replaced (`appsettings.json`, secrets, `appsettings.{HEROES_REPLAY_ENV or prod}.json`, `HEROES_REPLAY_` variables). When `OBS:StreamingEnabled` is true there and the machine is not armed, it arms the machine once, so the update that introduces the arm keeps production live. It never arms when `OBS:StreamingEnabled` is false. It writes `%LOCALAPPDATA%\HeroesReplay\stream-arm.migrated` and never runs again, so a later `obs disarm` survives updates.

`apply-release.ps1` runs in a minimized window (never hidden; open it from the taskbar to watch the update). It also writes what it did (OBS files kept or copied, the arm decision, the health verdict, a rollback) to `%LOCALAPPDATA%\HeroesReplay\logs\apply-release.log`, and stops that log when it ends, even in a window left open with `-NoExit`. Each update has its own log: before it starts, the last update's `apply-release.log` is renamed `apply-release.<its last write, UTC yyyyMMdd-HHmmss>.log` (#488). When another window still holds `apply-release.log`, it is left alone and the update writes `apply-release-<tag>.log` in the same folder instead; its path is the window's first line and is added to a `skipped-releases.txt` line (#281).

Cleanup (#488): the supervisor's housekeeping pass (when it starts, so within seconds of an update, and every `Housekeeping:Interval`) keeps in `updates\` only the installed release, the one `app.previous` was mirrored from, the newest `Release:RetainedVersions` (1) older ones, a staged newer one, and any folder a running process was started from. A newer release on `skipped-releases.txt` goes. A kept installed or older release loses its zip and `extract\`; `prepared\`, where `apply-release.ps1` runs from, stays. A loose zip at the top of `updates\` goes after an hour. The `release-logs` pruner keeps the newest `Release:RetainedLogs` (10) earlier update logs. `heroesreplay storage report --items` shows what goes and why; `Housekeeping:Pruners:update-cache` or `:release-logs` false turns either off.

`heroesreplay update check` prints the installed version and the latest tag. It does not download or restart.

## Runtime currency

The release is framework-dependent: the stream PC runs it on the machine-wide .NET 10 runtime, which Microsoft Update services. `heroesreplay check runtime` prints that runtime and the one the release was built and tested on (`runtime.txt`). It warns (`check.runtime.older_than_release`) when the machine's runtime is older. `services status` shows each role's runtime, and `status.json` and the MCP `get_spectator_status` show spectate's (`dotnetRuntime`).

A self-contained or Native AOT release (#453, #461) carries its own runtime, so a .NET security fix reaches the stream PC only through a release. The cadence (`docs/runtime-currency.md`):

- .NET servicing ships on Patch Tuesday, the second Tuesday of the month. Dependabot opens the SDK (`global.json`) and `microsoft-extensions` pull requests the next day.
- Within 7 days, merge them on `develop`, let `ci` build and smoke them, prove the build on TOWER-DEV, and release `develop` to `master`.
- When the .NET release notes list a CVE, do the same within 72 hours.
- The weekly `runtime-currency` workflow keeps one `Stale .NET runtime:` issue open while the latest release's `Runtime:` line is older than the newest .NET security release. It closes the issue once a release catches up.

## Agent on the production machine

The zip does not yet include an MCP config. A Grok session only sees a server when its working directory, or `~/.grok/config.toml`, names it. The repo `.grok/config.toml` runs `dotnet run --project src/HeroesReplay.CLI`, which does not exist in the published folder.

Two stdio servers, both already installed separately from the zip:

| Server | Command | What the agent gets |
| --- | --- | --- |
| Spectator | `C:\heroesreplay\app\heroesreplay.exe mcp` with `HEROES_REPLAY_ENV=prod` | `get_spectator_status`, `get_current_focus`, `check_twitch`, `check_obs`, `check_heroesprofile`, `check_config`, `check_battlenet`, and the read-only `obs_inspect`, `obs_validate`, `obs_screenshot`. Reads `%LOCALAPPDATA%\HeroesReplay\status.json`. A second process from the one playing the match. No tool changes OBS. |
| Aspire | `aspire agent mcp --dashboard-url http://127.0.0.1:18888` | On CLI 13.5.4, dashboard-only mode: `list_structured_logs`, `list_traces`, `list_trace_structured_logs`. The dashboard UI stays `http://127.0.0.1:18888`. `list_resources` and start/stop need an AppHost, which this app does not run. |

`aspire` is not a file inside the zip. `apply-release.ps1` runs `deps install`, which puts the pinned standalone Aspire CLI (13.5.4, `dependencies.json`) in `C:\heroesreplay\tools\aspire\aspire.exe` for whichever account runs the stack; the dashboard uses that copy before any per-user dotnet tool. For the MCP server, run that exe (`C:\heroesreplay\tools\aspire\aspire.exe agent mcp --dashboard-url http://127.0.0.1:18888`) when `aspire` is not on PATH. The release should still ship `.mcp.json` next to the exe so an agent started in `C:\heroesreplay\app` finds both commands. `aspire agent init` writes that file for a source tree; it does not know the published exe path.
