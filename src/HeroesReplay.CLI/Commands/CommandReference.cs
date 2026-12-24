using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Linq;
using System.Reflection;
using System.Text;
using HeroesReplay.CLI.Commands.Check;
using HeroesReplay.CLI.Commands.Client;
using HeroesReplay.CLI.Commands.Deps;
using HeroesReplay.CLI.Commands.Focus.Commands;
using HeroesReplay.CLI.Commands.Obs;
using HeroesReplay.CLI.Commands.Services;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.Obs.Collection;
using HeroesReplay.Core.Obs.Inspection;
using HeroesReplay.Core.Retention;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.Twitch;
using HeroesReplay.Core.YouTube;

namespace HeroesReplay.CLI.Commands;

/// <summary>
/// What one command needs first (<see cref="Before"/>), what it changes (<see cref="Changes"/>),
/// what its exit codes mean (<see cref="Exit"/>), and the stable codes it can print
/// (<see cref="Codes"/>).
/// </summary>
public sealed record CommandFacts(
    string Path,
    string Before,
    string Changes,
    string Exit,
    IReadOnlyList<string> Codes = null
);

/// <summary>
/// The command reference (#313): the command tree (description and options) joined with the
/// hand-kept <see cref="Facts"/>, rendered to <see cref="RelativePath"/>. <c>AgentDocsTests</c>
/// fails when a command that runs has no entry, an entry names no command, a stable code is in no
/// entry, or the checked-in file differs from <see cref="Render"/>.
/// </summary>
public static class CommandReference
{
    public const string RelativePath = ".agents/skills/heroes-replay-cli/commands.md";

    /// <summary>Set to 1 to let the docs test rewrite <see cref="RelativePath"/>.</summary>
    public const string WriteVariable = "HEROESREPLAY_WRITE_COMMAND_REFERENCE";

    private const string Nothing = "Nothing. Read only.";
    private const string Finishes =
        "0 when it finishes. 1 on a parse error or an unexpected error.";
    private const string Blocks =
        "Runs until stopped (Ctrl+C, or `services stop` for a role). 1 on a parse error or an unexpected error.";
    private const string CheckExit =
        "0 when the check passes (a warning passes), 1 when it fails or on a parse error.";
    private const string ReleaseOnly =
        "Run by `apply-release.ps1` with the new build. Do not run it by hand on a dev box.";
    private const string LiveAsk =
        "On DESKTOP-8SJEK72 only with the owner, in a scheduled downtime.";

    public static IReadOnlyList<CommandFacts> Facts { get; } =
    [
        new(
            "spectate file",
            "Not elevated. Heroes of the Storm installed; a current-patch replay needs Battle.net signed in. OBS is optional. On TOWER-DEV only to prove a change (AGENTS.md phases). "
                + LiveAsk,
            "Launches Battle.net, HeroesSwitcher and Heroes of the Storm, sends spectator keys, and writes `Data\\Contexts\\<id>` and `status.json`. With OBS it changes scenes and records (`OBS:RecordingEnabled`), and streams only with `OBS:StreamingEnabled` and the arm. A desired stream counts as live only when OBS reports it active, not reconnecting, with its bytes moving; one that stays reconnecting, or active with frozen bytes, past `OBS:StreamStuckAfter` (90 s) is stopped and started again, and a failed attempt waits 1, 2, then 5 min. Each attempt sends `StartStream` once and waits for it to end (`OBS:StreamStartTimeout`, 30 s), after a TCP connect to the ingest (`OBS:IngestPreflightTimeout`, 3 s; `obs.ingest_unreachable` sends no `StartStream`), and closes OBS's \"Failed to connect\" dialog after a failed start (`OBS:ConnectFailDialogTitle`). A start mid-match keeps the spectator's scene on air; only a start with no scene asked for, or the waiting scene asked for, shows the waiting scene. Every watchdog tick puts the spectator's scene back when OBS shows another one (#407). A live output is restarted before Twitch's 48-hour cap (`OBS:StreamRotateAfter` 46 h between replays, `OBS:StreamRotateBy` 47 h 30 min at any time) and, with `OBS:TwitchLiveCheck`, when Twitch Helix shows the channel offline for `OBS:TwitchOfflineAfter` (5 min) while OBS says live (#654). Between replays, while that stream is desired and not live, it loads no replay and holds on the waiting scene until the stream is live again, with no time limit (`Spectate:HoldWhileStreamDown`, phase `StreamHold` in `status.json`, #396). It mutes every microphone input (global Mic/Aux and audio input capture sources, never Desktop Audio) at each replay's session start and before it starts the stream (`OBS:MuteMicrophones`, #314). Before the first replay it sends `StopRecord` for a recording an earlier spectate claimed in `obs-recording.json` and left running, when that spectate is dead (pid and start time) and the duration matches the claim (#342); never the stream. Starts the Aspire dashboard when OTLP :4317 is down.",
            "0 after the queue has played. 1 on a parse error (`--player` not a BattleTag, a `--file` that does not exist) or when the engine stops on an unexpected error.",
            [
                ObsStreamHealth.StuckReconnectingCode,
                ObsStreamHealth.StalledCode,
                ObsIngest.UnreachableCode,
                ObsStreamHealth.RotateCode,
                ObsStreamHealth.NotOnTwitchCode,
            ]
        ),
        new(
            "spectate heroesprofile",
            "As `spectate file`, with replays already in `Data\\Standard` and `Data\\Requests` (`heroesprofile download`). `services start` runs it as the spectate role.",
            "As `spectate file`, over the cached replays, in a loop. Does not call Heroes Profile. Between replays, once the .NET runtime it loaded was serviced under it (`runtime.serviced`, #450) and a supervisor runs, it stops as it does for a release (the stream stays up on the waiting scene) so the supervisor starts it again.",
            Blocks,
            [
                ObsStreamHealth.StuckReconnectingCode,
                ObsStreamHealth.StalledCode,
                ObsIngest.UnreachableCode,
                ObsStreamHealth.RotateCode,
                ObsStreamHealth.NotOnTwitchCode,
                ServiceHealthCodes.RuntimeServiced,
            ]
        ),
        new(
            "calculators report",
            "A `.StormReplay` file or folder (`--file`, default `Location:ReplaySource`).",
            "Writes `<replay>.StormReplay.csv` to `SpectateReportPath`. Does not launch the game.",
            Finishes
        ),
        new(
            "calculators coordinates",
            "A latest-client `.StormReplay` (`--file`).",
            Nothing,
            "0 when coordinates parse and the focus timeline has entries. 1 file not found, 2 no replay object, 3 parse failed, 4 coordinates not parseable, 5 empty focus timeline."
        ),
        new(
            "calculators units",
            "A folder of replays (`--directory`).",
            "Writes the unit CSV reports (`--output`). Reads one file at a time; does not launch the game.",
            Finishes
        ),
        new(
            "calculators clips",
            "A folder of replays (`--directory`, `--recursive` for subfolders) and the heroes-data2 catalog under `Location:DataDirectory`.",
            "Prints each replay's kill clips and the totals; writes `--output` (`.md`) when given. Read-only for the replays.",
            "0 when at least one replay was read. 1 for a missing folder, an `--output` that is not `.md`, or no replays in it. 2 when no replay parsed."
        ),
        new(
            "calculators compositions",
            "A folder of replays and the heroes-data2 catalog under `Location:DataDirectory`.",
            "Writes `--output` (`.md` or `.csv`) when given; otherwise prints only. Read-only for the replays.",
            "0 when it finishes. 1 for a missing folder, an `--output` that is not `.md` or `.csv`, or a parse error."
        ),
        new(
            "calculators insights",
            "A folder of replays (`--directory`, `--recursive` for subfolders), the heroes-data2 catalog under `Location:DataDirectory`, and the shipped talent-build reference.",
            "Prints each replay's match insights and the frequency tables; writes `--output` (`.md`) when given. Read-only for the replays.",
            "0 when at least one replay was read. 1 for a missing folder, an `--output` that is not `.md`, or no replays in it. 2 when no replay parsed."
        ),
        new(
            "calculators interest",
            "A folder of replays (`--directory`, `--recursive` for subfolders) and the heroes-data2 catalog under `Location:DataDirectory`. The points and thresholds are `HeroesProfileApi:Interest`.",
            "Prints each replay's interest score and reasons, how often each signal fires and how the totals spread; writes `--output` (`.md`) when given. Each replay id counts once. Read-only for the replays; no Heroes Profile call.",
            "0 when at least one replay was read. 1 for a missing folder, an `--output` that is not `.md`, or no replays in it. 2 when no replay parsed."
        ),
        new(
            "builds import",
            "The `icy-veins-builds` skill's extract (`--input`) and the heroes-data2 catalog under `Location:DataDirectory`. Reads nothing from the web.",
            "Writes the talent-build reference (`--reference`, normally `src/HeroesReplay.Core/Builds/Reference/icy-veins-builds.json`): build names, tags, talent ids per tier and guide links, no guide text. Writes nothing when it refuses.",
            "0 when the reference is written (warnings are printed). 1 for a missing or unreadable extract or a bad `--checked-at`. 2 when the extract names an unknown hero, a build lacks seven tiers, or a mark is not y, s, or n."
        ),
        new(
            "builds match",
            "A `.StormReplay` (`--replay`) and the heroes-data2 catalog under `Location:DataDirectory`.",
            "Prints each player's talents and best guide build from the shipped reference. Read-only.",
            "0 when the replay parsed. 1 for a missing file or a replay that does not parse."
        ),
        new(
            "heroesprofile player-hero",
            "`HeroesProfileApi:ApiKey` (the v1 key). Network access to Heroes Profile.",
            "Calls `players/heroes` at most once (none when the cache under `Data\\HeroesProfile\\players` is fresh) and writes the answer there; counts against `HeroesProfileApi:PlayerStats:WeeklyCallBudget`. `--fresh` deletes that player's cached file first.",
            "0 when Heroes Profile answered: a record, no games on the hero, a private profile, or no such player. 1 for a bad BattleTag or region, an unanswered lookup (422, a failed job, a network error), a refused key, or a spent budget."
        ),
        new(
            "focus candidates",
            "A folder of replays (`--directory`, `--recursive` for subfolders), the heroes-data2 catalog under `Location:DataDirectory`, the shipped talent-build reference and hero signatures, and `--ledger` when given. Calls Heroes Profile only with `--fetch` (then `HeroesProfileApi:ApiKey`).",
            "Prints the gates that ruled players out, the best focus candidates with each part of their score, and with `--simulate` a run of focus picks. Never writes the ledger. `--fetch N` makes up to N `players/heroes` calls and fills the cache under `Data\\HeroesProfile\\players`, counting against the weekly budget.",
            "0 when at least one replay was read. 1 for a missing folder or ledger, or no replays in it. 2 when no replay parsed."
        ),
        new(
            "focus coverage",
            "`Data\\Focus\\ledger.json` and `Data\\youtube-library.jsonl` under `Location:DataDirectory`, or `--ledger` and `--library`. A missing file counts as empty.",
            Nothing,
            Finishes,
            [CoverageCommand.Read]
        ),
        new(
            "check",
            "Settings readable from the current directory or the exe folder. Read-only, so safe on both machines.",
            "Nothing in OBS, Twitch, or Heroes Profile: Get-style reads only (Helix GetUsers, GET /replays, an OBS Identify and GetVersion, the Battle.net window capture). Logs go to stderr.",
            "0 when every target passes (a warning passes), 1 when one fails or on a parse error.",
            [CheckCodes.AllOk]
        ),
        new(
            "check config",
            "Settings readable. Resolves `op://` secrets through `op`.",
            "Nothing. Prints which secrets are present, never their values.",
            CheckExit,
            CheckCodesFor("config")
        ),
        new(
            "check heroesprofile",
            "`HeroesProfileApi:ApiKey` set (the v1 Bearer key).",
            "Nothing. One GET /replays (counts against the Heroes Profile allowance).",
            CheckExit,
            CheckCodesFor("heroesprofile")
        ),
        new(
            "check obs",
            "OBS running with its WebSocket server on `OBS:WebSocketEndpoint`.",
            "Nothing. Identify, GetVersion, and the profile and collection reads, then disconnect.",
            CheckExit,
            CheckCodesFor("obs")
        ),
        new(
            "check twitch",
            "`Twitch:AccessToken` and `Twitch:ClientId` set.",
            "Nothing. Helix GetUsers, GetPredictions when predictions are on, and the token validation.",
            CheckExit,
            CheckCodesFor("twitch")
        ),
        new(
            "check client",
            "None.",
            "Nothing. Reads `Variables.txt` and the AhliObs interface.",
            CheckExit,
            CheckCodesFor("client")
        ),
        new(
            "check connectivity",
            "None.",
            "Nothing. Probes 1.1.1.1, Twitch, and Heroes Profile; never starts a stream.",
            CheckExit,
            CheckCodesFor("connectivity")
        ),
        new(
            "check timer",
            "Heroes of the Storm running; a match playing for a pass.",
            "Nothing. Reads the client's memory five times, a second apart; samples go to stderr in JSON mode.",
            CheckExit,
            CheckCodesFor("timer")
        ),
        new(
            "check twitch-extension",
            "`TwitchExtension:Enabled`; when on, `TwitchExtension:ApiKey` (the uploader key, not the v1 key).",
            "Nothing. One uploader/whoami call when the extension is on.",
            CheckExit,
            CheckCodesFor("twitch-extension")
        ),
        new(
            "check battlenet",
            "Battle.net open with a visible window; Windows OCR available.",
            "Nothing. Captures the window with PrintWindow and reads it; never clicks.",
            CheckExit,
            CheckCodesFor("battlenet")
        ),
        new(
            "check ffmpeg",
            "None. Reads no secret.",
            "Nothing. Runs `ffmpeg -version`, `ffmpeg -encoders`, and `ffprobe -version`.",
            "0 when both tools work (a build that is not the pinned one is a warning and passes), 1 when one is missing, does not run, or cannot encode libx264.",
            CheckCodesFor("ffmpeg")
        ),
        new(
            "check runtime",
            "None. Reads no secret and no setting.",
            "Nothing. Reads `runtime.txt` beside the exe. `package-release.ps1` runs it on the packaged exe and writes the runtime into the zip's `runtime.txt` (#462).",
            CheckExit,
            CheckCodesFor("runtime")
        ),
        new(
            "check autostart",
            "None. Reads no secret and no password.",
            "Nothing. Runs `schtasks /Query /TN HeroesReplay-live /XML` and reads the Winlogon `AutoAdminLogon`, `DefaultUserName` and `AutoLogonCount` values.",
            "0 always unless the read throws (no task, a task for another install, auto-logon off, for another user, or counted are warnings), 1 on a parse error or an unexpected error.",
            CheckCodesFor("autostart")
        ),
        new(
            "check storage",
            "None. Reads no secret.",
            "Nothing. Measures `Location:DataDirectory` and `%LOCALAPPDATA%\\HeroesReplay` and reads `housekeeping.json`.",
            "0 always unless the read throws (a pass that never ran, ran more than 3 `Housekeeping:Interval` ago, or failed is a warning), 1 on a parse error or an unexpected error.",
            CheckCodesFor("storage")
        ),
        new(
            "doctor",
            "None. Not elevated. Safe on DESKTOP-8SJEK72 while it streams. Network for `check connectivity` and one GitHub API GET (`update check`); OBS is read only when obs64 runs.",
            "Nothing. Read only (#634): `services status`'s report, the `check` targets connectivity, storage, autostart, ffmpeg, runtime and config, `obs status`, the read-only `obs inspect` (Get requests only, `ObsReadOnly`), `update check`, `status.json`, `supervisor.json`, the role logs (opened shared, never by size), `apply-release*.log`, `Data\\Standard`, the YouTube quota, retry and publication files, `requests.json`, `MachineHealth`, and Windows (System and Application events, two registry keys opened read-only, volumes, adapters). No websocket write, role control, Aspire or otel query, or quota-spending YouTube call; secrets are masked. Each slow read has `Doctor:ReadTimeout` (15 s), the run `Doctor:Timeout` (60 s); thresholds are `Doctor:*`.",
            "0 GREEN, 1 AMBER (a warning), 2 RED (a failure). 1 also on a parse error.",
            [.. CodesIn(typeof(DoctorCodes))]
        ),
        new(
            "client configure",
            "Heroes of the Storm closed (it rewrites `Variables.txt` on exit).",
            "Writes root and account `Variables.txt` (windowed 1080p, AhliObs) and copies the AhliObs `.StormInterface` into Documents.",
            "0 when the interface was copied, 1 otherwise or on an unexpected error."
        ),
        new(
            "client status",
            "None.",
            "Nothing. Reads `Variables.txt` and the interface.",
            "0 when the preset matches, 1 on a mismatch, when the status cannot be read, or on a parse error.",
            [ClientCommand.PresetOk, ClientCommand.PresetMismatch, ClientCommand.StatusError]
        ),
        new(
            "client firewall",
            "An elevated shell, for adding rules itself or for `--install-task`/`--remove-task` (the only command that needs one). Unelevated it starts the installed `HeroesReplay-firewall` task.",
            "Adds the inbound rule `HeroesReplay inbound Base<build>` for each installed client exe that no enabled Allow rule covers; replaces duplicates of its own rule. `--install-task` also registers the `HeroesReplay-firewall` scheduled task (SYSTEM, at startup and logon, startable by this user without UAC), which spectate starts unelevated when a client build has no rule; `--remove-task` deletes it and adds nothing.",
            "0 when every installed client has an Allow rule (or the task was deleted), 1 when a client still has no Allow rule (unelevated without the task, or a rule could not be added), or when `--install-task`/`--remove-task` is not elevated or fails."
        ),
        new(
            "otel up",
            "The Aspire CLI: the pinned copy `deps install` puts in `Dependencies:Directory\\aspire` (installed here when missing), a source tree's dotnet tool, or `aspire` on PATH.",
            "Starts the Aspire dashboard (UI :18888, OTLP :4317), records its pid, and opens the UI in the default browser. It is the only command that opens it: services and spectate start the dashboard headless.",
            "0 when the dashboard listens, 1 otherwise."
        ),
        new(
            "otel down",
            "None. It stops only a dashboard this CLI started.",
            "Stops the dashboard this CLI started (its recorded pid tree).",
            "0 when it stopped it or nothing was running, 1 when it could not stop it."
        ),
        new("otel status", "None.", Nothing, "0 when OTLP :4317 listens, 1 otherwise."),
        new(
            "mcp",
            "Run by an MCP client over stdio (`.mcp.json`).",
            "Nothing: every tool is read-only, and the OBS tools send only Get requests and never return the stream key. Logs go to stderr.",
            "Runs until the client closes stdin.",
            [
                ObsUnavailableException.Unreachable,
                ObsUnavailableException.AuthenticationFailed,
                ObsLiveRead.PasswordUnresolved,
                ObsLiveRead.SettingsUnreadable,
                ObsLiveRead.RequestFailed,
                ObsLiveRead.SourceNotFound,
            ]
        ),
        new(
            "twitch connect",
            "Twitch token with the chat and redemption scopes. Dev turns every side effect off (`DryRunMode`). "
                + LiveAsk,
            "Joins chat, syncs channel-point rewards, queues redemptions in `Data\\requests.json`, and opens and resolves Blue/Red predictions, or the rating guess (Bronze to Master) for a Blind Rating replay.",
            Blocks
        ),
        new(
            "twitch say",
            "`--message`. Sends to the live channel's chat when the settings name it.",
            "Sends one chat message.",
            "0 when sent, 1 without `--message` or when chat did not join the channel."
        ),
        new(
            "twitch rewards generate",
            "None.",
            "Writes the default catalog to `Data\\custom-rewards.json`. Does not call Twitch.",
            Finishes
        ),
        new(
            "twitch rewards submit",
            "A broadcaster token with `channel:manage:redemptions`.",
            "Creates or updates the channel-point rewards on the channel and deletes leftover Unranked Draft rewards.",
            Finishes
        ),
        new("twitch rewards list", "A broadcaster token.", Nothing, Finishes),
        new(
            "twitch rewards remove-unranked-draft",
            "A broadcaster token with `channel:manage:redemptions`.",
            "Deletes `(UD)` / Unranked Draft rewards only.",
            Finishes
        ),
        new(
            "twitch rewards test",
            "None.",
            "Runs the local reward handler as if a viewer redeemed (`--title`, `--message`): it can queue a request in `Data\\requests.json`.",
            Finishes
        ),
        new(
            "twitch predictions test",
            "A token with `channel:manage:predictions`. Creates a real prediction on the configured channel.",
            "Creates a 30 s Blue/Red prediction, then resolves (`--outcome Blue|Red`) or cancels it (default).",
            "0 when it finishes. 1 on any other `--outcome` (a parse error) or an unexpected error."
        ),
        new(
            "youtube uploader",
            "`Data\\client_secrets.json` and consent for real uploads; dev and base settings are a dry run. "
                + LiveAsk,
            "Uploads recordings from `Data\\Contexts` (private, scheduled by the publication budget), deletes each mp4 after its insert, and runs the library pass. Dry run writes `youtube-dry-run.json` instead.",
            Blocks
        ),
        new(
            "youtube library",
            "The `{ChannelId}-library` consent; run once at the machine to grant it.",
            "Records missing videos in `Data\\youtube-library.jsonl` and inserts playlist items (50 units each). Dry run writes `Data\\youtube-library-dry-run.json` and calls nothing.",
            "With `--once`: 0 when the pass finished, 1 when it failed. Without it, runs until stopped."
        ),
        new(
            "youtube preview",
            "A `.StormReplay` (`--replay`), ideally with a cache-style name (`<id>_<mode>_<rank>_<map>_...`) for the mode and rank, and the heroes-data2 catalog under `Location:DataDirectory`.",
            "Prints the title, description lines and tags the replay would get, with highlights on unless `--configured`, and with `--insights` the `insights.json` spectate would write. Offline and read-only: no YouTube, Heroes Profile, game or OBS.",
            "0 when the replay parsed. 1 for a missing file or a replay that does not parse."
        ),
        new(
            "youtube views",
            "`Data\\youtube-library.jsonl` and `Data\\youtube-views.json` under `Location:DataDirectory`, or `--library` and `--views`. The view counts are there once the library pass has read them (`YouTube:LibraryViews`). A missing file counts as empty.",
            Nothing,
            Finishes
        ),
        new(
            "heroesprofile download",
            "`HeroesProfileApi:ApiKey`.",
            "Downloads Storm League replays into `Data\\Standard` and requested ones into `Data\\Requests`; keeps the hero statistics current while `YouTube:Titles:StatHooks:Enabled`. A Standard replay whose download Heroes Profile refuses with an HTTP status is skipped (replay id and status logged), not counted as an outage. Does not launch the game.",
            Blocks
        ),
        new(
            "heroesprofile hero-stats",
            "`HeroesProfileApi:ApiKey` with a plan that allows the statistics calls. About 92 calls and 15 to 20 minutes.",
            "Writes `Data\\HeroesProfile\\hero-stats\\<patch>-<code>.json` and deletes files older than the newest two patches.",
            "0 when a file was written, 1 on a 401 or 403, a 422, or when nothing was written."
        ),
        new(
            "heroesprofile patch-index",
            "`HeroesProfileApi:ApiKey`.",
            "Nothing, unless `--write`: then it stores `MinReplayId` in `appsettings.json`.",
            "0 when it finishes, 1 when the latest replay's version or (with `--write`) `appsettings.json` or its `MinReplayId` cannot be found."
        ),
        new(
            "heroesprofile sample",
            "`HeroesProfileApi:ApiKey`; `--output` must not be a spectate queue folder.",
            "Downloads the newest listed replays of `--map` into `--output` until `--count` are there or the listing runs out. A download that still fails after the Heroes Profile retries (a 429 waits for `Retry-After`) is skipped: its replay id and HTTP status are logged, its partial file is deleted, and the summary lists each skip with its reason.",
            "0 when at least one listed replay is in `--output` (downloaded or already there), even with skips. 1 when `--count` is out of 1 to 20, `--output` is a queue folder, nothing was listed, or every listed replay was skipped."
        ),
        new(
            "services start",
            "No supervisor running in any session (with `--supervise`). On TOWER-DEV prove supervision with `--roles download,youtube` only. "
                + LiveAsk,
            "Starts the roles as separate processes (spectate, twitch, download, youtube), updates the OBS collection paths while OBS is closed, starts the Aspire dashboard when needed, and with `--supervise` keeps this console as the supervisor. Never starts Twitch ingest.",
            "0 when every role is ready (with `--supervise`: when supervision ends). 1 on an unknown role, a running supervisor, or a role that did not start."
        ),
        new(
            "services ensure",
            "This install's build. Starts nothing while another build, a stop, a stale role, or a supervisor that owns the restart is in the way.",
            "Starts only the requested roles that are down, through the same checks as `services start`; never stops a running role. With `--supervise`, becomes the supervisor when none runs.",
            "0 for `service.ensure_noop` or `service.ensure_started`; 1 for every other code or a parse error.",
            CodesIn(typeof(ServiceEnsureCodes))
        ),
        new(
            "services stop",
            LiveAsk,
            "Writes `services.stop`, stops the supervisor, then the roles (kills any still running after 20 s), and closes Heroes of the Storm. A role process from this install that `services.json` does not list, found by its command line, is stopped like a role but never recorded: a hand-started `spectate file` (#381), or any role (`spectate`, `twitch connect`, `heroesprofile download`, `youtube uploader`) running next to a dead pid in `services.json` (#397). With no services recorded the game is closed too; a role from another install is never touched, and while its spectate runs the game is left to it. Then closes each `HeroesSwitcher_x64` that has no Heroes child (`CloseMainWindow`, then a kill after 5 s) and leaves one whose Heroes child still runs; the `Heroes of the Storm:` line names each switcher (#359). Once every role has exited, sends `StopRecord` for a recording spectate claimed in `obs-recording.json` and left running, when the claiming spectate is dead (pid and start time) and the duration matches the claim (#318, #342). Never stops an OBS stream, and never kills OBS: a forced kill takes the role's process tree but leaves any obs64 in it running, with what that OBS started, and prints one line with `service.role_kill_spared_obs` (#409).",
            "0 when every role and the supervisor exited, the game and every `HeroesSwitcher_x64` without a Heroes child closed, OBS is closed or not streaming, and no recording spectate started is left running. 1 otherwise, including a running OBS whose websocket does not answer on an install that streams, and a claimed recording that OBS refused to stop or that could not be checked.",
            [RoleProcessTree.ObsSparedCode]
        ),
        new(
            "services shutdown",
            "Only for a restart or a scheduled downtime: it ends a live stream. " + LiveAsk,
            "Everything `services stop` does, then (once every role, the supervisor and the game stopped, or with `--force`) sends `StopStream` and `StopRecord` for the outputs OBS reports active and waits up to 15 s for both to end, asks each obs64 to close (`CloseMainWindow`) and kills one still running after 20 s. With `--restart` or `--poweroff`, then runs `shutdown /r` or `/s /t <--delay, 10> /d p:0:0` (event 1074, planned), only when everything closed unless `--force`; `shutdown /a` cancels it. The `HeroesReplay-live` task starts the stack at the next logon (`check autostart`).",
            "0 when every role, the supervisor, the game and OBS closed and, with `--restart` or `--poweroff`, shutdown.exe accepted the request. 1 otherwise, including both flags at once or a `--delay` outside 0 to 600."
        ),
        new(
            "services status",
            "None. Over SSH the supervisor's mutex is not visible, so `supervisor.json` decides.",
            Nothing,
            "0 when no role is failed, stale, or degraded; 1 otherwise.",
            [
                .. CodesIn(typeof(ServiceHealthCodes)),
                HeroesProfileApiProbe.RejectedCode,
                HeroesProfileApiProbe.UnreachableCode,
                TwitchTokenProbe.InvalidCode,
                TwitchTokenProbe.UnreachableCode,
                YouTubeOAuthProbe.InvalidCode,
                YouTubeOAuthProbe.MissingCode,
                YouTubeOAuthProbe.UnreachableCode,
                YouTubeUploaderHealth.QuotaBlockedCode,
                YouTubeUploaderHealth.NotPublishingCode,
                ObsWebsocketProbe.RejectedCode,
                ObsWebsocketProbe.UnreachableCode,
            ]
        ),
        new(
            "services reset",
            "A running supervisor (any session; over SSH `supervisor.json` decides).",
            "Appends the role to `services.reset`. The supervisor takes it on its next pass, gives that role its whole restart budget back, and logs `service.role_reset`; a role it left down (`service.restart_budget_exhausted`) restarts after the first backoff, a copy started by hand is taken over when it heartbeats and replaced when it does not, and a running role carries on. No other role, and not the stream, is touched (#480).",
            "0 when the supervisor took the request; 1 for an unknown role, no running supervisor, or a request not taken within 15 s (it stays queued).",
            [ServiceSupervision.RoleResetCode]
        ),
        new(
            "services supervise",
            "Roles recorded by `services start`; no other supervisor in any session.",
            "Restarts failed roles with backoff, kills and restarts stale ones, writes `supervisor.json` and its log, and makes a live stream safe when spectate stays down (`ServiceRestart:SpectateDownObs`). Before a restart it takes over a live, heartbeating process of that role from this install that `services.json` does not track, and kills one it cannot watch, so a role never runs twice or unsupervised (#397). With `ServiceRestart:ObsWatchdog` (prod) and streaming desired (`OBS:StreamingEnabled` and the machine arm), it starts OBS when obs64 is gone and restarts it (CloseMainWindow, then a kill) when its websocket has not answered for `OBS:HungAfter` (3 min) and the stream is not live; it never passes `--startstreaming`, never kills OBS while its stream bytes advance, and does nothing once `services stop` is under way (#398). It starts OBS detached through `cmd /c start`, the same launcher as spectate's, and a role kill leaves any obs64 in the role's tree running (#409). A role whose .NET runtime folder a .NET update removed under it (`runtime.serviced`, #450) is killed and restarted at once with no backoff; spectate stops between replays by itself and is started again once it exits. When the supervisor's own runtime is serviced, it starts `services supervise` in a new console, which waits for it to exit and takes over, and exits; the roles keep running.",
            "Runs until `services stop` or Ctrl+C (which leaves the roles unsupervised), or until it hands over off a serviced runtime (0). 1 when a supervisor already runs.",
            [
                ServiceHealthCodes.RestartBudgetExhausted,
                ServiceSupervision.RoleAdoptedCode,
                ServiceSupervision.UntrackedRoleKilledCode,
                RoleProcessTree.ObsSparedCode,
                ObsWatchdogState.ProcessMissingCode,
                ObsWatchdogState.WebsocketHungCode,
                ObsWatchdogState.ExhaustedCode,
                ServiceHealthCodes.RuntimeServiced,
            ]
        ),
        new(
            "services refresh",
            "Spectate runs it between replays when `StackRefresh:Enabled` and the refresh is due (prod: every 30 days). By hand it ends a live stream for a minute or two: on DESKTOP-8SJEK72 only in a scheduled downtime. `--check` is read only.",
            "Writes `%LOCALAPPDATA%\\HeroesReplay\\stack-refresh.json` (attempt, outcome, OBS versions) and appends to `logs\\stack-refresh.log`. Waits for `--after-pid` to exit, then does what `services shutdown` does without a power action (the stack, then `StopStream`/`StopRecord` and OBS closed), stops the Aspire dashboard (`StackRefresh:RestartDashboard`), runs the OBS update task when `StackRefresh:ObsUpdateTask` names one and OBS closed, clears `services.stop`, and starts the stack again through `HeroesReplay-live` (else `services start --supervise`). The stack is started again even when something did not stop cleanly.",
            "0 when everything stopped and closed, the OBS update (if any) succeeded and the stack started again. 1 otherwise (`partial` or `failed` in the state file). `--check` exits 0."
        ),
        new(
            "services install-obs-update-task",
            "Once, from an elevated shell, as the user the stack runs as. Needs winget.",
            "Registers (or with `--remove` deletes) the scheduled task `HeroesReplay-obs-update`: `winget upgrade --id OBSProject.OBSStudio --exact --silent` with highest privileges and no trigger, so the unelevated stack refresh can start it with `schtasks /Run` and no UAC prompt. Nothing uses it until `StackRefresh:ObsUpdateTask` names it.",
            "0 when schtasks registered (or deleted) the task. 1 when the shell is not elevated, winget is missing, or schtasks failed."
        ),
        new(
            "services schedule",
            "None. Read-only.",
            "Nothing. Prints whether Schedule is on, the current phase, and the next warmup.",
            "0."
        ),
        new(
            "services install-schedule",
            "Run once from the release install on the stream PC. No administrator rights.",
            "Registers (or with `--remove` deletes) the scheduled task `HeroesReplay-wake`: it wakes the machine at the next warmup and starts `services start --supervise`. Sleep and hibernate keep the logon session, so `HeroesReplay-live` does not run again.",
            "0 when schtasks registered or deleted the task. 1 otherwise."
        ),
        new(
            "services schedule-sleep",
            "Spectate runs it after the drain when `Schedule:Power` is Sleep or Hibernate. By hand it ends a live stream: on DESKTOP-8SJEK72 only in a scheduled downtime.",
            "Waits for `--after-pid`, then does what `services shutdown` does without a power action, arms `HeroesReplay-wake` for the next warmup, and sleeps or hibernates only when that task is registered. If the wake task cannot be armed, the machine stays awake.",
            "0 when the machine slept or hibernated, or Power is None. 1 when the stack did not close, the wake task was not armed, or Windows refused the sleep."
        ),
        new(
            "services install-task",
            "Run once from the release install on the stream PC. No administrator rights.",
            "Registers (or with `--remove` deletes) the scheduled task `HeroesReplay-live` that runs `services start --supervise` at logon, then warns when Windows would not log that user on by itself after a restart (the `check autostart` reasons).",
            Finishes
        ),
        new(
            "obs arm",
            "Only on the stream PC, or on TOWER-DEV for a stream proof.",
            "Writes `%LOCALAPPDATA%\\HeroesReplay\\stream-armed`. OBS is not touched.",
            "0 when armed, 1 when the file could not be written."
        ),
        new(
            "obs disarm",
            "None.",
            "Deletes the arm file. A live stream keeps running.",
            "0 when disarmed or already not armed, 1 when the file could not be deleted."
        ),
        new(
            "obs status",
            "None. Does not connect to OBS or resolve secrets.",
            Nothing,
            "0 unless the settings cannot be loaded (1).",
            [
                ObsCommand.IngestReady,
                ObsStreamArm.NotArmedReason,
                ObsCommand.StreamingDisabled,
                ObsLiveRead.SettingsUnreadable,
            ]
        ),
        new(
            "obs pages",
            "None. OBS optional.",
            "Writes `Data\\queue.html` and `Data\\prediction-report.html`, then reloads the browser sources that show them (`refreshnocache`) unless `--no-reload` or OBS is closed. The reload is the only OBS change.",
            "0 when every page was written, 1 when one could not be."
        ),
        new(
            "obs inspect",
            "OBS running with its WebSocket server. Safe on the live box.",
            "Nothing. Get requests only; the stream key is never read out.",
            "0 when OBS was read, 1 when it could not be.",
            [
                ObsUnavailableException.Unreachable,
                ObsUnavailableException.AuthenticationFailed,
                ObsLiveRead.PasswordUnresolved,
                ObsLiveRead.SettingsUnreadable,
                ObsLiveRead.RequestFailed,
            ]
        ),
        new(
            "obs validate",
            "OBS running with its WebSocket server. Safe on the live box. Over SSH a path through the `C:\\heroesreplay` junction is checked at the junction's target, and one it cannot check is `obs.file_unverifiable`, a warning (skill `heroes-replay-obs`).",
            "Nothing. Get requests only.",
            "0 when no finding is an error, 1 otherwise or when OBS cannot be read.",
            [
                .. CodesIn(typeof(ObsValidator)),
                .. CodesIn(typeof(ObsSelection)),
                ObsUnavailableException.Unreachable,
                ObsUnavailableException.AuthenticationFailed,
                ObsLiveRead.PasswordUnresolved,
                ObsLiveRead.SettingsUnreadable,
                ObsLiveRead.RequestFailed,
            ]
        ),
        new(
            "obs plan",
            "None. Reads files only (no websocket), so it is safe while OBS runs.",
            "Nothing. Compares the live collection with the install's `obs/Default.json` and the template it was last written from.",
            "0 when nothing conflicts, 1 on a conflict or when the settings, the collection, or the template cannot be read.",
            [.. CodesIn(typeof(ObsPlanCodes)), ObsLiveRead.SettingsUnreadable]
        ),
        new(
            "obs apply",
            "None without `--backup` (reads files only, also while OBS runs). With `--backup`: OBS closed (refused while it runs), no release rollback waiting. "
                + LiveAsk,
            "Nothing without `--backup`. With it: makes the stable asset copy when `OBS:StableAssets` is on, backs up the live collection, writes the three-way merge (the template's changes, the operator's overrides, additions and removals kept) atomically, saves the template in `%LOCALAPPDATA%\\HeroesReplay\\obs\\templates`, and records it in `managed-collections.json` and `apply-undo.json` (`obs restore` of that backup puts the record back).",
            "0 when merged, in sync, or ready (without `--backup`); 1 when refused (conflict, unknown base, OBS running, a waiting rollback, an unverified merge, a worktree asset folder) or the settings, the collection, or the template cannot be read.",
            [.. CodesIn(typeof(ObsApplyCodes)), ObsLiveRead.SettingsUnreadable]
        ),
        new(
            "obs backup",
            "None. Reads the live collection only, so it is safe while OBS runs.",
            "Copies the live collection into `%LOCALAPPDATA%\\HeroesReplay\\obs\\backups` (the newest 10 are kept), unless `--list`.",
            "0 when backed up or listed, 1 when the settings cannot be read, there is no collection, or the copy failed.",
            [
                ObsBackupCodes.BackedUp,
                ObsBackupCodes.Listed,
                ObsBackupCodes.CollectionMissing,
                ObsBackupCodes.Failed,
                ObsLiveRead.SettingsUnreadable,
            ]
        ),
        new(
            "obs restore",
            "OBS closed (refused while it runs). A backup of this collection. " + LiveAsk,
            "Backs up the current collection, then writes the backup over it atomically and clears a waiting release rollback. `managed-collections.json` is not changed, unless the backup is the one `obs apply` took: then its record goes back to what it was before the apply.",
            "0 when restored or already the same, 1 when nothing was restored.",
            [
                ObsBackupCodes.Restored,
                ObsBackupCodes.AlreadyRestored,
                ObsBackupCodes.ObsRunning,
                ObsBackupCodes.BackupMissing,
                ObsBackupCodes.BackupOther,
                ObsBackupCodes.BackupInvalid,
                ObsBackupCodes.Failed,
                ObsLiveRead.SettingsUnreadable,
            ]
        ),
        new(
            "config effective",
            "None. Resolves no `op://` reference.",
            "Nothing. Secrets are always redacted.",
            "0 when printed, 1 when `appsettings.json` is missing or unreadable, or `--section` matches nothing.",
            CodesIn(typeof(ConfigurationProvenance))
        ),
        new(
            "obs bundle",
            "An install or publish folder with `obs\\Default.json` (`--install`, default this exe's folder). No OBS needed.",
            "Nothing, unless `--write` (packaging only, refused in a source checkout): then it writes `obs\\bundle.manifest`.",
            "0 when the files match (or there is no manifest), 1 on `obs.bundle_invalid`, `obs.bundle_missing`, or a failed `--write`.",
            [ObsValidator.BundleInvalid, ObsValidator.BundleMissing]
        ),
        new(
            "update check",
            "Network access to the GitHub API.",
            "Nothing. Does not download or restart.",
            "0 when the latest release was read, 1 when it could not be or has no `heroesreplay-win-x64.zip`."
        ),
        new(
            "update preserve-min-replay-id",
            ReleaseOnly,
            "Writes the higher `MinReplayId` into the new install's `appsettings.json`.",
            "0 when done, 1 when a file cannot be read or written."
        ),
        new(
            "update release-health",
            ReleaseOnly,
            Nothing,
            "0 healthy; 1 while `Release:HealthWindow` is open (without `--wait`); 2 a role down or stale, or every replay failed (roll back); 3 a stop was requested (no verdict); 4 nothing playable (inconclusive, keep)."
        ),
        new(
            "update migrate-stream-arm",
            ReleaseOnly,
            "Arms this machine once when the replaced install streamed (`OBS:StreamingEnabled` true).",
            "0 when done or not needed, 1 when the settings or the arm file could not be read or written."
        ),
        new(
            "update install-obs",
            ReleaseOnly,
            "Checks the release's `obs` folder against `obs\\bundle.manifest`, then replaces a managed collection (with a backup), merges the template's changes into a custom one where the operator only added (keeping the additions), keeps any other custom one, saves the templates in `%LOCALAPPDATA%\\HeroesReplay\\obs\\templates`, and installs the profile template only when the machine has none. Writes nothing while OBS runs.",
            "0 when done or deferred, 1 on `obs.bundle_invalid` or a failed copy.",
            [ObsValidator.BundleInvalid]
        ),
        new(
            "update restore-obs",
            ReleaseOnly + " Runs on a rollback.",
            "Puts back the collection the restored install ran with: written while OBS is closed, or swapped in through `{collection}-next` while it runs, or left pending in `restore-pending.json`.",
            "0 when restored or nothing to do, 1 when the collection was kept (custom, unreadable, another install's record) or OBS stayed on the spare."
        ),
        new(
            "update launcher",
            ReleaseOnly,
            "Rewrites `%LOCALAPPDATA%\\HeroesReplay\\start-live.cmd` to `services start --supervise` (keeping `start-live.cmd.previous`), or puts the previous one back with `--restore`.",
            "0 when done, 1 without `--install` (and no `--restore`) or when the file could not be written."
        ),
        new(
            "deps install",
            "Network access to the pinned download URL. CI never runs it.",
            "Downloads, checks, and installs `ffmpeg.exe` and `ffprobe.exe` into `<dir>\\ffmpeg` (staged, then moved into place); nothing when the pinned build is already there.",
            "0 when installed or already installed, 1 when the download, the hash, or the copy failed.",
            [DepsCommand.Installed, DepsCommand.AlreadyInstalled, DepsCommand.Failed]
        ),
        new(
            "storage report",
            "None. Reads no secret. Safe beside a running stack: without `--apply` it only reads.",
            "Nothing without `--apply`. With `--apply` it runs the housekeeping pass now, as the supervisor does every `Housekeeping:Interval`: each enabled pruner removes what its plan names (nothing under `Housekeeping:DryRun`), and it writes `housekeeping.json`.",
            "0 when the report is printed, 1 when a pruner failed under `--apply`, on a parse error, or on an unexpected error.",
            [
                StorageReport.ReportCode,
                StorageReport.AppliedCode,
                StorageReport.DryRunCode,
                StorageReport.ApplyFailedCode,
            ]
        ),
    ];

    /// <summary>Every command that runs something: a leaf, or a group with its own action (<c>check</c>).</summary>
    public static IReadOnlyList<(string Path, Command Command)> Runnable(Command root)
    {
        var commands = new List<(string, Command)>();
        void Walk(Command command, string prefix)
        {
            foreach (Command child in command.Subcommands.Where(child => !child.Hidden))
            {
                string path = prefix == null ? child.Name : prefix + " " + child.Name;
                if (child.Action != null || child.Subcommands.Count == 0)
                {
                    commands.Add((path, child));
                }

                Walk(child, path);
            }
        }

        Walk(root, null);
        return commands;
    }

    /// <summary>The Markdown for <see cref="RelativePath"/>, in command tree order.</summary>
    public static string Render(Command root)
    {
        Dictionary<string, CommandFacts> facts = Facts.ToDictionary(
            fact => fact.Path,
            StringComparer.Ordinal
        );
        var text = new StringBuilder();
        text.Append("# heroesreplay command reference\n\n");
        text.Append(
            "Generated from the command tree and `CommandReference.Facts` (`src/HeroesReplay.CLI/Commands/CommandReference.cs`). Do not edit by hand: change the command or its entry, then run `dotnet test heroes-replay.slnx --filter CommandReference` with `"
                + WriteVariable
                + "=1`. `AgentDocsTests` fails when a command or a stable code has no entry, or when this file is stale.\n\n"
        );
        text.Append(
            "Each command: what must be true first, what it changes, its exit codes, and the stable codes it prints (`--output json` `code`, or a finding or role `code`). The `--output text|json` contract is in `SKILL.md`.\n"
        );
        foreach ((string path, Command command) in Runnable(root))
        {
            text.Append("\n## `").Append(path).Append("`\n\n");
            text.Append(OneLine(command.Description)).Append("\n\n");
            string options = Options(command);
            if (options.Length > 0)
            {
                text.Append("- **Options:** ").Append(options).Append('\n');
            }

            if (facts.TryGetValue(path, out CommandFacts fact))
            {
                text.Append("- **Before:** ").Append(fact.Before).Append('\n');
                text.Append("- **Changes:** ").Append(fact.Changes).Append('\n');
                text.Append("- **Exit:** ").Append(fact.Exit).Append('\n');
                if (fact.Codes is { Count: > 0 })
                {
                    text.Append("- **Codes:** ")
                        .Append(
                            string.Join(
                                ", ",
                                fact.Codes.Distinct().Select(code => "`" + code + "`")
                            )
                        )
                        .Append('\n');
                }
            }
        }

        return text.ToString();
    }

    /// <summary>The public string constants of <paramref name="type"/> that look like stable codes.</summary>
    public static IReadOnlyList<string> CodesIn(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue())
            .Where(value => value.Contains('.', StringComparison.Ordinal))
            .ToList();

    private static IReadOnlyList<string> CheckCodesFor(string target) =>
        CheckCodes
            .All.Where(code =>
                code.StartsWith(CheckCodes.For(target, string.Empty), StringComparison.Ordinal)
            )
            .ToList();

    private static string Options(Command command)
    {
        IEnumerable<Option> own = command.Options;
        IEnumerable<Option> inherited = Ancestors(command)
            .SelectMany(parent => parent.Options)
            .Where(option => option.Recursive);
        return string.Join(
            ", ",
            own.Concat(inherited)
                .Where(option => !option.Hidden && option.Name is not ("--help" or "--version"))
                .Select(Describe)
        );
    }

    /// <summary><c>`--name`</c>, then its aliases and whether it is required in parentheses.</summary>
    private static string Describe(Option option)
    {
        List<string> notes = option.Aliases.Order().Select(alias => "`" + alias + "`").ToList();
        if (option.Required)
        {
            notes.Add("required");
        }

        return "`"
            + option.Name
            + "`"
            + (notes.Count == 0 ? string.Empty : " (" + string.Join(", ", notes) + ")");
    }

    private static IEnumerable<Command> Ancestors(Command command)
    {
        for (
            Command parent = command.Parents.OfType<Command>().FirstOrDefault();
            parent != null;
            parent = parent.Parents.OfType<Command>().FirstOrDefault()
        )
        {
            yield return parent;
        }
    }

    private static string OneLine(string text) =>
        string.Join(
            " ",
            (text ?? string.Empty).Split(
                ['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        );
}
