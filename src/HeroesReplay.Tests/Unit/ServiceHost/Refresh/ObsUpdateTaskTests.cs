using System;
using HeroesReplay.Core.ServiceHost.Refresh;
using Xunit;

namespace HeroesReplay.Tests.Unit.ServiceHost.Refresh;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class ObsUpdateTaskTests
{
    [Fact]
    public void TheTaskRunsWingetElevatedWithNoTrigger()
    {
        string xml = ObsUpdateTask.Xml(
            @"TOWER\patri",
            @"C:\Users\patri\AppData\Local\Microsoft\WindowsApps\winget.exe",
            TimeSpan.FromMinutes(15)
        );

        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Contains("<Triggers />", xml);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml);
        Assert.Contains("upgrade --id OBSProject.OBSStudio --exact --silent", xml);
        Assert.Contains("<ExecutionTimeLimit>PT15M</ExecutionTimeLimit>", xml);
    }

    [Fact]
    public void NoNewerObsCountsAsSuccess()
    {
        Assert.True(ObsUpdateTask.Succeeded(0));
        Assert.True(ObsUpdateTask.Succeeded(ObsUpdateTask.NoUpdateExitCode));
        Assert.False(ObsUpdateTask.Succeeded(unchecked((int)0x80070005)));
    }

    [Fact]
    public void ParsesSchtasksVerboseCsv()
    {
        string csv =
            "\"HostName\",\"TaskName\",\"Next Run Time\",\"Status\",\"Logon Mode\",\"Last Run Time\",\"Last Result\"\r\n"
            + "\"TOWER\",\"\\HeroesReplay-obs-update\",\"N/A\",\"Ready\",\"Interactive only\",\"07/12/2026 17:00:00\",\"-1978335189\"\r\n";

        (string Status, int? LastResult)? parsed = ObsUpdateTask.ParseQuery(csv);

        Assert.NotNull(parsed);
        Assert.Equal("Ready", parsed.Value.Status);
        Assert.Equal(ObsUpdateTask.NoUpdateExitCode, parsed.Value.LastResult);
    }
}
