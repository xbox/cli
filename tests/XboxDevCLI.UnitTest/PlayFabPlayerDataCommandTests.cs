// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.PlayFab.Generated.Admin;
using XboxDevCLI.Output;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Coverage for the <c>playfab player-data</c> command group: command structure, the
/// <c>--visibility</c>/<c>--publisher</c> endpoint resolution, the <c>--key</c>/<c>--value</c> /
/// <c>--data</c> parsing and mutual exclusion, single-key value extraction (<c>get --key --value-only</c>), the dedicated
/// <c>delete</c> verb, and the <c>Run*Async</c> action validation branches.
/// </summary>
[Collection("ConsoleRedirect")]
public class PlayFabPlayerDataCommandTests
{
    private static readonly TerminalCapabilities TerminalAt100 = new(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100);

    private static OutputOptions TerminalOptions(params string[] args) => OutputOptions.From(Program.BuildRootCommand().Parse(args));

    private static string Lines(params string[] lines) => string.Concat(lines.Select(line => line + Environment.NewLine));

    [Fact]
    public async Task Get_ShowsEachKeyWithItsPermissionAndWhenItChanged()
    {
        var handler = new MockHttpMessageHandler(Ok("""
            {"code":200,"status":"OK","data":{"PlayFabId":"PLAYER123","DataVersion":7,"Data":{
              "level":{"Value":"5","LastUpdated":"2026-12-04T14:30:00Z","Permission":"Public"}
            }}}
            """));
        using var client = PlayFabTestClient.Create(handler);
        var stdout = new StringWriter();
        using var _ = TerminalStream.Simulate(TerminalAt100);

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "PLAYER123", visibility: null, publisher: false, keys: [], valueOnly: false, ifChanged: null,
            TerminalOptions("playfab", "player-data", "get", "--playfab-id", "PLAYER123"), stdout, new StringWriter(), CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Equal(Lines("level   5   Public · updated Dec 4, 2026 14:30 UTC"), stdout.ToString());
    }

    private static readonly JsonSerializerOptions IgnoreNulls = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    #region Command structure

    [Fact]
    public void PlayerData_Options()
    {
        var data = PlayerDataCommandFactory.Create();
        var get = data.Subcommands.First(c => c.Name == "get");
        var set = data.Subcommands.First(c => c.Name == "set");
        var delete = data.Subcommands.First(c => c.Name == "delete");

        foreach (var o in new[] { "--visibility", "--publisher", "--key", "--value-only" })
        {
            Assert.Contains(get.Options, x => x.Name == o);
        }

        foreach (var o in new[] { "--visibility", "--publisher", "--key", "--value", "--data", "--permission" })
        {
            Assert.Contains(set.Options, x => x.Name == o);
        }

        Assert.Contains(delete.Options, x => x.Name == "--key");
        Assert.True(delete.Options.First(o => o.Name == "--key").Required);
    }

    #endregion

    #region Path resolution

    [Theory]
    [InlineData("client", false, "/Admin/GetUserData", "/Admin/UpdateUserData", false)]
    [InlineData("read-only", false, "/Admin/GetUserReadOnlyData", "/Admin/UpdateUserReadOnlyData", false)]
    [InlineData("internal", false, "/Admin/GetUserInternalData", "/Admin/UpdateUserInternalData", true)]
    [InlineData("client", true, "/Admin/GetUserPublisherData", "/Admin/UpdateUserPublisherData", false)]
    [InlineData("read-only", true, "/Admin/GetUserPublisherReadOnlyData", "/Admin/UpdateUserPublisherReadOnlyData", false)]
    [InlineData("internal", true, "/Admin/GetUserPublisherInternalData", "/Admin/UpdateUserPublisherInternalData", true)]
    public void TryResolvePaths_MapsVisibilityAndScope(string visibility, bool publisher, string getPath, string setPath, bool isInternal)
    {
        Assert.True(PlayerDataCommandFactory.TryResolvePaths(visibility, publisher, out var g, out var s, out var i, out var err));
        Assert.Equal(getPath, g);
        Assert.Equal(setPath, s);
        Assert.Equal(isInternal, i);
        Assert.Null(err);
    }

    [Fact]
    public void TryResolvePaths_DefaultsToClient()
    {
        Assert.True(PlayerDataCommandFactory.TryResolvePaths(null, false, out var g, out var s, out _, out _));
        Assert.Equal("/Admin/GetUserData", g);
        Assert.Equal("/Admin/UpdateUserData", s);
    }

    [Fact]
    public void TryResolvePaths_InvalidVisibility_ReturnsFalse()
    {
        Assert.False(PlayerDataCommandFactory.TryResolvePaths("bogus", false, out _, out _, out _, out var err));
        Assert.Contains("--visibility", err);
    }

    #endregion

    #region Parsing helpers

    [Fact]
    public void TryParseDataObject_StoresValuesAsStrings()
    {
        Assert.True(PlayerDataCommandFactory.TryParseDataObject(
            """{"s":"v","n":5,"f":1.5,"b":true,"obj":{"name":"Bob"},"arr":[1,2]}""", out var result, out var error));
        Assert.Null(error);
        Assert.Equal("v", result!["s"]);
        Assert.Equal("5", result["n"]);
        Assert.Equal("1.5", result["f"]);
        Assert.Equal("true", result["b"]);
        Assert.Equal("""{"name":"Bob"}""", result["obj"]);
        Assert.Equal("[1,2]", result["arr"]);
    }

    [Theory]
    [InlineData("""["a","b"]""")]
    [InlineData("\"hi\"")]
    public void TryParseDataObject_NonObjectJson_ReturnsFriendlyError(string json)
    {
        // Valid JSON that isn't an object must not leak the internal Dictionary type name.
        Assert.False(PlayerDataCommandFactory.TryParseDataObject(json, out var result, out var error));
        Assert.Null(result);
        Assert.Contains("expected a JSON object", error);
        Assert.DoesNotContain("Dictionary", error);
    }

    #endregion

    #region get actions

    [Fact]
    public async Task RunGetAsync_ValueOnly_WritesBareValue()
    {
        var handler = new MockHttpMessageHandler(Ok("""{"code":200,"status":"OK","data":{"Data":{"level":{"Value":"5"}},"DataVersion":3}}"""));
        using var client = PlayFabTestClient.Create(handler);
        var stdout = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, ["level"], valueOnly: true, null, OutputOptions.Json, stdout, new StringWriter(), cancellationToken: CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Equal("5", stdout.ToString().Trim());
        Assert.DoesNotContain("status", stdout.ToString());
        Assert.Contains("/Admin/GetUserData", handler.LastRequestUri);
    }

    [Fact]
    public async Task RunGetAsync_ValueOnly_MissingKey_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok("""{"code":200,"status":"OK","data":{"Data":{},"DataVersion":3}}"""));
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, ["missing"], valueOnly: true, null, OutputOptions.Json, new StringWriter(), stderr, cancellationToken: CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Contains("not found", stderr.ToString());
    }

    [Theory]
    [InlineData]
    [InlineData("a", "b")]
    public async Task RunGetAsync_ValueOnly_WithoutExactlyOneKey_ReturnsOneWithoutCalling(params string[] keys)
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, keys, valueOnly: true, null, OutputOptions.Json, new StringWriter(), stderr, cancellationToken: CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--value-only requires exactly one --key", stderr.ToString());
    }

    [Fact]
    public async Task RunGetAsync_Normal_SendsToResolvedPath()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "read-only", true, ["a", "b"], valueOnly: false, null, OutputOptions.Json, new StringWriter(), new StringWriter(), cancellationToken: CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Contains("/Admin/GetUserPublisherReadOnlyData", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        var keys = doc.RootElement.GetProperty("Keys").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "a", "b" }, keys);
    }

    [Fact]
    public async Task RunGetAsync_NoKeys_OmitsKeys()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, [], valueOnly: false, null, OutputOptions.Json, new StringWriter(), new StringWriter(), cancellationToken: CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Contains("/Admin/GetUserData", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.False(doc.RootElement.TryGetProperty("Keys", out _));
    }

    [Fact]
    public async Task RunGetAsync_ValueOnly_ApiError_ReturnsOneAndWritesError()
    {
        var errorJson = """{"code":400,"status":"BadRequest","error":"InvalidParams","errorCode":1000,"errorMessage":"bad player id"}""";
        var handler = new MockHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(errorJson) });
        using var client = PlayFabTestClient.Create(handler);
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, ["level"], valueOnly: true, null, OutputOptions.Json, stdout, stderr, cancellationToken: CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Equal(string.Empty, stdout.ToString());
        Assert.NotEqual(string.Empty, stderr.ToString());
    }

    [Fact]
    public async Task RunGetAsync_ValueOnly_WithIfChanged_ReturnsOneWithoutCalling()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, ["level"], valueOnly: true, 3, OutputOptions.Json, new StringWriter(), stderr, cancellationToken: CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--if-changed-from-version", stderr.ToString());
    }

    [Fact]
    public async Task RunGetAsync_Normal_WithIfChanged_SendsFilter()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunGetAsync(
            client, "P1", "client", false, ["level"], valueOnly: false, 3, OutputOptions.Json, new StringWriter(), new StringWriter(), cancellationToken: CancellationToken.None);

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(3, doc.RootElement.GetProperty("IfChangedFromDataVersion").GetDouble());
    }

    #endregion

    #region set actions

    [Fact]
    public async Task RunSetAsync_KeyValue_SendsData()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        // The value is stored verbatim, including '=' characters.
        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, "level", "5=hp", null, "Public", OutputOptions.Json, new StringWriter(), new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Contains("/Admin/UpdateUserData", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("5=hp", doc.RootElement.GetProperty("Data").GetProperty("level").GetString());
        Assert.Equal("Public", doc.RootElement.GetProperty("Permission").GetString());
    }

    [Fact]
    public async Task RunSetAsync_DataJson_Sends()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, null, null, """{"k":"v"}""", "Private", OutputOptions.Json, new StringWriter(), new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("v", doc.RootElement.GetProperty("Data").GetProperty("k").GetString());
        Assert.Equal("Private", doc.RootElement.GetProperty("Permission").GetString());
    }

    // PlayFab makes every written key Private when the request has no Permission, so leaving
    // --permission out would quietly hide a Public key from other players.
    [Theory]
    [InlineData("client", false)]
    [InlineData("read-only", false)]
    [InlineData("client", true)]
    [InlineData("read-only", true)]
    [InlineData(null, false)]
    public async Task RunSetAsync_WithoutPermission_ReturnsOneWithoutCalling(string? visibility, bool publisher)
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", visibility, publisher, "level", "5", null, null, OutputOptions.Json, stdout, stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Equal(string.Empty, stdout.ToString());
        Assert.Contains("--permission is required", stderr.ToString());
        Assert.Contains("--permission Private", stderr.ToString());
        Assert.Contains("--permission Public", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_BlankPermission_ReturnsOneWithoutCalling()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, null, null, """{"k":"v"}""", "  ", OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--permission is required", stderr.ToString());
    }

    [Fact]
    public void SetHelp_SaysPermissionIsRequiredAndReplacesTheKeysPermission()
    {
        var root = Program.BuildRootCommand();
        var set = root.Subcommands.Single(c => c.Name == "playfab")
            .Subcommands.Single(c => c.Name == "player-data")
            .Subcommands.Single(c => c.Name == "set");
        var writer = new StringWriter();
        XboxDevCLI.CommandLine.CommandHelpWriter.Write(writer, root, set, "xbox", width: 400, useAnsi: false);
        var help = writer.ToString();

        Assert.DoesNotContain("Optional", help, StringComparison.Ordinal);
        Assert.Contains("Required, except with --visibility internal", help, StringComparison.Ordinal);
        Assert.Contains("Replaces each key's permission", help, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunSetAsync_Internal_SendsInternalRequestWithoutPermission()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "internal", false, "k", "v", null, null, OutputOptions.Json, new StringWriter(), new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Contains("/Admin/UpdateUserInternalData", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.False(doc.RootElement.TryGetProperty("Permission", out _));
    }

    [Fact]
    public async Task RunSetAsync_PermissionWithInternal_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "internal", false, "k", "v", null, "Public", OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--permission", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_NothingToSet_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, null, null, null, null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("Nothing to set", stderr.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RunSetAsync_BlankKey_ReturnsOne(string blankKey)
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, blankKey, "v", null, null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--key must not be blank", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_KeyWithoutValue_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, "k", null, null, null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--key and --value must be used together", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_ValueWithoutKey_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, null, "v", null, null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--key and --value must be used together", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_InvalidDataJson_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, null, null, "not json", null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--data", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_NumericPermission_ReturnsOne()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        // Numeric enum forms (e.g. "0") are not accepted — only the documented names.
        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, "k", "v", null, "0", OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--permission", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_KeyValueAndData_ReturnsOneWithoutCalling()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        // --key/--value and --data are mutually exclusive.
        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, "k", "v", """{"a":"b"}""", null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("not both", stderr.ToString());
    }

    [Fact]
    public async Task RunSetAsync_NullDataValue_ReturnsOneWithoutCalling()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);
        var stderr = new StringWriter();

        var exit = await PlayerDataCommandFactory.RunSetAsync(
            client, "P1", "client", false, null, null, """{"k":null}""", null, OutputOptions.Json, new StringWriter(), stderr,
            CancellationToken.None);

        Assert.Equal(1, exit);
        Assert.Null(handler.LastRequestUri);
        Assert.Contains("--data", stderr.ToString());
    }

    #endregion

    #region delete actions

    [Fact]
    public async Task RunDeleteAsync_SendsKeysToRemove()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunDeleteAsync(
            client, "P1", "client", false, ["a", "b"], OutputOptions.Json, new StringWriter(), new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Contains("/Admin/UpdateUserData", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        var keys = doc.RootElement.GetProperty("KeysToRemove").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "a", "b" }, keys);
        Assert.False(doc.RootElement.TryGetProperty("Data", out _));
    }

    [Fact]
    public async Task RunDeleteAsync_Internal_UsesInternalPath()
    {
        var handler = new MockHttpMessageHandler(Ok());
        using var client = PlayFabTestClient.Create(handler);

        var exit = await PlayerDataCommandFactory.RunDeleteAsync(
            client, "P1", "internal", true, ["a"], OutputOptions.Json, new StringWriter(), new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Contains("/Admin/UpdateUserPublisherInternalData", handler.LastRequestUri);
    }

    #endregion

    #region Test helpers

    private static HttpResponseMessage Ok(string json = """{"code":200,"status":"OK","data":{"ok":true}}""") =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    #endregion
}
