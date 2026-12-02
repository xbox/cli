// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using XboxDevCLI.Output;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// <c>game list --details</c> and <c>game get --details</c>: every field of each game, a game at a
/// time, ordered by XBOX title ID and then name, and how many games there are.
/// </summary>
internal static class XboxPartnerGameDetailsFormatter
{
    /// <summary>Writes the games in <paramref name="responseBody"/> to <paramref name="stdout"/>.</summary>
    internal static void Write(string responseBody, TextWriter stdout)
    {
        var details = Format(responseBody);
        var stream = TerminalStream.For(stdout);
        if (details.Rows.Count > 0)
        {
            stream.Write(new StatusGrid(details.Rows).ToRenderable(stream.Unicode));
        }

        if (details.Caption is { } caption)
        {
            if (details.Rows.Count > 0)
            {
                stream.WriteLine();
            }

            stream.WriteLine(Line.Styled(caption, StyleNames.TableCaption));
        }
    }

    /// <summary>Each game's fields, with an empty row between games, and, unless there's one, the line that counts them.</summary>
    internal static DetailsFormatResult Format(string responseBody)
    {
        using var document = XboxPartnerCommandSupport.ParseGameResponse(responseBody);
        var games = document.RootElement
            .GetProperty("games")
            .EnumerateArray()
            .OrderBy(game => XboxPartnerTableFormatter.ReadTitleId(game) ?? "-", StringComparer.OrdinalIgnoreCase)
            .ThenBy(game => ReadDisplayValue(game, "name"), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var list = new ListView([], [.. games.Select(_ => (IReadOnlyList<Line>)[])], "game");

        List<StatusRow> rows = [];
        foreach (var game in games)
        {
            if (rows.Count > 0)
            {
                rows.Add(StatusRow.Field(string.Empty, Line.Empty));
            }

            rows.Add(StatusRow.Field("Name", Line.Plain(ReadDisplayValue(game, "name")).In(StyleNames.GridValueSubject)));
            rows.Add(StatusRow.Field("Title ID", XboxPartnerTableFormatter.ReadTitleId(game) ?? "-"));
            rows.Add(StatusRow.Field("Store ID", ReadDisplayValue(game, "storeId")));
            rows.Add(StatusRow.Field("SCID", ReadDisplayValue(game, "SCID")));
            rows.Add(StatusRow.Field("Dev sandbox", ReadDisplayValue(game, "primaryDevelopmentSandbox")));
            rows.Add(StatusRow.Field("Package name", ReadDisplayValue(game, "packageIdentityName")));
            rows.Add(StatusRow.Field("Publisher", ReadDisplayValue(game, "packageIdentityPublisher")));
            rows.Add(StatusRow.Field("Family name", ReadDisplayValue(game, "packageFamilyName")));
            rows.Add(StatusRow.Field("MSA app ID", ReadDisplayValue(game, "msaAppId")));
        }

        return new(rows, games.Length == 1 ? null : list.Caption);
    }

    private static string ReadDisplayValue(JsonElement game, string propertyName)
    {
        var value = TableFormatter.NormalizeCell(
            XboxPartnerCommandSupport.ReadString(game, propertyName)).Trim();
        return value.Length == 0 ? "-" : value;
    }

    /// <param name="Rows">Each game's fields.</param>
    /// <param name="Caption">The line that counts the games, or says there are none; none for one game, which its fields show.</param>
    internal sealed record DetailsFormatResult(IReadOnlyList<StatusRow> Rows, string? Caption);
}
