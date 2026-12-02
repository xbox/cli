// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.Commands;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class CommitDocumentsCommandTests
{
    [Fact]
    public void Command_ReportsAnScidThatIsntAGuidAsAParseError()
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            ["xbl", "config", "save", "--scid", "notaguid", "--sandbox-id", "XDKS.1", "--file", "a.json"],
            Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, error => error.Message.Contains("notaguid", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--file")]
    [InlineData("--files", "presence.xml")]
    [InlineData("--file", "presence.xml", "achievements2017.xml")]
    [InlineData("--file", "presence.xml", "--file")]
    [InlineData("--file", "--file", "presence.xml")]
    [InlineData("--file", "")]
    [InlineData("--file", "presence.xml", "--file", "", "--file", "achievements2017.xml")]
    public void Command_RejectsMissingFileValuesAndLegacySyntax(params string[] arguments)
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            ["xbl", "config", "save", "--scope", "account", .. arguments],
            Program.NoResponseFileConfig);

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Command_AcceptsRepeatedFileOptionsWithEqualsSyntax()
    {
        ParseResult result = Program.BuildRootCommand().Parse(
            ["xbl", "config", "save", "--scope", "account",
                "--file=presence.xml", "--file=achievements2017.xml"],
            Program.NoResponseFileConfig);

        Assert.Empty(result.Errors);
        var option = Assert.IsType<Option<string[]>>(
            Assert.Single(result.CommandResult.Command.Options, o => o.Name == "--file"));
        Assert.Equal(new[] { "presence.xml", "achievements2017.xml" }, result.GetValue(option));
    }

    [Fact]
    public void Command_ValidatesScopeSpecificOptionsAndFiles()
    {
        ParseResult validSandbox = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --sandbox-id XDKS.1 " +
            "--file presence.xml --file achievements2017.xml --validate-only");
        ParseResult validAccount = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scope account --file accountconfig.xml");
        ParseResult missingFiles = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --sandbox-id XDKS.1");
        ParseResult missingScid = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--sandbox-id XDKS.1 --file presence.xml");
        ParseResult mixedScope = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scope account --sandbox-id XDKS.1 --file accountconfig.xml");
        ParseResult unsafeSandbox = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --sandbox-id ../outside " +
            "--file presence.xml");
        ParseResult removedAccountId = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scope account --account-id 11111111-2222-3333-4444-555555555555 " +
            "--file accountconfig.xml");
        ParseResult force = Program.BuildRootCommand().Parse(
            "xbl config save --scope account --file accountconfig.xml --force");
        ParseResult removedOverwrite = Program.BuildRootCommand().Parse(
            "xbl config save --scope account --file accountconfig.xml --overwrite");
        ParseResult removedAlias = Program.BuildRootCommand().Parse(
            "xbl config save --scope account -f accountconfig.xml");
        ParseResult invalidEtagFileName = Program.BuildRootCommand().Parse(
            "xbl config save --seller-id 2 " +
            "--scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --sandbox-id CON " +
            "--file presence.xml");

        Assert.Empty(validSandbox.Errors);
        Assert.Empty(validAccount.Errors);
        Assert.NotEmpty(missingFiles.Errors);
        Assert.Empty(missingScid.Errors); // Title context is filled after parsing.
        Assert.NotEmpty(mixedScope.Errors);
        Assert.NotEmpty(unsafeSandbox.Errors);
        Assert.NotEmpty(removedAccountId.Errors);
        Assert.Empty(force.Errors);
        Assert.NotEmpty(removedOverwrite.Errors);
        Assert.NotEmpty(removedAlias.Errors);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotEmpty(invalidEtagFileName.Errors);
        }
    }

    [Fact]
    public async Task RunAsync_ExpandsFilesLoadsEtagAndSavesReturnedEtag()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string firstPath = Path.Combine(directory, "presence.xml");
            string secondPath = Path.Combine(directory, "achievements2017.xml");
            await File.WriteAllTextAsync(firstPath, "<ServiceNsal />");
            await File.WriteAllTextAsync(secondPath, "<TitlePrivileges />");
            await File.WriteAllTextAsync(Path.Combine(directory, "XDKS.1.etag"), "\"old-etag\"");
            using var response = CreateResponse(
                """{"ValidationInfo":[],"Version":42,"ETag":"\"new-etag\"","CanCommit":true,"Committed":true}""");
            var handler = new MockHttpMessageHandler(response);
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var scid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                " SandBox ",
                scid,
                " XDKS.1 ",
                [firstPath, Path.Combine(directory, "*.xml"), firstPath],
                validateOnly: false,
                force: false,
                eTag: null,
                message: "Test commit",
                OutputOptions.JsonCompact,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Equal(
                $"Saved to the XDKS.1 draft. Not published yet. Run '{CliIdentity.CommandName} xbl config publish --scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --sandbox-id XDKS.1 --seller-id 12345' to publish it.",
                StepRowText.Flat(stderr.ToString()));
            Assert.Equal(
                "http://localhost:8080/xboxpartner/v1/xboxlive/documents/commit",
                handler.LastRequest?.RequestUri?.AbsoluteUri);
            using JsonDocument body = JsonDocument.Parse(handler.LastRequestBody!);
            Assert.Equal("sandbox", body.RootElement.GetProperty("documentType").GetString());
            Assert.Equal(scid, body.RootElement.GetProperty("scid").GetGuid());
            Assert.Equal("XDKS.1", body.RootElement.GetProperty("sandbox").GetString());
            Assert.Equal("\"old-etag\"", body.RootElement.GetProperty("eTag").GetString());
            Assert.Equal("Test commit", body.RootElement.GetProperty("message").GetString());
            Assert.False(body.RootElement.GetProperty("validateOnly").GetBoolean());
            Assert.False(body.RootElement.GetProperty("force").GetBoolean());

            JsonElement documents = body.RootElement.GetProperty("documents");
            Assert.Equal(2, documents.GetArrayLength());
            Assert.Equal("presence.xml", documents[0].GetProperty("name").GetString());
            Assert.Equal(
                "<ServiceNsal />",
                DecodeContent(documents[0].GetProperty("content").GetString()));
            Assert.Equal("achievements2017.xml", documents[1].GetProperty("name").GetString());
            Assert.Equal(
                "<TitlePrivileges />",
                DecodeContent(documents[1].GetProperty("content").GetString()));

            string eTagPath = Path.Combine(directory, "XDKS.1.etag");
            Assert.Equal("\"new-etag\"", await File.ReadAllTextAsync(eTagPath));
            if (OperatingSystem.IsWindows())
            {
                Assert.True((File.GetAttributes(eTagPath) & FileAttributes.Hidden) != 0);
            }

            Assert.Contains("\"Committed\":true", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("\"etagFile\":", stdout.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_RepeatedFileOptionsPreserveOrderAndContent()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string firstPath = Path.Combine(directory, "title priv.xml");
            string secondPath = Path.Combine(directory, "nsal,custom.xml");
            await File.WriteAllTextAsync(firstPath, "<TitlePrivileges />");
            await File.WriteAllTextAsync(secondPath, "<ServiceNsal />");
            ParseResult parsed = Program.BuildRootCommand().Parse(
                ["xbl", "config", "save", "--scope", "account",
                    "--file", firstPath, "--file", secondPath, "--validate-only"],
                Program.NoResponseFileConfig);
            Assert.Empty(parsed.Errors);
            var fileOption = Assert.IsType<Option<string[]>>(
                Assert.Single(parsed.CommandResult.Command.Options, o => o.Name == "--file"));
            using var response = CreateResponse(
                """{"ValidationInfo":[],"CanCommit":true,"Committed":false}""");
            var handler = new MockHttpMessageHandler(response);
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client, 12345, "account", null, null, parsed.GetValue(fileOption)!,
                validateOnly: true, force: false, eTag: null, message: null,
                OutputOptions.JsonCompact, stdout, stderr, CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Empty(stderr.ToString());
            using JsonDocument body = JsonDocument.Parse(handler.LastRequestBody!);
            JsonElement documents = body.RootElement.GetProperty("documents");
            Assert.Equal(2, documents.GetArrayLength());
            Assert.Equal("title priv.xml", documents[0].GetProperty("name").GetString());
            Assert.Equal("<TitlePrivileges />", DecodeContent(documents[0].GetProperty("content").GetString()));
            Assert.Equal("nsal,custom.xml", documents[1].GetProperty("name").GetString());
            Assert.Equal("<ServiceNsal />", DecodeContent(documents[1].GetProperty("content").GetString()));
            Assert.True(body.RootElement.GetProperty("validateOnly").GetBoolean());
            using JsonDocument output = JsonDocument.Parse(stdout.ToString());
            Assert.Equal(
                new[] { firstPath, secondPath },
                output.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_RejectsAnyUnmatchedFilePattern()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string validPath = Path.Combine(directory, "valid.xml");
            string missingPath = Path.Combine(directory, "missing.xml");
            await File.WriteAllTextAsync(validPath, "<Valid />");
            using var response = CreateResponse(
                """{"ValidationInfo":[],"CanCommit":true,"Committed":true}""");
            var handler = new MockHttpMessageHandler(response);
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [validPath, missingPath],
                validateOnly: false,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Empty(stdout.ToString());
            Assert.Contains("No files matched --file value", stderr.ToString(), StringComparison.Ordinal);
            Assert.Contains("missing.xml", stderr.ToString(), StringComparison.Ordinal);
            Assert.Null(handler.LastRequest);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_ForceIgnoresExplicitAndSavedEtags()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "accountconfig.xml");
            await File.WriteAllTextAsync(documentPath, "<AccountConfig />");
            string eTagPath = Path.Combine(directory, "Account.etag");
            await File.WriteAllTextAsync(eTagPath, "\"saved-etag\"");
            using var response = CreateResponse(
                """{"ValidationInfo":[],"Version":7,"CanCommit":true,"Committed":true}""");
            var handler = new MockHttpMessageHandler(response);
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "account",
                null,
                null,
                [documentPath],
                validateOnly: false,
                force: true,
                eTag: "\"explicit-etag\"",
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            using JsonDocument body = JsonDocument.Parse(handler.LastRequestBody!);
            Assert.True(body.RootElement.GetProperty("force").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("eTag").ValueKind);
            Assert.Equal("\"saved-etag\"", await File.ReadAllTextAsync(eTagPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("bad?.xml")]
    [InlineData("CON.xml")]
    [InlineData("folder/name.xml")]
    public void ValidateDocumentFileName_RejectsNonPortableNames(string name)
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => CommitDocumentsCommandFactory.ValidateDocumentFileName(name));

        Assert.Contains("Document file name is not supported", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WritesCommitSummaryAsTable()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            using var response = CreateResponse(
                """{"ValidationInfo":[],"CanCommit":true,"Committed":false}""");
            using var client = CreateClient(new MockHttpMessageHandler(response));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly: true,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Table(XboxPartnerCommandSupport.DocumentCommitTableView),
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Contains("SCOPE", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("VALIDATE ONLY", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("CAN COMMIT", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("XDKS.1", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("True", stdout.ToString(), StringComparison.Ordinal);
            Assert.Empty(stderr.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_ToTheTitleWideDraft_SavesToAllWithTheTitleEtag()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "nsal.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            using var response = CreateResponse(
                """{"ValidationInfo":[],"ETag":"\"new-etag\"","CanCommit":true,"Committed":true}""");
            var handler = new MockHttpMessageHandler(response);
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "ALL",
                [documentPath],
                validateOnly: false,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Table(XboxPartnerCommandSupport.DocumentCommitTableView),
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            using JsonDocument body = JsonDocument.Parse(handler.LastRequestBody!);
            Assert.Equal("ALL", body.RootElement.GetProperty("sandbox").GetString());
            Assert.Equal("\"new-etag\"", await File.ReadAllTextAsync(Path.Combine(directory, "Title.etag")));
            Assert.StartsWith("title ", stdout.ToString().Split(Environment.NewLine)[2], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_RejectsDuplicateDocumentNamesBeforeCallingApi()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string firstDirectory = Path.Combine(directory, "first");
            string secondDirectory = Path.Combine(directory, "second");
            Directory.CreateDirectory(firstDirectory);
            Directory.CreateDirectory(secondDirectory);
            string firstPath = Path.Combine(firstDirectory, "presence.xml");
            string secondPath = Path.Combine(secondDirectory, "presence.xml");
            await File.WriteAllTextAsync(firstPath, "first");
            await File.WriteAllTextAsync(secondPath, "second");
            var handler = new MockHttpMessageHandler(CreateResponse("{}"));
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [firstPath, secondPath],
                validateOnly: true,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Null(handler.LastRequest);
            Assert.Contains("Multiple selected files", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_ExplainsHowToIsolateInvalidDocumentName()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string firstPath = Path.Combine(directory, "accesspolicies.xml");
            string secondPath = Path.Combine(directory, "achievements2017.xml");
            await File.WriteAllTextAsync(firstPath, "<AccessPolicies />");
            await File.WriteAllTextAsync(secondPath, "<Achievements />");
            using var response = CreateResponse(
                """
                {
                  "status": 400,
                  "title": "Request failed.",
                  "detail": "XBOX services returned HTTP 400: Invalid Document Name."
                }
                """,
                HttpStatusCode.BadRequest);
            using var client = CreateClient(new MockHttpMessageHandler(response));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [firstPath, secondPath],
                validateOnly: true,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Empty(stdout.ToString());
            Assert.True(Guid.TryParse(TestAccountCommandTests.Row(stderr.ToString(), "Correlation ID"), out _));
            string detail = TestAccountCommandTests.Row(stderr.ToString(), "Detail");
            Assert.Contains("'accesspolicies.xml'", detail, StringComparison.Ordinal);
            Assert.Contains("'achievements2017.xml'", detail, StringComparison.Ordinal);
            Assert.Contains("--validate-only", detail, StringComparison.Ordinal);
            Assert.Contains("--file <path>", detail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_NamesSingleInvalidDocument()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "accesspolicies.xml");
            await File.WriteAllTextAsync(documentPath, "<AccessPolicies />");
            using var response = CreateResponse(
                """
                {
                  "status": 400,
                  "title": "Document validation failed.",
                  "detail": "Invalid Document Name."
                }
                """,
                HttpStatusCode.BadRequest);
            using var client = CreateClient(new MockHttpMessageHandler(response));
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [documentPath],
                validateOnly: true,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                TextWriter.Null,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.True(Guid.TryParse(TestAccountCommandTests.Row(stderr.ToString(), "Correlation ID"), out _));
            string detail = TestAccountCommandTests.Row(stderr.ToString(), "Detail");
            Assert.Contains(
                "The selected document name 'accesspolicies.xml' was rejected.",
                detail,
                StringComparison.Ordinal);
            Assert.Contains("--file <path>", detail, StringComparison.Ordinal);
            Assert.StartsWith("Invalid Document Name.", detail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_RejectsOversizedRawContentBeforeCallingApi()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "oversized.bin");
            await using (var stream = new FileStream(
                documentPath,
                FileMode.CreateNew,
                FileAccess.Write))
            {
                stream.SetLength(XboxUploadPolicy.MaxDocumentContentBytes + 1);
            }

            var handler = new MockHttpMessageHandler(CreateResponse("{}"));
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [documentPath],
                validateOnly: true,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Null(handler.LastRequest);
            Assert.Contains("50 MiB", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_PreflightsEtagDestinationBeforeCallingApi()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            Directory.CreateDirectory(Path.Combine(directory, "XDKS.1.etag"));
            var handler = new MockHttpMessageHandler(CreateResponse(
                """{"ValidationInfo":[],"CanCommit":true,"Committed":true}"""));
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [documentPath],
                validateOnly: false,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Null(handler.LastRequest);
            Assert.Empty(stdout.ToString());
            Assert.Contains("existing directory", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_PreservesExistingEtagWhenReplacementFails()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            string eTagPath = Path.Combine(directory, "XDKS.1.etag");
            await File.WriteAllTextAsync(eTagPath, "\"old-etag\"");
            await using var lockStream = new FileStream(
                eTagPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var handler = new MockHttpMessageHandler(CreateResponse(
                """{"ValidationInfo":[],"ETag":"\"new-etag\"","CanCommit":true,"Committed":true}"""));
            using var client = CreateClient(handler);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [documentPath],
                validateOnly: false,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.NotNull(handler.LastRequest);
            Assert.Empty(stdout.ToString());
            Assert.Equal("\"old-etag\"", await File.ReadAllTextAsync(eTagPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("not-json", "not valid JSON")]
    [InlineData("{}", "missing required fields")]
    [InlineData(
        """{"ValidationInfo":[],"CanCommit":true}""",
        "missing required fields")]
    public async Task RunAsync_RejectsMalformedSuccessResponse(
        string responseBody,
        string expectedError)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            using var client = CreateClient(
                new MockHttpMessageHandler(CreateResponse(responseBody)));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.NewGuid(),
                "XDKS.1",
                [documentPath],
                validateOnly: true,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Empty(stdout.ToString());
            Assert.Contains(expectedError, stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, """{"ValidationInfo":[{"Severity":"Error","DocumentName":"achievements2017.xml","Error":"NamespaceDocTypeMismatch","Message":"The root namespace doesn't match the document type."},{"Severity":"Warning","Message":"Check the title."}],"CanCommit":false,"Committed":false}""", "✗ Validation | Rejected | XBOX services can't save these documents")]
    [InlineData(false, """{"validationInfo":[{"severity":"Error","documentName":"achievements2017.xml","error":"NamespaceDocTypeMismatch","message":"The root namespace doesn't match the document type."},{"severity":"Warning","message":"Check the title."}],"canCommit":false,"committed":false}""", "✗ Validation | Rejected | XBOX services didn't save these documents")]
    public async Task RunAsync_WritesValidationMessagesToStderrAndFails_WhenXconRefusesTheDocuments(
        bool validateOnly,
        string responseBody,
        string expectedSummary)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "achievements2017.xml");
            await File.WriteAllTextAsync(documentPath, "<Achievements />");
            using var client = CreateClient(
                new MockHttpMessageHandler(CreateResponse(responseBody)));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            using JsonDocument result = JsonDocument.Parse(stdout.ToString());
            Assert.False(result.RootElement.GetProperty("result").GetProperty("CanCommit").GetBoolean());
            Assert.Equal(
                [
                    expectedSummary,
                    "Error: achievements2017.xml: The root namespace doesn't match the document type. (NamespaceDocTypeMismatch)",
                    "Warning: Check the title.",
                ],
                StepRowText.FlatLines(stderr.ToString()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_KeepsTheSavedEtag_WhenXconRefusesTheDocuments()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "achievements2017.xml");
            await File.WriteAllTextAsync(documentPath, "<Achievements />");
            string eTagPath = Path.Combine(directory, "XDKS.1.etag");
            await File.WriteAllTextAsync(eTagPath, "\"saved-etag\"");
            using var client = CreateClient(new MockHttpMessageHandler(CreateResponse(
                """{"ValidationInfo":[{"Severity":"Error","Error":"NamespaceDocTypeMismatch","Message":"Mismatch."}],"CanCommit":false,"Committed":false,"ETag":"\"server-etag\""}""")));
            using var stdout = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly: false,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                TextWriter.Null,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Equal("\"saved-etag\"", await File.ReadAllTextAsync(eTagPath));
            using JsonDocument result = JsonDocument.Parse(stdout.ToString());
            Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("etagFile").ValueKind);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, """{"ValidationInfo":[],"CanCommit":false,"Committed":false}""", "✗ Validation | Rejected | XBOX services can't save these documents")]
    [InlineData(false, """{"ValidationInfo":[],"CanCommit":true,"Committed":false}""", "✗ Validation | Rejected | XBOX services didn't save these documents")]
    [InlineData(false, """{"ValidationInfo":[{"Severity":"Error","Error":"FilesNotChangedCommit","Message":"Unchanged."}],"CanCommit":false,"Committed":false}""", "✗ Validation | Rejected | XBOX services didn't save these documents")]
    [InlineData(false, """{"ValidationInfo":[{"Severity":"Warning","Error":"FilesNotChangedCommit","Message":"No files changed."},{"Severity":"Error","Error":"SchemaError"}],"CanCommit":false,"Committed":false}""", "✗ Validation | Rejected | XBOX services didn't save these documents")]
    [InlineData(true, """{"ValidationInfo":[{"Severity":"Error","Error":"SchemaError"}],"CanCommit":false,"Committed":false}""", "✗ Validation | Rejected | XBOX services can't save these documents\nError: SchemaError")]
    [InlineData(true, """{"ValidationInfo":[{"Severity":"Error","Message":" "}],"CanCommit":false,"Committed":false}""", "✗ Validation | Rejected | XBOX services can't save these documents")]
    public async Task RunAsync_FailsWithASummary_WhenXconRefusesTheDocumentsWithoutAnError(
        bool validateOnly,
        string responseBody,
        string expectedSummary)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            using var client = CreateClient(
                new MockHttpMessageHandler(CreateResponse(responseBody)));
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Table(XboxPartnerCommandSupport.DocumentCommitTableView),
                TextWriter.Null,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.StartsWith(expectedSummary, StepRowText.Flat(stderr.ToString()), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_NeutralizesControlCharactersInValidationMessages()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            using var client = CreateClient(new MockHttpMessageHandler(CreateResponse(
                """{"ValidationInfo":[{"Severity":"Error","DocumentName":"nsal\u001b[2J.xml","Error":"Bad\u202eKey","Message":"Line one\r\nWarning: forged line"}],"CanCommit":false,"Committed":false}""")));
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly: true,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Json,
                TextWriter.Null,
                stderr,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Equal(
                [
                    "✗ Validation  Rejected                    XBOX services can't save these documents",
                    "Error: nsal [2J.xml: Line one  Warning: forged line (Bad Key)",
                ],
                stderr.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, """{"ValidationInfo":[{"Severity":"Warning","Error":"FilesNotChangedCommit","Message":"No files changed."}],"CanCommit":false,"Committed":false}""")]
    [InlineData(false, """{"ValidationInfo":[{"Severity":"Warning","Error":"FilesNotChangedCommit","Message":"No files changed."}],"CanCommit":false,"Committed":false}""")]
    public async Task RunAsync_Succeeds_WhenTheDocumentsMatchTheLatestOnes(bool validateOnly, string responseBody)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            using var client = CreateClient(new MockHttpMessageHandler(CreateResponse(responseBody)));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Contains("FilesNotChangedCommit", stdout.ToString(), StringComparison.Ordinal);
            Assert.Empty(stderr.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_CanceledAfterSending_SaysTheOutcomeIsUnknown()
    {
        using var cancellation = new CancellationTokenSource();
        (int exitCode, string stdout, string stderr) = await RunCommitAsync(
            () =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            },
            cancellationToken: cancellation.Token);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, exitCode);
        Assert.Empty(stdout);
        Assert.Matches(
            "^· Correlation ID \\| [0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\n" +
            "! Save \\| Outcome unknown \\| It is unknown whether the documents were saved\n" +
            "Don't resubmit them\\. Check with: xbox xbl config download --scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --seller-id 12345 " +
            "--sandbox-id XDKS\\.1 --view draft --dest <directory>$",
            StepRowText.Flat(stderr));
    }

    [Fact]
    public async Task RunAsync_ValidateOnlyCanceled_StopsWithoutAnUnknownOutcome()
    {
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunCommitAsync(
            () =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            },
            validateOnly: true,
            cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task RunAsync_CanceledAfterTheCommitIsAccepted_SavesTheEtagAndWritesTheResult()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            string eTagPath = Path.Combine(directory, "XDKS.1.etag");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");
            await File.WriteAllTextAsync(eTagPath, "\"old-etag\"");
            using var cancellation = new CancellationTokenSource();
            using var client = CreateClient(new RoutingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new CancelOnDisposeContent(
                    """{"ValidationInfo":[],"ETag":"\"new-etag\"","CanCommit":true,"Committed":true}""",
                    cancellation),
            }));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly: false,
                force: false,
                eTag: null,
                message: null,
                OutputOptions.JsonCompact,
                stdout,
                stderr,
                cancellation.Token);

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(0, exitCode);
            Assert.Equal(
                CommitDocumentsCommandFactory.DescribeSaved(
                    "", 12345, Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), "XDKS.1"),
                StepRowText.Flat(stderr.ToString()));
            using JsonDocument output = JsonDocument.Parse(stdout.ToString());
            Assert.True(output.RootElement.GetProperty("result").GetProperty("Committed").GetBoolean());
            Assert.Equal(eTagPath, output.RootElement.GetProperty("etagFile").GetString());
            Assert.Equal("\"new-etag\"", await File.ReadAllTextAsync(eTagPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class CancelOnDisposeContent(string body, CancellationTokenSource cancellation)
        : StringContent(body)
    {
        protected override void Dispose(bool disposing)
        {
            cancellation.Cancel();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void FormatDownloadCheck_ForAccountDocuments_NeedsNoScidOrSandbox()
    {
        Assert.Equal(
            "xbox xbl config download --scope account --view draft --dest <directory>",
            CommitDocumentsCommandFactory.FormatDownloadCheck(" Account ", null, null));
    }

    [Fact]
    public void FormatDownloadCheck_ForAccountDocuments_KeepsTheSeller()
    {
        Assert.Equal(
            "xbox xbl config download --scope account --seller-id 1234567 --view draft --dest <directory>",
            CommitDocumentsCommandFactory.FormatDownloadCheck("account", null, null, sellerId: 1234567));
    }

    [Fact]
    public void FormatDownloadCheck_ForATitleId_NamesTheTitleAndSeller()
    {
        Assert.Equal(
            "xbox xbl config download --title-id 1234ABCD --seller-id 1234567 --sandbox-id XDKS.1 --view draft --dest <directory>",
            CommitDocumentsCommandFactory.FormatDownloadCheck("sandbox", null, "XDKS.1", sellerId: 1234567, titleId: "1234ABCD"));
    }

    [Fact]
    public void FormatDownloadCheck_ForTheTitleWideDraft_UsesTheTitleScope()
    {
        Assert.Equal(
            "xbox xbl config download --title-id 1234ABCD --seller-id 1234567 --scope title --view draft --dest <directory>",
            CommitDocumentsCommandFactory.FormatDownloadCheck("sandbox", null, "ALL", sellerId: 1234567, titleId: "1234ABCD"));
    }

    [Fact]
    public async Task Command_WithTheTitleScope_SavesToTheTitleWideDraft()
    {
        string directory = CreateTemporaryDirectory();
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var handler = new MockHttpMessageHandler(CreateResponse(
            """{"ValidationInfo":[],"ETag":"\"new-etag\"","CanCommit":true,"Committed":true}"""));
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = configuration => new XboxPartnerClient(
            configuration,
            new HttpClient(handler),
            () => Task.FromResult<string?>("caller-token"));
        try
        {
            string documentPath = Path.Combine(directory, "nsal.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />");

            int exitCode = await Program.Main(
            [
                "xbl", "config", "save", "--seller-id", "2", "--scope", "title",
                "--scid", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "--file", documentPath, "--force",
            ]);

            Assert.True(exitCode == 0, stderr.ToString());
            using JsonDocument body = JsonDocument.Parse(handler.LastRequestBody!);
            Assert.Equal("ALL", body.RootElement.GetProperty("sandbox").GetString());
            Assert.True(File.Exists(Path.Combine(directory, "Title.etag")));
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCommitAsync(
        Func<HttpResponseMessage> respond,
        bool validateOnly = false,
        CancellationToken cancellationToken = default)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string documentPath = Path.Combine(directory, "presence.xml");
            await File.WriteAllTextAsync(documentPath, "<ServiceNsal />", CancellationToken.None);
            using var client = CreateClient(new RoutingHttpHandler(_ => respond()));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CommitDocumentsCommandFactory.RunAsync(
                client,
                12345,
                "sandbox",
                Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                "XDKS.1",
                [documentPath],
                validateOnly,
                force: true,
                eTag: null,
                message: null,
                OutputOptions.Json,
                stdout,
                stderr,
                cancellationToken);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static XboxPartnerClient CreateClient(HttpMessageHandler handler) =>
        new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XboxPartner:BaseUrl"] = "http://localhost:8080",
                })
                .Build(),
            new HttpClient(handler),
            () => Task.FromResult<string?>("caller-token"));

    private static HttpResponseMessage CreateResponse(
        string body,
        HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode)
        {
            Content = new StringContent(body),
        };

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"XboxDevCLI-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string DecodeContent(string? base64) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(base64!));
}
