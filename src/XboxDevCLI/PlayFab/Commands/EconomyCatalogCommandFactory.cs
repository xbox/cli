// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Generated.Economy;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the <c>playfab economy catalog</c> command group: reading a title's Economy v2 catalog.
/// The verbs wrap the read-only <c>/Catalog/*</c> endpoints and call them as the title:
/// <list type="bullet">
///   <item><c>item get</c> — <c>GetItem</c>, by ID or alternate ID.</item>
///   <item><c>item search</c> — <c>SearchItems</c> (paged, optional <c>--search</c>/<c>--filter</c>/<c>--order-by</c>).</item>
///   <item><c>item status</c> — <c>GetItemPublishStatus</c>.</item>
///   <item><c>draft list</c> — <c>GetEntityDraftItems</c> (paged, optional <c>--filter</c>).</item>
///   <item><c>draft get</c> — <c>GetDraftItem</c>, by ID or alternate ID.</item>
/// </list>
/// </summary>
internal static class EconomyCatalogCommandFactory
{
    internal const string GetItemPath = "/Catalog/GetItem";
    internal const string SearchItemsPath = "/Catalog/SearchItems";
    internal const string GetItemPublishStatusPath = "/Catalog/GetItemPublishStatus";
    internal const string GetEntityDraftItemsPath = "/Catalog/GetEntityDraftItems";
    internal const string GetDraftItemPath = "/Catalog/GetDraftItem";

    private const string ExampleItemId = "11111111-2222-3333-4444-555555555555";

    // Every item has a title in the neutral locale.
    private static readonly string NeutralTitlePath = $"{nameof(CatalogItem.Title)}.NEUTRAL";

    public static Command Create()
    {
        var catalog = new Command("catalog", "Read the title's Economy v2 catalog");

        var item = new Command("item", "Read published catalog items");
        item.Subcommands.Add(CreateItemGetCommand());
        item.Subcommands.Add(CreateItemSearchCommand());
        item.Subcommands.Add(CreateItemStatusCommand());
        catalog.Subcommands.Add(item);

        var draft = new Command("draft", "Read draft catalog items");
        draft.Subcommands.Add(CreateDraftListCommand());
        draft.Subcommands.Add(CreateDraftGetCommand());
        catalog.Subcommands.Add(draft);

        return catalog;
    }

    #region Shared options

    /// <summary>The options that pick one item: its ID, or an alternate ID's type and value.</summary>
    private sealed record ItemSelector(Option<string?> Id, Option<string?> AlternateIdType, Option<string?> AlternateIdValue)
    {
        internal static ItemSelector AddTo(Command command)
        {
            var selector = new ItemSelector(
                OptionalOption("--item-id", "Item ID. Or pass --alternate-id-type and --alternate-id-value."),
                OptionalOption("--alternate-id-type", "Alternate ID type, such as FriendlyId. Use with --alternate-id-value."),
                OptionalOption("--alternate-id-value", "Alternate ID value. Use with --alternate-id-type."));
            command.Options.Add(selector.Id);
            command.Options.Add(selector.AlternateIdType);
            command.Options.Add(selector.AlternateIdValue);
            return selector;
        }

        /// <summary>
        /// Sends the request <paramref name="buildRequest"/> builds for the item these options
        /// name. Unless exactly one of the ID or the alternate ID's type and value is passed, the
        /// command fails with exit code 1 and sends nothing.
        /// </summary>
        internal Task<int> RunAsync<TRequest>(
            ParseResult parseResult,
            CancellationToken cancellationToken,
            string apiPath,
            Func<string?, CatalogAlternateId?, TRequest> buildRequest)
            where TRequest : class =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
            {
                var id = EconomyCommandFactory.Normalize(parseResult.GetValue(Id));
                var type = EconomyCommandFactory.Normalize(parseResult.GetValue(AlternateIdType));
                var value = EconomyCommandFactory.Normalize(parseResult.GetValue(AlternateIdValue));
                var byId = id is not null && type is null && value is null;
                var byAlternateId = id is null && type is not null && value is not null;
                if (!byId && !byAlternateId)
                {
                    ErrorWriter.WriteMessage("Pass --item-id, or --alternate-id-type and --alternate-id-value.", stderr);
                    return Task.FromResult(1);
                }

                var alternateId = id is null ? new CatalogAlternateId { Type = type, Value = value } : null;
                return PlayFabCommandHelper.RunAsync(client, apiPath, buildRequest(id, alternateId), output, stdout, stderr, cancellationToken);
            });
    }

    #endregion

    #region item get

    private static Command CreateItemGetCommand()
    {
        var command = new Command("get", "Get a published catalog item");
        var selector = ItemSelector.AddTo(command);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            selector.RunAsync(parseResult, cancellationToken, GetItemPath,
                (id, alternateId) => new GetItemRequest { Id = id, AlternateId = alternateId }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetItemPath],
            Output: "The item's ID, title, type, alternate IDs, tags, and dates. --output json writes Item.",
            Terminal: ItemRecord(nameof(GetItemResponse.Item)),
            Table: ItemTable(nameof(GetItemResponse.Item), record: true),
            Examples:
            [
                new("Get an item by ID", $"xbox playfab economy catalog item get --item-id {ExampleItemId}"),
                new("Get an item by friendly ID", "xbox playfab economy catalog item get --alternate-id-type FriendlyId --alternate-id-value nod-arena-bundle"),
            ]));
    }

    #endregion

    #region item search

    private static Command CreateItemSearchCommand()
    {
        var searchOption = OptionalOption("--search", "Text to search for in item titles, descriptions, and keywords.");
        var filterOption = OptionalOption("--filter", "OData filter, such as \"type eq 'bundle'\" or \"tags/any(t: t eq 'sale')\".");
        var orderByOption = OptionalOption("--order-by", "OData sort order, such as \"lastModifiedDate desc\".");
        var limitOption = EconomyCommandFactory.CountOption();
        var continuationTokenOption = EconomyCommandFactory.ContinuationTokenOption();

        var command = new Command("search", "Search published catalog items")
        {
            searchOption,
            filterOption,
            orderByOption,
            limitOption,
            continuationTokenOption,
        };

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunItemSearchAsync(
                    client,
                    parseResult.GetValue(searchOption),
                    parseResult.GetValue(filterOption),
                    parseResult.GetValue(orderByOption),
                    parseResult.GetValue(limitOption),
                    parseResult.GetValue(continuationTokenOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [SearchItemsPath],
            Output: "A row for each item, with its ID, title, type, and when it last changed. --output json writes Items.",
            Terminal: ItemCollection(nameof(SearchItemsResponse.Items)),
            Paging: EconomyCommandFactory.Paging(nameof(SearchItemsRequest.Count), nameof(SearchItemsResponse.ContinuationToken)),
            Table: ItemTable(nameof(SearchItemsResponse.Items), record: false),
            Examples:
            [
                new("List published items", "xbox playfab economy catalog item search"),
                new("Find bundles", "xbox playfab economy catalog item search --filter \"type eq 'bundle'\""),
                new("Search item text", "xbox playfab economy catalog item search --search sword --limit 50"),
            ]));
    }

    /// <summary>Action for <c>economy catalog item search</c>.</summary>
    internal static Task<int> RunItemSearchAsync(
        PlayFabApiClient client, string? search, string? filter, string? orderBy,
        int? limit, string? continuationToken,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!EconomyCommandFactory.TryResolveCount(limit, out var count, out var error))
        {
            ErrorWriter.WriteMessage(error!, stderr);
            return Task.FromResult(1);
        }

        var request = new SearchItemsRequest
        {
            Search = EconomyCommandFactory.Normalize(search),
            Filter = EconomyCommandFactory.Normalize(filter),
            OrderBy = EconomyCommandFactory.Normalize(orderBy),
            Count = count,
            ContinuationToken = EconomyCommandFactory.Normalize(continuationToken),
        };
        return RunAsync(client, SearchItemsPath, request, output, stdout, stderr, cancellationToken);
    }

    #endregion

    #region item status

    private static Command CreateItemStatusCommand()
    {
        var command = new Command("status", "Get the publish status of a catalog item");
        var selector = ItemSelector.AddTo(command);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            selector.RunAsync(parseResult, cancellationToken, GetItemPublishStatusPath,
                (id, alternateId) => new GetItemPublishStatusRequest { Id = id, AlternateId = alternateId }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetItemPublishStatusPath],
            Output: "The result of the item's latest publish, such as Pending, Succeeded, or Failed, and its message. "
                + "--output json writes Result and StatusMessage.",
            Terminal: TerminalView.Record(
                new TerminalField("Result", nameof(GetItemPublishStatusResponse.Result), Subject: true),
                new TerminalField("Message", nameof(GetItemPublishStatusResponse.StatusMessage))),
            Examples: [new("Check an item's publish", $"xbox playfab economy catalog item status --item-id {ExampleItemId}")]));
    }

    #endregion

    #region draft list

    private static Command CreateDraftListCommand()
    {
        var filterOption = OptionalOption("--filter", "OData filter, such as \"type eq 'bundle'\".");
        var limitOption = EconomyCommandFactory.CountOption();
        var continuationTokenOption = EconomyCommandFactory.ContinuationTokenOption();

        var command = new Command("list", "List the draft catalog items the title created")
        {
            filterOption,
            limitOption,
            continuationTokenOption,
        };

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunDraftListAsync(
                    client,
                    parseResult.GetValue(filterOption),
                    parseResult.GetValue(limitOption),
                    parseResult.GetValue(continuationTokenOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetEntityDraftItemsPath],
            Output: "A row for each draft item the title created, with its ID, title, type, and when it last changed. "
                + "--output json writes Items.",
            Terminal: ItemCollection(nameof(GetEntityDraftItemsResponse.Items)),
            Paging: EconomyCommandFactory.Paging(nameof(GetEntityDraftItemsRequest.Count), nameof(GetEntityDraftItemsResponse.ContinuationToken)),
            Table: ItemTable(nameof(GetEntityDraftItemsResponse.Items), record: false),
            Examples:
            [
                new("List draft items", "xbox playfab economy catalog draft list"),
                new("List up to 50 draft items", "xbox playfab economy catalog draft list --limit 50"),
            ]));
    }

    /// <summary>Action for <c>economy catalog draft list</c>.</summary>
    internal static Task<int> RunDraftListAsync(
        PlayFabApiClient client, string? filter, int? limit, string? continuationToken,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!EconomyCommandFactory.TryResolveCount(limit, out var count, out var error))
        {
            ErrorWriter.WriteMessage(error!, stderr);
            return Task.FromResult(1);
        }

        var request = new GetEntityDraftItemsRequest
        {
            Filter = EconomyCommandFactory.Normalize(filter),
            Count = count,
            ContinuationToken = EconomyCommandFactory.Normalize(continuationToken),
        };
        return RunAsync(client, GetEntityDraftItemsPath, request, output, stdout, stderr, cancellationToken);
    }

    #endregion

    #region draft get

    private static Command CreateDraftGetCommand()
    {
        var command = new Command("get", "Get a draft catalog item");
        var selector = ItemSelector.AddTo(command);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            selector.RunAsync(parseResult, cancellationToken, GetDraftItemPath,
                (id, alternateId) => new GetDraftItemRequest { Id = id, AlternateId = alternateId }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetDraftItemPath],
            Output: "The draft's ID, title, type, alternate IDs, tags, and dates. --output json writes Item. "
                + "Its content and image URLs can be pre-authenticated URLs that grant access for one hour.",
            Terminal: ItemRecord(nameof(GetDraftItemResponse.Item)),
            Table: ItemTable(nameof(GetDraftItemResponse.Item), record: true),
            Examples:
            [
                new("Get a draft item by ID", $"xbox playfab economy catalog draft get --item-id {ExampleItemId}"),
                new("Get a draft item by friendly ID", "xbox playfab economy catalog draft get --alternate-id-type FriendlyId --alternate-id-value nod-arena-bundle"),
            ]));
    }

    #endregion

    #region Helpers

    /// <summary>Alternate IDs as <c>Type: Value</c>, joined.</summary>
    private static Line AlternateIds(JsonElement ids) =>
        ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() > 0
            ? Line.Join(ids.EnumerateArray().Select(id => (Line?)Line.Plain(
                $"{TerminalValues.Read(id, nameof(CatalogAlternateId.Type))?.GetString()}: {TerminalValues.Read(id, nameof(CatalogAlternateId.Value))?.GetString()}")))
            : TerminalValues.Missing;

    private static TerminalView ItemRecord(string source) =>
        TerminalView.RecordAt(
            source,
            new TerminalField("ID", nameof(CatalogItem.Id), Subject: true),
            new TerminalField("Title", NeutralTitlePath),
            new TerminalField("Type", nameof(CatalogItem.Type)),
            new TerminalField("Content type", nameof(CatalogItem.ContentType)),
            new TerminalField("Alternate IDs", nameof(CatalogItem.AlternateIds), AlternateIds),
            new TerminalField("Tags", nameof(CatalogItem.Tags)),
            new TerminalField("Hidden", nameof(CatalogItem.IsHidden)),
            new TerminalField("Created", nameof(CatalogItem.CreationDate), TerminalValues.Time),
            new TerminalField("Modified", nameof(CatalogItem.LastModifiedDate), TerminalValues.Time));

    private static TerminalView ItemCollection(string collection) =>
        TerminalView.Collection(
            collection,
            "item",
            TerminalColumn.Of("ID", nameof(CatalogItem.Id), 36),
            TerminalColumn.Of("TITLE", NeutralTitlePath, 30),
            TerminalColumn.Of("TYPE", nameof(CatalogItem.Type), 12),
            new TerminalColumn("MODIFIED", record => TerminalValues.Time(record, nameof(CatalogItem.LastModifiedDate)), 22));

    private static TableView ItemTable(string source, bool record)
    {
        TableColumn[] columns =
        [
            new("ID", nameof(CatalogItem.Id), 38),
            new("TITLE", nameof(CatalogItem.Title), 30, Transform: titles => TerminalValues.Read(titles, "NEUTRAL")?.GetString() ?? "-"),
            new("TYPE", nameof(CatalogItem.Type), 12),
            new("MODIFIED", nameof(CatalogItem.LastModifiedDate), 28),
        ];
        return record ? TableView.Record(source, columns) : new TableView(source, columns);
    }

    #endregion
}
