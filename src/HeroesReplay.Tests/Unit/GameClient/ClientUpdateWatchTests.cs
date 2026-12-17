using System;
using System.IO;
using HeroesReplay.Core.GameClient;
using HeroesReplay.Tests.Unit.Support;
using Xunit;

namespace HeroesReplay.Tests.Unit.GameClient;

/// <summary>#486: a listed Heroes build newer than the installed client, noted and warned about.</summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ClientUpdateWatchTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Installed = ["2.57.1.98785", "2.57.1.98858"];

    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "hr-client-update-" + Guid.NewGuid().ToString("N")
    );

    public ClientUpdateWatchTests() => Directory.CreateDirectory(root);

    public void Dispose() => TestTemp.Delete(root);

    [Fact]
    public void NewerThanInstalled_IsTheNewestListedBuildAboveTheCurrentPatch()
    {
        Assert.Equal(
            "2.57.2.99100",
            ClientUpdateWatch.NewerThanInstalled(
                ["2.57.1.98858", "2.57.2.99012", "2.57.2.99100", "2.57.1.98785"],
                Installed
            )
        );
        Assert.Null(
            ClientUpdateWatch.NewerThanInstalled(["2.57.1.98858", "2.57.1.98785"], Installed)
        );
        Assert.Null(ClientUpdateWatch.NewerThanInstalled(["2.57.2.99100"], []));
    }

    [Fact]
    public void ANote_KeepsWhenItBegan_SurvivesAnOlderPage_AndGoesOnceTheClientCatchesUp()
    {
        (ClientUpdatePending first, bool isNew) = ClientUpdateWatch.Note(
            root,
            "2.57.2.99100",
            Installed,
            Now
        );
        (ClientUpdatePending olderPage, bool olderNew) = ClientUpdateWatch.Note(
            root,
            null,
            Installed,
            Now.AddHours(1)
        );
        (ClientUpdatePending again, bool againNew) = ClientUpdateWatch.Note(
            root,
            "2.57.2.99100",
            Installed,
            Now.AddHours(2)
        );
        (ClientUpdatePending updated, _) = ClientUpdateWatch.Note(
            root,
            null,
            [.. Installed, "2.57.2.99100"],
            Now.AddHours(3)
        );

        Assert.True(isNew);
        Assert.Equal("2.57.1.98858", first.InstalledBuild);
        Assert.False(olderNew);
        Assert.Equal("2.57.2.99100", olderPage.Build);
        Assert.False(againNew);
        Assert.Equal(Now, again.FirstSeenUtc);
        Assert.Equal(Now.AddHours(2), again.LastSeenUtc);
        Assert.Null(updated);
        Assert.False(File.Exists(ClientUpdateWatch.FilePath(root)));
    }

    [Fact]
    public void Warning_OnlyAfterThreeHours_WhileFresh_AndWhileTheClientIsBehind()
    {
        ClientUpdateWatch.Note(root, "2.57.2.99100", Installed, Now);
        ClientUpdatePending pending = ClientUpdateWatch.Read(root);

        Assert.Null(ClientUpdateWatch.Warning(pending, Installed, Now.AddHours(2)));
        string warning = ClientUpdateWatch.Warning(
            pending with
            {
                LastSeenUtc = Now.AddHours(4),
            },
            Installed,
            Now.AddHours(4)
        );
        Assert.Contains("2.57.2.99100", warning);
        Assert.Contains("never clicks Update", warning);
        Assert.Null(ClientUpdateWatch.Warning(pending, Installed, Now.AddDays(2)));
        Assert.Null(
            ClientUpdateWatch.Warning(
                pending with
                {
                    LastSeenUtc = Now.AddHours(4),
                },
                [.. Installed, "2.57.2.99100"],
                Now.AddHours(4)
            )
        );
    }
}
