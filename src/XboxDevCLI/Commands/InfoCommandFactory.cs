// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class InfoCommandFactory
{
    public static Command Create(
        Func<bool>? useColor = null,
        Func<bool>? isInteractive = null,
        Func<string>? stateDirectory = null)
    {
        var command = new Command("info", "Show version and getting-started links");
        command.SetAction((ParseResult _) =>
        {
            var isInteractiveOutput = isInteractive?.Invoke()
                ?? (Environment.UserInteractive && !Console.IsOutputRedirected);
            var colorEnabled =
                useColor?.Invoke() ?? WelcomeExperience.SupportsColor(Console.IsOutputRedirected);
            WelcomeExperience.WriteLogo(Console.Out, colorEnabled);
            ResultWriter.WriteTerminal(
                new StatusGrid(Rows(CliIdentity.Version)).ToRenderable(ResultWriter.Unicode(Console.Out)),
                Console.Out);

            if (isInteractiveOutput)
            {
                WelcomeExperience.MarkShown(
                    stateDirectory?.Invoke() ?? CliState.GetDefaultDirectory(),
                    CliIdentity.Version);
            }

            return 0;
        });

        return command
            .Requires(CommandRequirement.None)
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Support,
                WritesText: true,
                Output: "The XBOX logo, the version, the project's URL, and the first command to run.",
                Examples: [new("Show the version and where to start", "xbox info")],
                Terminal: TerminalView.Rendered));
    }

    /// <summary>The rows under the logo: the version, where the project lives, and how to start.</summary>
    internal static IEnumerable<StatusRow> Rows(string version) =>
    [
        new(null, Line.Styled("XBOX", StyleNames.Brand).Then(" CLI", StyleNames.GridLabel), version),
        StatusRow.Field("Project", Line.Styled(ProjectLinks.Home, StyleNames.Link)),
        StatusRow.Field("Get started", $"{CliIdentity.CommandName} auth login"),
    ];
}
