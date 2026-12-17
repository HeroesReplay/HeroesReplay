namespace HeroesReplay.Core.Doctor;

/// <summary>
/// The stable code of every <c>doctor</c> check, <c>doctor.&lt;area&gt;.&lt;check&gt;</c>. The code
/// names the check; its status says ok, warn or fail. The envelope's code is the first failing
/// check's, else the first warning's, else <see cref="Healthy"/>.
/// </summary>
public static class DoctorCodes
{
    public const string Healthy = "doctor.healthy";

    public const string MachineCommit = "doctor.machine.commit";
    public const string MachineMemory = "doctor.machine.memory";
    public const string MachineUptime = "doctor.machine.uptime";
    public const string MachineReboot = "doctor.machine.reboot_pending";
    public const string MachineShutdowns = "doctor.machine.shutdowns";
    public const string MachineCrashes = "doctor.machine.crashes";
    public const string MachineNetwork = "doctor.machine.network";
    public const string MachineProcesses = "doctor.machine.processes";
    public const string MachineConnectivity = "doctor.machine.connectivity";
    public const string MachineAutostart = "doctor.machine.autostart";
    public const string MachineWindows = "doctor.machine.windows";
    public const string MachineSources = "doctor.machine.sources";

    public const string RolesHealth = "doctor.roles.health";
    public const string RolesRestarts = "doctor.roles.restarts";
    public const string RolesErrors = "doctor.roles.errors";
    public const string RolesWarnings = "doctor.roles.warnings";
    public const string RolesLoops = "doctor.roles.loops";
    public const string RolesEvents = "doctor.roles.events";

    public const string SupervisorRunning = "doctor.supervisor.running";
    public const string SupervisorObsWatchdog = "doctor.supervisor.obs_watchdog";

    public const string ObsStream = "doctor.obs.stream";
    public const string ObsArm = "doctor.obs.arm";
    public const string ObsDroppedFrames = "doctor.obs.dropped_frames";
    public const string ObsSelection = "doctor.obs.selection";
    public const string ObsInspect = "doctor.obs.inspect";

    public const string SpectateStatusFile = "doctor.spectate.status_file";
    public const string SpectateSessions = "doctor.spectate.sessions";
    public const string SpectateStreamHold = "doctor.spectate.stream_hold";
    public const string SpectateClips = "doctor.spectate.clips";
    public const string SpectateFfmpeg = "doctor.spectate.ffmpeg";

    public const string DownloadNewest = "doctor.download.newest";
    public const string DownloadClientUpdate = "doctor.download.client_update";

    public const string YouTubeUploads = "doctor.youtube.uploads";
    public const string YouTubePaused = "doctor.youtube.paused";
    public const string YouTubeRetries = "doctor.youtube.retries";
    public const string YouTubePublication = "doctor.youtube.publication";

    public const string TwitchRequests = "doctor.twitch.requests";

    public const string ReleaseUpdate = "doctor.release.update";
    public const string ReleaseRollback = "doctor.release.rollback";
    public const string ReleaseRuntime = "doctor.release.runtime";
    public const string ReleaseConfig = "doctor.release.config";

    public const string StorageDisk = "doctor.storage.disk";
    public const string StorageHousekeeping = "doctor.storage.housekeeping";
}
