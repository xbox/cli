// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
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
public sealed class ConfigRestoreCommandTests
{
    private const string ScidText = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private static readonly Guid Scid = Guid.Parse(ScidText);

    private static readonly byte[] AchievementsOld = Utf8("<Achievements>\n  <Achievement Id=\"1\" Old=\"true\" />\n</Achievements>\n");
    private static readonly byte[] AchievementsLive = Utf8("<Achievements>\n  <Achievement Id=\"1\" />\n</Achievements>\n");
    private static readonly byte[] AchievementsDraft = Utf8("<Achievements>\n  <Achievement Id=\"1\" />\n  <Achievement Id=\"7\" />\n</Achievements>\n");
    private static readonly byte[] LeaderboardsOld = Utf8("<Leaderboards Old=\"true\" />\n");
    private static readonly byte[] Leaderboards = Utf8("<Leaderboards />\n");
    private static readonly byte[] Sets = Utf8("<Sets />\n");
    private static readonly byte[] Presence = Utf8("<Presence />\n");
    private static readonly byte[] DataPlatformLive = Utf8("<DataPlatform Version=\"1\" />\n");
    private static readonly byte[] DataPlatformDraft = Utf8("<DataPlatform Version=\"2\" />\n");
    private static readonly byte[] ProductDeveloper = Utf8("<ProductDeveloper />\n");
    private static readonly byte[] ProductDeveloperOld = Utf8("<ProductDeveloper Old=\"1\" />\n");
    private static readonly byte[] TitlePriv = Utf8("<TitlePrivileges />\n");
    private static readonly byte[] Localization = Utf8("<Localization />\n");
    private static readonly byte[] RelyingParty = Utf8("<RelyingParty />\n");
    private static readonly byte[] RelyingPartyOld = Utf8("<RelyingParty Old=\"1\" />\n");

    // A published document that is UTF-8 bytes declaring UTF-16, as XBOX services still serve some.
    private static readonly byte[] TitleNamesOld = Utf8("<?xml version=\"1.0\" encoding=\"utf-16\"?>\n<Names>\n  <Name>Nod Arena</Name>\n</Names>\n");
    private static readonly byte[] TitleNamesDraft = Utf8("<?xml version=\"1.0\" encoding=\"utf-16\"?>\n<Names>\n  <Name>Nod Arène</Name>\n</Names>\n");

    private static readonly string Undo55 = $"{CliIdentity.CommandName} xbl config restore --version 55 --seller-id 12345 --scid {ScidText} --sandbox-id XDKS.1";
    private static readonly string Undo55All = $"{Undo55} --feature achievements2017.xml --feature leaderboards.xml --feature titlename-localization.xml";

    [Fact]
    public async Task AnEarlierPublishedVersion_IsSavedFromItsSourceCopies_WithTheDraftsETag()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48));

        Assert.Equal(0, exitCode);
        JsonElement commit = Assert.Single(service.Bodies("commit"));
        Assert.Equal("sandbox", commit.GetProperty("documentType").GetString());
        Assert.Equal(ScidText, commit.GetProperty("scid").GetString());
        Assert.Equal("XDKS.1", commit.GetProperty("sandbox").GetString());
        Assert.False(commit.GetProperty("validateOnly").GetBoolean());
        Assert.False(commit.GetProperty("force").GetBoolean());
        Assert.Equal("\"etag-55\"", commit.GetProperty("eTag").GetString());
        Assert.Equal("Restore version 48", commit.GetProperty("message").GetString());

        // The source copies' bytes, unchanged, including one declaring UTF-16. No title, internal, or transformed documents.
        Dictionary<string, byte[]> saved = Documents(commit);
        Assert.Equal(["achievements2017.xml", "leaderboards.xml", "titlename-localization.xml"], saved.Keys.Order());
        Assert.Equal(AchievementsOld, saved["achievements2017.xml"]);
        Assert.Equal(LeaderboardsOld, saved["leaderboards.xml"]);
        Assert.Equal(TitleNamesOld, saved["titlename-localization.xml"]);

        // Version 48 isn't in the draft, so it's read from the published view.
        JsonElement probe = Assert.Single(service.Bodies("documents"), body => body.GetProperty("version").ValueKind == JsonValueKind.Null);
        JsonElement[] reads = [.. service.Bodies("documents").Where(body => body.GetProperty("version").ValueKind != JsonValueKind.Null)];
        Assert.Equal(["working", "published"], reads.Select(body => body.GetProperty("view").GetString()));
        Assert.All(reads, body => Assert.Equal("XDKS.1", body.GetProperty("sandbox").GetString()));
        Assert.All(reads, body => Assert.Equal(48UL, body.GetProperty("version").GetUInt64()));
        Assert.Equal("working", probe.GetProperty("view").GetString());
        Assert.Equal(JsonValueKind.Null, probe.GetProperty("version").ValueKind);
        Assert.Equal([ConfigRestoreCommandFactory.ETagProbe], probe.GetProperty("documents").EnumerateArray().Select(name => name.GetString()));

        using JsonDocument json = JsonDocument.Parse(stdout);
        JsonElement root = json.RootElement;
        Assert.Equal(48UL, root.GetProperty("version").GetUInt64());
        Assert.False(root.GetProperty("validateOnly").GetBoolean());
        Assert.Equal(["achievements2017.xml", "leaderboards.xml", "titlename-localization.xml"], Strings(root.GetProperty("restored")));
        Assert.Equal(["sets.xml"], Strings(root.GetProperty("kept")));
        Assert.Equal("draft", root.GetProperty("changes").GetProperty("old").GetProperty("view").GetString());
        Assert.Equal(55UL, root.GetProperty("changes").GetProperty("old").GetProperty("version").GetUInt64());
        Assert.Equal("published", root.GetProperty("changes").GetProperty("new").GetProperty("view").GetString());
        Assert.Equal(48UL, root.GetProperty("changes").GetProperty("new").GetProperty("version").GetUInt64());
        Assert.True(root.GetProperty("result").GetProperty("Committed").GetBoolean());
        Assert.Equal(Undo55All, root.GetProperty("undo").GetString());

        Assert.Contains("Not restored: dataplatformconfig.xml. Title documents are saved in the title's draft, so restoring the XDKS.1 draft doesn't change them.", stderr, StringComparison.Ordinal);
        Assert.Contains("Kept in the draft: sets.xml. Version 48 doesn't have it, and a save can't remove a document.", stderr, StringComparison.Ordinal);
        Assert.Contains("· Next | xbox xbl config publish", StepRowText.Flat(stderr), StringComparison.Ordinal);
        Assert.EndsWith($"Undo: {Undo55All}{Environment.NewLine}", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Can't be undone", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidateOnly_ListsWhatWouldChange_AndSavesNothing()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48, validateOnly: true));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(service.Bodies("documents"), body => body.GetProperty("version").ValueKind == JsonValueKind.Null);
        JsonElement commit = Assert.Single(service.Bodies("commit"));
        Assert.True(commit.GetProperty("validateOnly").GetBoolean());
        Assert.Equal(JsonValueKind.Null, commit.GetProperty("eTag").ValueKind);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.True(json.RootElement.GetProperty("validateOnly").GetBoolean());
        Assert.Equal(["sets.xml"], Strings(json.RootElement.GetProperty("kept")));
        Assert.False(json.RootElement.TryGetProperty("undo", out _));
        Assert.Contains("Kept in the draft: sets.xml.", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("· Next", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Undo:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidationErrors_ExitOne_WithNoUndo()
    {
        var service = new FakeService
        {
            CommitResponse = """{"ValidationInfo":[{"Severity":"Error","DocumentName":"achievements2017.xml","Error":"NamespaceDocTypeMismatch","Message":"Mismatch."}],"CanCommit":false,"Committed":false}""",
        };

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48, validateOnly: true));

        Assert.Equal(1, exitCode);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.False(json.RootElement.GetProperty("result").GetProperty("CanCommit").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("undo", out _));
        Assert.Contains("✗ Validation | Rejected | XBOX services can't save these documents", StepRowText.Flat(stderr), StringComparison.Ordinal);
        Assert.Contains("achievements2017.xml", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLiveVersion_IsReadFromItsSourceCopies_AtThatVersion()
    {
        var service = new FakeService();

        var (exitCode, stdout, _) = await RunAsync(service, Request(52));

        Assert.Equal(0, exitCode);
        JsonElement download = service.Bodies("documents").Single(body => body.GetProperty("view").GetString() == "published");
        Assert.Equal(52UL, download.GetProperty("version").GetUInt64());
        Assert.Equal(["source-achievements2017.xml"], Strings(download.GetProperty("documents")));
        Assert.Equal(AchievementsLive, Assert.Single(Documents(Assert.Single(service.Bodies("commit")))).Value);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Equal(["sets.xml", "titlename-localization.xml"], Strings(json.RootElement.GetProperty("kept")));
    }

    [Fact]
    public async Task APublishedDownloadThatDoesntMatchTheStatus_SavesNothing()
    {
        var service = new FakeService { CorruptDownloads = true };

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(service, Request(52)));

        Assert.Contains("The download of achievements2017.xml doesn't match XDKS.1 published version 52: its hash differs.", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("commit", service.Routes);
    }

    [Fact]
    public async Task AnEarlierDraftVersion_LeavesTheTitleDocumentsOut()
    {
        var service = new FakeService();

        var (exitCode, _, stderr) = await RunAsync(service, Request(50));

        Assert.Equal(0, exitCode);
        Assert.Equal(["achievements2017.xml"], Documents(Assert.Single(service.Bodies("commit"))).Keys);
        Assert.Contains("Not compared: dataplatformconfig.xml.", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Not restored", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDraftsOwnVersion_HasNothingToRestore()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(55));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("documents", service.Routes);
        Assert.DoesNotContain("commit", service.Routes);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Empty(json.RootElement.GetProperty("restored").EnumerateArray());
        Assert.False(json.RootElement.TryGetProperty("result", out _));
        Assert.Contains(
            "· Restore | Nothing to restore | The XDKS.1 draft already has version 55's documents", StepRowText.Flat(stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDraftsOwnVersion_IsHeadedAsUnchanged()
    {
        var (exitCode, stdout, _) = await RunAsync(new FakeService(), Request(55), OutputOptions.TerminalOutput(TerminalView.Rendered));

        Assert.Equal(0, exitCode);
        Assert.StartsWith("● Unchanged | Version 55 | Nothing to restore", StepRowText.Flat(stdout), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyTitleDocumentsDiffering_IsntReportedAsAlreadyRestored()
    {
        var service = new FakeService();

        var (exitCode, _, stderr) = await RunAsync(service, Request(48, features: ["dataplatformconfig"]));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("commit", service.Routes);
        Assert.Contains("Not restored: dataplatformconfig.xml.", stderr, StringComparison.Ordinal);
        Assert.EndsWith("· Restore | Nothing restored", StepRowText.Flat(stderr), StringComparison.Ordinal);
        Assert.DoesNotContain("already has", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADraftSavedWhileItWasRead_IsNotOverwritten()
    {
        var service = new FakeService { ProbeVersion = 56 };

        var (exitCode, _, stderr) = await RunAsync(service, Request(48));

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("commit", service.Routes);
        Assert.Contains(
            "✗ Restore | Not saved | The XDKS.1 draft changed while it was read: it's version 56 now, not 55\n" +
                "Nothing was saved. Run the command again.",
            StepRowText.Flat(stderr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Feature_RestoresOnlyItsDocuments_AndTheUndoKeepsIt()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48, features: ["achievements2017"]));

        Assert.Equal(0, exitCode);
        Assert.Equal(["achievements2017.xml"], Documents(Assert.Single(service.Bodies("commit"))).Keys);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Empty(json.RootElement.GetProperty("kept").EnumerateArray());
        Assert.Equal($"{Undo55} --feature achievements2017.xml", json.RootElement.GetProperty("undo").GetString());
        Assert.DoesNotContain("Kept", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFeatureMatchingNothing_SavesNothing()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48, features: ["achievements2017", "stats"]));

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.DoesNotContain("commit", service.Routes);
        Assert.Contains("--feature 'stats' matches no compared document.", stderr, StringComparison.Ordinal);
        Assert.Contains(
            "✗ Restore | Nothing restored | A --feature matches no document\nCheck each --feature against 'config diff', or remove it.",
            StepRowText.Flat(stderr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheTitleScope_SavesToTheTitlesDraft()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(57, XboxLiveScope.Title, sandbox: null));

        Assert.Equal(0, exitCode);
        JsonElement commit = Assert.Single(service.Bodies("commit"));
        Assert.Equal("ALL", commit.GetProperty("sandbox").GetString());
        Assert.Equal("\"etag-60\"", commit.GetProperty("eTag").GetString());
        Assert.Equal(ProductDeveloperOld, Assert.Single(Documents(commit), document => document.Key == "productdeveloper.xml").Value);
        Assert.Equal(DataPlatformLive, Assert.Single(Documents(commit), document => document.Key == "dataplatformconfig.xml").Value);
        Assert.All(service.Bodies("documents"), body => Assert.Equal("ALL", body.GetProperty("sandbox").GetString()));
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Equal(["productdeveloper.xml", "dataplatformconfig.xml"], Strings(json.RootElement.GetProperty("restored")));
        string undo = $"{CliIdentity.CommandName} xbl config restore --version 60 --seller-id 12345 --scope title --scid {ScidText} --feature productdeveloper.xml --feature dataplatformconfig.xml";
        Assert.Equal(undo, json.RootElement.GetProperty("undo").GetString());
        Assert.Contains("· Next | xbox xbl config status --scope title", StepRowText.Flat(stderr), StringComparison.Ordinal);
        Assert.DoesNotContain("Not restored", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheTitlesLiveVersion_RestoresItsSandboxPublishDocumentsFromTheirSourceCopies()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(58, XboxLiveScope.Title, sandbox: null, features: ["dataplatformconfig", "Privileges"]));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("matches no compared document", stderr, StringComparison.Ordinal);
        JsonElement commit = Assert.Single(service.Bodies("commit"));
        Dictionary<string, byte[]> saved = Documents(commit);
        Assert.Equal(["dataplatformconfig.xml", "titlepriv.xml"], saved.Keys.Order());
        Assert.Equal(DataPlatformLive, saved["dataplatformconfig.xml"]);
        Assert.Equal(TitlePriv, saved["titlepriv.xml"]);
        Assert.Contains(service.Bodies("documents"), body =>
            body.GetProperty("sandbox").GetString() == "HIDDEN" && body.GetProperty("view").GetString() == "published");
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Equal($"{CliIdentity.CommandName} xbl config restore --version 60 --seller-id 12345 --scope title --scid {ScidText} --feature dataplatformconfig.xml", json.RootElement.GetProperty("undo").GetString());
        Assert.Contains("Can't be undone: titlepriv.xml.", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASandboxRestore_StillLeavesTheTitlesDraftAlone()
    {
        var service = new FakeService();

        await RunAsync(service, Request(48));

        Assert.DoesNotContain(service.Bodies("documents"), body => body.GetProperty("sandbox").GetString() is "ALL" or "HIDDEN");
        Assert.DoesNotContain("dataplatformconfig.xml", Documents(Assert.Single(service.Bodies("commit"))).Keys);
    }

    [Fact]
    public async Task TheAccountScope_SavesToTheAccountsDraft()
    {
        var service = new FakeService();

        var (exitCode, stdout, _) = await RunAsync(service, Request(7, XboxLiveScope.Account, sandbox: null));

        Assert.Equal(0, exitCode);
        JsonElement commit = Assert.Single(service.Bodies("commit"));
        Assert.Equal("account", commit.GetProperty("documentType").GetString());
        Assert.Equal(JsonValueKind.Null, commit.GetProperty("scid").ValueKind);
        Assert.Equal(JsonValueKind.Null, commit.GetProperty("sandbox").ValueKind);
        Assert.Equal(RelyingPartyOld, Assert.Single(Documents(commit)).Value);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Equal(
            $"{CliIdentity.CommandName} xbl config restore --version 9 --seller-id 12345 --scope account --feature relyingparty.xml",
            json.RootElement.GetProperty("undo").GetString());
    }

    [Fact]
    public async Task AVersionThatDoesntExist_SavesNothing()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(99));

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.DoesNotContain("commit", service.Routes);
        Assert.Contains("Version 99 wasn't found in XDKS.1's draft or published versions.", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Table_HasARowForEachDocumentRestoredOrKept()
    {
        var service = new FakeService();
        var output = OutputOptions.Table(ConfigRestoreCommandFactory.RestoreTableView);

        var (exitCode, stdout, _) = await RunAsync(service, Request(48), output);

        Assert.Equal(0, exitCode);
        string[] lines = stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("FEATURE", lines[0], StringComparison.Ordinal);
        Assert.Contains("ACTION", lines[0], StringComparison.Ordinal);
        Assert.Equal(6, lines.Length);
        Assert.Contains(lines, line => line.Contains("sets.xml", StringComparison.Ordinal) && line.TrimEnd().EndsWith("keep", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("achievements2017.xml", StringComparison.Ordinal) && line.TrimEnd().EndsWith("restore", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("dataplatformconfig.xml", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Table_OfARejectedSave_HasNoRows()
    {
        var service = new FakeService
        {
            CommitResponse = """{"ValidationInfo":[{"Severity":"Error","DocumentName":"achievements2017.xml","Error":"NamespaceDocTypeMismatch","Message":"Mismatch."}],"CanCommit":false,"Committed":false}""",
        };

        var (exitCode, stdout, _) = await RunAsync(service, Request(48), OutputOptions.Table(ConfigRestoreCommandFactory.RestoreTableView));

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
    }

    [Fact]
    public void UndoCommand_NamesTheSellerAndEachDocument_Quoted()
    {
        var request = new ConfigRestoreCommandFactory.ConfigRestoreRequest(
            XboxLiveScope.Sandbox, Scid, "XDKS.1", 52, ["Achievements 2017"], "Roll back", true);

        Assert.Equal(
            $"{CliIdentity.CommandName} xbl config restore --version 55 --seller-id 1234567 --scid {ScidText} " +
            $"--sandbox-id {ShellQuoting.Quote("XDKS.1")} --feature {ShellQuoting.Quote("my achievements.xml")}",
            ConfigRestoreCommandFactory.UndoCommand("", request, 55, 1234567, ["my achievements.xml"]));
    }

    [Theory]
    [InlineData("xbl config restore --version live --scid " + ScidText, "'live' isn't a version number. Run 'xbox xbl config status'")]
    [InlineData("xbl config restore --version 0 --scid " + ScidText, "'0' isn't a version number.")]
    public void Options_RejectAnIncompleteRestore(string command, string expected)
    {
        var errors = Program.BuildRootCommand().Parse(command, Program.NoResponseFileConfig).Errors;

        Assert.Contains(errors, error => error.Message.Contains(expected.Replace("'xbox ", $"'{CliIdentity.CommandName} ", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Action_RefersTitleSandboxesToTheTitleScope()
    {
        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["xbl", "config", "restore", "--version", "52", "--seller-id", "1234567", "--scid", ScidText, "--sandbox-id", "ALL"],
            new RoutingHttpHandler(_ => throw new InvalidOperationException("No request is expected.")));

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.Contains(
            "ALL holds the title's configuration, not one sandbox's. Use --scope title instead of --sandbox-id ALL.",
            stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADocumentTheDraftDidntHave_IsRestoredButCantBeUndone()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(46));

        Assert.Equal(0, exitCode);
        Assert.Equal(["achievements2017.xml", "presence.xml"], Documents(Assert.Single(service.Bodies("commit"))).Keys.Order());
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.Equal($"{Undo55} --feature achievements2017.xml", json.RootElement.GetProperty("undo").GetString());
        Assert.Contains(
            "Can't be undone: presence.xml. The draft doesn't have it, and a save can't remove a document.",
            stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidateOnly_NamesWhatCantBeUndone()
    {
        var (exitCode, _, stderr) = await RunAsync(new FakeService(), Request(46, validateOnly: true));

        Assert.Equal(0, exitCode);
        Assert.Contains("Can't be undone: presence.xml.", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARestoreOfOnlyNewDocuments_HasNoUndo()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(46, features: ["presence"]));

        Assert.Equal(0, exitCode);
        using JsonDocument json = JsonDocument.Parse(stdout);
        Assert.False(json.RootElement.TryGetProperty("undo", out _));
        Assert.Contains("Can't be undone: presence.xml.", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Undo:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Action_RestoresThroughTheCommandLine_AsATable()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await InvokeAsync(
            ["xbl", "config", "restore", "--version", "48", "--seller-id", "1234567", "--scid", ScidText, "--sandbox-id", "XDKS.1",
             "--message", "Roll back", "--output", "table"],
            service.CreateHandler());

        Assert.Equal(0, exitCode);
        Assert.StartsWith("FEATURE", stdout, StringComparison.Ordinal);
        Assert.Equal("Roll back", Assert.Single(service.Bodies("commit")).GetProperty("message").GetString());
        Assert.Contains($"Undo: {Undo55All.Replace("--seller-id 12345", "--seller-id 1234567", StringComparison.Ordinal)}", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASaveWhoseOutcomeIsUnknown_ExitsThree_AndSaysNotToResubmit()
    {
        var service = new FakeService { CommitStatus = HttpStatusCode.InternalServerError };

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48));

        Assert.Equal(3, exitCode);
        Assert.Empty(stdout);
        Assert.Contains(
            "! Restore | Outcome unknown | It is unknown whether the documents were restored\n" +
                $"Don't resubmit them. Check with: {CliIdentity.CommandName} xbl config status --seller-id 12345 --scid {ScidText} --sandbox-id XDKS.1",
            StepRowText.Flat(stderr),
            StringComparison.Ordinal);
        Assert.DoesNotContain("Undo:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASaveRefusedBecauseTheDraftChanged_ExitsOne()
    {
        var service = new FakeService { CommitStatus = HttpStatusCode.Conflict };

        var (exitCode, _, stderr) = await RunAsync(service, Request(48));

        Assert.Equal(1, exitCode);
        Assert.Contains(
            "✗ Restore | Not saved | The XDKS.1 draft changed after it was read\nNothing was saved. Run the command again.",
            StepRowText.Flat(stderr),
            StringComparison.Ordinal);
        Assert.DoesNotContain("ETag", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("resubmit", stderr, StringComparison.Ordinal);
    }
    [Fact]
    public async Task ARestoreByTitleId_ToSharedConfiguration_IsRefusedWithoutATerminal()
    {
        var service = new FakeService { SharedConfiguration = true };
        var refuse = new TerminalPrompt(
            () => false,
            () => throw new InvalidOperationException("Unexpected prompt."),
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));

        var (exitCode, stdout, stderr) = await RunAsync(service, Request(48) with { Scid = null, TitleId = "1234ABCD" }, sharedConfirmation: refuse);

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        JsonElement commit = Assert.Single(service.Bodies("commit"));
        Assert.Equal("1234ABCD", commit.GetProperty("titleId").GetString());
        Assert.Contains("is shared by 1 bound title: 1234ABCE.", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("· Next", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARestoreByTitleId_ToSharedConfiguration_SavesOnceConfirmed_AndTheUndoNamesTheTitle()
    {
        var service = new FakeService { SharedConfiguration = true };
        var confirm = new TerminalPrompt(() => true, () => "y", (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));

        var (exitCode, _, stderr) = await RunAsync(service, Request(48) with { Scid = null, TitleId = "1234ABCD" }, sharedConfirmation: confirm);

        Assert.Equal(0, exitCode);
        Assert.Equal(2, service.Bodies("commit").Count);
        Assert.True(service.Bodies("commit")[1].GetProperty("allowSharedConfiguration").GetBoolean());
        Assert.Contains($"· Target | SCID {ScidText} | seller 12345 · title 1234ABCD", StepRowText.Flat(stderr), StringComparison.Ordinal);
        Assert.Contains("Undo: ", stderr, StringComparison.Ordinal);
        Assert.Contains("--title-id 1234ABCD --sandbox-id XDKS.1", stderr, StringComparison.Ordinal);
    }
    [Fact]
    public async Task ARestoreByTitleId_ConfirmedForSharedConfiguration_NamesTheTargetInTheResult()
    {
        var service = new FakeService { SharedConfiguration = true };
        var confirm = new TerminalPrompt(() => true, () => "y", (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));

        var (exitCode, stdout, stderr) = await RunAsync(
            service,
            Request(48) with { Scid = null, TitleId = "1234ABCD" },
            OutputOptions.TerminalOutput(TerminalView.Rendered),
            sharedConfirmation: confirm);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("Target", stderr, StringComparison.Ordinal);
        Assert.Contains($"Target | SCID {ScidText} | seller 12345 · title 1234ABCD", StepRowText.Flat(stdout), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARestoreByTitleId_ThatDoesntAsk_NamesTheTargetInTheResult()
    {
        var service = new FakeService();

        var (exitCode, stdout, stderr) = await RunAsync(
            service, Request(48) with { Scid = null, TitleId = "1234ABCD" }, OutputOptions.TerminalOutput(TerminalView.Rendered));

        Assert.Equal(0, exitCode);
        Assert.Contains($"Target | SCID {ScidText} | seller 12345 · title 1234ABCD", StepRowText.Flat(stdout), StringComparison.Ordinal);
        Assert.DoesNotContain("Target", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithNoSellerGiven_TheUndoNamesTheSellerTheSaveUsed()
    {
        var service = new FakeService { ReportedSeller = "1234567" };

        var (exitCode, _, stderr) = await RunAsync(service, Request(48), sellerId: null);

        Assert.Equal(0, exitCode);
        Assert.Contains($"Undo: {CliIdentity.CommandName} xbl config restore --version 55 --seller-id 1234567 --scid {ScidText}", stderr, StringComparison.Ordinal);
    }

    private static ConfigRestoreCommandFactory.ConfigRestoreRequest Request(
        ulong version,
        XboxLiveScope scope = XboxLiveScope.Sandbox,
        string? sandbox = "XDKS.1",
        IReadOnlyList<string>? features = null,
        bool validateOnly = false) =>
        new(
            scope,
            scope == XboxLiveScope.Account ? null : Scid,
            sandbox,
            version,
            features ?? [],
            null,
            validateOnly);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        FakeService service,
        ConfigRestoreCommandFactory.ConfigRestoreRequest request,
        OutputOptions? output = null,
        TerminalPrompt? sharedConfirmation = null,
        long? sellerId = 12345)
    {
        using var client = CreateClient(service.CreateHandler());
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = await ConfigRestoreCommandFactory.RunAsync(
            client, sellerId, request, output ?? OutputOptions.Json, stdout, stderr, CancellationToken.None, sharedConfirmation: sharedConfirmation);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> InvokeAsync(string[] args, HttpMessageHandler handler)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = configuration => new XboxPartnerClient(
            configuration,
            new HttpClient(handler),
            () => Task.FromResult<string?>("caller-token"));
        try
        {
            int exitCode = await Program.Main(args);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static Dictionary<string, byte[]> Documents(JsonElement commit) =>
        commit.GetProperty("documents").EnumerateArray().ToDictionary(
            document => document.GetProperty("name").GetString()!,
            document => document.GetProperty("content").GetBytesFromBase64());

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static string Hash(byte[] content) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(content));

    private static byte[] Zip(IEnumerable<KeyValuePair<string, byte[]>> entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] content) in entries)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }

        return stream.ToArray();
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

    /// <summary>
    /// XBOX services with recorded configuration sets: each set's draft (<c>working</c>) and live
    /// (<c>published</c>) versions, as the status, documents, version, and commit routes serve them.
    /// </summary>
    private sealed class FakeService
    {
        private readonly Dictionary<(string Set, string View, ulong Version), Dictionary<string, byte[]>> _sets = new()
        {
            [("XDKS.1", "working", 55)] = new()
            {
                ["achievements2017.xml"] = AchievementsDraft,
                ["leaderboards.xml"] = Leaderboards,
                ["sets.xml"] = Sets,
                ["titlename-localization.xml"] = TitleNamesDraft,
            },
            [("XDKS.1", "working", 50)] = new()
            {
                ["achievements2017.xml"] = AchievementsOld,
                ["leaderboards.xml"] = Leaderboards,
                ["titlename-localization.xml"] = TitleNamesDraft,
            },
            [("XDKS.1", "published", 52)] = new()
            {
                ["source-achievements2017.xml"] = AchievementsLive,
                ["source-leaderboards.xml"] = Leaderboards,
                ["source-dataplatformconfig.xml"] = DataPlatformLive,
                ["achievements2017.xml"] = Utf8("transformed"),
            },
            [("XDKS.1", "published", 48)] = new()
            {
                ["source-achievements2017.xml"] = AchievementsOld,
                ["source-leaderboards.xml"] = LeaderboardsOld,
                ["source-titlename-localization.xml"] = TitleNamesOld,
                ["source-dataplatformconfig.xml"] = DataPlatformLive,
                ["source-productdeveloper.xml"] = ProductDeveloper,
                ["source-xmsinternal.xml"] = Sets,
                ["achievements2017.xml"] = Utf8("transformed"),
                ["mpsdtitleinfo.xml"] = TitleNamesOld,
            },
            [("XDKS.1", "published", 46)] = new()
            {
                ["source-achievements2017.xml"] = AchievementsOld,
                ["source-leaderboards.xml"] = Leaderboards,
                ["source-titlename-localization.xml"] = TitleNamesDraft,
                ["source-presence.xml"] = Presence,
            },
            [("CERT", "published", 40)] = new()
            {
                ["source-achievements2017.xml"] = AchievementsOld,
            },
            [("ALL", "working", 60)] = new()
            {
                ["dataplatformconfig.xml"] = DataPlatformDraft,
                ["productdeveloper.xml"] = ProductDeveloper,
                ["localization.xml"] = Localization,
            },
            [("ALL", "working", 57)] = new()
            {
                ["dataplatformconfig.xml"] = DataPlatformLive,
                ["productdeveloper.xml"] = ProductDeveloperOld,
                ["localization.xml"] = Localization,
            },
            [("HIDDEN", "published", 58)] = new()
            {
                ["source-dataplatformconfig.xml"] = DataPlatformLive,
                ["source-titlepriv.xml"] = TitlePriv,
                ["source-productdeveloper.xml"] = ProductDeveloperOld,
                ["dataplatformconfig.xml"] = Utf8("transformed"),
            },
            [("account", "working", 7)] = new()
            {
                ["relyingparty.xml"] = RelyingPartyOld,
            },
        };

        private RoutingHttpHandler? _handler;

        /// <summary>The draft version the ETag download reports; by default, the one the status reports.</summary>
        public ulong? ProbeVersion { get; init; }

        /// <summary>Whether downloads by version return bytes other than the status hashed.</summary>
        public bool CorruptDownloads { get; init; }

        /// <summary>The seller each response says the service used, when the caller named none.</summary>
        public string? ReportedSeller { get; init; }

        /// <summary>Whether the commit is refused, until it allows it, because other titles share the configuration.</summary>
        public bool SharedConfiguration { get; init; }

        /// <summary>An error status the commit answers with, after the request was sent.</summary>
        public HttpStatusCode? CommitStatus { get; init; }

        public string CommitResponse { get; init; } = """{"ValidationInfo":[],"CanCommit":true,"Committed":true,"ETag":"\"etag-new\""}""";

        public IReadOnlyList<RecordedRequest> Requests => _handler?.Requests ?? [];

        public IReadOnlyList<string> Routes => [.. Requests.Select(request => request.Route)];

        public IReadOnlyList<JsonElement> Bodies(string route) =>
            [.. Requests.Where(request => request.Route == route).Select(request => JsonDocument.Parse(request.Text).RootElement.Clone())];

        public HttpMessageHandler CreateHandler() => _handler = new RoutingHttpHandler(request =>
        {
            HttpResponseMessage response = Respond(request);

            // A request that names the title by its ID gets back the SCID the service used.
            response.Headers.TryAddWithoutValidation("X-XboxPartner-Scid", ScidText);
            if (ReportedSeller is { } seller)
            {
                response.Headers.TryAddWithoutValidation("X-XboxPartner-Seller-Id", seller);
            }
            return response;
        });

        private HttpResponseMessage Respond(RecordedRequest request)
        {
            using JsonDocument body = JsonDocument.Parse(request.Text);
            JsonElement root = body.RootElement;
            return request.Route switch
            {
                "get" => Json(root.GetProperty("scope").GetString() switch
                {
                    "title" => TitleStatus(),
                    "account" => AccountStatus(),
                    _ => SandboxStatus(),
                }),
                "history" => Json("""{ "entries": [], "continuationToken": null }"""),
                "publish-records" => Json("""{ "sandbox": "XDKS.1", "records": [] }"""),
                "status" => Json("""{ "status": "Succeeded", "jobId": "job-1", "statusMessage": null }"""),
                "documents" => Documents(root),
                "commit" when SharedConfiguration && !(root.TryGetProperty("allowSharedConfiguration", out JsonElement allow) && allow.GetBoolean()) =>
                    new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("""{"status":409,"code":"shared_configuration_requires_confirmation","title":"Shared configuration","detail":"Shared.","scid":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","titleId":"1234ABCD","boundTitleIds":["1234ABCE"]}""", Encoding.UTF8, "application/problem+json") },
                "commit" => CommitStatus is { } status
                    ? new HttpResponseMessage(status) { Content = new StringContent(status == HttpStatusCode.Conflict ? """{"status":409,"title":"Request failed.","detail":"ETag specified is out of date","code":"conflict"}""" : $$"""{"status":{{(int)status}},"title":"Commit failed."}""", Encoding.UTF8, "application/problem+json") }
                    : Json(CommitResponse),
                _ => throw new InvalidOperationException($"Unexpected route {request.Path}."),
            };
        }

        private HttpResponseMessage Documents(JsonElement body)
        {
            string set = body.TryGetProperty("sandbox", out JsonElement sandbox) && sandbox.ValueKind == JsonValueKind.String ? sandbox.GetString()! : "account";
            string view = body.GetProperty("view").GetString()!;
            string[] names = [.. body.GetProperty("documents").EnumerateArray().Select(name => name.GetString()!)];
            ulong version;
            Dictionary<string, byte[]> documents;
            if (body.GetProperty("version").ValueKind == JsonValueKind.Null)
            {
                ulong current = set switch { "ALL" => 60, "account" => 9, _ => 55 };
                version = ProbeVersion ?? current;
                documents = [];
            }
            else
            {
                version = body.GetProperty("version").GetUInt64();
                if (!_sets.TryGetValue((set, view, version), out Dictionary<string, byte[]>? stored))
                {
                    return NotFound(set, version);
                }

                documents = CorruptDownloads
                    ? stored.ToDictionary(document => document.Key, _ => Utf8("<Changed />"))
                    : stored;
            }

            return Archive(documents.Where(document => names.Length == 0 || names.Contains(document.Key)), version, view);
        }

        private static HttpResponseMessage NotFound(string set, ulong version) => new(HttpStatusCode.NotFound)
        {
            Content = new StringContent(
                $$"""{"status":404,"title":"Configuration version not found.","detail":"Version {{version}} isn't in {{set}}.","code":"not_found"}""",
                Encoding.UTF8,
                "application/problem+json"),
        };

        private static HttpResponseMessage Archive(IEnumerable<KeyValuePair<string, byte[]>> documents, ulong version, string view)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip(documents)) };
            response.Headers.ETag = new EntityTagHeaderValue($"\"etag-{version}\"");
            response.Headers.Add("X-Version", version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            response.Headers.Add("X-Document-View", view);
            return response;
        }

        private static string SandboxStatus() => JsonSerializer.Serialize(new
        {
            scope = "sandbox",
            scid = ScidText,
            sandbox = "XDKS.1",
            workingVersion = 55,
            workingCommitTime = "2026-10-29T21:40:12Z",
            publishedVersion = 52,
            publishedCommitTime = "2026-10-27T18:05:00Z",
            documents = new object[]
            {
                StatusDocument("achievements2017.xml", "sandbox", "changed", AchievementsDraft, AchievementsLive),
                StatusDocument("leaderboards.xml", "sandbox", "same", Leaderboards, Leaderboards),
                StatusDocument("sets.xml", "sandbox", "draft-only", Sets, null),
                StatusDocument("titlename-localization.xml", "sandbox", "draft-only", TitleNamesDraft, null),
                StatusDocument("dataplatformconfig.xml", "title", "changed", DataPlatformDraft, DataPlatformLive),
            },
            hasChanges = true,
        });

        private static string TitleStatus() => JsonSerializer.Serialize(new
        {
            scope = "title",
            scid = ScidText,
            workingVersion = 60,
            publishedVersion = 58,
            documents = new object[]
            {
                StatusDocument("productdeveloper.xml", "title", "changed", ProductDeveloper, ProductDeveloperOld),
                StatusDocument("localization.xml", "title", "draft-only", Localization, null),
            },
            hasChanges = true,
        });

        private static string AccountStatus() => JsonSerializer.Serialize(new
        {
            scope = "account",
            workingVersion = 9,
            publishedVersion = 8,
            documents = new object[]
            {
                StatusDocument("relyingparty.xml", "account", "same", RelyingParty, RelyingParty),
            },
            hasChanges = false,
        });

        private static object StatusDocument(string name, string scope, string state, byte[]? draft, byte[]? published) => new
        {
            name,
            scope,
            state,
            draftHash = draft is null ? null : Hash(draft),
            publishedHash = published is null ? null : Hash(published),
        };

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }
}
