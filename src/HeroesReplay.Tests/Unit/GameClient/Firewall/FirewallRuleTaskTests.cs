using System;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using HeroesReplay.Core.GameClient.Firewall;
using Xunit;

namespace HeroesReplay.Tests.Unit.GameClient.Firewall;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class FirewallRuleTaskTests
{
    private static readonly XNamespace Task =
        "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    private const string GameDirectory = @"C:\Program Files (x86)\Heroes of the Storm";

    [Fact]
    public void Xml_RunsAsSystem_AndThisUserMayStartIt()
    {
        XDocument task = XDocument.Parse(FirewallRuleTask.Xml(Sid, GameDirectory));

        XElement principal = task.Descendants(Task + "Principal").Single();
        Assert.Equal("S-1-5-18", (string)principal.Element(Task + "UserId"));
        Assert.Equal("HighestAvailable", (string)principal.Element(Task + "RunLevel"));
        Assert.Equal(
            "D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;" + Sid + ")",
            (string)task.Descendants(Task + "SecurityDescriptor").Single()
        );
        Assert.Equal("true", (string)task.Descendants(Task + "AllowStartOnDemand").Single());
        Assert.Single(task.Descendants(Task + "BootTrigger"));
        Assert.Single(task.Descendants(Task + "LogonTrigger"));
    }

    [Fact]
    public void Xml_ActionIsPowerShellWithTheEncodedScript()
    {
        XElement exec = XDocument
            .Parse(FirewallRuleTask.Xml(Sid, GameDirectory))
            .Descendants(Task + "Exec")
            .Single();

        Assert.EndsWith(@"\powershell.exe", (string)exec.Element(Task + "Command"));
        string arguments = (string)exec.Element(Task + "Arguments");
        string encoded = arguments.Split(' ').Last();
        string script = Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
        Assert.Equal(FirewallRuleTask.Script(GameDirectory), script);
    }

    [Fact]
    public void Script_AddsTheSpectatorsNamedRuleForEachClientWithoutAnAllowRule()
    {
        string script = FirewallRuleTask.Script(GameDirectory);

        Assert.Contains(
            @"$versions = 'C:\Program Files (x86)\Heroes of the Storm\Versions'",
            script
        );
        Assert.Contains("'HeroesOfTheStorm_x64.exe'", script);
        Assert.Contains("'HeroesReplay inbound ' + $folder.Name", script);
        Assert.Contains("-Direction Inbound -Action Allow", script);
        Assert.Contains("-Profile Any", script);
        Assert.Contains("Get-NetFirewallRule -Direction Inbound |", script);
        Assert.Contains(
            "Remove-NetFirewallRule -Name $copy.InstanceID -ErrorAction SilentlyContinue",
            script
        );
        Assert.True(
            script.IndexOf("New-NetFirewallRule", StringComparison.Ordinal)
                < script.IndexOf("Remove-NetFirewallRule", StringComparison.Ordinal),
            "A missing rule is added before the duplicate clean-up."
        );
        Assert.Contains(FirewallRuleTask.LogFileName, script);
    }

    [Fact]
    public void Script_QuotesASingleQuoteInThePath()
    {
        Assert.Contains(
            @"'C:\Games\O''Brien\Versions'",
            FirewallRuleTask.Script(@"C:\Games\O'Brien")
        );
    }

    [Fact]
    public void SecurityDescriptor_NeedsAUser()
    {
        Assert.Throws<ArgumentException>(() => FirewallRuleTask.SecurityDescriptor(" "));
    }
}
