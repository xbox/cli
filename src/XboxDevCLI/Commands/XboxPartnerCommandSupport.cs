// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class XboxPartnerCommandSupport
{
    /// <summary>Exit code when a write was sent but its outcome is unknown.</summary>
    internal const int OutcomeUnknownExitCode = 3;

    /// <summary>
    /// Reads a string property from a gateway object, returning an empty string when it is
    /// absent, null, or not a string. A non-object entry is rejected outright.
    /// </summary>
    /// <remarks>
    /// Property names are matched exactly, because each name looked up here is a literal in this
    /// assembly, spelled as the gateway sends it, rather than user input. Matching loosely would
    /// absorb a gateway contract change silently instead of surfacing it. The
    /// <see cref="JsonValueKind"/> check is what keeps a missing or non-string value from
    /// throwing out of <see cref="JsonElement.GetString"/>.
    /// </remarks>
    public static string ReadString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "The response contained an entry that was not an object.");
        }

        return element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    /// <summary>The name of the option <see cref="CreateBaseUrlOption"/> creates.</summary>
    internal const string BaseUrlOptionName = "--base-url";

    public static Option<string?> CreateBaseUrlOption() =>
        new(BaseUrlOptionName)
        {
            Description = "Service base URL. Overrides XboxPartner:BaseUrl.",
        };

    /// <summary>The longest <c>Idempotency-Key</c> the service takes.</summary>
    internal const int MaxIdempotencyKeyLength = 50;

    /// <summary>
    /// The <c>--idempotency-key</c> option of a command that makes something, which repeats it safely.
    /// <paramref name="verb"/> names the command, such as <c>create</c>, and <paramref name="noun"/> what it makes.
    /// </summary>
    public static Option<string?> CreateIdempotencyKeyOption(string verb, string noun)
    {
        var option = new Option<string?>("--idempotency-key")
        {
            Description = $"Key that makes a repeated {verb} return the {noun} the first one made. Default: a new GUID.",
            HelpName = "key",
        };
        option.Validators.Add(result =>
        {
            // The service trims the key. Printable ASCII only: the HTTP stack would send a line break as it is,
            // and refuses a non-ASCII character only after the request has started, which reads as exit 3.
            if (result.Tokens.Count > 0
                && result.Tokens[0].Value.Trim() is var key
                && (key.Length is 0 or > MaxIdempotencyKeyLength || !key.All(character => character is >= ' ' and <= '~')))
            {
                result.AddError($"--idempotency-key must be 1 to {MaxIdempotencyKeyLength} printable ASCII characters, such as a GUID.");
            }
        });
        return option;
    }

    /// <summary>
    /// The value given for the command's <c>--base-url</c>, or <c>null</c> when it has none or
    /// wasn't given one. Configuration loading layers it over <c>XboxPartner:BaseUrl</c>, so the
    /// endpoint warning covers it.
    /// </summary>
    internal static string? GetBaseUrlOptionValue(ParseResult parseResult) =>
        parseResult.CommandResult.Command.Options.FirstOrDefault(option => option.Name == BaseUrlOptionName)
            is { } baseUrlOption
            ? parseResult.GetResult(baseUrlOption)?.Tokens.FirstOrDefault()?.Value
            : null;

    /// <summary>
    /// Resolves the service base URL from <c>--base-url</c>, then <c>XboxPartner:BaseUrl</c>
    /// configuration.
    /// </summary>
    /// <remarks>
    /// There is no code fallback: the built-in settings are the single source of the service URL,
    /// and the source tree carries no other hostname for it. A missing or blank key is reported
    /// as an actionable error rather than silently falling back to a compiled-in host.
    /// <see cref="XboxPartnerClient.BuildRequestUri"/> still rejects a non-HTTPS URL, since the
    /// request carries a Microsoft Entra access token. A changed URL is warned about when the
    /// command is prepared, if it declares <see cref="ServiceEndpoints.XboxPartner"/>.
    /// </remarks>
    public static string ResolveBaseUrl(
        ParseResult parseResult,
        Option<string?> baseUrlOption,
        IConfiguration configuration)
    {
        var baseUrl = parseResult.GetValue(baseUrlOption)
            ?? configuration["XboxPartner:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new InvalidOperationException(
                "No service URL. Set the XBOX_XBOXPARTNER__BASEURL environment variable or pass --base-url.");
        }

        _ = XboxPartnerClient.BuildRequestUri(baseUrl, string.Empty);
        var effectiveBaseUrl = baseUrl.TrimEnd('/');
        return effectiveBaseUrl;
    }

    public static string ResolveBaseUrl(IConfiguration configuration)
    {
        string? baseUrl = configuration["XboxPartner:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new InvalidOperationException(
                "No service URL. Set the XBOX_XBOXPARTNER__BASEURL environment variable.");
        }

        _ = XboxPartnerClient.BuildRequestUri(baseUrl, string.Empty);
        string effectiveBaseUrl = baseUrl.TrimEnd('/');
        return effectiveBaseUrl;
    }

    public static Option<string?> CreateSellerIdOption()
    {
        var option = new Option<string?>("--seller-id")
        {
            Description = "Partner Center seller ID.",
            HelpName = "id",
        }.AsContextValue(ContextEndpoint.XboxPartner);
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count == 0)
            {
                return;
            }

            // Printable ASCII only, as the request header requires: commands also print the seller ID, so a
            // control character would reach the terminal.
            string sellerId = result.Tokens[0].Value.Trim();
            if (sellerId.Length == 0)
            {
                result.AddError("--seller-id must contain at least one non-whitespace character.");
            }
            else if (!sellerId.All(character => character is >= ' ' and <= '~'))
            {
                result.AddError("--seller-id must contain only printable ASCII characters.");
            }
        });
        return option;
    }

    /// <summary>
    /// The <c>--title-id</c> option: an XBOX title ID, and a context value wherever
    /// <paramref name="applies"/> holds, such as without <c>--scid</c>. Every command makes it here,
    /// so a saved title passes or fails the same check for all of them.
    /// </summary>
    public static Option<string?> CreateTitleIdOption(
        string description,
        Func<ParseResult, bool> applies,
        bool announcedByCommand = false)
    {
        var option = new Option<string?>("--title-id") { Description = description }
            .AsContextValue(ContextEndpoint.XboxPartner, applies, announcedByCommand);
        option.Validators.Add(result =>
        {
            // XBOX title IDs run from 00000001 through 7FFFFFFF.
            if (result.Tokens.Count > 0
                && !(XboxTitleId.TryNormalize(result.Tokens[0].Value, out var normalized)
                    && XboxPartnerClient.IsSupportedConfigurationTitle(normalized)))
            {
                result.AddError(
                    "--title-id must be a hexadecimal XBOX title ID from 00000001 through 7FFFFFFF, with an optional "
                    + "0x prefix.");
            }
        });
        return option;
    }

    /// <summary>
    /// The seller the command acts on. It resolves nothing: <see cref="ContextResolver"/> has
    /// already filled in <c>--seller-id</c> from <c>XBOX_SELLER_ID</c> or saved context, before the
    /// command ran. Without one, this fails saying how to supply it.
    /// </summary>
    public static async Task<string> GetSellerIdAsync(ParseResult parseResult, Option<string?> sellerIdOption)
    {
        if (NormalizeSellerId(parseResult.GetValue(sellerIdOption)) is { } sellerId)
        {
            return sellerId;
        }

        TelemetryRecorder.RecordError(TelemetryErrorTypes.Context);
        throw new InvalidOperationException(
            await ContextResolver.GetMissingMessageAsync(parseResult, sellerIdOption));
    }

    private static string? NormalizeSellerId(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static void WriteSellerOutput(string json, ParseResult parseResult) =>
        WriteOutput(json, parseResult, XboxPartnerTableFormatter.FormatSellers, "seller", validateView: ValidateSellers);

    public static void WriteGameOutput(
        string json,
        ParseResult parseResult,
        TimeSpan elapsed,
        Option<bool> detailsOption)
    {
        if (parseResult.GetValue(detailsOption))
        {
            XboxPartnerGameDetailsFormatter.Write(json, Console.Out);
            return;
        }

        if (OutputOptions.From(parseResult).IsTable)
        {
            var table = XboxPartnerTableFormatter.FormatGamesWithCount(json);
            Console.WriteLine(table.Text);
            WriteResultCount(table.ResultCount, elapsed);
            return;
        }

        WriteJsonOutput(json, parseResult, "game", ValidateGames);
    }

    private static void WriteResultCount(int resultCount, TimeSpan elapsed) =>
        Console.Error.WriteLine(
            FormattableString.Invariant(
                $"{resultCount} {(resultCount == 1 ? "result" : "results")} found in {elapsed.TotalSeconds:F3}s"));

    /// <summary>
    /// Writes a Partner Center response in the format asked for: the table
    /// <paramref name="tableFormatter"/> makes for <c>--output table</c>, and otherwise the
    /// response as JSON or as the command's terminal view, once it's checked to be what
    /// <paramref name="validateRoot"/> expects.
    /// </summary>
    private static void WriteOutput(
        string json,
        ParseResult parseResult,
        Func<string, string> tableFormatter,
        string resource,
        Action<JsonElement>? validateRoot = null,
        Action<JsonElement>? validateView = null)
    {
        if (OutputOptions.From(parseResult).IsTable)
        {
            Console.WriteLine(tableFormatter(json));
            return;
        }

        WriteJsonOutput(json, parseResult, resource, validateRoot, validateView);
    }

    // validateView checks what only the terminal view reads, so JSON is written as before.
    private static void WriteJsonOutput(
        string json,
        ParseResult parseResult,
        string resource,
        Action<JsonElement>? validateRoot,
        Action<JsonElement>? validateView = null)
    {
        var output = OutputOptions.From(parseResult);
        var compact = output.IsCompact;

        // Program.FormatOutput returns unparseable input unchanged, so an HTML or truncated
        // 2xx body would otherwise reach stdout with a success exit code.
        try
        {
            using var document = JsonDocument.Parse(json);
            validateRoot?.Invoke(document.RootElement);
            if (!output.IsJson)
            {
                validateView?.Invoke(document.RootElement);
            }
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException(
                $"The {resource} response was not valid JSON.",
                exception);
        }

        if (output.IsJson)
        {
            Console.WriteLine(Program.FormatOutput(json, compact, dataOnly: false));
            return;
        }

        ResultWriter.Write(json, output, Console.Out, Console.Error, envelope: false);
    }

    private static void ValidateSellers(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("sellers", out var sellers)
            || sellers.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The seller response must contain a sellers array.");
        }
    }

    internal static JsonDocument ParseGameResponse(string response)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException(
                "The game response was not valid JSON.",
                exception);
        }

        try
        {
            ValidateGames(document.RootElement);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static void ValidateGames(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("games", out var games)
            || games.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(
                "The game response must contain a games array.");
        }

        foreach (var game in games.EnumerateArray())
        {
            _ = ReadString(game, "productId");
            XboxPartnerTableFormatter.ValidateTitleId(game);
        }
    }

    /// <summary>
    /// The rows that say the signed-in account doesn't belong to a seller, and where to start:
    /// <c>✗ Seller   Your account doesn't belong to a Partner Center seller.</c>, with the
    /// onboarding link under it. Both are values rather than details, so the rows that follow,
    /// such as the HTTP status, don't push them to the edge of the terminal.
    /// </summary>
    /// <param name="failed">
    /// Whether the command failed. A command that succeeded, such as an empty seller list, writes
    /// the first row as a warning.
    /// </param>
    internal static IEnumerable<StatusRow> NoSellerRows(bool failed = true) =>
    [
        failed
            ? StatusRow.Failed("Seller", Line.Styled(XboxPartnerErrorGuidance.NoSellerMessage, StyleNames.ErrorMessage))
            : StatusRow.Warning("Seller", Line.Plain(XboxPartnerErrorGuidance.NoSellerMessage)),
        .. XboxPartnerErrorGuidance.NoSellerHints.Select(hint => StatusRow.Field(string.Empty, Line.Plain(hint))),
    ];

    /// <summary>Writes a gateway failure to stderr, and its response body with --verbose.</summary>
    /// <param name="exception">The gateway's refusal.</param>
    /// <param name="parseResult">The command's parse result, for --verbose and --output.</param>
    /// <param name="diagnosis">
    /// A command's own explanation of the failure, written with the HTTP status in place of the
    /// general guidance and the service's detail. Null keeps the general guidance.
    /// </param>
    /// <param name="correlationId">
    /// The request's correlation ID to write with the failure, or null to leave it out, such as
    /// when the caller has written it already.
    /// </param>
    /// <param name="showDetail">
    /// Whether to write the service's detail under <paramref name="diagnosis"/> too, for a failure
    /// whose detail says what to fix.
    /// </param>
    /// <remarks>
    /// The failure is a row naming it, with a row for each detail, whatever the output format. A
    /// refusal because the account doesn't belong to a seller is written as
    /// <see cref="NoSellerRows"/> in place of <paramref name="diagnosis"/>.
    /// </remarks>
    public static void WriteGatewayError(
        XboxPartnerApiException exception,
        ParseResult parseResult,
        string? diagnosis = null,
        string? correlationId = null,
        bool showDetail = false)
    {
        TelemetryRecorder.RecordError(exception);
        var isAutomation = Program.GetInvocation(parseResult).IsAutomationSelected;
        var verbose = parseResult.GetValue(Program.VerboseOption) && !string.IsNullOrWhiteSpace(exception.ResponseBody);
        var noSeller = XboxPartnerErrorGuidance.IsNoSeller(exception);

        List<StatusRow> rows = [];
        if (diagnosis is null || noSeller)
        {
            var parts = XboxPartnerErrorGuidance.DescribeParts(exception, isAutomation);
            rows.AddRange(noSeller ? NoSellerRows() : ErrorWriter.MessageRows(parts.Diagnosis));
            rows.Add(StatusRow.Field("Status", parts.Status));
            if (parts.BodyReadFailure is { } bodyReadFailure)
            {
                rows.Add(StatusRow.Field("Response", bodyReadFailure));
            }

            if (parts.Detail is { } detail)
            {
                rows.Add(StatusRow.Field("Detail", detail));
            }
        }
        else
        {
            rows.AddRange(ErrorWriter.MessageRows(diagnosis));
            rows.Add(StatusRow.Field("Status", $"HTTP {(int)exception.StatusCode}"));
            if (showDetail && XboxPartnerErrorGuidance.DescribeParts(exception, isAutomation).Detail is { } detail)
            {
                rows.Add(StatusRow.Field("Detail", detail));
            }
        }

        rows.AddRange(CorrelationRow(correlationId));
        if (verbose)
        {
            rows.AddRange(TextRows("Response", FormatIfJson(exception.ResponseBody)));
        }

        ErrorWriter.WriteRows(rows, Console.Error);
    }

    /// <summary>
    /// Writes a local or transport failure to stderr as a row naming it, with the correlation ID of
    /// the request it failed under it, from the failure or <paramref name="sentCorrelationId"/>.
    /// </summary>
    public static int WriteLocalError(Exception exception, string? sentCorrelationId = null)
    {
        TelemetryRecorder.RecordError(exception);
        WriteError(exception.Message, CorrelationIdOf(exception, sentCorrelationId));
        return 1;
    }

    /// <summary>Writes <paramref name="value"/>, a request's correlation ID, to stderr as a row.</summary>
    public static void WriteCorrelationRow(string? value, TextWriter? stderr = null)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            ErrorWriter.WriteRows([StatusRow.Info("Correlation ID", value)], stderr ?? Console.Error);
        }
    }

    /// <summary>
    /// Writes a failure's <paramref name="message"/> to stderr as a row naming the failure, with the
    /// request's <paramref name="correlationId"/> under it.
    /// </summary>
    public static void WriteError(string message, string? correlationId = null, TextWriter? stderr = null)
    {
        ErrorWriter.WriteRows([.. ErrorWriter.MessageRows(message), .. CorrelationRow(correlationId)], stderr ?? Console.Error);
    }

    /// <summary>
    /// Writes a refusal <see cref="XboxPartnerCommandErrorFormatter"/> described, <paramref name="formatted"/>,
    /// to <paramref name="stderr"/>: as its JSON error for JSON output (<see cref="ProblemJson"/>), and
    /// otherwise as rows (<see cref="ProblemRows"/>).
    /// </summary>
    public static void WriteProblem(string formatted, TextWriter stderr)
    {
        if (!ErrorWriter.TryWriteJson(stderr, compact => ProblemJson(formatted, compact)))
        {
            ErrorWriter.WriteRows(ProblemRows(formatted), stderr);
        }
    }

    /// <summary>
    /// A refusal <see cref="XboxPartnerCommandErrorFormatter"/> described as a JSON error, with
    /// <c>status</c>, <c>title</c>, <c>detail</c>, and, when known, <c>code</c>, <c>hint</c>, <c>correlationId</c>,
    /// <c>errors</c>, <c>retryAfterSeconds</c>, and <c>validation</c>. <c>null</c> when it was described
    /// as text, such as a body that couldn't be read.
    /// </summary>
    internal static string? ProblemJson(string formatted, bool compact)
    {
        try
        {
            using var document = JsonDocument.Parse(formatted);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? PlayFabApiClient.FormatJson(formatted, compact)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The rows of a refusal <see cref="XboxPartnerCommandErrorFormatter"/> described: its title, then its
    /// detail, HTTP status, code, rejected fields, failed checks, wait before retrying, and correlation ID.
    /// Text that isn't a JSON object, such as a body that couldn't be read, is its message.
    /// </summary>
    internal static IEnumerable<StatusRow> ProblemRows(string formatted)
    {
        JsonElement problem;
        try
        {
            using var document = JsonDocument.Parse(formatted);
            problem = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return ErrorWriter.MessageRows(formatted);
        }

        if (problem.ValueKind != JsonValueKind.Object)
        {
            return ErrorWriter.MessageRows(formatted);
        }

        string? Text(string name) =>
            problem.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        string? Number(string name) =>
            problem.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;

        List<StatusRow> rows = Text("hint") is not null
            ? [.. NoSellerRows()]
            : [.. ErrorWriter.MessageRows(Text("title") ?? "Request failed")];
        if (Text("detail") is { } detail)
        {
            rows.Add(StatusRow.Field("Detail", detail));
        }

        if (Number("status") is { } status)
        {
            rows.Add(StatusRow.Field("Status", $"HTTP {status}"));
        }

        if (Text("code") is { } code)
        {
            rows.Add(StatusRow.Field("Code", code));
        }

        if (problem.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
        {
            rows.AddRange(errors.EnumerateObject()
                .SelectMany(field => field.Value.EnumerateArray().Select(message => (field.Name, Message: message.ToString())))
                .Select(error => StatusRow.Field(
                    "Field", error.Name.Length == 0 ? error.Message : $"{error.Name}: {error.Message}")));
        }

        if (problem.TryGetProperty("validation", out var validation) && validation.ValueKind == JsonValueKind.Array)
        {
            rows.AddRange(XboxLiveValidationMessages.Read(validation)
                .Select(message => StatusRow.Field("Check", XboxLiveValidationMessages.Format(message))));
        }

        if (Number("retryAfterSeconds") is { } seconds)
        {
            rows.Add(StatusRow.Field("Retry after", $"{seconds} {(seconds == "1" ? "second" : "seconds")}"));
        }

        rows.AddRange(CorrelationRow(Text("correlationId")));
        return rows;
    }

    internal static string? CorrelationIdOf(Exception exception, string? sentCorrelationId = null) =>
        XboxPartnerClient.TransportCorrelationId(exception) ?? Traceable(exception, sentCorrelationId);

    // The row a failure's correlation ID goes in, when it has one.
    internal static StatusRow[] CorrelationRow(string? correlationId) =>
        string.IsNullOrWhiteSpace(correlationId) ? [] : [StatusRow.Field("Correlation ID", correlationId)];

    // Text of several lines, such as a response body, labeled on its first line.
    private static IEnumerable<StatusRow> TextRows(string label, string text) =>
        TerminalText.MultiLine(text).ReplaceLineEndings("\n").Split('\n')
            .Select((line, index) => StatusRow.Field(index == 0 ? label : string.Empty, line));

    // A request that failed name resolution or TLS never reached the service, so its ID can't be traced.
    private static string? Traceable(Exception exception, string? sentCorrelationId) =>
        XboxPartnerClient.NeverReachedService(exception) ? null : sentCorrelationId;

    /// <summary>
    /// Whether <paramref name="exception"/> is an expected gateway, authentication, or local
    /// failure that <see cref="WriteRequestError"/> reports, rather than a bug to let surface.
    /// </summary>
    public static bool IsRequestError(Exception exception) =>
        exception is XboxPartnerApiException or XboxPartnerResponseException
            or OperationCanceledException or MsalException or HttpRequestException
            or InvalidOperationException or InvalidDataException or IOException or ArgumentException
            or JsonException or UnauthorizedAccessException;

    /// <summary>
    /// Whether <paramref name="exception"/> is the caller's own cancellation, such as Ctrl+C,
    /// rather than a timeout. Commands let it propagate so every command stops the same way.
    /// </summary>
    public static bool IsCallerCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

    /// <summary>
    /// Whether to write the row naming the job a change started as soon as it's accepted: with
    /// <c>--no-wait</c> or <c>--verbose</c>, or when stderr can't redraw a spinner, such as in CI or
    /// with <c>TERM=dumb</c>, so a run stopped while waiting still leaves it. Otherwise the caller
    /// holds the row while the wait shows its progress, and writes it if waiting ends without the
    /// result of a change that succeeded.
    /// </summary>
    public static bool ShowsJob(ParseResult? result, bool noWait = false, TextWriter? stderr = null) =>
        noWait
        || result?.GetValue(Program.VerboseOption) == true
        || !TerminalStream.For(stderr ?? Console.Error).Capabilities.Live;

    /// <summary>
    /// Whether a failure after the request was sent leaves the outcome unknown. Only a client error
    /// (4xx other than 408) from the gateway is a definite rejection; transport failures, timeouts,
    /// cancellation, unreadable responses, unfollowed redirects, and server errors are all uncertain.
    /// Failures before sending, such as a missing sign-in, are never uncertain and are not passed here.
    /// </summary>
    public static bool IsUncertainSubmission(Exception exception) =>
        exception is not XboxPartnerApiException api
            || (int)api.StatusCode is < 400 or >= 500
            || api.StatusCode == HttpStatusCode.RequestTimeout;

    /// <summary>
    /// Writes what interrupted a write whose outcome is unknown, as rows: the gateway's refusal,
    /// "Request timed out.", or the failure's message. The caller's own cancellation writes only the
    /// correlation ID the request was sent with, <paramref name="sentCorrelationId"/>.
    /// </summary>
    public static void WriteUncertainCause(
        Exception exception, TextWriter stderr, CancellationToken cancellationToken, string? sentCorrelationId = null)
    {
        switch (exception)
        {
            case XboxPartnerApiException api:
                WriteProblem(XboxPartnerCommandErrorFormatter.Format(api, compact: true), stderr);
                break;
            case XboxPartnerResponseException response:
                WriteError(
                    response.InnerException is OperationCanceledException
                        ? "Request timed out."
                        : $"Request failed: {TerminalText.SingleLine(response.Message)}",
                    response.CorrelationId,
                    stderr);
                break;
            case OperationCanceledException when cancellationToken.IsCancellationRequested:
                WriteCorrelationRow(sentCorrelationId, stderr);
                break;
            case OperationCanceledException:
                WriteError("Request timed out.", CorrelationIdOf(exception, sentCorrelationId), stderr);
                break;
            default:
                WriteError(
                    $"Request failed: {TerminalText.SingleLine(exception.Message)}",
                    CorrelationIdOf(exception, sentCorrelationId),
                    stderr);
                break;
        }
    }

    /// <summary>
    /// The target options for a follow-up XBOX services configuration command: the seller and SCID the
    /// service resolved when known, otherwise the <c>--scid</c> or <c>--title-id</c> and <c>--seller-id</c>
    /// the command was given.
    /// </summary>
    public static string FormatConfigurationTarget(
        XboxLiveResolvedConfigurationTarget? resolved, Guid? scid, string? titleId, long? sellerId)
    {
        long? seller = resolved?.SellerId ?? sellerId;
        string target = resolved is not null ? $"--scid {resolved.Scid:D}"
            : scid is { } id ? $"--scid {id:D}"
            : $"--title-id {ShellQuoting.Quote(titleId ?? "")}";
        return seller is { } s
            ? $"{target} --seller-id {s.ToString(CultureInfo.InvariantCulture)}"
            : target;
    }

    /// <summary>
    /// Writes a request failure to stderr. <paramref name="sentCorrelationId"/> is the correlation
    /// ID the request was sent with, written when the failure carries none from a response, so a
    /// request that got no response can still be traced.
    /// </summary>
    public static void WriteRequestError(
        Exception exception, ParseResult result, CancellationToken cancellationToken,
        string? sentCorrelationId = null)
    {
        static string? Either(string? reported, string? sent) =>
            string.IsNullOrWhiteSpace(reported) ? sent : reported;

        switch (exception)
        {
            case XboxPartnerApiException api:
                WriteGatewayError(api, result, correlationId: Either(api.CorrelationId, sentCorrelationId));
                break;
            case XboxPartnerResponseException response:
                TelemetryRecorder.RecordError(response);
                var body = TerminalText.MultiLine(Program.FormatOutput(
                    response.RawResponse,
                    OutputOptions.From(result).IsCompact,
                    dataOnly: false));
                ErrorWriter.WriteRows(
                    [
                        .. ErrorWriter.MessageRows($"Request failed: {TerminalText.SingleLine(response.Message)}"),
                        .. CorrelationRow(Either(response.CorrelationId, sentCorrelationId)),
                        .. TextRows("Response", body),
                    ],
                    Console.Error);

                break;
            // Stopping a request nobody needs to trace isn't an error to report.
            case OperationCanceledException when cancellationToken.IsCancellationRequested && sentCorrelationId is null:
                break;
            case OperationCanceledException:
                TelemetryRecorder.RecordError(cancellationToken.IsCancellationRequested
                    ? TelemetryErrorTypes.Cancelled : TelemetryErrorTypes.Transport);
                var message = cancellationToken.IsCancellationRequested ? "Request canceled." : "Request timed out.";
                ErrorWriter.WriteRows(
                    [.. ErrorWriter.MessageRows(message), .. CorrelationRow(CorrelationIdOf(exception, sentCorrelationId))],
                    Console.Error);

                break;
            default:
                WriteLocalError(exception, sentCorrelationId);
                break;
        }
    }

    /// <summary>
    /// Removes control characters from server-supplied text, such as a job ID or correlation ID,
    /// before it is written to the terminal, so the gateway cannot inject escape sequences or
    /// forge additional output lines.
    /// </summary>
    public static string ForTerminal(string? value) => TerminalText.SingleLine(value);

    /// <summary>
    /// Builds a copy-pasteable follow-up command that keeps the caller's identity, profile, and
    /// seller, and their <c>--base-url</c> when they gave one.
    /// </summary>
    public static string BuildRecoveryCommand(ParseResult result, string command, string sellerId)
    {
        var arguments = new List<string> { command };
        arguments.Add($"--seller-id {ShellQuoting.Quote(sellerId)}");
        if (GetBaseUrlOptionValue(result) is { } baseUrl)
        {
            arguments.Add($"--base-url {ShellQuoting.Quote(baseUrl)}");
        }

        return RecoveryCommandArguments.Build(result, arguments);
    }

    public static T DeserializeResponse<T>(string response, string resource, string? serviceName = null)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(
                    response,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new JsonException("The response was null.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The {(serviceName is null ? resource : $"{serviceName} {resource}")} response was not valid JSON.",
                exception);
        }
    }

    /// <summary>
    /// The shape of a seller <em>list</em> response, declared so table support is discoverable
    /// from metadata like every other command's.
    /// </summary>
    public static TableView SellerTableView { get; } = new(
        "sellers",
        [
            new CommandLine.TableColumn("SELLER ID", "sellerId", 24),
            new CommandLine.TableColumn("NAME", "name", 60),
        ]);

    /// <summary>The sellers of <c>seller list</c>, a row each.</summary>
    public static TerminalView SellerTerminalView { get; } = TerminalView.Collection(
        "sellers",
        "seller",
        TerminalColumn.Of("NAME", "name", 48),
        TerminalColumn.Of("SELLER ID", "sellerId", 24));

    /// <summary>The games of <c>game list</c> and <c>game get</c>, a row each.</summary>
    public static TerminalView GameTerminalView { get; } = TerminalView.Collection(
        "games",
        "game",
        TerminalColumn.Of("NAME", "name", 40),
        TerminalColumn.Of("TITLE ID", "xboxTitleId", 10),
        TerminalColumn.Of("STORE ID", "storeId", 14));

    /// <summary>The bounded table view for grouped game associations.</summary>
    public static TableView GameTableView { get; } = new(
        "games",
        [
            new CommandLine.TableColumn("TITLE ID", "xboxTitleId", 10),
            new CommandLine.TableColumn("STORE IDS", "storeId", 32),
            new CommandLine.TableColumn("PRODUCT NAME", "name", 40),
            new CommandLine.TableColumn("MSA APP ID", "msaAppId", 20),
            new CommandLine.TableColumn("PACKAGE FAMILY NAME", "packageFamilyName", 56),
        ]);

    /// <summary>The view for <c>sandbox list</c>, read from the CLI's <c>sandboxes</c> wrapper.</summary>
    public static TableView SandboxTableView { get; } = new(
        "sandboxes",
        [
            new CommandLine.TableColumn(
                "SANDBOX",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerSandboxSummary.SandboxId)),
                64),
            new CommandLine.TableColumn(
                "TYPE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerSandboxSummary.Type)),
                10),
            new CommandLine.TableColumn(
                "GLOBAL",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerSandboxSummary.Global)),
                6),
        ]);

    /// <summary>The one-row view for <c>sandbox get</c>.</summary>
    public static TableView SandboxRecordTableView { get; } = TableView.Record(
        [
            new CommandLine.TableColumn(
                "SANDBOX ID",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerSandbox.SandboxId)),
                24),
            new CommandLine.TableColumn(
                "TYPE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerSandbox.Type)),
                10),
            new CommandLine.TableColumn(
                "SELLER ID",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerSandbox.SellerId)),
                24),
        ]);

    /// <summary>The view for <c>audience list</c>.</summary>
    public static TableView AudienceTableView { get; } = new("audiences", CreateAudienceColumns());

    /// <summary>
    /// The view for <c>audience get</c>, <c>create</c>, and <c>update</c>: a row per member returned,
    /// each with the audience's fields and the number of members returned. An audience with no
    /// members has one row.
    /// </summary>
    public static TableView AudienceDetailTableView { get; } = TableView.Record(
        [
            .. CreateAudienceColumns(),
            new CommandLine.TableColumn(
                "MEMBERS",
                AudienceMembers,
                7,
                Transform: members => members.ValueKind == JsonValueKind.Array
                    ? members.GetArrayLength().ToString(CultureInfo.InvariantCulture)
                    : "-")
            {
                ReadsWholeList = true,
            },
            // 254 is the longest email address, so a member is shown whole.
            new CommandLine.TableColumn("MEMBER", AudienceMembers, 254),
        ]) with { Expand = AudienceMembers };

    private static string AudienceMembers => JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerAudience.Members));

    private static IReadOnlyList<CommandLine.TableColumn> CreateAudienceColumns() =>
        [
            new CommandLine.TableColumn(
                "ID",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerAudience.Id)),
                36),
            new CommandLine.TableColumn(
                "NAME",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerAudience.Name)),
                40),
            new CommandLine.TableColumn(
                "TITLE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxPartnerAudience.PlayerTitle)),
                30),
        ];

    /// <summary><c>config list</c>: one row per configuration set.</summary>
    public static TableView ConfigurationTableView { get; } = new(
        "configurations",
        [
            new CommandLine.TableColumn(
                "SCOPE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveConfigurationSetStatus.Scope)),
                7),
            new CommandLine.TableColumn(
                "SANDBOX",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveConfigurationSetStatus.Sandbox)),
                24),
            new CommandLine.TableColumn(
                "CHANGES",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveConfigurationSetStatus.HasChanges)),
                7),
            new CommandLine.TableColumn(
                "DRAFT",
                FieldPath(nameof(XboxLiveConfigurationSetStatus.Draft), nameof(XboxLiveConfigurationVersion.Version)),
                12),
            new CommandLine.TableColumn(
                "PUBLISHED",
                FieldPath(nameof(XboxLiveConfigurationSetStatus.Published), nameof(XboxLiveConfigurationVersion.Version)),
                12),
            new CommandLine.TableColumn(
                "PUBLISHED AT",
                FieldPath(nameof(XboxLiveConfigurationSetStatus.Published), nameof(XboxLiveConfigurationVersion.Time)),
                22),
            new CommandLine.TableColumn(
                "LAST PUBLISH",
                FieldPath(nameof(XboxLiveConfigurationSetStatus.LastPublish), nameof(XboxLiveLastPublish.Status)),
                12),
        ]);

    /// <summary>
    /// <c>config status</c>: one row per change in a document's <c>changes</c>, or one row for a
    /// document without any. <c>XboxPartnerTableFormatter.FormatConfigurationStatus</c> passes it
    /// only the documents that differ.
    /// </summary>
    public static TableView ConfigurationStatusTableView { get; } = new(
        JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveConfigurationStatus.Documents)),
        [
            new CommandLine.TableColumn(
                "SCOPE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveDocumentStatus.Scope)),
                7),
            new CommandLine.TableColumn(
                "FEATURE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveDocumentStatus.Feature)),
                32),
            new CommandLine.TableColumn(
                "STATE",
                JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveDocumentStatus.State)),
                12,
                Transform: state => state.GetString() switch
                {
                    XboxLiveDocumentStates.DraftOnly => "added",
                    XboxLiveDocumentStates.PublishedOnly => "not in draft",
                    var other => other ?? "-",
                }),
            new CommandLine.TableColumn(
                "CHANGE",
                FieldPath(nameof(XboxLiveDocumentStatus.Changes), nameof(XboxLiveDocumentChange.Description)),
                60),
            new CommandLine.TableColumn(
                "SAVED BY",
                FieldPath(nameof(XboxLiveDocumentStatus.Changes), nameof(XboxLiveDocumentChange.Author), nameof(XboxLiveAuthor.Name)),
                24),
        ])
    {
        Expand = JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveDocumentStatus.Changes)),
    };

    private static string FieldPath(params string[] names) =>
        string.Join('.', names.Select(JsonNamingPolicy.CamelCase.ConvertName));

    /// <summary>
    /// A shared view for schema discovery, downloads, and saved-file summaries.
    /// Columns that do not apply to the selected mode are left blank.
    /// </summary>
    public static TableView SchemaTableView { get; } = new(
        "schemas",
        [
            new CommandLine.TableColumn("TYPE", "type", 24),
            new CommandLine.TableColumn("VERSION", "version", 9),
            new CommandLine.TableColumn("NAMESPACE", "namespace", 36),
            new CommandLine.TableColumn("PATH", "path", 60),
            new CommandLine.TableColumn("BYTES", "bytes", 12),
        ]);

    /// <summary>The one-row view of <c>schema get</c>: one schema version.</summary>
    public static TableView SchemaVersionTableView { get; } = TableView.Record(
        [
            new CommandLine.TableColumn("TYPE", "type", 24),
            new CommandLine.TableColumn("VERSION", "version", 9),
            new CommandLine.TableColumn("NAMESPACE", "namespace", 60),
        ]);

    /// <summary>The one-row summary produced after extracting a document archive.</summary>
    public static TableView DocumentDownloadTableView { get; } = TableView.Record(
        [
            new CommandLine.TableColumn("SCOPE", "scope", 10),
            new CommandLine.TableColumn("SANDBOX", "sandbox", 24),
            new CommandLine.TableColumn("VIEW", "view", 12),
            new CommandLine.TableColumn("VERSION", "version", 12),
            new CommandLine.TableColumn("FILES", "files", 8),
            new CommandLine.TableColumn("DESTINATION", "destination", 60),
        ]);

    public static TableView DocumentCommitTableView { get; } = TableView.Record(
        [
            new CommandLine.TableColumn("SCOPE", "scope", 10),
            new CommandLine.TableColumn("SANDBOX", "sandbox", 24),
            new CommandLine.TableColumn("VALIDATE ONLY", "validateOnly", 13),
            new CommandLine.TableColumn("CAN COMMIT", "canCommit", 10),
            new CommandLine.TableColumn("COMMITTED", "committed", 10),
            new CommandLine.TableColumn("FILES", "files", 8),
            new CommandLine.TableColumn("ETAG FILE", "etagFile", 60),
        ]);

    public static TableView PublishTableView { get; } = TableView.Record(
        [
            new CommandLine.TableColumn("STATUS", "status", 16),
            new CommandLine.TableColumn("SOURCE", "source", 24),
            new CommandLine.TableColumn("DESTINATION", "destination", 24),
            new CommandLine.TableColumn("VALIDATE ONLY", "validateOnly", 13),
            new CommandLine.TableColumn("SOURCE VERSION", "sourceVersion", 14),
        ]);

    /// <summary>
    /// A table column paired with the cell it shows. Views and rows are both derived from one
    /// list of these, so reordering or adding a column cannot put a value under the wrong header.
    /// </summary>
    internal sealed record TableField<T>(CommandLine.TableColumn Column, Func<T, string> Cell);

    /// <summary>The <c>test-account batch list</c> columns, newest batch first.</summary>
    internal static IReadOnlyList<TableField<TestAccountBatch>> TestAccountBatchFields { get; } =
    [
        new(
            new("BATCH ID", Camel(nameof(TestAccountBatch.Id)), 20),
            batch => batch.Id.ToString(CultureInfo.InvariantCulture)),
        new(
            new("EMAIL TEMPLATE", Camel(nameof(TestAccountBatch.EmailTemplate)), 40),
            batch => TestAccountText(batch.EmailTemplate)),
        new(
            new("SIZE", Camel(nameof(TestAccountBatch.BatchSize)), 6),
            batch => batch.BatchSize.ToString(CultureInfo.InvariantCulture)),
        new(
            new("STATE", Camel(nameof(TestAccountBatch.IsComplete)), 8),
            batch => TestAccountState(batch.IsComplete)),
        new(
            new("CREATED BY", Camel(nameof(TestAccountBatch.CreatedBy)), 20),
            batch => batch.CreatedBy.ToString(CultureInfo.InvariantCulture)),
        new(
            new("CREATED (UTC)", Camel(nameof(TestAccountBatch.CreationDate)), 16),
            batch => TestAccountDate(batch.CreationDate)),
        new(
            new("EXPIRES (UTC)", Camel(nameof(TestAccountBatch.AccessExpirationDate)), 16),
            batch => TestAccountDate(batch.AccessExpirationDate)),
    ];

    /// <summary>Appended to the batch list table by <c>--include-sandboxes</c>.</summary>
    /// <remarks>
    /// Deliberately left out of <see cref="TestAccountBatchesView"/>: the view is what metadata
    /// and help advertise, and this column only exists when the option is set. It reads a list,
    /// which the column rules otherwise forbid; that is safe here because its cell joins the list
    /// into one string rather than letting the renderer print raw JSON.
    /// </remarks>
    internal static TableField<TestAccountBatch> TestAccountSandboxesField { get; } = new(
        new("SANDBOXES", Camel(nameof(TestAccountBatch.SandboxAccess)), 60),
        batch => TestAccountList(batch.SandboxAccess));

    public static TableView TestAccountBatchesView { get; } = new(
        Camel(nameof(TestAccountBatchesResponse.Batches)),
        [.. TestAccountBatchFields.Select(field => field.Column)]);

    /// <summary>The accounts of one batch for <c>test-account batch get</c>.</summary>
    internal static IReadOnlyList<TableField<TestAccount>> TestAccountFields { get; } =
    [
        new(new("EMAIL", Camel(nameof(TestAccount.Email)), 60), account => TestAccountText(account.Email)),
        new(new("GAMERTAG", Camel(nameof(TestAccount.Gamertag)), 20), account => TestAccountText(account.Gamertag)),
        new(new("XUID", Camel(nameof(TestAccount.Xuid)), 20), account => TestAccountText(account.Xuid)),
        new(new("DELETED", Camel(nameof(TestAccount.IsDeleted)), 7), account => account.IsDeleted ? "yes" : "no"),
    ];

    /// <summary>
    /// The accounts of one batch for <c>test-account batch get</c>. The batch itself is summarized
    /// on stderr.
    /// </summary>
    public static TableView TestAccountBatchView { get; } = new(
        Camel(nameof(TestAccountBatchResponse.Accounts)),
        [.. TestAccountFields.Select(field => field.Column)]);

    internal static string TestAccountText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "-" : value;

    /// <summary>The one row shown for a test account creation job.</summary>
    internal static IReadOnlyList<TableField<TestAccountJob>> TestAccountJobFields { get; } =
    [
        new(
            new("BATCH ID", Camel(nameof(TestAccountJob.BatchId)), 20),
            job => job.BatchId.ToString(CultureInfo.InvariantCulture)),
        new(new("JOB ID", Camel(nameof(TestAccountJob.JobId)), 40), job => TestAccountText(job.JobId)),
        new(new("STATE", Camel(nameof(TestAccountJob.State)), 10), job => TestAccountText(job.State)),
        new(
            new("TOTAL", Camel(nameof(TestAccountJob.Total)), 6),
            job => job.Total.ToString(CultureInfo.InvariantCulture)),
        new(
            new("SUCCEEDED", Camel(nameof(TestAccountJob.Succeeded)), 9),
            job => job.Succeeded.ToString(CultureInfo.InvariantCulture)),
        new(
            new("FAILED", Camel(nameof(TestAccountJob.Failed)), 6),
            job => job.Failed.ToString(CultureInfo.InvariantCulture)),
    ];

    public static TableView TestAccountJobView { get; } = TableView.Record(
        [.. TestAccountJobFields.Select(field => field.Column)]);

    /// <summary>The one row shown for a test account batch delete.</summary>
    internal static IReadOnlyList<TableField<TestAccountBatchDeletion>> TestAccountBatchDeletionFields { get; } =
    [
        new(
            new("BATCH ID", Camel(nameof(TestAccountBatchDeletion.BatchId)), 20),
            deletion => deletion.BatchId.ToString(CultureInfo.InvariantCulture)),
        new(
            new("JOB ID", Camel(nameof(TestAccountBatchDeletion.JobId)), 40),
            deletion => TestAccountText(deletion.JobId)),
        new(
            new("STATE", Camel(nameof(TestAccountBatchDeletion.State)), 10),
            deletion => TestAccountText(deletion.State)),
        new(
            new("EMAIL TEMPLATE", Camel(nameof(TestAccountBatchDeletion.EmailTemplate)), 40),
            deletion => TestAccountText(deletion.EmailTemplate)),
        new(
            new("SIZE", Camel(nameof(TestAccountBatchDeletion.BatchSize)), 6),
            deletion => deletion.BatchSize.ToString(CultureInfo.InvariantCulture)),
    ];

    public static TableView TestAccountBatchDeletionView { get; } = TableView.Record(
        [.. TestAccountBatchDeletionFields.Select(field => field.Column)]);

    /// <summary>
    /// The one row shown for a test account batch update. Sandboxes and keywords are lists, so they
    /// go to stderr notes rather than columns.
    /// </summary>
    internal static IReadOnlyList<TableField<TestAccountBatchUpdate>> TestAccountBatchUpdateFields { get; } =
    [
        new(
            new("BATCH ID", Camel(nameof(TestAccountBatchUpdate.BatchId)), 20),
            update => update.BatchId.ToString(CultureInfo.InvariantCulture)),
        new(
            new("JOB ID", Camel(nameof(TestAccountBatchUpdate.JobId)), 40),
            update => TestAccountText(update.JobId)),
        new(
            new("STATE", Camel(nameof(TestAccountBatchUpdate.State)), 10),
            update => TestAccountText(update.State)),
        new(
            new("EXPIRES (UTC)", Camel(nameof(TestAccountBatchUpdate.AccessExpirationDate)), 16),
            update => TestAccountDate(update.AccessExpirationDate)),
    ];

    public static TableView TestAccountBatchUpdateView { get; } = TableView.Record(
        [.. TestAccountBatchUpdateFields.Select(field => field.Column)]);

    internal static IReadOnlyList<TableField<TestAccountLookupResult>> TestAccountLookupFields { get; } =
    [
        new(
            new("GAMERTAG", $"{Camel(nameof(TestAccountLookupResult.Account))}.{Camel(nameof(TestAccount.Gamertag))}", 20),
            result => TestAccountText(result.Account.Gamertag)),
        new(
            new("XUID", $"{Camel(nameof(TestAccountLookupResult.Account))}.{Camel(nameof(TestAccount.Xuid))}", 20),
            result => TestAccountText(result.Account.Xuid)),
        new(
            new("BATCH ID", $"{Camel(nameof(TestAccountLookupResult.Batch))}.{Camel(nameof(TestAccountBatch.Id))}", 20),
            result => result.Batch.Id.ToString(CultureInfo.InvariantCulture)),
        new(
            new("EMAIL TEMPLATE", $"{Camel(nameof(TestAccountLookupResult.Batch))}.{Camel(nameof(TestAccountBatch.EmailTemplate))}", 40),
            result => TestAccountText(result.Batch.EmailTemplate)),
        new(
            new("EXPIRES (UTC)", $"{Camel(nameof(TestAccountLookupResult.Batch))}.{Camel(nameof(TestAccountBatch.AccessExpirationDate))}", 16),
            result => TestAccountDate(result.Batch.AccessExpirationDate)),
        new(
            new("EXPIRED", Camel(nameof(TestAccountLookupResult.Expired)), 7),
            result => result.Expired ? "yes" : "no"),
    ];

    public static TableView TestAccountLookupView { get; } = TableView.Record(
        [.. TestAccountLookupFields.Select(field => field.Column)]);

    internal static string TestAccountState(bool isComplete) => isComplete ? "complete" : "pending";

    internal static string TestAccountList(IReadOnlyList<string>? values) =>
        values is null || values.Count == 0 ? "-" : string.Join(", ", values);

    private static string TestAccountDate(DateTimeOffset? value) =>
        value?.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-";

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    public static CommandMetadata ReadOnlyMetadata(
        string output,
        IReadOnlyList<CommandExample> examples,
        TableView? table = null,
        TerminalView? terminal = null) =>
        new(
            Safety: CommandSafety.ReadOnly,
            Output: output,
            Examples: examples,
            Table: table,
            Terminal: terminal);

    private static string FormatIfJson(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return Program.FormatOutput(value, compact: false, dataOnly: false);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return value;
        }
    }
}
