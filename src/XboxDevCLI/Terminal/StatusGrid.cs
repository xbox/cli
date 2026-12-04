// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;
using XboxDevCLI.Output;

namespace XboxDevCLI.Terminal;

/// <summary>
/// One row of a <see cref="StatusGrid"/>: an optional status glyph, a label, a value, and a
/// detail, such as <c>✓ Readiness   Passed   Embargo date OK  [1s]</c>.
/// </summary>
/// <param name="Glyph">The row's status, or <c>null</c> for a row under another, or a record field.</param>
/// <param name="Label">What the row is, such as <c>Readiness</c>.</param>
/// <param name="Value">The fact itself.</param>
/// <param name="Detail">Where the value came from, or the evidence for it.</param>
internal sealed record StatusRow(Glyph? Glyph, Line Label, Line Value, Line? Detail = null)
{
    /// <summary>A row in the given status, with a plain label.</summary>
    internal static StatusRow Of(Glyph? glyph, string label, Line value, Line? detail = null) =>
        new(glyph, Line.Styled(label, StyleNames.GridLabel), value, detail?.In(StyleNames.GridDetail));

    /// <summary>A field of a record, or a row under a result's heading.</summary>
    internal static StatusRow Field(string label, Line value, Line? detail = null) => Of(null, label, value, detail);

    /// <summary>A note beside the steps, such as where a value came from or what to run next.</summary>
    internal static StatusRow Info(string label, Line value, Line? detail = null) => Of(Glyph.Info, label, value, detail);

    /// <summary>A step that passed, or a part of the change that's settled, such as the game it acts on.</summary>
    internal static StatusRow Done(string label, Line value, Line? detail = null) => Of(Glyph.Done, label, value, detail);

    /// <summary>A step that passed with something to review.</summary>
    internal static StatusRow Warning(string label, Line value, Line? detail = null) => Of(Glyph.Warning, label, value, detail);

    /// <summary>A step that failed.</summary>
    internal static StatusRow Failed(string label, Line value, Line? detail = null) => Of(Glyph.Failed, label, value, detail);

    /// <summary>
    /// The row that heads a result, naming the state an operation ended in, such as
    /// <c>● Live   First Look   Open to audiences</c>.
    /// </summary>
    internal static StatusRow Outcome(string state, Line subject, Line? detail = null) =>
        Outcome(Glyph.Outcome, state, subject, detail);

    /// <summary>The row that heads a download's result, as in <c>↓ Downloaded  save.json  1 KB</c>.</summary>
    internal static StatusRow Downloaded(Line subject, Line? detail = null) =>
        Outcome(Glyph.Download, "Downloaded", subject, detail);

    /// <summary>The row that heads an upload's result, as in <c>↑ Uploaded  save.json  1 KB</c>.</summary>
    internal static StatusRow Uploaded(Line subject, Line? detail = null) =>
        Outcome(Glyph.Upload, "Uploaded", subject, detail);

    private static StatusRow Outcome(Glyph glyph, string state, Line subject, Line? detail) =>
        new(glyph, Line.Styled(state, StyleNames.GridLabelOutcome), subject.In(StyleNames.GridValueSubject), detail?.In(StyleNames.GridDetail));

    /// <summary>This row with how long it took appended to its detail, as in <c>[12s]</c>.</summary>
    internal StatusRow WithElapsed(TimeSpan elapsed)
    {
        var time = Line.Styled(FormatElapsed(elapsed), StyleNames.ProgressElapsed);
        return this with { Detail = Detail is { IsEmpty: false } detail ? detail.Then("  ").Then(time) : time };
    }

    /// <summary>A duration as the terminal format shows it: <c>[1s]</c>, <c>[12s]</c>, <c>[2m 5s]</c>.</summary>
    internal static string FormatElapsed(TimeSpan elapsed)
    {
        var seconds = Math.Max(0, (int)Math.Round(elapsed.TotalSeconds));
        return seconds < 60
            ? string.Create(CultureInfo.InvariantCulture, $"[{seconds}s]")
            : string.Create(CultureInfo.InvariantCulture, $"[{seconds / 60}m {seconds % 60}s]");
    }
}

/// <summary>
/// Fixed widths for a grid's label and value columns, and whether it keeps a column for glyphs,
/// so rows written at different times, such as a command's steps on stderr and its result on
/// stdout, line up as one grid.
/// </summary>
/// <param name="LabelWidth">The label column's width in cells.</param>
/// <param name="ValueWidth">The value column's width in cells.</param>
/// <param name="Glyphs">Whether every row keeps the glyph column, even a row without a glyph.</param>
/// <param name="LabelGap">The cells between the label column and the value.</param>
/// <param name="ValueGap">The cells between the value column and the detail.</param>
internal sealed record GridLayout(int LabelWidth, int ValueWidth, bool Glyphs = true, int LabelGap = 3, int ValueGap = 3)
{
    /// <summary>
    /// The layout of a command's steps and the result under them, the design lead's: values from the
    /// 15th cell and details from the 43rd, so a label of up to 10 cells and a value of up to 26 line up; a longer label keeps two cells before its value and pushes its row.
    /// </summary>
    internal static GridLayout Steps { get; } = new(11, 26, LabelGap: 1, ValueGap: 2);
}

/// <summary>
/// The XBOX CLI's basic layout: rows of status glyph, label, value, and detail, aligned in
/// columns. A command's steps, its result, and a single record's fields are all a status grid; a
/// record is one without glyphs.
/// </summary>
/// <remarks>
/// <para>
/// A grid with glyphs takes the step layout's columns, widened to its widest label and value so
/// its rows line up. A <see cref="GridLayout"/> fixes the columns instead, so rows written at
/// different times line up; a label or value wider than a fixed column pushes the rest of its own
/// row along. A record sizes its columns to its widest label and value. Wherever a label or value
/// is wider than its column, at least two cells still follow it.
/// </para>
/// <para>
/// A row without a detail lets its value run on, as a link does. Nothing a reader might copy is
/// cut or broken: a row wraps at the terminal's edge only between words, and a row that would
/// have to break a word, such as an ID, or that holds a command, is written whole, for the
/// terminal to wrap.
/// </para>
/// </remarks>
internal sealed class StatusGrid(IEnumerable<StatusRow> rows, GridLayout? layout = null)
{
    private const int GlyphGap = 1;
    private const int ColumnGap = 3;
    private const int MinimumGap = 2;

    private readonly IReadOnlyList<StatusRow> _rows = [.. rows];

    internal IReadOnlyList<StatusRow> Rows => _rows;

    /// <summary>The grid as a Spectre.Console renderable.</summary>
    internal IRenderable ToRenderable(bool unicode)
    {
        var glyphs = layout?.Glyphs == true || _rows.Any(row => row.Glyph is not null);
        var widestLabel = _rows.Select(row => Width(row.Label, unicode)).DefaultIfEmpty(0).Max();
        var widestValue = _rows.Where(HasDetail).Select(row => Width(row.Value, unicode)).DefaultIfEmpty(0).Max();
        var steps = GridLayout.Steps;
        var (labelField, valueField) = (layout, glyphs) switch
        {
            ({ } fixedLayout, _) => (fixedLayout.LabelWidth + fixedLayout.LabelGap, fixedLayout.ValueWidth + fixedLayout.ValueGap),
            (null, true) => (
                Math.Max(steps.LabelWidth + steps.LabelGap, widestLabel + MinimumGap),
                Math.Max(steps.ValueWidth + steps.ValueGap, widestValue + MinimumGap)),
            _ => (widestLabel + ColumnGap, widestValue + ColumnGap),
        };

        // Each row is its own grid, laid out to the shared widths, so a row without a detail can
        // let its value run past the value column, which a single grid can't do.
        return new Rows(_rows.Select(row => (IRenderable)new Row(row, glyphs, labelField, valueField, unicode)));
    }

    private static bool HasDetail(StatusRow row) => row.Detail is { IsEmpty: false };

    private static int Width(Line line, bool unicode) => DisplayWidth.Measure(line.ToPlainText(unicode));

    // A command to run must copy as one line, so a row holding one is never wrapped.
    private static bool HoldsCommand(StatusRow row, bool unicode) =>
        new[] { row.Label, row.Value, row.Detail }.Any(line =>
            line?.ToPlainText(unicode).Contains(CliIdentity.CommandName + " ", StringComparison.Ordinal) == true);

    // One row: laid out to its columns, wrapped between words when the terminal is too narrow for
    // it, or written whole when wrapping would break a word or a command.
    private sealed class Row(StatusRow row, bool glyphs, int labelField, int valueField, bool unicode) : Renderable
    {
        private readonly int _labelCell = Math.Max(labelField, Width(row.Label, unicode) + MinimumGap);
        private readonly int _valueCell = HasDetail(row) ? Math.Max(valueField, Width(row.Value, unicode) + MinimumGap) : 0;

        private int ValueStart => (glyphs ? 1 + GlyphGap : 0) + _labelCell;

        protected override Measurement Measure(RenderOptions options, int maxWidth)
        {
            var width = Segment.CellCount(Whole(options).ToList());
            return new Measurement(Math.Min(width, maxWidth), width);
        }

        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var whole = Whole(options).ToList();
            return Segment.CellCount(whole) <= maxWidth || HoldsCommand(row, unicode) || BreaksAWord(maxWidth)
                ? whole.Append(Segment.LineBreak)
                : ((IRenderable)Wrapped()).Render(options, maxWidth);
        }

        // Whether wrapping at maxWidth would have to break a word of the value or detail.
        private bool BreaksAWord(int maxWidth)
        {
            static int Longest(Line? line, bool unicode) =>
                line?.ToPlainText(unicode).Split(' ').Select(DisplayWidth.Measure).DefaultIfEmpty(0).Max() ?? 0;

            return ValueStart + Longest(row.Value, unicode) > maxWidth
                || (HasDetail(row) && ValueStart + _valueCell + Longest(row.Detail, unicode) > maxWidth);
        }

        private Grid Wrapped()
        {
            var grid = new Grid();
            var cells = new List<IRenderable>(4);
            if (glyphs)
            {
                grid.AddColumn(new GridColumn().NoWrap().Width(1).Padding(0, 0, GlyphGap, 0));
                cells.Add(row.Glyph is null ? Text.Empty : Line.Of(row.Glyph).ToRenderable(unicode));
            }

            grid.AddColumn(new GridColumn().NoWrap().Width(_labelCell - MinimumGap).Padding(0, 0, MinimumGap, 0));
            cells.Add(row.Label.ToRenderable(unicode));

            var detail = HasDetail(row);
            var value = new GridColumn().Padding(0, 0, detail ? MinimumGap : 0, 0);
            if (detail)
            {
                value.Width(_valueCell - MinimumGap);
            }

            grid.AddColumn(value);
            cells.Add(row.Value.ToRenderable(unicode));
            if (detail)
            {
                grid.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
                cells.Add(row.Detail!.ToRenderable(unicode));
            }

            grid.AddRow([.. cells]);
            return grid;
        }

        // The row on one line, whatever the width.
        private IEnumerable<Segment> Whole(RenderOptions options)
        {
            var cells = new List<(Line Line, int Width)>();
            if (glyphs)
            {
                cells.Add((row.Glyph is null ? Line.Empty : Line.Of(row.Glyph), 1 + GlyphGap));
            }

            var detail = HasDetail(row);
            cells.Add((row.Label, _labelCell));
            cells.Add((row.Value, _valueCell));
            if (detail)
            {
                cells.Add((row.Detail!, 0));
            }

            foreach (var (line, width) in cells)
            {
                var segments = ((IRenderable)line.ToRenderable(unicode))
                    .Render(options, int.MaxValue)
                    .Where(segment => !segment.IsLineBreak)
                    .ToList();
                foreach (var segment in segments)
                {
                    yield return segment;
                }

                var padding = width - Segment.CellCount(segments);
                if (padding > 0)
                {
                    yield return new Segment(new string(' ', padding));
                }
            }
        }
    }
}
