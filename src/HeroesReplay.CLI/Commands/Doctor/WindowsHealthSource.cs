using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using HeroesReplay.Core.Doctor;
using Microsoft.Win32;

namespace HeroesReplay.CLI.Commands.Doctor;

/// <summary>
/// The Windows reads behind <c>doctor</c> (#634). Every one is a read: the tick count, two
/// registry keys opened read-only, <see cref="DriveInfo"/>, <see cref="NetworkInterface"/>
/// statistics, and an <see cref="EventLogReader"/> query over the System and Application logs.
/// Nothing is written, cleared, or subscribed to. The event query runs under the timeout; one
/// that does not finish in time is named in <see cref="WindowsHealthSnapshot.Unreadable"/>.
/// </summary>
public sealed class WindowsHealthSource : IWindowsHealthSource
{
    /// <summary>The keys whose presence means a reboot is pending, opened read-only.</summary>
    public static readonly IReadOnlyList<string> RebootKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
    ];

    private const int MaxEvents = 100;
    private const int MaxMessageLength = 300;

    public WindowsHealthSnapshot Read(DateTimeOffset since, TimeSpan timeout)
    {
        var unreadable = new List<string>();
        IReadOnlyList<string> reboot = Try("reboot keys", unreadable, ReadRebootPending) ?? [];
        IReadOnlyList<WindowsVolume> volumes = Try("volumes", unreadable, ReadVolumes) ?? [];
        IReadOnlyList<WindowsAdapter> adapters = Try("adapters", unreadable, ReadAdapters) ?? [];
        TimeSpan window = DateTimeOffset.UtcNow - since;
        var events = new List<WindowsEvent>();
        Task<List<WindowsEvent>> query = Task.Run(() =>
        {
            var found = new List<WindowsEvent>();
            found.AddRange(ReadEvents(WindowsEvents.System, WindowsEvents.SystemIds, window));
            found.AddRange(
                ReadEvents(WindowsEvents.Application, WindowsEvents.ApplicationIds, window)
            );
            return found;
        });
        try
        {
            if (query.Wait(timeout))
            {
                events.AddRange(query.Result);
            }
            else
            {
                unreadable.Add($"event logs: no answer in {timeout.TotalSeconds:0} s");
            }
        }
        catch (AggregateException e)
        {
            unreadable.Add("event logs: " + e.InnerException?.Message);
        }

        return new WindowsHealthSnapshot
        {
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            RebootPending = reboot,
            Volumes = volumes,
            Adapters = adapters,
            Events = events,
            Unreadable = unreadable,
        };
    }

    private static IReadOnlyList<string> ReadRebootPending()
    {
        var pending = new List<string>();
        foreach (string key in RebootKeys)
        {
            using RegistryKey open = Registry.LocalMachine.OpenSubKey(key, writable: false);
            if (open != null)
            {
                pending.Add(@"HKLM\" + key);
            }
        }

        return pending;
    }

    private static IReadOnlyList<WindowsVolume> ReadVolumes() =>
        DriveInfo
            .GetDrives()
            .Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady)
            .Select(drive => new WindowsVolume(
                drive.Name,
                Math.Round(drive.AvailableFreeSpace / 1073741824.0, 1),
                Math.Round(drive.TotalSize / 1073741824.0, 1)
            ))
            .ToList();

    private static IReadOnlyList<WindowsAdapter> ReadAdapters() =>
        NetworkInterface
            .GetAllNetworkInterfaces()
            .Where(adapter =>
                adapter.OperationalStatus == OperationalStatus.Up
                && adapter.NetworkInterfaceType
                    is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            )
            .Select(adapter =>
            {
                IPInterfaceStatistics stats = adapter.GetIPStatistics();
                return new WindowsAdapter(
                    adapter.Name,
                    Kind(adapter.NetworkInterfaceType),
                    adapter.Speed > 0 ? adapter.Speed / 1_000_000 : 0,
                    stats.IncomingPacketsDiscarded,
                    stats.IncomingPacketsWithErrors,
                    stats.OutgoingPacketsDiscarded,
                    stats.OutgoingPacketsWithErrors
                );
            })
            .ToList();

    private static string Kind(NetworkInterfaceType type) =>
        type switch
        {
            NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
            _ => type.ToString(),
        };

    /// <summary>The XPath that selects <paramref name="ids"/> written in the last <paramref name="window"/>.</summary>
    public static string Query(IEnumerable<int> ids, TimeSpan window)
    {
        string match = string.Join(
            " or ",
            ids.Select(id => "EventID=" + id.ToString(CultureInfo.InvariantCulture))
        );
        long milliseconds = (long)Math.Max(0, window.TotalMilliseconds);
        return $"*[System[({match}) and TimeCreated[timediff(@SystemTime) <= {milliseconds.ToString(CultureInfo.InvariantCulture)}]]]";
    }

    private static List<WindowsEvent> ReadEvents(string log, IEnumerable<int> ids, TimeSpan window)
    {
        var events = new List<WindowsEvent>();
        var query = new EventLogQuery(log, PathType.LogName, Query(ids, window))
        {
            ReverseDirection = true,
        };
        using var reader = new EventLogReader(query);
        for (
            EventRecord record = reader.ReadEvent();
            record != null && events.Count < MaxEvents;
            record = reader.ReadEvent()
        )
        {
            using (record)
            {
                events.Add(
                    new WindowsEvent(
                        log,
                        record.Id,
                        record.ProviderName,
                        record.TimeCreated is DateTime created
                            ? new DateTimeOffset(created.ToUniversalTime(), TimeSpan.Zero)
                            : DateTimeOffset.MinValue,
                        FirstLine(Describe(record))
                    )
                );
            }
        }

        return events;
    }

    private static string Describe(EventRecord record)
    {
        try
        {
            return record.FormatDescription()
                ?? string.Join(" ", record.Properties.Select(p => p.Value?.ToString()));
        }
        catch (EventLogException)
        {
            return string.Join(" ", record.Properties.Select(p => p.Value?.ToString()));
        }
    }

    private static string FirstLine(string text)
    {
        string line = (text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()
            ?.Trim();
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        // Application Error puts the faulting image in its first line; keep the first few lines'
        // worth so the image name is in the message.
        string joined = string.Join(
            " ",
            (text ?? string.Empty)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Take(3)
        );
        return joined.Length > MaxMessageLength ? joined[..MaxMessageLength] + "…" : joined;
    }

    private static T Try<T>(string name, List<string> unreadable, Func<T> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or NetworkInformationException
                        or System.Security.SecurityException
                        or PlatformNotSupportedException
            )
        {
            unreadable.Add(name + ": " + e.Message);
            return null;
        }
    }
}
