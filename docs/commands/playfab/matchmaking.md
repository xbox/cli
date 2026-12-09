---
title: Matchmaking
description: Read a PlayFab title's matchmaking queues and their rules.
---

# Matchmaking

The `playfab matchmaking` command family is Experimental. Its CLI interface might change
or be removed based on feedback.

`playfab matchmaking` reads a title's PlayFab matchmaking queues. A queue sets how many
players a match needs, the rules that decide which tickets match, and whether a match gets
a Multiplayer Servers (MPS) server. These commands change nothing.

## Commands

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab matchmaking queue list` | `/Match/ListMatchmakingQueues` | None. |
| `playfab matchmaking queue get` | `/Match/GetMatchmakingQueue` | `--queue-name` required. |

`queue get` shows the queue's sizes, server allocation, and build. Pass `--output json` to see its rules.

To create tickets, read them, or cancel them, call the `/Match/` APIs with
[`playfab api`](api.md).

## Table output

`queue list` accepts `--output table`, with the columns `NAME`, `MIN`, `MAX`, `SERVER`, and
`BUILD`. `queue get` doesn't. See [Table output](../../commands.md#table-output).

## Examples

List the title's queues, and read one:

```bash
xbox playfab matchmaking queue list --playfab-title-id ABC123
xbox playfab matchmaking queue get --queue-name NodArenaRanked --playfab-title-id ABC123
```
