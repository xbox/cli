// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Runtime.CompilerServices;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Profiles = XboxDevCLI.PlayFab.Generated.Profiles;
using Server = XboxDevCLI.PlayFab.Generated.Server;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>Which kind of ID a <c>--player</c> value names.</summary>
internal enum PlayerIdKind
{
    /// <summary>A master PlayFab ID, written bare or as <c>master/&lt;id&gt;</c>.</summary>
    Master,

    /// <summary>A title player account ID, written <c>title/&lt;id&gt;</c>.</summary>
    Title,

    /// <summary>An XBOX user ID (XUID), written <c>xbox/&lt;xuid&gt;</c>.</summary>
    Xbox,

    /// <summary>A PlayStation Network account ID, written <c>psn/&lt;id&gt;</c>.</summary>
    Psn,

    /// <summary>A 64-bit SteamID, written <c>steam/&lt;id&gt;</c>.</summary>
    Steam,

    /// <summary>A Nintendo Service Account ID, written <c>nintendo/&lt;id&gt;</c>.</summary>
    Nintendo,
}

/// <summary>
/// A player named with <c>--player</c>: a master PlayFab ID, bare or as <c>master/&lt;id&gt;</c>, or
/// <c>title/</c>, <c>xbox/</c>, <c>psn/</c>, <c>steam/</c>, or <c>nintendo/</c> followed by an ID.
/// </summary>
/// <param name="Kind">Which kind of ID it is.</param>
/// <param name="Id">The ID, without its prefix.</param>
/// <param name="Written">The value as it was written, with its prefix in lowercase.</param>
/// <param name="Sandbox">
/// For <c>xbox/</c>, the sandbox named with an <c>@&lt;sandbox&gt;</c> suffix, or <c>null</c> for
/// <c>RETAIL</c>.
/// </param>
internal sealed record PlayerReference(PlayerIdKind Kind, string Id, string Written, string? Sandbox = null)
{
    internal const string OptionName = "--player";

    internal const string Forms = "a PlayFab ID, or master/, title/, xbox/, psn/, steam/, or nintendo/ followed by an ID";

    internal const string Summary = "by PlayFab ID, or an ID with a prefix such as title/, xbox/, or psn/";

    /// <summary>The sandbox an <c>xbox/</c> lookup uses.</summary>
        internal string XboxSandbox => Sandbox ?? "RETAIL";
    private static readonly Dictionary<string, PlayerIdKind> Prefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["master"] = PlayerIdKind.Master,
        ["title"] = PlayerIdKind.Title,
        ["xbox"] = PlayerIdKind.Xbox,
        ["psn"] = PlayerIdKind.Psn,
        ["steam"] = PlayerIdKind.Steam,
        ["nintendo"] = PlayerIdKind.Nintendo,
    };

    /// <summary>
    /// Reads a <c>--player</c> value. Returns <c>null</c> and the reason in <paramref name="error"/>
    /// when it isn't one of the forms <c>--player</c> takes.
    /// </summary>
    internal static PlayerReference? Parse(string value, out string? error)
    {
        var trimmed = value.Trim();
        error = null;
        if (trimmed.Length == 0)
        {
            error = $"--player needs a player, as {Forms}.";
            return null;
        }

        string? sandbox = null;
        var at = trimmed.IndexOf('@');
        if (at >= 0)
        {
            if (!trimmed.StartsWith("xbox/", StringComparison.OrdinalIgnoreCase))
            {
                error = $"--player '{trimmed}' can't name a sandbox or issuer. Only xbox/ takes a sandbox, as xbox/<xuid>@<sandbox>.";
                return null;
            }

            var writtenSandbox = trimmed[(at + 1)..].Trim();
            if (writtenSandbox.Length == 0)
            {
                error = $"--player '{trimmed}' has no sandbox after @.";
                return null;
            }

            if (!XboxSandboxId.TryNormalizeForRead(writtenSandbox, out var normalized))
            {
                error = $"--player '{trimmed}' doesn't name a valid sandbox. {XboxSandboxId.ReadFormatDescription}";
                return null;
            }

            sandbox = normalized;
            trimmed = trimmed[..at].Trim();
        }

        var separator = trimmed.IndexOf('/');
        if (separator < 0)
        {
            return new PlayerReference(PlayerIdKind.Master, trimmed, trimmed);
        }

        var prefix = trimmed[..separator].Trim();
        var id = trimmed[(separator + 1)..].Trim();
        if (!Prefixes.TryGetValue(prefix, out var kind))
        {
            error = string.Equals(prefix, "title_player_account", StringComparison.OrdinalIgnoreCase) && id.Length > 0
                ? $"--player '{trimmed}' isn't supported. Use --player title/{id}, or --entity title_player_account/{id}."
                : $"--player '{trimmed}' isn't supported. Use {Forms}.";
            return null;
        }

        var written = $"{prefix.ToLowerInvariant()}/{id}";
        if (id.Length == 0)
        {
            error = $"--player '{trimmed}' has no ID after {prefix.ToLowerInvariant()}/.";
            return null;
        }

        if (kind == PlayerIdKind.Xbox && !ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            error = $"--player '{trimmed}' isn't a valid XBOX user ID. An XUID is a number, such as 2533274900000001.";
            return null;
        }

        return sandbox is null
            ? new PlayerReference(kind, id, written)
            : new PlayerReference(kind, id, $"{written}@{sandbox}", sandbox);
    }

    /// <summary>Checks a <c>--player</c> value, for a command's validator. Returns the error, or <c>null</c>.</summary>
    internal static string? Validate(string value)
    {
        Parse(value, out var error);
        return error;
    }

    /// <summary>
    /// The <c>--player</c> value the invocation's command was given, trimmed, and the kind of ID it
    /// names, or <c>null</c> when it was given none.
    /// </summary>
    internal static (string Value, PlayerIdKind Kind)? Read(ParseResult parseResult) =>
        parseResult.CommandResult.Command.Options.FirstOrDefault(option => option.Name == OptionName) is Option<string> option
            && parseResult.GetValue(option)?.Trim() is { } value
            && Parse(value, out _) is { } player
                ? (value, player.Kind)
                : null;
}

/// <summary>A <c>--player</c> value could be read but doesn't name a player in the title.</summary>
internal sealed class PlayerNotFoundException(string message) : Exception(message);

/// <summary>The <c>--player</c> option, and how a command that takes <c>--playfab-id</c> takes it too.</summary>
internal sealed class PlayerOptions
{
    internal const string PlayFabIdName = "--playfab-id";
    internal const string RequiredError = "Pass the player with --playfab-id or --player.";

    private readonly Option<string?> _player;
    private readonly Option<string> _playFabId;

    // The master PlayFab ID a --player value resolved to, for the command's terminal view.
    private static readonly ConditionalWeakTable<ParseResult, string> ResolvedMasters = new();
    private PlayerOptions(Option<string?> player, Option<string> playFabId)
    {
        _player = player;
        _playFabId = playFabId;
    }

    /// <summary>A <c>--player</c> option with <paramref name="description"/>.</summary>
    internal static Option<string?> Create(string description) =>
        new(PlayerReference.OptionName) { Description = description, HelpName = "player" };

    /// <summary>The error for <c>--player</c> given with <paramref name="optionName"/>.</summary>
    internal static string ConflictError(string optionName) => $"--player can't be used with {optionName}.";

    /// <summary>
    /// Adds <c>--player</c> after <paramref name="playFabId"/> on <paramref name="command"/>, and
    /// requires exactly one of them. <paramref name="playFabId"/> stops being required by itself.
    /// </summary>
    internal static PlayerOptions AddTo(Command command, Option<string> playFabId)
    {
        playFabId.Required = false;
        playFabId.Description = $"{playFabId.Description?.TrimEnd()} Required, or pass --player.".TrimStart();
        var player = Create(
            "The player, " + PlayerReference.Summary + ".");
        command.Options.Insert(command.Options.IndexOf(playFabId) + 1, player);
        command.Validators.Add(result =>
        {
            if (result.GetResult(player) is { Tokens.Count: 0 } || result.GetResult(playFabId) is { Tokens.Count: 0 })
            {
                return;
            }

            var playerValue = result.GetResult(player)?.Tokens[^1].Value;
            var error = (playerValue, result.GetResult(playFabId)) switch
            {
                (null, null) => RequiredError,
                (null, _) => null,
                (_, not null) => ConflictError(PlayFabIdName),
                _ => PlayerReference.Validate(playerValue),
            };
            if (error is not null)
            {
                result.AddError(error);
            }
        });

        return new PlayerOptions(player, playFabId);
    }

    /// <summary>
    /// The player's master PlayFab ID, from <c>--playfab-id</c> or by looking up <c>--player</c>
    /// with <paramref name="client"/>, or <c>null</c> after writing why there's none.
    /// </summary>
    internal async Task<string?> ResolveMasterAsync(
        ParseResult parseResult, PlayFabApiClient client, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (parseResult.GetValue(_player) is not { } value)
        {
            return parseResult.GetValue(_playFabId)!;
        }

        var player = PlayerReference.Parse(value, out _)!;
        var master = await PlayerResolver.TryResolveMasterAsync(parseResult, client, player, stderr, cancellationToken);
        if (master is not null)
        {
            ResolvedMasters.AddOrUpdate(parseResult, master);
        }

        return master;
    }

    /// <summary>
    /// The player's master PlayFab ID for a command's terminal view after it ran: <c>--playfab-id</c>,
    /// or what <c>--player</c> resolved to.
    /// </summary>
    internal string? PlayFabId(ParseResult parseResult) =>
        parseResult.GetValue(_player) is null
            ? parseResult.GetValue(_playFabId)
            : ResolvedMasters.TryGetValue(parseResult, out var master) ? master : null;

    /// <summary>
    /// <see cref="PlayFabCommandHelper.WithClientAsync"/>, with the player's master PlayFab ID
    /// resolved first. When it can't be, the command fails with exit code 1 and sends nothing more.
    /// </summary>
    internal Task<int> WithClientAsync(
        ParseResult parseResult,
        CancellationToken cancellationToken,
        Func<PlayFabApiClient, string, OutputOptions, TextWriter, TextWriter, CancellationToken, Task<int>> run) =>
        PlayFabCommandHelper.WithClientAsync(parseResult, cancellationToken, async (client, output, stdout, stderr, cancellationToken) =>
            await ResolveMasterAsync(parseResult, client, stderr, cancellationToken) is { } playFabId
                ? await run(client, playFabId, output, stdout, stderr, cancellationToken)
                : 1);
}

/// <summary>
/// Finds the ID a command needs from a <c>--player</c> value, with the PlayFab lookups that map one
/// kind of ID to another. Each lookup is a read, sent through the command's client.
/// </summary>
internal static class PlayerResolver
{
    internal const string MasterLookupPath = "/Profile/GetTitlePlayersFromMasterPlayerAccountIds";
    internal const string XboxLookupPath = "/Profile/GetTitlePlayersFromXboxLiveIDs";
    internal const string ProfilePath = "/Profile/GetProfile";
    internal const string PsnLookupPath = "/Server/GetPlayFabIDsFromPSNAccountIDs";
    internal const string SteamLookupPath = "/Server/GetPlayFabIDsFromSteamIDs";
    internal const string NintendoLookupPath = "/Server/GetPlayFabIDsFromNintendoServiceAccountIds";

    internal const string TitlePlayerAccountType = "title_player_account";

    /// <summary>A player found by lookup: their master PlayFab ID, and their title player account when it was needed.</summary>
    internal sealed record Found(string MasterId, string? TitlePlayerAccountId);

    /// <summary>
    /// The player's title player account in <paramref name="titleId"/>, and what a lookup found, or
    /// <c>null</c> for <c>title/</c>, which needs none.
    /// </summary>
    /// <exception cref="PlayerNotFoundException">The value doesn't name a player in the title.</exception>
    /// <exception cref="PlayFabApiException">A lookup failed.</exception>
    internal static async Task<(string TitlePlayerAccountId, Found? Lookup)> ResolveTitlePlayerAsync(
        PlayFabApiClient client, PlayerReference player, string titleId, CancellationToken cancellationToken)
    {
        switch (player.Kind)
        {
            case PlayerIdKind.Title:
                return (player.Id, null);

            case PlayerIdKind.Xbox:
                var lineage = await LookUpXboxAsync(client, player, titleId, cancellationToken);
                return (lineage.TitlePlayerAccountId!, new Found(lineage.MasterPlayerAccountId!, lineage.TitlePlayerAccountId));

            default:
                var master = player.Kind == PlayerIdKind.Master
                    ? player.Id
                    : await LookUpPlatformAsync(client, player, titleId, cancellationToken);
                var titlePlayer = await LookUpTitlePlayerAsync(client, master, titleId, cancellationToken);
                return (titlePlayer, new Found(master, titlePlayer));
        }
    }

    /// <summary>
    /// The player's master PlayFab ID, and what a lookup found, or <c>null</c> for a bare or
    /// <c>master/</c> ID, which needs none.
    /// </summary>
    /// <exception cref="PlayerNotFoundException">The value doesn't name a player in the title.</exception>
    /// <exception cref="PlayFabApiException">A lookup failed.</exception>
    internal static async Task<(string MasterId, Found? Lookup)> ResolveMasterAsync(
        PlayFabApiClient client, PlayerReference player, string titleId, CancellationToken cancellationToken)
    {
        switch (player.Kind)
        {
            case PlayerIdKind.Master:
                return (player.Id, null);

            case PlayerIdKind.Title:
                var master = await LookUpProfileAsync(client, player.Id, titleId, cancellationToken);
                return (master, new Found(master, null));

            case PlayerIdKind.Xbox:
                var lineage = await LookUpXboxAsync(client, player, titleId, cancellationToken);
                return (lineage.MasterPlayerAccountId!, new Found(lineage.MasterPlayerAccountId!, null));

            default:
                var platformMaster = await LookUpPlatformAsync(client, player, titleId, cancellationToken);
                return (platformMaster, new Found(platformMaster, null));
        }
    }

    private static async Task<string> LookUpTitlePlayerAsync(
        PlayFabApiClient client, string masterId, string titleId, CancellationToken cancellationToken)
    {
        var response = await client.CallApiAsync<Profiles.GetTitlePlayersFromMasterPlayerAccountIdsRequest, Profiles.GetTitlePlayersFromMasterPlayerAccountIdsResponse>(
            MasterLookupPath,
            new Profiles.GetTitlePlayersFromMasterPlayerAccountIdsRequest { MasterPlayerAccountIds = [masterId], TitleId = titleId },
            cancellationToken);

        var account = response.TitlePlayerAccounts?
            .FirstOrDefault(pair => string.Equals(pair.Key, masterId, StringComparison.OrdinalIgnoreCase)).Value;
        return account?.Id is { Length: > 0 } id
            ? id
            : throw new PlayerNotFoundException($"Player {masterId} hasn't played title {titleId}, or doesn't exist.");
    }

    private static async Task<Profiles.EntityLineage> LookUpXboxAsync(
        PlayFabApiClient client, PlayerReference player, string titleId, CancellationToken cancellationToken)
    {
        var response = await client.CallApiAsync<Profiles.GetTitlePlayersFromXboxLiveIDsRequest, Profiles.GetTitlePlayersFromProviderIDsResponse>(
            XboxLookupPath,
            new Profiles.GetTitlePlayersFromXboxLiveIDsRequest { XboxLiveIds = [player.Id], Sandbox = player.XboxSandbox, TitleId = titleId },
            cancellationToken);

        return response.TitlePlayerAccounts is { } accounts
            && accounts.TryGetValue(player.Id, out var lineage)
            && lineage is { MasterPlayerAccountId.Length: > 0, TitlePlayerAccountId.Length: > 0 }
                ? lineage
                : throw NotLinked(player, titleId);
    }

    private static async Task<string> LookUpProfileAsync(
        PlayFabApiClient client, string titlePlayerAccountId, string titleId, CancellationToken cancellationToken)
    {
        Profiles.GetEntityProfileResponse response;
        try
        {
            response = await client.CallApiAsync<Profiles.GetEntityProfileRequest, Profiles.GetEntityProfileResponse>(
                ProfilePath,
                new Profiles.GetEntityProfileRequest { Entity = new Profiles.EntityKey { Type = TitlePlayerAccountType, Id = titlePlayerAccountId } },
                cancellationToken);
        }
        catch (PlayFabApiException ex) when (ex.ApiError == "ProfileDoesNotExist")
        {
            throw NoTitlePlayer(titlePlayerAccountId, titleId);
        }

        // GetProfile finds a title player account in any title the caller can read, so check that
        // it belongs to the title in effect.
        var lineage = response.Profile?.Lineage;
        return string.Equals(lineage?.TitleId, titleId, StringComparison.OrdinalIgnoreCase)
            && lineage?.MasterPlayerAccountId is { Length: > 0 } master
            ? master
            : throw NoTitlePlayer(titlePlayerAccountId, titleId);
    }

    private static PlayerNotFoundException NoTitlePlayer(string titlePlayerAccountId, string titleId) =>
        new($"Title player account {titlePlayerAccountId} isn't in title {titleId}, or doesn't exist.");

    private static async Task<string> LookUpPlatformAsync(
        PlayFabApiClient client, PlayerReference player, string titleId, CancellationToken cancellationToken)
    {
        string? playFabId = player.Kind switch
        {
            PlayerIdKind.Psn => (await client.CallApiAsync<Server.GetPlayFabIDsFromPSNAccountIDsRequest, Server.GetPlayFabIDsFromPSNAccountIDsResult>(
                PsnLookupPath,
                new Server.GetPlayFabIDsFromPSNAccountIDsRequest { PSNAccountIDs = [player.Id] },
                cancellationToken)).Data?.FirstOrDefault()?.PlayFabId,
            PlayerIdKind.Steam => (await client.CallApiAsync<Server.GetPlayFabIDsFromSteamIDsRequest, Server.GetPlayFabIDsFromSteamIDsResult>(
                SteamLookupPath,
                new Server.GetPlayFabIDsFromSteamIDsRequest { SteamStringIDs = [player.Id] },
                cancellationToken)).Data?.FirstOrDefault()?.PlayFabId,
            PlayerIdKind.Nintendo => (await client.CallApiAsync<Server.GetPlayFabIDsFromNintendoServiceAccountIdsRequest, Server.GetPlayFabIDsFromNintendoServiceAccountIdsResult>(
                NintendoLookupPath,
                new Server.GetPlayFabIDsFromNintendoServiceAccountIdsRequest { NintendoAccountIds = [player.Id] },
                cancellationToken)).Data?.FirstOrDefault()?.PlayFabId,
            _ => throw new ArgumentOutOfRangeException(nameof(player)),
        };

        return playFabId is { Length: > 0 } ? playFabId : throw NotLinked(player, titleId);
    }

    private static PlayerNotFoundException NotLinked(PlayerReference player, string titleId)
    {
        var (environment, idName) = player.Kind switch
        {
            PlayerIdKind.Xbox => ($" in the {player.XboxSandbox} sandbox", "XUID"),
            PlayerIdKind.Psn => (" in PSN production", "PSN account ID"),
            PlayerIdKind.Nintendo => (" in Nintendo's default environment", "Nintendo Service Account ID"),
            _ => ("", ""),
        };

        var message = $"No player in title {titleId} is linked to {player.Written}{environment}.";
        if (player.Kind == PlayerIdKind.Xbox)
        {
            if (player.Sandbox is null)
            {
                message += $" For a player who signs in from a development sandbox, add it, as {player.Written}@XDKS.1.";
            }
        }
        else if (environment.Length > 0)
        {
            message += $" A player who signed in only from a development environment isn't found by {idName}; use their PlayFab ID instead.";
        }

        return new PlayerNotFoundException(message);
    }

    /// <summary>
    /// Writes the <c>· Player</c> row that names whom a lookup found: always for a command that
    /// changes something, and with <c>--verbose</c> for a read.
    /// </summary>
    internal static void WriteFound(ParseResult parseResult, PlayerReference player, Found found, TextWriter stderr)
    {
        if (!CommandMetadataRegistry.IsMutation(parseResult.CommandResult.Command)
            && !parseResult.GetValue(Program.VerboseOption))
        {
            return;
        }

        var detail = found.TitlePlayerAccountId is { } titlePlayer
            ? $"{player.Written} · title player account {titlePlayer}"
            : player.Written;
        new StepLog(TerminalStream.For(stderr)).Write(StatusRow.Info("Player", found.MasterId, detail));
    }

    /// <summary>
    /// Resolves <paramref name="player"/> with <paramref name="resolve"/>, and writes the
    /// <c>· Player</c> row for a lookup. Returns <c>null</c> after writing why the player couldn't
    /// be found, or why a lookup failed. When <paramref name="cancellationToken"/> stops a lookup before
    /// the service answers, throws <see cref="OperationCanceledException"/>, so the command exits as
    /// canceled and writes nothing.
    /// </summary>
    internal static async Task<string?> TryResolveAsync(
        ParseResult parseResult,
        PlayerReference player,
        TextWriter stderr,
        Func<string, Task<(string Id, Found? Lookup)>> resolve,
        CancellationToken cancellationToken)
    {
        if (TitleId(parseResult, stderr) is not { } titleId)
        {
            return null;
        }

        try
        {
            var (id, lookup) = await resolve(titleId);
            if (lookup is not null)
            {
                WriteFound(parseResult, player, lookup, stderr);
            }

            return id;
        }
        catch (PlayerNotFoundException ex)
        {
            ErrorWriter.WriteMessage(ex.Message, stderr);
            return null;
        }
        catch (PlayFabApiException ex) when (cancellationToken.IsCancellationRequested && ex.HttpStatusCode is null)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr, $"{PlayerReference.OptionName} {player.Written}");
            return null;
        }
    }

    /// <summary>The player's title player account ID, or <c>null</c> after writing why there's none.</summary>
    internal static Task<string?> TryResolveTitlePlayerAsync(
        ParseResult parseResult, PlayFabApiClient client, PlayerReference player, TextWriter stderr, CancellationToken cancellationToken) =>
        TryResolveAsync(parseResult, player, stderr, titleId => ResolveTitlePlayerAsync(client, player, titleId, cancellationToken), cancellationToken);

    /// <summary>The player's master PlayFab ID, or <c>null</c> after writing why there's none.</summary>
    internal static Task<string?> TryResolveMasterAsync(
        ParseResult parseResult, PlayFabApiClient client, PlayerReference player, TextWriter stderr, CancellationToken cancellationToken) =>
        TryResolveAsync(parseResult, player, stderr, titleId => ResolveMasterAsync(client, player, titleId, cancellationToken), cancellationToken);

    /// <summary>The PlayFab title the command runs against, or <c>null</c> after writing why there's none.</summary>
    internal static string? TitleId(ParseResult parseResult, TextWriter stderr)
    {
        var titleId = Program.GetConfiguration(parseResult)["PlayFab:TitleId"]?.Trim();
        if (string.IsNullOrEmpty(titleId))
        {
            ErrorWriter.WriteMessage(PlayFabApiClient.MissingTitleMessage, stderr);
            return null;
        }

        return titleId;
    }
}
