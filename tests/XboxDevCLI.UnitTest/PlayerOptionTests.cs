// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Text;
using System.CommandLine;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Services;
using Xunit;
using Profiles = XboxDevCLI.PlayFab.Generated.Profiles;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class PlayerOptionTests
{
    private const string MasterLookup = """{"TitleId":"ABC123","TitlePlayerAccounts":{"PLAYER123":{"Id":"TITLEPLAYER123","Type":"title_player_account"}}}""";
    private const string XboxLookup = """{"TitlePlayerAccounts":{"2533274900000001":{"MasterPlayerAccountId":"PLAYER123","TitlePlayerAccountId":"TITLEPLAYER123","TitleId":"ABC123"}}}""";

    [Theory]
    [InlineData("PLAYER123", "Master", "PLAYER123", "PLAYER123")]
    [InlineData("master/PLAYER123", "Master", "PLAYER123", "master/PLAYER123")]
    [InlineData("Title/TITLEPLAYER123", "Title", "TITLEPLAYER123", "title/TITLEPLAYER123")]
    [InlineData("xbox/2533274900000001", "Xbox", "2533274900000001", "xbox/2533274900000001")]
    [InlineData("psn/1000000000000000001", "Psn", "1000000000000000001", "psn/1000000000000000001")]
    [InlineData("steam/76561190000000001", "Steam", "76561190000000001", "steam/76561190000000001")]
    [InlineData("nintendo/0123456789abcdef", "Nintendo", "0123456789abcdef", "nintendo/0123456789abcdef")]
    public void Parse_ReadsEachForm(string value, string kind, string id, string written)
    {
        var player = PlayerReference.Parse(value, out var error);

        Assert.Null(error);
        Assert.Equal(new PlayerReference(Enum.Parse<PlayerIdKind>(kind), id, written), player);
    }

    [Theory]
    [InlineData("", "--player needs a player")]
    [InlineData("xbox/", "has no ID after xbox/")]
    [InlineData("xbox/abc", "isn't a valid XBOX user ID. An XUID is a number, such as 2533274900000001.")]
    [InlineData("twitch/42", "--player 'twitch/42' isn't supported. Use a PlayFab ID, or master/, title/, xbox/, psn/, steam/, or nintendo/ followed by an ID.")]
    [InlineData("title_player_account/TITLEPLAYER123", "Use --player title/TITLEPLAYER123, or --entity title_player_account/TITLEPLAYER123.")]
    [InlineData("psn/1000000000000000001@SP-INT", "Only xbox/ takes a sandbox, as xbox/<xuid>@<sandbox>.")]
    [InlineData("PLAYER123@XDKS.1", "Only xbox/ takes a sandbox")]
    [InlineData("xbox/2533274900000001@", "has no sandbox after @.")]
    [InlineData("xbox/2533274900000001@XDKS 1", "doesn't name a valid sandbox. A sandbox ID is")]
    public void Parse_RejectsWhatIsNotAPlayer(string value, string expected)
    {
        Assert.Null(PlayerReference.Parse(value, out var error));
        Assert.Contains(expected, error);
    }

    [Theory]
    [InlineData("xbox/2533274900000001@xdks.1", "xbox/2533274900000001@XDKS.1", "XDKS.1")]
    [InlineData("xbox/2533274900000001@RETAIL", "xbox/2533274900000001@RETAIL", "RETAIL")]
    public void Parse_ReadsAnXboxSandbox(string value, string written, string sandbox)
    {
        var player = PlayerReference.Parse(value, out var error);

        Assert.Null(error);
        Assert.Equal(new PlayerReference(PlayerIdKind.Xbox, "2533274900000001", written, sandbox), player);
    }

    [Fact]
    public void ProfilesLookups_ReadTitlePlayerAccountsAsAMapKeyedByTheIdsSent()
    {
        var master = JsonSerializer.Deserialize<Profiles.GetTitlePlayersFromMasterPlayerAccountIdsResponse>(MasterLookup)!;
        var xbox = JsonSerializer.Deserialize<Profiles.GetTitlePlayersFromProviderIDsResponse>(XboxLookup)!;

        Assert.Equal("TITLEPLAYER123", master.TitlePlayerAccounts!["PLAYER123"].Id);
        Assert.Equal("PLAYER123", xbox.TitlePlayerAccounts!["2533274900000001"].MasterPlayerAccountId);
    }

    [Theory]
    [InlineData("--playfab-id PLAYER123", "--player can't be used with --playfab-id.")]
    [InlineData("", "Pass the player with --playfab-id or --player.")]
    public void PlayerCommand_RequiresExactlyOneOfPlayFabIdAndPlayer(string extra, string expected)
    {
        var arguments = "playfab player account get --playfab-title-id ABC123 " + extra;
        if (!extra.StartsWith("--playfab-id", StringComparison.Ordinal))
        {
            arguments = arguments.Trim();
        }
        else
        {
            arguments += " --player xbox/2533274900000001";
        }

        var result = Program.BuildRootCommand().Parse(arguments.Split(' '), Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, error => error.Message == expected);
    }

    [Theory]
    [InlineData("--entity title_player_account/TITLEPLAYER123", "--player can't be used with --entity.")]
    [InlineData("--entity-id TITLEPLAYER123", "--player can't be used with --entity-id.")]
    [InlineData("--entity-type title_player_account", "--player can't be used with --entity-type.")]
    public void EntityCommand_RefusesPlayerWithAnEntity(string entity, string expected)
    {
        var arguments = $"playfab file list --player PLAYER123 {entity} --playfab-title-id ABC123";

        var result = Program.BuildRootCommand().Parse(arguments.Split(' '), Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, error => error.Message == expected);
    }

    [Fact]
    public void EntityCommand_RejectsAMalformedPlayerWhenParsing()
    {
        var result = Program.BuildRootCommand().Parse(
            ["playfab", "file", "list", "--player", "xbox/abc", "--playfab-title-id", "ABC123"], Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, error => error.Message.Contains("isn't a valid XBOX user ID", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EntityCommand_LooksUpTheTitlePlayerAccountOfAPlayFabId_AndShowsNoRowForARead()
    {
        var run = await RunAsync("playfab economy inventory list --player PLAYER123");

        Assert.True(run.ExitCode == 0, run.Stderr);
        Assert.Equal([PlayerResolver.MasterLookupPath, EconomyCommandFactory.GetInventoryItemsPath], run.Paths);
        Assert.Contains("\"PLAYER123\"", run.Bodies[0]);
        Assert.Contains("\"TITLEPLAYER123\"", run.Bodies[1]);
        Assert.DoesNotContain("Player", run.Stderr);
    }

    [Fact]
    public async Task EntityCommand_ShowsThePlayerRowForAReadWithVerbose()
    {
        var run = await RunAsync("playfab file list --player xbox/2533274900000001 --verbose");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([PlayerResolver.XboxLookupPath, FileCommandFactory.GetFilesPath], run.Paths);
        Assert.Contains("\"RETAIL\"", run.Bodies[0]);
        Assert.Contains("\"TITLEPLAYER123\"", run.Bodies[1]);
        Assert.Matches(@"· Player +PLAYER123 +xbox/2533274900000001 · title player account TITLEPLAYER123", run.Stderr);
    }

    [Fact]
    public async Task EntityCommand_PassesATitlePlayerAccountStraightThrough()
    {
        var run = await RunAsync("playfab file list --player title/TITLEPLAYER123 --verbose");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([FileCommandFactory.GetFilesPath], run.Paths);
        Assert.Contains("\"TITLEPLAYER123\"", run.Bodies[0]);
        Assert.DoesNotContain("· Player", run.Stderr);
    }

    [Theory]
    [InlineData("psn/1000000000000000001", PlayerResolver.PsnLookupPath, "PSNAccountIDs")]
    [InlineData("steam/76561190000000001", PlayerResolver.SteamLookupPath, "SteamStringIDs")]
    [InlineData("nintendo/0123456789abcdef", PlayerResolver.NintendoLookupPath, "NintendoAccountIds")]
    public async Task EntityCommand_LooksUpAPlatformIdThenTheTitlePlayerAccount(string player, string lookupPath, string field)
    {
        var run = await RunAsync($"playfab file list --player {player}");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal([lookupPath, PlayerResolver.MasterLookupPath, FileCommandFactory.GetFilesPath], run.Paths);
        Assert.Contains($"\"{field}\":[\"{player[(player.IndexOf('/') + 1)..]}\"]", run.Bodies[0]);
        Assert.Contains("\"TITLEPLAYER123\"", run.Bodies[2]);
    }

    [Fact]
    public async Task DestructiveEntityCommand_ShowsThePlayerRowWithoutVerbose_AndStillNeedsConfirm()
    {
        var run = await RunAsync("playfab file delete save.json --player steam/76561190000000001 --confirm");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(FileCommandFactory.DeleteFilesPath, run.Paths[^1]);
        Assert.Matches(@"· Player +PLAYER123 +steam/76561190000000001 · title player account TITLEPLAYER123", run.Stderr);

        var unconfirmed = await RunAsync("playfab file delete save.json --player steam/76561190000000001 --no-input");

        Assert.NotEqual(0, unconfirmed.ExitCode);
        Assert.DoesNotContain(FileCommandFactory.DeleteFilesPath, unconfirmed.Paths);
    }

    [Fact]
    public async Task PlayerCommand_LooksUpTheMasterIdOfATitlePlayerAccount()
    {
        var run = await RunAsync("playfab player-data get --player title/TITLEPLAYER123 --key level --verbose");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(PlayerResolver.ProfilePath, run.Paths[0]);
        Assert.Contains("\"TITLEPLAYER123\"", run.Bodies[0]);
        Assert.Contains("\"PlayFabId\":\"PLAYER123\"", run.Bodies[1]);
        Assert.Matches(@"· Player +PLAYER123 +title/TITLEPLAYER123", run.Stderr);
        Assert.DoesNotContain("title player account TITLEPLAYER123", run.Stderr);
    }

    [Fact]
    public async Task PlayerCommand_UsesAMasterIdWithNoLookup()
    {
        var run = await RunAsync("playfab player-data get --player master/PLAYER123 --key level --verbose");

        Assert.Equal(0, run.ExitCode);
        Assert.Single(run.Paths);
        Assert.Contains("\"PlayFabId\":\"PLAYER123\"", run.Bodies[0]);
        Assert.DoesNotContain("· Player", run.Stderr);
    }

    [Fact]
    public async Task PlayerCommandThatChangesSomething_ShowsThePlayerRowWithoutVerbose()
    {
        var run = await RunAsync("playfab player-data set --player xbox/2533274900000001 --key level --value 5 --permission Public");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(PlayerResolver.XboxLookupPath, run.Paths[0]);
        Assert.Contains("\"PlayFabId\":\"PLAYER123\"", run.Bodies[^1]);
        Assert.Matches(@"· Player +PLAYER123 +xbox/2533274900000001", run.Stderr);
    }

    [Fact]
    public async Task UnlinkedXboxUserId_FailsBeforeTheCommandsRequest()
    {
        var run = await RunAsync("playfab file list --player xbox/2533274900000001", xbox: """{"TitlePlayerAccounts":{}}""");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([PlayerResolver.XboxLookupPath], run.Paths);
        Assert.Contains("No player in title ABC123 is linked to xbox/2533274900000001 in the RETAIL sandbox. For a player who signs in from a development sandbox, add it, as xbox/2533274900000001@XDKS.1.", Unwrap(run.Stderr));
        Assert.Contains("✗ Error", run.Stderr);
    }

    [Theory]
    [InlineData("playfab file list --player xbox/2533274900000001@XDKS.1 --verbose", "· title player account TITLEPLAYER123")]
    [InlineData("playfab player-data set --player xbox/2533274900000001@xdks.1 --key level --value 5 --permission Public", "")]
    public async Task XboxSandbox_IsSentToTheLookup_AndShownInThePlayerRow(string arguments, string detail)
    {
        var run = await RunAsync(arguments);

        Assert.True(run.ExitCode == 0, run.Stderr);
        Assert.Equal(PlayerResolver.XboxLookupPath, run.Paths[0]);
        Assert.Contains("\"Sandbox\":\"XDKS.1\"", run.Bodies[0]);
        Assert.Matches($@"· Player +PLAYER123 +xbox/2533274900000001@XDKS\.1 *{Regex.Escape(detail)}", run.Stderr);
    }

    [Fact]
    public async Task UnlinkedXboxUserIdInADevelopmentSandbox_NamesTheSandbox()
    {
        var run = await RunAsync("playfab file list --player xbox/2533274900000001@XDKS.1", xbox: """{"TitlePlayerAccounts":{}}""");

        Assert.Equal(1, run.ExitCode);
        var stderr = Unwrap(run.Stderr);
        Assert.Contains("No player in title ABC123 is linked to xbox/2533274900000001@XDKS.1 in the XDKS.1 sandbox.", stderr);
        Assert.DoesNotContain("add it", stderr);
    }

    [Fact]
    public async Task PlayerWhoHasNotPlayedTheTitle_FailsBeforeTheCommandsRequest()
    {
        var run = await RunAsync("playfab file list --player PLAYER123", master: """{"TitlePlayerAccounts":{}}""");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([PlayerResolver.MasterLookupPath], run.Paths);
        Assert.Contains("Player PLAYER123 hasn't played title ABC123, or doesn't exist.", Unwrap(run.Stderr));
    }

    [Fact]
    public async Task UnlinkedSteamId_SaysNoEnvironment()
    {
        var run = await RunAsync("playfab privacy played-titles --player steam/76561190000000001", platform: """{"Data":[]}""");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([PlayerResolver.SteamLookupPath], run.Paths);
        Assert.Contains("No player in title ABC123 is linked to steam/76561190000000001.", Unwrap(run.Stderr));
    }

    [Fact]
    public async Task FailedLookup_SaysItWasLookingUpThePlayer()
    {
        var run = await RunAsync("playfab file list --player PLAYER123", masterStatus: HttpStatusCode.Forbidden);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([PlayerResolver.MasterLookupPath], run.Paths);
        Assert.Contains("The request failed while looking up --player PLAYER123.", Unwrap(run.Stderr));
    }

    [Fact]
    public async Task FailedLookup_WithJsonOutput_NamesThePlayerInTheErrorDocument()
    {
        var run = await RunAsync("playfab file list --player PLAYER123 --output json", masterStatus: HttpStatusCode.Forbidden);

        Assert.Equal(1, run.ExitCode);
        using var document = System.Text.Json.JsonDocument.Parse(run.Stderr);
        Assert.Equal("--player PLAYER123", document.RootElement.GetProperty("lookup").GetString());
        Assert.Equal("NotAuthorized", document.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task UnknownTitlePlayerAccount_SaysItIsNotInTheTitle()
    {
        var run = await RunAsync("playfab player-data get --player title/TITLEPLAYER123 --key level", profileExists: false);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([PlayerResolver.ProfilePath], run.Paths);
        Assert.Contains("Title player account TITLEPLAYER123 isn't in title ABC123, or doesn't exist.", Unwrap(run.Stderr));
        Assert.DoesNotContain("ProfileDoesNotExist", run.Stderr);
    }

    [Fact]
    public async Task TitlePlayerAccountInAnotherTitle_SaysItIsNotInTheTitle()
    {
        var run = await RunAsync("playfab player-data get --player title/TITLEPLAYER123 --key level", profileTitle: "DEF456");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([PlayerResolver.ProfilePath], run.Paths);
        Assert.Contains("Title player account TITLEPLAYER123 isn't in title ABC123, or doesn't exist.", Unwrap(run.Stderr));
    }

    [Theory]
    [InlineData("psn/1234567890123456789", PlayerResolver.PsnLookupPath)]
    [InlineData("nintendo/0123456789abcdef", PlayerResolver.NintendoLookupPath)]
    public async Task UnlinkedPlatformId_SaysNoPlayerIsLinked(string player, string lookupPath)
    {
        var run = await RunAsync($"playfab privacy played-titles --player {player}", platform: """{"Data":[]}""");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal([lookupPath], run.Paths);
        Assert.Contains($"No player in title ABC123 is linked to {player}", Unwrap(run.Stderr));
    }

    [Fact]
    public async Task LookupWithNoTitle_SaysToNameOneAndSendsNothing()
    {
        var original = Environment.GetEnvironmentVariable("XBOX_PLAYFAB_TITLE_ID");
        Environment.SetEnvironmentVariable("XBOX_PLAYFAB_TITLE_ID", null);
        try
        {
            var run = await RunAsync("playfab file list --player steam/76561190000000001", withTitle: false);

            Assert.Equal(1, run.ExitCode);
            Assert.Empty(run.Paths);
            Assert.Contains(Unwrap(PlayFabApiClient.MissingTitleMessage).Trim(), Unwrap(run.Stderr));
        }
        finally
        {
            Environment.SetEnvironmentVariable("XBOX_PLAYFAB_TITLE_ID", original);
        }
    }
    [Theory]
    [InlineData("playfab file list --player PLAYER123")]
    [InlineData("playfab file delete save.json --player PLAYER123 --confirm")]
    public async Task CancelingTheLookup_ExitsQuietlyWith130(string arguments)
    {
        using var cancellation = new CancellationTokenSource();

        var run = await RunAsync(arguments, cancelOnLookup: cancellation);

        Assert.Equal(130, run.ExitCode);
        Assert.Equal([PlayerResolver.MasterLookupPath], run.Paths);
        Assert.Empty(TestEnvironment.WithoutEndpointWarnings(run.Stderr));
    }

    /// <summary>
    /// Neither --playfab-id nor --entity is required on its own, so Help says on each that it's
    /// required unless --player is passed.
    /// </summary>
    [Theory]
    [InlineData("--playfab-id", "Required, or pass --player.", "playfab", "player-data", "get")]
    [InlineData("--entity", "Required, or pass --entity-type and --entity-id, or --player.", "playfab", "file", "delete")]
    public void Help_SaysThePlayerOrItsAlternativeIsRequired(string option, string required, params string[] path)
    {
        var root = Program.BuildRootCommand();
        Command command = root;
        foreach (var segment in path)
        {
            command = command.Subcommands.Single(subcommand => subcommand.Name == segment);
        }

        var writer = new StringWriter();
        CommandHelpWriter.Write(writer, root, command, "xbox", width: 200, useAnsi: false);
        var help = Unwrap(writer.ToString());

        Assert.Matches($"{option} <[^>]+> [^-]*{System.Text.RegularExpressions.Regex.Escape(required)}", help);
        Assert.Contains("--player <player>", help);
    }
    private static string Unwrap(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    private static async Task<Run> RunAsync(
        string arguments,
        string master = MasterLookup,
        string xbox = XboxLookup,
        string platform = """{"Data":[{"PlayFabId":"PLAYER123"}]}""",
        HttpStatusCode masterStatus = HttpStatusCode.OK,
        bool profileExists = true,
        string profileTitle = "ABC123",
        bool withTitle = true,
        CancellationTokenSource? cancelOnLookup = null)
    {
        var handler = new AsyncRoutingHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (cancelOnLookup is not null && path == PlayerResolver.MasterLookupPath)
            {
                cancelOnLookup.Cancel();
                throw new OperationCanceledException(cancelOnLookup.Token);
            }

            var (status, data) = path switch
            {
                PlayerResolver.MasterLookupPath => (masterStatus, master),
                PlayerResolver.XboxLookupPath => (HttpStatusCode.OK, xbox),
                PlayerResolver.ProfilePath when !profileExists => (HttpStatusCode.BadRequest, string.Empty),
                PlayerResolver.ProfilePath => (HttpStatusCode.OK, "{\"Profile\":{\"Lineage\":{\"MasterPlayerAccountId\":\"PLAYER123\",\"TitleId\":\"" + profileTitle + "\"}}}"),
                PlayerResolver.PsnLookupPath or PlayerResolver.SteamLookupPath or PlayerResolver.NintendoLookupPath => (HttpStatusCode.OK, platform),
                _ => (HttpStatusCode.OK, """{"Items":[]}"""),
            };
            var body = status switch
            {
                HttpStatusCode.OK => $$"""{"code":200,"status":"OK","data":{{data}}}""",
                HttpStatusCode.BadRequest =>
                    """{"code":400,"status":"BadRequest","error":"ProfileDoesNotExist","errorCode":1271,"errorMessage":"Profile does not exist"}""",
                _ => $$"""{"code":{{(int)status}},"status":"{{status}}","error":"NotAuthorized","errorCode":1089,"errorMessage":"Not authorized"}""",
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        });

        var originalClientFactory = Program.ApiClientFactory;
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var httpClient = new HttpClient(handler);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PlayFab:TitleId"] = "ABC123",
            ["Telemetry:Enabled"] = "false",
            ["AuditLog:Enabled"] = "false",
        }).Build();

        try
        {
            Program.ApiClientFactory = _ => new PlayFabApiClient(
                configuration, new FakeAuthenticationService(FakeAuthenticationService.CreateToken()), httpClient);
            Console.SetOut(stdout);
            Console.SetError(stderr);

            var parseResult = Program.BuildRootCommand().Parse(
                [.. arguments.Split(' '), .. withTitle ? ["--playfab-title-id", "ABC123"] : Array.Empty<string>()],
                Program.NoResponseFileConfig);
            var exitCode = await parseResult.InvokeAsync(cancellationToken: cancelOnLookup?.Token ?? default);
            return new Run(
                exitCode,
                stderr.ToString(),
                [.. handler.Requests.Select(r => new Uri(r.Uri).AbsolutePath)],
                [.. handler.Requests.Select(r => r.Body ?? string.Empty)]);
        }
        finally
        {
            Program.ApiClientFactory = originalClientFactory;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record Run(int ExitCode, string Stderr, string[] Paths, string[] Bodies);
}
