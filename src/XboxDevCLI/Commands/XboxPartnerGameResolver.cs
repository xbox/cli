// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.Commands;

/// <summary>
/// Turns what a command was given, a Store ID or an XBOX title ID, into the 12-character Store ID
/// that Partner Center's package and playtest routes need. A title ID is looked up with the same
/// call as <c>xbox game get</c>.
/// </summary>
internal static partial class XboxPartnerGameResolver
{
    /// <summary>
    /// The <c>--store-id</c> and <c>--title-id</c> options, one of which chooses the game. The title ID is a
    /// context value, filled in from <c>XBOX_TITLE_ID</c> or saved context unless <c>--store-id</c> is given.
    /// </summary>
    internal sealed record GameOptions(Option<string?> StoreId, Option<string?> TitleId);

    internal static GameOptions CreateGameOptions()
    {
        var storeId = new Option<string?>("--store-id")
        {
            Description = "The game's Store ID, such as 9N0000000000, instead of --title-id.",
            HelpName = "id",
        };
        storeId.Validators.Add(ValidateStoreId);
        var titleId = XboxPartnerCommandSupport.CreateTitleIdOption(
            "The game's XBOX title ID, such as 1234ABCD, instead of --store-id.",
            result => result.GetResult(storeId) is not { Implicit: false },
            announcedByCommand: true);
        return new GameOptions(storeId, titleId);
    }

    /// <summary>
    /// Refuses <c>--store-id</c> with <c>--title-id</c>. A command with neither still parses, because the
    /// title can come from context; <see cref="ResolveStoreIdAsync"/> fails when it doesn't.
    /// </summary>
    internal static void RequireOneGame(CommandResult result, GameOptions game)
    {
        if (result.GetResult(game.StoreId) is { Implicit: false }
            && result.GetResult(game.TitleId) is { Implicit: false })
        {
            result.AddError("--store-id and --title-id cannot be combined.");
        }
    }

    /// <summary>
    /// The Store ID given with <c>--store-id</c>, or the one game of <paramref name="sellerId"/> with
    /// the title ID from <c>--title-id</c> or context. The game found for a title is written to
    /// stderr as a <c>Game</c> row before a change, and with <c>--verbose</c> before a read.
    /// </summary>
    internal static async Task<string> ResolveStoreIdAsync(
        ParseResult result,
        GameOptions game,
        IXboxPartnerClient client,
        string baseUrl,
        string sellerId,
        CancellationToken cancellationToken)
    {
        if (result.GetValue(game.StoreId) is { } given)
        {
            TryNormalizeStoreId(given, out var storeId);
            return storeId;
        }

        XboxTitleId.TryNormalize(await GetTitleIdAsync(result, game), out var titleId);
        var (found, name) = await ResolveTitleIdAsync(client, baseUrl, sellerId, titleId!, cancellationToken);
        var line = $"Using Store ID {found} for title {titleId}"
            + (name is null ? "." : $" (\"{XboxPartnerCommandSupport.ForTerminal(name)}\").");
        if (CommandMetadataRegistry.IsMutation(result.CommandResult.Command))
        {
            var source = ContextResolver.GetContextSource(result, game.TitleId);
            var titleDetail = source is null ? $"title {titleId}" : $"title {titleId} ({source})";
            StepLog.Start().Write(StatusRow.Done("Game", name ?? found, titleDetail));
        }

        Program.WriteVerbose(result.GetValue(Program.VerboseOption), () => line);

        return found;
    }

    /// <summary>
    /// Writes the <c>Context</c> row for a title filled in from context that the <c>Game</c> row would have
    /// named, for a change that fails before <see cref="ResolveStoreIdAsync"/> writes that row, so the
    /// title's source is still shown.
    /// </summary>
    internal static void WriteUnannouncedTitle(ParseResult result, GameOptions game)
    {
        if (ContextResolver.GetDeferredOrigin(result, game.TitleId) is { } origin
            && result.GetValue(game.TitleId) is { } value
            && XboxTitleId.TryNormalize(value, out var titleId))
        {
            StepLog.Start().Write(StatusRow.Info("Context", $"--title-id {titleId}", origin));
        }
    }

    /// <summary>
    /// Whether the game is named by its Store ID, so <see cref="ResolveStoreIdAsync"/> looks nothing up
    /// and writes no <c>Game</c> row for a change, leaving the command to write one.
    /// </summary>
    internal static bool IsNamedByStoreId(ParseResult result, GameOptions game) =>
        result.GetValue(game.StoreId) is not null;

    /// <summary>
    /// How a command printed for the caller to run next names the game: by its title ID when the game was found
    /// from one, even from context, or else by its Store ID.
    /// </summary>
    internal static string FollowUpOption(ParseResult result, GameOptions game, string storeId) =>
        result.GetValue(game.StoreId) is null
            && result.GetValue(game.TitleId) is { } title
            && XboxTitleId.TryNormalize(title, out var titleId)
                ? $"--title-id {titleId}"
                : $"--store-id {ShellQuoting.Quote(storeId)}";

    /// <summary>
    /// The title ID from <c>--title-id</c> or context. Without one, fails saying how to set it,
    /// before anything is sent.
    /// </summary>
    private static async Task<string> GetTitleIdAsync(ParseResult result, GameOptions game)
    {
        if (result.GetValue(game.TitleId) is { } titleId)
        {
            return titleId;
        }

        TelemetryRecorder.RecordError(TelemetryErrorTypes.Context);
        throw new InvalidOperationException(await ContextResolver.GetMissingMessageAsync(result, game.TitleId));
    }

    internal const string StoreIdFormat =
        "A Store ID is 12 letters and digits, such as 9N0000000000.";

    [GeneratedRegex("^[0-9A-Za-z]{12}$")]
    private static partial Regex StoreIdPattern();

    internal static bool TryNormalizeStoreId(string? value, out string storeId)
    {
        var trimmed = value?.Trim();
        if (trimmed is not null && StoreIdPattern().IsMatch(trimmed))
        {
            storeId = trimmed.ToUpperInvariant();
            return true;
        }

        storeId = string.Empty;
        return false;
    }

    internal static void ValidateStoreId(OptionResult result)
    {
        if (result.Tokens.Count > 0 && !TryNormalizeStoreId(result.Tokens[0].Value, out _))
        {
            result.AddError($"Invalid Store ID '{result.Tokens[0].Value}'. {StoreIdFormat}");
        }
    }

    internal static void ValidateTitleId(OptionResult result)
    {
        if (result.Tokens.Count > 0 && !XboxTitleId.TryNormalize(result.Tokens[0].Value, out _))
        {
            result.AddError($"Invalid XBOX title ID '{result.Tokens[0].Value}'. {TitleIdFormat}");
        }
    }

    internal const string TitleIdFormat =
        "An XBOX title ID is 1 to 8 hex digits, with an optional 0x prefix, such as 1234ABCD.";

    /// <summary>
    /// The Store ID and name of the seller's one game with <paramref name="titleId"/>. A title ID can
    /// identify several games, and none of them is guessed: the failure names them so the caller
    /// can pick one with <c>--store-id</c>.
    /// </summary>
    internal static async Task<(string StoreId, string? Name)> ResolveTitleIdAsync(
        IXboxPartnerClient client,
        string baseUrl,
        string sellerId,
        string titleId,
        CancellationToken cancellationToken)
    {
        string json;
        using (RequestProgress.Start($"Looking up title {titleId}", label: "Game"))
        {
            json = await client.GetGamesAsync(
                baseUrl, sellerId, titleId: titleId, cancellationToken: cancellationToken);
        }

        return PickGame(json, titleId);
    }

    internal static (string StoreId, string? Name) PickGame(string gamesJson, string titleId)
    {
        var names = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(gamesJson);
        if (document.RootElement.TryGetProperty("games", out var games)
            && games.ValueKind == JsonValueKind.Array)
        {
            foreach (var game in games.EnumerateArray())
            {
                if (game.ValueKind == JsonValueKind.Object
                    && game.TryGetProperty("xboxTitleId", out var title)
                    && string.Equals(title.GetString(), titleId, StringComparison.OrdinalIgnoreCase)
                    && game.TryGetProperty("storeId", out var store)
                    && store.GetString() is { Length: > 0 } id)
                {
                    // The Store ID goes into request paths and recovery commands, so a malformed one is refused.
                    if (!TryNormalizeStoreId(id, out var storeId))
                    {
                        throw new InvalidOperationException(
                            $"The game with XBOX title ID {titleId} has a Store ID that isn't valid: "
                            + $"'{XboxPartnerCommandSupport.ForTerminal(id)}'. {StoreIdFormat} Pass --store-id instead.");
                    }

                    var name = XboxPartnerCommandSupport.ReadString(game, "name");
                    names.TryAdd(storeId, name.Length > 0 ? name : null);
                }
            }
        }

        switch (names.Count)
        {
            case 1:
                return (names.Keys.First(), names.Values.First());
            case 0:
                throw new InvalidOperationException(
                    $"No game with XBOX title ID {titleId} was found for this seller. Check the title ID and the "
                    + "seller, or pass --store-id. The title ID comes from --title-id, XBOX_TITLE_ID, or "
                    + "'xbox context set title-id'.");
            default:
                throw new InvalidOperationException(
                    $"XBOX title ID {titleId} identifies {names.Count} games: "
                    + string.Join(", ", names.Select(game => game.Value is { } name
                        ? $"{game.Key} (\"{XboxPartnerCommandSupport.ForTerminal(name)}\")"
                        : game.Key))
                    + ". Pass one of them with --store-id.");
        }
    }
}
