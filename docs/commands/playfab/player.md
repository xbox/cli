---
title: Player accounts
description: Look up a player's account information from their PlayFab ID.
---

# Player accounts

The `playfab player` command family is Experimental. Its CLI interface might change
or be removed based on feedback.

Read a player's account information.

| Command | PlayFab API path | Description |
| --- | --- | --- |
| `playfab player account get` | `/Admin/GetUserAccountInfo` | Get a player's account from their PlayFab ID. |

`player account get` requires `--playfab-id` or [`--player`](#name-a-player-with---player), and
doesn't accept `--output table`.

```bash
xbox playfab player account get --playfab-id PLAYER123 --playfab-title-id ABC123
```

To find the account of a player you know by their XBOX user ID (XUID), or another platform ID:

```bash
xbox playfab player account get --player xbox/2533274900000001 --playfab-title-id ABC123
```

## Which ID to pass

`--playfab-id` takes the player's **master player account ID**, the PlayFab ID that
PlayFab's player sign-in APIs return.

PlayFab also gives every player a **title player account ID**. It looks the same, 16
hexadecimal characters, and Game Manager shows both, but `GetUserAccountInfo` rejects it:

```console
$ xbox playfab player account get --playfab-id TITLEPLAYER123 --playfab-title-id ABC123
✗ AccountNotFound  User not found              HTTP 400 · code 1001
```

If a lookup fails for a player you know exists, check that you passed the master player
account ID.

The command can't look a player up by email, username, or display name. Find the player in
Game Manager to get their PlayFab ID first. To look a player up by a platform ID, pass
[`--player`](#name-a-player-with---player).

## Name a player with `--player`

Commands that act on one player take `--player`, which names the player by whichever ID you
have, and looks up the ID the command needs:

| `--player` | Names the player by |
| --- | --- |
| `PLAYER123` or `master/PLAYER123` | Their PlayFab ID (master player account ID) |
| `title/TITLEPLAYER123` | Their title player account ID in the title |
| `xbox/2533274900000001` | Their XBOX user ID (XUID), in the `RETAIL` sandbox |
| `xbox/2533274900000001@XDKS.1` | Their XUID, in the development sandbox `XDKS.1` |
| `psn/1000000000000000001` | Their PlayStation Network (PSN) account ID, in PSN production |
| `steam/76561190000000001` | Their 64-bit SteamID |
| `nintendo/0123456789abcdef` | Their Nintendo Service Account ID, in Nintendo's default environment |

These commands take `--player`:

| Commands | Instead of | Uses the player's |
| --- | --- | --- |
| [`playfab economy inventory`](economy.md) commands | `--entity` | title player account |
| [`playfab file`](file.md) commands | `--entity` | title player account |
| [`playfab experiment treatment get`](experiment.md) | `--entity` | title player account |
| [`playfab group`](group.md) commands that take `--entity` | `--entity` | title player account |
| [`playfab player-data`](player-data.md) commands | `--playfab-id` | PlayFab ID |
| `playfab player account get` | `--playfab-id` | PlayFab ID |
| [`playfab privacy`](privacy.md) commands | `--playfab-id` | PlayFab ID |

`--player` can't be used with `--playfab-id`, `--entity`, `--entity-type`, or `--entity-id`.
`group member add`, `remove`, and `change-role`, which take several members, don't take it.

When the command needs a different ID from the one you passed, it looks the player up in the
title first, and shows what it found as a row on stderr. A command that changes something
always shows the row, before its request is sent; a command that only reads shows it with
`--verbose`. The value is the player's PlayFab ID, and the detail names what you passed and,
for a command that uses the title player account, its ID:

```text
· Player      PLAYER123                   xbox/2533274900000001 · title player account TITLEPLAYER123
```

Output on stdout is the same as with `--playfab-id` or `--entity`.

A player is found by their XUID only in the sandbox they signed in from, so for a test account
that signs in from a development sandbox, add the sandbox after `@`. A player who signed in only
from a PSN or Nintendo development environment isn't found by their platform ID; pass their
PlayFab ID instead. When a player isn't found, the command exits 1 before its request is sent:

```console
$ xbox playfab file list --player xbox/2533274900000001 --playfab-title-id ABC123
✗ Error       No player in title ABC123 is linked to xbox/2533274900000001 in the RETAIL sandbox.
              For a player who signs in from a development sandbox, add it, as
              xbox/2533274900000001@XDKS.1.
```

## What comes back

By default, the command shows the player's display name, their PlayFab ID and title player
account ID, and which platform accounts they've linked. Other commands, such as
[`playfab file`](file.md), take the title player account ID. `--output json` writes the
player's full account record, including each linked platform account's IDs:

```bash
xbox playfab player account get --playfab-id PLAYER123 --playfab-title-id ABC123 --output json --data-only
```

```json
{
  "UserInfo": {
    "PlayFabId": "PLAYER123",
    "Created": "2026-08-27T16:03:09.477Z",
    "TitleInfo": {
      "Origination": "CustomId",
      "DisplayName": "Hero",
      "isBanned": false,
      "TitlePlayerAccount": { "Id": "TITLEPLAYER123", "Type": "title_player_account" }
    },
    "SteamInfo": { "SteamId": "76561197960287930", "SteamCountry": "US" },
    "PsnInfo": { "PsnAccountId": "1234567890", "PsnOnlineId": "player1" },
    "PrivateInfo": { "Email": "player@example.com" }
  }
}
```

The record can include personal information, such as the player's email address. PlayFab
recommends not storing it locally, so take care where you save or pipe the output.
