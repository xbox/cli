// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.CommandLine;
using System.Text.Json;
using XboxDevCLI.PlayFab.Generated.Admin;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the <c>playfab player-data</c> command group: reading and writing a player's custom
/// data. The <c>get</c>, <c>set</c>, and <c>delete</c> commands together cover all twelve
/// underlying Admin user-data endpoints via <c>--visibility</c> (read/write tier) and
/// <c>--publisher</c> (title vs. publisher scope):
/// <list type="bullet">
///   <item><c>client</c> — readable and writable by the game client (<c>GetUserData</c>).</item>
///   <item><c>read-only</c> — client-readable, server-writable (<c>GetUserReadOnlyData</c>).</item>
///   <item><c>internal</c> — server/admin only (<c>GetUserInternalData</c>).</item>
/// </list>
/// The commands do more than wrap the API: <c>set</c> accepts a single <c>--key K --value V</c>
/// pair (no JSON needed, value stored verbatim), <c>get --key K --value-only</c> writes just the
/// bare value to stdout, and <c>delete</c> is a dedicated verb for removing keys.
/// </summary>
internal static class PlayerDataCommandFactory
{
    /// <summary>
    /// The <c>--visibility</c> values and the API-path fragment each selects. One table rather
    /// than a list plus a parallel switch, so the accepted values and the paths they reach cannot
    /// disagree.
    /// </summary>
    private static readonly (string Visibility, string Tier)[] VisibilityTiers =
    [
        ("client", ""),
        ("read-only", "ReadOnly"),
        ("internal", "Internal"),
    ];

    /// <summary>
    /// The API-path fragment <c>--publisher</c> selects: the empty string for the title's own
    /// data, and <c>Publisher</c> for the data shared across the publisher's titles.
    /// </summary>
    private static readonly string[] Scopes = ["", "Publisher"];

    private static readonly string[] Visibilities =
        [.. VisibilityTiers.Select(entry => entry.Visibility)];

    /// <summary>
    /// Every path <c>get</c> can reach across <c>--visibility</c> and <c>--publisher</c>. Built
    /// from the same shape <see cref="TryResolvePaths"/> uses, so the paths Help advertises are
    /// the paths the command calls; the guard test then checks each one against the bundled
    /// PlayFab metadata, which is what catches a wrong shape.
    /// </summary>
    internal static readonly IReadOnlyList<string> GetPaths = BuildPaths("Get");

    /// <summary>
    /// Every path the writing verbs can reach. <c>delete</c> shares this list because it removes
    /// keys through <c>UpdateUser*Data</c> rather than a <c>Delete*</c> operation.
    /// </summary>
    internal static readonly IReadOnlyList<string> SetPaths = BuildPaths("Update");

    private static string BuildPath(string verb, string scope, string tier) =>
        $"/Admin/{verb}User{scope}{tier}Data";

    private static IReadOnlyList<string> BuildPaths(string verb) =>
        [.. Scopes.SelectMany(scope =>
            VisibilityTiers.Select(entry => BuildPath(verb, scope, entry.Tier)))];

    public static Command Create()
    {
        var data = new Command("player-data", "Manage title- or publisher-scoped player data");
        data.Subcommands.Add(CreateGetCommand());
        data.Subcommands.Add(CreateSetCommand());
        data.Subcommands.Add(CreateDeleteCommand());
        return data;
    }

    private static Option<string?> VisibilityOption()
    {
        var option = OptionalOption("--visibility", "Data tier: client (default), read-only, or internal.");
        option.CompletionSources.Add(Visibilities);
        return option;
    }

    private static Option<bool> PublisherOption() =>
        new("--publisher") { Description = "Use the player's publisher data, shared by the publisher's titles, instead of title data." };

    #region get

    private static Command CreateGetCommand()
    {
        var playFabIdOption = PlayFabIdRequired();
        var visibilityOption = VisibilityOption();
        var publisherOption = PublisherOption();
        var keyOption = OptionValues.RepeatableOption(
            "--key",
            "A key to get. Repeat for more. Default: every key.",
            helpName: "key");
        var valueOnlyOption = new Option<bool>("--value-only")
        {
            Description = "Write only the value of the one --key, not JSON.",
        };
        var ifChangedOption = new Option<double?>("--if-changed-from-version")
        {
            Description = "Return the data only if its DataVersion differs from this one.",
        };

        var command = new Command("get", "Get a player's custom data")
        {
            playFabIdOption,
            visibilityOption,
            publisherOption,
            keyOption,
            valueOnlyOption,
            ifChangedOption,
        };
        var playerOptions = PlayerOptions.AddTo(command, playFabIdOption);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            playerOptions.WithClientAsync(parseResult, cancellationToken, (client, playFabId, output, stdout, stderr, cancellationToken) =>
                RunGetAsync(
                    client,
                    playFabId,
                    parseResult.GetValue(visibilityOption),
                    parseResult.GetValue(publisherOption),
                    TrimValues(parseResult.GetValue(keyOption)),
                    parseResult.GetValue(valueOnlyOption),
                    parseResult.GetValue(ifChangedOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: GetPaths,
            Output: "A row for each key with its value, its permission, and when it was last updated. With "
                + "--value-only, the key's value as is. --output json writes each key's Value, LastUpdated, and "
                + "Permission, and the data's DataVersion.",
            Terminal: TerminalView.Rows(context => KeyRows(context.Payload)),
            Examples:
            [
                new("Get every key in a player's client data", "xbox playfab player-data get --playfab-id PLAYER123"),
                new("Get the value of level in a player's read-only data", "xbox playfab player-data get --playfab-id PLAYER123 --visibility read-only --key level --value-only"),
                new("Get every key in the client data of the player with an XBOX user ID", "xbox playfab player-data get --player xbox/2533274900000001"),
                new("Get every key in the client data of a player in a development sandbox", "xbox playfab player-data get --player xbox/2533274900000001@XDKS.1"),
            ]));
    }

    /// <summary>
    /// Action for <c>player-data get</c>. Resolves the endpoint from <c>--visibility</c>/
    /// <c>--publisher</c>; with <c>--value-only</c> it returns the bare value for a single
    /// <c>--key</c>, otherwise it returns the full response for the requested keys (or all keys).
    /// </summary>
    internal static async Task<int> RunGetAsync(
        PlayFabApiClient client, string playFabId, string? visibility, bool publisher,
        IReadOnlyList<string> keys, bool valueOnly, double? ifChanged,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryResolvePaths(visibility, publisher, out var getPath, out _, out _, out var error))
        {
            ErrorWriter.WriteMessage(error!, stderr);
            return 1;
        }

        if (valueOnly)
        {
            if (keys.Count != 1)
            {
                ErrorWriter.WriteMessage("--value-only requires exactly one --key.", stderr);
                return 1;
            }

            // --if-changed-from-version can legitimately make PlayFab withhold the data (when the
            // version matches), which value-only can't distinguish from a missing key. Reject the
            // combination rather than silently dropping the filter or printing a misleading error.
            if (ifChanged.HasValue)
            {
                ErrorWriter.WriteMessage("--value-only cannot be combined with --if-changed-from-version.", stderr);
                return 1;
            }

            return await RunGetValueAsync(client, getPath, playFabId, keys[0], output, stdout, stderr, cancellationToken);
        }

        var request = BuildGetRequest(playFabId, keys.Count > 0 ? [.. keys] : null, ifChanged);
        return await RunAsync(client, getPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    private static async Task<int> RunGetValueAsync(
        PlayFabApiClient client, string getPath, string playFabId, string key,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var request = BuildGetRequest(playFabId, new List<string> { key }, null);
        var body = JsonSerializer.Serialize(request, RequestOptions);

        try
        {
            var response = await client.CallApiAsync(getPath, body, cancellationToken: cancellationToken);
            if (TryExtractDataValue(response, key, out var value))
            {
                stdout.WriteLine(value);
                return 0;
            }

            ErrorWriter.WriteMessage($"Key '{key}' not found for the player.", stderr);
            return 1;
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);
            return 1;
        }
    }

    #endregion

    #region set

    private static Command CreateSetCommand()
    {
        var playFabIdOption = PlayFabIdRequired();
        var visibilityOption = VisibilityOption();
        var publisherOption = PublisherOption();
        var keyOption = OptionalOption("--key", "Key to set, with --value.");
        var valueOption = OptionalOption("--value", "Value for --key, stored as is.");
        var dataOption = OptionalOption("--data", "JSON object of keys and values to set, instead of --key and --value.");
        var permissionOption = OptionalOption("--permission",
            "Who can read the keys: Private (the player) or Public (other players too). Replaces each " +
            "key's permission. Required, except with --visibility internal.");

        var command = new Command("set", "Set keys in a player's custom data")
        {
            playFabIdOption,
            visibilityOption,
            publisherOption,
            keyOption,
            valueOption,
            dataOption,
            permissionOption,
        };
        var playerOptions = PlayerOptions.AddTo(command, playFabIdOption);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            playerOptions.WithClientAsync(parseResult, cancellationToken, (client, playFabId, output, stdout, stderr, cancellationToken) =>
                RunSetAsync(
                    client,
                    playFabId,
                    parseResult.GetValue(visibilityOption),
                    parseResult.GetValue(publisherOption),
                    parseResult.GetValue(keyOption),
                    parseResult.GetValue(valueOption),
                    parseResult.GetValue(dataOption),
                    parseResult.GetValue(permissionOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: SetPaths,
            Output: "The keys set, and the player's new data version. --output json writes DataVersion.",
            Terminal: TerminalView.Outcome(context => StatusRow.Outcome(
                "Saved",
                SetKeys(context.ParseResult?.GetValue(keyOption), context.ParseResult?.GetValue(dataOption)),
                DataVersion(context.Payload))),
            Examples:
            [
                new("Set level in a player's read-only data, readable by other players", "xbox playfab player-data set --playfab-id PLAYER123 --visibility read-only --key level --value 5 --permission Public --playfab-title-id ABC123"),
                new("Set rating in a player's internal data", "xbox playfab player-data set --playfab-id PLAYER123 --visibility internal --key rating --value 1500 --playfab-title-id ABC123"),
                new("Set rating in the internal data of the player with a title player account ID", "xbox playfab player-data set --player title/TITLEPLAYER123 --visibility internal --key rating --value 1500 --playfab-title-id ABC123"),
            ]));
    }

    /// <summary>
    /// Action for <c>player-data set</c>. Takes either a single <c>--key</c>/<c>--value</c> pair
    /// (value stored verbatim) or a <c>--data</c> JSON object (the two are mutually exclusive),
    /// and writes the data. Returns 1 (with an error on stderr) on any invalid input.
    /// </summary>
    /// <remarks>
    /// <c>--permission</c> is required for the <c>client</c> and <c>read-only</c> tiers and
    /// rejected for <c>internal</c>, which has no permission. PlayFab applies the request's
    /// <c>Permission</c> to every key it writes and treats an absent one as <c>Private</c>, so
    /// leaving it optional would turn a Public key Private whenever its value was set again.
    /// </remarks>
    internal static async Task<int> RunSetAsync(
        PlayFabApiClient client, string playFabId, string? visibility, bool publisher,
        string? key, string? value, string? dataJson, string? permissionRaw,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryResolvePaths(visibility, publisher, out _, out var setPath, out var isInternal, out var pathError))
        {
            ErrorWriter.WriteMessage(pathError!, stderr);
            return 1;
        }

        var keyProvided = key is not null;
        var valueProvided = value is not null;
        var dataProvided = !string.IsNullOrWhiteSpace(dataJson);

        if ((keyProvided || valueProvided) && dataProvided)
        {
            ErrorWriter.WriteMessage("Use --key/--value or --data, not both.", stderr);
            return 1;
        }

        if (keyProvided && string.IsNullOrWhiteSpace(key))
        {
            ErrorWriter.WriteMessage("--key must not be blank.", stderr);
            return 1;
        }

        if (keyProvided != valueProvided)
        {
            ErrorWriter.WriteMessage("--key and --value must be used together.", stderr);
            return 1;
        }

        Dictionary<string, object>? data;
        if (dataProvided)
        {
            if (!TryParseDataObject(dataJson, out data, out var dataError))
            {
                ErrorWriter.WriteMessage(dataError!, stderr);
                return 1;
            }
        }
        else if (keyProvided)
        {
            data = new Dictionary<string, object>(StringComparer.Ordinal) { [key!.Trim()] = value! };
        }
        else
        {
            data = null;
        }

        if (data is null || data.Count == 0)
        {
            ErrorWriter.WriteMessage("Nothing to set: provide --key and --value, or --data.", stderr);
            return 1;
        }

        if (!TryParseEnum<UserDataPermission>("--permission", permissionRaw, out var permission, out var permError))
        {
            ErrorWriter.WriteMessage(permError!, stderr);
            return 1;
        }

        if (permission.HasValue && isInternal)
        {
            ErrorWriter.WriteMessage("--permission is not valid for '--visibility internal' (internal data is server-only).", stderr);
            return 1;
        }

        if (!permission.HasValue && !isInternal)
        {
            ErrorWriter.WriteMessage(
                "--permission is required: PlayFab replaces the permission of every key it writes. " +
                "Add '--permission Private' so only the player can read the keys, or '--permission Public' " +
                "so other players can read them too.",
                stderr);
            return 1;
        }

        if (isInternal)
        {
            var internalRequest = BuildUpdateInternalRequest(playFabId, data, null);
            return await RunAsync(client, setPath, internalRequest, output, stdout, stderr, cancellationToken: cancellationToken);
        }

        var request = BuildUpdateRequest(playFabId, data, null, permission);
        return await RunAsync(client, setPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region delete

    private static Command CreateDeleteCommand()
    {
        var playFabIdOption = PlayFabIdRequired();
        var visibilityOption = VisibilityOption();
        var publisherOption = PublisherOption();
        var keyOption = OptionValues.RepeatableOption("--key", "Key to delete. Repeat for more.", helpName: "key", required: true);

        var command = new Command("delete", "Delete keys from a player's custom data")
        {
            playFabIdOption,
            visibilityOption,
            publisherOption,
            keyOption,
        };
        var playerOptions = PlayerOptions.AddTo(command, playFabIdOption);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var visibility = parseResult.GetValue(visibilityOption);
            var publisher = parseResult.GetValue(publisherOption);
            if (!TryResolvePaths(visibility, publisher, out _, out var setPath, out _, out var pathError))
            {
                ErrorWriter.WriteMessage(pathError!, Console.Error);
                return Task.FromResult(1);
            }

            // A platform ID is looked up in the title, so the title decides whose keys go, and must
            // be on the command line. A master or title player account ID names the player itself.
            if (PlayerReference.Read(parseResult) is (var player, not (PlayerIdKind.Master or PlayerIdKind.Title))
                && ContextResolver.RefuseImplicitTitle(parseResult, setPath!, $"{PlayerReference.OptionName} {player}"))
            {
                return Task.FromResult(1);
            }

            // Resolve the player first, so the confirmation names whose keys go.
            return playerOptions.WithClientAsync(parseResult, cancellationToken, async (client, playFabId, output, stdout, stderr, cancellationToken) =>
            {
                var keys = TrimValues(parseResult.GetValue(keyOption));
                if (!await Program.ConfirmDestructiveOperationAsync(
                    parseResult,
                    setPath!,
                    [
                        ("Player", playFabId),
                        ("Keys", string.Join(" · ", keys)),
                    ],
                    cancellationToken,
                    $"Delete {KeysToDelete(keys)} of player {playFabId}"))
                {
                    return 1;
                }

                return await RunDeleteAsync(
                    client,
                    playFabId,
                    visibility,
                    publisher,
                    keys,
                    output, stdout, stderr,
                    cancellationToken);
            });
        });
        return command.WithMetadata(new CommandMetadata(
            ApiPaths: SetPaths,
            Details: "With a --player such as steam/<id>, pass --playfab-title-id on the command line.",
            Output: "The keys deleted, and the player's new data version. --output json writes DataVersion.",
            Terminal: TerminalView.Outcome(context => StatusRow.Outcome(
                "Deleted",
                Line.Join(TrimValues(context.ParseResult?.GetValue(keyOption)).Select(key => (Line?)Line.Plain(key))),
                DataVersion(context.Payload))),
            Examples:
            [
                new("Delete a player's level and legacyFlag keys", "xbox playfab player-data delete --playfab-id PLAYER123 --key level --key legacyFlag --playfab-title-id ABC123"),
                new("Delete the level key of the player with a Steam ID", "xbox playfab player-data delete --player steam/76561190000000001 --key level --playfab-title-id ABC123"),
            ],
            Confirms: true));
    }

    /// <summary>
    /// Action for <c>player-data delete</c>: removes the given keys via the update endpoint's
    /// <c>KeysToRemove</c>. Returns 1 (with an error on stderr) on invalid input.
    /// </summary>
    /// <remarks>
    /// The command asks before calling this. The client's fail-closed check covers only the
    /// operations <see cref="Safety.DestructiveOperations"/> names, so it doesn't apply to this call.
    /// </remarks>
    internal static async Task<int> RunDeleteAsync(
        PlayFabApiClient client, string playFabId, string? visibility, bool publisher, IReadOnlyList<string> keys,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryResolvePaths(visibility, publisher, out _, out var setPath, out var isInternal, out var pathError))
        {
            ErrorWriter.WriteMessage(pathError!, stderr);
            return 1;
        }

        if (isInternal)
        {
            var internalRequest = BuildUpdateInternalRequest(playFabId, null, [.. keys]);
            return await RunAsync(client, setPath, internalRequest, output, stdout, stderr, cancellationToken: cancellationToken);
        }

        var request = BuildUpdateRequest(playFabId, null, [.. keys], null);
        return await RunAsync(client, setPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region Terminal views

    /// <summary>The player's keys, a row each, with their values as text.</summary>
    internal static IEnumerable<StatusRow> KeyRows(JsonElement payload)
    {
        if (TerminalValues.Read(payload, nameof(GetUserDataResult.Data)) is not { ValueKind: JsonValueKind.Object } data
            || !data.EnumerateObject().Any())
        {
            return [StatusRow.Field("Player data", Line.Styled("No keys found.", StyleNames.GridDetail))];
        }

        return [.. data.EnumerateObject().Select(key => StatusRow.Field(
            key.Name,
            TerminalValues.Read(key.Value, nameof(UserDataRecord.Value)) is { ValueKind: JsonValueKind.String } value
                ? Line.Plain(value.GetString())
                : TerminalValues.Missing,
            Line.Join([
                TerminalValues.Read(key.Value, nameof(UserDataRecord.Permission)) is { ValueKind: JsonValueKind.String } permission
                    ? TerminalValues.Text(permission)
                    : null,
                TerminalValues.Read(key.Value, nameof(UserDataRecord.LastUpdated)) is { ValueKind: JsonValueKind.String } updated
                    ? Line.Plain("updated ").Then(TerminalValues.Time(updated))
                    : null,
            ])))];
    }

    // The keys a set named, from --key or the keys of --data.
    private static Line SetKeys(string? key, string? dataJson)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            return Line.Plain(key.Trim());
        }

        return TryParseDataObject(dataJson, out var data, out _) && data is { Count: > 0 }
            ? Line.Join(data.Keys.Select(name => (Line?)Line.Plain(name)))
            : Line.Plain("Player data");
    }

    private static Line? DataVersion(JsonElement response) =>
        TerminalValues.Read(response, nameof(UpdateUserDataResult.DataVersion)) is { ValueKind: JsonValueKind.Number } version
            ? Line.Plain($"data version {version.GetRawText()}")
            : null;

    #endregion

    #region Build helpers

    /// <summary>
    /// Resolves the get/set endpoint paths for a (<paramref name="visibility"/>,
    /// <paramref name="publisher"/>) combination. <paramref name="visibility"/> defaults to
    /// <c>client</c> when absent. Returns <c>false</c> with an <paramref name="error"/> for an
    /// unknown visibility value.
    /// </summary>
    internal static bool TryResolvePaths(
        string? visibility, bool publisher,
        out string getPath, out string setPath, out bool isInternal, out string? error)
    {
        getPath = string.Empty;
        setPath = string.Empty;
        isInternal = false;
        error = null;

        var value = string.IsNullOrWhiteSpace(visibility) ? "client" : visibility.Trim().ToLowerInvariant();
        var match = VisibilityTiers.FirstOrDefault(
            entry => string.Equals(entry.Visibility, value, StringComparison.Ordinal));

        if (match.Visibility is null)
        {
            error = $"Invalid value '{visibility}' for option '--visibility'. Allowed values: {string.Join(", ", Visibilities)}.";
            return false;
        }

        var scope = publisher ? "Publisher" : string.Empty;
        getPath = BuildPath("Get", scope, match.Tier);
        setPath = BuildPath("Update", scope, match.Tier);
        isInternal = value == "internal";
        return true;
    }

    /// <summary>
    /// Parses the <c>--data</c> JSON object into a string-valued dictionary. PlayFab custom-data
    /// values are strings, so each value is serialized to a string: JSON strings are stored
    /// verbatim, scalars (number/boolean) as their literal form, and complex values (objects and
    /// arrays) as their JSON text. A <c>null</c> value is rejected (ambiguous in a strings-only
    /// map — use <c>player-data delete</c> to remove keys). Returns <c>true</c> with a <c>null</c>
    /// result when the value is absent.
    /// </summary>
    internal static bool TryParseDataObject(
        string? json, out Dictionary<string, object>? result, out string? error)
    {
        result = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON for --data: {ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Invalid --data: expected a JSON object of key/value pairs, e.g. '{\"level\":\"5\"}'.";
                return false;
            }

            var dict = new Dictionary<string, object>();
            foreach (var property in root.EnumerateObject())
            {
                var dataKey = property.Name;
                var element = property.Value;
                switch (element.ValueKind)
                {
                    case JsonValueKind.String:
                        // Stored unquoted (the raw text would keep the surrounding JSON quotes).
                        dict[dataKey] = element.GetString()!;
                        break;
                    case JsonValueKind.Null or JsonValueKind.Undefined:
                        error = $"Invalid --data: the value for key '{dataKey}' is null. Player data values are strings — " +
                                "provide a value, or use 'player-data delete' to remove the key.";
                        return false;
                    default:
                        // number/boolean -> literal (5, true); object/array -> JSON text ({...}, [...]).
                        dict[dataKey] = element.GetRawText();
                        break;
                }
            }

            result = dict;
            return true;
        }
    }

    /// <summary>
    /// Extracts <c>data.Data[key].Value</c> from a raw PlayFab response envelope. Returns
    /// <c>false</c> when the key is absent; the extracted value may itself be <c>null</c>.
    /// </summary>
    internal static bool TryExtractDataValue(string responseJson, string key, out string? value)
    {
        value = null;

        using var doc = JsonDocument.Parse(responseJson);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("Data", out var dataObj) ||
            dataObj.ValueKind != JsonValueKind.Object ||
            !dataObj.TryGetProperty(key, out var record) ||
            record.ValueKind != JsonValueKind.Object ||
            !record.TryGetProperty("Value", out var valueElement))
        {
            return false;
        }

        value = valueElement.GetString();
        return true;
    }

    internal static GetUserDataRequest BuildGetRequest(string playFabId, List<string>? keys, double? ifChanged) =>
        new()
        {
            PlayFabId = playFabId,
            Keys = keys,
            IfChangedFromDataVersion = ifChanged,
        };

    internal static UpdateUserDataRequest BuildUpdateRequest(
        string playFabId, Dictionary<string, object>? data, List<string>? keysToRemove, UserDataPermission? permission) =>
        new()
        {
            PlayFabId = playFabId,
            Data = data,
            KeysToRemove = keysToRemove,
            Permission = permission,
        };

    internal static UpdateUserInternalDataRequest BuildUpdateInternalRequest(
        string playFabId, Dictionary<string, object>? data, List<string>? keysToRemove) =>
        new()
        {
            PlayFabId = playFabId,
            Data = data,
            KeysToRemove = keysToRemove,
        };

    #endregion
}
