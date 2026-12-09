// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using XboxDevCLI.Output;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// The rules a command follows when it finds something by name, such as a build or a playtest:
/// a name matches when it's the whole name, ignoring case and surrounding spaces, and a name that
/// matches nothing or several things fails with the same wording everywhere.
/// </summary>
internal static class NameMatch
{
    /// <summary>Whether <paramref name="candidate"/>'s name is <paramref name="name"/>, which is already trimmed.</summary>
    public static bool Is(string? candidate, string name) =>
        string.Equals(candidate?.Trim(), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The failure for a name that matched no item, or several: "The game has no playtest named
    /// "x". To see its playtests, run: …", or "2 playtests are named "x". Pass the ID of the one
    /// you want." followed by <paramref name="matchRows"/>.
    /// </summary>
    /// <param name="owner">What holds the items, such as "game" or "title".</param>
    /// <param name="noun">One item, such as "playtest".</param>
    /// <param name="name">The name that was looked up.</param>
    /// <param name="matchCount">How many items have the name.</param>
    /// <param name="listCommand">The command that lists the items.</param>
    /// <param name="matchRows">A row for each item that has the name.</param>
    public static IEnumerable<StatusRow> FailureRows(
        string owner, string noun, string name, int matchCount, string listCommand, IEnumerable<StatusRow> matchRows)
    {
        var quoted = $"\"{TerminalText.SingleLine(name)}\"";
        return matchCount == 0
            ? ErrorWriter.MessageRows(
                $"The {owner} has no {noun} named {quoted}. To see its {Nouns.Plural(noun)}, run: {listCommand}")
            : [
                .. ErrorWriter.MessageRows(
                    $"{matchCount} {Nouns.Plural(noun)} are named {quoted}. Pass the ID of the one you want."),
                .. matchRows,
            ];
    }
}
