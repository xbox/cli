// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>How <c>xbox playtest</c> shows playtests in the terminal format.</summary>
internal static class PlaytestTerminalViews
{
    /// <summary>The playtests of a game, a row each.</summary>
    internal static TerminalView List { get; } = TerminalView.Collection(
        "playtests",
        "playtest",
        TerminalColumn.Of("NAME", "name", 32),
        TerminalColumn.Of("STATUS", "status", 16),
        new TerminalColumn("WINDOW", playtest => Window(playtest, times: false).Range, 40),
        TerminalColumn.Of("PLAYTEST ID", "playtestId", 36));

    /// <summary>One playtest, as labeled fields.</summary>
    internal static TerminalView Get { get; } = TerminalView.Rows(context => Fields(context.Payload, name: true));

    /// <summary>The fields that differ from the last published version, a row each.</summary>
    internal static TerminalView Diff { get; } = TerminalView.List(PlaytestTableViews.Diff, "changed field");

    /// <summary>A created playtest: what it is, then its fields.</summary>
    internal static TerminalView Created { get; } = Changed("Created");

    /// <summary>An updated playtest: what it is now, then its fields.</summary>
    internal static TerminalView Updated { get; } = Changed("Updated");

    // In the step layout, so the Next row that follows a created playtest lines up with it.
    private static TerminalView Changed(string change) => TerminalView.Outcome(
        context => StatusRow.Done(change, Name(context.Payload).In(StyleNames.GridValueSubject), Summary(context.Payload)),
        context => Fields(context.Payload, name: false, etag: false),
        GridLayout.Steps);

    /// <summary>
    /// A playtest's fields: its name and status when <paramref name="name"/> is set, then its
    /// window, audiences, packages, ID, and, when <paramref name="etag"/> is set, its ETag.
    /// </summary>
    internal static IEnumerable<StatusRow> Fields(JsonElement playtest, bool name, bool etag = true)
    {
        var details = Details(playtest);
        if (name)
        {
            yield return StatusRow.Field("Name", TerminalValues.Text(details, "name").In(StyleNames.GridValueSubject));
            yield return StatusRow.Field("Status", TerminalValues.Text(details, "status"), TerminalValues.Text(details, "type"));
        }

        var (range, length) = Window(details);
        yield return StatusRow.Field("Window", range, length);
        yield return StatusRow.Field("Audiences", Audiences(playtest));
        yield return StatusRow.Field("Packages", Packages(playtest));
        yield return StatusRow.Field("Playtest ID", TerminalValues.Text(details, "playtestId"));
        if (etag && TerminalValues.Read(playtest, "etag") is { ValueKind: JsonValueKind.String } value)
        {
            yield return StatusRow.Field("ETag", TerminalValues.Text(value));
        }
    }

    /// <summary>What a playtest is, in a few words: its status and how many audiences it has, as in <c>Draft · 2 audiences</c>.</summary>
    internal static Line Summary(JsonElement playtest) =>
        Line.Join([TerminalValues.Text(Details(playtest), "status"), HasAudiences(playtest) ? Audiences(playtest) : null]);

    private static bool HasAudiences(JsonElement playtest) =>
        TerminalValues.Read(playtest, "audiences.audienceIds") is { ValueKind: JsonValueKind.Array };

    /// <summary>
    /// One of the playtests a name matched, from <c>playtest list</c>: its ID, then its status and window,
    /// led by its name when that's spelled differently from <paramref name="typed"/>, so each row can be told apart.
    /// </summary>
    internal static StatusRow Match(JsonElement playtest, string typed) => StatusRow.Field(
        "Playtest",
        TerminalValues.Text(playtest, "playtestId"),
        Line.Join(
        [
            String(playtest, "name") is { } name && !string.Equals(name.Trim(), typed, StringComparison.Ordinal)
                ? TerminalValues.Text(playtest, "name")
                : null,
            TerminalValues.Text(playtest, "status"),
            Window(playtest, times: false).Range,
        ]));

    /// <summary>The playtest's name.</summary>
    internal static Line Name(JsonElement playtest) => TerminalValues.Text(Details(playtest), "name");

    private static JsonElement Details(JsonElement playtest) =>
        TerminalValues.Read(playtest, "details") is { ValueKind: JsonValueKind.Object } details ? details : playtest;

    // A list shows the dates only, to fit; a playtest's own view shows the times too.
    private static (Line Range, Line Detail) Window(JsonElement details, bool times = true) =>
        String(details, "startDate") is null && String(details, "endDate") is null
            ? (TerminalValues.Missing, Line.Empty)
            : TerminalValues.DateRange(String(details, "startDate"), String(details, "endDate"), times);

    private static Line Audiences(JsonElement playtest) =>
        TerminalValues.Read(playtest, "audiences.audienceIds") is { ValueKind: JsonValueKind.Array } ids
            ? TerminalValues.Count(ids.GetArrayLength(), "audience")
            : TerminalValues.Missing;

    private static Line Packages(JsonElement playtest)
    {
        if (TerminalValues.Read(playtest, "packages.packages") is not { ValueKind: JsonValueKind.Array } packages
            || packages.GetArrayLength() == 0)
        {
            return TerminalValues.Missing;
        }

        return Line.Join(packages.EnumerateArray().Select(package => (Line?)TerminalValues.Text(package, "platform")));
    }

    private static string? String(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
