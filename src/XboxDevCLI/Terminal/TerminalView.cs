// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Spectre.Console.Rendering;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;

namespace XboxDevCLI.Terminal;

/// <summary>What a terminal view renders from: a command's response, and the command line that asked for it.</summary>
/// <param name="Payload">
/// The response. For PlayFab commands this is the <c>data</c> object inside the response envelope.
/// </param>
/// <param name="ParseResult">The command line, for a view that names what the command acted on.</param>
/// <param name="Elapsed">How long the change took, which a change's result shows in its first row.</param>
internal sealed record TerminalContext(JsonElement Payload, ParseResult? ParseResult = null, TimeSpan? Elapsed = null)
{
    /// <summary>The value of <paramref name="option"/>, trimmed, or <c>null</c> when it wasn't passed.</summary>
    internal string? Option(Option<string?> option) =>
        ParseResult?.GetValue(option) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>The field at <paramref name="path"/>, a dotted path from the payload, if present.</summary>
    internal JsonElement? Field(string path) => TerminalValues.Read(Payload, path);
}

/// <summary>One field of a record view.</summary>
/// <param name="Label">The label, in sentence case, as in <c>Build ID</c>.</param>
/// <param name="Property">
/// The field's dotted path from the record, written with <c>nameof</c> against the generated
/// response model, as a <see cref="TableColumn"/>'s is. Empty shows the record itself, for a
/// field whose <paramref name="Format"/> reads several of its values.
/// </param>
/// <param name="Format">How to show the value, when not as its text. A missing value shows <c>-</c> without calling it.</param>
/// <param name="Redact">Whether to mask the value, for a credential.</param>
/// <param name="Subject">Whether this is the value that names the record, shown in bold.</param>
internal sealed record TerminalField(
    string Label,
    string Property,
    Func<JsonElement, Line>? Format = null,
    bool Redact = false,
    bool Subject = false);

/// <summary>One column of a designed list: its heading, and how to read it from each record.</summary>
/// <param name="Header">The heading, in upper case, as in <c>NAME</c>.</param>
/// <param name="Read">The cell for a record. It may read several of the record's fields.</param>
/// <param name="MaximumWidth">The width in cells past which a cell is cut short with an ellipsis on a terminal, as a <see cref="ListColumn"/>'s is.</param>
internal sealed record TerminalColumn(string Header, Func<JsonElement, Line> Read, int MaximumWidth = 40)
{
    /// <summary>A column showing the field at <paramref name="property"/>, a dotted path.</summary>
    internal static TerminalColumn Of(string header, string property, int maximumWidth = 40) =>
        new(header, record => TerminalValues.Text(record, property), maximumWidth);
}

/// <summary>
/// How a command shows its result in the <c>terminal</c> format, the default. Declared in the
/// command's <see cref="CommandMetadata"/>, as its table view is, and rendered by
/// <see cref="ResultWriter"/>.
/// </summary>
/// <remarks>
/// Each command's view is designed for what a reader needs from that command: a list's few
/// columns, a record's labeled fields, or a change's outcome. Its fields are chosen, never
/// inferred from the response. A command whose output is a sequence of steps renders it itself,
/// and declares <see cref="Rendered"/>.
/// </remarks>
internal abstract record TerminalView
{
    /// <summary>The view of a command that renders its own terminal output, such as a step log.</summary>
    internal static TerminalView Rendered { get; } = new RenderedView();

    /// <summary>A single record, the response payload itself, as labeled fields.</summary>
    internal static TerminalView Record(params TerminalField[] fields) => new RecordView(string.Empty, fields);

    /// <summary>The single record at <paramref name="source"/>, as labeled fields.</summary>
    internal static TerminalView RecordAt(string source, params TerminalField[] fields) => new RecordView(source, fields);

    /// <summary>
    /// A collection as a list with the columns of <paramref name="view"/>, and a line counting
    /// its <paramref name="noun"/>s.
    /// </summary>
    internal static TerminalView List(TableView view, string noun, string? plural = null) =>
        new ListOf(view, noun, plural);

    /// <summary>
    /// The records in the list at <paramref name="collection"/>, a row each, with
    /// <paramref name="columns"/> that can combine fields, and a line counting its
    /// <paramref name="noun"/>s.
    /// </summary>
    internal static TerminalView Collection(string collection, string noun, params TerminalColumn[] columns) =>
        new CollectionView(collection, noun, null, columns);

    /// <summary>A designed list, for a noun whose plural <see cref="Nouns.Plural"/> doesn't make.</summary>
    internal static TerminalView Collection(string collection, string noun, string plural, params TerminalColumn[] columns) =>
        new CollectionView(collection, noun, plural, columns);

    /// <summary>
    /// A change's result: <paramref name="outcome"/> heads it, as in <c>● Saved   MOTD</c>,
    /// with any <paramref name="fields"/> under it, laid out as <see cref="GridLayout.Steps"/> are,
    /// so it lines up with any steps before or after it.
    /// </summary>
    /// <param name="outcome">The row naming what happened.</param>
    /// <param name="fields">The rows under it.</param>
    internal static TerminalView Outcome(
        Func<TerminalContext, StatusRow> outcome,
        Func<TerminalContext, IEnumerable<StatusRow>>? fields = null) =>
        new OutcomeView(outcome, fields);

    /// <summary>
    /// The response itself, indented, for a command whose response has no shape the CLI knows,
    /// such as the raw API passthrough. Nothing else declares it: a command whose response the CLI
    /// knows shows the fields a reader needs.
    /// </summary>
    internal static TerminalView Json { get; } = new JsonView();

    /// <summary>Rows built from the response, for a result no other view describes.</summary>
    internal static TerminalView Rows(Func<TerminalContext, IEnumerable<StatusRow>> rows) =>
        new RowsView(rows);

    /// <summary>The result for <paramref name="context"/>.</summary>
    internal abstract IRenderable Render(TerminalContext context, bool unicode);

    private sealed record RenderedView : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode) =>
            throw new InvalidOperationException("This command renders its own terminal output.");
    }

    internal sealed record RecordView(string Source, IReadOnlyList<TerminalField> Fields) : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode)
        {
            var record = context.Payload;
            if (!string.IsNullOrEmpty(Source))
            {
                _ = record.TryGetProperty(Source, out record);
            }

            if (record.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return Line.Styled("Nothing found.", StyleNames.TableCaption).ToRenderable(unicode);
            }

            return new StatusGrid(Fields.Select(field => StatusRow.Field(field.Label, Value(record, field)))).ToRenderable(unicode);
        }

        private static Line Value(JsonElement record, TerminalField field)
        {
            var value = string.IsNullOrEmpty(field.Property) ? record : TerminalValues.Read(record, field.Property);
            Line line = value is not { } present || present.ValueKind is JsonValueKind.Null
                ? TerminalValues.Missing
                : field.Redact
                    ? TableColumn.RedactedCell
                    : field.Format is { } format ? format(present) : TerminalValues.Text(present);
            return field.Subject ? line.In(StyleNames.GridValueSubject) : line;
        }
    }

    internal sealed record ListOf(TableView View, string Noun, string? Plural) : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode)
        {
            var rows = TableFormatter.ExtractRows(context.Payload, View, out var expandedItems);
            return new ListView(
                [.. View.Columns.Select(column => new ListColumn(column.Header, column.MaximumWidth))],
                [.. rows.Select(row => (IReadOnlyList<Line>)
                    [.. row.Select(cell => TableFormatter.IsMissing(cell) ? TerminalValues.Missing : Line.Styled(cell, StyleNames.TableCell))])],
                Noun,
                Plural,
                View.Expand is null ? null : expandedItems).ToRenderable(unicode);
        }
    }

    internal sealed record CollectionView(
        string Source,
        string Noun,
        string? Plural,
        IReadOnlyList<TerminalColumn> Columns) : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode)
        {
            // A missing list fails, as a table's does, rather than saying there's nothing to show.
            var collection = context.Payload;
            if (!string.IsNullOrEmpty(Source) && !context.Payload.TryGetProperty(Source, out collection))
            {
                throw new InvalidOperationException($"The response has no '{Source}' list.");
            }

            JsonElement[] records = collection.ValueKind switch
            {
                JsonValueKind.Null => [],
                JsonValueKind.Array => [.. collection.EnumerateArray()],
                _ => [.. collection.EnumerateObject().Select(property => property.Value)],
            };
            return new ListView(
                [.. Columns.Select(column => new ListColumn(column.Header, column.MaximumWidth))],
                [.. records.Select(record => (IReadOnlyList<Line>)[.. Columns.Select(column => column.Read(record))])],
                Noun,
                Plural).ToRenderable(unicode);
        }
    }

    private sealed record OutcomeView(
        Func<TerminalContext, StatusRow> Head,
        Func<TerminalContext, IEnumerable<StatusRow>>? Fields) : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode)
        {
            var head = context.Elapsed is { } elapsed ? StepLog.WithElapsed(Head(context), elapsed) : Head(context);
            return new StatusGrid([head, .. Fields?.Invoke(context) ?? []], GridLayout.Steps).ToRenderable(unicode);
        }
    }

    // The same text as --output json --data-only, line for line: a Spectre Text would wrap long
    // values at the console's width, breaking the JSON for anyone who copies or pipes it.
    private sealed record JsonView : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode) =>
            new Unwrapped(PlayFabApiClient.FormatJson(context.Payload.GetRawText()));

        private sealed class Unwrapped(string text) : Renderable
        {
            private readonly string[] lines = text.ReplaceLineEndings("\n").Split('\n');

            protected override Measurement Measure(RenderOptions options, int maxWidth) =>
                new(1, lines.Max(line => line.Length));

            protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
                lines.SelectMany(line => new[] { new Segment(line), Segment.LineBreak });
        }
    }

    private sealed record RowsView(Func<TerminalContext, IEnumerable<StatusRow>> Build) : TerminalView
    {
        internal override IRenderable Render(TerminalContext context, bool unicode) =>
            new StatusGrid(Build(context)).ToRenderable(unicode);
    }
}

/// <summary>Reads and formats response values for terminal views.</summary>
internal static class TerminalValues
{
    /// <summary>What a missing value shows.</summary>
    internal static Line Missing { get; } = Line.Styled("-", StyleNames.GridDetail);

    /// <summary>The value at a dotted <paramref name="path"/> from <paramref name="element"/>, if present.</summary>
    internal static JsonElement? Read(JsonElement element, string path)
    {
        var current = element;
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>The value at <paramref name="path"/>, as <see cref="Text(JsonElement)"/> shows it, or <see cref="Missing"/>.</summary>
    internal static Line Text(JsonElement element, string path) =>
        Read(element, path) is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value ? Text(value) : Missing;

    /// <summary>The value at <paramref name="path"/>, as <see cref="Time(JsonElement)"/> shows it, or <see cref="Missing"/>.</summary>
    internal static Line Time(JsonElement element, string path) =>
        Read(element, path) is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value ? Time(value) : Missing;

    /// <summary>The date at <paramref name="path"/> in UTC, as in <c>Dec 4, 2026</c>, or <see cref="Missing"/> when there's no date there.</summary>
    internal static Line Date(JsonElement element, string path) =>
        TryParseUtc(String(element, path), out var date)
            ? Line.Plain(date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture))
            : Missing;

    /// <summary>The string at <paramref name="path"/>, or <c>null</c> when it's missing or isn't a string.</summary>
    internal static string? String(JsonElement element, string path) =>
        Read(element, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary>The number at <paramref name="path"/> as the response writes it, or <c>-</c>.</summary>
    internal static string Number(JsonElement element, string path) =>
        Read(element, path) is { ValueKind: JsonValueKind.Number } value ? value.GetRawText() : "-";

    /// <summary>
    /// A value as text: a scalar as itself, a list of scalars joined with dots, and a list or
    /// object of records as how many it holds.
    /// </summary>
    internal static Line Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Line.Plain(value.GetString()),
        JsonValueKind.Number => Line.Plain(value.GetRawText()),
        JsonValueKind.True => Line.Plain("Yes"),
        JsonValueKind.False => Line.Plain("No"),
        JsonValueKind.Array when value.EnumerateArray().All(IsScalar) =>
            value.GetArrayLength() == 0 ? Missing : Line.Join(value.EnumerateArray().Select(item => (Line?)Text(item))),
        JsonValueKind.Array => Count(value.GetArrayLength(), "item"),
        JsonValueKind.Object => Count(value.EnumerateObject().Count(), "field"),
        _ => Missing,
    };

    /// <summary>A count, as in <c>2 audiences</c>.</summary>
    internal static Line Count(int count, string noun, string? plural = null) =>
        Line.Plain(string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? noun : plural ?? Nouns.Plural(noun))}"));

    /// <summary>How many items a list holds, as in <c>2 audiences</c>.</summary>
    internal static Func<JsonElement, Line> CountOf(string noun, string? plural = null) =>
        value => Count(value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0, noun, plural);

    /// <summary>
    /// A timestamp in UTC, as in <c>Dec 4, 2026 14:30 UTC</c>, or its text when it isn't one.
    /// </summary>
    internal static Line Time(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                ? Time(time)
                : Text(value);

    /// <summary>A time in UTC, as in <c>Dec 4, 2026 14:30 UTC</c>.</summary>
    internal static Line Time(DateTimeOffset time) =>
        Line.Plain(time.ToUniversalTime().ToString("MMM d, yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture));

    /// <summary>
    /// A range of dates in UTC, as in <c>Dec 4 → Dec 18, 2026</c>, with how long it lasts, as in
    /// <c>14 days · UTC</c>. Times are shown only when either end isn't midnight. Missing or
    /// unreadable dates show as they are.
    /// </summary>
    internal static (Line Range, Line Detail) DateRange(string? start, string? end, bool times = true)
    {
        if (!TryParseUtc(start, out var from) || !TryParseUtc(end, out var to))
        {
            return (Line.Range(start ?? "-", end ?? "-"), Line.Empty);
        }

        var time = times && (from.TimeOfDay != TimeSpan.Zero || to.TimeOfDay != TimeSpan.Zero) ? " HH:mm" : string.Empty;
        var fromFormat = from.Year == to.Year ? $"MMM d{time}" : $"MMM d, yyyy{time}";
        var range = Line.Range(
            from.ToString(fromFormat, CultureInfo.InvariantCulture),
            to.ToString($"MMM d, yyyy{time}", CultureInfo.InvariantCulture));
        return (range, Line.Join([Duration(to - from), Line.Plain("UTC")]));
    }

    /// <summary>
    /// How long a span lasts, exactly, in its largest units: <c>14 days</c>, <c>6 hours</c>,
    /// <c>2d 12h</c>, <c>1h 30m</c>, or <c>45 minutes</c>. None for a span that ends before it starts.
    /// </summary>
    internal static Line? Duration(TimeSpan span)
    {
        if (span <= TimeSpan.Zero)
        {
            return null;
        }

        var (days, hours, minutes) = ((int)span.TotalDays, span.Hours, span.Minutes);
        return (days, hours, minutes) switch
        {
            (> 0, 0, 0) => Count(days, "day"),
            (0, > 0, 0) => Count(hours, "hour"),
            (> 0, > 0, _) => Line.Plain(string.Create(CultureInfo.InvariantCulture, $"{days}d {hours}h")),
            (> 0, 0, _) => Line.Plain(string.Create(CultureInfo.InvariantCulture, $"{days}d {minutes}m")),
            (0, > 0, _) => Line.Plain(string.Create(CultureInfo.InvariantCulture, $"{hours}h {minutes}m")),
            _ => Count(Math.Max(1, (int)Math.Round(span.TotalMinutes)), "minute"),
        };
    }

    private static bool TryParseUtc(string? value, out DateTimeOffset time)
    {
        var parsed = DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);
        time = time.ToUniversalTime();
        return parsed;
    }

    /// <summary>A link, in the link style.</summary>
    internal static Line Link(JsonElement value) => Text(value).In(StyleNames.Link);

    /// <summary><paramref name="text"/> with its first letter in upper case.</summary>
    internal static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static bool IsScalar(JsonElement value) =>
        value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array);
}
