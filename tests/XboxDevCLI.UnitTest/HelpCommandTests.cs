// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using System.CommandLine;
using System.CommandLine.Help;
using XboxDevCLI.CommandLine;
using XboxDevCLI.PlayFab.Generated;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.PlayFab.Commands;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class HelpCommandTests
{
    [Theory]
    [InlineData("playfab api")]
    [InlineData("playfab mps build get")]
    [InlineData("playfab mps build create")]
    public async Task RequestBodyHelp_ExplainsStandardInput(string path)
    {
        string[] segments = path.Split(' ');
        var flag = await InvokeAsync([.. segments, "--help"]);
        var command = await InvokeAsync(["help", .. segments]);

        Assert.Equal(0, flag.ExitCode);
        Assert.Equal(0, command.ExitCode);
        Assert.Empty(flag.Stderr);
        Assert.Empty(command.Stderr);
        Assert.Equal(flag.Stdout, command.Stdout);
        Assert.Contains("or - for stdin", NormalizeWhitespace(flag.Stdout));
    }

    [Theory]
    [InlineData("playfab mps asset upload", "--file-path")]
    [InlineData("xbl config save", "--files")]
    public async Task LocalFileInputHelp_UsesCanonicalFileOption(string path, string oldOption)
    {
        string[] segments = path.Split(' ');
        var flag = await InvokeAsync([.. segments, "--help"]);
        var command = await InvokeAsync(["help", .. segments]);

        Assert.Equal(0, flag.ExitCode);
        Assert.Equal(0, command.ExitCode);
        Assert.Empty(flag.Stderr);
        Assert.Empty(command.Stderr);
        Assert.Equal(flag.Stdout, command.Stdout);
        Assert.Contains("--file ", flag.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(oldOption, flag.Stdout, StringComparison.Ordinal);
        if (path == "xbl config save")
        {
            Assert.Contains("Repeat for more", NormalizeWhitespace(flag.Stdout), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RootHelpInvocations_ProduceIdenticalOutput()
    {
        var invocations = new[]
        {
            Array.Empty<string>(),
            new[] { "help" },
            new[] { "--help" },
            new[] { "-h" },
        };

        var results = new List<CapturedInvocation>();
        foreach (var invocation in invocations)
        {
            results.Add(await InvokeAsync(invocation));
        }

        var expectedOutput = results[0].Stdout;
        Assert.False(string.IsNullOrWhiteSpace(expectedOutput));

        foreach (var result in results)
        {
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(expectedOutput, result.Stdout);
            Assert.Equal(string.Empty, result.Stderr);
            Assert.DoesNotContain("\u001b[", result.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RootAndGroupHelp_BoldAuthoredSectionHeadingsWhenAnsiIsEnabled()
    {
        var rootCommand = Program.BuildRootCommand();
        var authCommand = Assert.Single(
            rootCommand.Subcommands,
            command => command.Name == "auth");
        using var rootWriter = new StringWriter();
        using var groupWriter = new StringWriter();

        CommandHelpWriter.WriteRoot(
            rootWriter,
            rootCommand,
            CliIdentity.CommandName,
            useAnsi: true);
        CommandHelpWriter.Write(
            groupWriter,
            rootCommand,
            authCommand,
            CliIdentity.CommandName,
            useAnsi: true);

        Assert.Contains("\u001b[1mUSAGE\u001b[0m", rootWriter.ToString(), StringComparison.Ordinal);
        Assert.Contains(
            "\u001b[1mGET STARTED\u001b[0m",
            rootWriter.ToString(),
            StringComparison.Ordinal);
        Assert.StartsWith(
            $"XBOX CLI: {CliIdentity.Tagline}",
            rootWriter.ToString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "\u001b[1mCORE COMMANDS\u001b[0m",
            rootWriter.ToString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "\u001b[1mAVAILABLE COMMANDS\u001b[0m",
            groupWriter.ToString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "\u001b[1mLEARN MORE\u001b[0m",
            groupWriter.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootHelp_UsesTaskOrientedSections()
    {
        var result = await InvokeAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith(
            $"XBOX CLI: {CliIdentity.Tagline}",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains("GET STARTED", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("USAGE", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("CORE COMMANDS", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("SUPPORT COMMANDS", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("auth:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("playfab:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains($"{Environment.NewLine}FLAGS{Environment.NewLine}", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("TARGET AND OUTPUT FLAGS", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("CONFIGURATION FLAGS", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("SAFETY AND DIAGNOSTIC FLAGS", result.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            $"{Environment.NewLine}FLAGS{Environment.NewLine}  -o, --output",
            result.Stdout,
            StringComparison.Ordinal);
        // Options that only some commands take are listed in those commands' Help.
        Assert.DoesNotContain("  --client-id", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("  --playfab-title-id <", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("  --profile", result.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            $"{Environment.NewLine}{Environment.NewLine}  --no-input",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains(
            $"{Environment.NewLine}{Environment.NewLine}  -h, --help",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains("EXAMPLES", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("$ xbox game list", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("$ xbox xbl config list --title-id 1234ABCD", result.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            "$ xbox playfab title-data get --playfab-title-id ABC123",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.DoesNotContain("--data-only", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--confirm", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("LEARN MORE", result.Stdout, StringComparison.Ordinal);
        Assert.True(
            result.Stdout.IndexOf("GET STARTED", StringComparison.Ordinal)
            < result.Stdout.IndexOf("USAGE", StringComparison.Ordinal));
        Assert.Equal(
            1,
            result.Stdout.Split(
                $"$ {CliIdentity.CommandName} auth login",
                StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public async Task RootHelp_AlignsAllDescriptionsToOneColumn()
    {
        var result = await InvokeAsync([]);
        var lines = result.Stdout.Split(Environment.NewLine);

        var auth = Assert.Single(
            lines,
            line => line.StartsWith("  auth:", StringComparison.Ordinal));
        var feedback = Assert.Single(
            lines,
            line => line.StartsWith("  feedback:", StringComparison.Ordinal));
        var output = Assert.Single(
            lines,
            line => line.StartsWith("  -o, --output", StringComparison.Ordinal));
        var telemetry = Assert.Single(
            lines,
            line => line.StartsWith("  --disable-telemetry", StringComparison.Ordinal));
        var verbose = Assert.Single(
            lines,
            line => line.StartsWith("  --verbose", StringComparison.Ordinal));
        var help = Assert.Single(
            lines,
            line => line.StartsWith("  -h, --help", StringComparison.Ordinal));

        var expectedDescriptionColumn = auth.IndexOf("Sign in with", StringComparison.Ordinal);
        Assert.Equal(
            expectedDescriptionColumn,
            feedback.IndexOf("Draft a bug", StringComparison.Ordinal));
        Assert.Equal(
            expectedDescriptionColumn,
            output.IndexOf("Output format", StringComparison.Ordinal));
        Assert.Equal(
            expectedDescriptionColumn,
            telemetry.IndexOf("Send no telemetry", StringComparison.Ordinal));
        Assert.Equal(
            expectedDescriptionColumn,
            verbose.IndexOf("Write diagnostics", StringComparison.Ordinal));
        Assert.Equal(
            expectedDescriptionColumn,
            help.IndexOf("Show help", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GroupHelp_ShowsTheGroupsLearnMoreLines()
    {
        var result = await InvokeAsync(["help", "package"]);

        var learnMore = result.Stdout[result.Stdout.IndexOf("LEARN MORE", StringComparison.Ordinal)..];
        var lines = learnMore.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("  Use `xbox package <command> --help` for more information about a command.", lines[1]);
        Assert.Equal($"  {XboxDevCLI.Commands.PackageCommandFactory.UploadLearnMore}", lines[2]);
        Assert.StartsWith("  Read the documentation at ", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GroupHelp_ListsNoInheritedFlags()
    {
        var result = await InvokeAsync(["help", "playfab"]);

        Assert.Contains("AVAILABLE COMMANDS", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("INHERITED FLAGS", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--output", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeafHelp_AlignsInputOptionAndFlagDescriptionsToOneColumn()
    {
        var result = await InvokeAsync(["help", "playfab", "file", "list"]);
        var lines = result.Stdout.Split(Environment.NewLine);

        var entityId = Assert.Single(
            lines,
            line => line.StartsWith("  --entity-id", StringComparison.Ordinal));
        var clientId = Assert.Single(
            lines,
            line => line.StartsWith("  --client-id", StringComparison.Ordinal));

        Assert.Equal(
            entityId.IndexOf("Entity ID", StringComparison.Ordinal),
            clientId.IndexOf("Microsoft Entra client ID", StringComparison.Ordinal));
    }

    [Fact]
    public void RootHelp_NarrowWidthUsesStackedRowsAndShowsAdditionalSymbols()
    {
        var rootCommand = Program.BuildRootCommand();
        rootCommand.Subcommands.Add(new Command("completion", "Generate shell completion scripts"));
        rootCommand.Options.Add(new Option<string?>("--theme")
        {
            Description = "Use a named color theme.",
        });
        using var writer = new StringWriter();

        CommandHelpWriter.WriteRoot(writer, rootCommand, CliIdentity.CommandName, width: 40);

        var output = writer.ToString();
        Assert.Contains("  auth:", output, StringComparison.Ordinal);
        Assert.Contains("  --disable-telemetry", output, StringComparison.Ordinal);
        Assert.Contains("    Send no telemetry", output, StringComparison.Ordinal);
        Assert.Contains("  -o, --output <format>", output, StringComparison.Ordinal);
        Assert.Contains("ADDITIONAL COMMANDS", output, StringComparison.Ordinal);
        Assert.Contains("completion:", output, StringComparison.Ordinal);
        Assert.Contains($"{Environment.NewLine}FLAGS{Environment.NewLine}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("ADDITIONAL FLAGS", output, StringComparison.Ordinal);
        Assert.Contains("--theme <theme>", output, StringComparison.Ordinal);
    }

    [Fact]
    public void GameListHelp_NarrowWidthWrapsTableOutputProse()
    {
        var rootCommand = Program.BuildRootCommand();
        var gameCommand = Assert.Single(
            rootCommand.Subcommands,
            command => command.Name == "game");
        var listCommand = Assert.Single(
            gameCommand.Subcommands,
            command => command.Name == "list");
        using var writer = new StringWriter();

        CommandHelpWriter.Write(
            writer,
            rootCommand,
            listCommand,
            CliIdentity.CommandName,
            width: 60);

        var output = writer.ToString();
        Assert.Contains("Table columns:", output, StringComparison.Ordinal);
        var tableStart = output.IndexOf("OUTPUT", StringComparison.Ordinal);
        var tableEnd = output.IndexOf("LEARN MORE", tableStart, StringComparison.Ordinal);
        var tableOutput = output[tableStart..tableEnd];
        Assert.All(
            tableOutput.Split(Environment.NewLine),
            line => Assert.True(line.Length <= 60, $"Help line exceeded 60 columns: '{line}'"));
    }

    [Fact]
    public void RootCommand_UsesOnlyCrossPlatformHelpAliases()
    {
        var rootCommand = Program.BuildRootCommand();
        var helpOption = Assert.Single(rootCommand.Options.OfType<HelpOption>());

        Assert.Equal("--help", helpOption.Name);
        Assert.Equal(["-h"], helpOption.Aliases);

        var helpCommand = Assert.Single(
            rootCommand.Subcommands,
            command => command.Name == "help");
        Assert.False(helpCommand.Hidden);
    }

    [Fact]
    public void RootCommand_UsesAuthenticationGroupWithoutTopLevelAuthVerbs()
    {
        var rootCommand = Program.BuildRootCommand();
        var authCommand = Assert.Single(
            rootCommand.Subcommands,
            command => command.Name == "auth");

        Assert.Equal(
            ["login", "logout", "status"],
            authCommand.Subcommands.Select(command => command.Name));
        Assert.DoesNotContain(
            rootCommand.Subcommands,
            command => command.Name is "login" or "logout" or "status");
    }

    [Fact]
    public async Task AuthHelpInvocations_ProduceIdenticalOutput()
    {
        var invocations = new[]
        {
            new[] { "auth" },
            new[] { "auth", "--help" },
            new[] { "auth", "-h" },
        };

        var results = new List<CapturedInvocation>();
        foreach (var invocation in invocations)
        {
            results.Add(await InvokeAsync(invocation));
        }

        var expectedOutput = results[0].Stdout;
        Assert.False(string.IsNullOrWhiteSpace(expectedOutput));

        foreach (var result in results)
        {
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(expectedOutput, result.Stdout);
            Assert.Equal(string.Empty, result.Stderr);
        }

        Assert.StartsWith(
            $"DESCRIPTION{Environment.NewLine}  Sign in with Microsoft Entra ID{Environment.NewLine}",
            expectedOutput,
            StringComparison.Ordinal);
        Assert.Contains(
            $"USAGE{Environment.NewLine}  {CliIdentity.CommandName} auth <command> [flags]",
            expectedOutput,
            StringComparison.Ordinal);
        Assert.Contains("AVAILABLE COMMANDS", expectedOutput, StringComparison.Ordinal);
        Assert.Contains("login:", expectedOutput, StringComparison.Ordinal);
        Assert.Contains("logout:", expectedOutput, StringComparison.Ordinal);
        Assert.Contains("status:", expectedOutput, StringComparison.Ordinal);
        // Group Help lists no inherited flags; they're in each auth command's own Help.
        Assert.DoesNotContain("INHERITED FLAGS", expectedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("--client-id", expectedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("--playfab-title-id", expectedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("--profile", expectedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("--confirm", expectedOutput, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-?")]
    [InlineData("/h")]
    [InlineData("/?")]
    public async Task LegacyHelpAliases_AreRejected(string alias)
    {
        var result = await InvokeAsync([alias]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.Stderr));
    }

    [Fact]
    public async Task UnknownRootCommand_PrintsOnlyContextualUsageToStderr()
    {
        var result = await InvokeAsync(["dsadsa"]);

        var expected =
            $"""
            unknown command "dsadsa" for "{CliIdentity.CommandName}"

            Usage:  {CliIdentity.CommandName} <command> [subcommand...] [flags]

            Available commands:
              age-rating
              audience
              auth
              completion
              context
              feedback
              game
              help
              info
              package
              pc
              playfab
              playtest
              sandbox
              seller
              store-listing
              test-account
              upgrade
              xbl
            """ + Environment.NewLine;

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal(NormalizeNewLines(expected), NormalizeNewLines(result.Stderr));
        Assert.DoesNotContain(
            "Required command was not provided.",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Unrecognized command or argument",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownAuthCommand_PrintsAuthenticationCommands()
    {
        var result = await InvokeAsync(["auth", "dsadsa"]);

        var expected =
            $"""
            unknown command "dsadsa" for "{CliIdentity.CommandName} auth"

            Usage:  {CliIdentity.CommandName} auth <command> [flags]

            Available commands:
              login
              logout
              status
            """ + Environment.NewLine;

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal(NormalizeNewLines(expected), NormalizeNewLines(result.Stderr));
        Assert.DoesNotContain("Required command was not provided.", result.Stderr);
        Assert.DoesNotContain("Unrecognized command or argument", result.Stderr);
    }

    [Fact]
    public async Task UnknownNestedCommand_PrintsParentContext()
    {
        var result = await InvokeAsync(["playfab", "dsadsa"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.StartsWith(
            $"unknown command \"dsadsa\" for \"{CliIdentity.CommandName} playfab\"",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.Contains(
            $"Usage:  {CliIdentity.CommandName} playfab <command> [flags]",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.Contains(
            $"Available commands:{Environment.NewLine}  api",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Required command was not provided.", result.Stderr);
        Assert.DoesNotContain("Unrecognized command or argument", result.Stderr);
    }

    [Fact]
    public async Task HelpFlag_WithUnknownNestedPath_PrintsTheSameContextualError()
    {
        var helpCommand = await InvokeAsync(["help", "playfab", "dsadsa"]);
        var helpFlag = await InvokeAsync(["playfab", "dsadsa", "--help"]);

        Assert.Equal(1, helpCommand.ExitCode);
        Assert.Equal(string.Empty, helpCommand.Stdout);
        Assert.Equal(1, helpFlag.ExitCode);
        Assert.Equal(string.Empty, helpFlag.Stdout);
        Assert.Equal(helpCommand.Stderr, helpFlag.Stderr);
        Assert.Contains(
            $"Usage:  {CliIdentity.CommandName} playfab <command> [flags]",
            helpFlag.Stderr,
            StringComparison.Ordinal);
        Assert.Contains("Available commands:", helpFlag.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpFlag_WithExtraSegmentAfterLeaf_PrintsTheSameContextualError()
    {
        var helpCommand = await InvokeAsync(["help", "playfab", "file", "list", "extra"]);
        var helpFlag = await InvokeAsync(["playfab", "file", "list", "extra", "--help"]);

        Assert.Equal(1, helpCommand.ExitCode);
        Assert.Equal(string.Empty, helpCommand.Stdout);
        Assert.Equal(1, helpFlag.ExitCode);
        Assert.Equal(string.Empty, helpFlag.Stdout);
        Assert.Equal(helpCommand.Stderr, helpFlag.Stderr);
        Assert.Contains(
            $"Usage:  {CliIdentity.CommandName} playfab file list [flags]",
            helpFlag.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("<command>", helpFlag.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Available commands:", helpFlag.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpFlag_StillClearsUnknownOptionAndItsValue()
    {
        var result = await InvokeAsync(
            ["playfab", "file", "list", "--unknown-option", "value", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.Stdout));
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public async Task ExtraSegmentAfterLeaf_PrintsOnlyTheContextualError()
    {
        var result = await InvokeAsync(["auth", "login", "seller", "list"]);
        var helpCommand = await InvokeAsync(["help", "auth", "login", "seller", "list"]);

        var expected =
            $"""
            unknown command "seller" for "{CliIdentity.CommandName} auth login"

            Usage:  {CliIdentity.CommandName} auth login [flags]
            """ + Environment.NewLine;

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal(NormalizeNewLines(expected), NormalizeNewLines(result.Stderr));
        Assert.Equal(helpCommand.Stderr, result.Stderr);
    }

    [Fact]
    public async Task ExtraSegmentAndUnknownOptionAfterLeaf_WritesEachErrorOnce()
    {
        var result = await InvokeAsync(["auth", "login", "seller", "list", "--nope"]);

        var expected =
            $"""
            Unrecognized command or argument 'seller'.
            Unrecognized command or argument 'list'.
            Unrecognized command or argument '--nope'.

            Usage:  {CliIdentity.CommandName} auth login [flags]
            Run '{CliIdentity.CommandName} help auth login' for more.
            """ + Environment.NewLine;

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal(NormalizeNewLines(expected), NormalizeNewLines(result.Stderr));
    }

    [Fact]
    public async Task ParseErrorOnLeaf_WritesEachErrorOnceThenOnlyTheUsage()
    {
        var result = await InvokeAsync(["playfab", "economy", "inventory", "operation", "status", "extra"]);

        var expected =
            $"""
            Unrecognized command or argument 'extra'.
            {EntityOptions.RequiredError}

            Usage:  {CliIdentity.CommandName} playfab economy inventory operation status --operation-token <operation-token> [flags]
            Run '{CliIdentity.CommandName} help playfab economy inventory operation status' for more.
            """ + Environment.NewLine;

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal(NormalizeNewLines(expected), NormalizeNewLines(result.Stderr));
    }

    [Fact]
    public async Task LeafHelp_UsesTheUnifiedRendererRatherThanSystemCommandLine()
    {
        var result = await InvokeAsync(["playfab", "title-data", "get", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.StartsWith("DESCRIPTION", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("USAGE", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("-h, --help", result.Stdout, StringComparison.Ordinal);

        // The stock System.CommandLine renderer's headings must no longer appear anywhere.
        Assert.DoesNotContain("Description:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Options:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("-?", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("/?", result.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EveryCommandPath))]
    public async Task HelpCommandAndHelpFlag_AreEquivalentAtEveryDepth(string commandPath)
    {
        var segments = commandPath.Split(' ');

        var viaHelpCommand = await InvokeAsync([.. new[] { "help" }.Concat(segments)]);
        var viaHelpFlag = await InvokeAsync([.. segments.Concat(["--help"])]);
        var viaShortFlag = await InvokeAsync([.. segments.Concat(["-h"])]);

        Assert.Equal(0, viaHelpCommand.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(viaHelpCommand.Stdout));
        Assert.Equal(string.Empty, viaHelpCommand.Stderr);

        Assert.Equal(viaHelpCommand.Stdout, viaHelpFlag.Stdout);
        Assert.Equal(viaHelpCommand.Stdout, viaShortFlag.Stdout);

        // Whether a bare invocation prints help is a property of the command's structure, not of
        // its name: a group has no action of its own, so it must render its own help rather than a
        // parse error. Resolving the command answers that directly instead of guessing from the
        // last segment.
        Assert.True(CommandPath.TryResolve(
            Program.BuildRootCommand(), segments, out var target, out _, out _));

        if (target!.Subcommands.Count > 0)
        {
            var viaBareInvocation = await InvokeAsync(segments);
            Assert.Equal(0, viaBareInvocation.ExitCode);
            Assert.Equal(viaHelpCommand.Stdout, viaBareInvocation.Stdout);
        }
    }

    /// <summary>
    /// Every command path in the tree, at every depth. Enumerating the real tree rather than
    /// hand-picking a handful of paths turns "help is equivalent at any depth" from an anecdote
    /// into a proof, and means a newly registered command is covered the moment it is added.
    /// </summary>
    public static TheoryData<string> EveryCommandPath()
    {
        var data = new TheoryData<string>();
        foreach (var path in EnumeratePaths(Program.BuildRootCommand(), []))
        {
            data.Add(path);
        }

        return data;
    }

    private static IEnumerable<string> EnumeratePaths(Command command, string[] prefix)
    {
        foreach (var subcommand in command.Subcommands)
        {
            // 'help' takes a command path of its own; invoking 'help help' is not a depth test.
            if (subcommand.Hidden || subcommand.Name == "help")
            {
                continue;
            }

            string[] path = [.. prefix, subcommand.Name];
            yield return string.Join(' ', path);

            foreach (var nested in EnumeratePaths(subcommand, path))
            {
                yield return nested;
            }
        }
    }

    [Theory]
    [InlineData("playfab", "xbox playfab <command> [flags]")]
    [InlineData("playfab file", "xbox playfab file <command> [flags]")]
    [InlineData("playfab economy inventory collection", "xbox playfab economy inventory collection <command> [flags]")]
    public async Task GroupHelp_GeneratesUsageFromTheRealCommandDepth(string commandPath, string expectedUsage)
    {
        var result = await InvokeAsync([.. commandPath.Split(' '), "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(
            $"USAGE{Environment.NewLine}  {expectedUsage}",
            result.Stdout,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeafHelp_UsageIncludesArgumentsAndRequiredOptions()
    {
        var result = await InvokeAsync(["playfab", "api", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(
            $"USAGE{Environment.NewLine}  {CliIdentity.CommandName} playfab api <api-path>",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains("REQUIRED INPUT", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("<api-path>", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeafHelp_DocumentsOptionalPositionalInput()
    {
        var result = await InvokeAsync(["playfab", "title-data", "get", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(
            $"USAGE{Environment.NewLine}  {CliIdentity.CommandName} playfab title-data get [key] [flags]",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains("OPTIONAL INPUT", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("[key]", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeafHelp_DocumentsOptionalVariadicInput()
    {
        var result = await InvokeAsync(["help", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(
            $"USAGE{Environment.NewLine}  {CliIdentity.CommandName} help [command...] [flags]",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains("[command...]", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeafHelp_DocumentsRequiredVariadicInput()
    {
        var result = await InvokeAsync(["playfab", "file", "delete", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(
            $"USAGE{Environment.NewLine}  {CliIdentity.CommandName} playfab file delete <names...>",
            result.Stdout,
            StringComparison.Ordinal);
        Assert.Contains("<names...>", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void LeafHelp_WrapsLongDescriptionToConfiguredWidth()
    {
        const int width = 40;
        var rootCommand = Program.BuildRootCommand();
        var target = ResolveCommand(rootCommand, "playfab", "player", "account", "get");
        using var writer = new StringWriter();

        CommandHelpWriter.Write(
            writer,
            rootCommand,
            target,
            CliIdentity.CommandName,
            width);

        var lines = writer.ToString().Split(Environment.NewLine);
        var descriptionStart = Array.IndexOf(lines, "DESCRIPTION");
        var descriptionEnd = Array.IndexOf(lines, string.Empty, descriptionStart + 1);
        var descriptionLines = lines[(descriptionStart + 1)..descriptionEnd];

        Assert.NotEmpty(descriptionLines);
        Assert.All(descriptionLines, line => Assert.True(
            line.Length <= width,
            $"Description line exceeded {width} columns: '{line}'"));
        Assert.True(descriptionLines.Length > 1, "The description should wrap onto more than one line.");
        Assert.Contains("from their PlayFab ID", string.Join(' ', descriptionLines.Select(line => line.Trim())), StringComparison.Ordinal);
    }

    /// <summary>
    /// The shared <c>--confirm</c> is listed on every <c>playfab</c> command that reads it, and on
    /// no other. The ones listed here read it in their own code rather than only through a Delete
    /// or Shutdown path, so their metadata has to say so.
    /// </summary>
    [Theory]
    [InlineData("playfab mps build delete", true)]
    [InlineData("playfab economy inventory operation execute", true)]
    [InlineData("playfab api-policy set", true)]
    [InlineData("playfab api", true)]
    [InlineData("playfab file delete", true)]
    [InlineData("playfab title-data delete", true)]
    [InlineData("playfab player-data delete", true)]
    [InlineData("playfab service-principal revoke", true)]
    [InlineData("playfab mps title status", false)]
    [InlineData("playfab mps title enable", false)]
    public async Task LeafHelp_ListsConfirmOnlyWhereTheCommandReadsIt(string path, bool listed)
    {
        var help = await InvokeAsync([.. path.Split(' '), "--help"]);

        Assert.Equal(listed, help.Stdout.Contains("--confirm", StringComparison.Ordinal));
        Assert.DoesNotContain("SAFETY", help.Stdout, StringComparison.Ordinal);
    }

    /// <summary>A command that writes the same text whatever <c>--output</c> is doesn't list it.</summary>
    [Theory]
    [InlineData("info", false)]
    [InlineData("completion", false)]
    [InlineData("auth login", false)]
    [InlineData("auth status", true)]
    public async Task LeafHelp_ListsOutputOnlyWhereItChangesWhatTheCommandWrites(string path, bool listed)
    {
        var help = await InvokeAsync([.. path.Split(' '), "--help"]);

        Assert.Equal(listed, help.Stdout.Contains("-o, --output", StringComparison.Ordinal));
    }

    [Fact]
    public async Task XboxPartnerLeafHelp_DescribesItsInputsAndCallsNoPlayFabApi()
    {
        var gameList = await InvokeAsync(["game", "list", "--help"]);
        var gameGet = await InvokeAsync(["game", "get", "--help"]);
        var sellerList = await InvokeAsync(["seller", "list", "--help"]);

        Assert.Contains("--keyword", gameGet.Stdout, StringComparison.Ordinal);
        Assert.Contains("--store-id", gameGet.Stdout, StringComparison.Ordinal);
        Assert.Contains("[title-id]", gameGet.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--title-id", gameGet.Stdout, StringComparison.Ordinal);
        Assert.Contains("--details", gameList.Stdout, StringComparison.Ordinal);
        Assert.Contains("-d", gameGet.Stdout, StringComparison.Ordinal);
        Assert.Contains("sellers the signed-in developer belongs to", sellerList.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("PlayFab API", sellerList.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContextLeafHelp_DescribesLocalCommands()
    {
        var get = await InvokeAsync(["context", "get", "--help"]);
        var set = await InvokeAsync(["context", "set", "--help"]);
        var unset = await InvokeAsync(["context", "unset", "--help"]);
        var normalizedSet = NormalizeWhitespace(set.Stdout);

        // Context is local state: 'set' doesn't check a value with the service, and says so.
        Assert.Contains("without checking it with the service", normalizedSet, StringComparison.Ordinal);
        Assert.DoesNotContain("PlayFab API", set.Stdout, StringComparison.Ordinal);

        // Like 'git config set', the key and value are positional, so 'set' takes no --seller-id,
        // and its Help says where to find the keys it can save.
        Assert.Contains("xbox context set <key> <value> [flags]", set.Stdout, StringComparison.Ordinal);
        Assert.Contains("$ xbox context set seller-id 1234567", set.Stdout, StringComparison.Ordinal);
        Assert.Contains("$ xbox context set playfab-title-id ABC123 --profile test", set.Stdout, StringComparison.Ordinal);
        Assert.Contains("'xbox context key list' lists them", normalizedSet, StringComparison.Ordinal);
        Assert.DoesNotContain("--seller-id", set.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("$ xbox context set", get.Stdout, StringComparison.Ordinal);
        Assert.Contains("--all", unset.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("schema", "list")]
    [InlineData("schema", "get")]
    [InlineData("schema", "download")]
    [InlineData("config", "list")]
    [InlineData("config", "status")]
    [InlineData("config", "download")]
    [InlineData("config", "save")]
    [InlineData("config", "publish")]
    public async Task XboxLiveSingularResourceHelp_UsesCanonicalPaths(string resource, string action)
    {
        var helpCommand = await InvokeAsync(["help", "xbl", resource, action]);
        var helpOption = await InvokeAsync(["xbl", resource, action, "--help"]);

        Assert.Equal(0, helpCommand.ExitCode);
        Assert.Equal(0, helpOption.ExitCode);
        Assert.Empty(helpCommand.Stderr);
        Assert.Empty(helpOption.Stderr);
        Assert.Equal(helpCommand.Stdout, helpOption.Stdout);
        Assert.Contains(
            $"{CliIdentity.CommandName} xbl {resource} {action}",
            NormalizeWhitespace(helpCommand.Stdout),
            StringComparison.Ordinal);
        Assert.DoesNotContain("xbl schemas", helpCommand.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("xbl document", helpCommand.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("xbl configuration", helpCommand.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("xbl publish", helpCommand.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task XboxLiveGroupHelp_ListsSingularResources()
    {
        var result = await InvokeAsync(["help", "xbl"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains("config:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("schema:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("schemas:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("document:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("configuration:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("publish:", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task XboxLivePhaseTwoHelp_StatesDefaultsAndTableSupport()
    {
        var schemaList = await InvokeAsync(["xbl", "schema", "list", "--help"]);
        var schemaDownload = await InvokeAsync(["xbl", "schema", "download", "--help"]);
        var documents = await InvokeAsync(["xbl", "config", "download", "--help"]);
        string normalizedSchemaList = NormalizeWhitespace(schemaList.Stdout);
        string normalizedSchemaDownload = NormalizeWhitespace(schemaDownload.Stdout);
        string normalizedDocuments = NormalizeWhitespace(documents.Stdout);

        Assert.Equal(0, schemaList.ExitCode);
        Assert.Contains("instead of every type.", normalizedSchemaList, StringComparison.Ordinal);
        Assert.Contains("table", normalizedSchemaList, StringComparison.Ordinal);
        Assert.Equal(0, schemaDownload.ExitCode);
        Assert.Contains("Default: every version.", normalizedSchemaDownload, StringComparison.Ordinal);
        Assert.Contains("--dest", normalizedSchemaDownload, StringComparison.Ordinal);
        Assert.Contains("or - to write one to stdout", normalizedSchemaDownload, StringComparison.Ordinal);

        Assert.Equal(0, documents.ExitCode);
        Assert.Contains("--sandbox-id <id>", normalizedDocuments, StringComparison.Ordinal);
        Assert.Contains("sandbox (default)", normalizedDocuments, StringComparison.Ordinal);
        Assert.DoesNotContain("--live", normalizedDocuments, StringComparison.Ordinal);
        Assert.Contains("Default: the latest.", normalizedDocuments, StringComparison.Ordinal);
        Assert.Contains("Default: every document.", normalizedDocuments, StringComparison.Ordinal);
        Assert.Contains("table", normalizedDocuments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task XboxLivePhaseThreeHelp_StatesDefaultsAndTableSupport()
    {
        var save = await InvokeAsync(["xbl", "config", "save", "--help"]);
        var configurations =
            await InvokeAsync(["xbl", "config", "list", "--help"]);
        var status =
            await InvokeAsync(["xbl", "config", "status", "--help"]);
        var publish = await InvokeAsync(["xbl", "config", "publish", "--help"]);
        string normalizedSave = NormalizeWhitespace(save.Stdout);
        string normalizedConfigurations = NormalizeWhitespace(configurations.Stdout);
        string normalizedStatus = NormalizeWhitespace(status.Stdout);
        string normalizedPublish = NormalizeWhitespace(publish.Stdout);

        Assert.Equal(0, save.ExitCode);
        Assert.Contains("--sandbox-id <id>", normalizedSave, StringComparison.Ordinal);
        Assert.Contains("sandbox (default)", normalizedSave, StringComparison.Ordinal);
        Assert.Contains("Default: the ETag file config download saved.", normalizedSave, StringComparison.Ordinal);
        Assert.Contains("--force", normalizedSave, StringComparison.Ordinal);
        Assert.DoesNotContain("--overwrite", normalizedSave, StringComparison.Ordinal);
        Assert.Contains("Table columns:", normalizedSave, StringComparison.Ordinal);

        Assert.Equal(0, configurations.ExitCode);
        Assert.Contains("XBOX_TITLE_ID", normalizedConfigurations, StringComparison.Ordinal);
        Assert.Contains("whether each draft has changes", normalizedConfigurations, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Table columns:", normalizedConfigurations, StringComparison.Ordinal);

        Assert.Equal(0, status.ExitCode);
        Assert.Contains("--sandbox-id <id>", normalizedStatus, StringComparison.Ordinal);
        Assert.Contains("--title-id", normalizedStatus, StringComparison.Ordinal);
        Assert.Contains("XBOX_TITLE_ID", normalizedStatus, StringComparison.Ordinal);
        Assert.Contains("instead of --title-id", normalizedStatus, StringComparison.Ordinal);
        Assert.Contains("lastPublish", normalizedStatus, StringComparison.Ordinal);
        Assert.Contains("Table columns:", normalizedStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("--user-id", normalizedStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("--user-email", normalizedStatus, StringComparison.Ordinal);

        Assert.Equal(0, publish.ExitCode);
        Assert.Contains("Default: the latest.", normalizedPublish, StringComparison.Ordinal);
        Assert.DoesNotContain("--source-view", normalizedPublish, StringComparison.Ordinal);
        Assert.Contains("--sandbox-id <id>", normalizedPublish, StringComparison.Ordinal);
        Assert.Contains("--source-sandbox-id <id>", normalizedPublish, StringComparison.Ordinal);
        Assert.DoesNotContain("--from", normalizedPublish, StringComparison.Ordinal);
        Assert.DoesNotContain("--to", normalizedPublish, StringComparison.Ordinal);
        Assert.Contains("Table columns:", normalizedPublish, StringComparison.Ordinal);
    }

    [Fact]
    public void XboxLiveConfigurationCommands_HaveNoShortAliasesButOutputAndConfirm()
    {
        var xbl = Program.BuildRootCommand().Subcommands.Single(command => command.Name == "xbl");
        string[] shortAliases =
        [
            .. xbl.Subcommands
                .Where(group => group.Name is "config" or "schema")
                .SelectMany(group => group.Subcommands)
                .SelectMany(command => command.Options
                    .SelectMany(option => option.Aliases)
                    .Where(alias => alias.Length == 2 && alias[0] == '-' && alias[1] != '-')
                    .Select(alias => $"{command.Name} {alias}")),
        ];

        Assert.Equal(["publish -y"], shortAliases);
    }

    [Fact]
    public async Task LeafHelp_ExplainsDeleteConfirmationForInventoryOperationBatches()
    {
        var result = await InvokeAsync(
            ["playfab", "economy", "inventory", "operation", "execute", "--help"]);
        var normalizedOutput = string.Join(
            ' ',
            result.Stdout.Split(
                [' ', '\r', '\n', '\t'],
                StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("Delete operation", normalizedOutput, StringComparison.Ordinal);
        Assert.Contains("only with --confirm", normalizedOutput, StringComparison.Ordinal);
    }

    /// <summary>
    /// Commands that once said nothing about their effect, because no metadata had ever been
    /// attached. Each changes a production title, and its Help names the operation that does it.
    /// </summary>
    [Theory]
    [InlineData("playfab title-data set", "/Admin/SetTitleData")]
    [InlineData("playfab group member add", "/Group/AddMembers")]
    [InlineData("playfab api-policy set", "/Admin/UpdatePolicy")]
    [InlineData("playfab player-data delete", "/Admin/UpdateUserData")]
    [InlineData("playfab cloudscript function register", "/CloudScript/RegisterHttpFunction")]
    [InlineData("playfab file upload", "/File/InitiateFileUploads")]
    [InlineData("playfab mps build create", "/MultiplayerServer/CreateBuildWithManagedContainer")]
    public async Task MutatingLeafHelp_NamesItsApiPath(
        string commandPath,
        string expectedApiPath)
    {
        var result = await InvokeAsync([.. commandPath.Split(' '), "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("LEARN MORE", result.Stdout, StringComparison.Ordinal);

        // Accepts either LEARN MORE shape: one path shares the lead-in's line, several are listed
        // under it.
        Assert.Contains(
            result.Stdout.Split(Environment.NewLine),
            line => line.EndsWith(expectedApiPath, StringComparison.Ordinal));
    }

    /// <summary>
    /// A command reaching several endpoints lists them one per line. Comma-joining the six
    /// <c>player-data</c> paths produced a 200-column line in a section the renderer copies
    /// verbatim, so it overflowed every terminal it was shown in.
    /// </summary>
    [Fact]
    public async Task LeafHelp_ListsSeveralApiPathsOnePerLine()
    {
        var single = await InvokeAsync(["playfab", "file", "list", "--help"]);
        var several = await InvokeAsync(["playfab", "player-data", "get", "--help"]);

        Assert.Contains(
            "PlayFab API: /File/GetFiles",
            single.Stdout,
            StringComparison.Ordinal);

        var lines = several.Stdout.Split(Environment.NewLine);
        Assert.Contains("  PlayFab APIs:", lines);
        Assert.Contains("    /Admin/GetUserData", lines);
        Assert.Contains("    /Admin/GetUserPublisherInternalData", lines);

        // Scoped to the lines naming a path: the rest of the page has its own width rules, and a
        // later change to an unrelated section should not land on this test.
        var apiPathLines = lines.Where(line => line.Contains("/Admin/GetUser", StringComparison.Ordinal));
        Assert.All(apiPathLines, line => Assert.True(
            line.Length <= 80,
            $"API path line exceeded 80 columns: '{line}'"));
    }

    /// <summary>
    /// A command with no output prose, table, paging, or exit codes renders no OUTPUT or EXIT
    /// CODES section, and its classification renders nothing. Asserted against a synthetic command
    /// so that adding prose to a real command can't break it.
    /// </summary>
    [Fact]
    public void LeafHelp_OmitsSectionsThatHaveNoContent()
    {
        var rootCommand = new RootCommand("Test root");
        var command = new Command("bare", "A command with only a classification");
        command.WithMetadata(new CommandMetadata(Safety: CommandSafety.ReadOnly));
        rootCommand.Subcommands.Add(command);
        using var writer = new StringWriter();

        CommandHelpWriter.Write(writer, rootCommand, command, CliIdentity.CommandName);

        var help = writer.ToString();
        Assert.DoesNotContain("OUTPUT", help, StringComparison.Ordinal);
        Assert.DoesNotContain("EXIT CODES", help, StringComparison.Ordinal);
        Assert.DoesNotContain("SAFETY", help, StringComparison.Ordinal);
        Assert.DoesNotContain("Read-only", help, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every example in <c>playfab api</c> Help calls a real, read-only PlayFab operation, so an
    /// agent copying one can't change a title. Any string parses as a path, so parsing alone
    /// can't show this.
    /// </summary>
    [Fact]
    public async Task ApiHelp_ExamplesCallRealReadOnlyOperations()
    {
        // The path is supplied by the caller, so Help says the effect depends on it.
        var help = await InvokeAsync(["playfab", "api", "--help"]);
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("Operations whose names don't start with Get, List, or Search change something", NormalizeWhitespace(help.Stdout), StringComparison.Ordinal);
        Assert.Contains("OUTPUT", help.Stdout, StringComparison.Ordinal);

        var api = Program.BuildRootCommand().Subcommands
            .Single(command => command.Name == "playfab").Subcommands
            .Single(command => command.Name == "api");
        var examples = CommandMetadataRegistry.GetMetadata(api).Examples;
        Assert.NotNull(examples);
        Assert.NotEmpty(examples);

        foreach (var example in examples)
        {
            Assert.Contains($"$ {example.Command}", help.Stdout, StringComparison.Ordinal);
            var path = example.Command.Split(' ')[3];
            Assert.Contains(PlayFabApiMetadata.AllEndpoints, endpoint => endpoint.Path == path);
            Assert.True(DestructiveOperations.IsReadOnly(path), $"{path} isn't read-only");
        }
    }

    /// <summary>
    /// The CLI bundles no API descriptions, so Help is how an agent learns where to look: the path
    /// format, PlayFab's REST reference and Swagger specs, and which token the call is made with.
    /// The links are in a section the renderer doesn't wrap, so they must fit 80 columns as written.
    /// </summary>
    [Fact]
    public async Task ApiHelp_PointsToPlayFabsReferenceAndSpecs()
    {
        var help = await InvokeAsync(["playfab", "api", "--help"]);

        Assert.Equal(0, help.ExitCode);
        var text = NormalizeWhitespace(help.Stdout);
        Assert.Contains("/<Prefix>/<Operation>", text, StringComparison.Ordinal);
        Assert.Contains("JSON request object", text, StringComparison.Ordinal);
        Assert.Contains("https://learn.microsoft.com/rest/api/playfab/", text, StringComparison.Ordinal);
        Assert.Contains(
            "https://github.com/PlayFab/API_Specs/tree/master/Swagger/PlayFab",
            text,
            StringComparison.Ordinal);
        // Spec files are named for API groups, which a path's first segment doesn't always match.
        Assert.Contains("/Catalog is in Economy.swagger.json", text, StringComparison.Ordinal);
        Assert.Contains("security field", text, StringComparison.Ordinal);
        Assert.Contains(
            "in place of a title secret key or title entity token",
            text,
            StringComparison.Ordinal);

        var root = Program.BuildRootCommand();
        Assert.True(CommandPath.TryResolve(root, ["playfab", "api"], out var api, out _, out _));
        using var narrow = new StringWriter();
        CommandHelpWriter.Write(narrow, root, api, CliIdentity.CommandName, width: 80);
        var learnMore = narrow.ToString().Split(Environment.NewLine)
            .SkipWhile(line => line != "LEARN MORE")
            .TakeWhile(line => line.Length > 0)
            .Where(line => !line.Contains("Read the documentation at", StringComparison.Ordinal));
        Assert.All(learnMore, line => Assert.True(
            line.Length <= 80,
            $"LEARN MORE line exceeded 80 columns: '{line}'"));
    }

    [Fact]
    public async Task LeafHelp_RendersCuratedExamplesAndOutput()
    {
        var result = await InvokeAsync(
            ["playfab", "economy", "inventory", "collection", "list", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("EXAMPLES", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("OUTPUT", result.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            "PlayFab API: /Inventory/GetInventoryCollectionIds",
            result.Stdout,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task SandboxListHelp_RendersMetadata()
    {
        var result = await InvokeAsync(["sandbox", "list", "--help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("EXAMPLES", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("OUTPUT", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Table columns: SANDBOX, TYPE, GLOBAL.", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("sandboxes array", NormalizeWhitespace(result.Stdout), StringComparison.Ordinal);
        Assert.Contains("--output table", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("/xboxpartner/", result.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("list", "xbox test-account batch list --mine --limit 5", "BATCH ID")]
    [InlineData("get", "xbox test-account batch get 123456 --output table", "GAMERTAG")]
    public async Task TestAccountBatchHelp_RendersMetadata(
        string verb,
        string example,
        string column)
    {
        var result = await InvokeAsync(["test-account", "batch", verb, "--help"]);

        Assert.Equal(0, result.ExitCode);
        foreach (string section in new[] { "EXAMPLES", "OUTPUT", "Table columns:" })
        {
            Assert.Contains(section, result.Stdout, StringComparison.Ordinal);
        }

        Assert.Contains(example, result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("XboxPartner", result.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(column, result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestAccountBatchListHelp_ExplainsIncludeSandboxes()
    {
        var result = await InvokeAsync(["test-account", "batch", "list", "--help"]);
        string help = NormalizeWhitespace(result.Stdout);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--include-sandboxes", help, StringComparison.Ordinal);
        Assert.Contains("SANDBOXES", help, StringComparison.Ordinal);
        Assert.Contains("Without --limit, only the newest 10.", help, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("batch")]
    [InlineData("batch list")]
    [InlineData("batch get")]
    [InlineData("batch create")]
    [InlineData("batch update")]
    [InlineData("batch delete")]
    [InlineData("get")]
    [InlineData("job")]
    [InlineData("job get")]
    [InlineData("job wait")]
    public async Task TestAccountHelp_DescribesBehaviorWithoutInternalServices(string command)
    {
        string[] path = ["test-account", .. command.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        var optionHelp = await InvokeAsync([.. path, "--help"]);
        var helpCommand = await InvokeAsync(["help", .. path]);

        Assert.Equal(0, optionHelp.ExitCode);
        Assert.Equal(0, helpCommand.ExitCode);
        Assert.Equal(optionHelp.Stdout, helpCommand.Stdout);
        Assert.DoesNotContain("XboxPartner", optionHelp.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XTAS", optionHelp.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("deployment", optionHelp.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/xboxpartner/", optionHelp.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// An option's description says what it sets, its values, and its default. A value with a
    /// format of its own is explained on the command's page of the docs, not in every Help that
    /// shows the option.
    /// </summary>
    [Fact]
    public void OptionDescriptions_StayWithin25Words()
    {
        var root = Program.BuildRootCommand();
        var tooLong = All(root).Prepend(root)
            .SelectMany(command => command.Options
                .Where(option => !option.Hidden)
                .Select(option => (
                    Path: string.Join(' ', CommandPath.Resolve(root, command)),
                    option.Name,
                    Words: ContextResolver.Describe(option)
                        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length)))
            .Where(entry => entry.Words > 25)
            .Select(entry => $"xbox {entry.Path} {entry.Name}: {entry.Words} words")
            .ToArray();

        Assert.True(tooLong.Length == 0, string.Join(Environment.NewLine, tooLong));

        static IEnumerable<Command> All(Command command) =>
            command.Subcommands.Where(subcommand => !subcommand.Hidden)
                .SelectMany(subcommand => All(subcommand).Prepend(subcommand));
    }

    /// <summary>
    /// A command's Help says what it does, how to call it, and what comes back. What doesn't fit
    /// in 500 words belongs on the command's page of the docs.
    /// </summary>
    [Fact]
    public void LeafHelp_StaysWithin500Words()
    {
        var root = Program.BuildRootCommand();
        var tooLong = Leaves(root)
            .Select(command =>
            {
                using var writer = new StringWriter();
                CommandHelpWriter.Write(writer, root, command, CliIdentity.CommandName);
                var words = writer.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                return (Path: string.Join(' ', CommandPath.Resolve(root, command)), Words: words);
            })
            .Where(entry => entry.Words > 500)
            .Select(entry => $"xbox {entry.Path}: {entry.Words} words")
            .ToArray();

        Assert.Empty(tooLong);

        static IEnumerable<Command> Leaves(Command command) =>
            command.Subcommands.Where(subcommand => !subcommand.Hidden).SelectMany(subcommand =>
                subcommand.Subcommands.Any(child => !child.Hidden) ? Leaves(subcommand) : [subcommand]);
    }

    /// <summary>
    /// Help says how the CLI works, not how to behave. These phrases are common ways of giving
    /// advice, not the whole rule; see "Public-facing language" in AGENTS.md.
    /// </summary>
    [Fact]
    public void Help_InformsRatherThanInstructs()
    {
        var advice = new Regex(
            @"[^.]*\b(keep\b[^.]{0,40}\bout of|(don't|do not|never) (share|paste|post|log)|make sure|be sure to|"
                + @"be careful|ask (the user|for approval|before)|get approval|you should|agents? should)\b[^.]*\.?",
            RegexOptions.IgnoreCase);
        var root = Program.BuildRootCommand();
        var found = All(root).Prepend(root)
            .SelectMany(command =>
            {
                using var writer = new StringWriter();
                CommandHelpWriter.Write(writer, root, command, CliIdentity.CommandName);
                var text = Regex.Replace(writer.ToString(), @"\s+", " ");
                var path = string.Join(' ', CommandPath.Resolve(root, command));
                return advice.Matches(text).Select(match => $"xbox {path}: {match.Value.Trim()}");
            })
            .ToArray();

        Assert.True(found.Length == 0, string.Join(Environment.NewLine, found));

        static IEnumerable<Command> All(Command command) =>
            command.Subcommands.Where(subcommand => !subcommand.Hidden)
                .SelectMany(subcommand => All(subcommand).Prepend(subcommand));
    }

    [Fact]
    public async Task LeafHelp_SectionsAppearInTheDocumentedOrder()
    {
        var result = await InvokeAsync(
            ["playfab", "economy", "inventory", "operation", "execute", "--help"]);

        string[] expectedOrder =
        [
            "DESCRIPTION", "USAGE", "OPTIONS", "INHERITED FLAGS", "EXAMPLES", "OUTPUT", "LEARN MORE",
        ];

        var lines = result.Stdout.Split(Environment.NewLine);
        var positions = expectedOrder
            .Select(section => Array.FindIndex(
                lines,
                line => string.Equals(line, section, StringComparison.Ordinal)))
            .ToArray();

        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.OrderBy(position => position), positions);
    }

    /// <summary>
    /// Exit codes are listed after OUTPUT, one per row, and examples with a caption show it as a
    /// comment above the command. Asserted against a synthetic command so a real command's codes
    /// can change without breaking it.
    /// </summary>
    [Fact]
    public void LeafHelp_ListsExitCodesAfterOutputAndCaptionsExamples()
    {
        var rootCommand = new RootCommand("Test root");
        var command = new Command("probe", "Probe something");
        command.WithMetadata(new CommandMetadata(
            Details: "Changes nothing.",
            Output: "The probe's result.",
            Examples:
            [
                new("Probe once", "xbox probe"),
                new("Probe twice", "xbox probe --twice"),
            ],
            ExitCodes: [new(0, "Probed."), new(3, "Sent, but the outcome is unknown.")]));
        rootCommand.Subcommands.Add(command);
        using var writer = new StringWriter();

        CommandHelpWriter.Write(writer, rootCommand, command, CliIdentity.CommandName);

        var help = writer.ToString();
        var nl = Environment.NewLine;
        Assert.Contains($"DESCRIPTION{nl}  Probe something{nl}{nl}  Changes nothing.{nl}", help, StringComparison.Ordinal);
        Assert.Contains($"  # Probe once{nl}  $ xbox probe{nl}{nl}  # Probe twice{nl}  $ xbox probe --twice{nl}", help, StringComparison.Ordinal);
        Assert.Contains($"EXIT CODES{nl}  0  Probed.{nl}  3  Sent, but the outcome is unknown.{nl}", help, StringComparison.Ordinal);
        Assert.True(
            help.IndexOf("OUTPUT", StringComparison.Ordinal) < help.IndexOf("EXIT CODES", StringComparison.Ordinal)
            && help.IndexOf("EXIT CODES", StringComparison.Ordinal) < help.IndexOf("LEARN MORE", StringComparison.Ordinal));
    }

    [Fact]
    public void ConfigureHelp_DoesNotTreatHiddenOnlySubcommandsAsAVisibleGroup()
    {
        var rootCommand = new RootCommand("Test root");
        var command = new Command("container", "A command whose only child is hidden");
        command.Subcommands.Add(new Command("internal") { Hidden = true });
        rootCommand.Subcommands.Add(command);

        CommandLineExperience.ConfigureHelp(rootCommand, CliIdentity.CommandName);

        Assert.Null(command.Action);

        using var writer = new StringWriter();
        CommandHelpWriter.Write(
            writer,
            rootCommand,
            command,
            CliIdentity.CommandName);
        Assert.DoesNotContain("AVAILABLE COMMANDS", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_ShowsPlayFabOptionsOnlyInsideThePlayFabSubtree()
    {
        var root = await InvokeAsync([]);
        var playFabGroup = await InvokeAsync(["help", "playfab"]);
        var playFabScoped = await InvokeAsync(["playfab", "title-data", "get", "--help"]);
        var outsidePlayFab = await InvokeAsync(["auth", "status", "--help"]);

        Assert.DoesNotContain("--data-only", root.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--confirm", root.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--data-only", playFabGroup.Stdout, StringComparison.Ordinal);
        Assert.Contains("--data-only", playFabScoped.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--data-only", outsidePlayFab.Stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// An inherited option is listed only where it does something: the title for commands that
    /// call PlayFab for a title, the sign-in overrides for commands that sign in, and
    /// <c>--profile</c> for commands that use saved context. A group lists none of them.
    /// </summary>
    [Theory]
    [InlineData("xbl config list", "--client-id --profile", "--playfab-title-id")]
    [InlineData("xbl", "", "--output --client-id --profile --playfab-title-id")]
    [InlineData("playfab title-data get", "--client-id --profile --playfab-title-id", "")]
    [InlineData("playfab service-principal list", "--client-id", "--playfab-title-id --profile")]
    [InlineData("auth status", "--client-id --tenant-id --scopes", "--playfab-title-id --profile")]
    [InlineData("info", "", "--output --client-id --tenant-id --scopes --playfab-title-id --profile")]
    [InlineData("context get", "--profile", "--playfab-title-id")]
    public async Task Help_ListsInheritedOptionsOnlyWhereTheyApply(string path, string shown, string hidden)
    {
        var help = await InvokeAsync([.. path.Split(' '), "--help"]);

        Assert.Equal(0, help.ExitCode);
        foreach (var option in shown.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.Contains(option + " ", help.Stdout, StringComparison.Ordinal);
        }

        foreach (var option in hidden.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.DoesNotContain(option + " ", help.Stdout, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// An option a command doesn't use isn't attached to it, so the parser rejects it, and the
    /// error names the command it doesn't apply to.
    /// </summary>
    [Theory]
    [InlineData("xbl config list --playfab-title-id ABC123", "--playfab-title-id", "xbl config list")]
    [InlineData("auth status --playfab-title-id ABC123", "--playfab-title-id", "auth status")]
    [InlineData("info --client-id 00000000-0000-0000-0000-000000000000", "--client-id", "info")]
    [InlineData("auth status --profile test", "--profile", "auth status")]
    [InlineData("playfab service-principal list --playfab-title-id ABC123", "--playfab-title-id", "playfab service-principal list")]
    public async Task InapplicableOption_IsRejectedWithTheCommandItDoesntApplyTo(string command, string option, string path)
    {
        var result = await InvokeAsync(command.Split(' '));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains($"Unrecognized command or argument '{option}'.", result.Stderr, StringComparison.Ordinal);
        Assert.Contains(
            $"{option} doesn't apply to '{CliIdentity.CommandName} {path}'.",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionBeforeItsCommand_SaysToPutItAfter()
    {
        var result = await InvokeAsync(["--playfab-title-id", "ABC123", "playfab", "title-data", "get"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            $"Put --playfab-title-id after '{CliIdentity.CommandName} playfab title-data get'.",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("playfab title-data get --playfab-title-id ABC123")]
    [InlineData("playfab api /Admin/GetTitleData --playfab-title-id ABC123 --profile test")]
    [InlineData("playfab api /Studio/ListServicePrincipals --playfab-title-id ABC123")]
    [InlineData("context set seller-id 1234567 --profile test")]
    [InlineData("auth login --client-id 00000000-0000-0000-0000-000000000000 --tenant-id common --scopes x")]
    [InlineData("pc sandbox set XDKS.1 --client-id 00000000-0000-0000-0000-000000000000")]
    [InlineData("xbl config list --client-id 00000000-0000-0000-0000-000000000000 --profile test")]
    public void ApplicableOptions_ParseAfterTheCommand(string command)
    {
        var parseResult = Program.BuildRootCommand().Parse(command.Split(' '), Program.NoResponseFileConfig);

        Assert.Empty(parseResult.Errors);
    }

    [Fact]
    public void EveryVisibleRootCommand_IsDeliberatelyCategorized()
    {
        var rootCommand = Program.BuildRootCommand();

        var uncategorized = rootCommand.Subcommands
            .Where(command => !command.Hidden)
            .Where(command =>
                CommandMetadataRegistry.GetMetadata(command).Category == HelpCategory.None)
            .Select(command => command.Name)
            .ToArray();

        Assert.Empty(uncategorized);
    }

    [Fact]
    public async Task RootHelp_ListsHelpAsASupportCommand()
    {
        var result = await InvokeAsync([]);

        var supportIndex = result.Stdout.IndexOf("SUPPORT COMMANDS", StringComparison.Ordinal);
        var helpIndex = result.Stdout.IndexOf("  help:", StringComparison.Ordinal);

        Assert.NotEqual(-1, supportIndex);
        Assert.NotEqual(-1, helpIndex);
        Assert.True(helpIndex > supportIndex);
        Assert.DoesNotContain("ADDITIONAL COMMANDS", result.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("playtest get", "Required argument missing for command: 'get'.", "xbox playtest get <playtest> [flags]")]
    [InlineData("completion nope", "Argument 'nope' not recognized.", "xbox completion <shell> [flags]")]
    public async Task UsageError_WritesTheErrorAndUsageOnlyToStderr(string command, string error, string usage)
    {
        var result = await InvokeAsync(command.Split(' '));
        var path = string.Join(' ', command.Split(' ').TakeWhile(segment => segment != "nope"));

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.StartsWith(error, result.Stderr, StringComparison.Ordinal);
        Assert.Contains($"{Environment.NewLine}Usage:  {usage}{Environment.NewLine}", result.Stderr, StringComparison.Ordinal);
        Assert.EndsWith($"Run 'xbox help {path}' for more.{Environment.NewLine}", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("DESCRIPTION", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsageError_SuggestsTheOptionAMistypedOneWasProbablyMeantToBe()
    {
        var result = await InvokeAsync(["playtest", "list", "--stor-id", "9N0000000000"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Contains("Did you mean --store-id?", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("playtest list --help")]
    [InlineData("help playtest list")]
    [InlineData("playtest")]
    [InlineData("")]
    public async Task RequestedHelp_GoesToStdoutEvenWhenRequiredInputIsMissing(string command)
    {
        var result = await InvokeAsync(command.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("USAGE", result.Stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public async Task HelpCommand_WithAnUnknownPath_WritesContextualErrorToStderr()
    {
        var result = await InvokeAsync(["help", "playfab", "dsadsa"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.StartsWith(
            $"unknown command \"dsadsa\" for \"{CliIdentity.CommandName} playfab\"",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.Contains(
            $"Usage:  {CliIdentity.CommandName} playfab <command> [flags]",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DeepHelp_NarrowWidthUsesStackedRows()
    {
        var rootCommand = Program.BuildRootCommand();
        var target = ResolveCommand(rootCommand, "playfab", "economy", "inventory", "list");
        using var writer = new StringWriter();

        CommandHelpWriter.Write(writer, rootCommand, target, CliIdentity.CommandName, width: 40);

        var output = writer.ToString();
        Assert.Contains($"  --entity-id <entity-id>{Environment.NewLine}    ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void DeepHelp_EmitsNoAnsiWhenColorIsDisabled()
    {
        var rootCommand = Program.BuildRootCommand();
        var target = ResolveCommand(rootCommand, "playfab", "file", "list");
        using var writer = new StringWriter();

        CommandHelpWriter.Write(writer, rootCommand, target, CliIdentity.CommandName, useAnsi: false);

        Assert.DoesNotContain("\u001b[", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void DeepHelp_BoldsSectionHeadingsWhenAnsiIsEnabled()
    {
        var rootCommand = Program.BuildRootCommand();
        var target = ResolveCommand(rootCommand, "playfab", "file", "list");
        using var writer = new StringWriter();

        CommandHelpWriter.Write(writer, rootCommand, target, CliIdentity.CommandName, useAnsi: true);

        Assert.Contains("\u001b[1mUSAGE\u001b[0m", writer.ToString(), StringComparison.Ordinal);
    }

    private static Command ResolveCommand(RootCommand rootCommand, params string[] segments)
    {
        Assert.True(
            CommandPath.TryResolve(rootCommand, segments, out var command, out _, out _),
            $"Could not resolve '{string.Join(' ', segments)}'.");
        return command;
    }

    private static async Task<CapturedInvocation> InvokeAsync(string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);

        try
        {
            var exitCode = await Program.Main(args);
            return new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static string NormalizeNewLines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string NormalizeWhitespace(string value) =>
        string.Join(
            ' ',
            value.Split(
                [' ', '\r', '\n', '\t'],
                StringSplitOptions.RemoveEmptyEntries));

    private sealed record CapturedInvocation(int ExitCode, string Stdout, string Stderr);
}
