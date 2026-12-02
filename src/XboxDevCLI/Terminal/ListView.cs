// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;
using XboxDevCLI.Output;

namespace XboxDevCLI.Terminal;

/// <summary>One column of a <see cref="ListView"/>.</summary>
/// <param name="Header">The heading, conventionally upper case, as in <c>BUILD ID</c>.</param>
/// <param name="MaximumWidth">
/// The width in cells past which a cell is cut short with an ellipsis on a terminal. A column of
/// IDs isn't cut.
/// </param>
internal sealed record ListColumn(string Header, int MaximumWidth = 40)
{
    /// <summary>Whether the column holds IDs, whose heading is <c>ID</c> or ends in <c> ID</c>.</summary>
    internal bool IsId => Header == "ID" || Header.EndsWith(" ID", StringComparison.Ordinal);
}

/// <summary>
/// A collection as terminal output: dim headings, a row per record, and a line saying how many
/// there are, or that there are none.
/// </summary>
/// <remarks>
/// Nothing a reader might copy is cut or broken. On a terminal, a list too wide for it cuts its
/// widest cells short with an ellipsis, but never an ID, which is there to be copied. A list whose
/// IDs don't fit the terminal, or that goes to a file or pipe, is written a whole row to a line,
/// at its columns' full widths, for the terminal to wrap.
/// </remarks>
/// <param name="Columns">The columns, in order.</param>
/// <param name="Rows">Each record's cells, one per column.</param>
/// <param name="Noun">What one record is, such as <c>playtest</c>, for the count line.</param>
/// <param name="Plural">The plural of <paramref name="Noun"/>, when <see cref="Nouns.Plural"/> doesn't make it.</param>
/// <param name="Count">
/// How many <paramref name="Noun"/>s the rows show, when that isn't how many rows there are, such
/// as when a group's role without members keeps a row.
/// </param>
internal sealed record ListView(
    IReadOnlyList<ListColumn> Columns,
    IReadOnlyList<IReadOnlyList<Line>> Rows,
    string Noun,
    string? Plural = null,
    int? Count = null)
{
    private const int ColumnGap = 2;

    /// <summary>The count line, such as <c>3 playtests</c>, or the empty state.</summary>
    internal string Caption => (Count ?? Rows.Count) switch
    {
        0 => $"No {PluralNoun} found.",
        1 => $"1 {Noun}",
        var count => string.Create(CultureInfo.InvariantCulture, $"{count} {PluralNoun}"),
    };

    private string PluralNoun => Plural ?? Nouns.Plural(Noun);

    /// <summary>The list as a Spectre.Console renderable.</summary>
    internal IRenderable ToRenderable(bool unicode)
    {
        var caption = Line.Styled(Caption, StyleNames.TableCaption).ToRenderable(unicode);
        return Rows.Count == 0 ? caption : new Rows(new Fitted(this, unicode), Text.Empty, caption);
    }

    /// <summary>
    /// The widths of the columns on a terminal: each as wide as its widest cell, up to its maximum
    /// unless it holds IDs, then, while the row is wider than <paramref name="available"/>, the
    /// widest column one cell narrower. A column is never cut narrower than its heading, and a
    /// column of IDs is never cut, so the row can still be wider than <paramref name="available"/>.
    /// </summary>
    internal int[] Widths(int available, bool unicode)
    {
        var natural = NaturalWidths(unicode);
        var widths = Columns
            .Select((column, index) => column.IsId ? natural[index] : Math.Min(column.MaximumWidth, natural[index]))
            .ToArray();
        var narrowest = Columns
            .Select((column, index) => column.IsId ? widths[index] : DisplayWidth.Measure(column.Header))
            .ToArray();
        while (RowWidth(widths) > available)
        {
            var widest = -1;
            for (var index = 0; index < widths.Length; index++)
            {
                if (widths[index] > narrowest[index] && (widest < 0 || widths[index] > widths[widest]))
                {
                    widest = index;
                }
            }

            if (widest < 0)
            {
                break;
            }

            widths[widest]--;
        }

        return widths;
    }

    // Each column as wide as its widest cell, or its heading.
    private int[] NaturalWidths(bool unicode) =>
    [
        .. Columns.Select((column, index) => Rows
            .Select(row => DisplayWidth.Measure(row[index].ToPlainText(unicode)))
            .Append(DisplayWidth.Measure(column.Header))
            .Max()),
    ];

    private static int RowWidth(int[] widths) => widths.Sum() + (ColumnGap * Math.Max(0, widths.Length - 1));

    // Lays the list out for the width it's given when it's rendered: fitted to a terminal, or
    // written whole when its IDs don't fit the terminal or it isn't going to one.
    private sealed class Fitted(ListView list, bool unicode) : Renderable
    {
        protected override Measurement Measure(RenderOptions options, int maxWidth) =>
            Layout(options, maxWidth).Measure(options, maxWidth);

        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
            Layout(options, maxWidth).Render(options, maxWidth);

        private IRenderable Layout(RenderOptions options, int maxWidth)
        {
            if (TerminalStream.HasWidth(options))
            {
                var widths = list.Widths(maxWidth, unicode);
                if (RowWidth(widths) <= maxWidth)
                {
                    return Build(widths);
                }
            }

            return new Whole(list, list.NaturalWidths(unicode), unicode);
        }

        private Table Build(int[] widths)
        {
            var table = new Table().Border(TableBorder.None).ShowHeaders();
            foreach (var (column, index) in list.Columns.Select((column, index) => (column, index)))
            {
                table.AddColumn(new TableColumn(Line.Styled(column.Header, StyleNames.TableHeader).ToRenderable(unicode))
                    .NoWrap()
                    .Width(widths[index])
                    .Padding(0, 0, index == list.Columns.Count - 1 ? 0 : ColumnGap, 0));
            }

            foreach (var row in list.Rows)
            {
                table.AddRow([.. row.Select((cell, index) => Cut(cell, widths[index], unicode))]);
            }

            return table;
        }
    }

    // The headings and each row on one line, at the columns' full widths, whatever the width, so
    // the terminal wraps a row too wide for it rather than the list breaking a cell.
    private sealed class Whole(ListView list, int[] widths, bool unicode) : Renderable
    {
        protected override Measurement Measure(RenderOptions options, int maxWidth) =>
            new(Math.Min(RowWidth(widths), maxWidth), RowWidth(widths));

        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            IReadOnlyList<Line> headings = [.. list.Columns.Select(column => Line.Styled(column.Header, StyleNames.TableHeader))];
            foreach (var cells in list.Rows.Prepend(headings))
            {
                for (var index = 0; index < cells.Count; index++)
                {
                    var segments = ((IRenderable)cells[index].ToRenderable(unicode))
                        .Render(options, int.MaxValue)
                        .Where(segment => !segment.IsLineBreak)
                        .ToList();
                    foreach (var segment in segments)
                    {
                        yield return segment;
                    }

                    var padding = index == cells.Count - 1 ? 0 : widths[index] + ColumnGap - Segment.CellCount(segments);
                    if (padding > 0)
                    {
                        yield return new Segment(new string(' ', padding));
                    }
                }

                yield return Segment.LineBreak;
            }
        }
    }

    // Cut by cells and grapheme clusters, the same way the table format is.
    private static IRenderable Cut(Line cell, int width, bool unicode)
    {
        var text = cell.ToPlainText(unicode);
        var ellipsis = Symbols.Ellipsis.Text(unicode);
        var cut = TableFormatter.Truncate(text, width, ellipsis);
        if (cut != text && cut.EndsWith(" " + ellipsis, StringComparison.Ordinal))
        {
            cut = cut[..^(ellipsis.Length + 1)].TrimEnd() + ellipsis;
        }

        return cut == text
            ? cell.ToRenderable(unicode)
            : Line.Styled(cut, cell.FirstOrDefault().Style ?? StyleNames.TableCell).ToRenderable(unicode);
    }
}

/// <summary>English plurals for the nouns lists and counts name.</summary>
internal static class Nouns
{
    /// <summary>
    /// The regular plural of <paramref name="noun"/>: <c>sandbox</c> to <c>sandboxes</c>,
    /// <c>relying party</c> to <c>relying parties</c>, and otherwise an added <c>s</c>.
    /// </summary>
    internal static string Plural(string noun) =>
        noun.EndsWith('s') || noun.EndsWith('x') || noun.EndsWith("ch", StringComparison.Ordinal) || noun.EndsWith("sh", StringComparison.Ordinal)
            ? noun + "es"
            : noun.Length > 1 && noun.EndsWith('y') && !"aeiou".Contains(noun[^2], StringComparison.Ordinal)
                ? noun[..^1] + "ies"
                : noun + "s";
}
