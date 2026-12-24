using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace HeroesReplay.Core.SelfUpdate;

/// <summary>
/// One answer of <see cref="GitHubReleaseLookup.LatestAsync"/>: the release JSON (fresh, or the
/// cached copy when GitHub answered 304), or the time GitHub's rate limit resets.
/// </summary>
public sealed record ReleaseLookupResult(
    string Json,
    bool NotModified,
    DateTimeOffset? RateLimitedUntil,
    bool SkippedForRateLimit
)
{
    public bool RateLimited => RateLimitedUntil != null;

    public static ReleaseLookupResult Fresh(string json) => new(json, false, null, false);

    public static ReleaseLookupResult Cached(string json) => new(json, true, null, false);

    public static ReleaseLookupResult Limited(DateTimeOffset until, bool skipped) =>
        new(null, false, until, skipped);
}

/// <summary>
/// The latest-release read from the GitHub API (#650). The stream PC reads it after every replay
/// without a token, and GitHub allows 60 such calls an hour per IP, shared with every other tool
/// there. So the lookup sends <c>If-None-Match</c> with the last ETag (a 304 does not count
/// against the limit and reuses the cached JSON), and a 403 or 429 that is a rate limit
/// (<c>X-RateLimit-Remaining: 0</c>, or <c>Retry-After</c>) is an answer, not an error: no call
/// is made again until <c>X-RateLimit-Reset</c> (or <c>Retry-After</c>) has passed. Any other
/// failure throws <see cref="HttpRequestException"/>, as before.
/// </summary>
public sealed class GitHubReleaseLookup : IDisposable
{
    /// <summary>A rate-limit answer that names no reset time waits this long (GitHub's advice for a secondary limit is at least a minute).</summary>
    public static readonly TimeSpan DefaultRateLimitWait = TimeSpan.FromMinutes(5);

    private readonly HttpClient http;
    private readonly TimeProvider time;
    private readonly Lock gate = new();
    private string cachedUrl;
    private EntityTagHeaderValue etag;
    private string cachedJson;
    private DateTimeOffset? limitedUntil;

    public GitHubReleaseLookup(HttpMessageHandler handler = null, TimeProvider time = null)
    {
        http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("HeroesReplay", "1"));
        http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json")
        );
        this.time = time ?? TimeProvider.System;
    }

    public async Task<ReleaseLookupResult> LatestAsync(
        string url,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        DateTimeOffset now = time.GetUtcNow();
        EntityTagHeaderValue knownTag;
        lock (gate)
        {
            if (limitedUntil is DateTimeOffset until && now < until)
            {
                return ReleaseLookupResult.Limited(until, skipped: true);
            }

            limitedUntil = null;
            knownTag = string.Equals(cachedUrl, url, StringComparison.Ordinal) ? etag : null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (knownTag != null)
        {
            request.Headers.IfNoneMatch.Add(knownTag);
        }

        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            lock (gate)
            {
                if (cachedJson != null && string.Equals(cachedUrl, url, StringComparison.Ordinal))
                {
                    return ReleaseLookupResult.Cached(cachedJson);
                }
            }

            throw new HttpRequestException(
                "GitHub answered 304 Not Modified, but no earlier release answer is cached.",
                null,
                HttpStatusCode.NotModified
            );
        }

        if (RateLimitReset(response, now) is DateTimeOffset reset)
        {
            lock (gate)
            {
                limitedUntil = reset;
            }

            return ReleaseLookupResult.Limited(reset, skipped: false);
        }

        response.EnsureSuccessStatusCode();
        string json = await response
            .Content.ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        lock (gate)
        {
            cachedUrl = url;
            cachedJson = json;
            etag = response.Headers.ETag;
        }

        return ReleaseLookupResult.Fresh(json);
    }

    /// <summary>
    /// When <paramref name="response"/> is GitHub's rate limit, the time it lifts; otherwise null.
    /// A 403 counts only with <c>X-RateLimit-Remaining: 0</c> or a <c>Retry-After</c>, since a
    /// 403 can also be a real refusal. A 429 always counts.
    /// </summary>
    public static DateTimeOffset? RateLimitReset(HttpResponseMessage response, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(response);
        bool forbidden = response.StatusCode == HttpStatusCode.Forbidden;
        bool tooMany = response.StatusCode == HttpStatusCode.TooManyRequests;
        if (!forbidden && !tooMany)
        {
            return null;
        }

        TimeSpan? retryAfter = response.Headers.RetryAfter switch
        {
            { Delta: TimeSpan delta } => delta,
            { Date: DateTimeOffset date } => date - now,
            _ => null,
        };
        bool exhausted = Header(response, "X-RateLimit-Remaining") == "0";
        if (forbidden && !exhausted && retryAfter == null)
        {
            return null;
        }

        if (retryAfter is TimeSpan wait && wait > TimeSpan.Zero)
        {
            return now + wait;
        }

        if (
            long.TryParse(
                Header(response, "X-RateLimit-Reset"),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long epoch
            )
        )
        {
            DateTimeOffset reset = DateTimeOffset.FromUnixTimeSeconds(epoch);
            if (reset > now)
            {
                return reset;
            }
        }

        return now + DefaultRateLimitWait;
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
            ? values.FirstOrDefault()?.Trim()
            : null;

    public void Dispose() => http.Dispose();
}
