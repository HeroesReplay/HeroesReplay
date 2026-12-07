using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.ServiceHost.Refresh;

namespace HeroesReplay.CLI.Commands.Services;

/// <summary>The Windows side of <see cref="StackRefreshRun"/>.</summary>
internal static class StackRefreshSteps
{
    private static readonly TimeSpan SupervisorWait = TimeSpan.FromMinutes(3);

    /// <summary>The file version of the obs64 the stack launches, or null.</summary>
    public static string ObsVersion(string configuredPath)
    {
        string path = ObsLaunchDecision.ResolveExecutable(configuredPath);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
        return string.IsNullOrWhiteSpace(info.ProductVersion)
            ? info.FileVersion
            : info.ProductVersion.Trim();
    }

    /// <summary>
    /// Starts the OBS update task and waits until it is no longer running, then reads its last
    /// result. A missing task, a start that fails, or a timeout is a failed update; the stack
    /// starts again either way.
    /// </summary>
    public static ObsUpdateRun RunObsUpdate(string task, TimeSpan timeout)
    {
        if (Schtasks(out _, "/Query", "/TN", task) != 0)
        {
            return new ObsUpdateRun(
                false,
                false,
                $"task {task} does not exist. Register it once from an elevated shell: heroesreplay services install-obs-update-task"
            );
        }

        DateTimeOffset begun = DateTimeOffset.UtcNow;
        if (Schtasks(out string runOutput, "/Run", "/TN", task) != 0)
        {
            return new ObsUpdateRun(
                false,
                false,
                $"schtasks /Run {task} failed: {runOutput.Trim()}"
            );
        }

        // The task shows Running a moment after /Run returns.
        Thread.Sleep(TimeSpan.FromSeconds(5));
        while (DateTimeOffset.UtcNow - begun < timeout)
        {
            Schtasks(out string csv, "/Query", "/TN", task, "/FO", "CSV", "/V");
            (string Status, int? LastResult)? query = ObsUpdateTask.ParseQuery(csv);
            if (
                query is { } q
                && !string.Equals(q.Status, "Running", StringComparison.OrdinalIgnoreCase)
            )
            {
                int result = q.LastResult ?? -1;
                return new ObsUpdateRun(
                    true,
                    ObsUpdateTask.Succeeded(result),
                    $"{ObsUpdateTask.Describe(result)} after {(DateTimeOffset.UtcNow - begun).TotalSeconds:0} s"
                );
            }

            Thread.Sleep(TimeSpan.FromSeconds(5));
        }

        Schtasks(out _, "/End", "/TN", task);
        return new ObsUpdateRun(
            true,
            false,
            $"task {task} was still running after {timeout.TotalMinutes:0} min and was ended"
        );
    }

    /// <summary>
    /// Starts the stack again the way <c>apply-release.ps1</c> does: through the
    /// <c>HeroesReplay-live</c> task when it exists (it sets HEROES_REPLAY_ENV itself), else
    /// <c>services start --supervise</c> from this install in a console of its own. Then waits up
    /// to 3 min for a supervisor.
    /// </summary>
    public static StackStart StartStack()
    {
        string how;
        if (Schtasks(out _, "/Query", "/TN", ServiceLogonTask.DefaultName) == 0)
        {
            if (Schtasks(out string output, "/Run", "/TN", ServiceLogonTask.DefaultName) != 0)
            {
                return new StackStart(
                    false,
                    $"schtasks /Run {ServiceLogonTask.DefaultName} failed: {output.Trim()}"
                );
            }

            how = $"task {ServiceLogonTask.DefaultName}";
        }
        else
        {
            Process
                .Start(
                    new ProcessStartInfo
                    {
                        FileName = Environment.ProcessPath,
                        Arguments = "services start --supervise",
                        WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath),
                        UseShellExecute = true,
                    }
                )
                ?.Dispose();
            how = "services start --supervise";
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow + SupervisorWait;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (ServiceSupervisorFile.IsRunning())
            {
                return new StackStart(
                    true,
                    $"The stack was started again ({how}) and is supervised."
                );
            }

            Thread.Sleep(TimeSpan.FromSeconds(3));
        }

        return new StackStart(
            true,
            $"The stack was started ({how}), but no supervisor ran within {SupervisorWait.TotalMinutes:0} min. Check `heroesreplay services status`."
        );
    }

    public static int Schtasks(out string output, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start);
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        output = stdout + stderr;
        return process.ExitCode;
    }

    /// <summary>Appends a timestamped line to the refresh log and writes it to the console.</summary>
    public static Action<string> Writer(string logDirectory)
    {
        string path = Path.Combine(logDirectory ?? Path.GetTempPath(), "stack-refresh.log");
        return line =>
        {
            Console.WriteLine(line);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(
                    path,
                    $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {line}{Environment.NewLine}"
                );
            }
            catch (Exception)
            {
                // The console still has it.
            }
        };
    }
}
