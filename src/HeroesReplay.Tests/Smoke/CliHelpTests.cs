using System.CommandLine;
using System.Linq;
using System.Threading.Tasks;
using HeroesReplay.CLI;
using HeroesReplay.CLI.Commands;
using Xunit;

namespace HeroesReplay.Tests.Smoke;

[Trait(TestCategories.Category, TestCategories.Smoke)]
public class CliHelpTests
{
    [Fact]
    public void RootHelp_HasCheckAndSpectate()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("--help");
        Assert.Empty(result.Errors);
        Assert.Contains(root.Subcommands, c => c.Name == "check");
        Assert.Contains(root.Subcommands, c => c.Name == "spectate");
        Assert.Contains(root.Subcommands, c => c.Name == "calculators");
        Assert.Contains(root.Subcommands, c => c.Name == "mcp");
        Assert.Contains(root.Subcommands, c => c.Name == "client");
        Assert.Contains(root.Subcommands, c => c.Name == "otel");
        Assert.Contains(root.Subcommands, c => c.Name == "update");
        Assert.Contains(root.Subcommands, c => c.Name == "obs");
        Assert.Contains(root.Subcommands, c => c.Name == "deps");
        Assert.Contains(root.Subcommands, c => c.Name == "config");
    }

    [Fact]
    public async Task ConfigEffectiveHelp_ExitsZero_AndParsesItsOptions()
    {
        Assert.Equal(
            0,
            await new CommandLineService().InvokeAsync(new[] { "config", "effective", "--help" })
        );
        var root = new HeroesReplayCommand();
        foreach (
            string line in new[]
            {
                "config --help",
                "config effective",
                "config effective --redact",
                "config effective --section OBS -o json",
                "config effective --environment prod --install C:\\heroesreplay\\app --output text",
            }
        )
        {
            Assert.Empty(root.Parse(line).Errors);
        }

        Assert.NotEmpty(root.Parse("config effective --output yaml").Errors);
        Command effective = root
            .Subcommands.Single(c => c.Name == "config")
            .Subcommands.Single(c => c.Name == "effective");
        Assert.Contains("(set)", effective.Description);
        Assert.Contains("op://", effective.Description);
    }

    [Fact]
    public void DepsHelp_HasInstall()
    {
        var root = new HeroesReplayCommand();
        Assert.Empty(root.Parse("deps --help").Errors);
        Assert.Empty(root.Parse("deps install --help").Errors);
        // The exact arguments apply-release.ps1 passes, and a scratch folder.
        Assert.Empty(root.Parse("deps install").Errors);
        Assert.Empty(root.Parse("deps install --dir C:\\scratch\\tools").Errors);
        Assert.NotEmpty(root.Parse("deps install --dir").Errors);
        Command deps = root.Subcommands.Single(c => c.Name == "deps");
        Assert.Contains("dependencies.json", deps.Description);
        Command install = deps.Subcommands.Single(c => c.Name == "install");
        Assert.Contains("SHA-256", install.Description);
        Assert.Contains("ffprobe.exe", install.Description);
        Assert.Contains(
            "C:\\heroesreplay\\tools",
            install.Options.Single(o => o.Name == "--dir").Description
        );
    }

    [Fact]
    public void StorageHelp_HasReport_WithApplyAndItems()
    {
        var root = new HeroesReplayCommand();
        Assert.Empty(root.Parse("storage report").Errors);
        Assert.Empty(root.Parse("storage report --apply --items").Errors);
        Command report = root
            .Subcommands.Single(c => c.Name == "storage")
            .Subcommands.Single(c => c.Name == "report");
        Assert.Contains("Read only", report.Description);
        Assert.Contains(
            "Housekeeping:DryRun",
            report.Options.Single(o => o.Name == "--apply").Description
        );
    }

    [Fact]
    public async Task DepsInstallAndCheckFfmpegHelp_ExitZero()
    {
        Assert.Equal(
            0,
            await new CommandLineService().InvokeAsync(new[] { "deps", "install", "--help" })
        );
        Assert.Equal(
            0,
            await new CommandLineService().InvokeAsync(new[] { "check", "ffmpeg", "--help" })
        );
    }

    [Fact]
    public void ObsHelp_HasArmDisarmStatusPages()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("obs --help");
        Assert.Empty(result.Errors);
        Command obs = root.Subcommands.Single(c => c.Name == "obs");
        Assert.Contains("OBS:StreamingEnabled", obs.Description);
        Command arm = obs.Subcommands.Single(c => c.Name == "arm");
        Assert.Contains("stream-armed", arm.Description);
        Assert.Contains(obs.Subcommands, c => c.Name == "disarm");
        Assert.Contains(obs.Subcommands, c => c.Name == "status");
        Command pages = obs.Subcommands.Single(c => c.Name == "pages");
        Assert.Contains("queue.html", pages.Description);
        Assert.Contains("prediction-report.html", pages.Description);
        foreach (
            string help in new[]
            {
                "obs arm --help",
                "obs disarm --help",
                "obs status --help",
                "obs pages --help",
                "obs inspect --help",
                "obs validate --help",
                "obs inspect --output json",
                "obs validate -o json",
                "obs validate --output text",
                "obs bundle --help",
                "obs bundle",
                "obs bundle --install C:\\app -o json",
                // The exact arguments tools/package-release.ps1 and verify-release.ps1 pass.
                "obs bundle --install C:\\publish --write",
                "obs bundle --install C:\\extract",
                "obs plan --help",
                "obs plan",
                "obs plan -o json",
                "obs plan --install C:\\staged --previous C:\\app --environment prod --output json",
                "obs apply --help",
                "obs apply",
                "obs apply --backup",
                "obs apply --backup -o json",
                "obs apply --install C:\\staged --previous C:\\app --environment dev --output text",
                "obs backup --help",
                "obs backup",
                "obs backup --list -o json",
                "obs restore --help",
                "obs restore scenes-HeroesReplay.json.20261008T140000000Z.bak",
                "obs restore C:\\backups\\x.bak --output json",
            }
        )
        {
            Assert.Empty(root.Parse(help).Errors);
        }

        Assert.NotEmpty(root.Parse("obs plan --output yaml").Errors);
        Assert.NotEmpty(root.Parse("obs apply --output yaml").Errors);
        Assert.NotEmpty(root.Parse("obs apply --backup extra").Errors);
        Command apply = obs.Subcommands.Single(c => c.Name == "apply");
        Assert.Contains("refused while it runs", apply.Description);
        Assert.Contains("Without --backup it writes nothing", apply.Description);
        Assert.Contains("obs.apply_conflict", apply.Description);
        Assert.NotEmpty(root.Parse("obs restore").Errors);
        Assert.Contains(
            "Refused while OBS runs",
            obs.Subcommands.Single(c => c.Name == "restore").Description
        );
        Assert.Contains(
            "safe while OBS runs",
            obs.Subcommands.Single(c => c.Name == "plan").Description
        );

        Assert.Contains("SHA-256", obs.Subcommands.Single(c => c.Name == "bundle").Description);
        Assert.NotEmpty(root.Parse("obs bundle --output yaml").Errors);

        Assert.Contains(
            "stable codes",
            obs.Subcommands.Single(c => c.Name == "validate").Description
        );
        Assert.NotEmpty(root.Parse("obs validate --output yaml").Errors);
    }

    [Fact]
    public void UpdateHelp_HasTheReleaseHelpers()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("update --help");
        Assert.Empty(result.Errors);
        Command update = root.Subcommands.Single(c => c.Name == "update");
        Assert.Contains(update.Subcommands, c => c.Name == "check");
        Assert.Contains(update.Subcommands, c => c.Name == "preserve-min-replay-id");
        Assert.Contains(update.Subcommands, c => c.Name == "release-health");
        Assert.Contains(update.Subcommands, c => c.Name == "migrate-stream-arm");
        Assert.Contains(update.Subcommands, c => c.Name == "install-obs");
        Assert.Contains(update.Subcommands, c => c.Name == "restore-obs");
        // The exact arguments apply-release.ps1 passes on a rollback (#304).
        Assert.Empty(
            root.Parse(
                "update restore-obs --previous C:\\app.previous --install C:\\app --environment prod"
            ).Errors
        );
        Assert.NotEmpty(root.Parse("update restore-obs --install C:\\app").Errors);
        Assert.Empty(root.Parse("update migrate-stream-arm --previous C:\\app").Errors);
        Assert.NotEmpty(root.Parse("update migrate-stream-arm").Errors);
        Assert.Empty(root.Parse("update install-obs --install C:\\app --environment prod").Errors);
        // The exact arguments apply-release.ps1 passes when it installs a release.
        Assert.Empty(
            root.Parse(
                "update install-obs --install C:\\app --previous C:\\app.previous --environment prod"
            ).Errors
        );
        // The exact arguments apply-release.ps1 passes to the health gate.
        Assert.Empty(
            root.Parse(
                "update release-health --since 2026-10-02T12:00:00.0000000Z --install C:\\app --environment prod --wait"
            ).Errors
        );
        Assert.Empty(
            root.Parse(
                "update release-health --since 2026-10-02T12:00:00Z --window 00:05:00"
            ).Errors
        );
        Assert.NotEmpty(root.Parse("update release-health").Errors);
        Assert.NotEmpty(root.Parse("update release-health --role-file role-ready.txt").Errors);
    }

    [Fact]
    public void CheckHelp_ListsServiceTargets()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("check --help");
        Assert.Empty(result.Errors);
        Command check = root.Subcommands.Single(c => c.Name == "check");
        Assert.Contains(check.Subcommands, c => c.Name == "config");
        Assert.Contains(check.Subcommands, c => c.Name == "heroesprofile");
        Assert.Contains(check.Subcommands, c => c.Name == "obs");
        Assert.Contains(check.Subcommands, c => c.Name == "twitch");
        Assert.Contains(check.Subcommands, c => c.Name == "client");
        Assert.Contains(check.Subcommands, c => c.Name == "connectivity");
        Assert.Contains(check.Subcommands, c => c.Name == "timer");
        Assert.Contains(check.Subcommands, c => c.Name == "twitch-extension");
        Assert.Contains(check.Subcommands, c => c.Name == "battlenet");
        Command ffmpeg = check.Subcommands.Single(c => c.Name == "ffmpeg");
        Assert.Contains("-version", ffmpeg.Description);
        Assert.Empty(root.Parse("check ffmpeg --help").Errors);
        Command runtime = check.Subcommands.Single(c => c.Name == "runtime");
        Assert.Contains("runtime.txt", runtime.Description);
        Assert.Empty(root.Parse("check runtime --help").Errors);
    }

    [Fact]
    public void ClientHelp_HasConfigureAndStatus()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("client --help");
        Assert.Empty(result.Errors);
        Command client = root.Subcommands.Single(c => c.Name == "client");
        Assert.Contains(client.Subcommands, c => c.Name == "configure");
        Assert.Contains(client.Subcommands, c => c.Name == "status");
    }

    [Fact]
    public void OtelHelp_HasUpDownStatus()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("otel --help");
        Assert.Empty(result.Errors);
        Command otel = root.Subcommands.Single(c => c.Name == "otel");
        Assert.Contains("No Docker", otel.Description);
        Assert.DoesNotContain("compose", otel.Description);
        Assert.DoesNotContain("container", otel.Description);
        Assert.Contains(otel.Subcommands, c => c.Name == "up");
        Assert.Contains(otel.Subcommands, c => c.Name == "down");
        Assert.Contains(otel.Subcommands, c => c.Name == "status");
        Command up = otel.Subcommands.Single(c => c.Name == "up");
        Assert.DoesNotContain("container", up.Description);
        Assert.DoesNotContain("Docker", up.Description);
        Assert.Contains("Aspire", up.Description);
    }

    [Fact]
    public void ServicesHelp_HasStartStopStatus()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("services --help");
        Assert.Empty(result.Errors);
        Command services = root.Subcommands.Single(c => c.Name == "services");
        Assert.Contains(services.Subcommands, c => c.Name == "start");
        Assert.Contains(services.Subcommands, c => c.Name == "stop");
        Assert.Contains(services.Subcommands, c => c.Name == "status");
    }

    [Fact]
    public async Task ServicesEnsureHelp_ParsesAndExitsZero()
    {
        var root = new HeroesReplayCommand();
        Assert.Empty(root.Parse("services ensure --help").Errors);
        Assert.Empty(root.Parse("services ensure --roles download,youtube --supervise").Errors);
        Assert.Empty(root.Parse("services ensure --output json").Errors);
        Assert.Empty(root.Parse("services ensure -o text --roles download").Errors);
        Assert.NotEmpty(root.Parse("services ensure --output yaml").Errors);
        Command ensure = root
            .Subcommands.Single(c => c.Name == "services")
            .Subcommands.Single(c => c.Name == "ensure");
        Assert.Contains("service.ensure_noop", ensure.Description);
        Assert.Contains("service.ensure_mismatch", ensure.Description);
        Assert.Contains("Never stops a running role", ensure.Description);
        Assert.Equal(
            0,
            await new CommandLineService().InvokeAsync(new[] { "services", "ensure", "--help" })
        );
    }

    [Fact]
    public void ServicesInstallTask_Parses()
    {
        var root = new HeroesReplayCommand();
        Assert.Empty(root.Parse("services install-task --help").Errors);
        Assert.Empty(root.Parse("services install-task --environment prod").Errors);
        Assert.Empty(
            root.Parse(
                "services install-task --environment dev --roles download,youtube --name HeroesReplay-live"
            ).Errors
        );
        Assert.Empty(root.Parse("services install-task --remove").Errors);
        Command task = root
            .Subcommands.Single(c => c.Name == "services")
            .Subcommands.Single(c => c.Name == "install-task");
        Assert.Contains("HeroesReplay-live", task.Description);
        Assert.Contains("--supervise", task.Description);
    }

    [Fact]
    public void ServicesStatusHelp_HasTheJsonOutput()
    {
        var root = new HeroesReplayCommand();
        Assert.Empty(root.Parse("services status --output json --help").Errors);
        Assert.Empty(root.Parse("services status --output json").Errors);
        Assert.Empty(root.Parse("services status -o text").Errors);
        Assert.NotEmpty(root.Parse("services status --output yaml").Errors);
        Command status = root
            .Subcommands.Single(c => c.Name == "services")
            .Subcommands.Single(c => c.Name == "status");
        Option output = status.Options.Single(o => o.Name == "--output");
        Assert.Contains("schemaVersion", output.Description);
        Assert.Contains("service.stale", output.Description);
    }

    [Fact]
    public void ServicesSupervise_AndStartSuperviseRolesHelp_Parse()
    {
        var root = new HeroesReplayCommand();
        Assert.Empty(root.Parse("services supervise --help").Errors);
        Assert.Empty(root.Parse("services start --supervise --help").Errors);
        Assert.Empty(
            root.Parse("services start --supervise --roles download,youtube --help").Errors
        );
        Assert.Empty(root.Parse("services start --roles download").Errors);
        Command services = root.Subcommands.Single(c => c.Name == "services");
        Command supervise = services.Subcommands.Single(c => c.Name == "supervise");
        Assert.Contains("service.restart_budget_exhausted", supervise.Description);
        Assert.Contains("services stop", supervise.Description);
        Command start = services.Subcommands.Single(c => c.Name == "start");
        Assert.Contains(
            "10s, 30s, 2m, 5m",
            start.Options.Single(o => o.Name == "--supervise").Description
        );
        Assert.Contains(
            "download,youtube",
            start.Options.Single(o => o.Name == "--roles").Description
        );
    }

    [Fact]
    public void HeroesProfileHelp_HasDownload()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("heroesprofile --help");
        Assert.Empty(result.Errors);
        Command heroesProfile = root.Subcommands.Single(c => c.Name == "heroesprofile");
        Assert.Contains(heroesProfile.Subcommands, c => c.Name == "download");
        Assert.Contains(heroesProfile.Subcommands, c => c.Name == "patch-index");
    }

    [Fact]
    public void TwitchHelp_HasPredictionsTest()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("twitch --help");
        Assert.Empty(result.Errors);
        Command twitch = root.Subcommands.Single(c => c.Name == "twitch");
        Assert.Contains(twitch.Subcommands, c => c.Name == "say");
        Command predictions = twitch.Subcommands.Single(c => c.Name == "predictions");
        Assert.Contains(predictions.Subcommands, c => c.Name == "test");
        Command rewards = twitch.Subcommands.Single(c => c.Name == "rewards");
        Assert.Contains(rewards.Subcommands, c => c.Name == "list");
        Assert.Contains(rewards.Subcommands, c => c.Name == "remove-unranked-draft");
        Assert.Contains(rewards.Subcommands, c => c.Name == "test");
    }

    [Fact]
    public void CalculatorsHelp_HasUnitsReport()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("calculators units --help");
        Assert.Empty(result.Errors);
        Command calculators = root.Subcommands.Single(c => c.Name == "calculators");
        Assert.Contains(calculators.Subcommands, c => c.Name == "report");
        Assert.Contains(calculators.Subcommands, c => c.Name == "coordinates");
        Assert.Contains(calculators.Subcommands, c => c.Name == "units");
        Assert.Contains(calculators.Subcommands, c => c.Name == "compositions");
    }

    [Fact]
    public void YouTubeHelp_HasLibrary()
    {
        var root = new HeroesReplayCommand();
        ParseResult result = root.Parse("youtube --help");
        Assert.Empty(result.Errors);
        Command youtube = root.Subcommands.Single(c => c.Name == "youtube");
        Assert.Contains(youtube.Subcommands, c => c.Name == "uploader");
        Assert.Contains(youtube.Subcommands, c => c.Name == "library");
        Command library = youtube.Subcommands.Single(c => c.Name == "library");
        Assert.Contains("services start", library.Description);
        ParseResult once = root.Parse("youtube library --help");
        Assert.Empty(once.Errors);
    }

    [Fact]
    public void ClientHelp_HasFirewall()
    {
        var root = new HeroesReplayCommand();
        Command client = root.Subcommands.Single(c => c.Name == "client");
        Command firewall = client.Subcommands.Single(c => c.Name == "firewall");
        Assert.Contains("elevated", firewall.Description);
        Assert.Empty(root.Parse("client firewall --help").Errors);
        Assert.Empty(root.Parse("client firewall --install-task").Errors);
        Assert.Empty(root.Parse("client firewall --remove-task").Errors);
    }

    [Fact]
    public async Task SpectateHelp_WorksWithoutElevation()
    {
        Assert.Equal(0, await new CommandLineService().InvokeAsync(new[] { "spectate", "--help" }));
        Assert.Equal(
            0,
            await new CommandLineService().InvokeAsync(new[] { "spectate", "file", "--help" })
        );
    }
}
