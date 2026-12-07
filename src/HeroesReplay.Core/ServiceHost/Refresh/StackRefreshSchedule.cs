using System;

namespace HeroesReplay.Core.ServiceHost.Refresh;

/// <summary>When the stack is due its refresh. <see cref="Since"/> is what it counts from.</summary>
public sealed record StackRefreshDecision(
    bool Due,
    DateTimeOffset? Since,
    DateTimeOffset? NextDue,
    string Detail
)
{
    /// <summary>Nothing to count from yet: the caller records now as the baseline.</summary>
    public bool NeedsBaseline { get; init; }
}

/// <summary>
/// The refresh schedule. It counts from the last finished refresh; before the first one, from
/// whichever is older of the recorded baseline and the running OBS's start, so an OBS that has
/// run for weeks before the schedule existed is refreshed at the next cycle. A refresh that did
/// not finish cleanly is tried again after <see cref="StackRefreshSettings.RetryAfter"/>.
/// </summary>
public static class StackRefreshSchedule
{
    public static StackRefreshDecision Evaluate(
        DateTimeOffset now,
        StackRefreshState state,
        DateTimeOffset? obsStarted,
        StackRefreshSettings settings
    )
    {
        ArgumentNullException.ThrowIfNull(settings);
        state ??= new StackRefreshState();
        TimeSpan interval =
            settings.Interval > TimeSpan.Zero
                ? settings.Interval
                : StackRefreshSettings.DefaultInterval;
        TimeSpan retry =
            settings.RetryAfter > TimeSpan.Zero
                ? settings.RetryAfter
                : StackRefreshSettings.DefaultRetryAfter;

        DateTimeOffset? since = state.LastRefreshUtc ?? Older(state.BaselineUtc, obsStarted);
        if (since is not DateTimeOffset from)
        {
            return new StackRefreshDecision(
                false,
                null,
                now + interval,
                "nothing to count from yet"
            )
            {
                NeedsBaseline = true,
            };
        }

        DateTimeOffset next = from + interval;
        if (state.LastAttemptUtc is DateTimeOffset attempt && attempt > from)
        {
            // An attempt after the last refresh did not finish cleanly: wait before the next try.
            DateTimeOffset retryAt = attempt + retry;
            if (retryAt > next)
            {
                next = retryAt;
            }
        }

        string what =
            state.LastRefreshUtc != null ? "the last refresh" : "the OBS start or the baseline";
        return now >= next
            ? new StackRefreshDecision(true, from, next, $"{Age(now - from)} since {what}")
            : new StackRefreshDecision(
                false,
                from,
                next,
                $"next at {next:u}, {Age(now - from)} since {what}"
            );
    }

    private static DateTimeOffset? Older(DateTimeOffset? a, DateTimeOffset? b) =>
        a is DateTimeOffset x && b is DateTimeOffset y ? (x <= y ? x : y) : a ?? b;

    private static string Age(TimeSpan age) =>
        age.TotalDays >= 1 ? $"{age.TotalDays:0.#} days" : $"{age.TotalHours:0.#} hours";
}
