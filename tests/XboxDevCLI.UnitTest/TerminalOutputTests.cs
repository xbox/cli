// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using System.Text.RegularExpressions;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// The terminal format's framework: every command declares a view, the theme and glyphs are
/// complete, and the components lay out the same rows whether or not the stream is a terminal.
/// </summary>
[Collection("ConsoleRedirect")]
public partial class TerminalOutputTests
{
    private static readonly TerminalCapabilities Plain = new(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100);
    private static readonly TerminalCapabilities Colored = Plain with { Color = true };
    private static readonly TerminalCapabilities Piped = TerminalCapabilities.Redirected;

    private static IEnumerable<(string Path, Command Command)> Leaves(Command command, string prefix = "")
    {
        var path = string.IsNullOrEmpty(prefix) ? command.Name : $"{prefix} {command.Name}";
        if (command.Subcommands.Count == 0)
        {
            yield return (path, command);
        }

        foreach (var child in command.Subcommands)
        {
            foreach (var leaf in Leaves(child, path))
            {
                yield return leaf;
            }
        }
    }

    [Fact]
    public void EveryCommandDeclaresATerminalView()
    {
        var missing = Leaves(Program.BuildRootCommand())
            .Where(leaf => CommandMetadataRegistry.GetMetadata(leaf.Command).Terminal is null)
            .Select(leaf => leaf.Path)
            .ToList();

        Assert.True(missing.Count == 0, $"Commands without a terminal view:{Environment.NewLine}{string.Join(Environment.NewLine, missing)}");
    }

    // A change that succeeded is headed by ● and the state it ended in, a download's result by ↓, and
    // an upload's by ↑; ✓ is for steps.
    [Fact]
    public void EveryChangeThatSucceededIsHeadedByItsOutcome()
    {
        var headed = ChangeResults()
            .Where(result => result.Lines[0][0] != Head(result.Lines[0]))
            .Select(result => $"{result.Path}: {result.Lines[0]}")
            .ToList();

        Assert.True(headed.Count == 0, $"Change results not headed by their outcome's glyph:{Environment.NewLine}{string.Join(Environment.NewLine, headed)}");
        Assert.Empty(Succeeded.Keys.Except(ChangeResults().Select(result => result.Path[(result.Path.IndexOf(' ') + 1)..])));
    }

    private static char Head(string row) => row[2..] switch
    {
        var state when state.StartsWith("Downloaded ", StringComparison.Ordinal) => '↓',
        var state when state.StartsWith("Uploaded ", StringComparison.Ordinal) => '↑',
        _ => '●',
    };

    // The responses of changes that finished and succeeded, for the views that read how their change
    // ended, which render a failure or a change still running for an empty response. Every other view
    // is checked with an empty response.
    private static readonly Dictionary<string, string> Succeeded = new(StringComparer.Ordinal)
    {
        ["xbl binding create"] = """{"primaryTitleId":"1234ABCD"}""",
        ["game create"] = """{"status":"completed","result":"succeeded"}""",
        ["game job get"] = """{"status":"completed","result":"succeeded"}""",
        ["test-account batch create"] = """{"state":"succeeded"}""",
        ["test-account batch update"] = """{"state":"updated"}""",
        ["test-account batch delete"] = """{"state":"deleted"}""",
        ["test-account job get"] = """{"state":"succeeded"}""",
        ["test-account job wait"] = """{"state":"succeeded"}""",
    };

    /// <summary>Every result declared with <see cref="TerminalView.Outcome"/>, rendered as a change that succeeded.</summary>
    private static IEnumerable<(string Path, string[] Lines)> ChangeResults()
    {
        var outcome = TerminalView.Outcome(_ => StatusRow.Info("Label", "Value")).GetType();
        var wide = Plain with { Width = 300 };
        return Leaves(Program.BuildRootCommand())
            .Select(leaf => (leaf.Path, View: CommandMetadataRegistry.GetMetadata(leaf.Command).Terminal))
            .Where(leaf => leaf.View?.GetType() == outcome)
            .Select(leaf =>
            {
                using var document = JsonDocument.Parse(Succeeded.GetValueOrDefault(leaf.Path[(leaf.Path.IndexOf(' ') + 1)..], "{}"));
                var context = new TerminalContext(document.RootElement);
                return (leaf.Path, Render(wide, stream => stream.Render(leaf.View!.Render(context, stream.Unicode)))
                    .ReplaceLineEndings("\n")
                    .Split('\n'));
            })
            .ToList();
    }

    // config download and a validate-only config save write their own results, headed by ↓ and ●. The
    // download's is laid out as steps are, so Configuration, wider than their label column, moves only its
    // own row along.
    [Fact]
    public void ADownloadAndAValidateOnlySave_AreHeadedByTheirOutcome()
    {
        using var stdout = new StringWriter();
        using (TerminalStream.Simulate(Plain))
        {
            ResultWriter.WriteRows(
                Commands.XboxLiveTerminalViews.Downloaded(
                    Commands.XboxLiveScope.Sandbox, "XDKS.1", "draft", 42, 2, "nod-arena", "nod-arena.etag"),
                stdout,
                GridLayout.Steps);
        }

        var validated = Render(Plain, new StatusGrid(Commands.XboxLiveTerminalViews.Saved(
            Commands.XboxLiveScope.Sandbox, "XDKS.1", validateOnly: true, failed: false, committed: false, files: 1, etagFile: null)));

        Assert.Equal(
            Lines(
                "↓ Downloaded  Draft version 42            2 files",
                "  Configuration  XDKS.1",
                "  Folder      nod-arena",
                "  ETag file   nod-arena.etag"),
            stdout.ToString());
        Assert.StartsWith("● Validated | 1 document | Not saved", StepRowText.Flat(validated), StringComparison.Ordinal);
    }

    // A failed unbind says what the game is still bound to; any other status with the game still bound is an
    // unbind that has only started, as after --no-wait.
    [Theory]
    [InlineData("Failed", "✗ Failed      9N0000000000                Still bound to 1234ABCD")]
    [InlineData("Success", "● Started     9N0000000000                Continues on the service")]
    [InlineData("Running", "● Started     9N0000000000                Continues on the service")]
    public void AnUnbindThatLeavesTheGameBound_SaysWhatItsStillBoundTo(string status, string head)
    {
        using var document = JsonDocument.Parse(
            $$"""{"storeId":"9N0000000000","primaryTitleId":"1234ABCD","status":"{{status}}"}""");

        var result = Render(Plain, stream => stream.Render(
            Commands.XboxLiveTerminalViews.Unbound.Render(new TerminalContext(document.RootElement), stream.Unicode)));

        Assert.StartsWith(head, result, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheTerminalFolderUsesSpectreConsole()
    {
        var source = Path.Combine(RepositoryRoot(), "src", "XboxDevCLI");
        var terminal = Path.Combine(source, "Terminal") + Path.DirectorySeparatorChar;
        var offenders = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(terminal, StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && File.ReadAllText(file).Contains("Spectre.Console", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(source, file))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheThemeDefinesEveryStyleName()
    {
        var names = typeof(StyleNames)
            .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.All(names, name => Assert.Contains(name, TerminalTheme.Names));
    }

    [Fact]
    public void AStatusGridAlignsItsColumnsAndLetsARowWithoutADetailRunOn()
    {
        var output = Render(Plain, new StatusGrid(
        [
            StatusRow.Info("Context", "--title-id 1234ABCD", "saved context"),
            StatusRow.Done("Readiness", "Passed", "Embargo date OK").WithElapsed(TimeSpan.FromSeconds(1)),
            StatusRow.Field("Inspect", "https://partner.microsoft.com/dashboard/products/9N0000000000/playtests"),
        ]));

        Assert.Equal(
            Lines(
                "· Context     --title-id 1234ABCD         saved context",
                "✓ Readiness   Passed                      Embargo date OK  [1s]",
                "  Inspect     https://partner.microsoft.com/dashboard/products/9N0000000000/playtests"),
            output);
    }

    [Fact]
    public void ARecordHasNoGlyphColumn()
    {
        var output = Render(Plain, new StatusGrid([StatusRow.Field("Name", "Nod Arena"), StatusRow.Field("Status", "Live")]));

        Assert.Equal(Lines("Name     Nod Arena", "Status   Live"), output);
    }

    [Fact]
    public void ColorChangesOnlyTheStyle_AndAPipeGetsTheSameLayout()
    {
        var grid = new StatusGrid(
        [
            StatusRow.Outcome("Live", "First Look", "Open to audiences"),
            StatusRow.Field("Window", Line.Range("Dec 4", "Dec 18, 2026"), Line.Join([Line.Plain("14 days"), Line.Plain("UTC")])),
        ]);

        var colored = Render(Colored, grid);
        var plain = Render(Plain, grid);

        Assert.Contains("\u001b[", colored, StringComparison.Ordinal);
        Assert.Equal(plain, AnsiCodes().Replace(colored, string.Empty));
        Assert.Equal(plain, Render(Piped, grid));
        Assert.DoesNotContain("\u001b", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutUnicode_GlyphsAndSymbolsFallBackToAscii()
    {
        var output = Render(Plain with { Unicode = false }, new StatusGrid(
        [
            StatusRow.Done("Playtest", "First Look", Line.Join([Line.Plain("Draft"), Line.Plain("2 audiences")])),
            StatusRow.Field("Window", Line.Range("Dec 4", "Dec 18")),
        ]));

        Assert.Equal(Lines("+ Playtest    First Look                  Draft - 2 audiences", "  Window      Dec 4 -> Dec 18"), output);
    }

    [Fact]
    public void TextFromAServiceCantDriveTheTerminal()
    {
        var output = Render(Colored, new StatusGrid([StatusRow.Field("Name", "Nod\u001b[31m Arena\u0007 [bold]x[/]")]));

        Assert.DoesNotContain("\u001b[31m", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", output, StringComparison.Ordinal);
        Assert.Contains("[bold]x[/]", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AListCountsItsRows_AndSaysWhenItHasNone()
    {
        var view = new ListView(
            [new ListColumn("NAME", 12), new ListColumn("STATUS")],
            [["Nod Arena", "Live"], ["A name far too long to show", "Draft"]],
            "game");

        Assert.Equal(
            Lines("NAME          STATUS", "Nod Arena     Live", "A name far…   Draft", string.Empty, "2 games"),
            Render(Plain, view));
        Assert.Equal(Lines("No games found."), Render(Plain, view with { Rows = [] }));
        Assert.Equal(
            Lines("NAME                         STATUS", "Nod Arena                    Live", "A name far too long to show  Draft", string.Empty, "2 games"),
            Render(Piped, view));
    }

    [Fact]
    public async Task OffATerminal_AStepWritesOnlyItsSettledRow()
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Piped);
        var log = new StepLog(TerminalStream.For(stderr));

        var value = await log.RunAsync("Playtest", "Reading playtest", () => Task.FromResult(7), read => StatusRow.Done("Playtest", $"{read}"));
        await log.RunAsync("Publish", "Publishing", () => Task.FromResult(0), _ => null);

        Assert.Equal(7, value);
        Assert.Equal(Lines("✓ Playtest    7"), stderr.ToString());
    }

    [Fact]
    public async Task AStepThatThrows_SettlesAsFailedAndRethrows()
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Piped);
        var log = new StepLog(TerminalStream.For(stderr));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            log.RunAsync<int>("Publish", "Publishing", () => throw new InvalidOperationException("no"), _ => null));

        Assert.Equal(Lines("✗ Publish     Failed"), stderr.ToString());
    }

    [Theory]
    [InlineData(true, "! Publish     Outcome unknown")]
    [InlineData(false, "✗ Publish     Failed")]
    public async Task AStepWhoseOutcomeIsUnknown_SettlesAsUnknownRatherThanFailed(bool unknown, string row)
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Piped);
        var log = new StepLog(TerminalStream.For(stderr));

        await Assert.ThrowsAsync<InvalidOperationException>(() => log.RunAsync<int>(
            "Publish", "Publishing", () => throw new InvalidOperationException("no"), _ => null,
            outcomeUnknown: _ => unknown));

        Assert.Equal(Lines(row), stderr.ToString());
    }

    [Fact]
    public async Task ACanceledStepWhoseOutcomeIsUnknown_SettlesAsUnknown()
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Piped);
        var log = new StepLog(TerminalStream.For(stderr));

        await Assert.ThrowsAsync<OperationCanceledException>(() => log.RunAsync<int>(
            "Publish", "Publishing", () => throw new OperationCanceledException(), _ => null,
            outcomeUnknown: _ => true));

        Assert.Equal(Lines("! Publish     Outcome unknown"), stderr.ToString());
    }

    [Theory]
    [InlineData(true, false, null, true, "✓ Confirm     Publish?                    --confirm")]
    [InlineData(false, false, null, false, "✗ Confirm     Publish?                    Not confirmed")]
    [InlineData(false, true, "y", true, "? Confirm     Publish?                    [y/N] ")]
    [InlineData(false, true, "n", false, "✗ Confirm     Canceled")]
    public async Task ConfirmingAsksOnlyAtATerminal_AndOnlyYesGoesAhead(
        bool confirmed, bool interactive, string? answer, bool expected, string row)
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Piped);
        var log = new StepLog(TerminalStream.For(stderr));
        var asked = false;

        var prompt = new TerminalPrompt(
            () => interactive,
            () =>
            {
                asked = true;
                return answer;
            },
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));

        var result = await log.ConfirmAsync(confirmed, prompt, "Publish?", CancellationToken.None);

        Assert.Equal(expected, result);
        Assert.Equal(answer is not null, asked);
        Assert.Contains(row, stderr.ToString(), StringComparison.Ordinal);

        // A blank line sets the question apart from the steps above it, unless --confirm answered it.
        Assert.Equal(!confirmed, stderr.ToString().StartsWith(Environment.NewLine, StringComparison.Ordinal));
    }

    [Fact]
    public void JsonOutputIsUnchanged()
    {
        const string Response = """{"code":200,"status":"OK","data":{"Name":"Nod Arena"}}""";
        using var stdout = new StringWriter();

        ResultWriter.Write(Response, new OutputOptions("json-compact", DataOnly: true), stdout, TextWriter.Null);

        Assert.Equal("""{"Name":"Nod Arena"}""" + Environment.NewLine, stdout.ToString());
    }

    [Fact]
    public void TheTerminalFormatRendersTheDeclaredView()
    {
        const string Response = """{"code":200,"status":"OK","data":{"Name":"Nod Arena","Tags":["a","b"]}}""";
        using var stdout = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain);
        var view = TerminalView.Record(
            new TerminalField("Name", "Name", Subject: true),
            new TerminalField("Tags", "Tags"),
            new TerminalField("Missing", "Nope"));

        ResultWriter.Write(Response, OutputOptions.TerminalOutput(view), stdout, TextWriter.Null);

        Assert.Equal(Lines("Name      Nod Arena", "Tags      a · b", "Missing   -"), stdout.ToString());
    }

    // A result is set apart from the steps before it, but a change that left no rows writes only its result.
    [Fact]
    public void AResultAfterStepsIsSetApartOnlyFromRowsWritten()
    {
        using var _ = TerminalStream.Simulate(Plain);
        var view = OutputOptions.TerminalOutput(TerminalView.Rendered);
        using var stdout = new StringWriter();
        using var quiet = new StringWriter();
        using var steps = new StringWriter();
        new StepLog(TerminalStream.For(steps)).Write(StatusRow.Done("Game", "Nod Arena"));

        ResultWriter.WriteAfterSteps("{}", view, () => [StatusRow.Done("Published", "XDKS.1")], stdout, quiet);
        ResultWriter.WriteAfterSteps("{}", view, () => [StatusRow.Done("Published", "XDKS.1")], stdout, steps);

        Assert.Empty(quiet.ToString());
        Assert.EndsWith("Nod Arena" + Environment.NewLine + Environment.NewLine, steps.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AChangesResultShowsHowLongItTookInItsFirstRow()
    {
        const string Response = """{"code":200,"status":"OK","data":{"Name":"Nod Arena","Id":"1234ABCD"}}""";
        using var stdout = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain);
        var view = TerminalView.Outcome(
            context => StatusRow.Outcome("Created", TerminalValues.Text(context.Payload, "Name")),
            context => [StatusRow.Field("ID", TerminalValues.Text(context.Payload, "Id"))]);

        ResultWriter.Write(Response, OutputOptions.TerminalOutput(view), stdout, TextWriter.Null, elapsed: TimeSpan.FromSeconds(12));

        var rows = stdout.ToString().Split(Environment.NewLine);
        Assert.Matches(@"^● Created +Nod Arena +\[12s\]$", rows[0]);
        Assert.Matches("^  ID +1234ABCD$", rows[1]);
    }

    [Fact]
    public void AnExpandedListCountsItsItems_NotTheRowsKeptForEmptyRecords()
    {
        const string Response = """{"code":200,"status":"OK","data":{"Roles":[{"RoleId":"admins","Members":[{"Id":"A"}]},{"RoleId":"members","Members":[]}]}}""";
        var table = new TableView("Roles", [new TableColumn("ROLE", "RoleId"), new TableColumn("MEMBER", "Members.Id")]) { Expand = "Members" };
        using var stdout = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain);

        ResultWriter.Write(Response, OutputOptions.TerminalOutput(TerminalView.List(table, "member")), stdout, TextWriter.Null);

        Assert.Equal(Lines("ROLE     MEMBER", "admins   A", "members  -", string.Empty, "1 member"), stdout.ToString());
    }

    [Fact]
    public void AListFromATableView_DimsAMissingValue_ButNotAValueThatIsADash()
    {
        const string Response = """{"code":200,"status":"OK","data":{"Items":[{"Id":"A","Note":"-"},{"Id":"B"}]}}""";
        var table = new TableView("Items", [new TableColumn("ID", "Id"), new TableColumn("NOTE", "Note")]);
        using var stdout = new StringWriter();
        using var _ = TerminalStream.Simulate(Colored);

        ResultWriter.Write(Response, OutputOptions.TerminalOutput(TerminalView.List(table, "item")), stdout, TextWriter.Null);

        var dashes = Regex.Matches(stdout.ToString(), @"(\u001b\[[0-9;]*m)?-");
        Assert.Equal(2, dashes.Count);
        Assert.Equal(1, dashes.Count(dash => dash.Groups[1].Success));
    }

    [Fact]
    public void AListTheResponseLeavesOutFailsAsAnExpectedError()
    {
        using var _ = TerminalStream.Simulate(Plain);
        var view = TerminalView.Collection("Groups", "group", TerminalColumn.Of("NAME", "GroupName"));

        var error = Assert.Throws<InvalidOperationException>(() => ResultWriter.Write(
            """{"code":200,"status":"OK","data":{}}""", OutputOptions.TerminalOutput(view), TextWriter.Null, TextWriter.Null));

        Assert.True(CommandErrorBoundary.IsExpected(error));
    }

    [Fact]
    public void AWrappedNoteLeavesNoTrailingSpace_InColor()
    {
        var grid = new StatusGrid(
            [StatusRow.Field(string.Empty, Line.Styled("This operation requires explicit confirmation. Re-run the command with the --confirm flag to proceed.", StyleNames.GridDetail))],
            GridLayout.Steps);

        var lines = Render(Colored, grid).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.True(lines.Length > 1, string.Join("|\n", lines));
        Assert.All(lines, line => Assert.DoesNotMatch(@" (\u001b\[[0-9;]*m)*$", line));
    }

    [Fact]
    public void AValueTooLongForTheTerminal_IsWrittenWhole_NotBroken()
    {
        var id = "11111111-2222-3333-4444-555555555555";
        var grid = new StatusGrid([StatusRow.Info("Playtest", id, "Draft")], GridLayout.Steps);

        var lines = Render(Plain with { Width = 40 }, grid).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal($"· Playtest    {id}  Draft", Assert.Single(lines));
    }

    [Fact]
    public void AnIdInAValueWithADetail_StaysWholeWhenTheRowWraps()
    {
        var scid = "SCID aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        var grid = new StatusGrid(
            [StatusRow.Info("Target", scid, "seller 1234567 (only authorized seller) · title 1234ABCD")],
            GridLayout.Steps);

        var start = $"· Target      {scid}  ";
        var indent = new string(' ', start.Length);

        Assert.Equal(
            Lines(start + "seller 1234567 (only", indent + "authorized seller) ·", indent + "title 1234ABCD"),
            Render(Plain with { Width = 80 }, grid));
    }

    [Fact]
    public void APlayFabError_KeepsTheWaitAndAResponseThatIsntAPlayFabError()
    {
        using var throttled = new StringWriter();
        using var gateway = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain);

        ErrorWriter.Write(
            new Services.PlayFabApiException(
                429,
                "TooManyRequests",
                """{"code":429,"status":"TooManyRequests","error":"APIClientRequestRateLimitExceeded","errorCode":1199,"errorMessage":"Slow down.","errorDetails":{"Keys":["Too many keys."]},"retryAfterSeconds":30}"""),
            throttled);
        ErrorWriter.Write(new Services.PlayFabApiException(502, "BadGateway", "<html>Bad gateway</html>"), gateway);

        Assert.Matches(@"(?m)^✗ APIClientRequestRateLimitExceeded +Slow down\. +HTTP 429 · code 1199\r?$", throttled.ToString());
        Assert.Matches(@"(?m)^  Keys +Too many keys\.\r?\n  Retry after +30 seconds\r?$", throttled.ToString());
        Assert.Matches(@"(?m)^✗ Error +PlayFab API request failed with HTTP 502 BadGateway +HTTP 502\r?$", gateway.ToString());
        Assert.Matches(@"(?m)^  Response +<html>Bad gateway</html>\r?$", gateway.ToString());
    }

    [Fact]
    public void APlayFabErrorWhoseOutcomeIsUnknown_IsItsErrorJsonOnOneLineForJsonCompact_AndRowsForTheTerminal()
    {
        var error = new Services.PlayFabApiException(
            "/Admin/SetTitleData",
            500,
            "InternalServerError",
            """{"code":500,"status":"InternalServerError","error":"InternalServerError","errorCode":1110,"errorMessage":"Oops."}""",
            bodyFailure: null,
            innerException: null);
        using var json = new StringWriter();
        using var rows = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain);

        using (ErrorWriter.UseFormat("json-compact"))
        {
            ErrorWriter.Write(error, json);
        }

        using (ErrorWriter.UseFormat("terminal"))
        {
            ErrorWriter.Write(error, rows);
        }

        Assert.Equal(
            "{\"code\":500,\"status\":\"InternalServerError\",\"error\":\"InternalServerError\",\"errorCode\":1110,"
                + $"\"errorMessage\":\"Oops.\",\"outcomeUnknown\":\"{error.OutcomeWarning}\"}}{Environment.NewLine}",
            json.ToString());
        Assert.Matches(@"(?m)^✗ InternalServerError +Oops\. +HTTP 500 · code 1110\r?$", rows.ToString());
        Assert.Contains("Outcome", rows.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AWarningWithAWordTooLongForTheTerminal_IsWrittenWhole()
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain with { Width = 30 });

        ErrorWriter.WriteWarning("Check https://nodpublishers.blob.core.windows.net/art/first-look.png first.", stderr);

        Assert.Equal(
            Lines("! Check https://nodpublishers.blob.core.windows.net/art/first-look.png first."),
            stderr.ToString());
    }

    [Fact]
    public void ALabelWiderThanItsColumn_KeepsTwoCellsBeforeItsValue()
    {
        var steps = new StatusGrid([StatusRow.Field("Playtest ID", "1"), StatusRow.Field("ID", "2")], GridLayout.Steps);
        var result = new StatusGrid([StatusRow.Failed("InvalidParams", "Invalid"), StatusRow.Field("Correlation ID", "abc")]);

        Assert.Equal(Lines("  Playtest ID  1", "  ID          2"), Render(Plain, steps));
        Assert.Equal(Lines("✗ InvalidParams   Invalid", "  Correlation ID  abc"), Render(Plain, result));
    }

    [Fact]
    public void ProgressIsDrawnOnlyWhereTheTerminalCanRedrawALine()
    {
        using (TerminalStream.Simulate(Plain with { Live = true }))
        {
            Assert.True(ProgressLine.StderrIsTerminal);
        }

        // TERM=dumb leaves a terminal that can't redraw.
        using (TerminalStream.Simulate(Plain with { Live = false }))
        {
            Assert.False(ProgressLine.StderrIsTerminal);
        }
    }

    [Fact]
    public void ATerminalThatShowsEscapeCodesAsText_KeepsItsLayoutWithoutColorOrAnimation()
    {
        var capabilities = TerminalCapabilities.Detect(isRedirected: false, unicode: true, () => 80, interpretsEscapes: () => false);

        Assert.Equal(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 80), capabilities);
    }

    [Fact]
    public void AProgressLineStaysOneRow_WhenTheTerminalWasWidenedSinceItStarted()
    {
        using var stderr = new StringWriter();
        using var _ = TerminalStream.Simulate(Colored with { Width = 20 });
        var line = new ProgressLine(stderr, enabled: false, () => "Reading every page of the games list", () => 80);

        line.Draw();

        Assert.DoesNotContain('\n', stderr.ToString());
    }

    [Fact]
    public void AnErrorOrWarningHoldingACommand_KeepsTheCommandWhole_AtANarrowWidth()
    {
        var command = $"{CliIdentity.CommandName} playfab api /Admin/DeleteTitle --confirm --playfab-title-id ABC123";
        using var _ = TerminalStream.Simulate(Plain with { Width = 40 });
        using var error = new StringWriter();
        using var warning = new StringWriter();

        ErrorWriter.WriteMessage($"To proceed, run:\n{command}", error);
        ErrorWriter.WriteWarning($"Sandboxes go live on their own publish.\nNext: {command}", warning);

        Assert.Contains("  " + command + Environment.NewLine, error.ToString(), StringComparison.Ordinal);
        Assert.Contains("  Next: " + command + Environment.NewLine, warning.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARowHoldingACommandIsNeverWrapped_SoItCopiesWhole()
    {
        var narrow = Plain with { Width = 40 };
        var command = $"{CliIdentity.CommandName} playtest publish 11111111-2222-3333-4444-555555555555 --title-id 1234ABCD";
        var grid = new StatusGrid(
            [
                StatusRow.Field(string.Empty, Line.Plain("Next: " + command)),
                StatusRow.Field(string.Empty, Line.Plain("A sentence long enough that it has to wrap at forty columns.")),
            ],
            GridLayout.Steps);

        var lines = Render(narrow, grid).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("              Next: " + command, lines[0]);
        Assert.True(lines.Length > 2, string.Join("|\n", lines));
    }

    [Fact]
    public void TheJsonViewWritesWhatJsonOutputWrites_WithoutWrappingLongValues()
    {
        var response = "{\"code\":200,\"status\":\"OK\",\"data\":{\"Value\":\"Caf\u00e9 " + new string('a', 5000) + "\"}}";
        using var terminal = new StringWriter();
        using var json = new StringWriter();
        using var _ = TerminalStream.Simulate(Piped);

        ResultWriter.Write(response, OutputOptions.TerminalOutput(TerminalView.Json), terminal, TextWriter.Null);
        ResultWriter.Write(response, new OutputOptions("json", DataOnly: true), json, TextWriter.Null);

        Assert.Equal(json.ToString(), terminal.ToString());
    }

    [Fact]
    public void AListTooWideForTheTerminalCutsItsCellsButNotItsIds()
    {
        var view = new ListView(
            [new ListColumn("NAME", 30), new ListColumn("ID", 36)],
            [["Nod Arena Stress Test Weekend", "11111111-2222-3333-4444-555555555555"]],
            "playtest");

        var lines = Render(Plain with { Width = 60 }, view).Split(Environment.NewLine);

        Assert.True(lines.Length == 5, string.Join("|\n", lines));
        Assert.All(lines, line => Assert.True(line.Length <= 60, line));
        Assert.Equal("Nod Arena Stress Test…  11111111-2222-3333-4444-555555555555", lines[1]);
    }

    [Fact]
    public void AnIdWiderThanItsColumnsMaximum_StaysWhole_OnATerminalAndPiped()
    {
        var id = "vmss:EastUs:" + new string('a', 52);
        var view = new ListView([new ListColumn("VM ID", 40), new ListColumn("STATE", 16)], [[id, "Running"]], "virtual machine");
        var expected = Lines("VM ID".PadRight(id.Length + 2) + "STATE", $"{id}  Running", string.Empty, "1 virtual machine");

        Assert.Equal(expected, Render(Plain, view));
        Assert.Equal(expected, Render(Piped, view));
    }

    [Fact]
    public void AListWhoseIdsDontFitTheTerminal_WritesEachRowWhole_WithItsHeadingsAligned()
    {
        const string Server = "11111111-2222-3333-4444-555555555555";
        const string Session = "22222222-3333-4444-5555-666666666666";
        var view = new ListView(
            [new ListColumn("SERVER ID", 36), new ListColumn("STATE", 14), new ListColumn("REGION", 20), new ListColumn("SESSION ID", 36)],
            [[Server, "Active", "EastUs", Session]],
            "server");

        Assert.Equal(
            Lines("SERVER ID".PadRight(38) + "STATE   REGION  SESSION ID", $"{Server}  Active  EastUs  {Session}", string.Empty, "1 server"),
            Render(Plain with { Width = 80 }, view));
    }

    [Theory]
    [InlineData(14 * 24 * 60, "14 days")]
    [InlineData(24 * 60, "1 day")]
    [InlineData(6 * 60, "6 hours")]
    [InlineData((2 * 24 + 12) * 60, "2d 12h")]
    [InlineData(90, "1h 30m")]
    [InlineData(45, "45 minutes")]
    public void AWindowSaysExactlyHowLongItLasts(int minutes, string expected) =>
        Assert.Equal(expected, TerminalValues.Duration(TimeSpan.FromMinutes(minutes))!.ToPlainText(unicode: true));

    [Theory]
    [InlineData("sandbox", "sandboxes")]
    [InlineData("batch", "batches")]
    [InlineData("relying party", "relying parties")]
    [InlineData("key", "keys")]
    [InlineData("playtest", "playtests")]
    public void ListsCountWithRegularPlurals(string noun, string plural) =>
        Assert.Equal(plural, Nouns.Plural(noun));

    private static string Render(TerminalCapabilities capabilities, StatusGrid grid) =>
        Render(capabilities, stream => stream.Render(grid.ToRenderable(stream.Unicode)));

    private static string Render(TerminalCapabilities capabilities, ListView list) =>
        Render(capabilities, stream => stream.Render(list.ToRenderable(stream.Unicode)));

    private static string Render(TerminalCapabilities capabilities, Func<TerminalStream, string> render)
    {
        using var _ = TerminalStream.Simulate(capabilities);
        return render(TerminalStream.For(TextWriter.Null));
    }

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XboxDevCLI.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root wasn't found.");
    }

    [GeneratedRegex("\u001b\\[[0-9;]*m")]
    private static partial Regex AnsiCodes();
}
