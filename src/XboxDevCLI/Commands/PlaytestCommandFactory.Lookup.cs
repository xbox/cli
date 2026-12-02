// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static partial class PlaytestCommandFactory
{
    private const string PlaytestDescription = "The playtest's ID or name, as shown by 'xbox playtest list'.";

    private const string PlaytestNameHelp =
        "Select a playtest by its ID or by its whole name, ignoring case. When more than one of the game's "
        + "playtests has that name, the command lists them and fails without changing anything; pass the ID instead.";

    // Anything that parses as a GUID is an ID; anything else is a name.
    private static bool IsPlaytestName(string value) => !Guid.TryParse(value.Trim(), out _);

    private static Argument<string> CreatePlaytestArgument()
    {
        var argument = new Argument<string>("playtest") { Description = PlaytestDescription };
        argument.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && CheckPlaytest(result.Tokens[0].Value, "The playtest") is { } error)
            {
                result.AddError(error);
            }
        });
        return argument;
    }

    private static string? CheckPlaytest(string value, string subject) =>
        string.IsNullOrWhiteSpace(value)
            ? $"{subject} can't be empty. Pass a playtest's ID or name, as shown by 'xbox playtest list'."
            : !IsPlaytestName(value) && !IsPlaytestId(value)
                ? $"Invalid playtest ID '{value.Trim()}'. {PlaytestIdFormat}"
                : null;

    /// <summary>A playtest a command targets: its ID, and its name when it was named by its name.</summary>
    private sealed record PlaytestTarget(string Id, string? Name);

    /// <summary>
    /// Finds the playtests a command names, by ID or by name. The game's playtests are read once, for
    /// the first name, however many names it finds. An ID is used as it is, without a request.
    /// </summary>
    private sealed class PlaytestFinder(
        XboxPartnerClient client, string url, string sellerId, string storeId, bool showProgress = true)
    {
        private JsonElement[]? _playtests;

        public async Task<PlaytestTarget> FindAsync(string value, CancellationToken cancellationToken)
        {
            var target = value.Trim();
            if (!IsPlaytestName(target))
            {
                return new PlaytestTarget(target, null);
            }

            _playtests ??= await ReadAsync(cancellationToken);
            var matches = _playtests
                .Where(playtest => string.Equals(
                    ReadString(playtest, "name")?.Trim(), target, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count != 1)
            {
                throw new PlaytestNameException(target, matches);
            }

            // The ID goes into the request's path, so it must be one.
            return ReadString(matches[0], "playtestId") is { } id && IsPlaytestId(id)
                ? new PlaytestTarget(id, ReadString(matches[0], "name"))
                : throw new InvalidOperationException(
                    $"The playtest named \"{XboxPartnerCommandSupport.ForTerminal(target)}\" was listed without a valid ID.");
        }

        private async Task<JsonElement[]> ReadAsync(CancellationToken cancellationToken)
        {
            string json;
            using (var progress = new ListProgress("Finding playtest", Console.Error, showProgress && ProgressLine.StderrIsTerminal))
            {
                json = await client.ListPlaytestsAsync(url, sellerId, storeId, cancellationToken, progress.PageRead);
            }

            using var document = JsonDocument.Parse(json);
            return [.. document.RootElement.GetProperty("playtests").EnumerateArray().Select(playtest => playtest.Clone())];
        }
    }

    // "✓ Playtest   First Look   11111111-…", for a playtest found by its name, so the reader sees which one it is.
    private static void WriteFound(StepLog log, string label, PlaytestTarget? target)
    {
        if (target?.Name is { } name)
        {
            log.Write(StatusRow.Done(label, Line.Plain(name).In(StyleNames.GridValueSubject), target.Id));
        }
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>A name that matched no playtest of the game, or more than one.</summary>
    private sealed class PlaytestNameException(string name, IReadOnlyList<JsonElement> matches)
        : Exception(matches.Count == 0
            ? $"The game has no playtest named \"{name}\"."
            : $"{matches.Count} playtests of the game are named \"{name}\".")
    {
        /// <summary>
        /// The failure as rows: that nothing has the name, with <paramref name="listCommand"/> to see what
        /// does, or that several playtests have it, with a row for each.
        /// </summary>
        public IEnumerable<StatusRow> Rows(string listCommand)
        {
            var quoted = $"\"{XboxPartnerCommandSupport.ForTerminal(name)}\"";
            if (matches.Count == 0)
            {
                return ErrorWriter.MessageRows(
                    $"The game has no playtest named {quoted}. To see its playtests, run: {listCommand}");
            }

            return
            [
                .. ErrorWriter.MessageRows(
                    $"{matches.Count} playtests are named {quoted}. Pass the ID of the playtest you want."),
                .. matches.Select(match => PlaytestTerminalViews.Match(match, name)),
            ];
        }
    }
}
