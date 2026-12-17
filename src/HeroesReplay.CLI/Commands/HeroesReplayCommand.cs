using System.CommandLine;
using HeroesReplay.CLI.Commands.Builds;
using HeroesReplay.CLI.Commands.Calculators;
using HeroesReplay.CLI.Commands.Check;
using HeroesReplay.CLI.Commands.Client;
using HeroesReplay.CLI.Commands.Config;
using HeroesReplay.CLI.Commands.Deps;
using HeroesReplay.CLI.Commands.Doctor;
using HeroesReplay.CLI.Commands.Focus;
using HeroesReplay.CLI.Commands.HeroesProfile;
using HeroesReplay.CLI.Commands.Mcp;
using HeroesReplay.CLI.Commands.Obs;
using HeroesReplay.CLI.Commands.Otel;
using HeroesReplay.CLI.Commands.Services;
using HeroesReplay.CLI.Commands.Spectate;
using HeroesReplay.CLI.Commands.Storage;
using HeroesReplay.CLI.Commands.Twitch;
using HeroesReplay.CLI.Commands.Update;
using HeroesReplay.CLI.Commands.YouTube;

namespace HeroesReplay.CLI.Commands;

public class HeroesReplayCommand : RootCommand
{
    public HeroesReplayCommand()
        : base("The HeroesReplay CLI")
    {
        Subcommands.Add(new SpectateCommand());
        Subcommands.Add(new CalculatorsCommand());
        Subcommands.Add(new BuildsCommand());
        Subcommands.Add(new FocusCommand());
        Subcommands.Add(new CheckCommand());
        Subcommands.Add(new DoctorCommand());
        Subcommands.Add(new ClientCommand());
        Subcommands.Add(new OtelCommand());
        Subcommands.Add(new McpCommand());
        Subcommands.Add(new TwitchCommand());
        Subcommands.Add(new YouTubeCommand());
        Subcommands.Add(new HeroesProfileCommand());
        Subcommands.Add(new ServicesCommand());
        Subcommands.Add(new ObsCommand());
        Subcommands.Add(new UpdateCommand());
        Subcommands.Add(new DepsCommand());
        Subcommands.Add(new ConfigCommand());
        Subcommands.Add(new StorageCommand());
    }
}
