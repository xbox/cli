// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace XboxDevCLI.Terminal;

/// <summary>
/// A symbol terminal output uses, with the ASCII it falls back to on a console that can't show
/// it, such as one on a legacy code page.
/// </summary>
internal sealed record Glyph(string Unicode, string Ascii, string Style)
{
    /// <summary>A note beside the steps, such as where a value came from or what to run next.</summary>
    internal static Glyph Info { get; } = new("·", "-", StyleNames.StatusInfo);

    /// <summary>A step that passed, or a part of the change that's settled, such as the game it acts on.</summary>
    internal static Glyph Done { get; } = new("✓", "+", StyleNames.StatusDone);

    /// <summary>A question waiting for an answer.</summary>
    internal static Glyph Ask { get; } = new("?", "?", StyleNames.StatusAsk);

    /// <summary>The state an operation ended in, which heads its result.</summary>
    internal static Glyph Outcome { get; } = new("●", "*", StyleNames.StatusOutcome);

    /// <summary>The head of a download's result, in place of <see cref="Outcome"/>.</summary>
    internal static Glyph Download { get; } = new("↓", "v", StyleNames.StatusOutcome);

    /// <summary>The head of an upload's result, in place of <see cref="Outcome"/>.</summary>
    internal static Glyph Upload { get; } = new("↑", "^", StyleNames.StatusOutcome);

    /// <summary>A step that passed with something to review.</summary>
    internal static Glyph Warning { get; } = new("!", "!", StyleNames.StatusWarning);

    /// <summary>A step that failed.</summary>
    internal static Glyph Failed { get; } = new("✗", "x", StyleNames.StatusFailed);

    /// <summary>The spinner's frames, in order.</summary>
    internal static IReadOnlyList<Glyph> Spinner { get; } =
    [
        .. new[] { "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏" }
            .Zip(new[] { "|", "/", "-", "\\", "|", "/", "-", "\\", "|", "/" })
            .Select(frame => new Glyph(frame.First, frame.Second, StyleNames.StatusSpinner)),
    ];

    /// <summary>The text to show for this glyph.</summary>
    internal string Text(bool unicode) => unicode ? Unicode : Ascii;
}

/// <summary>Symbols used inside a value rather than as a row's status.</summary>
internal static class Symbols
{
    /// <summary>A range or a sequence of states, as in <c>Dec 4 → Dec 18</c>.</summary>
    internal static Glyph Arrow { get; } = new("→", "->", StyleNames.GridValue);

    /// <summary>Separates items within one value, as in <c>Draft · 2 audiences</c>.</summary>
    internal static Glyph Separator { get; } = new("·", "-", StyleNames.GridValue);

    /// <summary>Text cut short, or an activity still going.</summary>
    internal static Glyph Ellipsis { get; } = new("…", "...", StyleNames.GridValue);
}
