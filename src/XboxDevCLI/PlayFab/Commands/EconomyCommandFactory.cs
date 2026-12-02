// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.Output;
using System.Text.Json;
using XboxDevCLI.PlayFab.Generated.Economy;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the <c>playfab economy inventory</c> command group: reading and mutating an entity's
/// PlayFab Economy v2 inventory. The verbs wrap the <c>/Inventory/*</c> endpoints:
/// <list type="bullet">
///   <item><c>list</c> — <c>GetInventoryItems</c> (paged, optional OData <c>--filter</c>).</item>
///   <item><c>collection list</c> — <c>GetInventoryCollectionIds</c> (paged).</item>
///   <item><c>transaction list</c> — <c>GetTransactionHistory</c> (paged, optional <c>--filter</c>/<c>--order-by</c>).</item>
///   <item><c>add</c> — <c>AddInventoryItems</c> (an <c>--item-id</c>/<c>--item</c> reference + <c>--amount</c>).</item>
///   <item><c>operation execute</c> — <c>ExecuteInventoryOperations</c> (a batch of operations as JSON).</item>
///   <item><c>operation status</c> — <c>GetInventoryOperationStatus</c> (the status of an in-progress inventory transfer, by its operation token).</item>
/// </list>
/// Every verb requires the target entity, <c>--entity</c> or <c>--entity-type</c> and <c>--entity-id</c>: PlayFab
/// would otherwise target the caller, which is always the title, and a title has no inventory.
/// <c>add</c> and <c>operation execute</c> mutate
/// production inventory but are not <c>Delete*</c>/<c>Shutdown*</c> paths, so the name-based hard
/// gate in <c>PlayFabApiClient</c> does not fire for them. Because an <c>operation execute</c>
/// batch can still carry a <c>Delete</c> operation, <c>operation execute</c> re-applies the
/// confirmation requirement itself: a batch containing a delete is refused unless
/// <c>--confirm</c> is supplied. The platform-receipt <c>Redeem*</c> verbs and a dedicated
/// <c>DeleteInventoryItems</c> verb are not exposed here.
/// </summary>
internal static class EconomyCommandFactory
{
    internal const string GetInventoryItemsPath = "/Inventory/GetInventoryItems";
    internal const string GetInventoryCollectionIdsPath = "/Inventory/GetInventoryCollectionIds";
    internal const string GetTransactionHistoryPath = "/Inventory/GetTransactionHistory";
    internal const string AddInventoryItemsPath = "/Inventory/AddInventoryItems";
    internal const string ExecuteInventoryOperationsPath = "/Inventory/ExecuteInventoryOperations";
    internal const string GetInventoryOperationStatusPath = "/Inventory/GetInventoryOperationStatus";

    /// <summary>Default page size, matching PlayFab's documented server-side default of 10.</summary>
    internal const int DefaultCount = 10;

    /// <summary>
    /// Case-insensitive deserialization for JSON escape-hatch options (<c>--item</c>,
    /// <c>--operations</c>) so users need not match the PascalCase wire names exactly.
    /// </summary>
    private static readonly JsonSerializerOptions DeserializeOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static Command Create()
    {
        var economy = new Command("economy", "Manage Economy v2 inventory");
        economy.Subcommands.Add(CreateInventoryCommand());
        return economy;
    }

    private static Command CreateInventoryCommand()
    {
        var inventory = new Command("inventory", "Read and mutate an entity's Economy v2 inventory.");
        inventory.Subcommands.Add(CreateListCommand());
        inventory.Subcommands.Add(CreateAddCommand());

        // collection: the set of named inventory collections an entity owns.
        var collection = new Command("collection", "Inspect an entity's inventory collections.");
        collection.Subcommands.Add(CreateCollectionsCommand());
        inventory.Subcommands.Add(collection);

        // transaction: the entity's inventory transaction history.
        var transaction = new Command("transaction", "Inspect an entity's inventory transactions.");
        transaction.Subcommands.Add(CreateHistoryCommand());
        inventory.Subcommands.Add(transaction);

        // operation: batched inventory operations, and the status of inventory transfers.
        var operation = new Command("operation", "Execute batched inventory operations, and check the status of inventory transfers.");
        operation.Subcommands.Add(CreateOpsCommand());
        operation.Subcommands.Add(CreateStatusCommand());
        inventory.Subcommands.Add(operation);

        return inventory;
    }

    #region Shared option factories

    private const string EntityPurpose = "The entity whose inventory to target";

    private static Option<string?> CollectionIdOption() =>
        OptionalOption("--collection-id", "Optional inventory collection id to target (default: 'default').");

    private static Option<int?> CountOption() =>
        new("--limit")
        {
            Description =
                $"Maximum number of records to return (default {DefaultCount}). Because each " +
                "invocation fetches a single page, this is also the page size sent to PlayFab; " +
                "use --continuation-token to retrieve further pages.",
        };

    private static Option<string?> ContinuationTokenOption() =>
        OptionalOption("--continuation-token", "Opaque token from a previous page's response to retrieve the next page.");

    #endregion

    #region list

    private static Command CreateListCommand()
    {
        var collectionIdOption = CollectionIdOption();
        var countOption = CountOption();
        var continuationTokenOption = ContinuationTokenOption();
        var filterOption = OptionalOption("--filter", "Optional OData filter over inventory item properties 'type', 'id', and 'stackId' (e.g. \"type eq 'currency'\").");

        var command = new Command("list", "List an entity's inventory items (GetInventoryItems).")
        {
            collectionIdOption,
            countOption,
            continuationTokenOption,
            filterOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required, titleTarget: false);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunListAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(collectionIdOption),
                    parseResult.GetValue(countOption),
                    parseResult.GetValue(continuationTokenOption),
                    parseResult.GetValue(filterOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetInventoryItemsPath],
            Scope: "Reads one collection of one entity's inventory.",
            Output: "A row for each inventory item in the page, with its ID, type, stack, and amount. "
                + "--output json writes the response as JSON, with the continuation token for the next page.",
            Terminal: TerminalView.Collection(
                nameof(GetInventoryItemsResponse.Items),
                "item",
                TerminalColumn.Of("ID", nameof(InventoryItem.Id), 36),
                TerminalColumn.Of("TYPE", nameof(InventoryItem.Type), 14),
                TerminalColumn.Of("STACK", nameof(InventoryItem.StackId), 24),
                TerminalColumn.Of("AMOUNT", nameof(InventoryItem.Amount), 10)),
            Paging: Paging(nameof(GetInventoryItemsRequest.Count), nameof(GetInventoryItemsResponse.ContinuationToken)),
            Table: new TableView(
                nameof(GetInventoryItemsResponse.Items),
                [
                    new TableColumn("ID", nameof(InventoryItem.Id), 38),
                    new TableColumn("TYPE", nameof(InventoryItem.Type), 14),
                    new TableColumn("STACK", nameof(InventoryItem.StackId), 24),
                    new TableColumn("AMOUNT", nameof(InventoryItem.Amount), 10),
                ]),
            Examples: [
                "xbox playfab economy inventory list --entity title_player_account/TITLEPLAYER123",
                "xbox playfab economy inventory list --entity title_player_account/TITLEPLAYER123 --limit 50",
                "xbox playfab economy inventory list --entity-id TITLEPLAYER123 --entity-type title_player_account",
            ]));
    }

    /// <summary>Action for <c>economy inventory list</c>: pages an entity's inventory items.</summary>
    internal static async Task<int> RunListAsync(
        PlayFabApiClient client, EntityRef entity, string? collectionId,
        int? count, string? continuationToken, string? filter,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryResolveCount(count, out var resolvedCount, out var countError))
        {
            ErrorWriter.WriteMessage(countError!, stderr);
            return 1;
        }

        var request = new GetInventoryItemsRequest
        {
            Entity = new EntityKey { Id = entity.Id, Type = entity.Type },
            CollectionId = Normalize(collectionId),
            Count = resolvedCount,
            ContinuationToken = Normalize(continuationToken),
            Filter = Normalize(filter),
        };

        return await RunAsync(client, GetInventoryItemsPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region collections

    private static Command CreateCollectionsCommand()
    {
        var countOption = CountOption();
        var continuationTokenOption = ContinuationTokenOption();

        var command = new Command("list", "List an entity's inventory collection ids (GetInventoryCollectionIds).")
        {
            countOption,
            continuationTokenOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required, titleTarget: false);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunCollectionsAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(countOption),
                    parseResult.GetValue(continuationTokenOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetInventoryCollectionIdsPath],
            Scope: "Reads the ids of every inventory collection the entity owns.",
            Output: "The ID of each collection in the page. --output json writes the response as JSON, with the "
                + "continuation token for the next page.",
            Terminal: TerminalView.Collection(
                nameof(GetInventoryCollectionIdsResponse.CollectionIds),
                "collection",
                new TerminalColumn("COLLECTION ID", TerminalValues.Text, 60)),
            Paging: Paging(nameof(GetInventoryCollectionIdsRequest.Count), nameof(GetInventoryCollectionIdsResponse.ContinuationToken)),
            // A collection of bare strings: the column reads the element itself.
            Table: new TableView(
                nameof(GetInventoryCollectionIdsResponse.CollectionIds),
                [
                    new TableColumn("COLLECTION ID", string.Empty, 60),
                ]),
            Examples: [
                "xbox playfab economy inventory collection list --entity title_player_account/TITLEPLAYER123",
                "xbox playfab economy inventory collection list --entity-id TITLEPLAYER123 --entity-type title_player_account",
            ]));
    }

    /// <summary>Action for <c>economy inventory collection list</c>: pages an entity's collection ids.</summary>
    internal static async Task<int> RunCollectionsAsync(
        PlayFabApiClient client, EntityRef entity,
        int? count, string? continuationToken,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryResolveCount(count, out var resolvedCount, out var countError))
        {
            ErrorWriter.WriteMessage(countError!, stderr);
            return 1;
        }

        var request = new GetInventoryCollectionIdsRequest
        {
            Entity = new EntityKey { Id = entity.Id, Type = entity.Type },
            Count = resolvedCount,
            ContinuationToken = Normalize(continuationToken),
        };

        return await RunAsync(client, GetInventoryCollectionIdsPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region history

    private static Command CreateHistoryCommand()
    {
        var collectionIdOption = CollectionIdOption();
        var countOption = CountOption();
        var continuationTokenOption = ContinuationTokenOption();
        var filterOption = OptionalOption("--filter", "Optional OData filter over 'timestamp', 'transactionid', 'apiname', and 'operationtype' (e.g. \"apiname eq 'AddInventoryItems'\").");
        var orderByOption = OptionalOption("--order-by", "Optional OData orderby: 'timestamp asc' (default) or 'timestamp desc'.");

        var command = new Command("list", "List an entity's inventory transaction history (GetTransactionHistory).")
        {
            collectionIdOption,
            countOption,
            continuationTokenOption,
            filterOption,
            orderByOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required, titleTarget: false);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunHistoryAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(collectionIdOption),
                    parseResult.GetValue(countOption),
                    parseResult.GetValue(continuationTokenOption),
                    parseResult.GetValue(filterOption),
                    parseResult.GetValue(orderByOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetTransactionHistoryPath],
            Scope: "Reads the entity's inventory transaction history.",
            Output: "A row for each transaction in the page, with when it happened, the API and operation that "
                + "made it, and its ID. --output json writes the response as JSON, with each transaction's "
                + "operations and the continuation token for the next page.",
            Terminal: TerminalView.Collection(
                nameof(GetTransactionHistoryResponse.Transactions),
                "transaction",
                new TerminalColumn(
                    "TIME",
                    transaction => TerminalValues.Read(transaction, nameof(Transaction.Timestamp)) is { } time
                        ? TerminalValues.Time(time)
                        : TerminalValues.Missing,
                    24),
                TerminalColumn.Of("API", nameof(Transaction.ApiName), 28),
                TerminalColumn.Of("OPERATION", nameof(Transaction.OperationType), 16),
                TerminalColumn.Of("TRANSACTION ID", nameof(Transaction.TransactionId), 36)),
            Paging: Paging(nameof(GetTransactionHistoryRequest.Count), nameof(GetTransactionHistoryResponse.ContinuationToken)),
            Table: new TableView(
                nameof(GetTransactionHistoryResponse.Transactions),
                [
                    new TableColumn("TRANSACTION ID", nameof(Transaction.TransactionId), 38),
                    new TableColumn("TIMESTAMP", nameof(Transaction.Timestamp), 24),
                    new TableColumn("API", nameof(Transaction.ApiName), 28),
                    new TableColumn("OPERATION", nameof(Transaction.OperationType), 16),
                ]),
            Examples: [
                "xbox playfab economy inventory transaction list --entity title_player_account/TITLEPLAYER123",
                "xbox playfab economy inventory transaction list --entity-id TITLEPLAYER123 --entity-type title_player_account",
            ]));
    }

    /// <summary>Action for <c>economy inventory transaction list</c>: pages an entity's transaction history.</summary>
    internal static async Task<int> RunHistoryAsync(
        PlayFabApiClient client, EntityRef entity, string? collectionId,
        int? count, string? continuationToken, string? filter, string? orderBy,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryResolveCount(count, out var resolvedCount, out var countError))
        {
            ErrorWriter.WriteMessage(countError!, stderr);
            return 1;
        }

        var request = new GetTransactionHistoryRequest
        {
            Entity = new EntityKey { Id = entity.Id, Type = entity.Type },
            CollectionId = Normalize(collectionId),
            Count = resolvedCount,
            ContinuationToken = Normalize(continuationToken),
            Filter = Normalize(filter),
            OrderBy = Normalize(orderBy),
        };

        return await RunAsync(client, GetTransactionHistoryPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region add

    private static Command CreateAddCommand()
    {
        var collectionIdOption = CollectionIdOption();
        var itemIdOption = OptionalOption("--item-id", "The catalog item id to add. Mutually exclusive with --item.");
        var itemOption = OptionalOption("--item", "A full InventoryItemReference as JSON (e.g. '{\"Id\":\"abc\",\"StackId\":\"default\"}'). Mutually exclusive with --item-id/--stack-id.");
        var stackIdOption = OptionalOption("--stack-id", "Optional stack id for the item (used with --item-id; default 'default').");
        var amountOption = new Option<double?>("--amount") { Description = "The amount to add for the item." };
        var idempotencyIdOption = OptionalOption("--idempotency-id", "Optional idempotency id to guard against duplicate application of this request.");

        var command = new Command("add", "Add an item (or currency amount) to an entity's inventory (AddInventoryItems).")
        {
            collectionIdOption,
            itemIdOption,
            itemOption,
            stackIdOption,
            amountOption,
            idempotencyIdOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required, titleTarget: false);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunAddAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(collectionIdOption),
                    parseResult.GetValue(itemIdOption),
                    parseResult.GetValue(itemOption),
                    parseResult.GetValue(stackIdOption),
                    parseResult.GetValue(amountOption),
                    parseResult.GetValue(idempotencyIdOption),
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [AddInventoryItemsPath],
            Scope: "Adds an item to one collection of one entity's inventory. PlayFab runs the call as the title, which can change any player's inventory.",
            Output: "The item and amount added, and the transactions the write recorded. --output json writes an " +
                "acknowledgement with 'ETag', 'IdempotencyId', and 'TransactionIds'. Neither includes the changed " +
                "inventory or an operation token. Run 'inventory list' to see the inventory, or 'inventory " +
                "transaction list' to see the transactions.",
            Terminal: TerminalView.Outcome(
                context => StatusRow.Done(
                    "Added",
                    Line.Styled(context.Option(itemIdOption) ?? "Item", StyleNames.GridValueSubject),
                    Line.Join([
                        context.ParseResult?.GetValue(amountOption) is { } amount
                            ? Line.Plain($"amount {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}")
                            : null,
                        context.ParseResult is { } parsed && entityOptions.Named(parsed) is { } entity ? Line.Plain($"to {entity.Id}") : null,
                    ])),
                context => TransactionRows(context.Payload)),
            Examples: [
                "xbox playfab economy inventory add --entity title_player_account/TITLEPLAYER123 --item-id 11111111-2222-3333-4444-555555555555 --amount 1 --playfab-title-id ABC123",
                "xbox playfab economy inventory add --entity-id TITLEPLAYER123 --entity-type title_player_account --item-id 11111111-2222-3333-4444-555555555555 --amount 1 --playfab-title-id ABC123",
            ]));
    }

    /// <summary>
    /// Action for <c>economy inventory add</c>: adds an item reference (built from <c>--item-id</c>
    /// [+ <c>--stack-id</c>] or supplied whole via <c>--item</c> JSON) and an optional
    /// <c>--amount</c>. The two item forms are mutually exclusive and exactly one is required.
    /// </summary>
    internal static async Task<int> RunAddAsync(
        PlayFabApiClient client, EntityRef entity, string? collectionId,
        string? itemId, string? itemJson, string? stackId, double? amount, string? idempotencyId,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryBuildItemReference(itemId, itemJson, stackId, out var item, out var itemError))
        {
            ErrorWriter.WriteMessage(itemError!, stderr);
            return 1;
        }

        var request = new AddInventoryItemsRequest
        {
            Entity = new EntityKey { Id = entity.Id, Type = entity.Type },
            CollectionId = Normalize(collectionId),
            Item = item,
            Amount = amount,
            IdempotencyId = Normalize(idempotencyId),
        };

        return await RunAsync(client, AddInventoryItemsPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region ops

    private static Command CreateOpsCommand()
    {
        var collectionIdOption = CollectionIdOption();
        var operationsOption = OptionalOption("--operations", "A JSON array of inventory operations to run transactionally. Mutually exclusive with --operations-file; exactly one is required.");
        var operationsFileOption = OptionalOption("--operations-file", "Path to a file containing the JSON array of inventory operations. Mutually exclusive with --operations; exactly one is required.");
        var idempotencyIdOption = OptionalOption("--idempotency-id", "Optional idempotency id to guard against duplicate application of this batch.");

        var command = new Command("execute", "Execute a batch of inventory operations transactionally (ExecuteInventoryOperations).")
        {
            collectionIdOption,
            operationsOption,
            operationsFileOption,
            idempotencyIdOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required, titleTarget: false);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunOpsAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(collectionIdOption),
                    parseResult.GetValue(operationsOption),
                    parseResult.GetValue(operationsFileOption),
                    parseResult.GetValue(idempotencyIdOption),
                    output, stdout, stderr,
                    cancellationToken,
                    parseResult.GetValue(Program.ConfirmOption))));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ExecuteInventoryOperationsPath],
            Scope: "Applies a batch of operations transactionally to one collection. PlayFab runs the call as the title, which can change any player's inventory.",
            Output: "That the batch was applied, and the transactions it recorded. --output json writes an " +
                "acknowledgement with 'ETag', 'IdempotencyId', and 'TransactionIds'. Neither includes " +
                "per-operation results, the changed inventory, or an operation token. Run 'inventory list' to see " +
                "the inventory, or 'inventory transaction list' to see the transactions.",
            Terminal: TerminalView.Outcome(
                context => StatusRow.Done(
                    "Applied",
                    Line.Styled("Operations", StyleNames.GridValueSubject),
                    context.ParseResult is { } parsed && entityOptions.Named(parsed) is { } entity ? Line.Plain($"to {entity.Id}") : null),
                context => TransactionRows(context.Payload)),
            Examples: [
                "xbox playfab economy inventory operation execute --entity title_player_account/TITLEPLAYER123 --operations-file ops.json --playfab-title-id ABC123",
                "xbox playfab economy inventory operation execute --entity-id TITLEPLAYER123 --entity-type title_player_account --operations-file ops.json --playfab-title-id ABC123",
            ],
            SafetyDetails: "Batches containing Delete operations require --confirm."));
    }

    /// <summary>
    /// Action for <c>economy inventory operation execute</c>: runs a transactional batch of operations, read
    /// either inline via <c>--operations</c> or from <c>--operations-file</c> (exactly one).
    /// </summary>
    internal static async Task<int> RunOpsAsync(
        PlayFabApiClient client, EntityRef entity, string? collectionId,
        string? operationsJson, string? operationsFile, string? idempotencyId,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken,
        bool confirmed = false)
    {
        var hasInline = !string.IsNullOrWhiteSpace(operationsJson);
        var hasFile = !string.IsNullOrWhiteSpace(operationsFile);

        if (hasInline == hasFile)
        {
            ErrorWriter.WriteMessage("Provide exactly one of --operations or --operations-file.", stderr);
            return 1;
        }

        string operationsPayload;
        if (hasFile)
        {
            try
            {
                operationsPayload = await File.ReadAllTextAsync(operationsFile!.Trim(), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ErrorWriter.WriteMessage($"Could not read --operations-file '{operationsFile}': {ex.Message}", stderr);
                return 1;
            }
        }
        else
        {
            operationsPayload = operationsJson!;
        }

        if (!TryParseOperations(operationsPayload, out var operations, out var opsError))
        {
            ErrorWriter.WriteMessage(opsError!, stderr);
            return 1;
        }

        // An operations batch can contain Delete operations, which permanently remove item stacks.
        // The name-based guard in PlayFabApiClient only fires on Delete*/Shutdown* *paths*, and
        // this path is ExecuteInventoryOperations, so it would not catch them. Re-apply the
        // confirmation requirement here so deleting through a batch is no easier than deleting
        // through a dedicated verb.
        if (operations!.Any(operation => operation.Delete != null) && !confirmed)
        {
            ErrorWriter.WriteMessage(
                "This operations batch contains a Delete operation, which permanently removes item stacks. " +
                "Re-run with --confirm to proceed.",
                stderr);
            return 1;
        }

        var request = new ExecuteInventoryOperationsRequest
        {
            Entity = new EntityKey { Id = entity.Id, Type = entity.Type },
            CollectionId = Normalize(collectionId),
            Operations = operations,
            IdempotencyId = Normalize(idempotencyId),
        };

        return await RunAsync(client, ExecuteInventoryOperationsPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region status

    private static Command CreateStatusCommand()
    {
        var collectionIdOption = CollectionIdOption();
        var operationTokenOption = RequiredOption("--operation-token", "The 'OperationToken' from a TransferInventoryItems or ExecuteTransferOperations response whose 'OperationStatus' is InProgress.");

        var command = new Command("status", "Get the status of an inventory transfer from its operation token (GetInventoryOperationStatus).")
        {
            collectionIdOption,
            operationTokenOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "The entity that gave the items, the transfer's GivingEntity", EntityRequirement.Required, titleTarget: false);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunStatusAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(collectionIdOption),
                    parseResult.GetValue(operationTokenOption)!,
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetInventoryOperationStatusPath],
            Scope: "Reads the status of an inventory transfer. Only TransferInventoryItems and " +
                "ExecuteTransferOperations return an operation token, and only while the transfer is in " +
                "progress. The CLI has no verb for either; 'playfab api' reaches them. 'inventory add' " +
                "and 'inventory operation execute' don't return one.",
            Output: "The operation's current status. --output json writes the response as JSON.",
            Terminal: TerminalView.Record(
                new TerminalField("Status", nameof(GetInventoryOperationStatusResponse.OperationStatus), Subject: true)),
            Table: TableView.Record(
                [
                    new TableColumn("STATUS", nameof(GetInventoryOperationStatusResponse.OperationStatus), 32),
                ]),
            Examples: [
                "xbox playfab economy inventory operation status --entity title_player_account/TITLEPLAYER123 --operation-token OPERATIONTOKEN123",
                "xbox playfab economy inventory operation status --entity-id TITLEPLAYER123 --entity-type title_player_account --operation-token OPERATIONTOKEN123",
            ]));
    }

    /// <summary>Action for <c>economy inventory operation status</c>: reports an async operation's status.</summary>
    internal static async Task<int> RunStatusAsync(
        PlayFabApiClient client, EntityRef entity, string? collectionId,
        string operationToken,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(operationToken))
        {
            ErrorWriter.WriteMessage("--operation-token must not be blank.", stderr);
            return 1;
        }

        var request = new GetInventoryOperationStatusRequest
        {
            Entity = new EntityKey { Id = entity.Id, Type = entity.Type },
            CollectionId = Normalize(collectionId),
            OperationToken = operationToken.Trim(),
        };

        return await RunAsync(client, GetInventoryOperationStatusPath, request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region Terminal views

    private static CommandPaging Paging(string pageSize, string token) =>
        new(pageSize, token, PageSizeOption: "--limit", TokenOption: "--continuation-token");

    /// <summary>The transactions a write recorded, which 'inventory transaction list' shows.</summary>
    private static IEnumerable<StatusRow> TransactionRows(JsonElement response) =>
        [StatusRow.Field(
            "Transactions",
            TerminalValues.Read(response, nameof(AddInventoryItemsResponse.TransactionIds)) is { } ids
                ? TerminalValues.Text(ids)
                : TerminalValues.Missing)];

    #endregion

    #region Build / parse helpers

    /// <summary>
    /// Resolves the effective page size: absent uses <see cref="DefaultCount"/>; a supplied value
    /// must be positive. Returns <c>false</c> with an <paramref name="error"/> for a non-positive
    /// <paramref name="count"/>.
    /// </summary>
    internal static bool TryResolveCount(int? count, out double resolved, out string? error)
    {
        error = null;

        if (!count.HasValue)
        {
            resolved = DefaultCount;
            return true;
        }

        if (count.Value <= 0)
        {
            resolved = 0;
            error = "--limit must be a positive integer.";
            return false;
        }

        resolved = count.Value;
        return true;
    }

    /// <summary>
    /// Builds the <see cref="InventoryItemReference"/> for <c>add</c> from either <c>--item-id</c>
    /// (+ optional <c>--stack-id</c>) or a whole-object <c>--item</c> JSON escape hatch. The two
    /// forms are mutually exclusive and exactly one must be supplied; <c>--stack-id</c> only applies
    /// to <c>--item-id</c>. Malformed <c>--item</c> JSON yields a clean error, never an exception.
    /// </summary>
    internal static bool TryBuildItemReference(
        string? itemId, string? itemJson, string? stackId, out InventoryItemReference? item, out string? error)
    {
        item = null;
        error = null;

        var id = Normalize(itemId);
        var json = Normalize(itemJson);
        var stack = Normalize(stackId);

        if (id is not null && json is not null)
        {
            error = "Use --item-id or --item, not both.";
            return false;
        }

        if (id is null && json is null)
        {
            error = "Provide the item to add via --item-id or --item.";
            return false;
        }

        if (json is not null)
        {
            if (stack is not null)
            {
                error = "--stack-id is only valid with --item-id; include StackId inside --item instead.";
                return false;
            }

            InventoryItemReference? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<InventoryItemReference>(json, DeserializeOptions);
            }
            catch (JsonException ex)
            {
                error = $"Invalid JSON for --item: {ex.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Invalid JSON for --item: expected an InventoryItemReference object.";
                return false;
            }

            item = parsed;
            return true;
        }

        item = new InventoryItemReference { Id = id, StackId = stack };
        return true;
    }

    /// <summary>
    /// Parses the <c>--operations</c>/<c>--operations-file</c> payload into a list of
    /// <see cref="InventoryOperation"/>. Malformed JSON yields a clean error (never an exception),
    /// and an empty array is rejected.
    /// </summary>
    internal static bool TryParseOperations(
        string? json, out List<InventoryOperation>? operations, out string? error)
    {
        operations = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "--operations must contain a JSON array of at least one operation.";
            return false;
        }

        List<InventoryOperation>? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<List<InventoryOperation>>(json, DeserializeOptions);
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON for --operations: {ex.Message}";
            return false;
        }

        if (parsed is null || parsed.Count == 0)
        {
            error = "--operations must contain a JSON array of at least one operation.";
            return false;
        }

        operations = parsed;
        return true;
    }

    /// <summary>Trims a string option value, returning <c>null</c> when it is absent or blank.</summary>
    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    #endregion
}
