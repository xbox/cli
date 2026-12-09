// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Rendering;
using XboxDevCLI.Output;
using XboxDevCLI.Services;

namespace XboxDevCLI.Terminal;

/// <summary>
/// Writes failures to stderr: as rows a person reads, or, when the invocation's output format is
/// <c>json</c> or <c>json-compact</c>, as the JSON document a failure of that kind has, if it has
/// one. Each kind of failure with a JSON form builds its document in one function and writes it
/// through <see cref="TryWriteJson"/>, so every command that reports it gets both forms.
/// </summary>
internal static class ErrorWriter
{
    private static readonly AsyncLocal<string?> CurrentFormat = new();

    /// <summary>
    /// Has failures written for <paramref name="format"/>, the invocation's output format, until the
    /// returned scope is disposed. Without one, failures are written as rows.
    /// </summary>
    internal static IDisposable UseFormat(string format)
    {
        var previous = CurrentFormat.Value;
        CurrentFormat.Value = format;
        return new Restore(() => CurrentFormat.Value = previous);
    }

    /// <summary>
    /// Writes a failure's JSON document to <paramref name="stderr"/> when the output format is JSON,
    /// and returns whether it did. <paramref name="document"/> takes whether the format is
    /// <c>json-compact</c>, and returns <c>null</c> when this failure has no JSON form, so it's
    /// written as rows instead.
    /// </summary>
    internal static bool TryWriteJson(TextWriter stderr, Func<bool, string?> document)
    {
        var output = new OutputOptions(CurrentFormat.Value ?? OutputOptions.DefaultFormat, DataOnly: false);
        if (!output.IsJson || document(output.IsCompact) is not { } json)
        {
            return false;
        }

        stderr.WriteLine(json);
        return true;
    }

    /// <summary>
    /// Writes a failed PlayFab request: as <see cref="Json"/> when the output format is JSON and the
    /// request has one, and otherwise as rows, with the error's name and message, its HTTP status and
    /// code, a row per field the service rejected, how long to wait before retrying when the service
    /// says, the response itself when it isn't a PlayFab error, and, for a change whose outcome is
    /// unknown, the warning not to retry blindly.
    /// </summary>
    /// <param name="exception">The failed request.</param>
    /// <param name="stderr">Where to write the failure.</param>
    /// <param name="lookup">
    /// What the request was looking up, such as <c>--player steam/76561190000000001</c>, when it was a
    /// lookup the command made before its own request: a row under the error, or <c>lookup</c> in JSON.
    /// </param>
    internal static void Write(PlayFabApiException exception, TextWriter stderr, string? lookup = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (!TryWriteJson(stderr, compact => Json(exception, compact, lookup)))
        {
            var rows = Rows(exception);
            if (lookup is not null)
            {
                rows = rows.Append(StatusRow.Field(
                    string.Empty, Line.Styled($"The request failed while looking up {lookup}.", StyleNames.ErrorMessage)));
            }

            WriteRows(rows, stderr);
        }
    }

    /// <summary>
    /// A failed PlayFab request as JSON: the error body PlayFab returned, with
    /// <c>outcomeUnknown</c> added, holding the warning, when a change might have been applied, and
    /// <c>lookup</c>, naming what was being looked up, for a lookup the command made first.
    /// <c>null</c> when there's no JSON body to write, such as when no response arrived.
    /// </summary>
    internal static string? Json(PlayFabApiException exception, bool compact, string? lookup = null)
    {
        if (exception.HttpStatusCode is null)
        {
            return null;
        }

        JsonNode? body;
        try
        {
            body = JsonNode.Parse(exception.RawBody);
        }
        catch (Exception parseException) when (parseException is JsonException or ArgumentException)
        {
            return null;
        }

        if (exception.OutcomeWarning is null && lookup is null)
        {
            return PlayFabApiClient.FormatJson(exception.RawBody, compact);
        }

        if (body is not JsonObject error)
        {
            return null;
        }

        if (exception.OutcomeWarning is not null)
        {
            error["outcomeUnknown"] = exception.OutcomeWarning;
        }

        if (lookup is not null)
        {
            error["lookup"] = lookup;
        }

        return PlayFabApiClient.FormatJson(error.ToJsonString(), compact);
    }

    /// <summary>Writes a failure's message, such as an exception's, as <see cref="MessageRows"/>.</summary>
    internal static void WriteMessage(string message, TextWriter stderr) => WriteRows(MessageRows(message), stderr);

    /// <summary>
    /// A failure's message as rows: <c>✗ Error</c> and its first line, then the rest under it. Every
    /// failure starts this way, so the rows that follow some, such as a status or a correlation ID,
    /// line up under it.
    /// </summary>
    internal static IEnumerable<StatusRow> MessageRows(string message)
    {
        var lines = TerminalText.MultiLine(message).ReplaceLineEndings("\n").Split('\n');
        yield return StatusRow.Failed("Error", Line.Styled(lines[0], StyleNames.ErrorMessage));
        foreach (var line in lines.Skip(1))
        {
            yield return StatusRow.Field(string.Empty, Line.Styled(line, StyleNames.ErrorMessage));
        }
    }

    /// <summary>Writes a failure's <paramref name="rows"/> to <paramref name="stderr"/>.</summary>
    internal static void WriteRows(IEnumerable<StatusRow> rows, TextWriter stderr) =>
        ResultWriter.WriteRows(rows, stderr, layout: null);

    /// <summary>
    /// Writes a warning, such as that a service endpoint is overridden, led by <c>!</c>: its
    /// first line, then the rest indented under it. A leading <c>Warning:</c> is dropped, because
    /// the glyph says so.
    /// </summary>
    internal static void WriteWarning(string warning, TextWriter stderr)
    {
        var lines = TerminalText.Message(warning).ReplaceLineEndings("\n").Split('\n');
        var first = lines[0].StartsWith("Warning: ", StringComparison.Ordinal) ? lines[0]["Warning: ".Length..] : lines[0];
        WriteMarked(
            stderr,
            Glyph.Warning,
            [Line.Plain(TerminalValues.Capitalize(first)), .. lines.Skip(1).Select(line => Line.Styled(line.Trim(), StyleNames.GridDetail))]);
    }

    // The glyph, then the lines beside it, so a line that wraps at the terminal's edge stays
    // indented under the text rather than running back under the glyph. A line that can't wrap
    // without breaking a word or a command is written whole.
    private static void WriteMarked(TextWriter stderr, Glyph glyph, IEnumerable<Line> lines)
    {
        var stream = TerminalStream.For(stderr);
        stream.Write(new Marked(glyph, [.. lines], stream.Unicode));
    }

    private sealed class Marked(Glyph glyph, IReadOnlyList<Line> lines, bool unicode) : Renderable
    {
        private const int Indent = 2;

        protected override Measurement Measure(RenderOptions options, int maxWidth)
        {
            var width = Indent + lines.Select(line => DisplayWidth.Measure(line.ToPlainText(unicode))).DefaultIfEmpty(0).Max();
            return new Measurement(Math.Min(width, maxWidth), width);
        }

        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var marker = Line.Of(glyph).PadRight(options, unicode, Indent).ToList();
            var first = true;
            foreach (var line in lines)
            {
                var wrapped = ((IRenderable)line.ToProse(unicode)).Render(options, Math.Max(1, maxWidth - Indent));
                foreach (var row in Segment.SplitLines(wrapped))
                {
                    foreach (var segment in first ? marker : [new Segment(new string(' ', Indent))])
                    {
                        yield return segment;
                    }

                    foreach (var segment in row)
                    {
                        yield return segment;
                    }

                    yield return Segment.LineBreak;
                    first = false;
                }
            }
        }
    }

    private static IEnumerable<StatusRow> Rows(PlayFabApiException exception)
    {
        if (exception.HttpStatusCode is not { } status)
        {
            yield return StatusRow.Failed("Request failed", TerminalText.Message(exception.Message).ReplaceLineEndings(" "));
            yield break;
        }

        yield return StatusRow.Failed(
            exception.ApiError ?? "Error",
            exception.ApiErrorMessage ?? exception.FailureMessage,
            Line.Join([Line.Plain($"HTTP {status}"), exception.ApiErrorCode is { } code ? Line.Plain($"code {code}") : null]));

        foreach (var row in BodyRows(exception.RawBody))
        {
            yield return row;
        }

        if (exception.ApiErrorMessage is null && !string.IsNullOrWhiteSpace(exception.RawBody))
        {
            var body = TerminalText.MultiLine(PlayFabApiClient.FormatJson(exception.RawBody, compact: false));
            foreach (var (line, index) in body.ReplaceLineEndings("\n").Split('\n').Select((line, index) => (line, index)))
            {
                yield return StatusRow.Field(index == 0 ? "Response" : string.Empty, line);
            }
        }

        if (exception.OutcomeWarning is { } warning)
        {
            yield return StatusRow.Warning("Outcome", warning);
        }
    }

    // PlayFab names each rejected field in errorDetails, with its messages, and says how long to
    // wait in retryAfterSeconds when it throttles a request.
    private static List<StatusRow> BodyRows(string body)
    {
        List<StatusRow> rows = [];
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return rows;
            }

            if (root.TryGetProperty("errorDetails", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var error in errors.EnumerateObject())
                {
                    var messages = error.Value.ValueKind == JsonValueKind.Array
                        ? error.Value.EnumerateArray().Select(message => message.ToString())
                        : [error.Value.ToString()];
                    rows.AddRange(messages.Select(message => StatusRow.Field(error.Name, message)));
                }
            }

            if (root.TryGetProperty("retryAfterSeconds", out var seconds)
                && seconds.ValueKind == JsonValueKind.Number
                && seconds.TryGetInt64(out var value))
            {
                rows.Add(StatusRow.Field("Retry after", value == 1 ? "1 second" : $"{value} seconds"));
            }
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            // The body isn't JSON; the message already says what failed.
        }

        return rows;
    }
}
