using System;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.Obs.Collection;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.Shared;
using Microsoft.Extensions.Configuration;

namespace HeroesReplay.CLI.Commands.Update;

public class UpdateCommand : Command
{
    public UpdateCommand()
        : base(
            "update",
            "Compare this install with the latest GitHub Release. A source build does not replace itself."
        )
    {
        Subcommands.Add(CheckCommand());
        Subcommands.Add(PreserveMinReplayIdCommand());
        Subcommands.Add(ReleaseHealthCommand());
        Subcommands.Add(MigrateStreamArmCommand());
        Subcommands.Add(InstallObsCommand());
        Subcommands.Add(RestoreObsCommand());
        Subcommands.Add(LauncherCommand());
    }

    private static Command RestoreObsCommand()
    {
        var command = new Command(
            "restore-obs",
            "Called by apply-release.ps1 on a rollback, while the failed build is still installed: put back the OBS scene collection the restored install (--previous) ran with, the backup taken before the failed release first wrote it (%LOCALAPPDATA%\\HeroesReplay\\obs\\release-rollback.json). OBS closed: the backup's bytes are written back. OBS running: it goes in through the spare collection {collection}-next without stopping the stream or a recording (OBS:LiveCollectionSwap); when that cannot run, the restore waits in restore-pending.json (services status shows it) until the restored build finds OBS closed or swaps it at its next replay. A custom collection is never overwritten, and nothing happens when the release did not write the collection. Exit 1 when the collection was kept as it is (custom, unreadable, another install's record) or OBS stayed on the spare."
        );
        Option<string> previous = new("--previous")
        {
            Description =
                "The install being restored (app.previous). Its obs\\Default.json must be the template the record names.",
            Required = true,
        };
        Option<string> install = new("--install")
        {
            Description =
                "The failed install, for its settings and obs\\Default.json. Default: this exe's folder.",
        };
        Option<string> environment = EnvironmentOption();
        command.Options.Add(previous);
        command.Options.Add(install);
        command.Options.Add(environment);
        command.SetAction(
            (parseResult, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    RestoreObs(
                        parseResult.GetValue(previous),
                        parseResult.GetValue(install),
                        parseResult.GetValue(environment)
                    )
                );
            }
        );
        return command;
    }

    private static int RestoreObs(string previous, string install, string environment)
    {
        string failed = string.IsNullOrWhiteSpace(install)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(install);
        OBSSettings obs;
        try
        {
            obs = ServiceCollectionExtensions.LoadInstallObsSettings(failed, environment).Obs;
        }
        catch (Exception e)
        {
            // Without settings there is no websocket to swap through; a write while OBS is closed still works.
            Console.Error.WriteLine(
                $"The settings in {failed} could not be read, so the live swap is off. {e.Message}"
            );
            obs = new OBSSettings { LiveCollectionSwap = false };
        }

        try
        {
            ObsRollbackResult result = ObsCollectionRollback.Restore(
                new ObsRollbackRequest
                {
                    Managed = ObsManagedFiles.ForThisUser(),
                    PreviousTemplatePath = Path.Combine(
                        Path.GetFullPath(previous),
                        "obs",
                        "Default.json"
                    ),
                    FailedTemplatePath = Path.Combine(failed, "obs", "Default.json"),
                    ObsIsRunning = NamedProcess.IsRunning(ObsLaunchDecision.ProcessName),
                    OpenSwitch = obs.LiveCollectionSwap
                        ? () =>
                            ObsWebsocketCollectionSwitch.Open(
                                obs.WebSocketEndpoint,
                                SecretResolver.Resolve(obs.WebSocketPassword)
                            )
                        : null,
                }
            );
            string line = $"OBS rollback ({result.Outcome}): {result.Message}";
            if (result.Ok)
            {
                Console.WriteLine(line);
                return 0;
            }

            Console.Error.WriteLine(line);
            return 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"The OBS collection was not put back. {e.Message}");
            return 1;
        }
    }

    private static Command LauncherCommand()
    {
        var command = new Command(
            "launcher",
            "Called by apply-release.ps1: rewrite %LOCALAPPDATA%\\HeroesReplay\\start-live.cmd to start every role supervised (services start --supervise), keeping the replaced one as start-live.cmd.previous. With --restore, put that one back for a rollback."
        );
        Option<string> install = new("--install")
        {
            Description = "The install the launcher starts.",
        };
        Option<string> environment = EnvironmentOption();
        Option<bool> restore = new("--restore")
        {
            Description = "Put start-live.cmd.previous back instead of rewriting.",
        };
        Option<string> stateDirectory = new("--state-dir")
        {
            Description = "Where start-live.cmd is. Default %LOCALAPPDATA%\\HeroesReplay.",
        };
        command.Options.Add(install);
        command.Options.Add(environment);
        command.Options.Add(restore);
        command.Options.Add(stateDirectory);
        command.SetAction(
            (parseResult, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string state = parseResult.GetValue(stateDirectory);
                if (string.IsNullOrWhiteSpace(state))
                {
                    state = ReleaseLauncher.DefaultStateDirectory;
                }

                if (
                    !parseResult.GetValue(restore)
                    && string.IsNullOrWhiteSpace(parseResult.GetValue(install))
                )
                {
                    Console.Error.WriteLine("--install is required unless --restore is given.");
                    return Task.FromResult(1);
                }

                try
                {
                    string environmentName = parseResult.GetValue(environment);
                    Console.WriteLine(
                        parseResult.GetValue(restore)
                            ? ReleaseLauncher.Restore(state)
                            : ReleaseLauncher.Replace(
                                state,
                                parseResult.GetValue(install),
                                string.IsNullOrWhiteSpace(environmentName)
                                    ? "prod"
                                    : environmentName
                            )
                    );
                    return Task.FromResult(0);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"The launcher was not changed. {e.Message}");
                    return Task.FromResult(1);
                }
            }
        );
        return command;
    }

    private static Option<string> EnvironmentOption() =>
        new("--environment")
        {
            Description =
                "appsettings overlay to read (HEROES_REPLAY_ENV). apply-release.ps1 passes the running environment, prod when unset.",
        };

    private static Command MigrateStreamArmCommand()
    {
        var command = new Command(
            "migrate-stream-arm",
            "Called by apply-release.ps1 once: arm this machine for Twitch ingest when the install being replaced has OBS:StreamingEnabled true. Never arms when it is false, and never runs twice."
        );
        Option<string> previous = new("--previous")
        {
            Description = "The install being replaced. Its effective settings are read.",
            Required = true,
        };
        Option<string> environment = EnvironmentOption();
        command.Options.Add(previous);
        command.Options.Add(environment);
        command.SetAction(
            (parseResult, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    MigrateStreamArm(
                        parseResult.GetValue(previous),
                        parseResult.GetValue(environment)
                    )
                );
            }
        );
        return command;
    }

    private static int MigrateStreamArm(string previous, string environment)
    {
        bool streamingEnabled;
        try
        {
            streamingEnabled = ServiceCollectionExtensions
                .BuildConfiguration(Path.GetFullPath(previous), environment)
                .GetValue<bool>("OBS:StreamingEnabled");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(
                $"Stream arm migration did not run. The settings in {previous} could not be read. {e.Message}"
            );
            return 1;
        }

        try
        {
            StreamArmMigrationResult result = StreamArmMigration.Run(
                new ObsStreamArm(),
                streamingEnabled,
                previous
            );
            Console.WriteLine(result.Message);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Stream arm migration failed. {e.Message}");
            return 1;
        }
    }

    private static Command InstallObsCommand()
    {
        var command = new Command(
            "install-obs",
            "Called by apply-release.ps1: check the release's obs folder against obs\\bundle.manifest (sizes and SHA-256) and refuse a mismatch with obs.bundle_invalid (exit 1, nothing written; a release with no manifest installs with a warning), then replace the scene collection HeroesReplay manages with the release's (backed up to %LOCALAPPDATA%\\HeroesReplay\\obs\\backups, written atomically), merge the release's template changes into a custom one where the operator only added scenes, sources, filters, or settings (keeping them), keep any other custom one (a conflict is listed), and install the profile template only when this machine has no profile. Every template it writes from is kept in %LOCALAPPDATA%\\HeroesReplay\\obs\\templates as the base of a later merge. While OBS is running nothing is written; the collection is replaced (or merged) the next time HeroesReplay finds OBS closed. Never copies service.json."
        );
        Option<string> install = new("--install")
        {
            Description = "The install directory that holds obs\\Default.json and appsettings.",
            Required = true,
        };
        Option<string> previous = new("--previous")
        {
            Description =
                "The install being replaced (app.previous). A live collection with its template's scenes and sources is replaced too.",
        };
        Option<string> environment = EnvironmentOption();
        command.Options.Add(install);
        command.Options.Add(previous);
        command.Options.Add(environment);
        command.SetAction(
            (parseResult, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    InstallObs(
                        parseResult.GetValue(install),
                        parseResult.GetValue(previous),
                        parseResult.GetValue(environment)
                    )
                );
            }
        );
        return command;
    }

    private static int InstallObs(string install, string previous, string environment)
    {
        try
        {
            (OBSSettings obs, string dataDirectory) =
                ServiceCollectionExtensions.LoadInstallObsSettings(install, environment);
            foreach (
                string note in ReleaseInstall.InstallObsFiles(
                    new ReleaseObsInstall
                    {
                        InstallDirectory = install,
                        AppData = Environment.GetFolderPath(
                            Environment.SpecialFolder.ApplicationData
                        ),
                        ObsIsRunning = NamedProcess.IsRunning(ObsLaunchDecision.ProcessName),
                        Managed = ObsManagedFiles.ForThisUser(),
                        DataDirectory = dataDirectory,
                        ProfileName = ObsNames.Profile(obs),
                        CollectionName = ObsNames.SceneCollection(obs),
                        PreviousInstall = previous,
                        StableAssets = obs?.StableAssets == true,
                        Runtime = ObsRuntimeValues.From(obs),
                    }
                )
            )
            {
                Console.WriteLine(note);
            }

            return 0;
        }
        catch (ObsBundleInvalidException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"OBS scene files were not copied. {e.Message}");
            return 1;
        }
    }

    private static Command ReleaseHealthCommand()
    {
        var command = new Command(
            "release-health",
            "Called by apply-release.ps1 after it installs a release. Exit 0 once every role in services.json runs with a fresh heartbeat from a process started after --since, and spectate showed match progress (the match clock or the award screen) after it. Exit 1 while Release:HealthWindow is still open (without --wait). When it closes: 2 when a role is down or stale or every replay spectate tried failed (roll back), 4 when spectate had nothing it could play (inconclusive: keep the install). 3 when a stop was requested (no verdict)."
        );
        Option<string> since = new("--since")
        {
            Description =
                "When the new stack was started, UTC in round-trip format. Roles and work from before it do not count.",
            Required = true,
        };
        Option<string> install = new("--install")
        {
            Description =
                "The install whose settings give Release:HealthWindow and ServiceHealth. Default: this exe's folder.",
        };
        Option<string> environment = EnvironmentOption();
        Option<string> window = new("--window")
        {
            Description = "Overrides Release:HealthWindow (hh:mm:ss).",
        };
        Option<bool> wait = new("--wait")
        {
            Description =
                "Check every 15 seconds until the install is healthy, the window closes, or a stop is requested.",
        };
        command.Options.Add(since);
        command.Options.Add(install);
        command.Options.Add(environment);
        command.Options.Add(window);
        command.Options.Add(wait);
        command.SetAction(
            (parseResult, cancellationToken) =>
                Task.FromResult(
                    ReleaseHealthExit(
                        parseResult.GetValue(since),
                        parseResult.GetValue(install),
                        parseResult.GetValue(environment),
                        parseResult.GetValue(window),
                        parseResult.GetValue(wait),
                        cancellationToken
                    )
                )
        );
        return command;
    }

    private static int ReleaseHealthExit(
        string sinceText,
        string install,
        string environment,
        string windowText,
        bool wait,
        CancellationToken cancellationToken
    )
    {
        if (
            !DateTimeOffset.TryParse(
                sinceText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                out DateTimeOffset started
            )
        )
        {
            Console.Error.WriteLine($"--since '{sinceText}' is not a time. Use the o format.");
            return (int)ReleaseHealthVerdict.Unhealthy;
        }

        TimeSpan? overrideWindow = null;
        if (!string.IsNullOrWhiteSpace(windowText))
        {
            if (!TimeSpan.TryParse(windowText, CultureInfo.InvariantCulture, out TimeSpan parsed))
            {
                Console.Error.WriteLine($"--window '{windowText}' is not a time span (hh:mm:ss).");
                return (int)ReleaseHealthVerdict.Unhealthy;
            }

            overrideWindow = parsed;
        }

        IConfiguration settings = InstallSettings(install, environment);
        TimeSpan healthWindow = ReleaseHealth.Window(
            overrideWindow
                ?? settings?.GetSection("Release").Get<ReleaseSettings>()?.HealthWindow
                ?? ReleaseHealth.DefaultWindow
        );
        var check = new ReleaseHealthCheck
        {
            Health = settings?.GetSection("ServiceHealth").Get<ServiceHealthSettings>()
                ?? new ServiceHealthSettings(),
        };
        ReleaseHealthResult result = wait
            ? check.WaitForVerdict(started, healthWindow, cancellationToken)
            : check.Check(started, healthWindow);
        if (!wait)
        {
            Console.WriteLine("Release health " + result.Describe());
        }

        return result.ExitCode;
    }

    // A missing or unreadable appsettings.json leaves the defaults.
    private static IConfiguration InstallSettings(string install, string environment)
    {
        string directory = string.IsNullOrWhiteSpace(install)
            ? Path.GetDirectoryName(Environment.ProcessPath)
            : Path.GetFullPath(install);
        if (
            string.IsNullOrWhiteSpace(directory)
            || !File.Exists(Path.Combine(directory, "appsettings.json"))
        )
        {
            return null;
        }

        try
        {
            return ServiceCollectionExtensions.BuildConfiguration(directory, environment);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException)
        {
            Console.Error.WriteLine(
                $"Release health uses default settings. {directory} could not be read: {e.Message}"
            );
            return null;
        }
    }

    private static Command PreserveMinReplayIdCommand()
    {
        var command = new Command(
            "preserve-min-replay-id",
            "Keep the higher MinReplayId when a release replaces appsettings.json."
        );
        Option<string> previous = new("--previous")
        {
            Description = "appsettings.json from the install being replaced.",
            Required = true,
        };
        Option<string> target = new("--target")
        {
            Description = "appsettings.json that the release will install.",
            Required = true,
        };
        command.Options.Add(previous);
        command.Options.Add(target);
        command.SetAction(
            (parseResult, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    PreserveMinReplayId(
                        parseResult.GetValue(previous),
                        parseResult.GetValue(target)
                    )
                );
            }
        );
        return command;
    }

    private static int PreserveMinReplayId(string previous, string target)
    {
        try
        {
            ReleaseInstall.PreserveMinReplayId(previous, target);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not preserve MinReplayId. {e.Message}");
            return 1;
        }
    }

    private static Command CheckCommand()
    {
        var command = new Command(
            "check",
            "Print the installed version and the latest release tag. Does not download or restart."
        );
        command.SetAction((parseResult, cancellationToken) => CheckAsync(cancellationToken));
        return command;
    }

    private static async Task<int> CheckAsync(CancellationToken cancellationToken)
    {
        ReleaseCheckResult result = await ReadReleaseAsync(cancellationToken).ConfigureAwait(false);
        Console.WriteLine(
            string.IsNullOrWhiteSpace(result.Installed)
                ? "Installed version: (none)"
                : $"Installed version: {result.Installed}"
        );
        if (result.SourceBuild)
        {
            Console.WriteLine("This is a source build. It will not self-update.");
        }

        if (result.State == ReleaseCheck.Unread)
        {
            Console.Error.WriteLine($"Could not read the latest release. {result.Error}");
            return 1;
        }

        if (result.State == ReleaseCheck.NoAsset)
        {
            Console.WriteLine("No release asset named heroesreplay-win-x64.zip was found.");
            return 1;
        }

        Console.WriteLine($"Latest release: {result.Latest}");
        Console.WriteLine(
            result.State switch
            {
                ReleaseCheck.Current => "This install is current.",
                ReleaseCheck.Older =>
                    "The latest release is older than this install. It is not installed unless Release:AllowDowngrade is set.",
                _ => "A newer release is available.",
            }
        );
        return 0;
    }

    /// <summary>
    /// <c>update check</c>'s read: this install's version and one GET of the latest release from
    /// the GitHub API. Downloads nothing and writes nothing; <c>doctor</c> reads the same (#634).
    /// </summary>
    public static async Task<ReleaseCheckResult> ReadReleaseAsync(
        CancellationToken cancellationToken
    )
    {
        string install = Path.GetDirectoryName(Environment.ProcessPath);
        string local = ReleaseInstall.ReadVersion(install);
        bool source = ReleaseInstall.LooksLikeSourceBuild(install);
        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.Add(
                new ProductInfoHeaderValue("HeroesReplay", "1")
            );
            http.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/vnd.github+json")
            );
            string json = await http.GetStringAsync(ReleaseCheck.LatestUrl(), cancellationToken)
                .ConfigureAwait(false);
            return ReleaseCheck.Evaluate(local, source, json);
        }
        catch (Exception e)
        {
            return ReleaseCheck.Failed(local, source, e.Message);
        }
    }
}
