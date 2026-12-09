---
title: Economy
description: Read the Economy v2 catalog, inspect and modify inventory items, collections, and transactions, and run batched inventory operations.
---

# Economy

Read a title's PlayFab Economy v2 catalog with `playfab economy catalog`. Read and change
inventory with `playfab economy inventory`, including collections, transaction history, and
batched inventory operations.

Commands with `--limit` return one page of that many items, 10 by default. When more exist,
the command shows on stderr the `--continuation-token` that gets the next page. With
`--output json`, the token is the response's `ContinuationToken`.

## Catalog

The `playfab economy catalog` commands are Experimental. Their CLI interface might change or
be removed based on feedback. They read the catalog as the title, and change nothing.

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy catalog item get` | `/Catalog/GetItem` | The item: `--item-id`, or `--alternate-id-type` and `--alternate-id-value`. |
| `playfab economy catalog item search` | `/Catalog/SearchItems` | Optional `--search`, `--filter`, `--order-by`, `--limit`, `--continuation-token`. |
| `playfab economy catalog item status` | `/Catalog/GetItemPublishStatus` | The item, as for `item get`. |
| `playfab economy catalog draft list` | `/Catalog/GetEntityDraftItems` | Optional `--filter`, `--limit`, `--continuation-token`. |
| `playfab economy catalog draft get` | `/Catalog/GetDraftItem` | The item, as for `item get`. |

- `item` commands read published items, the ones players see. `draft` commands read the
  working copy, which players see once it's published. When a draft change
  doesn't reach players, compare `draft get` with `item get`, and check `item status`.
- An alternate ID is an ID the title assigns, such as a `FriendlyId`. Pass its type and value
  together.
- `draft list` lists the drafts the title created. To read a draft a player created, use
  `draft get` with its ID.
- `draft get --output json` can return pre-authenticated URLs for the draft's content and
  images, which grant access for one hour.
- `item search` reads a copy of the catalog that can trail a publish by a few minutes. To
  check one item right after publishing it, use `item get` or `item status`.
- `--search` matches item text, such as titles and keywords. `--filter` is an OData filter,
  such as `"type eq 'bundle'"`, and `--order-by` sorts, such as `"lastModifiedDate desc"`.

## Inventory

Every inventory command requires the entity whose inventory to read or change, as
`--entity <type>/<id>`, such as `--entity title_player_account/TITLEPLAYER123`. You can pass
`--entity-type` and `--entity-id` instead, but not both forms. There's no default: PlayFab
runs these commands as the title, which has no inventory and can change any player's; see
[How PlayFab authentication works](../../authentication.md#how-playfab-authentication-works).
For a player, pass their title player account ID, not their master player account ID, or name
the player with [`--player`](player.md#name-a-player-with---player), such as `--player PLAYER123` or
`--player xbox/2533274900000001`. `--collection-id` selects an inventory
collection other than `default`.

`operation execute` refuses a batch that contains a `Delete` operation unless you pass
`--confirm` (`--yes`, `-y`), even in a terminal. Other inventory changes run without asking.
With `--player` in any form but `title/`, such a batch also refuses a title from saved context or
`XBOX_PLAYFAB_TITLE_ID`, since the player is looked up in that title; pass `--playfab-title-id`.
See [Safety and destructive operations](../../safety.md).

### Inventory items

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory list` | `/Inventory/GetInventoryItems` | `--entity` or `--player` required; optional `--collection-id`, `--limit`, `--continuation-token`, `--filter`. |
| `playfab economy inventory add` | `/Inventory/AddInventoryItems` | `--entity` or `--player` required; optional `--collection-id`, `--idempotency-id`. The item: `--item-id` with optional `--stack-id`, or an `InventoryItemReference` JSON object with `--item`. `--amount` sets the quantity. |

- `--filter` is an OData filter over the item properties `type`, `id`, and `stackId`.
- `inventory add` shows the transactions it recorded, not the changed inventory. With
  `--output json`, it writes `ETag`, `IdempotencyId`, and `TransactionIds`. Run
  `inventory list` to see the result.

### Inventory collections

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory collection list` | `/Inventory/GetInventoryCollectionIds` | `--entity` or `--player` required; optional `--limit`, `--continuation-token`. |

### Inventory operations

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory operation execute` | `/Inventory/ExecuteInventoryOperations` | `--entity` or `--player` required; optional `--collection-id`, `--idempotency-id`. The operations, as a JSON array, with exactly one of `--operations` or `--operations-file`. |
| `playfab economy inventory operation status` | `/Inventory/GetInventoryOperationStatus` | `--operation-token`, and `--entity` or `--player`, required; optional `--collection-id`. |

`operation execute` runs the batch as one transaction. Like `inventory add`, it returns
`ETag`, `IdempotencyId`, and `TransactionIds` for the whole batch. Run `inventory list` or
`inventory transaction list` to see what it did.

`operation status` checks an inventory transfer that hadn't finished when its request
returned. `TransferInventoryItems` and `ExecuteTransferOperations` return an
`OperationToken` while their `OperationStatus` is `InProgress`; pass that token, and the
transfer's `GivingEntity` as `--entity`. The CLI has no command for
those transfer APIs, so call them with [`playfab api`](api.md). A transaction ID isn't an
operation token, and PlayFab rejects one with `Bad OperationToken.`

### Inventory transactions

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory transaction list` | `/Inventory/GetTransactionHistory` | `--entity` or `--player` required; optional `--collection-id`, `--limit`, `--continuation-token`, `--filter`, `--order-by`. |

`--filter` can refer to `timestamp`, `transactionid`, `apiname`, and `operationtype`.
`--order-by` accepts `timestamp asc` or `timestamp desc`.

## Table output

These commands accept `--output table`. `catalog item status`,
`inventory add`, and `operation execute` don't. See
[Table output](../../commands.md#table-output).

| Command | Columns |
| --- | --- |
| `playfab economy catalog item get` | `ID`, `TITLE`, `TYPE`, `MODIFIED` |
| `playfab economy catalog item search` | `ID`, `TITLE`, `TYPE`, `MODIFIED` |
| `playfab economy catalog draft list` | `ID`, `TITLE`, `TYPE`, `MODIFIED` |
| `playfab economy catalog draft get` | `ID`, `TITLE`, `TYPE`, `MODIFIED` |
| `playfab economy inventory list` | `ID`, `TYPE`, `STACK`, `AMOUNT` |
| `playfab economy inventory collection list` | `COLLECTION ID` |
| `playfab economy inventory transaction list` | `TRANSACTION ID`, `TIMESTAMP`, `API`, `OPERATION` |
| `playfab economy inventory operation status` | `STATUS` |

```bash
xbox playfab economy inventory list --entity title_player_account/TITLEPLAYER123 --output table --playfab-title-id ABC123
```

```text
ID                                    TYPE      STACK    AMOUNT
------------------------------------  --------  -------  ------
11111111-2222-3333-4444-555555555555  currency  default  500
22222222-3333-4444-5555-666666666666  bundle    default  1
```

## Examples

Find bundles and compare an item's draft with what players
see:

```bash
xbox playfab economy catalog item search --filter "type eq 'bundle'" --playfab-title-id ABC123
xbox playfab economy catalog draft get --alternate-id-type FriendlyId --alternate-id-value nod-arena-bundle --playfab-title-id ABC123
xbox playfab economy catalog item get --alternate-id-type FriendlyId --alternate-id-value nod-arena-bundle --playfab-title-id ABC123
xbox playfab economy catalog item status --item-id 11111111-2222-3333-4444-555555555555 --playfab-title-id ABC123
```

Read one player's inventory, collections, and transaction history:

```bash
xbox playfab economy inventory list --entity title_player_account/TITLEPLAYER123 --limit 50 --data-only --output json-compact --playfab-title-id ABC123
xbox playfab economy inventory collection list --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123
xbox playfab economy inventory transaction list --entity title_player_account/TITLEPLAYER123 --order-by "timestamp desc" --playfab-title-id ABC123
```

Add one of an item to a player's inventory:

```bash
xbox playfab economy inventory add --entity title_player_account/TITLEPLAYER123 --item-id 11111111-2222-3333-4444-555555555555 --amount 1 --idempotency-id 22222222-3333-4444-5555-666666666666 --playfab-title-id ABC123
```

Run a batch of inventory operations from `ops.json`:

```bash
xbox playfab economy inventory operation execute --entity title_player_account/TITLEPLAYER123 --operations-file ops.json --idempotency-id 33333333-4444-5555-6666-777777777777 --playfab-title-id ABC123
```

If `ops.json` contains a `Delete` operation, add `--confirm`:

```bash
xbox playfab economy inventory operation execute --entity title_player_account/TITLEPLAYER123 --operations-file ops.json --confirm --playfab-title-id ABC123
```

Check a transfer that returned `"OperationStatus": "InProgress"`, using the
`OperationToken` from its response and the player who gave the items:

```bash
xbox playfab economy inventory operation status --entity title_player_account/TITLEPLAYER123 --operation-token OPERATIONTOKEN123 --playfab-title-id ABC123
```
