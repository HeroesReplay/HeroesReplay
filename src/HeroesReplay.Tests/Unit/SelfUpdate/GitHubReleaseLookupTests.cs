using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using HeroesReplay.Core.SelfUpdate;
using Xunit;

namespace HeroesReplay.Tests.Unit.SelfUpdate;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class GitHubReleaseLookupTests
{
    private const string Url =
        "https://api.github.com/repos/HeroesReplay/HeroesReplay/releases/latest";
    private const string Json = """{ "tag_name": "v1.2.3" }""";
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Fresh_answer_is_returned_and_its_etag_is_sent_next_time()
    {
        var handler = new FakeHandler(Ok("\"abc\""), NotModified());
        using var lookup = new GitHubReleaseLookup(handler, new Clock(Now));

        ReleaseLookupResult first = await lookup.LatestAsync(Url, CancellationToken.None);
        ReleaseLookupResult second = await lookup.LatestAsync(Url, CancellationToken.None);

        Assert.Equal(Json, first.Json);
        Assert.False(first.NotModified);
        Assert.Empty(handler.Requests[0].IfNoneMatch);
        Assert.Equal("\"abc\"", Assert.Single(handler.Requests[1].IfNoneMatch).Tag);
        Assert.True(second.NotModified);
        Assert.Equal(Json, second.Json);
        Assert.False(second.RateLimited);
    }

    [Fact]
    public async Task Rate_limited_403_returns_the_reset_and_sends_nothing_until_then()
    {
        DateTimeOffset reset = Now.AddMinutes(37);
        var clock = new Clock(Now);
        var handler = new FakeHandler(RateLimited(HttpStatusCode.Forbidden, reset), Ok("\"x\""));
        using var lookup = new GitHubReleaseLookup(handler, clock);

        ReleaseLookupResult limited = await lookup.LatestAsync(Url, CancellationToken.None);
        clock.Now = Now.AddMinutes(20);
        ReleaseLookupResult skipped = await lookup.LatestAsync(Url, CancellationToken.None);

        Assert.Equal(reset, limited.RateLimitedUntil);
        Assert.False(limited.SkippedForRateLimit);
        Assert.Null(limited.Json);
        Assert.Equal(reset, skipped.RateLimitedUntil);
        Assert.True(skipped.SkippedForRateLimit);
        Assert.Single(handler.Requests);

        clock.Now = reset.AddSeconds(1);
        ReleaseLookupResult after = await lookup.LatestAsync(Url, CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(Json, after.Json);
        Assert.False(after.RateLimited);
    }

    [Fact]
    public async Task Rate_limit_after_a_cached_answer_keeps_the_etag_for_the_next_lookup()
    {
        DateTimeOffset reset = Now.AddMinutes(5);
        var clock = new Clock(Now);
        var handler = new FakeHandler(
            Ok("\"abc\""),
            RateLimited(HttpStatusCode.Forbidden, reset),
            NotModified()
        );
        using var lookup = new GitHubReleaseLookup(handler, clock);

        await lookup.LatestAsync(Url, CancellationToken.None);
        await lookup.LatestAsync(Url, CancellationToken.None);
        clock.Now = reset;
        ReleaseLookupResult cached = await lookup.LatestAsync(Url, CancellationToken.None);

        Assert.True(cached.NotModified);
        Assert.Equal(Json, cached.Json);
        Assert.Equal("\"abc\"", Assert.Single(handler.Requests[2].IfNoneMatch).Tag);
    }

    [Fact]
    public async Task A_429_with_retry_after_waits_that_long()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
        using var lookup = new GitHubReleaseLookup(new FakeHandler(response), new Clock(Now));

        ReleaseLookupResult limited = await lookup.LatestAsync(Url, CancellationToken.None);

        Assert.Equal(Now.AddSeconds(90), limited.RateLimitedUntil);
    }

    [Fact]
    public async Task A_403_that_is_not_a_rate_limit_still_throws()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.Add("X-RateLimit-Remaining", "41");
        using var lookup = new GitHubReleaseLookup(new FakeHandler(response), new Clock(Now));

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            lookup.LatestAsync(Url, CancellationToken.None)
        );

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Fact]
    public void A_rate_limit_without_a_usable_reset_waits_the_default()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.Add("X-RateLimit-Remaining", "0");
        response.Headers.Add(
            "X-RateLimit-Reset",
            Now.AddMinutes(-1).ToUnixTimeSeconds().ToString()
        );

        Assert.Equal(
            Now + GitHubReleaseLookup.DefaultRateLimitWait,
            GitHubReleaseLookup.RateLimitReset(response, Now)
        );
    }

    [Fact]
    public void Rate_limited_message_names_the_reset_in_utc()
    {
        Assert.Equal(
            "GitHub API rate limit reached; it resets at 2026-12-19 01:37:00Z.",
            ReleaseCheck.RateLimitedMessage(Now.AddMinutes(37))
        );
    }

    private static HttpResponseMessage Ok(string etag)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Json),
        };
        response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        return response;
    }

    private static HttpResponseMessage NotModified() => new(HttpStatusCode.NotModified);

    private static HttpResponseMessage RateLimited(HttpStatusCode status, DateTimeOffset reset)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent("""{"message":"API rate limit exceeded"}"""),
        };
        response.Headers.Add("X-RateLimit-Remaining", "0");
        response.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString());
        return response;
    }

    private sealed class FakeHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> queue = new(responses);

        public List<HttpRequestHeaders> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(request.Headers);
            return Task.FromResult(queue.Dequeue());
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
