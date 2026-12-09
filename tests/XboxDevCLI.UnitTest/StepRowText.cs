// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// The text of the rows a command writes: reads the step rows on stderr, so a test can find a row
/// by its cells, and builds the lines a test expects.
/// </summary>
internal static partial class StepRowText
{
    /// <summary><paramref name="lines"/>, each ending with a line break, as a command writes its rows.</summary>
    internal static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));

    /// <summary>
    /// <paramref name="text"/> with each line's indentation removed and its columns separated by
    /// <c> | </c>, as in <c>✓ Publish | Started | job 11111111-2222-3333-4444-555555555555</c>.
    /// </summary>
    internal static string Flat(string text) =>
        string.Join('\n', FlatLines(text));

    /// <summary>The lines of <see cref="Flat"/>, without empty ones.</summary>
    internal static string[] FlatLines(string text) =>
    [
        .. text.ReplaceLineEndings("\n").Split('\n')
            .Select(line => Columns().Replace(line.Trim(), " | "))
            .Where(line => line.Length > 0),
    ];

    /// <summary>Asserts that step <paramref name="label"/> settled as an unknown outcome, and never as failed.</summary>
    internal static void AssertOutcomeUnknown(string text, string label)
    {
        string[] rows = SettledRows(text);
        Assert.Contains($"! {label} | Outcome unknown", rows);
        Assert.DoesNotContain($"✗ {label} | Failed", rows);
    }

    /// <summary>Asserts that step <paramref name="label"/> settled as failed, and not as an unknown outcome.</summary>
    internal static void AssertFailed(string text, string label)
    {
        string[] rows = SettledRows(text);
        Assert.Contains($"✗ {label} | Failed", rows);
        Assert.DoesNotContain($"! {label} | Outcome unknown", rows);
    }

    // The rows of FlatLines without the elapsed time a step that takes a second or more ends with.
    private static string[] SettledRows(string text) =>
        [.. FlatLines(text).Select(row => Elapsed().Replace(row, string.Empty))];

    [GeneratedRegex(" {2,}")]
    private static partial Regex Columns();

    [GeneratedRegex(@" \| \[[^\]]+\]$")]
    private static partial Regex Elapsed();
}
