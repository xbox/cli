// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json.Nodes;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Safety;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Named options such as <c>--build</c> set one request field each, alone or alongside
/// <c>--body</c> and <c>--body-file</c>, which may not set the same field.
/// </summary>
[Collection("ConsoleRedirect")]
public class MpsNamedOptionsTests
{
    private const string BuildId = "11111111-2222-3333-4444-555555555555";

    public static TheoryData<string> NamedFieldPaths() => [.. MpsCommandFactory.NamedFields.Keys];

    [Theory]
    [MemberData(nameof(NamedFieldPaths))]
    public async Task EachCommandsNamedOptions_SetTheirFields(string apiPath)
    {
        var command = MpsCommandFactory.ApiCommands.Single(c => c.ApiPath == apiPath);
        var fields = MpsCommandFactory.NamedFields[apiPath];
        string[] arguments = [.. command.Path, .. fields.SelectMany(f => new[] { f.Option, ValueFor(f) }), "--output", "json"];
        if (DestructiveOperations.IsDestructive(apiPath))
        {
            arguments = [.. arguments, "--confirm"];
        }

        var result = await InvokeAsync(arguments);

        Assert.Equal(0, result.ExitCode);
        Assert.Single(result.Requests);
        var sent = JsonNode.Parse(result.Sent)!.AsObject();
        Assert.Equal(fields.Length, sent.Count);
        Assert.All(fields, f => Assert.Equal(ValueFor(f), (string?)sent[f.Field]));
    }

    // A build or alias given by ID is sent as given, without a lookup.
    private static string ValueFor(MpsCommandFactory.NamedField field) =>
        field.Option is "--build" or "--alias" ? BuildId : $"value-{field.Field}";

    [Fact]
    public async Task NamedOptions_CombineWithBodyFields()
    {
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes("""{"Username":"nod-dev"}"""));

        var result = await InvokeAsync(
            ["remote-user", "create", "--build", BuildId, "--region", "EastUs", "--vm-id", "VM123", "--body-file", "-"],
            stdin);

        Assert.Equal(0, result.ExitCode);
        var sent = JsonNode.Parse(result.Sent)!.AsObject();
        Assert.Equal("nod-dev", (string?)sent["Username"]);
        Assert.Equal(BuildId, (string?)sent["BuildId"]);
        Assert.Equal("EastUs", (string?)sent["Region"]);
        Assert.Equal("VM123", (string?)sent["VmId"]);
    }

    [Theory]
    [InlineData("BuildId")]
    [InlineData("buildId")]
    public async Task SameFieldInBody_IsRefusedAndSendsNothing(string bodyField)
    {
        var result = await InvokeAsync(["build", "get", "--build", BuildId, "--body", $$"""{"{{bodyField}}":"other"}"""]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--build sets BuildId, which the --body request body also sets", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("other", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(result.Requests);
    }

    [Theory]
    [InlineData("", "isn't valid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("{", "isn't valid JSON")]
    [InlineData("""{"BuildName":"a","BuildName":"b"}""", "isn't valid JSON or repeats a field")]
    public async Task BodyThatIsNotAnObject_IsRefused(string body, string error)
    {
        var result = await InvokeAsync(["build", "get", "--build", BuildId, "--body", body]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(error, result.Stderr, StringComparison.Ordinal);
        Assert.Empty(result.Requests);
    }

    [Fact]
    public async Task BuildName_IsLookedUpAcrossPages_AndSaysWhichBuild()
    {
        var result = await InvokeAsync(["build", "get", "--build", " NOD-ARENA-1.0.2 "], respond: Builds(
            """{"BuildSummaries":[{"BuildId":"22222222-3333-4444-5555-666666666666","BuildName":"nod-arena-1.0.1"}],"SkipToken":"page2"}""",
            $$"""{"BuildSummaries":[{"BuildId":"{{BuildId}}","BuildName":"nod-arena-1.0.2"}]}"""));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            ["/MultiplayerServer/ListBuildSummariesV2", "/MultiplayerServer/ListBuildSummariesV2", "/MultiplayerServer/GetBuild"],
            result.Requests.Select(r => r.Path));
        Assert.Equal("page2", (string?)JsonNode.Parse(result.Requests[1].Text)!["SkipToken"]);
        Assert.Equal($$"""{"BuildId":"{{BuildId}}"}""", result.Sent);
        Assert.Matches($@"Build\s+nod-arena-1\.0\.2\s+{BuildId}", result.Stderr);
    }

    [Fact]
    public async Task AliasName_IsLookedUp()
    {
        var result = await InvokeAsync(["build", "alias", "get", "--alias", "live"], respond: (path, _) =>
            path.EndsWith("/ListBuildAliases", StringComparison.Ordinal)
                ? Ok($$"""{"BuildAliases":[{"AliasId":"{{BuildId}}","AliasName":"live"}]}""")
                : Other(path));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($$"""{"AliasId":"{{BuildId}}"}""", result.Sent);
        Assert.Matches($@"Alias\s+live\s+{BuildId}", result.Stderr);
    }

    [Fact]
    public async Task UnknownName_FailsAndSendsNothing()
    {
        var result = await InvokeAsync(["build", "delete", "--build", "nod-arena-9", "--confirm"], respond: Builds(
            $$"""{"BuildSummaries":[{"BuildId":"{{BuildId}}","BuildName":"nod-arena-1.0.2"}]}"""));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("no build named \"nod-arena-9\"", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("xbox playfab mps build list --playfab-title-id ABC123", result.Stderr, StringComparison.Ordinal);
        Assert.Equal(["/MultiplayerServer/ListBuildSummariesV2"], result.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task SharedName_FailsAndListsTheIds()
    {
        var other = "22222222-3333-4444-5555-666666666666";
        var result = await InvokeAsync(["build", "get", "--build", "nod-arena"], respond: Builds(
            $$"""{"BuildSummaries":[{"BuildId":"{{BuildId}}","BuildName":"nod-arena"},{"BuildId":"{{other}}","BuildName":"Nod-Arena"}]}"""));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("2 builds are named \"nod-arena\"", result.Stderr, StringComparison.Ordinal);
        Assert.Contains(BuildId, result.Stderr, StringComparison.Ordinal);
        Assert.Contains(other, result.Stderr, StringComparison.Ordinal);
        Assert.Single(result.Requests);
    }

    [Fact]
    public async Task DestructiveCommand_ConfirmsTheBuildItFound()
    {
        var result = await InvokeAsync(["build", "delete", "--build", "nod-arena-1.0.2", "--confirm"], respond: Builds(
            $$"""{"BuildSummaries":[{"BuildId":"{{BuildId}}","BuildName":"nod-arena-1.0.2"}]}"""));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/MultiplayerServer/DeleteBuild", result.Requests[^1].Path);
        Assert.Equal($$"""{"BuildId":"{{BuildId}}"}""", result.Sent);
        Assert.Matches(@"Title\s+ABC123[\s\S]*Build\s+nod-arena-1\.0\.2\s*\r?\n[\s\S]*Build ID\s+" + BuildId, result.Stderr);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(result.Stderr, "nod-arena-1\\.0\\.2"));
    }

    [Fact]
    public async Task BuildsOnlyRegion_IsUsedAndNoted()
    {
        var result = await InvokeAsync(["server", "list", "--build", BuildId], respond: (path, _) =>
            path.EndsWith("/GetBuild", StringComparison.Ordinal)
                ? Ok("""{"RegionConfigurations":[{"Region":"EastUs"}]}""")
                : Other(path));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($$"""{"BuildId":"{{BuildId}}","Region":"EastUs"}""", result.Sent);
        Assert.Matches(@"Region\s+EastUs\s+the build's only region", result.Stderr);
    }

    [Fact]
    public async Task BuildFoundByName_GivesItsRegionWithoutAnotherRequest()
    {
        var result = await InvokeAsync(["server", "list", "--build", "nod-arena-1.0.2"], respond: Builds(
            $$"""{"BuildSummaries":[{"BuildId":"{{BuildId}}","BuildName":"nod-arena-1.0.2","RegionConfigurations":[{"Region":"WestUs"}]}]}"""));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            ["/MultiplayerServer/ListBuildSummariesV2", "/MultiplayerServer/ListMultiplayerServers"],
            result.Requests.Select(r => r.Path));
        Assert.Equal($$"""{"BuildId":"{{BuildId}}","Region":"WestUs"}""", result.Sent);
    }

    [Fact]
    public async Task BuildInSeveralRegions_FailsAndListsThem()
    {
        var result = await InvokeAsync(["server", "list", "--build", BuildId], respond: (path, _) =>
            path.EndsWith("/GetBuild", StringComparison.Ordinal)
                ? Ok("""{"RegionConfigurations":[{"Region":"EastUs"},{"Region":"WestUs"}]}""")
                : Other(path));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("The build runs in 2 regions: EastUs, WestUs. Pass one with --region.", result.Stderr, StringComparison.Ordinal);
        Assert.Equal(["/MultiplayerServer/GetBuild"], result.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task RegionInTheBody_IsNotLookedUp()
    {
        var result = await InvokeAsync(
            ["server", "list", "--build", BuildId, "--body", """{"Region":"EastUs"}"""], respond: (path, _) => Other(path));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["/MultiplayerServer/ListMultiplayerServers"], result.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task DestructiveCommand_GetsNoDefaultRegion()
    {
        var result = await InvokeAsync(["build", "region", "delete", "--build", BuildId, "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Single(result.Requests);
        Assert.DoesNotContain("Region", result.Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CtrlCDuringLookup_StopsQuietly()
    {
        using var cancellation = new CancellationTokenSource();
        var result = await InvokeAsync(
            ["build", "delete", "--build", "nod-arena-1.0.2", "--confirm"],
            respond: (_, _) =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            },
            cancellationToken: cancellation.Token);

        Assert.Equal(130, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Single(result.Requests);
    }

    // The server list's terminal view needs its list.
    private static string Other(string path) => path.EndsWith("/ListMultiplayerServers", StringComparison.Ordinal)
        ? Ok("""{"MultiplayerServerSummaries":[]}""")
        : PlayFabCommandRunner.OkResponse;

    private static string Ok(string data) => $$"""{"code":200,"status":"OK","data":{{data}}}""";

    // Answers the build list with each page in turn, and anything else with an empty success.
    private static Func<string, string, string> Builds(params string[] pages)
    {
        var next = 0;
        return (path, _) => path.EndsWith("/ListBuildSummariesV2", StringComparison.Ordinal)
            ? Ok(pages[next++])
            : Other(path);
    }

    // Answers each request with the body respond gives for its path and body, or Other's.
    private static async Task<Run> InvokeAsync(
        string[] arguments,
        Stream? stdin = null,
        Func<string, string, string>? respond = null,
        CancellationToken cancellationToken = default)
    {
        respond ??= (path, _) => Other(path);
        var http = new RoutingHttpHandler(request => RoutingHttpHandler.Json(respond(request.Path, request.Text)));
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "mps", .. arguments], stdin, http: http, cancellationToken: cancellationToken);
        return new Run(result.ExitCode, result.Stderr, http.Requests);
    }

    private sealed record Run(int ExitCode, string Stderr, IReadOnlyList<RecordedRequest> Requests)
    {
        /// <summary>The body of the last request sent.</summary>
        public string Sent => Requests[^1].Text;
    }
}
