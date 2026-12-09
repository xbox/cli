// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using Moq;
using XboxDevCLI.Commands;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class AudienceCommandTests
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private const string SecondId = "22222222-3333-4444-5555-666666666666";

    private const string Testers =
        $$"""{"id":"{{Id}}","name":"Nod Arena testers","playerTitle":"Nod Arena","playerDescription":"Alpha build","seatLimit":50,"members":["dev@nodpublishers.com","Tester@NodPublishers.com"],"etag":"v1","createdAt":"2026-01-02T03:04:05Z"}""";

    private const string Empty =
        $$"""{"id":"{{SecondId}}","name":null,"playerTitle":null,"playerDescription":null,"seatLimit":50,"members":[],"etag":"v2"}""";

    // The service lists an audience with members, seatLimit, and etag set to null.
    private static string AsListed(string audience)
    {
        var json = JsonNode.Parse(audience)!.AsObject();
        json["members"] = null;
        json["seatLimit"] = null;
        json["etag"] = null;
        return json.ToJsonString();
    }

    private static string Without(string audience, params string[] fields)
    {
        var json = JsonNode.Parse(audience)!.AsObject();
        foreach (var field in fields)
        {
            Assert.True(json.Remove(field));
        }

        return json.ToJsonString();
    }

    private static string Page(string[] audiences, string? next = null) =>
        $$"""{"audiences":[{{string.Join(",", audiences)}}],"continuationToken":{{(next is null ? "null" : $"\"{next}\"")}}}""";

    [Fact]
    public async Task List_ReadsEveryPageAndWrapsTheAudiences()
    {
        var first = AsListed(Testers);
        var second = AsListed(Empty);
        var handler = new XboxPartnerHttpMessageHandler(Response(Page([first], "next")), Response(Page([second])));
        var result = await InvokeAsync(handler, ["audience", "list", "--output", "json-compact"], sellerId: "1234567");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($$"""{"audiences":[{{first}},{{second}}]}""", result.Stdout.Trim());
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/" + XboxPartnerClient.AudiencesPath, request.RequestUri!.AbsolutePath);
            Assert.DoesNotContain(request.Headers.Keys, key => key.Equals("X-DeveloperAccountId", StringComparison.OrdinalIgnoreCase));
        });
        Assert.Equal("?sellerId=1234567&pageSize=100", handler.Requests[0].RequestUri!.Query);
        Assert.Equal("?sellerId=1234567&continuationToken=next", handler.Requests[1].RequestUri!.Query);
    }

    [Theory]
    [InlineData("json-compact", """{"audiences":[]}""")]
    [InlineData("table", "No results.")]
    public async Task List_EmptyIsSuccess(string format, string expected)
    {
        var result = await InvokeAsync(Handler(Page([])), ["audience", "list", "--output", format]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.Stdout.Trim());
    }

    [Theory]
    [InlineData("testers", true, false)]
    [InlineData("NOD ARENA", true, false)]
    [InlineData("rally", false, true)]
    [InlineData("missing", false, false)]
    public async Task List_NameKeepsAudiencesWhoseNameContainsTheTextIgnoringCase(string filter, bool arena, bool rally)
    {
        var rallyTesters = AsListed(Empty.Replace("\"name\":null", "\"name\":\"Nod Rally\"").Replace(SecondId, "33333333-4444-5555-6666-777777777777"));
        var handler = Handler(Page([AsListed(Testers), AsListed(Empty), rallyTesters, """{"id":"4","name":5}"""]));
        var result = await InvokeAsync(handler, ["audience", "list", "--name", filter, "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        var expected = new List<string>();
        if (arena)
        {
            expected.Add(AsListed(Testers));
        }

        if (rally)
        {
            expected.Add(rallyTesters);
        }

        Assert.Equal($$"""{"audiences":[{{string.Join(",", expected)}}]}""", result.Stdout.Trim());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task List_RejectsAnEmptyName(string filter)
    {
        var handler = Handler(Page([AsListed(Testers)]));
        var result = await InvokeAsync(handler, ["audience", "list", "--name", filter]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Invalid --name", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task List_RendersTheDeclaredTable()
    {
        var handler = Handler(Page([AsListed(Testers).Replace("Nod Arena testers", "Nod\\nTesters")]));
        var result = await InvokeAsync(handler, ["audience", "list", "--output", "table"]);

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.TrimEnd().Split(Environment.NewLine);
        Assert.Equal(3, lines.Length);
        Assert.Matches(@"^ID\s+NAME\s+TITLE$", lines[0]);
        Assert.Matches($@"^{Id}\s+Nod Testers\s+Nod Arena$", lines[2]);
        Assert.All(lines, line => Assert.DoesNotContain(line, char.IsControl));
    }

    [Theory]
    [InlineData("""[]""", "must contain the audiences array")]
    [InlineData("""{"audiences":{}}""", "must contain the audiences array")]
    [InlineData("""{"audiences":[null]}""", "not a JSON object")]
    [InlineData("""{"audiences":["x"]}""", "not a JSON object")]
    [InlineData("""{"audiences":[{"name":"A"}]}""", "no 'id'")]
    [InlineData("""{"audiences":[{"id":" "}]}""", "no 'id'")]
    [InlineData("""{"audiences":[{"id":5}]}""", "no 'id'")]
    [InlineData("""{"audiences":[{"id":"\uD800"}]}""", "not valid JSON")]
    [InlineData("""{"audiences":[{"id":"1","id":"2"}]}""", "not valid JSON")]
    public async Task List_RejectsAMalformedResponse(string body, string message)
    {
        var result = await InvokeAsync(Handler(body), ["audience", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(message, result.Stderr);
        Assert.Contains("Correlation ID  response-correlation", result.Stderr);
    }

    [Fact]
    public async Task List_AMalformedLaterPageWritesNothing()
    {
        var result = await InvokeAsync(
            Handler(Page([AsListed(Testers)], "next"), Page(["""{"name":"B"}"""])), ["audience", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("no 'id'", result.Stderr);
    }

    [Fact]
    public async Task Get_RequestsTheAudienceByGuidAndOutputsItAsReturned()
    {
        var handler = Handler(Testers);
        var result = await InvokeAsync(
            handler, ["audience", "get", Id.ToUpperInvariant(), "--output", "json-compact"], sellerId: "1234567");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Testers.Replace("\\\"", "\""), result.Stdout.Trim().Replace("\\\"", "\""));
        var request = Assert.Single(handler.Requests);
        Assert.Equal($"/{XboxPartnerClient.AudiencesPath}/{Id}", request.RequestUri!.AbsolutePath);
        Assert.Equal("?sellerId=1234567", request.RequestUri!.Query);
    }

    [Fact]
    public async Task Get_NullAndEmptyValuesAreOutputAsReturned()
    {
        var result = await InvokeAsync(Handler(Empty), ["audience", "get", SecondId, "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Empty.Replace("\\\"", "\""), result.Stdout.Trim().Replace("\\\"", "\""));
    }

    [Fact]
    public async Task Get_ShowsTheAudienceAndEachMemberByDefault()
    {
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));

        var result = await InvokeAsync(Handler(Testers), ["audience", "get", Id]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            Lines(
                "Name          Nod Arena testers",
                "Title         Nod Arena",
                "Description   Alpha build",
                $"ID            {Id}",
                "Seat limit    50",
                "Members       2 members",
                "              dev@nodpublishers.com",
                "              Tester@NodPublishers.com"),
            result.Stdout);
    }

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));

    [Fact]
    public async Task Get_RendersARowPerReturnedMember()
    {
        var withUnsafe = Testers.Replace("Tester@NodPublishers.com", "Tester@NodPublishers.com\\n\\u001b[31mx");
        var result = await InvokeAsync(Handler(withUnsafe), ["audience", "get", Id, "--output", "table"]);

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.TrimEnd().Split(Environment.NewLine);
        Assert.Equal(4, lines.Length);
        Assert.Matches(@"^ID\s+NAME\s+TITLE\s+MEMBERS\s+MEMBER$", lines[0]);
        Assert.Matches($@"^{Id}\s+Nod Arena testers\s+Nod Arena\s+2\s+dev@nodpublishers\.com$", lines[2]);
        Assert.Matches($@"^{Id}\s+Nod Arena testers\s+Nod Arena\s+2\s+Tester@NodPublishers\.com  \[31mx$", lines[3]);
        Assert.All(lines, line => Assert.DoesNotContain(line, char.IsControl));
    }

    [Fact]
    public async Task Get_AnAudienceWithNoMembersHasOneRow()
    {
        var result = await InvokeAsync(Handler(Empty), ["audience", "get", SecondId, "--output", "table"]);

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.TrimEnd().Split(Environment.NewLine);
        Assert.Equal(3, lines.Length);
        Assert.Matches($@"^{SecondId}\s+-\s+-\s+0\s+-$", lines[2]);
    }

    [Fact]
    public async Task Get_MembersOnlyWritesAMembersFileThatReadsBackUnchanged()
    {
        var result = await InvokeAsync(Handler(Testers), ["audience", "get", Id, "--members-only"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"dev@nodpublishers.com{Environment.NewLine}Tester@NodPublishers.com{Environment.NewLine}", result.Stdout);
        var path = MembersFile(System.Text.Encoding.UTF8.GetBytes(result.Stdout));
        Assert.Equal(["dev@nodpublishers.com", "Tester@NodPublishers.com"], AudienceCommandFactory.ReadMembersFile(path));
    }

    [Fact]
    public async Task Get_MembersOnlyWritesNothingForNoMembers()
    {
        var result = await InvokeAsync(Handler(Empty), ["audience", "get", SecondId, "--members-only"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stdout);
    }

    [Fact]
    public async Task Get_MembersOnlyFailsWithoutAMembersList()
    {
        var result = await InvokeAsync(Handler($$"""{"id":"{{Id}}"}"""), ["audience", "get", Id, "--members-only"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("has no members list", result.Stderr);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("table")]
    public async Task Get_MembersOnlyCantBeCombinedWithOutput(string format)
    {
        var handler = Handler(Testers);
        var result = await InvokeAsync(handler, ["audience", "get", Id, "--members-only", "--output", format]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("--members-only can't be combined with --output", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("""{"name":"A","members":[]}""", "no 'id'")]
    [InlineData("""{"id":null}""", "no 'id'")]
    [InlineData("""[{"id":"11111111-2222-3333-4444-555555555555"}]""", "not a JSON object")]
    [InlineData("""null""", "not a JSON object")]
    [InlineData("<html></html>", "not valid JSON")]
    public async Task Get_RejectsAMalformedResponse(string body, string message)
    {
        var result = await InvokeAsync(Handler(body), ["audience", "get", Id]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(message, result.Stderr);
        Assert.Contains("Correlation ID  response-correlation", result.Stderr);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "audience_not_found", "HTTP 404")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "audience_authorization_unavailable", "HTTP 503")]
    public async Task Get_GatewayErrorWritesStderrOnly(HttpStatusCode status, string code, string message)
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response($$"""{"title":"Problem","code":"{{code}}","detail":"The audience request failed."}""", status));
        var result = await InvokeAsync(handler, ["audience", "get", Id]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(message, result.Stderr);
        Assert.Contains("The audience request failed.", result.Stderr);
    }

    [Theory]
    [InlineData("", "can't be empty")]
    [InlineData("   ", "can't be empty")]
    [InlineData("1152921504606846976", "Numeric customer group IDs aren't supported")]
    [InlineData("00000000-0000-0000-0000-000000000000", "Playtest audience GUID")]
    public async Task AnInvalidIdFailsBeforeSigningIn(string audienceId, string message)
    {
        foreach (var arguments in new[]
        {
            new[] { "audience", "get", audienceId },
            ["audience", "update", audienceId, "--name", "Nod Rally", "--confirm"],
        })
        {
            var auth = CreateAuth();
            var handler = Handler(Testers);
            var result = await InvokeAsync(handler, arguments, auth: auth);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Invalid audience ID", result.Stderr);
            Assert.Contains(message, result.Stderr);
            Assert.Empty(handler.Requests);
            auth.Verify(service => service.AcquireTokenSilentAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [Theory]
    [InlineData("list")]
    [InlineData("get")]
    public async Task ALoneSurrogateIsAResponseError(string command)
    {
        var body = Testers.Replace("\"Nod Arena testers\"", "\"\\uD800\"");
        string[] arguments = command == "list" ? ["audience", "list"] : ["audience", "get", Id];
        var result = await InvokeAsync(Handler(command == "list" ? Page([body]) : body), arguments);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("not valid JSON", result.Stderr);
        Assert.Contains("Correlation ID  response-correlation", result.Stderr);
    }

    [Theory]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(ObjectDisposedException))]
    public async Task BugsAreNotReportedAsRequestFailures(Type exceptionType)
    {
        var handler = new ThrowingHandler(() => exceptionType == typeof(ArgumentException)
            ? new ArgumentException("bug")
            : new ObjectDisposedException("client"));

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => InvokeAsync(handler, ["audience", "list"]));
        Assert.IsType(exceptionType, exception);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task CallerCancellationIsNotReportedAsARequestFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new ThrowingHandler(() =>
        {
            cancellation.Cancel();
            return new OperationCanceledException(cancellation.Token);
        });

        var result = await InvokeAsync(handler, ["audience", "list"], cancellationToken: cancellation.Token);

        Assert.Equal(130, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Empty(TestEnvironment.WithoutEndpointWarnings(result.Stderr));
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task ATimeoutIsReportedAsARequestFailure()
    {
        var result = await InvokeAsync(
            new ThrowingHandler(() => new TaskCanceledException("timeout")), ["audience", "get", Id]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Request timed out.", result.Stderr);
    }

    [Fact]
    public async Task MissingSellerFailsBeforeAnyRequest()
    {
        var previous = Environment.GetEnvironmentVariable("XBOX_SELLER_ID");
        Environment.SetEnvironmentVariable("XBOX_SELLER_ID", null);
        try
        {
            var handler = Handler(Page([]));
            var result = await InvokeAsync(handler, ["audience", "list"], sellerId: null);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Empty(result.Stdout);
            Assert.Contains("seller", result.Stderr, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(handler.Requests);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XBOX_SELLER_ID", previous);
        }
    }

    [Theory]
    [InlineData("list", "xbox audience list")]
    [InlineData("get", "xbox audience get 11111111-2222-3333-4444-555555555555")]
    public async Task Help_DescribesOutputAndExamples(string command, string example)
    {
        var result = await InvokeAsync(Handler(Testers), ["audience", command, "--help"], addScope: false);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(example, result.Stdout);
        Assert.Contains("--seller-id", result.Stdout);
        Assert.Contains(command == "get" ? "--members-only" : "--name <text>", result.Stdout);
    }

    [Fact]
    public async Task Create_SendsTheKeyAndPostsTheTrimmedMembersOnce()
    {
        var file = MembersFile([.. "\uFEFF"u8.ToArray(), .. "  dev@nodpublishers.com \r\n\r\n \nTester@NodPublishers.com\nDev@nodpublishers.com"u8.ToArray()]);
        var handler = new XboxPartnerHttpMessageHandler(Response(Testers, HttpStatusCode.Created));
        var result = await InvokeAsync(handler, [
            "audience", "create", "--name", "Nod Arena testers", "--player-title", "Nod Arena",
            "--player-description", "Alpha build", "--members-file", file, "-y", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/" + XboxPartnerClient.AudiencesPath, request.RequestUri!.AbsolutePath);
        Assert.Equal("?sellerId=seller-1", request.RequestUri!.Query);
        Assert.True(Guid.TryParse(IdempotencyKey(request), out _));
        Assert.Equal(
            """{"name":"Nod Arena testers","playerTitle":"Nod Arena","playerDescription":"Alpha build","members":["dev@nodpublishers.com","Tester@NodPublishers.com"]}""",
            request.Body);
    }

    [Fact]
    public async Task Create_SendsAGivenKeyAndNoMembersByDefault()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Empty, HttpStatusCode.Created));
        var result = await InvokeAsync(handler, [
            "audience", "create", "--name", "Nod Rally", "--player-title", "Nod Rally",
            "--idempotency-key", "key-1", "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("key-1", IdempotencyKey(request));
        Assert.Equal("""{"name":"Nod Rally","playerTitle":"Nod Rally","members":[]}""", request.Body);
    }

    private static string IdempotencyKey(CapturedHttpRequest request) =>
        request.Headers.Single(h => h.Key.Equals("Idempotency-Key", StringComparison.OrdinalIgnoreCase)).Value.Single();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadMembersFile_ReadsUtf16WithAByteOrderMark(bool bigEndian)
    {
        var file = MembersFile(new System.Text.UnicodeEncoding(bigEndian, byteOrderMark: true)
            .GetPreamble().Concat(new System.Text.UnicodeEncoding(bigEndian, false).GetBytes("dev@nodpublishers.com\r\nTester@NodPublishers.com\r\n")).ToArray());

        Assert.Equal(["dev@nodpublishers.com", "Tester@NodPublishers.com"], AudienceCommandFactory.ReadMembersFile(file));
    }

    [Fact]
    public async Task Update_OfDetailsReadsTheEtagThenPatchesWithIfMatch()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Testers), Response(Testers));
        var result = await InvokeAsync(handler, ["audience", "update", Id.ToUpperInvariant(), "--name", "Nod Rally testers", "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        var patch = handler.Requests[1];
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal($"/{XboxPartnerClient.AudiencesPath}/{Id}", patch.RequestUri!.AbsolutePath);
        Assert.Equal("?sellerId=seller-1", patch.RequestUri!.Query);
        Assert.Equal("\"v1\"", patch.Headers.Single(h => h.Key.Equals("If-Match", StringComparison.OrdinalIgnoreCase)).Value.Single());
        Assert.Equal("""{"name":"Nod Rally testers"}""", patch.Body);
    }

    [Fact]
    public async Task Update_WithIfMatchReadsNothingAndQuotesIt()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Testers));
        var result = await InvokeAsync(handler, [
            "audience", "update", Id, "--player-title", "Nod Rally", "--if-match", "v9", "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        var patch = Assert.Single(handler.Requests);
        Assert.Equal("\"v9\"", patch.Headers.Single(h => h.Key.Equals("If-Match", StringComparison.OrdinalIgnoreCase)).Value.Single());
        Assert.Equal("""{"playerTitle":"Nod Rally"}""", patch.Body);
    }

    [Fact]
    public async Task Update_OfOnlyTheMembersReadsNothingAndSendsNoIfMatch()
    {
        var file = MembersFile(" \r\n\n"u8.ToArray());
        var handler = new XboxPartnerHttpMessageHandler(Response(Testers));
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--members-file", file, "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        var patch = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.DoesNotContain("If-Match", patch.Headers.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("""{"members":[]}""", patch.Body);
    }

    [Fact]
    public async Task Update_AnEmptyDescriptionIsSentToClearIt()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Testers), Response(Testers));
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--player-description", "", "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("""{"playerDescription":""}""", handler.Requests[1].Body);
    }

    [Fact]
    public async Task Update_AMissingEtagIsAResponseErrorNotACrash()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Without(Testers, "etag")));
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--name", "Nod Rally testers", "--confirm"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Update_APartialUpdateSaysTheMembersMightNotHaveChanged()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(
            """{"status":502,"code":"audience_partially_updated"}""", HttpStatusCode.BadGateway));
        var result = await InvokeAsync(handler, [
            "audience", "update", Id, "--name", "Nod Rally testers", "--if-match", "\"v1\"", "--confirm"]);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("might not have been replaced", result.Stderr);
    }

    [Fact]
    public async Task Update_ExplainsAStaleEtag()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(
            """{"status":412,"code":"audience_version_conflict"}""", HttpStatusCode.PreconditionFailed));
        var result = await InvokeAsync(handler, [
            "audience", "update", Id, "--name", "Nod Rally testers", "--if-match", "\"v0\"", "--confirm"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"xbox audience get {Id}", result.Stderr);
    }

    [Theory]
    [InlineData("invalid-utf8")]
    [InlineData("too-many")]
    [InlineData("missing-file")]
    [InlineData("long-name")]
    [InlineData("blank-title")]
    [InlineData("bad-key")]
    [InlineData("update-without-changes")]
    [InlineData("blank-update-name")]
    [InlineData("long-update-name")]
    [InlineData("weak-etag")]
    [InlineData("not-confirmed")]
    public async Task InvalidWrites_FailBeforeAnyRequest(string scenario)
    {
        var members = MembersFile("dev@nodpublishers.com"u8.ToArray());
        string[] arguments = scenario switch
        {
            "invalid-utf8" => ["audience", "create", "--name", "Nod Rally", "--player-title", "Nod Rally", "--members-file", MembersFile([0x64, 0xFF, 0x0A]), "-y"],
            "too-many" => ["audience", "update", Id, "--members-file",
                MembersFile(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Range(0, 1001).Select(i => $"p{i}@nodpublishers.com")))), "-y"],
            "missing-file" => ["audience", "update", Id, "--members-file", members + ".missing", "-y"],
            "long-name" => ["audience", "create", "--name", new string('n', 201), "--player-title", "Nod Rally", "-y"],
            "blank-title" => ["audience", "create", "--name", "Nod Rally", "--player-title", " ", "-y"],
            "bad-key" => ["audience", "create", "--name", "Nod Rally", "--player-title", "Nod Rally", "--idempotency-key", new string('k', 51), "-y"],
            "update-without-changes" => ["audience", "update", Id, "-y"],
            "blank-update-name" => ["audience", "update", Id, "--name", " ", "--members-file", members, "-y"],
            "long-update-name" => ["audience", "update", Id, "--name", new string('n', 201), "-y"],
            "weak-etag" => ["audience", "update", Id, "--name", "Nod Rally", "--if-match", "W/\"v1\"", "-y"],
            _ => ["audience", "update", Id, "--members-file", members],
        };
        var handler = Handler(Testers);
        var result = await InvokeAsync(handler, arguments);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.DoesNotContain("dev@nodpublishers.com", result.Stderr);
        if (scenario == "update-without-changes")
        {
            Assert.Contains("there's nothing to change", result.Stderr);
        }
        else if (scenario is "blank-title")
        {
            Assert.Contains("Invalid --player-title", result.Stderr);
        }
        else if (scenario is "bad-key")
        {
            Assert.Contains("--idempotency-key must be 1 to 50", result.Stderr);
        }
        else if (scenario is "weak-etag")
        {
            Assert.Contains("--if-match must be one etag", result.Stderr);
        }
        else if (scenario.EndsWith("-update-name", StringComparison.Ordinal))
        {
            Assert.Contains("Invalid --name", result.Stderr);
        }
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    public async Task MembersFileProblems_NameTheirPhysicalLinesAndSendNothing(string command)
    {
        var file = MembersFile(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",
            "dev@nodpublishers.com", "", "  ", "Dev Lead <lead@nodpublishers.com>", "tester@nodpublishers.com",
            "nodpublishers.com", "", " qa\u200B@nodpublishers.com ", "DEV@NodPublishers.com",
            "q\U000E0041a@nodpublishers.com")));
        string[] arguments = command == "create"
            ? ["audience", "create", "--name", "Nod Rally", "--player-title", "Nod Rally", "--members-file", file, "-y"]
            : ["audience", "update", Id, "--members-file", file, "-y"];
        var handler = Handler(Testers);
        var result = await InvokeAsync(handler, arguments);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.EndsWith(
            string.Join(Environment.NewLine,
                $"✗ Error       The members file '{file}' has lines to fix, so nothing was sent:",
                "                line 4: not a plain email address",
                "                line 6: not a plain email address",
                "                line 8: has an invisible character",
                "                line 10: has an invisible character"),
            result.Stderr.Trim());
    }

    [Fact]
    public async Task MembersFileProblems_AreNamedBeforeTheMemberLimit()
    {
        var file = MembersFile(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",
            Enumerable.Range(0, 1000).Select(i => $"p{i}@nodpublishers.com").Prepend("Email"))));
        var handler = Handler(Testers);
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--members-file", file, "-y"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Contains("line 1: not a plain email address", result.Stderr);
    }

    [Fact]
    public async Task MembersFileProblems_ListTenAndCountTheRest()
    {
        var file = MembersFile(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Repeat("dev", 12))));
        var handler = Handler(Testers);
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--members-file", file, "-y"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Contains("line 10: not a plain email address", result.Stderr);
        Assert.DoesNotContain("line 11", result.Stderr);
        Assert.Contains("and 2 more", result.Stderr);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "downstream_request_rejected", "Partner Center rejected the request")]
    [InlineData(HttpStatusCode.BadGateway, "audience_update_preflight_failed", "couldn't be checked")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "audience_write_not_available", "aren't available right now")]
    [InlineData(HttpStatusCode.GatewayTimeout, "audience_write_not_sent", "timed out before it reached")]
    [InlineData(HttpStatusCode.Forbidden, "audience_write_forbidden", "Playtests aren't enabled for this seller, or audience changes aren't available for it, so the audience wasn't changed.")]
    [InlineData(HttpStatusCode.Forbidden, "audience_permission_denied", "for access, or pass --seller-id if you meant another seller.")]
    [InlineData(HttpStatusCode.Conflict, "audience_write_rejected", "may have conflicted with another change")]
    public async Task KnownRefusals_AreNotWritten(HttpStatusCode status, string code, string explanation)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response($$"""{"status":{{(int)status}},"code":"{{code}}"}""", status));
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--members-file", MembersFile([]), "-y"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(handler.Requests);
        Assert.Contains(explanation, Unwrapped(result.Stderr));
        Assert.Contains("wasn't changed", result.Stderr);
        Assert.DoesNotContain("unknown", result.Stderr);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "audience_name_exists", "already has an audience with that name")]
    [InlineData(HttpStatusCode.BadRequest, "audience_seat_limit_exceeded", "seat limit")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "idempotency_key_reused", "Use a new key")]
    public async Task Create_TypedRefusalsAreNotCreated(HttpStatusCode status, string code, string text)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response($$"""{"status":{{(int)status}},"code":"{{code}}"}""", status));
        var result = await InvokeAsync(handler, CreateArguments());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(text, result.Stderr);
        Assert.Contains("wasn't created", result.Stderr);
    }

    [Fact]
    public async Task Create_ARejectedRetryWarnsThatAPartialAudienceMayRemain()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response("""{"status":409,"code":"audience_write_rejected"}""", HttpStatusCode.Conflict));
        var result = await InvokeAsync(handler, CreateArguments());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("partly created", result.Stderr);
        Assert.Contains("To check, run: xbox audience list --name 'Nod Arena testers'", result.Stderr);
        Assert.DoesNotContain("wasn't created", result.Stderr);
    }

    [Fact]
    public async Task Update_IfMatchWithOnlyMembersFailsBeforeAnyRequest()
    {
        var handler = new XboxPartnerHttpMessageHandler();
        var result = await InvokeAsync(
            handler, ["audience", "update", Id, "--members-file", MembersFile([]), "--if-match", "v1", "-y"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--if-match applies only to the name, title, and description", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task List_DropsAnAudienceRepeatedOnALaterPage()
    {
        var first = AsListed(Testers);
        var handler = new XboxPartnerHttpMessageHandler(
            Response(Page([first], "next")), Response(Page([first, AsListed(Empty)])));
        var result = await InvokeAsync(handler, ["audience", "list", "--output", "json-compact"], sellerId: "1234567");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($$"""{"audiences":[{{first}},{{AsListed(Empty)}}]}""", result.Stdout.Trim());
    }

    [Fact]
    public async Task Update_ANotAppliedChangeTellsYouToRunItAgain()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Testers), Response(
            """{"status":503,"code":"audience_update_not_applied"}""", HttpStatusCode.ServiceUnavailable));
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--player-title", "Nod Arena beta", "-y"]);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("might not have been applied", result.Stderr);
        Assert.Contains("Run the same command again", result.Stderr);
        Assert.Contains($"To check its stored details and members, run: xbox audience get {Id}", result.Stderr);
    }

    [Fact]
    public async Task AnUpdateRejectedWith400_UsesTheGenericMessage()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(
            """{"status":400,"code":"audience_write_rejected"}""", HttpStatusCode.BadRequest));
        var result = await InvokeAsync(handler, ["audience", "update", Id, "--members-file", MembersFile([]), "-y"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("Partner Center rejected the change", result.Stderr);
        Assert.DoesNotContain("partly created", result.Stderr);
        Assert.DoesNotContain("unknown", result.Stderr);
    }

    [Fact]
    public async Task Create_ARejectedRetryChecksTheSameSellerAsTheCommand()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response("""{"status":409,"code":"audience_write_rejected"}""", HttpStatusCode.Conflict));
        var result = await InvokeAsync(handler, CreateArguments(), sellerId: "7654321");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("xbox audience list --name", result.Stderr);
        Assert.Contains("--seller-id 7654321", result.Stderr);
    }

    [Theory]
    [InlineData("--player-title", 201)]
    [InlineData("--player-description", 2001)]
    public async Task Create_ATextOverItsLimitFailsBeforeAnyRequest(string option, int length)
    {
        var handler = new XboxPartnerHttpMessageHandler();
        var result = await InvokeAsync(handler, ["audience", "create", "--name", "Nod Arena testers", "--player-title", option == "--player-title" ? new string('x', length) : "Nod Arena", "--player-description", option == "--player-description" ? new string('x', length) : "Nod", "-y"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"Invalid {option}: it can't be longer than", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("plain-504")]
    [InlineData("outcome-unknown")]
    [InlineData("create-in-progress")]
    [InlineData("unreadable-success")]
    [InlineData("transport")]
    public async Task SentButUnconfirmedCreates_AreUnknownAndNotRetried(string scenario)
    {
        HttpMessageHandler handler = scenario switch
        {
            "plain-504" => new XboxPartnerHttpMessageHandler(Response("<html>dev@nodpublishers.com</html>", HttpStatusCode.GatewayTimeout)),
            "outcome-unknown" => new XboxPartnerHttpMessageHandler(Response(
                """{"status":504,"code":"audience_create_outcome_unknown"}""", HttpStatusCode.GatewayTimeout)),
            "create-in-progress" => new XboxPartnerHttpMessageHandler(Response(
                """{"status":409,"code":"audience_create_in_progress"}""", HttpStatusCode.Conflict)),
            "unreadable-success" => new XboxPartnerHttpMessageHandler(Response(
                """{"members":["dev@nodpublishers.com"]""", HttpStatusCode.Created)),
            _ => new ThrowingHandler(() => new HttpRequestException("connection reset")),
        };
        var result = await InvokeAsync(handler, [.. CreateArguments(), "--idempotency-key", "key-1"]);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("it is unknown whether", result.Stderr);
        Assert.Contains("--idempotency-key key-1", result.Stderr);
        Assert.Contains("xbox audience list --name", result.Stderr);
        Assert.DoesNotContain("dev@nodpublishers.com", result.Stderr);
        Assert.Equal(1, handler switch
        {
            XboxPartnerHttpMessageHandler captured => captured.Requests.Count,
            ThrowingHandler throwing => throwing.Requests,
            _ => 0,
        });
    }

    [Theory]
    [InlineData("create", "xbox audience list")]
    [InlineData("update", $"xbox audience get {Id}")]
    public async Task WriteCanceledAfterSending_IsUnknownAndNotRetried(string command, string recovery)
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new ThrowingHandler(() =>
        {
            cancellation.Cancel();
            return new OperationCanceledException(cancellation.Token);
        });

        var result = await InvokeAsync(handler, WriteArguments(command), cancellationToken: cancellation.Token);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Equal(1, handler.Requests);
        Assert.Contains("it is unknown whether", result.Stderr);
        Assert.Contains(recovery, result.Stderr);
        Assert.Contains("Correlation ID  ", result.Stderr);
        Assert.Contains("Request canceled.", result.Stderr);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    public async Task WriteCanceledBeforeSending_SendsNothing(string command)
    {
        using var cancellation = new CancellationTokenSource();
        var auth = CreateAuth();
        auth.Setup(service => service.AcquireTokenSilentAsync(It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ThrowsAsync(new OperationCanceledException(cancellation.Token));
        var handler = Handler(Testers);

        var result = await InvokeAsync(handler, WriteArguments(command), auth: auth, cancellationToken: cancellation.Token);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(
            $"Canceled before the request was sent, so the audience wasn't {(command == "create" ? "created" : "changed")}.",
            result.Stderr);
        Assert.Empty(handler.Requests);
    }

    private static string[] CreateArguments() =>
        ["audience", "create", "--name", "Nod Arena testers", "--player-title", "Nod Arena", "-y"];

    private static string[] WriteArguments(string command) => command == "create"
        ? CreateArguments()
        : ["audience", "update", Id, "--members-file", MembersFile([]), "-y"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateDryRun_ReadsTheAudienceWritesTheChangesAndSendsNoWrite(bool confirm)
    {
        var file = MembersFile("DEV@nodpublishers.com\nnew@nodpublishers.com\nNew@nodpublishers.com"u8.ToArray());
        string[] arguments = ["audience", "update", Id, "--name", "Nod Arena beta testers", "--player-title", "Nod Rally",
            "--members-file", file, "--dry-run", "--output", "json-compact"];
        var handler = Handler(Testers);
        var result = await InvokeAsync(handler, confirm ? [.. arguments, "-y"] : arguments);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $$$"""{"id":"{{{Id}}}","name":{"current":"Nod Arena testers","new":"Nod Arena beta testers"},"playerTitle":{"current":"Nod Arena","new":"Nod Rally"},"members":{"currentCount":2,"newCount":2,"added":["new@nodpublishers.com"],"removed":["Tester@NodPublishers.com"]}}""",
            result.Stdout.Trim());
        Assert.Contains($"Dry run: audience {Id} under seller seller-1 wasn't changed.", result.Stderr);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task UpdateDryRun_WithOnlyAName_LeavesMembersOut()
    {
        var handler = Handler(Empty);
        var result = await InvokeAsync(
            handler, ["audience", "update", SecondId, "--name", "Nod Rally", "--dry-run", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($$$"""{"id":"{{{SecondId}}}","name":{"current":null,"new":"Nod Rally"}}""", result.Stdout.Trim());
        Assert.Equal(HttpMethod.Get, Assert.Single(handler.Requests).Method);
    }

    [Fact]
    public async Task UpdateDryRun_RefusesTableOutputBeforeAnyRequest()
    {
        var handler = Handler(Testers);
        var result = await InvokeAsync(
            handler, ["audience", "update", Id, "--members-file", MembersFile([]), "--dry-run", "--output", "table"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("--dry-run can't write a table", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UpdateConfirmedInATerminal_SendsOnlyTheUpdate()
    {
        var handler = Handler(Testers);
        var result = await InvokeAsync(
            handler, ["audience", "update", Id, "--members-file", MembersFile([]), "-y"], interactive: true);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(HttpMethod.Patch, Assert.Single(handler.Requests).Method);
    }

    [Fact]
    public async Task CreatePrompt_ShowsTheAudienceBeforeAsking()
    {
        var file = MembersFile("dev@nodpublishers.com\nnew@nodpublishers.com"u8.ToArray());
        var handler = Handler(Testers);
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        var result = await InvokeAsync(
            handler,
            ["audience", "create", "--name", "Nod Arena testers", "--player-title", "Nod Arena alpha", "--player-description", "Closed alpha", "--members-file", file],
            interactive: true, input: "n");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Equal(
            Lines(
                "✓ Audience    Nod Arena testers           2 members",
                "  Title       Nod Arena alpha",
                "  Description  Closed alpha",
                string.Empty,
                "? Confirm     Create \"Nod Arena testers\"?  [y/N] ✗ Confirm     Canceled                    No audience was created."),
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Theory]
    [InlineData("n", false)]
    [InlineData("y", true)]
    public async Task UpdatePrompt_ShowsTheRenameAndMemberChangesBeforeAsking(string answer, bool written)
    {
        var file = MembersFile("dev@nodpublishers.com\nnew@nodpublishers.com"u8.ToArray());
        var handler = Handler(Testers, Testers);
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        var result = await InvokeAsync(
            handler, ["audience", "update", Id, "--name", "Nod Arena beta testers", "--members-file", file, "--output", "json-compact"],
            interactive: true, input: answer);

        Assert.Equal(written ? 0 : 1, result.ExitCode);
        var prompt = result.Stderr[..(result.Stderr.IndexOf("[y/N]", StringComparison.Ordinal) + "[y/N] ".Length)];
        Assert.Equal(
            Lines(
                "✓ Audience    Nod Arena testers           2 members",
                "  Name        Nod Arena testers → Nod Arena beta testers",
                "  Members     2 members → 2 members       1 added · 1 removed",
                "              + new@nodpublishers.com",
                "              - Tester@NodPublishers.com",
                string.Empty,
                "? Confirm     Update \"Nod Arena testers\"?  [y/N] "),
            TestEnvironment.WithoutEndpointWarnings(prompt) + Environment.NewLine);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        if (written)
        {
            // The etag is the one read for the preview.
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
            Assert.Contains("If-Match", handler.Requests[1].Headers.Keys, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Single(handler.Requests);
            Assert.Empty(result.Stdout);
        }
    }

    [Fact]
    public async Task UpdatePrompt_ListsAFewMembersAndPointsToDryRunForTheRest()
    {
        var added = Enumerable.Range(0, AudienceCommandFactory.MaxPromptedMembers + 2).Select(i => $"p{i}@nodpublishers.com");
        var file = MembersFile(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", added)));
        var handler = Handler(Empty);
        var result = await InvokeAsync(
            handler, ["audience", "update", SecondId, "--members-file", file], interactive: true, input: "n");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"+ p{AudienceCommandFactory.MaxPromptedMembers - 1}@nodpublishers.com", result.Stderr);
        Assert.DoesNotContain($"p{AudienceCommandFactory.MaxPromptedMembers}@nodpublishers.com", result.Stderr);
        Assert.Contains("+ 2 more | --dry-run lists every change", StepRowText.Flat(result.Stderr));
        Assert.Contains($"Update audience {SecondId}?", result.Stderr);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("create", "xbox audience create --name \"Nod Arena testers\" --player-title")]
    [InlineData("update", "xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt")]
    public async Task WriteHelp_DescribesMembersFilesAndExitCodes(string command, string example)
    {
        var result = await InvokeAsync(Handler(Testers), ["audience", command, "--help"], addScope: false);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(example, result.Stdout);
        Assert.Contains("--members-file <path>", result.Stdout);
        Assert.Contains("--player-title <text>", result.Stdout);
        Assert.Contains("--confirm", result.Stdout);
        Assert.Contains(command == "create" ? "--idempotency-key <key>" : "--if-match <etag>", result.Stdout);
        var help = string.Join(' ', result.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("customer groups Write", help);
        Assert.Contains("outcome is unknown", help);
    }

    private const string Ready =
        $$"""{"requestId":"{{SecondId}}","quantity":2,"status":"Ready","createdAt":"2026-01-02T03:04:05Z","name":"Nod Arena alpha"}""";

    [Fact]
    public async Task AccessCodeRequest_PostsOnceWithTheKeyAndTheTrimmedName()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Ready, HttpStatusCode.Created));
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", $"{{{Id.ToUpperInvariant()}}}", "--quantity", "2",
            "--name", "  Nod Arena alpha  ", "--idempotency-key", "key-1", "--confirm", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith($"/{Id}/access-code-requests", request.RequestUri!.AbsolutePath);
        Assert.Equal("key-1", IdempotencyKey(request));
        Assert.Equal("""{"quantity":2,"name":"Nod Arena alpha"}""", request.Body);
    }

    [Theory]
    [InlineData("Requested")]
    [InlineData("Failed")]
    public async Task AccessCodeRequest_ARequestThatIsntReadyEndsWithExit2(string status)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(Ready.Replace("\"Ready\"", $"\"{status}\""), HttpStatusCode.Created));
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "2", "--name", "Nod Arena alpha", "--confirm"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Contains(
            $"The request is {status}, not Ready, so it has no codes to download, and won't get any later. Its codes "
                + "still count against the audience's allowance.",
            TestEnvironment.WithoutEndpointWarnings(result.Stderr).ReplaceLineEndings(" "));
    }

    [Theory]
    [InlineData("   ", "Invalid --name: it can't be empty.")]
    [InlineData("a\tb", "Invalid --name: it can't have a line break, a tab, or another control or formatting character.")]
    [InlineData("a\u200Bb", "Invalid --name: it can't have a line break, a tab, or another control or formatting character.")]
    [InlineData("a\u2028b", "Invalid --name: it can't have a line break, a tab, or another control or formatting character.")]
    [InlineData("a\u2029b", "Invalid --name: it can't have a line break, a tab, or another control or formatting character.")]
    public async Task AccessCodeRequest_AnInvalidNameFailsBeforeAnyRequest(string name, string error)
    {
        var handler = Handler(Ready);
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "2", "--name", name, "--confirm"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(error, result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AccessCodeRequest_TheNameLimitCountsTheTrimmedName()
    {
        var longest = new string('a', AudienceCommandFactory.MaxCodeRequestNameLength);
        var tooLong = await InvokeAsync(Handler(Ready), [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "2", "--name", longest + "a", "--confirm"]);
        var handler = new XboxPartnerHttpMessageHandler(Response(Ready, HttpStatusCode.Created));
        var padded = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "2", "--name", $" {longest} ", "--confirm"]);

        Assert.Contains("Invalid --name: it can't be longer than 100 characters.", tooLong.Stderr);
        Assert.Equal(0, padded.ExitCode);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "access_code_allowance_exceeded",
        "The request is more than the audience or the seller can still request, so no codes were requested. To see how many are left, run: xbox audience access-code list --audience-id 11111111-2222-3333-4444-555555555555 --seller-id seller-1 --base-url https://gateway.example")]
    [InlineData(HttpStatusCode.Conflict, "access_codes_unavailable", "Access codes aren't available right now, so none were requested. Try again later.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "access_codes_unavailable", "Access codes aren't available right now, so none were requested. Try again later.")]
    [InlineData(HttpStatusCode.NotFound, "audience_not_found", "This seller has no audience with that ID, so no codes were requested.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "idempotency_key_reused",
        "That idempotency key was already used for a different request, so no codes were requested. Use a new key.")]
    [InlineData(HttpStatusCode.GatewayTimeout, "audience_write_not_sent",
        "The request timed out before it reached Partner Center, so no codes were requested. Try again.")]
    [InlineData(HttpStatusCode.BadGateway, "downstream_authentication_failed",
        "Partner Center refused the request, so no codes were requested.")]
    [InlineData(HttpStatusCode.Forbidden, "audience_write_forbidden",
        "Playtests aren't enabled for this seller, or access codes aren't available for it, so no codes were requested.")]
    [InlineData(HttpStatusCode.TooManyRequests, "downstream_throttled",
        "The request was throttled, so no codes were requested. Wait before retrying.")]
    public async Task AccessCodeRequest_ADefiniteRefusalSaysNothingWasRequested(HttpStatusCode status, string code, string message)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response($$"""{"title":"Problem","code":"{{code}}"}""", status));
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "2", "--name", "Nod Arena alpha", "--confirm"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(message, Unwrapped(result.Stderr));
        Assert.Contains($"Status HTTP {(int)status}", Unwrapped(result.Stderr));
    }

    [Fact]
    public async Task AccessCodeRequest_ARejectionShowsTheServicesDetail()
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(
            """{"title":"Problem","code":"audience_write_rejected","detail":"Quantity is more than 100."}""", HttpStatusCode.BadRequest));
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "200", "--name", "Nod Arena alpha", "--confirm"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            Lines(
                $"✓ Audience    {Id}",
                "✓ Confirm     Request 200 codes as \"Nod Arena alpha\"?  --confirm",
                "✗ Error           Partner Center rejected the request, so no codes were requested.",
                "  Status          HTTP 400",
                "  Detail          Quantity is more than 100.",
                "  Correlation ID  response-correlation"),
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Fact]
    public async Task AccessCodeRequest_AnUnknownOutcomeGivesARetryWithTheSameKey()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response("""{"title":"Problem","code":"access_code_request_outcome_unknown"}""", HttpStatusCode.GatewayTimeout));
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", $"{{{Id.ToUpperInvariant()}}}", "--quantity", "2",
            "--name", "Nod Arena alpha", "--idempotency-key", "key-1", "--confirm"]);

        Assert.Equal(3, result.ExitCode);
        var stderr = Unwrapped(result.Stderr);
        Assert.Contains(
            $"send the same idempotency key: xbox audience access-code request --audience-id {Id} --quantity 2 "
                + "--name 'Nod Arena alpha' --idempotency-key key-1 --seller-id seller-1 --base-url https://gateway.example",
            stderr);
        Assert.Contains($"To check what was requested first: xbox audience access-code list --audience-id {Id} --seller-id seller-1", stderr);
    }

    [Fact]
    public async Task AccessCodeRequestPrompt_ShowsTheAudienceAndCountBeforeAsking()
    {
        var handler = Handler(Ready);
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        var result = await InvokeAsync(
            handler,
            ["audience", "access-code", "request", "--audience-id", Id.ToUpperInvariant(), "--quantity", "2", "--name", "Nod Arena alpha"],
            interactive: true, input: "n");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Equal(
            Lines(
                $"✓ Audience    {Id}",
                string.Empty,
                "? Confirm     Request 2 codes as \"Nod Arena alpha\"?  [y/N] ✗ Confirm     Canceled                    No codes were requested."),
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Fact]
    public async Task AccessCodeRequest_OutsideATerminalNeedsConfirm()
    {
        var handler = Handler(Ready);
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "request", "--audience-id", Id, "--quantity", "2", "--name", "Nod Arena alpha"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--confirm", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AccessCodeList_ShowsTheAllowanceAndEachRequest()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response($$"""{"requests":[{{Ready}}],"maxCodesPerRequest":100,"remainingCodeAllowance":48}"""));
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        var result = await InvokeAsync(handler, ["audience", "access-code", "list", "--audience-id", Id]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            Lines(
                "Codes left         48",
                "Most per request   100",
                $"Request            Nod Arena alpha · Ready · 2 codes · {SecondId}"),
            result.Stdout);
        Assert.EndsWith($"/{Id}/access-code-requests", handler.Requests[0].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task AccessCodeDownload_ShowsOnlyTheCountUnlessAskedForTheCodes()
    {
        var body = $$"""{"requestId":"{{SecondId}}","codes":["AAAA-1111","BBBB-2222"]}""";
        var handler = Handler(body);
        var terminal = await InvokeAsync(handler, ["audience", "access-code", "download", SecondId, "--audience-id", Id]);
        var codes = await InvokeAsync(Handler(body), ["audience", "access-code", "download", SecondId, "--audience-id", Id, "--codes-only"]);
        var json = await InvokeAsync(Handler(body), ["audience", "access-code", "download", SecondId, "--audience-id", Id, "--output", "json"]);

        Assert.Equal(0, terminal.ExitCode);
        Assert.EndsWith($"/{Id}/access-code-requests/{SecondId}/codes", handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.Contains("2 codes", terminal.Stdout);
        Assert.DoesNotContain("AAAA-1111", terminal.Stdout + terminal.Stderr);
        Assert.Equal(0, codes.ExitCode);
        Assert.Equal(Lines("AAAA-1111", "BBBB-2222"), codes.Stdout);
        Assert.Equal(0, json.ExitCode);
        Assert.Equal(
            ["AAAA-1111", "BBBB-2222"],
            JsonNode.Parse(json.Stdout)!["codes"]!.AsArray().Select(code => code!.GetValue<string>()));
    }

    [Fact]
    public async Task AccessCodeDownload_CodesOnlyCantBeCombinedWithOutput()
    {
        var handler = Handler("""{"requestId":"x","codes":[]}""");
        var result = await InvokeAsync(handler, [
            "audience", "access-code", "download", SecondId, "--audience-id", Id, "--codes-only", "--output", "json"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--codes-only can't be combined with --output", result.Stderr);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AccessCodeDownload_ANotReadyRequestPointsToTheList()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response("""{"title":"Problem","code":"access_code_request_not_ready","detail":"The request isn't Ready."}""", HttpStatusCode.Conflict));
        var result = await InvokeAsync(handler, ["audience", "access-code", "download", SecondId, "--audience-id", Id]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(
            $"The request isn't Ready, so nothing was downloaded. To see its status, run: xbox audience access-code list --audience-id {Id} --seller-id seller-1",
            Unwrapped(result.Stderr));
        Assert.Contains("Status HTTP 409", Unwrapped(result.Stderr));
    }

    [Fact]
    public async Task AccessCodeDownload_AMalformedResponseNeverEchoesTheBody()
    {
        var result = await InvokeAsync(Handler("""{"requestId":"x","codes":["SECRET-CODE" """), [
            "audience", "access-code", "download", SecondId, "--audience-id", Id, "--verbose"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.DoesNotContain("SECRET-CODE", result.Stdout + result.Stderr);
    }

    // Stderr with each row's wrapped lines and repeated spaces joined, to check a message wherever it wraps.
    private static string Unwrapped(string text) =>
        System.Text.RegularExpressions.Regex.Replace(TestEnvironment.WithoutEndpointWarnings(text), @"\s+", " ");

    private static string MembersFile(byte[] contents)
    {
        var path = Path.Combine(Path.GetTempPath(), $"audience-members-{Guid.NewGuid():N}.txt");
        File.WriteAllBytes(path, contents);
        return path;
    }

    private static XboxPartnerHttpMessageHandler Handler(params string[] responses) =>
        new(responses.Select(response => Response(response)).ToArray());

    private static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        response.Headers.Add("x-ms-correlation-id", "response-correlation");
        return response;
    }

    private static Mock<AuthenticationService> CreateAuth()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["AzureAd:ClientId"] = "test-client",
                ["AzureAd:TenantId"] = "test-tenant",
                ["AzureAd:Scopes"] = "api://test/.default",
            }).Build();
        var account = Mock.Of<IAccount>(
            account => account.HomeAccountId == new AccountId("id", "user", "test-tenant"));
        var auth = new Mock<AuthenticationService>(configuration);
        auth.Setup(service => service.GetCachedAccountAsync(It.IsAny<CancellationToken>())).ReturnsAsync(account);
        auth.Setup(service => service.AcquireTokenSilentAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AuthenticationResult(
            "access-token", false, "user", DateTimeOffset.UtcNow.AddHours(1),
            DateTimeOffset.UtcNow.AddHours(1), "test-tenant", account,
            "id-token", ["api://test/.default"], Guid.NewGuid()));
        return auth;
    }

    private static async Task<CapturedInvocation> InvokeAsync(
        HttpMessageHandler handler,
        string[] arguments,
        Mock<AuthenticationService>? auth = null,
        string? sellerId = "seller-1",
        bool addScope = true,
        CancellationToken cancellationToken = default,
        bool interactive = false,
        string? input = null)
    {
        auth ??= CreateAuth();
        using var httpClient = new HttpClient(handler);
        var root = Program.BuildRootCommand(audienceCommandFactory: () => AudienceCommandFactory.Create(
            configuration => new XboxPartnerClient(configuration, httpClient, auth.Object),
            new XboxPartnerJobDependencies((_, _) => Task.CompletedTask, () => DateTimeOffset.UtcNow, TerminalPrompt.Default with { IsTerminal = () => interactive })));
        var args = new List<string>(arguments);
        if (addScope)
        {
            args.AddRange(["--base-url", "https://gateway.example"]);
            if (sellerId != null)
            {
                args.AddRange(["--seller-id", sellerId]);
            }
        }

        var oldOut = Console.Out;
        var oldError = Console.Error;
        var oldIn = Console.In;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            if (input is not null)
            {
                Console.SetIn(new StringReader(input + Environment.NewLine));
            }
            ContextResolver.ReadIdentityAsync = _ => SignedInIdentity.FromCacheAsync(auth.Object, CancellationToken.None);
            ContextStore.DefaultDirectory = () => Path.Combine(Path.GetTempPath(), $"audience-tests-{Guid.NewGuid():N}");

            var parseResult = await Program.ResolveContextAsync(root.Parse(args.ToArray(), Program.NoResponseFileConfig), args);
            // The default handler is off so that exceptions the command lets through reach the test.
            var exitCode = parseResult is null ? 1 : await parseResult.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellationToken);
            return new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
            Console.SetIn(oldIn);
            TestEnvironment.Reset();
        }
    }

    private sealed record CapturedInvocation(int ExitCode, string Stdout, string Stderr);

    private sealed class ThrowingHandler(Func<Exception> exception) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            throw exception();
        }
    }
}
