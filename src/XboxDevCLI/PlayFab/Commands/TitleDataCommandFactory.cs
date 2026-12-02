// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using XboxDevCLI.PlayFab.Generated.Admin;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the <c>playfab title-data</c> command group for reading, setting, and deleting
/// title-wide key/value data in the client-readable or internal tiers.
/// </summary>
internal static class TitleDataCommandFactory
{
    internal const string GetTitleDataPath = "/Admin/GetTitleData";
    internal const string GetTitleInternalDataPath = "/Admin/GetTitleInternalData";
    internal const string SetTitleDataPath = "/Admin/SetTitleData";
    internal const string SetTitleInternalDataPath = "/Admin/SetTitleInternalData";

    /// <summary>Every path <c>get</c> can reach, both tiers of <c>--internal</c>.</summary>
    internal static readonly IReadOnlyList<string> GetPaths =
        [GetTitleDataPath, GetTitleInternalDataPath];

    /// <summary>
    /// Every path the writing verbs can reach. <c>delete</c> shares this list because it removes
    /// keys by setting them to null rather than through a <c>Delete*</c> operation.
    /// </summary>
    internal static readonly IReadOnlyList<string> SetPaths =
        [SetTitleDataPath, SetTitleInternalDataPath];

    private const string TierLearnMore =
        "--internal selects the server-only internal tier; omit it for the client-readable tier.";

    private static readonly JsonSerializerOptions RequestOptionsIncludingNulls = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly JsonSerializerOptions SummaryOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Command Create()
    {
        var command = new Command("title-data", "Manage title data key/value pairs");

        command.Subcommands.Add(CreateGetCommand());
        command.Subcommands.Add(CreateSetCommand());
        command.Subcommands.Add(CreateDeleteCommand());

        return command;
    }

    internal static (string apiPath, GetTitleDataRequest request) BuildGetCall(
        bool internalTier,
        List<string>? keys)
    {
        var request = new GetTitleDataRequest
        {
            Keys = keys,
        };

        return (internalTier ? GetTitleInternalDataPath : GetTitleDataPath, request);
    }

    internal static (string apiPath, SetTitleDataRequest request) BuildSetCall(
        bool internalTier,
        string key,
        string? value)
    {
        var request = new SetTitleDataRequest
        {
            Key = key,
            Value = value,
        };

        return (internalTier ? SetTitleInternalDataPath : SetTitleDataPath, request);
    }

    private static Option<bool> CreateInternalOption() => new("--internal")
    {
        Description = "Use the server-only internal title data tier.",
    };

    /// <summary>
    /// True when the caller explicitly asked for a format instead of the single-key bare-value
    /// default: an explicit <c>-o</c>/<c>--output</c>, or <c>--data-only</c>. An omitted
    /// <c>--output</c> is implicit and does not count.
    /// </summary>
    internal static bool RequestsExplicitStructuredOutput(ParseResult parseResult) =>
        parseResult.GetResult(Program.OutputOption) is { Implicit: false } ||
        parseResult.GetValue(Program.DataOnlyOption);

    private static Command CreateGetCommand()
    {
        var internalOption = CreateInternalOption();
        var keyArgument = new Argument<string?>("key")
        {
            Description = "Single title data key to retrieve. Prints only that key's raw value " +
                "unless -o/--output or --data-only asks for a format.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var keyOption = RepeatableOption(
            "--key",
            "key",
            "Title data key to retrieve. Repeat for more keys. One key works like the positional " +
                "key; omit both to get every key.");

        var command = new Command("get", "Get title data values")
        {
            keyArgument,
            internalOption,
            keyOption,
        };

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunGetAsync(
                    client,
                    parseResult.GetValue(internalOption),
                    parseResult.GetValue(keyArgument),
                    TrimValues(parseResult.GetValue(keyOption)),
                    // A single key prints its bare value by default. An explicit -o/--output or
                    // --data-only wins over it.
                    RequestsExplicitStructuredOutput(parseResult),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: GetPaths,
            Output: "With one key, that key's value as it's stored. Otherwise, a row for each key with its value. "
                + "--output json writes the response as JSON, even for one key.",
            Terminal: TerminalView.Rows(context => KeyRows(context.Payload)),
            Examples:
            [
                "xbox playfab title-data get MyKey",
                "xbox playfab title-data get --key MyKey --key OtherKey",
                "xbox playfab title-data get --internal",
            ],
            LearnMore: [TierLearnMore]));
    }

    internal static async Task<int> RunGetAsync(
        PlayFabApiClient client,
        bool internalTier,
        string? positionalKey,
        IReadOnlyList<string> keyOptions,
        bool explicitStructuredOutput,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // The positional key and --key are the same input; supplying both is ambiguous.
        if (positionalKey is not null && keyOptions.Count > 0)
        {
            ErrorWriter.WriteMessage("Use the positional key or --key, not both.", stderr);
            return 1;
        }

        // A present-but-blank key is user error (e.g. an empty shell variable); reject it rather
        // than silently treating it as "all keys", which would be a surprising wide read.
        if (positionalKey is not null && string.IsNullOrWhiteSpace(positionalKey))
        {
            ErrorWriter.WriteMessage("Key must not be blank.", stderr);
            return 1;
        }

        List<string>? keys = positionalKey is not null
            ? [positionalKey.Trim()]
            : keyOptions.Count > 0 ? [.. keyOptions] : null;
        var singleKey = keys is [var onlyKey] ? onlyKey : null;

        var (apiPath, request) = BuildGetCall(internalTier, keys);
        var jsonBody = JsonSerializer.Serialize(request, RequestOptions);

        try
        {
            var response = await client.CallApiAsync(apiPath, jsonBody, cancellationToken: cancellationToken);
            if (singleKey is not null)
            {
                if (!TryExtractTitleDataValue(response, singleKey, out var value))
                {
                    ErrorWriter.WriteMessage($"Key '{singleKey}' was not found.", stderr);
                    return 1;
                }

                if (!explicitStructuredOutput)
                {
                    stdout.WriteLine(value);
                    return 0;
                }
            }

            ResultWriter.Write(response, output, stdout, stderr);
            return 0;
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);
            return 1;
        }
    }

    private static Command CreateSetCommand()
    {
        var internalOption = CreateInternalOption();
        var keyOption = new Option<string?>("--key")
        {
            Description = "The single title data key to set (use with --value).",
        };
        var valueOption = new Option<string?>("--value")
        {
            Description = "The value to set for --key. Stored verbatim (may contain any characters).",
        };
        var dataOption = new Option<string?>("--data")
        {
            Description = "JSON object of key/value pairs to set multiple keys at once. Mutually exclusive with --key/--value.",
        };

        var command = new Command("set", "Set one or more title data values")
        {
            internalOption,
            keyOption,
            valueOption,
            dataOption,
        };

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunSetAsync(
                    client,
                    parseResult.GetValue(internalOption),
                    parseResult.GetValue(keyOption),
                    parseResult.GetValue(valueOption),
                    parseResult.GetValue(dataOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: SetPaths,
            Output: MutationOutput("set"),
            Terminal: MutationView("Saved", internalOption),
            Examples:
            [
                "xbox playfab title-data set --key MyKey --value my-value --playfab-title-id ABC123",
                "xbox playfab title-data set --internal --key MyKey --value my-value --playfab-title-id ABC123",
            ],
            LearnMore: [TierLearnMore]));
    }

    internal static async Task<int> RunSetAsync(
        PlayFabApiClient client,
        bool internalTier,
        string? key,
        string? value,
        string? dataJson,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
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

        Dictionary<string, string>? data;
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
            data = new Dictionary<string, string>(StringComparer.Ordinal) { [key!.Trim()] = value! };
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

        var nullableData = data.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.Ordinal);
        return await RunMutationAsync(client, internalTier, nullableData, includeNullValues: false, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    private static Command CreateDeleteCommand()
    {
        var internalOption = CreateInternalOption();
        var keyOption = RepeatableOption("--key", "key", "Title data key to remove. Repeat for more keys.", required: true);

        var command = new Command("delete", "Delete one or more title data keys")
        {
            internalOption,
            keyOption,
        };

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunDeleteAsync(
                    client,
                    parseResult.GetValue(internalOption),
                    TrimValues(parseResult.GetValue(keyOption)),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: SetPaths,
            Output: MutationOutput("deleted"),
            Terminal: MutationView("Deleted", internalOption),
            Examples:
            [
                "xbox playfab title-data delete --key MyKey --key OldKey --playfab-title-id ABC123",
            ],
            SafetyDetails:
                "The named keys are removed by writing a null value through SetTitleData or " +
                "SetTitleInternalData, so --confirm does not apply; only the keys named with " +
                "--key are affected.",
            LearnMore: [TierLearnMore]));
    }

    /// <summary>
    /// Removes title data keys by calling <c>SetTitleData</c> with a <c>null</c> value for each key.
    /// </summary>
    /// <remarks>
    /// This verb is intentionally <b>not</b> gated behind <c>--confirm</c>: it routes through
    /// <c>SetTitleData</c>/<c>SetTitleInternalData</c> (not a <c>Delete*</c>/<c>Shutdown*</c>
    /// path), so the catastrophic hard-gate in <see cref="PlayFabApiClient.CallApiAsync"/> does
    /// not apply. Removing explicitly named keys is a targeted operation, no more destructive than
    /// <c>set</c> overwriting an existing value, so it deliberately relies on the read-only
    /// convention rather than requiring confirmation.
    /// </remarks>
    internal static async Task<int> RunDeleteAsync(
        PlayFabApiClient client,
        bool internalTier,
        IReadOnlyList<string> keys,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // A key named twice is removed once; the dictionary would otherwise throw on the repeat.
        var data = keys.Distinct(StringComparer.Ordinal).ToDictionary(k => k, _ => (string?)null, StringComparer.Ordinal);
        return await RunMutationAsync(client, internalTier, data, includeNullValues: true, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    internal static bool TryParseDataObject(
        string? json,
        out Dictionary<string, string>? result,
        out string? error)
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

            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                var dataKey = property.Name.Trim();
                if (string.IsNullOrWhiteSpace(dataKey))
                {
                    error = "Invalid --data: keys must not be blank.";
                    return false;
                }

                var element = property.Value;
                switch (element.ValueKind)
                {
                    case JsonValueKind.String:
                        dict[dataKey] = element.GetString()!;
                        break;
                    case JsonValueKind.Null or JsonValueKind.Undefined:
                        error = $"Invalid --data: the value for key '{dataKey}' is null. Title data values are strings — " +
                                "provide a value, or use 'title-data delete' to remove the key.";
                        return false;
                    default:
                        dict[dataKey] = element.GetRawText();
                        break;
                }
            }

            result = dict;
            return true;
        }
    }

    internal static bool TryExtractTitleDataValue(string responseJson, string key, out string? value)
    {
        value = null;

        using var doc = JsonDocument.Parse(responseJson);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("Data", out var dataObj) ||
            dataObj.ValueKind != JsonValueKind.Object ||
            !dataObj.TryGetProperty(key, out var valueElement))
        {
            return false;
        }

        value = valueElement.ValueKind == JsonValueKind.String
            ? valueElement.GetString()
            : valueElement.GetRawText();
        return true;
    }

    private static async Task<int> RunMutationAsync(
        PlayFabApiClient client,
        bool internalTier,
        IReadOnlyDictionary<string, string?> data,
        bool includeNullValues,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var applied = new List<string>();
        var compact = output.IsCompact;
        var (done, notDone) = includeNullValues ? ("Deleted", "Not deleted") : ("Saved", "Not saved");

        foreach (var pair in data)
        {
            var (apiPath, request) = BuildSetCall(internalTier, pair.Key, pair.Value);
            var jsonBody = JsonSerializer.Serialize(
                request,
                includeNullValues ? RequestOptionsIncludingNulls : RequestOptions);

            try
            {
                await client.CallApiAsync(apiPath, jsonBody, cancellationToken: cancellationToken);
                applied.Add(pair.Key);
            }
            catch (PlayFabApiException ex) when (ex.Outcome == PlayFabCallOutcome.Succeeded)
            {
                // The write took effect; only its response, which this command doesn't use, was unusable.
                applied.Add(pair.Key);
            }
            catch (Exception ex)
            {
                // Name the keys already applied on every failure.
                WriteMutationFailure(applied, pair.Key, ex, done, notDone, stderr);
                return 1;
            }
        }

        var summary = FormatMutationSummary(applied, failedKey: null, exception: null, compact, output.DataOnly);
        if (output.IsJson)
        {
            stdout.WriteLine(summary);
        }
        else
        {
            ResultWriter.Write(summary, output, stdout, stderr, envelope: false);
        }

        return 0;
    }

    /// <summary>What <c>set</c> and <c>delete</c> write, for their Help.</summary>
    private static string MutationOutput(string change) =>
        $"The keys {change}. Keys are sent one at a time; if one fails, stderr names the keys {change} before it, " +
        "the key that failed and why, and the keys after it aren't sent. --output json writes a JSON object " +
        $"whose applied lists the keys {change}; on failure it goes to stderr, with failed, unknown, or notSent " +
        "naming the key that failed.";

    /// <summary>The keys a change applied, read from its summary's <c>applied</c>.</summary>
    private static TerminalView MutationView(string change, Option<bool> internalOption) =>
        TerminalView.Outcome(context => StatusRow.Done(
            change,
            (context.Field("applied") is { } applied ? TerminalValues.Text(applied) : TerminalValues.Missing)
                .In(StyleNames.GridValueSubject),
            context.ParseResult?.GetValue(internalOption) == true ? "Internal title data" : "Title data"));

    /// <summary>
    /// A failed change: the keys it applied, then the key that failed and why. The keys after it
    /// weren't sent. For JSON output, it's the summary, naming the failed key in <c>failed</c>,
    /// <c>unknown</c>, or <c>notSent</c>.
    /// </summary>
    private static void WriteMutationFailure(
        IReadOnlyList<string> applied,
        string failedKey,
        Exception exception,
        string done,
        string notDone,
        TextWriter stderr)
    {
        if (ErrorWriter.TryWriteJson(
            stderr, compact => FormatMutationSummary(applied, failedKey, exception, compact, dataOnly: false)))
        {
            return;
        }

        List<StatusRow> rows = [];
        if (applied.Count > 0)
        {
            rows.Add(StatusRow.Done(done, Line.Join(applied.Select(key => (Line?)Line.Plain(key)))));
        }

        var apiException = exception as PlayFabApiException;
        rows.Add(apiException?.Outcome switch
        {
            PlayFabCallOutcome.Rejected => StatusRow.Failed(notDone, failedKey),
            PlayFabCallOutcome.NoResponse or PlayFabCallOutcome.Inconclusive => StatusRow.Warning("Unknown", failedKey, "might have changed"),
            _ => StatusRow.Failed("Not sent", failedKey),
        });
        ResultWriter.WriteTerminal(new StatusGrid(rows).ToRenderable(ResultWriter.Unicode(stderr)), stderr);

        if (apiException is not null && apiException.Outcome != PlayFabCallOutcome.NotSent)
        {
            ErrorWriter.Write(apiException, stderr);
        }
        else
        {
            ErrorWriter.WriteMessage(apiException?.FailureMessage ?? TerminalText.Message(exception.Message), stderr);
        }
    }

    /// <summary>The title's keys, a row each, with their values as text.</summary>
    internal static IEnumerable<StatusRow> KeyRows(JsonElement payload)
    {
        if (TerminalValues.Read(payload, nameof(GetTitleDataResult.Data)) is not { ValueKind: JsonValueKind.Object } data
            || !data.EnumerateObject().Any())
        {
            return [StatusRow.Field("Title data", Line.Styled("No keys found.", StyleNames.GridDetail))];
        }

        return [.. data.EnumerateObject().Select(key => StatusRow.Field(
            key.Name,
            key.Value.ValueKind == JsonValueKind.String ? Line.Plain(key.Value.GetString()) : Line.Plain(key.Value.GetRawText())))];
    }

    private static string FormatMutationSummary(
        IReadOnlyList<string> applied,
        string? failedKey,
        Exception? exception,
        bool compact,
        bool dataOnly)
    {
        object? failed = null;
        object? unknown = null;
        object? notSent = null;
        if (failedKey is not null && exception is not null)
        {
            // Anything but a PlayFabApiException was thrown before the request was sent.
            var apiException = exception as PlayFabApiException;
            switch (apiException?.Outcome)
            {
                case PlayFabCallOutcome.Rejected:
                    failed = new { key = failedKey, error = ParseErrorBody(apiException) };
                    break;
                case PlayFabCallOutcome.NoResponse or PlayFabCallOutcome.Inconclusive:
                    unknown = new
                    {
                        key = failedKey,
                        error = ParseErrorBody(apiException),
                        outcomeUnknown = apiException.OutcomeWarning,
                    };
                    break;
                default:
                    notSent = new { key = failedKey, error = apiException?.FailureMessage ?? exception.Message };
                    break;
            }
        }

        var json = JsonSerializer.Serialize(new { applied, failed, unknown, notSent }, SummaryOptions);
        return Program.FormatOutput(json, compact, dataOnly);
    }

    private static object ParseErrorBody(PlayFabApiException exception)
    {
        try
        {
            using var doc = JsonDocument.Parse(exception.RawBody);
            return doc.RootElement.Clone();
        }
        catch (Exception parseException) when (parseException is JsonException or ArgumentException)
        {
            return exception.FailureMessage;
        }
    }
}
