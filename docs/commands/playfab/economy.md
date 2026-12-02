---
title: Economy
description: Inspect and modify Economy v2 inventory items, collections, and transactions, and run batched inventory operations.
---

# Economy

Read and change PlayFab Economy v2 inventory with `playfab economy inventory`, including
collections, transaction history, and batched inventory operations.

Every inventory command requires the entity whose inventory to read or change, as
`--entity <type>/<id>`, such as `--entity title_player_account/TITLEPLAYER123`. You can pass
`--entity-type` and `--entity-id` instead, but not both forms. There's no default: PlayFab
runs these commands as the title, which has no inventory and can change any player's; see
[How PlayFab authentication works](../../authentication.md#how-playfab-authentication-works).
For a player, pass their title player account ID, not their master player account ID;
[`playfab player account get`](player.md) returns it as
`UserInfo.TitleInfo.TitlePlayerAccount.Id`. `--collection-id` selects an inventory
collection other than `default`.

`operation execute` refuses a batch that contains a `Delete` operation unless you pass
`--confirm` (`--yes`, `-y`), even in a terminal. Other inventory changes run without asking.
See [Safety and destructive operations](../../safety.md).

## Inventory items

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory list` | `/Inventory/GetInventoryItems` | `--entity` required; optional `--collection-id`, `--limit`, `--continuation-token`, `--filter`. |
| `playfab economy inventory add` | `/Inventory/AddInventoryItems` | `--entity` required; optional `--collection-id`, `--idempotency-id`. The item: `--item-id` with optional `--stack-id`, or an `InventoryItemReference` JSON object with `--item`. `--amount` sets the quantity. |

- `inventory list` returns one page of `--limit` items, 10 by default. When more exist, the
  command says so on stderr and shows the `--continuation-token` that gets the next page.
  With `--output json`, the token is the response's `ContinuationToken`.
- `--filter` is an OData filter over the item properties `type`, `id`, and `stackId`.
- `inventory add` shows the transactions it recorded, not the changed inventory. With
  `--output json`, it writes `ETag`, `IdempotencyId`, and `TransactionIds`. Run
  `inventory list` to see the result.

## Inventory collections

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory collection list` | `/Inventory/GetInventoryCollectionIds` | `--entity` required; optional `--limit`, `--continuation-token`. |

## Inventory operations

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory operation execute` | `/Inventory/ExecuteInventoryOperations` | `--entity` required; optional `--collection-id`, `--idempotency-id`. The operations, as a JSON array, with exactly one of `--operations` or `--operations-file`. |
| `playfab economy inventory operation status` | `/Inventory/GetInventoryOperationStatus` | `--operation-token` and `--entity` required; optional `--collection-id`. |

`operation execute` runs the batch as one transaction. Like `inventory add`, it returns
`ETag`, `IdempotencyId`, and `TransactionIds` for the whole batch. Run `inventory list` or
`inventory transaction list` to see what it did.

`operation status` checks an inventory transfer that hadn't finished when its request
returned. `TransferInventoryItems` and `ExecuteTransferOperations` return an
`OperationToken` while their `OperationStatus` is `InProgress`; pass that token, and the
transfer's `GivingEntity` as `--entity`. The CLI has no command for
those transfer APIs, so call them with [`playfab api`](api.md). A transaction ID isn't an
operation token, and PlayFab rejects one with `Bad OperationToken.`

## Inventory transactions

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab economy inventory transaction list` | `/Inventory/GetTransactionHistory` | `--entity` required; optional `--collection-id`, `--limit`, `--continuation-token`, `--filter`, `--order-by`. |

`--filter` can refer to `timestamp`, `transactionid`, `apiname`, and `operationtype`.
`--order-by` accepts `timestamp asc` or `timestamp desc`.

## Table output

These commands accept `--output table`; `inventory add` and `operation execute` don't. See
[Table output](../../commands.md#table-output).

| Command | Columns |
| --- | --- |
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
