using HeroesReplay.Core.Twitch;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HeroesReplay.Tests.Unit.Twitch;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class HelixStreamProbeTests
{
    [Fact]
    public void Parse_ListedLiveStream_IsLive()
    {
        Assert.True(
            HelixStreamProbe.Parse(
                """{"data":[{"type":"live","started_at":"2026-12-20T03:59:25Z"}],"pagination":{}}"""
            )
        );
    }

    [Fact]
    public void Parse_EmptyList_IsOffline()
    {
        // What Helix answered for saltysadism on 2026-12-20 while OBS said live (#654).
        Assert.False(HelixStreamProbe.Parse("""{"data":[],"pagination":{}}"""));
    }

    [Theory]
    [InlineData("""{"error":"Unauthorized","status":401}""")]
    [InlineData("not json")]
    public void Parse_NoDataList_IsUnknown(string json)
    {
        Assert.Null(HelixStreamProbe.Parse(json));
    }

    [Fact]
    public void IsLive_WithoutCredentials_IsUnknownAndSendsNothing()
    {
        var probe = new HelixStreamProbe(
            new TwitchSettings { Channel = "saltysadism" },
            NullLogger.Instance
        );

        Assert.Null(probe.IsLive());
    }
}
