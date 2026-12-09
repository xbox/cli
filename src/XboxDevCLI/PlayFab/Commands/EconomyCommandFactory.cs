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
/// Creates the <c>playfab economy</c> command group. The <c>catalog</c> subgroup is built by
/// <see cref="EconomyCatalogCommandFactory"/>. The <c>inventory</c> subgroup reads and mutates an
/// entity's PlayFab Economy v2 inventory. Its verbs wrap the <c>/Inventory/*</c> endpoints:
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
        var economy = new Command("economy", "Read the Economy v2 catalog and manage inventory");
        economy.Subcommands.Add(CreateInventoryCommand());

        economy.Subcommands.Add(PlayFabCommandFactory.Experimental(EconomyCatalogCommandFactory.Create()));
        return economy;
    }

    private static Command CreateInventoryCommand()
    {
        var inventory = new Command("inventory", "Read and change an entity's Economy v2 inventory");
        inventory.Subcommands.Add(CreateListCommand());
        inventory.Subcommands.Add(CreateAddCommand());

        // collection: the set of named inventory collections an entity owns.
        var collection = new Command("collection", "List an entity's inventory collections");
        collection.Subcommands.Add(CreateCollectionsCommand());
        inventory.Subcommands.Add(collection);

        // transaction: the entity's inventory transaction history.
        var transaction = new Command("transaction", "List an entity's inventory transactions");
        transaction.Subcommands.Add(CreateHistoryCommand());
        inventory.Subcommands.Add(transaction);

        // operation: batched inventory operations, and the status of inventory transfers.
        var operation = new Command("operation", "Run batches of inventory operations, and check inventory transfers");
        operation.Subcommands.Add(CreateOpsCommand());
        operation.Subcommands.Add(CreateStatusCommand());
        inventory.Subcommands.Add(operation);

        return inventory;
    }

    #region Shared option factories

    private const string EntityPurpose = "Entity whose inventory to use";

    private static Option<string?> CollectionIdOption() =>
        OptionalOption("--collection-id", "Inventory collection ID. Default: default.");

    internal static Option<int?> CountOption() =>
        new("--limit")
        {
            Description = $"Page size. Default: {DefaultCount}.",
        };

    internal static Option<string?> ContinuationTokenOption() =>
        OptionalOption("--continuation-token", "ContinuationToken from the previous page, to get the next.");

    #endregion

    #region list

    private static Command CreateListCommand()
    {
        var collectionIdOption = CollectionIdOption();
        var countOption = CountOption();
        var continuationTokenOption = ContinuationTokenOption();
        var filterOption = OptionalOption("--filter", "OData filter on type, id, or stackId, such as \"type eq 'currency'\".");

        var command = new Command("list", "List an entity's inventory items")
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
            Output: "A row for each inventory item, with its ID, type, stack, and amount. --output json writes Items.",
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
                new("List a player's inventory", "xbox playfab economy inventory list --entity title_player_account/TITLEPLAYER123"),
                new("List up to 50 items", "xbox playfab economy inventory list --entity title_player_account/TITLEPLAYER123 --limit 50"),
                new("List the inventory of the player with a PlayFab ID", "xbox playfab economy inventory list --player PLAYER123"),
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

        var command = new Command("list", "List an entity's inventory collection IDs")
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
            Output: "The ID of each collection. --output json writes CollectionIds.",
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
                new("List a player's collections", "xbox playfab economy inventory collection list --entity title_player_account/TITLEPLAYER123"),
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
        var filterOption = OptionalOption("--filter", "OData filter on timestamp, transactionid, apiname, or operationtype, such as \"apiname eq 'AddInventoryItems'\".");
        var orderByOption = OptionalOption("--order-by", "timestamp asc (default) or timestamp desc.");

        var command = new Command("list", "List an entity's inventory transactions")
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
            Output: "A row for each transaction, with when it happened, the API and operation that made it, and its "
                + "ID. --output json writes Transactions, with each transaction's operations.",
            Terminal: TerminalView.Collection(
                nameof(GetTransactionHistoryResponse.Transactions),
                "transaction",
                new TerminalColumn("TIME", transaction => TerminalValues.Time(transaction, nameof(Transaction.Timestamp)), 24),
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
                new("List a player's transactions", "xbox playfab economy inventory transaction list --entity title_player_account/TITLEPLAYER123"),
                new("List the newest first", "xbox playfab economy inventory transaction list --entity title_player_account/TITLEPLAYER123 --order-by \"timestamp desc\""),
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
        var itemIdOption = OptionalOption("--item-id", "Catalog item ID. Or pass --item.");
        var itemOption = OptionalOption("--item", "Item as InventoryItemReference JSON, instead of --item-id and --stack-id.");
        var stackIdOption = OptionalOption("--stack-id", "Stack for --item-id. Default: default.");
        var amountOption = new Option<double?>("--amount") { Description = "Amount to add." };
        var idempotencyIdOption = OptionalOption("--idempotency-id", "ID that keeps a repeated request from being applied twice.");

        var command = new Command("add", "Add an item or currency to an entity's inventory")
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
            Output: "The item and amount added, and the transactions the change recorded. --output json writes " +
                "ETag, IdempotencyId, and TransactionIds, not the changed inventory.",
            Terminal: TerminalView.Outcome(
                context => StatusRow.Outcome(
                    "Added",
                    context.Option(itemIdOption) ?? "Item",
                    Line.Join([
                        context.ParseResult?.GetValue(amountOption) is { } amount
                            ? Line.Plain($"amount {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}")
                            : null,
                        context.ParseResult is { } parsed && entityOptions.Named(parsed) is { } entity ? Line.Plain($"to {entity.Id}") : null,
                    ])),
                context => TransactionRows(context.Payload)),
            Examples: [
                new("Add one of an item to a player's inventory", "xbox playfab economy inventory add --entity title_player_account/TITLEPLAYER123 --item-id 11111111-2222-3333-4444-555555555555 --amount 1 --playfab-title-id ABC123"),
                new("Add one of an item to the inventory of the player with a Steam ID", "xbox playfab economy inventory add --player steam/76561190000000001 --item-id 11111111-2222-3333-4444-555555555555 --amount 1 --playfab-title-id ABC123"),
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
        var operationsOption = OptionalOption("--operations", "JSON array of operations. Or pass --operations-file.");
        var operationsFileOption = OptionalOption("--operations-file", "File holding the JSON array of operations, instead of --operations.");
        var idempotencyIdOption = OptionalOption("--idempotency-id", "ID that keeps a repeated batch from being applied twice.");

        var command = new Command("execute", "Run a batch of inventory operations as one transaction")
        {
            collectionIdOption,
            operationsOption,
            operationsFileOption,
            idempotencyIdOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required, titleTarget: false);

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            // The batch is read before the player is looked up, so a batch that deletes can be
            // refused before anything is sent. For a player looked up in the title, such a batch
            // acts on the title too, so, as for file delete, the title must be on the command line.
            var operations = await ReadOperationsAsync(
                parseResult.GetValue(operationsOption),
                parseResult.GetValue(operationsFileOption),
                Console.Error,
                cancellationToken);
            if (operations is null)
            {
                return 1;
            }

            if (operations.Any(operation => operation.Delete != null)
                && PlayerReference.Read(parseResult) is (var player, not PlayerIdKind.Title)
                && ContextResolver.RefuseImplicitTitle(
                    parseResult, ExecuteInventoryOperationsPath, $"{PlayerReference.OptionName} {player} and a Delete operation"))
            {
                return 1;
            }

            return await entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunOpsAsync(
                    client,
                    entity!.Value,
                    parseResult.GetValue(collectionIdOption),
                    operations,
                    parseResult.GetValue(idempotencyIdOption),
                    output, stdout, stderr,
                    cancellationToken,
                    parseResult.GetValue(Program.ConfirmOption)));
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ExecuteInventoryOperationsPath],
            Confirms: true,
            Details:
                "A batch with a Delete operation, which permanently removes item stacks, runs only with " +
                "--confirm, even in a terminal. With a --player other than title/<id>, such a batch also needs " +
                "--playfab-title-id on the command line.",
            Output: "That the batch was applied, and the transactions it recorded. --output json writes ETag, " +
                "IdempotencyId, and TransactionIds, not each operation's result or the changed inventory.",
            Terminal: TerminalView.Outcome(
                context => StatusRow.Outcome(
                    "Applied",
                    "Operations",
                    context.ParseResult is { } parsed && entityOptions.Named(parsed) is { } entity ? Line.Plain($"to {entity.Id}") : null),
                context => TransactionRows(context.Payload)),
            Examples: [
                new("Run the operations in ops.json", "xbox playfab economy inventory operation execute --entity title_player_account/TITLEPLAYER123 --operations-file ops.json --playfab-title-id ABC123"),
                new("Run a batch that deletes items", "xbox playfab economy inventory operation execute --entity title_player_account/TITLEPLAYER123 --operations-file ops.json --confirm --playfab-title-id ABC123"),
            ]));
    }

    /// <summary>
    /// The operations given inline with <c>--operations</c> or in <c>--operations-file</c>
    /// (exactly one), or <c>null</c> after writing why they can't be read to <paramref name="stderr"/>.
    /// </summary>
    internal static async Task<List<InventoryOperation>?> ReadOperationsAsync(
        string? operationsJson, string? operationsFile, TextWriter stderr, CancellationToken cancellationToken)
    {
        var hasInline = !string.IsNullOrWhiteSpace(operationsJson);
        var hasFile = !string.IsNullOrWhiteSpace(operationsFile);

        if (hasInline == hasFile)
        {
            ErrorWriter.WriteMessage("Provide exactly one of --operations or --operations-file.", stderr);
            return null;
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
                return null;
            }
        }
        else
        {
            operationsPayload = operationsJson!;
        }

        if (!TryParseOperations(operationsPayload, out var operations, out var opsError))
        {
            ErrorWriter.WriteMessage(opsError!, stderr);
            return null;
        }

        return operations;
    }

    /// <summary>
    /// Action for <c>economy inventory operation execute</c>: runs a transactional batch of operations.
    /// </summary>
    internal static async Task<int> RunOpsAsync(
        PlayFabApiClient client, EntityRef entity, string? collectionId,
        List<InventoryOperation> operations, string? idempotencyId,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken,
        bool confirmed)
    {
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
        var operationTokenOption = RequiredOption("--operation-token", "OperationToken an in-progress TransferInventoryItems or ExecuteTransferOperations returned.");

        var command = new Command("status", "Get the status of an inventory transfer")
        {
            collectionIdOption,
            operationTokenOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity that gave the items, the transfer's GivingEntity", EntityRequirement.Required, titleTarget: false);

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
            Output: "The transfer's current status. --output json writes OperationStatus.",
            Terminal: TerminalView.Record(
                new TerminalField("Status", nameof(GetInventoryOperationStatusResponse.OperationStatus), Subject: true)),
            Table: TableView.Record(
                [
                    new TableColumn("STATUS", nameof(GetInventoryOperationStatusResponse.OperationStatus), 32),
                ]),
            Examples: [
                new("Check a transfer from a player", "xbox playfab economy inventory operation status --entity title_player_account/TITLEPLAYER123 --operation-token OPERATIONTOKEN123"),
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

    internal static CommandPaging Paging(string pageSize, string token) =>
        new(pageSize, token, PageSizeOption: "--limit", TokenOption: "--continuation-token");

    /// <summary>The transactions a write recorded, which 'inventory transaction list' shows.</summary>
    private static IEnumerable<StatusRow> TransactionRows(JsonElement response) =>
        [StatusRow.Field("Transactions", TerminalValues.Text(response, nameof(AddInventoryItemsResponse.TransactionIds)))];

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
    internal static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    #endregion
}
