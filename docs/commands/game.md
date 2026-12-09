---
title: Games
description: List a seller's Partner Center games, look one up, create a game, and check on its creation job.
---

# Games

The `game` commands list a seller's Partner Center games, look one up by Store ID, XBOX title ID,
or name, create a game, and check on its creation job.

Each command acts on one seller, from `--seller-id` or your saved seller; see
[Context](context.md). If you belong to several sellers, see
[this known issue](../known-issues.md#xbox-game-commands-ignore---seller-id): these commands can
use another seller.

## Commands

| Command | Description |
| --- | --- |
| `game list` | List every game for the seller. |
| `game get` | Get games by Store ID, XBOX title ID, or name keyword. |
| `game create` | Create a game, then wait for its creation job. |
| `game job get` | Read the current state of a game-creation job. |

## Arguments

| Argument | Command | Description |
| --- | --- | --- |
| `[title-id]` | `get` | An XBOX title ID: one to eight hexadecimal digits, with an optional `0x` prefix, such as `1234ABCD`. `42` means `0x00000042`. Defaults to your saved title unless you pass `--store-id` or `--keyword`; see [Context](context.md). |
| `<job-id>` | `job get` | The creation job ID that `game create` prints. |

## Options

| Option | Commands | Description |
| --- | --- | --- |
| `--seller-id <id>` | all | Partner Center seller ID. |
| `--base-url <url>` | all | Base URL for requests, overriding the `XboxPartner:BaseUrl` configuration key. |
| `--store-id <id>` | `get` | Microsoft Store ID of the game, such as `9N0000000000`. Can be combined with `title-id` to narrow the result. |
| `--keyword <text>` | `get` | Find games whose name contains this text, ignoring case. Can't be combined with `title-id` or `--store-id`. |
| `-d`, `--details` | `list`, `get` | Show every field of each game. Can't be combined with `--output`. |
| `--name <name>` | `create` | Required. The game's name. |
| `--supported-device <device>` | `create` | Required. `xbox` or `desktop`; repeat the option for both. `xbox` needs an [XBOX game program](#creating-a-game). |
| `--sandbox-id <id>` | `create` | The game's development sandbox. It must be an existing Shared sandbox; [`sandbox get`](sandbox.md) shows a sandbox's type. |
| `--confirm`, `--yes`, `-y` | `create` | Create the game without the confirmation prompt. |
| `--output <format>` | all | `terminal` (default), `json`, or `json-compact`; `table` on `list` and `get` only. |

`game get` finds games by `title-id`, `--store-id`, or `--keyword`. The positional value is
always an XBOX title ID; when it looks like a Store ID, the error suggests the same command with
`--store-id`:

```text
title-id must be one to eight hexadecimal digits, with an optional 0x prefix. 9N0000000000 looks like a Store ID. Did you mean:
  xbox game get --store-id 9N0000000000 --seller-id 1234567
```

## Listing and lookup

```bash
xbox game list --output table
xbox game get
xbox game get --store-id 9N0000000000
xbox game get 1234ABCD --details
xbox game get --keyword "nod arena" --output table
```

`game list` returns the seller's whole catalog, and `game get` with `--keyword` searches all of
it. A large catalog can take a few minutes to read, and the command shows its
[progress](../commands.md#progress) on stderr. There's no paging option. If a request fails,
the command prints no partial results, and writes the correlation ID to stderr. Each request
times out after two minutes; to change it, set `XboxPartner:TimeoutSeconds` (see
[Configuration](../configuration.md)).

## Output

By default, `list` and `get` show each game's name, XBOX title ID, and Store ID, a row each, and
how many games there are. `create` and `job get` show the job's state, with its job ID, product
ID, and any errors.

`--output json` writes one `games` array. Each game has these fields:

| Field | Description |
| --- | --- |
| `productId` | The Partner Center product ID. |
| `storeId` | The Microsoft Store ID. |
| `xboxTitleId` | The XBOX title ID: eight uppercase hexadecimal digits, without `0x`, such as `"1234ABCD"`. `null` when the game has no valid title ID. |
| `SCID` | The service configuration identifier (SCID), such as `"00000000-0000-0000-0000-00001234ABCD"`. The key is upper case. `null` when `xboxTitleId` is. |
| `name` | The game's name. |
| `primaryDevelopmentSandbox` | The game's development sandbox, or `null`. |
| `deviceFamilies` | The supported devices, such as `["xbox", "desktop"]`. `null` or `[]` when none are listed. |
| `packageIdentityName`, `packageIdentityPublisher`, `packageFamilyName` | The game's package identity. |
| `msaAppId` | The Microsoft account (MSA) app ID. |

`game create` and `game job get` write the creation job. Its `game` field, with the same fields,
appears once the game exists.

### Table output

`list` and `get` accept `--output table`, with one row per XBOX title ID and these columns:
`TITLE ID`, `STORE IDS`, `PRODUCT NAME`, `MSA APP ID`, and `PACKAGE FAMILY NAME`. A title's
Store IDs and other values share its row, and long values are truncated. `create` and `job get`
refuse `--output table`.

### Details view

`--details` shows every identifier of each game, including the SCID and development sandbox,
without truncating, ordered by XBOX title ID and then name. Missing values show as `-`. With
`--output table`, the result count and duration go to stderr.

## Creating a game

Neither the CLI nor Partner Center can delete a game. If you belong to several sellers,
check [the known issue](../known-issues.md#xbox-game-commands-ignore---seller-id) first: the game
can be created in another seller.

To create a game for XBOX consoles, your Partner Center account must be in an XBOX game program,
such as [ID@XBOX](https://developer.microsoft.com/games/partner). Without one, Partner Center
refuses `--supported-device xbox`, and the creation job fails.

To create a game for XBOX consoles and PC:

```bash
xbox game create --name "Nod Arena" --supported-device xbox --supported-device desktop --sandbox-id TESTSB.42 --seller-id 1234567
```

To create a game for PC only, which doesn't need an XBOX game program:

```bash
xbox game create --name "Nod Arena" --supported-device desktop --seller-id 1234567
```

`game create` asks before it creates the game; without a terminal, it needs `--confirm`.

The command sends the request once, waits up to two minutes for the creation job, and writes the
finished job to stdout. It retries brief failures reading the job, such as throttling or a dropped
connection. Unless the game is created, stderr gives the job ID, the request's correlation ID, and
commands to check on the job. If the wait ends first, or the job can't be read, the command exits
`4` and writes nothing to stdout. The job keeps running: check it with `game job get`, and don't
create the game again.

If the request fails, the exit code and stderr say whether a game might have been created:

- **No game was created** (exit `1`) when the request wasn't sent, or the service refused it, such
  as with a `400` for a sandbox the game can't use. Fix the problem and run the command again.
- **The outcome is unknown** (exit `3`) after Ctrl+C, a server error, a timeout, or a lost
  connection once the request was sent. Check `game list` with the command printed on stderr before
  you try again.

## Checking a creation job

```bash
xbox game job get 11111111-2222-3333-4444-555555555555 --output json-compact
```

`job get` only reads, so you can run it as often as you like. A job that succeeded can still
report problems in its `errors` field.

## Exit codes

| Exit code | Meaning |
| --- | --- |
| `0` | The job succeeded. For `job get`, also when the job is still running. |
| `1` | The command failed. For `create`, no game was created. |
| `2` | The job ended without creating the game. See its `errors` field. |
| `3` | `create` sent the request, but its outcome is unknown, because of Ctrl+C, a timeout, a lost connection, or a server error. Check with the `game list` command stderr shows before you run it again. |
| `4` | `create`'s job started, but it hadn't finished when the wait ended, you pressed Ctrl+C, or the job couldn't be read. Check it with the `game job get` command stderr shows. |
| `130` | You pressed Ctrl+C at the confirmation prompt or while the command was reading. Nothing was sent or changed, and nothing more is written. |

## End-to-end example

Save your seller once, with its ID from [`xbox seller list`](seller.md):

```bash
xbox context set seller-id <SELLER_ID>
```

Then create a game, which uses it:

```bash
xbox game create --name "Nod Arena" --supported-device xbox --supported-device desktop --sandbox-id TESTSB.42
```

If the wait ends before the job does, check the job instead of creating the game again. Use the job
ID that `game create` printed on stderr:

```bash
xbox game job get 11111111-2222-3333-4444-555555555555 --output json-compact
```

Once the job succeeds, find the game:

```bash
xbox game get --keyword "Nod Arena" --output table
```
