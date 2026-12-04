// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class PublishCommandTests
{
    private const string Scid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    [Theory]
    [InlineData("XDKS.1", "XDKS.1", false, 0)]
    [InlineData("XDKS.1", "XDKS.1", true, 0)]
    [InlineData("RETAIL", "RETAIL", false, 1)]
    [InlineData("CERT", "CERT", false, 1)]
    [InlineData("cert.debug", "cert.debug", false, 1)]
    [InlineData("HIDDEN", "HIDDEN", false, 1)]
    [InlineData("XDKS.1", "TESTSB.42", false, 1)]
    [InlineData("xdks.1", "XDKS.1", false, 0)]
    [InlineData("XDKS.1", "RETAIL", false, 2)]
    [InlineData("XDKS.1", "RETAIL", true, 0)]
    [InlineData("CERT", "RETAIL", false, 2)]
    public void DescribeHighImpact_FlagsGlobalTitleWideAndCrossSandboxPublishes(
        string source,
        string destination,
        bool validateOnly,
        int reasons)
    {
        IReadOnlyList<string> described = PublishCommandFactory.DescribeHighImpact(
            Request(destination, source, validateOnly: validateOnly));

        Assert.Equal(reasons, described.Count);
    }

    [Fact]
    public void DescribeHighImpact_SaysWhatEachDestinationMeans()
    {
        Assert.Contains("players see the change", Assert.Single(
            PublishCommandFactory.DescribeHighImpact(Request("RETAIL"))), StringComparison.Ordinal);
        Assert.Contains("certification", Assert.Single(
            PublishCommandFactory.DescribeHighImpact(Request("CERT.DEBUG"))), StringComparison.Ordinal);
        Assert.Contains("title-wide", Assert.Single(
            PublishCommandFactory.DescribeHighImpact(Request("HIDDEN"))), StringComparison.Ordinal);
        Assert.Equal(
            "Publishing from XDKS.1 first replaces TESTSB.42's working documents that have the same names.",
            Assert.Single(PublishCommandFactory.DescribeHighImpact(Request("TESTSB.42", "XDKS.1"))));
    }

    [Fact]
    public async Task Confirm_GoesAheadWithoutAskingWhenNothingIsFlaggedOrConfirmed()
    {
        var prompt = new Prompt(interactive: false);
        using var stderr = new StringWriter();

        Assert.True(await PublishCommandFactory.ConfirmAsync(Request("XDKS.1"), false, prompt.Dependencies, stderr, CancellationToken.None));
        Assert.True(await PublishCommandFactory.ConfirmAsync(Request("RETAIL"), true, prompt.Dependencies, stderr, CancellationToken.None));

        Assert.Empty(stderr.ToString());
        Assert.Equal(0, prompt.Reads);
    }

    [Fact]
    public async Task Confirm_WithoutATerminal_RefusesAndSaysHowToConfirm()
    {
        var prompt = new Prompt(interactive: false);
        using var stderr = new StringWriter();

        bool confirmed = await PublishCommandFactory.ConfirmAsync(
            Request("RETAIL", "XDKS.1", configSet: 42, republish: true), false, prompt.Dependencies, stderr, CancellationToken.None);

        Assert.False(confirmed);
        Assert.Equal(0, prompt.Reads);
        Assert.Equal(
            [
                $"· Publish | XDKS.1 → RETAIL | working version 42 · SCID {Scid}",
                "! RETAIL is live: players see the change when the publish finishes.",
                "! Publishing from XDKS.1 first replaces RETAIL's working documents that have the same names.",
                "! --republish publishes in full even if nothing changed, and forces the selected configuration, by default RETAIL's latest working one, onto a locked RETAIL.",
                "! Publishing from XDKS.1 to RETAIL replaces RETAIL's global title storage files with XDKS.1's. " +
                    "Files with the same path are overwritten, files only XDKS.1 holds are added, and files only RETAIL " +
                    "holds are deleted. Deleted files can't be recovered.",
                "✗ Confirm | Publish to RETAIL? | Not confirmed",
                "Run again with --confirm (--yes, -y) to publish without an interactive prompt.",
                "Run with --validate-only first to see which achievements this publish adds to RETAIL.",
            ],
            StepRowText.FlatLines(stderr.ToString()));
        Assert.Matches("\\r?\\n\\r?\\n✗ Confirm ", stderr.ToString());
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData(" YES ", true)]
    [InlineData("n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task Confirm_AtATerminal_PublishesOnlyOnYes(string? answer, bool expected)
    {
        var prompt = new Prompt(interactive: true, answer);
        using var stderr = new StringWriter();

        bool confirmed = await PublishCommandFactory.ConfirmAsync(Request("CERT"), false, prompt.Dependencies, stderr, CancellationToken.None);

        Assert.Equal(expected, confirmed);
        Assert.Equal(1, prompt.Reads);
        string text = StepRowText.Flat(stderr.ToString());
        Assert.Contains($"· Publish | CERT | latest working configuration · SCID {Scid}", text, StringComparison.Ordinal);
        Assert.Contains("? Confirm | Publish to CERT?", text, StringComparison.Ordinal);
        Assert.Equal(!expected, text.Contains("✗ Confirm | Canceled | Nothing was published", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Confirm_WithTitleId_NamesTheTitleInsteadOfAnEmptyScid()
    {
        var prompt = new Prompt(interactive: false);
        using var stderr = new StringWriter();
        var request = new XboxLivePublishRequest(null, "RETAIL", "RETAIL", false, null, TitleId: "0000002A");

        Assert.False(await PublishCommandFactory.ConfirmAsync(request, false, prompt.Dependencies, stderr, CancellationToken.None));

        string text = StepRowText.Flat(stderr.ToString());
        Assert.Contains("· Publish | RETAIL | latest working configuration · title 0000002A", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SCID", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ToRetailWithoutATerminal_RefusesBeforeAnyRequest()
    {
        var run = await RunAsync(new Prompt(interactive: false), "--sandbox-id", "RETAIL", "--source-sandbox-id", "XDKS.1");

        Assert.Equal(1, run.ExitCode);
        Assert.Null(run.Handler.RequestBody);
        Assert.Empty(run.Stdout);
        Assert.Contains("Run again with --confirm (--yes, -y)", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_CrossSandboxAnsweredYes_ShowsTheStorageWarningOnceBeforeAsking()
    {
        var prompt = new Prompt(interactive: true, "y");
        var run = await RunAsync(prompt, "--source-sandbox-id", "XDKS.1", "--sandbox-id", "TESTSB.42");

        Assert.Equal(0, run.ExitCode);
        Assert.NotNull(run.Handler.RequestBody);
        int warning = run.Stderr.IndexOf("global title storage files", StringComparison.Ordinal);
        Assert.InRange(warning, 0, run.Stderr.IndexOf("Publish to TESTSB.42?", StringComparison.Ordinal));
        Assert.Equal(1, Occurrences(run.Stderr, "global title storage files"));
    }

    [Fact]
    public async Task Command_CrossSandboxConfirmed_ShowsTheStorageWarningOnce()
    {
        var run = await RunAsync(new Prompt(interactive: false), "--source-sandbox-id", "XDKS.1", "--sandbox-id", "TESTSB.42", "--confirm");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(1, Occurrences(run.Stderr, "global title storage files"));
        Assert.DoesNotContain("· Publish", run.Stderr, StringComparison.Ordinal);
    }

    private static int Occurrences(string text, string value) =>
        (text.Length - text.Replace(value, string.Empty, StringComparison.Ordinal).Length) / value.Length;

    [Fact]
    public async Task Command_AnsweredNo_PublishesNothing()
    {
        var prompt = new Prompt(interactive: true, "n");
        var run = await RunAsync(prompt, "--scope", "title");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(1, prompt.Reads);
        Assert.DoesNotContain("/xboxpartner/v1/xboxlive/publish", run.Handler.Paths);
        Assert.Contains("✗ Confirm | Canceled | Nothing was published", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirm_ForHidden_DescribesTheTitleWideConfiguration()
    {
        var prompt = new Prompt(interactive: false);
        using var stderr = new StringWriter();

        await PublishCommandFactory.ConfirmAsync(
            Request("HIDDEN"), false, prompt.Dependencies, stderr, CancellationToken.None);

        Assert.StartsWith(
            $"· Publish | Latest title-wide draft | SCID {Scid}",
            StepRowText.Flat(stderr.ToString()),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--scope title", "--source-sandbox-id XDKS.1", "--scope title", "--source-sandbox-id")]
    [InlineData("--scope title", "--configset 14", "--scope title", "--configset")]
    [InlineData("--scope title", "--source-sandbox-id XDKS.1 --configset 14", "--scope title", "--source-sandbox-id and --configset")]
    [InlineData("--sandbox-id HIDDEN", "--source-sandbox-id XDKS.1", "--sandbox-id HIDDEN", "--source-sandbox-id")]
    [InlineData("--sandbox-id hidden", "--configset 14", "--sandbox-id hidden", "--configset")]
    public void Parse_RejectsASourceOrVersionOnATitleWidePublish(string target, string options, string named, string remove)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config publish --scid {Scid} {target} {options}",
            Program.NoResponseFileConfig);

        Assert.Contains(
            result.Errors,
            error => error.Message ==
                $"{named} always uses the latest title-wide draft, so it takes no source or version. " +
                $"Remove {remove}.");
    }

    [Theory]
    [InlineData("publish --sandbox-id HIDDEN")]
    [InlineData("publish --sandbox-id ALL")]
    [InlineData("publish --sandbox-id XDKS.1 --source-sandbox-id ALL")]
    [InlineData("status --sandbox-id hidden")]
    [InlineData("status --sandbox-id ALL")]
    [InlineData("download --sandbox-id HIDDEN --view draft --dest output")]
    [InlineData("save --sandbox-id ALL --file nsal.xml")]
    public void Parse_AcceptsTheTitleWideSandboxesByName(string command)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config {command} --scid {Scid}",
            Program.NoResponseFileConfig);

        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task Command_PublishToHiddenByName_IsTheTitleWidePublish()
    {
        var handler = new TitleWideHandler(draft: null);

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--sandbox-id", "HIDDEN", "--confirm"]);

        Assert.Equal(0, run.ExitCode);
        using JsonDocument publish = JsonDocument.Parse(Assert.Single(handler.PublishBodies));
        Assert.Equal("HIDDEN", publish.RootElement.GetProperty("sandbox").GetString());
        Assert.Equal("HIDDEN", publish.RootElement.GetProperty("sourceSandbox").GetString());
    }

    [Theory]
    [InlineData("--source-sandbox-id XDKS.1", "--source-sandbox-id", "--source-sandbox-id")]
    [InlineData("--configset 8", "--configset", "--configset")]
    [InlineData("--republish --allow-shared-configuration", "--republish or --allow-shared-configuration", "--republish and --allow-shared-configuration")]
    public void Parse_RejectsOptionsAnAccountPublishDoesNotTake(string options, string takesNo, string remove)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config publish --scope account {options}",
            Program.NoResponseFileConfig);

        Assert.Equal(
            $"--scope account uses the seller account's configuration, so it takes no {takesNo}. Remove {remove}.",
            Assert.Single(result.Errors).Message);
    }

    private const string AccountStarted =
        """{"status":"Running","jobId":"11111111-2222-3333-4444-555555555555","sourceVersion":8,"previousPublishedVersion":6,"validation":[]}""";

    private static (HttpStatusCode, string) AccountStatus(string publishedVersion) =>
        (HttpStatusCode.OK, $$"""{"scope":"account","workingVersion":8,"publishedVersion":{{publishedVersion}},"documents":[]}""");

    [Fact]
    public async Task Command_AccountValidateOnly_ValidatesTheLatestDraftWithoutAsking()
    {
        const string validated =
            """{"status":"Validated","sourceVersion":8,"previousPublishedVersion":6,"validation":[{"severity":"Warning","documentName":"businesspartner.xml","error":"PartnerNameChanged","message":"Check the partner's name."}]}""";
        var prompt = new Prompt(interactive: true, "n");
        var handler = new CapturingHandler(HttpStatusCode.OK, validated);

        var run = await RunAsync(prompt, handler, "--scope", "account", "--validate-only");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, prompt.Reads);
        Assert.Equal("/xboxpartner/v1/xboxlive/account/publish", Assert.Single(handler.Paths));
        Assert.Equal("""{"sellerId":1234567,"validateOnly":true}""", handler.Bodies[0]);
        Assert.Equal("Validated", JsonDocument.Parse(run.Stdout).RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "! Validation | Warning: businesspartner.xml: Check the partner's name. (PartnerNameChanged)",
            Assert.Single(StepRowText.FlatLines(run.Stderr)));
    }

    [Fact]
    public async Task Command_AccountPublishWithoutATerminal_SaysWhatItPublishesAndRefuses()
    {
        var run = await RunAsync(new Prompt(interactive: false), "--scope", "account");

        Assert.Equal(1, run.ExitCode);
        Assert.Null(run.Handler.RequestBody);
        Assert.Empty(run.Stdout);
        Assert.Equal(
            [
                "· Publish | Account configuration | latest working configuration · seller 1234567",
                "! The account's configuration applies to the whole seller account, in every sandbox, RETAIL included.",
                "✗ Confirm | Publish the account configuration? | Not confirmed",
                "Run again with --confirm (--yes, -y) to publish without an interactive prompt.",
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    // Any publish of the account raises its published version: this one, or another, such as a teammate's that
    // committed first and made this one's commit fail. The CLI can't tell which, so it says only that the version
    // rose, and status stays the publish's Running. An account nobody published reads as published version null
    // until a publish lands, while the publish's previousPublishedVersion is its empty published record's.
    [Theory]
    [InlineData("6", "7")]
    [InlineData("null", "9")]
    public async Task Command_AccountPublish_SaysOnlyThatThePublishedVersionRose(string publishedBefore, string publishedAfter)
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, AccountStarted), AccountStatus(publishedBefore), AccountStatus(publishedAfter));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--scope", "account", "--confirm");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            [
                "/xboxpartner/v1/xboxlive/account/publish",
                "/xboxpartner/v1/xboxlive/configurations/get",
                "/xboxpartner/v1/xboxlive/configurations/get",
            ],
            handler.Paths);
        using JsonDocument statusRead = JsonDocument.Parse(handler.Bodies[1]);
        Assert.Equal("account", statusRead.RootElement.GetProperty("scope").GetString());
        using JsonDocument output = JsonDocument.Parse(run.Stdout);
        Assert.Equal("Running", output.RootElement.GetProperty("status").GetString());
        Assert.Equal(publishedAfter, output.RootElement.GetProperty("publishedVersion").GetRawText());
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                "· Wait | Up to 5 minutes | for the account's published version to rise",
                $"✓ Publish | Version {publishedAfter} | The account's published version rose",
                "This publish or another one committed. " +
                    "XBOX services start using the published configuration once it reaches them, which the CLI can't see.",
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    private const string AccountHowToCheck =
        "Check with: xbox xbl config status --scope account --seller-id 1234567";

    private const string AccountDraftIsLive =
        "The draft is live if hasChanges is false. If not, running the publish again is safe, because it " +
        "publishes only what isn't live yet.";

    [Fact]
    public async Task Command_AccountPublishWhosePublishedVersionDoesNotChange_SaysHowToTellWhetherTheDraftIsLive()
    {
        var handler = new CapturingHandler((HttpStatusCode.OK, AccountStarted), AccountStatus("6"));

        var run = await RunAsync(
            new Prompt(interactive: false), handler, "--scope", "account", "--confirm", "--timeout", "30s");

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                "· Wait | Up to 30 seconds | for the account's published version to rise",
                $"! Publish | Not landed | Job {JobId} didn't land within 30 seconds",
                "It might still be running, or it might have failed; XBOX services don't report which.",
                AccountHowToCheck,
                AccountDraftIsLive,
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    // At a terminal that can redraw, the job shows only once the wait ends without the new version.
    [Fact]
    public async Task Command_AccountPublishWhoseVersionCantBeRead_NamesTheJobAtATerminal()
    {
        using var terminal = TestEnvironment.SimulateLiveTerminal();
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, AccountStarted), (HttpStatusCode.Forbidden, """{"status":403,"title":"Forbidden"}"""));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--scope", "account", "--confirm");

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        var started = run.Stderr.IndexOf($"✓ Publish     Started                     job {JobId}", StringComparison.Ordinal);
        Assert.True(started >= 0, run.Stderr);
        Assert.True(started < run.Stderr.IndexOf("Unreadable", StringComparison.Ordinal), run.Stderr);
    }

    [Fact]
    public async Task Command_AccountPublishCanceledWhileWaiting_SaysHowToTellWhetherTheDraftIsLive()
    {
        using var cancellation = new CancellationTokenSource();
        var jobs = new XboxPartnerJobDependencies(
            (_, cancellationToken) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(cancellationToken);
            },
            () => DateTimeOffset.UnixEpoch,
            TerminalPrompt.Default with { IsTerminal = () => false });

        var run = await RunAsync(
            new Prompt(interactive: false), new CapturingHandler(HttpStatusCode.OK, AccountStarted), jobs, [],
            cancellation.Token, ["--scope", "account", "--confirm"]);

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                "· Wait | Up to 5 minutes | for the account's published version to rise",
                $"! Publish | Stopped waiting | job {JobId}",
                AccountHowToCheck,
                AccountDraftIsLive,
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    [Fact]
    public async Task Command_AccountAlreadyPublished_SaysSoWithoutWaiting()
    {
        var handler = new CapturingHandler(
            HttpStatusCode.OK,
            """{"status":"AlreadyPublished","sourceVersion":8,"previousPublishedVersion":7,"validation":[]}""");

        var run = await RunAsync(new Prompt(interactive: false), handler, "--scope", "account", "--confirm");

        Assert.Equal(0, run.ExitCode);
        Assert.Single(handler.Bodies);
        Assert.Equal("AlreadyPublished", JsonDocument.Parse(run.Stdout).RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "· Publish | Not started | Nothing changed in the account configuration since its last publish",
            Assert.Single(StepRowText.FlatLines(run.Stderr)));
    }

    [Fact]
    public async Task Command_AccountPublishWithoutThePermission_FailsWithTheServiceError()
    {
        const string problem =
            """{"status":403,"code":"xbox_permission_denied","title":"Partner Center permission required.","detail":"The developer doesn't have the Partner Center Relying parties Write or Business partners Write permission for seller 1234567. Ask a manager of the Partner Center account to grant it."}""";
        var handler = new CapturingHandler(HttpStatusCode.Forbidden, problem);

        var run = await RunAsync(new Prompt(interactive: false), handler, "--scope", "account", "--confirm");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Contains("xbox_permission_denied", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_AccountPublishTimedOutAfterSending_SaysTheOutcomeIsUnknown()
    {
        (int exitCode, string stdout, string stderr) = await InvokeAsync(
            new Prompt(interactive: false),
            new XboxPartnerHttpMessageHandler(() => throw new TaskCanceledException("timed out")),
            [],
            CancellationToken.None,
            ["--scope", "account", "--confirm"]);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
        Assert.Empty(stdout);
        Assert.Equal("Request timed out.", TestAccountCommandTests.Row(stderr, "Error"));
        Assert.EndsWith(
            string.Join(
                '\n',
                "! Publish | Outcome unknown | It is unknown whether the account publish started",
                AccountHowToCheck,
                AccountDraftIsLive),
            StepRowText.Flat(stderr),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("-1")]
    [InlineData("99999999999999999999")]
    public void Parse_ReportsAConfigsetThatIsNotANumberAsAParseError(string configSet)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            ["xbl", "config", "publish", "--scid", Scid, "--sandbox-id", "XDKS.1", "--configset", configSet],
            Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, error => error.Message.Contains($"'{configSet}'", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_RejectsAConfigsetOfZero()
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config publish --scid {Scid} --sandbox-id XDKS.1 --configset 0",
            Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, error => error.Message == "--configset must be positive when provided.");
    }

    [Theory]
    [InlineData("--scope title")]
    [InlineData("--scope title --validate-only")]
    [InlineData("--sandbox-id XDKS.1 --source-sandbox-id STAGE.0 --configset 14")]
    public void Parse_AllowsTitleWideWithoutASourceOrVersion(string options)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config publish --scid {Scid} {options}",
            Program.NoResponseFileConfig);

        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task Command_TitleWideWithAVersion_FailsBeforeAnyRequest()
    {
        var prompt = new Prompt(interactive: false);
        var run = await RunAsync(prompt, "--scope", "title", "--configset", "14", "--confirm");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(0, prompt.Reads);
        Assert.Null(run.Handler.RequestBody);
        Assert.Contains("Remove --configset.", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_FirstTitleWidePublish_WithNothingPublishedOrPendingBefore_Succeeds()
    {
        // The title-wide configuration was never published and its draft has no pending changes.
        var handler = new TitleWideHandler(draft: null);

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--scope", "title", "--confirm"]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("Running", JsonDocument.Parse(run.Stdout).RootElement.GetProperty("Status").GetString());
        using JsonDocument publish = JsonDocument.Parse(Assert.Single(handler.PublishBodies));
        Assert.Equal("HIDDEN", publish.RootElement.GetProperty("sandbox").GetString());
        Assert.Equal("HIDDEN", publish.RootElement.GetProperty("sourceSandbox").GetString());
        Assert.Equal(JsonValueKind.Null, publish.RootElement.GetProperty("configSetVersion").ValueKind);
        Assert.DoesNotContain("Next:", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_TitleWidePublishOfPerSandboxChanges_ListsThePublishForEachSandboxWithoutThem()
    {
        var handler = new TitleWideHandler(draft: [("nsal.xml", "<new />"), ("titlepriv.xml", "<same />")])
        {
            Copies =
            {
                ["XDKS.1"] = [("source-nsal.xml", "<old />"), ("source-titlepriv.xml", "<same />")],
                ["RETAIL"] = [("source-nsal.xml", "<new />"), ("source-titlepriv.xml", "<same />")],
            },
        };

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--scope", "title", "--confirm"]);

        Assert.Equal(0, run.ExitCode);
        Assert.EndsWith(
            "! Single sign-on changes in this publish go live in each sandbox only when that sandbox publishes.\n" +
                $"Next: xbox xbl config publish --scid {Scid} --seller-id 1234567 --sandbox-id XDKS.1",
            StepRowText.Flat(run.Stderr),
            StringComparison.Ordinal);
        Assert.Equal("/xboxpartner/v1/xboxlive/publish", handler.Paths[0]);
        using JsonDocument draftRead = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal("ALL", draftRead.RootElement.GetProperty("sandbox").GetString());
        Assert.False(draftRead.RootElement.TryGetProperty("version", out JsonElement version) &&
            version.ValueKind != JsonValueKind.Null);
    }

    [Theory]
    [InlineData("--validate-only", """{"Status":"Running"}""")]
    [InlineData("--confirm", """{"Status":"AlreadyPublished"}""")]
    public async Task Command_TitleWidePublishThatPublishesNothing_DoesNotCheckTheSandboxes(string option, string response)
    {
        var handler = new TitleWideHandler(draft: [("nsal.xml", "<new />")]) { PublishResponse = response };

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--scope", "title", option]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["/xboxpartner/v1/xboxlive/publish"], handler.Paths);
        Assert.DoesNotContain("Next:", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_TitleWidePublishWhenEverySandboxHasTheChanges_SaysNothing()
    {
        var handler = new TitleWideHandler(draft: [("dataplatformconfig.xml", "<same />")])
        {
            Copies =
            {
                ["XDKS.1"] = [("source-dataplatformconfig.xml", "<same />")],
                ["RETAIL"] = [("source-dataplatformconfig.xml", "<same />")],
            },
        };

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--scope", "title", "--confirm"]);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("go live in each sandbox", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_TitleWidePublishByTitleId_ReadsTheConfigurationThePublishResolved()
    {
        var handler = new TitleWideHandler(draft: [("nsal.xml", "<new />")]);

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--title-id", "1234ABCD", "--scope", "title", "--confirm"]);

        Assert.Equal(0, run.ExitCode);
        using JsonDocument publish = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal("1234ABCD", publish.RootElement.GetProperty("titleId").GetString());
        foreach ((_, string body) in handler.Requests.Skip(1))
        {
            using JsonDocument read = JsonDocument.Parse(body);
            Assert.Equal(handler.ResolvedScid, read.RootElement.GetProperty("scid").GetString());
            Assert.False(read.RootElement.TryGetProperty("titleId", out _));
        }

        // The suggested publish names the title the user gave, so it gets the shared-configuration check.
        Assert.Contains(
            "Next: xbox xbl config publish --title-id 1234ABCD --seller-id 1234567 --sandbox-id XDKS.1",
            run.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_TitleWidePublishWhoseCheckFails_SaysSoWithoutTheList()
    {
        var handler = new TitleWideHandler(draft: null, documentsFail: true);

        var run = await InvokeAsync(new Prompt(interactive: false), handler, [], CancellationToken.None,
            ["--scope", "title", "--confirm"]);

        Assert.Equal(0, run.ExitCode);
        Assert.EndsWith(TitleWidePublishHint.Unchecked + Environment.NewLine, run.Stderr, StringComparison.Ordinal);
        Assert.Single(handler.PublishBodies);
    }

    [Fact]
    public async Task Command_CanceledWhileWaitingForTheAnswer_PublishesNothing()
    {
        using var releaseReader = new ManualResetEventSlim();
        var prompt = new Prompt(interactive: true, blockUntil: releaseReader);
        using var cancellation = new CancellationTokenSource();
        _ = prompt.Asked.Task.ContinueWith(
            _ => cancellation.Cancel(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        CommandRun run;
        try
        {
            run = await RunAsync(
                    prompt,
                    new CapturingHandler(HttpStatusCode.OK, RetailValidation),
                    [],
                    cancellation.Token,
                    ["--sandbox-id", "RETAIL"])
                .WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            releaseReader.Set();
        }

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(1, prompt.Reads);
        using JsonDocument validation = JsonDocument.Parse(Assert.Single(run.Handler.Bodies));
        Assert.True(validation.RootElement.GetProperty("validateOnly").GetBoolean());
        Assert.Empty(run.Stdout);
        Assert.EndsWith("✗ Confirm | Canceled | Nothing was published", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_AccountCanceledWhileWaitingForTheAnswer_PublishesNothing()
    {
        using var releaseReader = new ManualResetEventSlim();
        var prompt = new Prompt(interactive: true, blockUntil: releaseReader);
        using var cancellation = new CancellationTokenSource();
        _ = prompt.Asked.Task.ContinueWith(
            _ => cancellation.Cancel(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        CommandRun run;
        try
        {
            run = await RunAsync(
                    prompt,
                    new CapturingHandler(HttpStatusCode.OK, AccountStarted),
                    [],
                    cancellation.Token,
                    ["--scope", "account"])
                .WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            releaseReader.Set();
        }

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(1, prompt.Reads);
        Assert.Empty(run.Handler.Bodies);
        Assert.Empty(run.Stdout);
        Assert.EndsWith("✗ Confirm | Canceled | Nothing was published", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, """{"Status":"Running"}""", "The service didn't report which achievements this publish adds to RETAIL.")]
    [InlineData(true, """{"achievementChanges":{"added":[]}}""", "This publish would add no achievements to RETAIL.")]
    [InlineData(false, """{"achievementChanges":{"added":[]}}""", "This publish adds no achievements to RETAIL.")]
    [InlineData(false, """{"achievementChanges":{"added":["1"]}}""", "This publish adds 1 achievement to RETAIL: 1. Once they're live in RETAIL, achievements can't be removed, and their unlock rules and gamerscore can't change.")]
    [InlineData(true, """{"achievementChanges":{"added":["1",null,"2\u001b"]}}""", "This publish would add 2 achievements to RETAIL: 1, 2. Once they're live in RETAIL, achievements can't be removed, and their unlock rules and gamerscore can't change.")]
    public void FormatAchievementChanges_SaysWhatThePublishAdds(
        bool validateOnly,
        string response,
        string expected)
    {
        XboxLivePublishResponse result = JsonSerializer.Deserialize<XboxLivePublishResponse>(response)!;

        Assert.Equal(expected, PublishCommandFactory.FormatAchievementChanges(result, validateOnly));
    }

    [Theory]
    [InlineData("RETAIL", true, true)]
    [InlineData("retail", true, true)]
    [InlineData("CERT", true, false)]
    [InlineData("RETAIL", false, false)]
    public async Task RunAsync_ValidatingRetail_ListsTheAchievementsItWouldAdd(string sandbox, bool validateOnly, bool listed)
    {
        (int exitCode, string stdout, string stderr) = await RunDirectAsync(
            """{"Status":"Succeeded","SourceVersion":"52","achievementChanges":{"added":["1","2"]}}""",
            sandbox: sandbox,
            validateOnly: validateOnly);

        Assert.Equal(0, exitCode);
        Assert.Contains("achievementChanges", stdout, StringComparison.Ordinal);
        Assert.Equal(listed, stderr.Contains("This publish would add 2 achievements to RETAIL: 1, 2.", StringComparison.Ordinal));
    }

    private const string RetailValidation =
        """{"Status":"Succeeded","SourceVersion":"52","achievementChanges":{"added":["1","2"]}}""";

    [Fact]
    public async Task Command_ToRetailAnsweredYes_ListsTheAchievementsThenPublishesTheValidatedVersion()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, RetailValidation),
            (HttpStatusCode.OK, """{"Status":"Running"}"""));
        var run = await RunAsync(
            new Prompt(interactive: true, "y"), handler,
            "--sandbox-id", "RETAIL", "--source-sandbox-id", "XDKS.1", "--republish");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, handler.Bodies.Count);
        using JsonDocument validation = JsonDocument.Parse(handler.Bodies[0]);
        Assert.True(validation.RootElement.GetProperty("validateOnly").GetBoolean());
        Assert.False(validation.RootElement.GetProperty("republish").GetBoolean());
        Assert.Equal(JsonValueKind.Null, validation.RootElement.GetProperty("configSetVersion").ValueKind);
        using JsonDocument publish = JsonDocument.Parse(handler.Bodies[1]);
        Assert.False(publish.RootElement.GetProperty("validateOnly").GetBoolean());
        Assert.True(publish.RootElement.GetProperty("republish").GetBoolean());
        Assert.Equal(52UL, publish.RootElement.GetProperty("configSetVersion").GetUInt64());

        int achievements = run.Stderr.IndexOf(
            "This publish adds 2 achievements to RETAIL: 1, 2.", StringComparison.Ordinal);
        Assert.InRange(achievements, 0, run.Stderr.IndexOf("Publish to RETAIL?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Command_ToRetailWithUnpublishedSourceChanges_WarnsBeforeAsking()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK,
                """{"Status":"Succeeded","SourceVersion":"53","sourceHasUnpublishedChanges":true,"sourceLiveVersion":52,"achievementChanges":{"added":[]}}"""),
            (HttpStatusCode.OK, """{"Status":"Running"}"""));
        var run = await RunAsync(
            new Prompt(interactive: true, "y"), handler,
            "--sandbox-id", "RETAIL", "--source-sandbox-id", "XDKS.1");

        Assert.Equal(0, run.ExitCode);
        const string warning =
            "! XDKS.1 has unpublished changes. This publish uses its latest working version, 53; " +
            "what's live in XDKS.1 is working version 52. To publish that instead, add --configset 52.";
        Assert.InRange(
            StepRowText.Flat(run.Stderr).IndexOf(warning, StringComparison.Ordinal),
            0,
            StepRowText.Flat(run.Stderr).IndexOf("Publish to RETAIL?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Command_ToRetailWithAVersion_KeepsTheVersionGiven()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, RetailValidation),
            (HttpStatusCode.OK, """{"Status":"Running"}"""));
        var run = await RunAsync(
            new Prompt(interactive: true, "y"), handler,
            "--sandbox-id", "RETAIL", "--source-sandbox-id", "XDKS.1", "--configset", "7");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.All(handler.Bodies, body =>
        {
            using JsonDocument document = JsonDocument.Parse(body);
            Assert.Equal(7UL, document.RootElement.GetProperty("configSetVersion").GetUInt64());
        });
    }

    [Fact]
    public async Task Command_ToRetailAnsweredNo_OnlyValidates()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK, RetailValidation);
        var run = await RunAsync(new Prompt(interactive: true, "n"), handler, "--sandbox-id", "RETAIL");

        Assert.Equal(1, run.ExitCode);
        using JsonDocument validation = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.True(validation.RootElement.GetProperty("validateOnly").GetBoolean());
        Assert.Contains("✗ Confirm | Canceled | Nothing was published", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ToRetailWhenTheValidationFails_DoesNotAsk()
    {
        var prompt = new Prompt(interactive: true, "y");
        var handler = new CapturingHandler(
            HttpStatusCode.BadRequest,
            """{"status":400,"code":"invalid_configuration","title":"Invalid","detail":"The configuration isn't valid."}""");
        var run = await RunAsync(prompt, handler, "--sandbox-id", "RETAIL");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(0, prompt.Reads);
        Assert.Single(handler.Bodies);
        Assert.Contains("The configuration isn't valid.", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Publish to RETAIL?", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ToRetailOfSharedConfiguration_SaysToAllowItWithoutAsking()
    {
        var prompt = new Prompt(interactive: true, "y");
        var handler = new CapturingHandler(
            HttpStatusCode.Conflict,
            """{"status":409,"code":"shared_configuration_requires_confirmation","title":"Shared configuration","detail":"Shared.","scid":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","titleId":"00000043","boundTitleIds":["00000042","00000044"]}""");
        var run = await RunAsync(prompt, handler, "--sandbox-id", "RETAIL");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(0, prompt.Reads);
        Assert.Single(handler.Bodies);
        Assert.Contains(XboxLiveConfigurationTarget.AllowSharedConfigurationHint, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ToRetailWithoutASourceVersion_RefusesWithoutPublishing()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, """{"Status":"Succeeded","achievementChanges":{"added":[]}}"""));
        var prompt = new Prompt(interactive: true, "y");
        var run = await RunAsync(prompt, handler, "--sandbox-id", "RETAIL");

        Assert.Equal(1, run.ExitCode);
        Assert.Single(handler.Bodies);
        Assert.Contains(
            "✗ Publish | Not published | The validation didn't name its working version", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--confirm")]
    [InlineData("--yes")]
    [InlineData("-y")]
    public async Task Command_Confirmed_PublishesWithoutAsking(string confirm)
    {
        var prompt = new Prompt(interactive: false);
        var run = await RunAsync(prompt, "--sandbox-id", "RETAIL", "--source-sandbox-id", "XDKS.1", confirm);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, prompt.Reads);
        using JsonDocument body = JsonDocument.Parse(Assert.Single(run.Handler.Bodies));
        Assert.Equal("RETAIL", body.RootElement.GetProperty("sandbox").GetString());
        Assert.False(body.RootElement.GetProperty("validateOnly").GetBoolean());
        Assert.False(body.RootElement.GetProperty("republish").GetBoolean());
        Assert.DoesNotContain("· Publish", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_ConfirmedBeforeTheCommand_PublishesWithoutAsking()
    {
        var prompt = new Prompt(interactive: false);
        var run = await RunAsync(prompt, ["--confirm"], "--sandbox-id", "CERT");

        Assert.Equal(0, run.ExitCode);
        Assert.NotNull(run.Handler.RequestBody);
    }

    [Fact]
    public async Task Command_ToADevelopmentSandbox_NeedsNoConfirmation()
    {
        var prompt = new Prompt(interactive: false);
        var run = await RunAsync(prompt, "--sandbox-id", "XDKS.1", "--republish");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, prompt.Reads);
        using JsonDocument body = JsonDocument.Parse(run.Handler.RequestBody!);
        Assert.True(body.RootElement.GetProperty("republish").GetBoolean());
    }

    [Fact]
    public async Task Command_ValidateOnly_NeedsNoConfirmation()
    {
        var run = await RunAsync(new Prompt(interactive: false), "--sandbox-id", "RETAIL", "--source-sandbox-id", "XDKS.1", "--validate-only");

        Assert.Equal(0, run.ExitCode);
        using JsonDocument body = JsonDocument.Parse(run.Handler.RequestBody!);
        Assert.True(body.RootElement.GetProperty("validateOnly").GetBoolean());
    }

    [Fact]
    public void Parse_RejectsRepublishWithValidateOnly()
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config publish --scid {Scid} --sandbox-id XDKS.1 --republish --validate-only",
            Program.NoResponseFileConfig);

        Assert.Contains(
            result.Errors,
            error => error.Message == "--republish publishes, so it can't be combined with --validate-only.");
    }

    [Fact]
    public async Task RunAsync_WritesXboxLiveDiagnosticsToStderr()
    {
        const string response = """
            {
              "Status": "Running",
              "ValidationResult": [
                { "Severity": "Warning", "Error": "FirstRetailPublishWithoutEffectiveEmbargo", "DocumentName": "", "Message": "This is the first RETAIL publish, and no embargo is set." },
                { "Severity": "Information", "DocumentName": "achievements2017.xml", "Message": "Line\u001bone" },
                { "error": "NoSeverity" },
                "not an object"
              ],
              "JobId": "8c0e4b7a-1f2d-4e3a-9b5c-6d7e8f901234"
            }
            """;
        (int exitCode, string stdout, string stderr) = await RunDirectAsync(response);

        Assert.Equal(0, exitCode);
        Assert.Contains("FirstRetailPublishWithoutEffectiveEmbargo", stdout, StringComparison.Ordinal);
        Assert.Equal(
            [
                "! Validation | Warning: This is the first RETAIL publish, and no embargo is set. (FirstRetailPublishWithoutEffectiveEmbargo)",
                "· Validation | Information: achievements2017.xml: Line one",
                "! Validation | NoSeverity",
            ],
            StepRowText.FlatLines(stderr));
    }

    [Theory]
    [InlineData("""{"Status":"Running"}""")]
    [InlineData("""{"Status":"Running","ValidationResult":null}""")]
    [InlineData("""{"Status":"Running","ValidationResult":[]}""")]
    public async Task RunAsync_WithoutDiagnostics_WritesNothingToStderr(string response)
    {
        (int exitCode, _, string stderr) = await RunDirectAsync(response);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task RunAsync_AlreadyPublished_SaysNoPublishStarted()
    {
        (int exitCode, string stdout, string stderr) = await RunDirectAsync(
            """{"Status":"AlreadyPublished","SourceVersion":"52"}""");

        Assert.Equal(0, exitCode);
        Assert.Contains("AlreadyPublished", stdout, StringComparison.Ordinal);
        Assert.Equal(
            [
                "· Publish | Not started | Nothing changed in XDKS.1 since its last publish to XDKS.1",
                "Use --republish to publish it again.",
            ],
            StepRowText.FlatLines(stderr));
    }

    [Fact]
    public async Task RunAsync_RetailLocked_ReportsTheGatewayError()
    {
        const string problem = """
            {"status":409,"code":"retail_locked","title":"RETAIL is locked for this product.","detail":"XBOX services lock RETAIL for a product after a migration, so they didn't publish. Republish to force the selected RETAIL configuration, by default its latest working one, onto RETAIL. Publishing to RETAIL from another sandbox, such as CERT, also clears the lock, but replaces RETAIL's working documents with that sandbox's. XBOX services: Product is locked. Use force flag to force publish of retail"}
            """;
        (int exitCode, string stdout, string stderr) = await RunDirectAsync(problem, HttpStatusCode.Conflict);

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("retail_locked", stderr, StringComparison.Ordinal);
        Assert.Contains("Republish to force the selected RETAIL configuration", stderr, StringComparison.Ordinal);
    }

    private const string JobId = "11111111-2222-3333-4444-555555555555";

    private const string Started =
        """{"Status":"Running","StatusMessage":"Product publish started","SourceVersion":"52","JobId":"11111111-2222-3333-4444-555555555555"}""";

    private static (HttpStatusCode, string) LastPublish(string status, string? jobId = JobId, string? message = null) =>
        (HttpStatusCode.OK, JsonSerializer.Serialize(new { Status = status, JobId = jobId, StatusMessage = message }));

    [Fact]
    public async Task Command_WhenAnotherPublishStarts_StopsWaitingWithoutClaimingItsResult()
    {
        const string retry = "22222222-3333-4444-5555-666666666666";
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            LastPublish("Running"),
            LastPublish("Running", retry),
            LastPublish("Success", jobId: null));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1");

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                "· Wait | Up to 5 minutes | for the publish to finish",
                $"! Publish | Outcome unknown | Job {JobId} finished, and job {retry} started on XDKS.1",
                $"How publish job {JobId} ended can't be read. Check the latest publish with: xbox xbl config status " +
                    $"--scid {Scid} --seller-id 1234567 --sandbox-id XDKS.1",
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    [Fact]
    public async Task Command_WaitsForTheJobItStartedAndWritesItsFinalStatus()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            LastPublish("Running"),
            LastPublish("Running"),
            LastPublish("Success", jobId: null));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(4, handler.Bodies.Count);
        using JsonDocument statusRead = JsonDocument.Parse(handler.Bodies[1]);
        Assert.Equal("XDKS.1", statusRead.RootElement.GetProperty("sandbox").GetString());
        using JsonDocument output = JsonDocument.Parse(run.Stdout);
        Assert.Equal("Success", output.RootElement.GetProperty("Status").GetString());
        Assert.Equal(JsonValueKind.Null, output.RootElement.GetProperty("StatusMessage").ValueKind);
        Assert.Equal(JobId, output.RootElement.GetProperty("JobId").GetString());
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                "· Wait | Up to 5 minutes | for the publish to finish",
                "✓ Publish | Published | to XDKS.1",
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Command_ByDefault_WritesHowThePublishEndedAfterItsSteps(string? message)
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            LastPublish("Running"),
            LastPublish("Success", jobId: null, message));
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        var run = await RunAsync(
            new Prompt(interactive: false), handler, "--source-sandbox-id", "TESTSB.42", "--sandbox-id", "XDKS.1",
            "--confirm", "--output", "terminal");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            string.Concat(
                new[]
                {
                    "● Published   XDKS.1                      from TESTSB.42 · version 52",
                    $"  Job ID      {JobId}",
                }.Select(line => line + Environment.NewLine)),
            run.Stdout);
        Assert.Equal(
            string.Concat(
                new[]
                {
                    "! Publishing from TESTSB.42 to XDKS.1 replaces XDKS.1's global title storage files with TESTSB.42's.",
                    "  Files with the same path are overwritten, files only TESTSB.42 holds are added, and files only",
                    "  XDKS.1 holds are deleted. Deleted files can't be recovered.",
                    $"✓ Publish     Started                     job {JobId}",
                    "· Wait        Up to 5 minutes             for the publish to finish",
                    string.Empty,
                }.Select(line => line + Environment.NewLine)),
            run.Stderr);
    }

    [Fact]
    public async Task Command_TitleWideWait_NamesTheTitleWideConfigurationAndChecksTheSandboxes()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            LastPublish("Success", jobId: null),
            (HttpStatusCode.InternalServerError, """{"status":500,"title":"Internal Server Error"}"""));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--scope", "title", "--confirm");

        Assert.Equal(0, run.ExitCode);
        using JsonDocument statusRead = JsonDocument.Parse(handler.Bodies[1]);
        Assert.Equal("HIDDEN", statusRead.RootElement.GetProperty("sandbox").GetString());
        Assert.Contains("✓ Publish | Published | the title-wide configuration", StepRowText.FlatLines(run.Stderr));
        Assert.EndsWith(TitleWidePublishHint.Unchecked + Environment.NewLine, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_TitleWideJobThatFails_DoesNotCheckTheSandboxes()
    {
        var handler = new CapturingHandler((HttpStatusCode.OK, Started), LastPublish("Failed"));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--scope", "title", "--confirm");

        Assert.Equal(PublishCommandFactory.PublishFailedExitCode, run.ExitCode);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.DoesNotContain(TitleWidePublishHint.Unchecked, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_WhenAStatusReadDropsItsConnection_ReadsAgain()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            (HttpStatusCode.OK, DroppedConnection),
            LastPublish("Success", jobId: null));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal("Success", JsonDocument.Parse(run.Stdout).RootElement.GetProperty("Status").GetString());
    }

    [Fact]
    public async Task Command_WhenTheJobFails_WritesItAndExits2()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            LastPublish("Failed", message: "Achievement 3 is missing a name."));

        var run = await RunAsync(new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1", "--output", "table");

        Assert.Equal(PublishCommandFactory.PublishFailedExitCode, run.ExitCode);
        Assert.Contains("Failed", run.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            $"✗ Publish | Failed | job {JobId} · Achievement 3 is missing a name.",
            StepRowText.FlatLines(run.Stderr));
    }

    // The terminal format's result names the job, so a failed publish at a terminal that can redraw leaves no Started row.
    [Fact]
    public async Task Command_WhenTheJobFailsAtATerminal_NamesTheJobOnlyInTheResult()
    {
        using var terminal = TestEnvironment.SimulateLiveTerminal();
        var handler = new CapturingHandler((HttpStatusCode.OK, Started), LastPublish("Failed"));

        var run = await RunAsync(
            new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1", "--output", "terminal");

        Assert.Equal(PublishCommandFactory.PublishFailedExitCode, run.ExitCode);
        Assert.Contains(JobId, run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Started", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_NoWait_ReturnsAtOnceWithTheCommandThatChecksIt()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK, Started);

        var run = await RunAsync(new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1", "--no-wait");

        Assert.Equal(0, run.ExitCode);
        Assert.Single(handler.Bodies);
        Assert.Equal("Running", JsonDocument.Parse(run.Stdout).RootElement.GetProperty("Status").GetString());
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                $"Publishing continues on the service. Check it with: xbox xbl config status --scid {Scid} " +
                    "--seller-id 1234567 --sandbox-id XDKS.1",
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    [Fact]
    public async Task Command_WhenTheTimeoutPasses_WritesNothingToStdoutAndExits4()
    {
        var handler = new CapturingHandler((HttpStatusCode.OK, Started), LastPublish("Running"));

        var run = await RunAsync(
            new Prompt(interactive: false), handler, "--sandbox-id", "XDKS.1", "--timeout", "30s");

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal(
            [
                $"✓ Publish | Started | job {JobId}",
                "· Wait | Up to 30 seconds | for the publish to finish",
                $"! Publish | Still running | Job {JobId} didn't finish within 30 seconds",
                "Publishing continues on the service. " +
                    $"Check it with: xbox xbl config status --scid {Scid} --seller-id 1234567 --sandbox-id XDKS.1",
            ],
            StepRowText.FlatLines(run.Stderr));
    }

    [Fact]
    public async Task Command_TitleWideWaitThatTimesOut_StillChecksTheSandboxes()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, Started),
            LastPublish("Running"),
            LastPublish("Running"),
            (HttpStatusCode.InternalServerError, """{"status":500,"title":"Internal Server Error"}"""));

        var run = await RunAsync(
            new Prompt(interactive: false), handler, "--scope", "title", "--confirm", "--timeout", "30s");

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Contains(
            $"! Publish | Still running | Job {JobId} didn't finish within 30 seconds\n" +
                "Publishing continues on the service. " +
                $"Check it with: xbox xbl config status --scid {Scid} --seller-id 1234567 --scope title",
            StepRowText.Flat(run.Stderr));
        Assert.EndsWith(TitleWidePublishHint.Unchecked + Environment.NewLine, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_WhenCanceledWhileWaiting_StopsWaitingAndExits4()
    {
        using var cancellation = new CancellationTokenSource();
        var jobs = new XboxPartnerJobDependencies(
            (_, cancellationToken) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(cancellationToken);
            },
            () => DateTimeOffset.UnixEpoch,
            TerminalPrompt.Default with { IsTerminal = () => false });

        var run = await RunAsync(
            new Prompt(interactive: false), new CapturingHandler(HttpStatusCode.OK, Started), jobs, [],
            cancellation.Token, ["--sandbox-id", "XDKS.1"]);

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Contains(
            $"! Publish | Stopped waiting | job {JobId}\n" +
                "Publishing continues on the service. Check it with: " +
                $"xbox xbl config status --scid {Scid} --seller-id 1234567 --sandbox-id XDKS.1",
            StepRowText.Flat(run.Stderr));
    }

    [Theory]
    [InlineData("--no-wait --timeout 10m", "--no-wait and --timeout cannot be combined.")]
    [InlineData("--validate-only --no-wait", "--validate-only starts no publish to wait for, so it can't be combined with --no-wait or --timeout.")]
    [InlineData("--validate-only --timeout 10m", "--validate-only starts no publish to wait for, so it can't be combined with --no-wait or --timeout.")]
    public void Parse_RejectsWaitOptionsThatDoNothing(string options, string error)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            $"xbl config publish --scid {Scid} --sandbox-id XDKS.1 {options}",
            Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, parseError => parseError.Message == error);
    }

    [Fact]
    public async Task RunAsync_CanceledAfterSending_SaysTheOutcomeIsUnknown()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new XboxPartnerHttpMessageHandler(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        (int exitCode, string stdout, string stderr) = await RunDirectAsync(handler, cancellationToken: cancellation.Token);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
        Assert.Empty(stdout);
        Assert.Collection(
            StepRowText.FlatLines(stderr),
            line => Assert.Matches("^· Correlation ID \\| [0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", line),
            line => Assert.Equal("! Publish | Outcome unknown | It is unknown whether the publish to XDKS.1 started", line),
            line => Assert.Equal(
                $"Don't resubmit it. Check with: xbox xbl config status --scid {Scid} --seller-id 12345 --sandbox-id XDKS.1", line));
    }

    [Fact]
    public async Task RunAsync_FailureThatNeverReachedTheService_PrintsNoCorrelationId()
    {
        var handler = new XboxPartnerHttpMessageHandler(() => throw new HttpRequestException(HttpRequestError.NameResolutionError, "no such host"));

        (int exitCode, _, string stderr) = await RunDirectAsync(handler);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
        Assert.DoesNotContain("x-ms-correlation-id", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_TimedOutAfterSending_SaysTheOutcomeIsUnknown()
    {
        var handler = new XboxPartnerHttpMessageHandler(() => throw new TaskCanceledException("timed out"));

        (int exitCode, _, string stderr) = await RunDirectAsync(handler);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
        Assert.Contains("Request timed out." + Environment.NewLine, stderr, StringComparison.Ordinal);
        Assert.Contains(
            "! Publish | Outcome unknown | It is unknown whether the publish to XDKS.1 started", StepRowText.Flat(stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_TitleWideTimedOutAfterSending_ChecksWithTheTitleScope()
    {
        using var client = CreateClient(new XboxPartnerHttpMessageHandler(() => throw new TaskCanceledException("timed out")));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = await PublishCommandFactory.RunAsync(
            client, 12345, Request("HIDDEN"), OutputOptions.Json, stdout, stderr, CancellationToken.None);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
        Assert.EndsWith(
            "! Publish | Outcome unknown | It is unknown whether the title-wide publish started\n" +
                $"Don't resubmit it. Check with: xbox xbl config status --scid {Scid} --seller-id 12345 --scope title",
            StepRowText.Flat(stderr.ToString()),
            StringComparison.Ordinal);
        Assert.DoesNotContain("Checking which sandboxes", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ValidateOnlyCanceled_StopsWithoutAnUnknownOutcome()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new XboxPartnerHttpMessageHandler(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        using var client = CreateClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PublishCommandFactory.RunAsync(
            client, 12345, Request("XDKS.1", validateOnly: true), OutputOptions.Json, stdout, stderr, cancellation.Token));

        Assert.Empty(stdout.ToString());
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public async Task Command_CanceledAfterSending_ExitsWithTheUnknownOutcome()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new XboxPartnerHttpMessageHandler(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = _ => CreateClient(handler);
        try
        {
            int exitCode = await Program.BuildRootCommand()
                .Parse(["xbl", "config", "publish", "--scid", Scid, "--seller-id", "1234567", "--sandbox-id", "XDKS.1"],
                    Program.NoResponseFileConfig)
                .InvokeAsync(cancellationToken: cancellation.Token);

            Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
            Assert.Contains(
                "It is unknown whether the publish to XDKS.1 started", StepRowText.Flat(stderr.ToString()), StringComparison.Ordinal);
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private const string RetailValidationWithWarning =
        """{"Status":"Succeeded","SourceVersion":"52","achievementChanges":{"added":["1","2"]},"ValidationResult":[{"Severity":"Warning","Error":"AchievementImageMissing","DocumentName":"achievements2017.xml","Message":"Achievement 3 has no image, so players see a placeholder until you upload one and publish again."}]}""";

    [Fact]
    public async Task Command_ValidateOnly_WritesEachDiagnosticAsARowAboveTheResult()
    {
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        var run = await RunAsync(
            new Prompt(interactive: false),
            new CapturingHandler(HttpStatusCode.OK, RetailValidationWithWarning) { ResolvedScid = Scid },
            "--sandbox-id", "RETAIL", "--validate-only", "--output", "terminal");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            string.Concat(
                new[]
                {
                    "! Validation  Warning: achievements2017.xml: Achievement 3 has no image, so players see a",
                    "              placeholder until you upload one and publish again. (AchievementImageMissing)",
                    "! This publish would add 2 achievements to RETAIL: 1, 2. Once they're live in RETAIL, achievements",
                    "  can't be removed, and their unlock rules and gamerscore can't change.",
                    string.Empty,
                }.Select(line => line + Environment.NewLine)),
            run.Stderr);
        Assert.Equal(
            string.Concat(
                new[]
                {
                    "● Validated   RETAIL                      Not published",
                    "  Version     52",
                    $"  Target      SCID {Scid}  seller 1234567",
                }.Select(line => line + Environment.NewLine)),
            run.Stdout);
    }

    [Fact]
    public async Task Command_ToRetailAnsweredYes_ShowsTheTargetOnceBeforeAsking()
    {
        var handler = new CapturingHandler(
            (HttpStatusCode.OK, RetailValidation),
            (HttpStatusCode.OK, """{"Status":"Running"}"""))
        {
            ResolvedScid = Scid,
        };

        var run = await RunAsync(new Prompt(interactive: true, "y"), handler, "--sandbox-id", "RETAIL", "--output", "terminal");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal(1, Occurrences(run.Stderr, "· Target"));
        Assert.InRange(
            run.Stderr.IndexOf("· Target", StringComparison.Ordinal),
            0,
            run.Stderr.IndexOf("Publish to RETAIL?", StringComparison.Ordinal));
        Assert.Contains($"Target | SCID {Scid}", StepRowText.Flat(run.Stdout), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_AnsweredYes_NamesTheConfigurationItUsedInTheResult()
    {
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));
        var handler = new CapturingHandler(HttpStatusCode.OK, """{"Status":"Success","SourceVersion":"52"}""")
        {
            ResolvedScid = Scid,
        };

        var run = await RunAsync(
            new Prompt(interactive: true, "y"), handler,
            "--sandbox-id", "CERT", "--source-sandbox-id", "XDKS.1", "--output", "terminal");

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("· Target", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(
            string.Concat(
                new[]
                {
                    "● Published   CERT                        from XDKS.1 · version 52",
                    $"  Target      SCID {Scid}  seller 1234567",
                }.Select(line => line + Environment.NewLine)),
            run.Stdout);
    }

    [Fact]
    public async Task Command_AnsweredYes_WithJson_WritesTheTargetOnStderr()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK, """{"Status":"Success","SourceVersion":"52"}""")
        {
            ResolvedScid = Scid,
        };

        var run = await RunAsync(new Prompt(interactive: true, "y"), handler, "--sandbox-id", "CERT", "--output", "json");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains($"· Target | SCID {Scid} | seller 1234567", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
        Assert.DoesNotContain("Target", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Command_AnsweredYes_WhenTheWaitTimesOut_WritesTheTargetThenTheJobThenWhyItEnded()
    {
        using var terminal = TestEnvironment.SimulateLiveTerminal();
        var handler = new CapturingHandler((HttpStatusCode.OK, Started), LastPublish("Running")) { ResolvedScid = Scid };

        var run = await RunAsync(
            new Prompt(interactive: true, "y"), handler, "--sandbox-id", "CERT", "--timeout", "30s", "--output", "terminal");

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        int target = run.Stderr.IndexOf($"· Target      SCID {Scid}  seller 1234567", StringComparison.Ordinal);
        int job = run.Stderr.IndexOf($"✓ Publish     Started                     job {JobId}", StringComparison.Ordinal);
        int ended = run.Stderr.IndexOf("Publish     Still running", StringComparison.Ordinal);
        Assert.True(target >= 0 && target < job && job < ended, run.Stderr);
    }

    [Fact]
    public async Task Command_AnsweredYes_WhenCanceledWhileWaiting_WritesTheTargetOnStderr()
    {
        using var cancellation = new CancellationTokenSource();
        var jobs = new XboxPartnerJobDependencies(
            (_, cancellationToken) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(cancellationToken);
            },
            () => DateTimeOffset.UnixEpoch,
            TerminalPrompt.Default with { IsTerminal = () => false });

        var run = await RunAsync(
            new Prompt(interactive: true, "y"), new CapturingHandler(HttpStatusCode.OK, Started) { ResolvedScid = Scid },
            jobs, [], cancellation.Token, ["--sandbox-id", "CERT", "--output", "terminal"]);

        Assert.Equal(PublishCommandFactory.PublishNotFinishedExitCode, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Contains($"· Target | SCID {Scid} | seller 1234567", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    private static XboxLivePublishRequest Request(
        string sandbox,
        string? source = null,
        bool validateOnly = false,
        ulong? configSet = null,
        bool republish = false)
    {
        return new XboxLivePublishRequest(Guid.Parse(Scid), sandbox, source ?? sandbox, validateOnly, configSet, republish);
    }

    private static string[] Lines(StringWriter writer) =>
        writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static string[] Lines(string text) =>
        text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunDirectAsync(
        string response,
        HttpStatusCode status = HttpStatusCode.OK,
        string sandbox = "XDKS.1",
        bool validateOnly = false)
    {
        using var client = CreateClient(new CapturingHandler(status, response));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = await PublishCommandFactory.RunAsync(
            client,
            12345,
            Request(sandbox, "XDKS.1", validateOnly: validateOnly),
            OutputOptions.Json,
            stdout,
            stderr,
            CancellationToken.None);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunDirectAsync(
        HttpMessageHandler handler,
        CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = await PublishCommandFactory.RunAsync(
            client, 12345, Request("XDKS.1"), OutputOptions.Json, stdout, stderr, cancellationToken);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static Task<CommandRun> RunAsync(Prompt prompt, params string[] options) =>
        RunAsync(prompt, [], options);

    private static Task<CommandRun> RunAsync(Prompt prompt, string[] globalOptions, params string[] options) =>
        RunAsync(prompt, globalOptions, CancellationToken.None, options);

    private static Task<CommandRun> RunAsync(
        Prompt prompt,
        string[] globalOptions,
        CancellationToken cancellationToken,
        params string[] options) =>
        RunAsync(prompt, new CapturingHandler(HttpStatusCode.OK, """{"Status":"Running"}"""), globalOptions, cancellationToken, options);

    private static Task<CommandRun> RunAsync(Prompt prompt, CapturingHandler handler, params string[] options) =>
        RunAsync(prompt, handler, [], CancellationToken.None, options);

    private static Task<CommandRun> RunAsync(
        Prompt prompt,
        CapturingHandler handler,
        string[] globalOptions,
        CancellationToken cancellationToken,
        string[] options) =>
        RunAsync(prompt, handler, new FakeClock().Dependencies, globalOptions, cancellationToken, options);

    private static async Task<CommandRun> RunAsync(
        Prompt prompt,
        CapturingHandler handler,
        XboxPartnerJobDependencies jobs,
        string[] globalOptions,
        CancellationToken cancellationToken,
        string[] options)
    {
        (int exitCode, string stdout, string stderr) = await InvokeAsync(
            prompt, handler, globalOptions, cancellationToken, options, jobs);
        return new CommandRun(exitCode, stdout, stderr, handler);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> InvokeAsync(
        Prompt prompt,
        HttpMessageHandler handler,
        string[] globalOptions,
        CancellationToken cancellationToken,
        string[] options,
        XboxPartnerJobDependencies? jobs = null)
    {
        jobs ??= new FakeClock().Dependencies;
        RootCommand root = Program.BuildRootCommand();
        Command config = root.Subcommands.Single(command => command.Name == "xbl")
            .Subcommands.Single(command => command.Name == "config");
        config.Subcommands.Remove(config.Subcommands.Single(command => command.Name == "publish"));
        config.Subcommands.Add(PublishCommandFactory.Create(prompt.Dependencies, jobs));
        CommandErrorBoundary.Install(root);

        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = configuration => CreateClient(handler);
        try
        {
            string[] args =
            [
                .. globalOptions,
                "xbl", "config", "publish",
                .. options.Contains("--title-id") || options.Contains("account") ? Array.Empty<string>() : ["--scid", Scid],
                "--seller-id", "1234567",
                .. options,
                .. options.Contains("--output") ? Array.Empty<string>() : ["--output", "json"],
            ];
            int exitCode = await root.Parse(args, Program.NoResponseFileConfig)
                .InvokeAsync(cancellationToken: cancellationToken);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static XboxPartnerClient CreateClient(HttpMessageHandler handler) =>
        new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XboxPartner:BaseUrl"] = "http://localhost:8080",
                    ["XboxPartner:TimeoutSeconds"] = "10",
                })
                .Build(),
            new HttpClient(handler),
            () => Task.FromResult<string?>("caller-token"));

    private sealed record CommandRun(int ExitCode, string Stdout, string Stderr, CapturingHandler Handler);

    /// <summary>A clock that moves forward by each delay instead of waiting.</summary>
    private sealed class FakeClock
    {
        private DateTimeOffset _now = new(2026, 11, 14, 0, 0, 0, TimeSpan.Zero);

        public XboxPartnerJobDependencies Dependencies => new(
            (delay, _) =>
            {
                _now += delay;
                return Task.CompletedTask;
            },
            () => _now,
            TerminalPrompt.Default with { IsTerminal = () => false });
    }

    private sealed class Prompt(bool interactive, string? answer = null, ManualResetEventSlim? blockUntil = null)
    {
        public int Reads { get; private set; }

        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TerminalPrompt Dependencies => new(
            () => interactive,
            () =>
            {
                Reads++;
                Asked.TrySetResult();
                // Abandoned by the prompt on cancellation, like a console read, until the test releases it.
                blockUntil?.Wait(TimeSpan.FromSeconds(30));

                return answer;
            },
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));
    }

    /// <summary>A response that makes <see cref="CapturingHandler"/> drop the connection instead.</summary>
    private const string DroppedConnection = "<dropped connection>";

    /// <summary>
    /// Answers a title-wide publish's requests: the publish, the ALL draft (a 404 when <c>null</c>), the
    /// configuration list, and each published sandbox's copies (none when it has no entry in <see cref="Copies"/>).
    /// </summary>
    private sealed class TitleWideHandler(
        (string Name, string Content)[]? draft,
        bool documentsFail = false) : HttpMessageHandler
    {
        public Dictionary<string, (string Name, string Content)[]> Copies { get; } = [];

        public string PublishResponse { get; init; } = """{"Status":"Running","SourceVersion":"30"}""";

        /// <summary>The SCID every response names as the one it used, as a response to a title ID does.</summary>
        public string ResolvedScid { get; init; } = "22222222-3333-4444-5555-666666666666";

        public List<string> Paths { get; } = [];

        public List<(string Path, string Body)> Requests { get; } = [];

        public List<string> PublishBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            HttpResponseMessage response;
            lock (Requests)
            {
                // The hint reads sandboxes concurrently.
                Paths.Add(path);
                Requests.Add((path, body));
                response = Respond(path, body);
            }

            response.Headers.Add("X-XboxPartner-Scid", ResolvedScid);
            return response;
        }

        private HttpResponseMessage Respond(string path, string body)
        {
            switch (path)
            {
                case "/xboxpartner/v1/xboxlive/documents":
                    if (documentsFail)
                    {
                        return Json(HttpStatusCode.InternalServerError, """{"status":500,"title":"Internal Server Error"}""");
                    }

                    using (JsonDocument query = JsonDocument.Parse(body))
                    {
                        string sandbox = query.RootElement.GetProperty("sandbox").GetString()!;
                        // Versions come from one sequence shared across sets, so the ALL draft is never at the
                        // version the publish names, which is HIDDEN's.
                        bool versioned = query.RootElement.TryGetProperty("version", out JsonElement version) &&
                            version.ValueKind != JsonValueKind.Null;
                        (string, string)[]? documents = sandbox == "ALL"
                            ? (versioned ? null : draft)
                            : Copies.GetValueOrDefault(sandbox, []);
                        return documents is null
                            ? Json(HttpStatusCode.NotFound, """{"status":404,"title":"Not Found"}""")
                            : Archive(documents, query.RootElement.GetProperty("view").GetString()!);
                    }

                case "/xboxpartner/v1/xboxlive/configurations":
                    return Json(HttpStatusCode.OK,
                        """{"configurations":[{"sandbox":"XDKS.1","hasPublishedConfiguration":true},{"sandbox":"TESTSB.42","hasPublishedConfiguration":false},{"sandbox":"HIDDEN","hasPublishedConfiguration":true},{"sandbox":"RETAIL","hasPublishedConfiguration":true}]}""");
                case "/xboxpartner/v1/xboxlive/publish":
                    PublishBodies.Add(body);
                    return Json(HttpStatusCode.OK, PublishResponse);
                default:
                    throw new InvalidOperationException($"Unexpected request to {path}.");
            }
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static HttpResponseMessage Archive((string Name, string Content)[] documents, string view)
        {
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, string content) in documents)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(content);
                }
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(stream.ToArray()) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"etag\"");
            response.Headers.Add("X-Version", "7");
            response.Headers.Add("X-Document-View", view);
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
            return response;
        }
    }

    /// <summary>Answers each request with the next response, repeating the last one.</summary>
    private sealed class CapturingHandler(params (HttpStatusCode Status, string Response)[] responses)
        : HttpMessageHandler
    {
        public CapturingHandler(HttpStatusCode status, string response)
            : this((status, response))
        {
        }

        public List<string> Bodies { get; } = [];

        public List<string> Paths { get; } = [];

        public string? RequestBody => Bodies.Count == 0 ? null : Bodies[^1];

        /// <summary>The SCID each response names as the one it used, as a response to a title ID does.</summary>
        public string? ResolvedScid { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));
            (HttpStatusCode status, string response) = responses[Math.Min(Bodies.Count, responses.Length) - 1];
            if (response == DroppedConnection)
            {
                throw new HttpRequestException("The connection was reset.");
            }

            var message = new HttpResponseMessage(status)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json"),
            };
            if (ResolvedScid is not null)
            {
                message.Headers.Add("X-XboxPartner-Scid", ResolvedScid);
                message.Headers.Add("X-XboxPartner-Seller-Id", "1234567");
            }

            return message;
        }
    }
}
