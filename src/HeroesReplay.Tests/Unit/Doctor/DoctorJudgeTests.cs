using System;
using System.Collections.Generic;
using System.Linq;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.Obs.Inspection;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.Status;
using HeroesReplay.Core.YouTube.Quota;
using Xunit;

namespace HeroesReplay.Tests.Unit.Doctor;

/// <summary>
/// <c>doctor</c>'s judge (#634) against the production baseline of 2026-12-17: a healthy stream
/// PC is GREEN, and each RED and AMBER rule of the prod-health-check skill turns it.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class DoctorJudgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] AllRoles = ["spectate", "download", "twitch", "youtube"];

    [Fact]
    public void HealthyStreamPc_IsGreen()
    {
        DoctorReport report = DoctorJudge.Evaluate(Healthy(), new DoctorSettings());

        Assert.True(
            report.Verdict == DoctorReport.Green,
            string.Join(
                Environment.NewLine,
                report
                    .Checks.Where(c => c.Status != DoctorCheck.Ok)
                    .Select(c => c.Code + " " + c.Summary)
            )
        );
        Assert.Equal(DoctorCodes.Healthy, DoctorJudge.CodeOf(report.Checks));
        Assert.Equal(0, DoctorReport.ExitCodeOf(report.Verdict));
        Assert.Equal(52, report.Metrics.SpectateSessions);
        Assert.Equal(55, report.Metrics.Downloads);
        Assert.Equal(50, report.Metrics.Uploads);
        Assert.Equal(4, report.Metrics.RolesReady);
    }

    [Theory]
    [InlineData(80, DoctorCheck.Ok)]
    [InlineData(85, DoctorCheck.Warn)]
    [InlineData(94.9, DoctorCheck.Warn)]
    [InlineData(95, DoctorCheck.Fail)]
    public void Commit_IsAmberFrom85AndRedFrom95(double percent, string status)
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Services = inputs.Services with
            {
                Machine = new MachineHealthReport
                {
                    CommitPercent = percent,
                    CommitLimitMegabytes = 24000,
                },
            },
        };

        Assert.Equal(status, Find(inputs, DoctorCodes.MachineCommit).Status);
    }

    [Fact]
    public void AmberAndRed_MapToExitCodes()
    {
        Assert.Equal(1, DoctorReport.ExitCodeOf(DoctorReport.Amber));
        Assert.Equal(2, DoctorReport.ExitCodeOf(DoctorReport.Red));
    }

    [Fact]
    public void RoleNotReady_IsRed_AndTheEnvelopeCodeNamesIt()
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Services = inputs.Services with
            {
                Roles =
                [
                    .. inputs.Services.Roles.Where(r => r.Role != "youtube"),
                    Role("youtube") with
                    {
                        State = ServiceRoleState.Degraded,
                        CauseCode = "service.degraded",
                    },
                ],
            },
        };

        DoctorReport report = DoctorJudge.Evaluate(inputs, new DoctorSettings());

        Assert.Equal(DoctorReport.Red, report.Verdict);
        Assert.Equal(DoctorCodes.RolesHealth, DoctorJudge.CodeOf(report.Checks));
        Assert.Contains("youtube degraded", Find(report, DoctorCodes.RolesHealth).Summary);
    }

    [Fact]
    public void RestartOrAdoptionInTheWindow_IsRed_OlderIsNot()
    {
        DoctorInputs recent = WithRestarts(
            new ServiceRoleRestartStatus
            {
                Count = 1,
                LastRestartAt = Now.AddHours(-3),
                LastReason = "failed",
            }
        );
        DoctorInputs adopted = WithRestarts(
            new ServiceRoleRestartStatus { Adopted = 1, LastAdoptedAt = Now.AddHours(-1) }
        );
        DoctorInputs old = WithRestarts(
            new ServiceRoleRestartStatus { Count = 1, LastRestartAt = Now.AddDays(-3) }
        );

        Assert.Equal(DoctorCheck.Fail, Find(recent, DoctorCodes.RolesRestarts).Status);
        Assert.Equal(DoctorCheck.Fail, Find(adopted, DoctorCodes.RolesRestarts).Status);
        Assert.Equal(DoctorCheck.Ok, Find(old, DoctorCodes.RolesRestarts).Status);
    }

    [Fact]
    public void StreamReconnecting_IsRed_WhenTheStreamIsDesired()
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Obs = inputs.Obs with { Stream = Stream(active: true, reconnecting: true) },
        };

        DoctorCheck stream = Find(inputs, DoctorCodes.ObsStream);

        Assert.Equal(DoctorCheck.Fail, stream.Status);
        Assert.Contains("reconnecting", stream.Summary);
    }

    [Fact]
    public void StreamNotDesired_IsNotJudged()
    {
        DoctorInputs inputs = Healthy() with
        {
            Arm = new ObsStreamArmInfo(false, "x", false, false, null),
            Obs = null,
        };

        DoctorReport report = DoctorJudge.Evaluate(inputs, new DoctorSettings());

        Assert.DoesNotContain(report.Checks, c => c.Code == DoctorCodes.ObsStream);
        Assert.Equal(DoctorCheck.Ok, Find(report, DoctorCodes.ObsInspect).Status);
    }

    [Fact]
    public void StreamingEnabledButNotArmed_IsRed()
    {
        DoctorInputs inputs = Healthy() with
        {
            Arm = new ObsStreamArmInfo(false, "x", true, false, ObsStreamArm.NotArmedReason),
        };

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.ObsArm).Status);
    }

    [Theory]
    [InlineData(5, DoctorCheck.Ok)]
    [InlineData(600, DoctorCheck.Fail)]
    public void DroppedFrames_AreRedAboveHalfAPercent(long dropped, string status)
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Obs = inputs.Obs with { Stream = Stream(true, false, dropped, 100_000) },
        };

        Assert.Equal(status, Find(inputs, DoctorCodes.ObsDroppedFrames).Status);
    }

    [Fact]
    public void FewSessions_IsRed_ButScaledToTheTimeSpectateHasRun()
    {
        DoctorInputs few = WithSessions(Enumerable.Repeat("VerifiedCompleted", 12));
        DoctorInputs restarted = few with
        {
            Services = few.Services with
            {
                Roles =
                [
                    .. few.Services.Roles.Where(r => r.Role != "spectate"),
                    Role("spectate") with
                    {
                        StartedAt = Now.AddHours(-6),
                    },
                ],
            },
        };

        Assert.Equal(DoctorCheck.Fail, Find(few, DoctorCodes.SpectateSessions).Status);
        Assert.Equal(DoctorCheck.Ok, Find(restarted, DoctorCodes.SpectateSessions).Status);
    }

    [Fact]
    public void MoreThanThreeFailedSessionsInARow_IsRed()
    {
        string[] outcomes =
        [
            .. Enumerable.Repeat("VerifiedCompleted", 40),
            "LoadTimedOut",
            "ClientCrashed",
            "MatchStalled",
            "ClientHung",
        ];
        string[] deferred =
        [
            .. Enumerable.Repeat("VerifiedCompleted", 40),
            "BuildNotInstalled",
            "BuildNotInstalled",
            "BuildNotInstalled",
            "BuildNotInstalled",
        ];

        Assert.Equal(
            DoctorCheck.Fail,
            Find(WithSessions(outcomes), DoctorCodes.SpectateSessions).Status
        );
        Assert.Equal(
            DoctorCheck.Ok,
            Find(WithSessions(deferred), DoctorCodes.SpectateSessions).Status
        );
    }

    [Fact]
    public void StaleStatusFile_IsRed()
    {
        DoctorInputs inputs = Healthy();
        inputs.Status.UpdatedAt = Now.AddMinutes(-20);

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.SpectateStatusFile).Status);
    }

    [Fact]
    public void StreamHold_IsAmber_ThenRedAfterHalfAnHour()
    {
        DoctorInputs inputs = Healthy();
        inputs.Status.StreamHoldSince = Now.AddMinutes(-10);
        Assert.Equal(DoctorCheck.Warn, Find(inputs, DoctorCodes.SpectateStreamHold).Status);

        inputs.Status.StreamHoldSince = Now.AddMinutes(-31);
        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.SpectateStreamHold).Status);
    }

    [Fact]
    public void NoDownloadForThreeHours_IsRed()
    {
        DoctorInputs inputs = Healthy() with
        {
            Downloads = new ReplayFolderActivity("Standard", true, 40, Now.AddHours(-4)),
        };

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.DownloadNewest).Status);
    }

    [Fact]
    public void UploadsPaused_IsRed_AndNoUploadInADay_IsRed()
    {
        DoctorInputs paused = Healthy() with
        {
            Quota = new YouTubeQuotaDay { UploadsPausedUntil = Now.AddHours(2) },
        };
        DoctorInputs none = Healthy() with
        {
            Logs =
            [
                .. Healthy()
                    .Logs.Select(l =>
                        l.Role == "youtube" ? l with { Uploads = 0, LastUpload = null } : l
                    ),
            ],
        };

        Assert.Equal(DoctorCheck.Fail, Find(paused, DoctorCodes.YouTubePaused).Status);
        Assert.Equal(DoctorCheck.Fail, Find(none, DoctorCodes.YouTubeUploads).Status);
    }

    [Fact]
    public void RetriesAndStuckPrivate_AreAmber()
    {
        DoctorInputs inputs = Healthy() with
        {
            UploadRetries = 2,
            Publication = new Dictionary<string, string>
            {
                ["pending"] = "60",
                ["stuck-private"] = "1",
            },
        };

        Assert.Equal(DoctorCheck.Warn, Find(inputs, DoctorCodes.YouTubeRetries).Status);
        Assert.Equal(DoctorCheck.Warn, Find(inputs, DoctorCodes.YouTubePublication).Status);
    }

    [Fact]
    public void NewerRelease_IsRedAfter24Hours_UnlessItRolledBackHere()
    {
        ReleaseCheckResult late = new(
            "v1.2.1",
            false,
            "v1.2.2",
            Now.AddHours(-30),
            ReleaseCheck.Newer
        );
        ReleaseCheckResult fresh = late with { PublishedAt = Now.AddHours(-2) };

        Assert.Equal(
            DoctorCheck.Fail,
            Find(Healthy() with { Release = late }, DoctorCodes.ReleaseUpdate).Status
        );
        Assert.Equal(
            DoctorCheck.Ok,
            Find(Healthy() with { Release = fresh }, DoctorCodes.ReleaseUpdate).Status
        );
        Assert.Equal(
            DoctorCheck.Warn,
            Find(
                Healthy() with
                {
                    Release = late,
                    SkippedReleases = ["v1.2.2"],
                },
                DoctorCodes.ReleaseUpdate
            ).Status
        );
    }

    [Fact]
    public void Rollback_IsRed()
    {
        DoctorInputs inputs = Healthy() with
        {
            ReleaseLogs = new ReleaseLogActivity(
                Now.AddHours(-2),
                [],
                ["Rolled back to v1.2.1 from C:\\app.previous."]
            ),
        };

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.ReleaseRollback).Status);
    }

    [Fact]
    public void ForeignProcessOver4GB_IsRed_TheStackItselfIsNot()
    {
        DoctorInputs edge = WithProcess(
            new MachineProcessMemory
            {
                Name = "msedge",
                Pid = 9,
                PrivateMegabytes = 13000,
            }
        );
        DoctorInputs obs = WithProcess(
            new MachineProcessMemory
            {
                Name = "obs64",
                Pid = 9,
                PrivateMegabytes = 5000,
            }
        );

        Assert.Equal(DoctorCheck.Fail, Find(edge, DoctorCodes.MachineMemory).Status);
        Assert.Contains("msedge pid 9", Find(edge, DoctorCodes.MachineMemory).Summary);
        Assert.Equal(DoctorCheck.Ok, Find(obs, DoctorCodes.MachineMemory).Status);
    }

    [Fact]
    public void TwoHeroesClientsOrSixAgents_AreRed()
    {
        DoctorInputs inputs = Healthy();
        DoctorInputs two = inputs with
        {
            Processes = inputs.Processes with { HeroesProcesses = 2 },
        };
        DoctorInputs agents = inputs with
        {
            Processes = inputs.Processes with { AgentProcesses = 6 },
        };

        Assert.Equal(DoctorCheck.Fail, Find(two, DoctorCodes.MachineProcesses).Status);
        Assert.Equal(DoctorCheck.Fail, Find(agents, DoctorCodes.MachineProcesses).Status);
    }

    [Fact]
    public void UnexpectedShutdown_IsRed_APlannedRestartIsNot()
    {
        DoctorInputs planned = WithEvents(
            new WindowsEvent("System", 1074, "User32", Now.AddHours(-5), "restart")
        );
        DoctorInputs crash = WithEvents(
            new WindowsEvent(
                "System",
                41,
                "Microsoft-Windows-Kernel-Power",
                Now.AddHours(-5),
                "rebooted"
            )
        );

        Assert.Equal(DoctorCheck.Ok, Find(planned, DoctorCodes.MachineShutdowns).Status);
        Assert.Equal(DoctorCheck.Fail, Find(crash, DoctorCodes.MachineShutdowns).Status);
    }

    [Fact]
    public void ACrashOfOurProcess_IsRed_OtherAppsAreNot()
    {
        DoctorInputs ours = WithEvents(
            new WindowsEvent(
                "Application",
                1000,
                "Application Error",
                Now.AddHours(-1),
                "Faulting application name: obs64.exe, version: 32.0"
            )
        );
        DoctorInputs other = WithEvents(
            new WindowsEvent(
                "Application",
                1000,
                "Application Error",
                Now.AddHours(-1),
                "Faulting application name: notepad.exe"
            )
        );

        Assert.Equal(DoctorCheck.Fail, Find(ours, DoctorCodes.MachineCrashes).Status);
        Assert.Equal(DoctorCheck.Ok, Find(other, DoctorCodes.MachineCrashes).Status);
    }

    [Fact]
    public void RebootPendingUptimeAndSlowLink_AreAmber()
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Windows = inputs.Windows with
            {
                Uptime = TimeSpan.FromDays(41),
                RebootPending = ["HKLM\\...\\RebootRequired"],
                Adapters = [new WindowsAdapter("Ethernet", "Ethernet", 100, 4000, 0, 0, 0)],
            },
        };

        DoctorReport report = DoctorJudge.Evaluate(inputs, new DoctorSettings());

        Assert.Equal(DoctorReport.Amber, report.Verdict);
        Assert.Equal(DoctorCheck.Warn, Find(report, DoctorCodes.MachineUptime).Status);
        Assert.Equal(DoctorCheck.Warn, Find(report, DoctorCodes.MachineReboot).Status);
        Assert.Equal(DoctorCheck.Warn, Find(report, DoctorCodes.MachineNetwork).Status);
    }

    [Fact]
    public void LowDisk_IsRed()
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Windows = inputs.Windows with { Volumes = [new WindowsVolume("C:\\", 6.5, 476)] },
        };

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.StorageDisk).Status);
    }

    [Fact]
    public void LogErrors_AreRed_WarningsOverBaseline_AndLoops_AreAmber()
    {
        DoctorInputs errors = WithLog("download", log =>
            log with
            {
                Errors = 1,
                ErrorMessages = [new LogMessageCount("ERR", "boom", 1, Now)],
            }
        );
        DoctorInputs noisy = WithLog("twitch", log => log with { Warnings = 16 });
        DoctorInputs looping = WithLog("youtube", log =>
            log with
            {
                Loops =
                [
                    new LogLoop(
                        "Replay # already has YouTube video",
                        "67000001",
                        50,
                        Now.AddHours(-30),
                        Now
                    ),
                ],
            }
        );

        Assert.Equal(DoctorCheck.Fail, Find(errors, DoctorCodes.RolesErrors).Status);
        Assert.Equal(DoctorCheck.Warn, Find(noisy, DoctorCodes.RolesWarnings).Status);
        Assert.Equal(DoctorCheck.Warn, Find(looping, DoctorCodes.RolesLoops).Status);
    }

    [Fact]
    public void SupervisorEventMarker_IsRed()
    {
        DoctorInputs inputs = WithLog("supervisor", log =>
            log with
            {
                Markers = new Dictionary<string, int> { ["[service.role_adopted]"] = 1 },
            }
        );

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.RolesEvents).Status);
    }

    [Fact]
    public void MissingOrStaleSupervisor_IsRed()
    {
        DoctorInputs inputs = Healthy();
        DoctorInputs gone = inputs with { Services = inputs.Services with { Supervisor = null } };
        DoctorInputs stale = inputs with
        {
            Services = inputs.Services with
            {
                Supervisor = inputs.Services.Supervisor with { UpdatedAt = Now.AddMinutes(-5) },
            },
        };

        Assert.Equal(DoctorCheck.Fail, Find(gone, DoctorCodes.SupervisorRunning).Status);
        Assert.Equal(DoctorCheck.Fail, Find(stale, DoctorCodes.SupervisorRunning).Status);
    }

    [Fact]
    public void ObsWatchdogRestart_IsRed()
    {
        DoctorInputs inputs = Healthy();
        inputs.Services.Supervisor.Obs.LastRestartAt = Now.AddHours(-2);

        Assert.Equal(DoctorCheck.Fail, Find(inputs, DoctorCodes.SupervisorObsWatchdog).Status);
    }

    [Fact]
    public void RolesThisMachineDoesNotRun_AreNotJudged()
    {
        DoctorInputs inputs = Healthy();
        inputs = inputs with
        {
            Services = inputs.Services with
            {
                Roles =
                [
                    Role("spectate") with
                    {
                        Expected = false,
                        State = ServiceRoleState.Stopped,
                    },
                    Role("download"),
                    Role("twitch") with
                    {
                        Expected = false,
                        State = ServiceRoleState.Stopped,
                    },
                    Role("youtube"),
                ],
            },
            Logs = [],
        };

        DoctorReport report = DoctorJudge.Evaluate(inputs, new DoctorSettings());

        Assert.Equal(DoctorCheck.Ok, Find(report, DoctorCodes.SpectateSessions).Status);
        Assert.Contains("does not run here", Find(report, DoctorCodes.SpectateSessions).Summary);
        Assert.DoesNotContain(report.Checks, c => c.Code == DoctorCodes.SpectateStatusFile);
        Assert.Equal(DoctorCheck.Ok, Find(report, DoctorCodes.RolesHealth).Status);
    }

    [Fact]
    public void CheckTargets_KeepTheirStatus()
    {
        DoctorInputs inputs = Healthy() with
        {
            ChecksRun =
            [
                new DoctorCheckResult(
                    "autostart",
                    "warn",
                    "check.autostart.no_auto_logon",
                    "no auto-logon"
                ),
                new DoctorCheckResult(
                    "connectivity",
                    "fail",
                    "check.connectivity.offline",
                    "offline"
                ),
            ],
        };

        DoctorReport report = DoctorJudge.Evaluate(inputs, new DoctorSettings());

        Assert.Equal(DoctorCheck.Warn, Find(report, DoctorCodes.MachineAutostart).Status);
        Assert.Equal("autostart", Find(report, DoctorCodes.MachineAutostart).Name);
        Assert.Equal(DoctorCheck.Fail, Find(report, DoctorCodes.MachineConnectivity).Status);
        Assert.Equal(DoctorCodes.MachineConnectivity, DoctorJudge.CodeOf(report.Checks));
    }

    [Fact]
    public void Thresholds_ComeFromSettings()
    {
        DoctorInputs inputs = Healthy() with
        {
            Downloads = new ReplayFolderActivity("Standard", true, 40, Now.AddHours(-4)),
        };

        DoctorCheck relaxed = DoctorJudge
            .Evaluate(inputs, new DoctorSettings { DownloadMaxAge = TimeSpan.FromHours(6) })
            .Checks.Single(c => c.Code == DoctorCodes.DownloadNewest);

        Assert.Equal(DoctorCheck.Ok, relaxed.Status);
    }

    private static DoctorCheck Find(DoctorInputs inputs, string code) =>
        Find(DoctorJudge.Evaluate(inputs, new DoctorSettings()), code);

    private static DoctorCheck Find(DoctorReport report, string code) =>
        report.Checks.Single(c => c.Code == code);

    private static DoctorInputs WithRestarts(ServiceRoleRestartStatus restarts)
    {
        DoctorInputs inputs = Healthy();
        return inputs with
        {
            Services = inputs.Services with
            {
                Roles =
                [
                    .. inputs.Services.Roles.Where(r => r.Role != "twitch"),
                    Role("twitch") with
                    {
                        Restarts = restarts,
                    },
                ],
            },
        };
    }

    private static DoctorInputs WithSessions(IEnumerable<string> outcomes) =>
        WithLog("spectate", log =>
            log with
            {
                Sessions = outcomes
                    .Select(
                        (o, i) =>
                            new LogSession(Now.AddHours(-20).AddMinutes(i * 20), o, 67000000 + i)
                    )
                    .ToList(),
            }
        );

    private static DoctorInputs WithLog(string role, Func<RoleLogSummary, RoleLogSummary> change)
    {
        DoctorInputs inputs = Healthy();
        return inputs with { Logs = [.. inputs.Logs.Select(l => l.Role == role ? change(l) : l)] };
    }

    private static DoctorInputs WithProcess(MachineProcessMemory process)
    {
        DoctorInputs inputs = Healthy();
        return inputs with
        {
            Processes = inputs.Processes with
            {
                AllProcesses = [.. inputs.Processes.AllProcesses, process],
            },
        };
    }

    private static DoctorInputs WithEvents(params WindowsEvent[] events)
    {
        DoctorInputs inputs = Healthy();
        return inputs with { Windows = inputs.Windows with { Events = events } };
    }

    private static ObsStreamStatusInfo Stream(
        bool active,
        bool reconnecting,
        long dropped = 5,
        long total = 100_000
    ) => new(active, reconnecting, "10:00:00", 36_000_000, 0, 1_000_000, dropped, total);

    private static ServiceRoleHealth Role(string name) =>
        new()
        {
            Role = name,
            State = ServiceRoleState.Ready,
            Code = ServiceHealthCodes.Ready,
            Expected = true,
            Running = true,
            StartedAt = Now.AddDays(-8),
            HeartbeatAgeSeconds = 5,
        };

    /// <summary>The stream PC on a normal day (v1.2.1, 2026-12-17).</summary>
    internal static DoctorInputs Healthy() =>
        new()
        {
            Now = Now,
            Environment = "prod",
            Services = new ServiceStatusReport
            {
                Ok = true,
                Code = ServiceHealthCodes.Ready,
                CheckedAt = Now,
                Roles = [.. AllRoles.Select(Role)],
                Supervisor = new ServiceSupervisorSummary
                {
                    Running = true,
                    SeenVia = "mutex",
                    Pid = 100,
                    UpdatedAt = Now.AddSeconds(-20),
                    Obs = new ObsWatchdogState
                    {
                        Enabled = true,
                        Desired = true,
                        State = "running",
                        Budget = 4,
                    },
                },
                Machine = new MachineHealthReport
                {
                    CommitPercent = 70,
                    CommitLimitMegabytes = 24000,
                },
            },
            Status = new SpectatorStatus
            {
                UpdatedAt = Now.AddSeconds(-5),
                Phase = "Match",
                ReplayId = 67000100,
                ObsStreamState = "Live",
                ObsStreamActive = true,
                ObsStreamReconnecting = false,
                Clips = new SpectatorClipStatus { Cut = 3 },
            },
            Arm = new ObsStreamArmInfo(true, "stream-armed", true, true, null),
            Obs = new ObsInspection
            {
                Ok = true,
                Selection = new ObsSelectionInfo(
                    "HeroesReplay",
                    "HeroesReplay",
                    true,
                    "HeroesReplay",
                    "HeroesReplay",
                    true,
                    true,
                    null,
                    null,
                    [],
                    []
                ),
                Stream = Stream(true, false),
            },
            Release = new ReleaseCheckResult(
                "v1.2.1",
                false,
                "v1.2.1",
                Now.AddDays(-3),
                ReleaseCheck.Current
            ),
            ReleaseLogs = new ReleaseLogActivity(null, [], []),
            Processes = new MachineHealthSnapshot
            {
                CommitBytes = 70,
                CommitLimitBytes = 100,
                HeroesProcesses = 1,
                AgentProcesses = 2,
                ConhostProcesses = 16,
                AllProcesses =
                [
                    new MachineProcessMemory
                    {
                        Name = "heroesreplay",
                        Pid = 1,
                        PrivateMegabytes = 800,
                    },
                    new MachineProcessMemory
                    {
                        Name = "HeroesOfTheStorm_x64",
                        Pid = 2,
                        PrivateMegabytes = 3500,
                    },
                    new MachineProcessMemory
                    {
                        Name = "obs64",
                        Pid = 3,
                        PrivateMegabytes = 900,
                    },
                ],
            },
            Windows = new WindowsHealthSnapshot
            {
                Uptime = TimeSpan.FromDays(8),
                Volumes = [new WindowsVolume("C:\\", 120, 476)],
                Adapters = [new WindowsAdapter("Ethernet", "Ethernet", 1000, 0, 0, 0, 0)],
            },
            Logs =
            [
                new RoleLogSummary
                {
                    Role = "spectate",
                    Sessions = Enumerable
                        .Range(0, 52)
                        .Select(i => new LogSession(
                            Now.AddMinutes(-27 * (52 - i)),
                            "VerifiedCompleted",
                            67000000 + i
                        ))
                        .ToList(),
                },
                new RoleLogSummary { Role = "download", Warnings = 12 },
                new RoleLogSummary { Role = "twitch", Warnings = 5 },
                new RoleLogSummary
                {
                    Role = "youtube",
                    Uploads = 50,
                    LastUpload = Now.AddMinutes(-20),
                },
                new RoleLogSummary { Role = "supervisor", Warnings = 40 },
            ],
            Downloads = new ReplayFolderActivity("Standard", true, 55, Now.AddMinutes(-15)),
            Quota = new YouTubeQuotaDay { UploadCalls = 20 },
            UploadRetries = 0,
            Publication = new Dictionary<string, string>
            {
                ["pending"] = "3",
                ["stuck-private"] = "0",
            },
            RequestsWaiting = 0,
            RequestsFailed = 0,
        };
}
