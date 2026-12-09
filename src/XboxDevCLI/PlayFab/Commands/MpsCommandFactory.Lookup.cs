// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using XboxDevCLI.Commands;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Generated.Multiplayer;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.PlayFab.Commands;

internal static partial class MpsCommandFactory
{
    private const string GetBuildPath = "/MultiplayerServer/GetBuild";

    /// <summary>
    /// Turns the names given to <c>--build</c> and <c>--alias</c> into IDs, and fills
    /// <c>--region</c> with the build's region when it runs in only one. A value that parses as a
    /// GUID is an ID, and is used as given. Each value it fills is written on stderr.
    /// </summary>
    /// <param name="client">The client the command sends its request with.</param>
    /// <param name="apiPath">The command's API path.</param>
    /// <param name="body">The request body with the named options merged in.</param>
    /// <param name="fields">The fields the named options set.</param>
    /// <param name="recoveryOptions">The options, each with a leading space, that make the list command a failure suggests reach the same title.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    /// <exception cref="RequestFieldException">A name matched no build or alias, or several, or the build runs in several regions.</exception>

    internal static async Task<IReadOnlyList<Program.RequestField>> ResolveNamedFieldsAsync(
        PlayFabApiClient client,
        string apiPath,
        string body,
        IReadOnlyList<Program.RequestField> fields,
        string recoveryOptions,
        CancellationToken cancellationToken)
    {
        var log = StepLog.Start();
        var resolved = new List<Program.RequestField>(fields.Count + 1);
        JsonObject? build = null;
        string? buildId = null;
        foreach (var field in fields)
        {
            var value = field.Value.Trim();
            if (NamedLists.TryGetValue(field.Option, out var list) && !Guid.TryParse(value, out _))
            {
                var match = await FindByNameAsync(client, list, value, recoveryOptions, cancellationToken).ConfigureAwait(false);
                var id = Text(match, list.IdField)!;
                var name = Text(match, list.NameField)!;

                // A destructive command's question shows the name, so it doesn't get a row here too.
                if (!DestructiveOperations.IsDestructive(apiPath))
                {
                    log.Write(StatusRow.Done(
                        list.Label, Line.Plain(name).In(StyleNames.GridValueSubject), id));
                }

                resolved.Add(field with { Value = id, Name = name });
                if (field.Option == "--build")
                {
                    build = match;
                }
            }
            else
            {
                resolved.Add(field);
            }

            if (field.Option == "--build")
            {
                buildId = resolved[^1].Value;
            }
        }

        if (buildId is not null && UnsetRegion(apiPath, body) is { } region)
        {
            build ??= Data(await client.CallApiAsync(
                GetBuildPath,
                new JsonObject { [nameof(GetBuildRequest.BuildId)] = buildId }.ToJsonString(),
                cancellationToken).ConfigureAwait(false))!;
            var regions = Regions(build);
            if (regions.Count != 1)
            {
                throw new RequestFieldException(ErrorWriter.MessageRows(
                    $"The build runs in {regions.Count} regions: {string.Join(", ", regions.Select(TerminalText.SingleLine))}. " +
                    "Pass one with --region."));
            }

            log.Write(StatusRow.Info("Region", regions[0], "the build's only region"));
            resolved.Add(new Program.RequestField(region.Option, region.Field, regions[0]));
        }

        return resolved;
    }

    /// <summary>
    /// The command's <c>--region</c> field, when its request doesn't set it. A destructive command
    /// never gets a default, because the region names what it removes.
    /// </summary>
    private static NamedField? UnsetRegion(string apiPath, string body) =>
        !DestructiveOperations.IsDestructive(apiPath)
        && NamedFields.GetValueOrDefault(apiPath)?.FirstOrDefault(named => named.Option == "--region") is { } region
        && JsonNode.Parse(body) is JsonObject request
        && !request.Any(property => string.Equals(property.Key, region.Field, StringComparison.OrdinalIgnoreCase))
            ? region
            : null;

    /// <summary>A list a name is looked up in.</summary>
    private sealed record NamedList(
        string Label, string Noun, string ApiPath, string ItemsField, string IdField, string NameField)
    {
        public string ListCommand => $"{CliIdentity.CommandName} playfab mps {Noun} list";
    }

    /// <summary>The list each option that takes a name looks it up in.</summary>
    private static readonly IReadOnlyDictionary<string, NamedList> NamedLists = new Dictionary<string, NamedList>
    {
        ["--build"] = new(
            "Build",
            "build",
            "/MultiplayerServer/ListBuildSummariesV2",
            nameof(ListBuildSummariesResponse.BuildSummaries),
            nameof(BuildSummary.BuildId),
            nameof(BuildSummary.BuildName)),
        ["--alias"] = new(
            "Alias",
            "build alias",
            "/MultiplayerServer/ListBuildAliases",
            nameof(ListBuildAliasesResponse.BuildAliases),
            nameof(BuildAliasDetailsResponse.AliasId),
            nameof(BuildAliasDetailsResponse.AliasName)),
    };

    /// <summary>
    /// Reads every page of <paramref name="list"/> and returns the one item named
    /// <paramref name="name"/>, as <see cref="NameMatch"/> matches names.
    /// </summary>
    private static async Task<JsonObject> FindByNameAsync(
        PlayFabApiClient client, NamedList list, string name, string recoveryOptions, CancellationToken cancellationToken)
    {
        var matches = new List<JsonObject>();
        using (var progress = ListProgress.Start($"Finding {list.Noun}"))
        {
            string? skipToken = null;
            do
            {
                var request = new JsonObject();
                if (skipToken is not null)
                {
                    request[nameof(ListBuildSummariesRequest.SkipToken)] = skipToken;
                }

                var data = Data(await client.CallApiAsync(list.ApiPath, request.ToJsonString(), cancellationToken)
                    .ConfigureAwait(false));
                var items = (data?[list.ItemsField] as JsonArray ?? []).OfType<JsonObject>().ToList();
                progress.PageRead(items.Count);
                matches.AddRange(items.Where(item => NameMatch.Is(Text(item, list.NameField), name)));
                skipToken = Text(data, nameof(ListBuildSummariesResponse.SkipToken));
            }
            while (!string.IsNullOrEmpty(skipToken));
        }

        return matches.Count == 1
            ? matches[0]
            : throw new RequestFieldException(NameMatch.FailureRows(
                "title",
                list.Noun,
                name,
                matches.Count,
                list.ListCommand + recoveryOptions,
                matches.Select(match => StatusRow.Field(list.Label, Text(match, list.IdField)))));
    }

    // Read as text, not as the generated AzureRegion enum, which fails on a region added after it.
    private static List<string> Regions(JsonObject build) =>
        [.. (build[nameof(GetBuildResponse.RegionConfigurations)] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(region => Text(region, nameof(BuildRegion.Region)))
            .OfType<string>()];

    private static JsonObject? Data(string response) => JsonNode.Parse(response)?["data"] as JsonObject;

    private static string? Text(JsonObject? item, string field) =>
        item?[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>
/// A request field the CLI couldn't fill in, such as a name that matched nothing, written as
/// rows: the message, then any rows that help the reader choose.
/// </summary>
internal sealed class RequestFieldException(IEnumerable<StatusRow> rows) : Exception
{
    /// <summary>The failure as rows.</summary>
    public IEnumerable<StatusRow> Rows { get; } = [.. rows];
}