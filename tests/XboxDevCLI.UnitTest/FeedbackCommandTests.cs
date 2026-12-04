// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class FeedbackCommandTests
{
    private const string EnvironmentSummary =
        "XBOX CLI: 1.2.3-preview\nOS: Test OS & edition + unicode \u00e9\nOS architecture: Arm64\nProcess architecture: X64\nRuntime: .NET 10.0.1";

    [Theory]
    [InlineData("feedback", "y")]
    [InlineData("feedback", " YES ")]
    [InlineData("report-issue", "Y")]
    public async Task Consent_OpensOnlyTheEncodedDraftAndDisplaysEnvironmentFirst(string command, string answer)
    {
        ProcessStartInfo? opened = null;
        var environmentCollected = false;
        var dependencies = Feedback(
            () => true,
            () =>
            {
                Assert.True(environmentCollected);
                Assert.Null(opened);
                return answer;
            },
            startInfo => opened = startInfo,
            () =>
            {
                environmentCollected = true;
                return EnvironmentSummary;
            });

        var result = await InvokeAsync([command], dependencies);

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(opened);
        Assert.True(opened.UseShellExecute);
        Assert.Empty(opened.Arguments);
        Assert.Empty(opened.ArgumentList);
        var url = new Uri(opened.FileName);
        Assert.Equal(ProjectLinks.NewIssue, url.GetLeftPart(UriPartial.Path));
        Assert.Equal(EnvironmentSummary, ReadQuery(url)["environment"]);
        Assert.Contains(opened.FileName, result.Stdout);
        Assert.Contains("If it does not open", result.Stderr);
        Assert.DoesNotContain("GitHub issues are public", result.Stdout);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("n")]
    [InlineData("NO")]
    [InlineData("q")]
    public async Task DecliningOrEndOfInput_DoesNotOpenBrowser(string? answer)
    {
        var result = await InvokeAsync(["feedback"], Feedback(
            () => true,
            () => answer,
            _ => Assert.Fail("A declined prompt must not open a browser."),
            () => EnvironmentSummary));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("No browser was opened", result.Stderr);
        Assert.DoesNotContain(ProjectLinks.NewIssue, result.Stdout);
    }

    [Fact]
    public async Task InvalidAnswer_ExplainsExpectedInputAndPromptsAgain()
    {
        var answers = new Queue<string?>(["maybe", "yes"]);
        var browserCalls = 0;
        var result = await InvokeAsync(["feedback"], Feedback(
            () => true,
            () => answers.Dequeue(),
            _ => browserCalls++,
            () => EnvironmentSummary));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(answers);
        Assert.Equal(1, browserCalls);
        Assert.Contains("Enter Y to open the draft, or N to cancel.", result.Stderr);
    }

    [Fact]
    public async Task Question_FollowsTheNoteWithoutABlankLine()
    {
        var answers = new Queue<string?>(["maybe", "n"]);
        var result = await InvokeAsync(["feedback"], Feedback(
            () => true,
            () => answers.Dequeue(),
            _ => Assert.Fail("A declined prompt must not open a browser."),
            () => EnvironmentSummary));

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain(Environment.NewLine + Environment.NewLine, result.Stderr);
        Assert.Contains(
            "No issue is submitted automatically." + Environment.NewLine + "? Confirm",
            result.Stderr);
    }

    [Theory]
    [InlineData("feedback")]
    [InlineData("report-issue")]
    public async Task NoBrowser_PrintsDraftWithoutConsultingTerminalOrOpeningBrowser(string command)
    {
        var result = await InvokeAsync([command, "--no-browser"], Feedback(
            () => throw new InvalidOperationException("Must not require a terminal."),
            () => throw new InvalidOperationException("Must not read input."),
            _ => Assert.Fail("Must not launch a browser."),
            () => EnvironmentSummary));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $"""
              XBOX CLI              1.2.3-preview
              OS                    Test OS & edition + unicode é
              OS architecture       Arm64
              Process architecture  X64
              Runtime               .NET 10.0.1
            {FeedbackCommandFactory.BuildIssueUrl(EnvironmentSummary)}

            """.ReplaceLineEndings(),
            result.Stdout);
        Assert.DoesNotContain("[y/N]", result.Stderr);
        Assert.Contains("No issue is submitted automatically", result.Stderr);
    }

    [Fact]
    public async Task NoTerminal_FailsWithGuidanceBeforeReadingEnvironmentOrInput()
    {
        var result = await InvokeAsync(["feedback"], Feedback(
            () => false,
            () => throw new InvalidOperationException("Must not read input."),
            _ => Assert.Fail("Must not launch a browser."),
            () => throw new InvalidOperationException("Must not collect environment.")));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("xbox feedback --no-browser", result.Stderr);
    }

    [Theory]
    [InlineData("missing-handler")]
    [InlineData("invalid-operation")]
    [InlineData("io")]
    [InlineData("permission")]
    [InlineData("unsupported")]
    public async Task BrowserLaunchFailure_WarnsAndLeavesUsableDraftUrl(string failure)
    {
        var result = await InvokeAsync(["feedback"], Feedback(
            () => true,
            () => "y",
            _ => throw (failure switch
            {
                "missing-handler" => new Win32Exception("No browser installed."),
                "invalid-operation" => new InvalidOperationException("No URL handler."),
                "io" => new IOException("Browser unavailable."),
                "permission" => new UnauthorizedAccessException("Opening URLs is blocked."),
                _ => new NotSupportedException("No shell support."),
            }),
            () => EnvironmentSummary));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(FeedbackCommandFactory.BuildIssueUrl(EnvironmentSummary), result.Stdout);
        Assert.Contains("Could not open a browser", result.Stderr);
        Assert.Contains("Copy the URL above", result.Stderr);
        Assert.DoesNotContain("Requested", result.Stderr);
    }

    [Fact]
    public async Task CancellationWhilePrompting_ExitsQuietlyWithoutOpeningBrowser()
    {
        using var cancellation = new CancellationTokenSource();
        var result = await InvokeAsync(["feedback"], Feedback(
            () => true,
            () =>
            {
                cancellation.Cancel();
                return "y";
            },
            _ => Assert.Fail("Cancellation must not open a browser."),
            () => EnvironmentSummary), cancellation.Token);

        Assert.Equal(130, result.ExitCode);
        Assert.DoesNotContain(ProjectLinks.NewIssue, result.Stdout);
        Assert.EndsWith("[y/N] " + Environment.NewLine, result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("cancel", result.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InputFailure_IsReportedWithoutOpeningBrowser()
    {
        var result = await InvokeAsync(["feedback"], Feedback(
            () => true,
            () => throw new IOException("Input stream closed."),
            _ => Assert.Fail("Failed input must not open a browser."),
            () => EnvironmentSummary));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Feedback failed: Input stream closed.", result.Stderr);
        Assert.DoesNotContain(ProjectLinks.NewIssue, result.Stdout);
    }

    [Fact]
    public async Task TableOutput_IsRejectedBeforeCollectingEnvironment()
    {
        var result = await InvokeAsync(["feedback", "--no-browser", "--output", "table"], Feedback(
            () => throw new InvalidOperationException("Must not consult terminal."),
            () => throw new InvalidOperationException("Must not read input."),
            _ => Assert.Fail("Must not launch a browser."),
            () => throw new InvalidOperationException("Must not collect environment.")));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.StartsWith("✗ Error       Output format 'table' is not available for this command", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void RootRegistration_HasOneCanonicalCommandAndAHiddenAlias()
    {
        var root = Program.BuildRootCommand();
        var canonical = root.Parse(["feedback"], Program.NoResponseFileConfig);
        var alias = root.Parse(["report-issue"], Program.NoResponseFileConfig);
        using var help = new StringWriter();
        CommandHelpWriter.WriteRoot(help, root, CliIdentity.CommandName);

        Assert.Empty(canonical.Errors);
        Assert.Empty(alias.Errors);
        Assert.Same(canonical.CommandResult.Command, alias.CommandResult.Command);
        Assert.Equal("feedback", alias.CommandResult.Command.Name);
        Assert.Contains("feedback:", help.ToString());
        Assert.DoesNotContain("report-issue", help.ToString());
        Assert.DoesNotContain(root.Subcommands, command => command.Name == "report-issue");
    }

    [Theory]
    [InlineData("feedback", "--help")]
    [InlineData("report-issue", "--help")]
    [InlineData("help", "feedback")]
    [InlineData("help", "report-issue")]
    public async Task Help_DocumentsPrivacyAndNoninteractiveAlternativeWithoutSideEffects(string first, string second)
    {
        var dependencies = Feedback(
            () => throw new InvalidOperationException("Help must not consult terminal."),
            () => throw new InvalidOperationException("Help must not read input."),
            _ => Assert.Fail("Help must not launch a browser."),
            () => throw new InvalidOperationException("Help must not collect environment."));
        var result = await InvokeAsync([first, second], dependencies);
        var canonical = await InvokeAsync(["feedback", "--help"], dependencies);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Equal(canonical.Stdout, result.Stdout);
        Assert.Contains("xbox feedback", result.Stdout);
        Assert.Contains("--no-browser", result.Stdout);
        Assert.Contains("never submits an issue", result.Stdout);
        Assert.DoesNotContain("report-issue", result.Stdout);
    }

    [Fact]
    public void DraftUrl_PrefillsAnExistingGitHubFormFieldAndDoesNotInjectQueryParameters()
    {
        var url = new Uri(FeedbackCommandFactory.BuildIssueUrl(EnvironmentSummary + "\n&title=not-a-title#fragment"));
        var query = ReadQuery(url);
        var template = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "IssueTemplates", query["template"]));

        Assert.Equal(2, query.Count);
        Assert.Empty(url.Fragment);
        Assert.Equal(EnvironmentSummary + "\n&title=not-a-title#fragment", query["environment"]);
        Assert.Contains("    id: environment\n", template.ReplaceLineEndings("\n"));
        Assert.Contains("      label: Environment Summary", template);

        // The form has to live in the repository that receives its issues. A go.xbox link's
        // target is set outside the code, so only a direct GitHub link can be checked here.
        var newIssue = new Uri(ProjectLinks.NewIssue);
        if (newIssue.Host == "github.com")
        {
            var issues = newIssue.GetLeftPart(UriPartial.Path)[..^"/new".Length];
            Assert.Contains(issues, template);
        }
    }

    [Fact]
    public void EnvironmentSummary_IsRestrictedToVersionAndRuntimeMetadata()
    {
        var summary = FeedbackCommandFactory.GetEnvironmentSummary();

        Assert.Equal(
            $"XBOX CLI: {CliIdentity.Version}\n"
            + $"OS: {RuntimeInformation.OSDescription}\n"
            + $"OS architecture: {RuntimeInformation.OSArchitecture}\n"
            + $"Process architecture: {RuntimeInformation.ProcessArchitecture}\n"
            + $"Runtime: {RuntimeInformation.FrameworkDescription}",
            summary);
    }

    private static Dictionary<string, string> ReadQuery(Uri url) =>
        url.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
            .ToDictionary(part => Uri.UnescapeDataString(part[0]), part => Uri.UnescapeDataString(part[1]));

    private static FeedbackDependencies Feedback(
        Func<bool> isTerminal,
        Func<string?> readLine,
        Action<ProcessStartInfo> openBrowser,
        Func<string> getEnvironmentSummary) =>
        new(
            new TerminalPrompt(isTerminal, readLine, (_, _) => throw new InvalidOperationException("Unexpected secret prompt.")),
            openBrowser,
            getEnvironmentSummary);

    private static async Task<CapturedInvocation> InvokeAsync(
        string[] arguments,
        FeedbackDependencies dependencies,
        CancellationToken cancellationToken = default)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));
        try
        {
            var root = new RootCommand();
            root.Options.Add(Program.OutputOption);
            root.Subcommands.Add(FeedbackCommandFactory.Create(dependencies));
            CommandLineExperience.ConfigureHelp(root, CliIdentity.CommandName);
            CommandErrorBoundary.Install(root);
            var exitCode = await root.Parse(arguments, Program.NoResponseFileConfig)
                .InvokeAsync(cancellationToken: cancellationToken);
            return new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record CapturedInvocation(int ExitCode, string Stdout, string Stderr);
}
