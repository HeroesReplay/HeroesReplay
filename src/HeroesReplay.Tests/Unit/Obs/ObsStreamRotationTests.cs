using System;
using HeroesReplay.Core.Obs;
using Newtonsoft.Json.Linq;
using Xunit;

namespace HeroesReplay.Tests.Unit.Obs;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class ObsStreamRotationTests
{
    [Fact]
    public void StreamHealth_ReadsOutputDuration()
    {
        // 98 h 36 min: the output production ran on 2026-12-20, past Twitch's 48-hour cap (#654).
        var status = JObject.Parse(
            """{"outputActive":true,"outputReconnecting":false,"outputBytes":100,"outputDuration":354999219}"""
        );

        ObsStreamHealth health = ObsStreamHealth.Next(null, status, DateTimeOffset.UtcNow);

        Assert.True(health.IsLive);
        Assert.Equal(TimeSpan.FromMilliseconds(354999219), health.OutputDuration);
    }

    [Theory]
    [InlineData(45.9, false, false)]
    [InlineData(46.0, false, true)]
    [InlineData(46.0, true, false)]
    [InlineData(47.5, true, true)]
    public void Due_FollowsRotateAfterBetweenReplaysAndRotateByAlways(
        double hours,
        bool gameSceneWanted,
        bool due
    )
    {
        ObsStreamHealth health = Live(TimeSpan.FromHours(hours));

        Assert.Equal(due, ObsStreamRotation.Due(health, new OBSSettings(), gameSceneWanted));
    }

    [Fact]
    public void Due_ZeroTurnsItOff()
    {
        var settings = new OBSSettings
        {
            StreamRotateAfter = TimeSpan.Zero,
            StreamRotateBy = TimeSpan.Zero,
        };

        Assert.False(ObsStreamRotation.Due(Live(TimeSpan.FromHours(90)), settings, false));
    }

    [Fact]
    public void Due_UnknownDurationIsNeverDue()
    {
        ObsStreamHealth health = ObsStreamHealth.Next(
            null,
            new ObsStreamSample(true, false, 100),
            DateTimeOffset.UtcNow
        );

        Assert.False(ObsStreamRotation.Due(health, new OBSSettings(), false));
    }

    private static ObsStreamHealth Live(TimeSpan running) =>
        ObsStreamHealth.Next(
            null,
            new ObsStreamSample(true, false, 100, (long)running.TotalMilliseconds),
            DateTimeOffset.UtcNow
        );
}
