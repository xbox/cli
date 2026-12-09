// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// Prints a shell completion script. Each script asks the CLI for candidates with
/// System.CommandLine's <c>[suggest]</c> directive, which answers from the command tree, so
/// completion stays offline and never signs in.
/// </summary>
internal static class CompletionCommandFactory
{
    internal static readonly IReadOnlyDictionary<string, string> Scripts = new Dictionary<string, string>
    {
        ["bash"] = "xbox.bash",
        ["zsh"] = "xbox.zsh",
        ["fish"] = "xbox.fish",
        ["powershell"] = "xbox.ps1",
    };

    internal static Command Create()
    {
        var shellArgument = new Argument<string>("shell")
        {
            Description = "Shell to print a script for: bash, zsh, fish, or powershell.",
        };
        shellArgument.AcceptOnlyFromAmong([.. Scripts.Keys]);

        var command = new Command("completion", "Print a shell completion script");
        command.Arguments.Add(shellArgument);
        command.Validators.Add(result =>
        {
            if (result.GetResult(shellArgument) is null or { Tokens.Count: 0 })
            {
                result.AddError("Name a shell: bash, zsh, fish, or powershell.");
            }
        });
        command.WithMetadata(new CommandMetadata(
            Category: HelpCategory.Support,
            Safety: CommandSafety.ReadOnly,
            WritesText: true,
            Details:
                "Printing the script doesn't turn completion on: load it from your shell's startup file, as the " +
                "docs page shows.",
            Output:
                "The script, which completes commands, options, and fixed values such as --output formats " +
                "and context keys.",
            Examples:
            [
                new("Print the script for Bash", "xbox completion bash"),
                new("Print the script for PowerShell", "xbox completion powershell"),
            ],
            Terminal: TerminalView.Rendered));
        command.SetAction(parseResult =>
        {
            Console.Out.Write(Read(Scripts[parseResult.GetRequiredValue(shellArgument)]));
            return 0;
        });

        return command.Requires(CommandRequirement.None).Calls(ServiceEndpoints.None);
    }

    private static string Read(string fileName)
    {
        var name = $"XboxDevCLI.Resources.Completion.{fileName}";
        using var stream = typeof(CompletionCommandFactory).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded completion script '{name}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
