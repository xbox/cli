// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections;
using Spectre.Console;
using Spectre.Console.Rendering;
using XboxDevCLI.Output;

namespace XboxDevCLI.Terminal;

/// <summary>One run of text in one named style.</summary>
/// <param name="Text">The text, already made safe for a terminal.</param>
/// <param name="Style">One of the <see cref="StyleNames"/>.</param>
/// <param name="Ascii">What to show instead on a console that can't show Unicode, for a glyph.</param>
internal readonly record struct Span(string Text, string Style, string? Ascii = null)
{
    internal string Resolve(bool unicode) => unicode || Ascii is null ? Text : Ascii;
}

/// <summary>
/// One line of styled text: a value, a label, or a detail. Text from a service or a user is
/// literal, never markup, and has its control characters removed when the line is made.
/// </summary>
internal sealed class Line : IEnumerable<Span>
{
    private readonly IReadOnlyList<Span> _spans;

    private Line(IReadOnlyList<Span> spans) => _spans = spans;

    internal static Line Empty { get; } = new([]);

    internal bool IsEmpty => _spans.All(span => span.Text.Length == 0);

    /// <summary>Text in the style of a row's value.</summary>
    internal static Line Plain(string? text) => Styled(text, StyleNames.GridValue);

    /// <summary>Text in the named style.</summary>
    internal static Line Styled(string? text, string style) =>
        new([new Span(TerminalText.SingleLine(text), style)]);

    /// <summary>A glyph in its own style, falling back to its ASCII form when needed.</summary>
    internal static Line Of(Glyph glyph) => new([new Span(glyph.Unicode, glyph.Style, glyph.Ascii)]);

    public static implicit operator Line(string? text) => Plain(text);

    /// <summary>This line followed by <paramref name="other"/>.</summary>
    internal Line Then(Line other) => new([.. _spans, .. other._spans]);

    /// <summary>This line followed by <paramref name="text"/> in the named style.</summary>
    internal Line Then(string? text, string style) => Then(Styled(text, style));

    /// <summary>This line in <paramref name="style"/>, keeping glyph fallbacks.</summary>
    internal Line In(string style) => new([.. _spans.Select(span => span with { Style = style })]);

    /// <summary>The non-empty <paramref name="parts"/> separated by a dot, as in <c>Draft · 2 audiences</c>.</summary>
    internal static Line Join(IEnumerable<Line?> parts) => Join(parts, Symbols.Separator);

    /// <summary>The non-empty <paramref name="parts"/> separated by <paramref name="separator"/>.</summary>
    internal static Line Join(IEnumerable<Line?> parts, Glyph separator)
    {
        var line = Empty;
        foreach (var part in parts.Where(part => part is { IsEmpty: false }))
        {
            line = line.IsEmpty ? part! : line.Then(" ").Then(Of(separator)).Then(" ").Then(part!);
        }

        return line;
    }

    /// <summary>A range or a change of state, as in <c>Dec 4 → Dec 18</c>.</summary>
    internal static Line Range(Line from, Line to) =>
        from.Then(" ").Then(Of(Symbols.Arrow)).Then(" ").Then(to);

    /// <summary>The line's text without styles.</summary>
    internal string ToPlainText(bool unicode = true) => string.Concat(_spans.Select(span => span.Resolve(unicode)));

    /// <summary>The line as a Spectre.Console renderable.</summary>
    /// <param name="unicode">Whether to show glyphs, or their ASCII forms.</param>
    /// <param name="justify">How to align the text in its column.</param>
    /// <param name="ellipsis">
    /// Whether text too wide for its column is cut short with an ellipsis, as a list's cells are,
    /// rather than wrapped onto the next line.
    /// </param>
    internal IRenderable ToRenderable(bool unicode, Justify justify = Justify.Left, bool ellipsis = false)
    {
        var paragraph = new Paragraph { Justification = justify, Overflow = ellipsis ? Overflow.Ellipsis : Overflow.Fold };
        foreach (var span in _spans)
        {
            paragraph.Append(span.Resolve(unicode), TerminalTheme.Get(span.Style));
        }

        return paragraph;
    }

    /// <summary>
    /// The line as prose: wrapped between words at the edge of its column, or written whole when
    /// wrapping would break a word, such as an ID, or a command, so either copies whole.
    /// </summary>
    internal IRenderable ToProse(bool unicode) => new Prose(this, unicode);

    public IEnumerator<Span> GetEnumerator() => _spans.GetEnumerator();

    private sealed class Prose(Line line, bool unicode) : Renderable
    {
        protected override Measurement Measure(RenderOptions options, int maxWidth)
        {
            var width = DisplayWidth.Measure(line.ToPlainText(unicode));
            return new Measurement(Math.Min(width, maxWidth), width);
        }

        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var text = line.ToPlainText(unicode);
            var whole = DisplayWidth.Measure(text) <= maxWidth
                || text.Contains(CliIdentity.CommandName + " ", StringComparison.Ordinal)
                || text.Split(' ').Any(word => DisplayWidth.Measure(word) > maxWidth);
            return ((IRenderable)line.ToRenderable(unicode)).Render(options, whole ? int.MaxValue : maxWidth);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
