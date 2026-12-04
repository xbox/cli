// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal sealed record FeedbackDependencies(
    TerminalPrompt Prompt,
    Action<ProcessStartInfo> OpenBrowser,
    Func<string> GetEnvironmentSummary)
{
    internal static FeedbackDependencies Default { get; } = new(
        TerminalPrompt.Default,
        startInfo =>
        {
            using var process = Process.Start(startInfo);
        },
        FeedbackCommandFactory.GetEnvironmentSummary);
}

internal static class FeedbackCommandFactory
{
    internal const string BugReportTemplate = "bug_report.yml";
    internal const string EnvironmentField = "environment";

    internal static Command Create(FeedbackDependencies? dependencies = null)
    {
        dependencies ??= FeedbackDependencies.Default;
        var command = new Command("feedback", "Draft a bug report for the CLI, with your environment filled in");
        // Command aliases parse normally but are not listed by our Help renderer.
        command.Aliases.Add("report-issue");
        var noBrowser = new Option<bool>("--no-browser")
        {
            Description = "Print the summary and the draft's URL, without asking or opening a browser.",
        };
        command.Options.Add(noBrowser);
        command.WithMetadata(new CommandMetadata(
            Category: HelpCategory.Support,
            Safety: CommandSafety.ReadOnly,
            Details:
                "Asks before it opens the draft in your browser, and never submits an issue. Issues on GitHub " +
                "are public.",
            Output: "A summary of the CLI, OS, and .NET versions, then the draft's URL on its own line.",
            WritesText: true,
            Examples:
            [
                new("Draft a bug report in your browser", "xbox feedback"),
                new("Print the draft's URL instead of opening it", "xbox feedback --no-browser"),
            ],
            LearnMore: [ProjectLinks.NewIssue],
            Terminal: TerminalView.Rendered));
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            if (OutputOptions.From(parseResult).IsTable)
            {
                ErrorWriter.WriteMessage(Program.TableUnavailableMessage, Console.Error);
                return 1;
            }

            var printOnly = parseResult.GetValue(noBrowser);
            var prompt = dependencies.Prompt;
            if (!printOnly && !prompt.IsInteractive)
            {
                ErrorWriter.WriteMessage(
                    "Feedback asks before it opens a browser, so it needs an interactive terminal and can't run with --no-input. "
                        + "Run 'xbox feedback --no-browser' to print the issue URL without opening a browser.",
                    Console.Error);
                return 1;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var environment = dependencies.GetEnvironmentSummary();
                var rows = EnvironmentRows(environment).ToList();
                var layout = GridLayout.Steps with
                {
                    // Wide enough for every label with two cells after it, so the rows line up.
                    LabelWidth = rows.Select(row => row.Label.ToPlainText().Length + 1).Append(GridLayout.Steps.LabelWidth).Max(),
                };
                ResultWriter.WriteTerminal(new StatusGrid(rows, layout).ToRenderable(ResultWriter.Unicode(Console.Out)), Console.Out);

                var log = StepLog.Start(layout);
                log.Write(StatusRow.Warning("Privacy", "GitHub issues are public"));
                log.Note("Review the environment information, and remove sensitive data from anything you add. "
                    + "No issue is submitted automatically.");

                if (!printOnly)
                {
                    while (true)
                    {
                        var answer = (await prompt.AskAsync(
                            log, "Open a browser to draft a bug report?", "[y/N]", cancellationToken))?.Trim();
                        if (string.IsNullOrEmpty(answer)
                            || answer.Equals("n", StringComparison.OrdinalIgnoreCase)
                            || answer.Equals("no", StringComparison.OrdinalIgnoreCase)
                            || answer.Equals("q", StringComparison.OrdinalIgnoreCase))
                        {
                            log.Write(StatusRow.Info("Confirm", "Canceled", "No browser was opened"));
                            return 0;
                        }
                        if (answer.Equals("y", StringComparison.OrdinalIgnoreCase)
                            || answer.Equals("yes", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                        log.Note("Enter Y to open the draft, or N to cancel.");
                    }
                }

                // The URL is long, so it's written whole on its own line, where wrapping can't break it.
                var url = BuildIssueUrl(environment);
                Console.Out.WriteLine(url);
                if (!printOnly)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        // Use the OS URL handler, including open/xdg-open on macOS/Linux.
                        dependencies.OpenBrowser(new ProcessStartInfo(url) { UseShellExecute = true });
                        log.Write(StatusRow.Info(
                            "Browser",
                            "Requested",
                            "If it does not open, copy the URL above into your browser."));
                    }
                    catch (Exception exception) when (
                        exception is Win32Exception or InvalidOperationException or IOException
                            or UnauthorizedAccessException or NotSupportedException)
                    {
                        log.Write(StatusRow.Warning("Browser", "Could not open a browser", exception.Message));
                        log.Note("Copy the URL above into your browser.");
                    }
                }
                return 0;
            }
            catch (IOException exception)
            {
                ErrorWriter.WriteMessage($"Feedback failed: {exception.Message}", Console.Error);
                return 1;
            }
        });
        return command.Requires(CommandRequirement.None);
    }

    /// <summary>The environment summary's <c>Name: value</c> lines, as rows.</summary>
    private static IEnumerable<StatusRow> EnvironmentRows(string environmentSummary) =>
        environmentSummary.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(": ", 2) is [var name, var value]
                ? StatusRow.Field(name, value)
                : StatusRow.Field(string.Empty, line));

    internal static string BuildIssueUrl(string environmentSummary) =>
        $"{ProjectLinks.NewIssue}?template={BugReportTemplate}&{EnvironmentField}={Uri.EscapeDataString(environmentSummary)}";

    internal static string GetEnvironmentSummary() =>
        $"XBOX CLI: {CliIdentity.Version}\n"
        + $"OS: {RuntimeInformation.OSDescription}\n"
        + $"OS architecture: {RuntimeInformation.OSArchitecture}\n"
        + $"Process architecture: {RuntimeInformation.ProcessArchitecture}\n"
        + $"Runtime: {RuntimeInformation.FrameworkDescription}";
}
