---
title: Commands
description: The command reference for the CLI, with its global options, output formats, and a page for every command.
---

# Commands

This page is the command reference for the XBOX CLI. It covers `xbox` itself: the
global options, output formats, and exit codes every command shares. Each command below has its
own page, and each `playfab` service has a page under `commands/playfab/`. Run
`xbox <command> --help` to see the same reference in your terminal.

Help labels Experimental commands whose CLI contract might change or be removed.
See [Experimental commands](cli-command-lifecycle.md).

## Core commands

| Command | Description |
| --- | --- |
| [`auth`](commands/auth.md) | Sign in with Microsoft Entra ID. |
| [`context`](commands/context.md) | Save default values, such as the seller and PlayFab title, for later commands. |
| [`game`](commands/game.md) | List, get, and create Partner Center games. |
| [`seller`](commands/seller.md) | List the Partner Center sellers available to the signed-in developer. |
| [`sandbox`](commands/sandbox.md) | List, get, and create XBOX sandboxes. |
| [`audience`](commands/audience.md) | List, get, create, and update a seller's Playtest audiences, and request their access codes (Experimental). |
| [`package`](commands/package.md) | List and get game packages (Experimental). |
| [`playtest`](commands/playtest.md) | List, get, diff, create, update, publish, and delete the playtests of a game. |
| [`store-listing`](commands/store-listing.md) | Get a game's Store listing text in one language (Experimental). |
| [`age-rating`](commands/age-rating.md) | Get a game's age ratings (Experimental). |
| [`pc`](commands/pc.md) | Get or switch the XBOX sandbox this Windows PC uses (Experimental). |
| [`test-account`](commands/test-account.md) | Create, update, and delete XBOX test account batches, follow their creation jobs, read batches, and look up an account's batch and whether its access expired. |
| [`playfab`](commands/playfab.md) | Inspect and manage PlayFab services. |
| [`xbl`](commands/xbl.md) | Manage XBOX services configuration (Experimental). |

## Support commands

| Command | Description |
| --- | --- |
| [`info`](commands/info.md) | Show version and getting-started links. |
| [`upgrade`](commands/upgrade.md) | Check for a newer CLI release, and install it through WinGet or Homebrew. |
| [`feedback`](commands/feedback.md) | Open a bug-report draft with CLI environment information. |
| [`completion`](commands/completion.md) | Print a shell completion script. |
| [`help`](commands/help.md) | Show help for any command. |

## Global options

A command's Help lists the options it accepts. `--playfab-title-id`, `--profile`, `--client-id`,
`--tenant-id`, and `--scopes` belong to the commands in the **Applies to** column, so they go
after the command:

```bash
xbox playfab title-data get --playfab-title-id ABC123
```

Passing one to a command it doesn't apply to, or before the command, fails with exit code 1:

```text
Unrecognized command or argument '--playfab-title-id'.
Unrecognized command or argument 'ABC123'.
--playfab-title-id doesn't apply to 'xbox xbl config list'.
```

| Option | Applies to | Description |
| --- | --- | --- |
| `--playfab-title-id <id>` | `playfab` commands that act on a title | The PlayFab title to target. Wins over `XBOX_PLAYFAB_TITLE_ID` and the saved title, and changes neither. See [Context](commands/context.md). |
| `--profile <name>` | Commands that use saved values, and `context get`, `set`, and `unset` | Use the values saved in this profile. Defaults to `XBOX_PROFILE`, then `default`. See [Profiles](commands/context.md#profiles). |
| `--client-id <id>` | Commands that sign in | Override `AzureAd:ClientId`. Refused when signing in as a service principal. |
| `--tenant-id <id>` | Commands that sign in | Override `AzureAd:TenantId`. Refused when signing in as a service principal. |
| `--scopes <scopes>` | Commands that sign in | Override `AzureAd:Scopes`. |
| `--output <format>`, `-o` | Commands with a result | `terminal` (the default), `json`, `json-compact`, or `table` on commands that support it. Defaults to `XBOX_OUTPUT` when it's set. See [Output formats](#output-formats). |
| `--data-only` | `playfab` commands | Write only the `data` field of the PlayFab response. See [Response envelope](commands/playfab.md#response-envelope). |
| `--confirm`, `--yes`, `-y` | `playfab` commands, and commands whose page lists it | Give, on the command line, the confirmation a command that asks first would otherwise ask for. See [Safety](safety.md). |
| `--no-input` | All commands | Turn off the CLI's own questions: a command that needs an answer fails instead. It never confirms anything; pass `--confirm` for that. See [Prompts](#prompts). |
| `--verbose` | All commands | Write diagnostic detail to stderr, including where each [saved value](commands/context.md#how-commands-use-saved-values) a command used came from. |
| `--disable-telemetry` | All commands | Turn off anonymous product-usage telemetry for this run. See [Telemetry](telemetry.md). |

Options override settings and environment variables; see [Configuration](configuration.md).

## Prompts

At a terminal, some commands ask a question on stderr before they continue, as a row such as
`? Confirm     Create "Nod Arena"?         [y/N]`. A command asks only when both stdin and
stderr are a terminal and `--no-input` isn't set. Otherwise, a command that needs an answer fails
and names the option that supplies it, such as `--confirm` or `--password-file`.

A `[y/N]` question goes ahead only when you answer `y` or `yes`. A destructive PlayFab
operation asks you to type `yes`. See [Safety and destructive operations](safety.md).

`--no-input` turns off only the CLI's own questions, and it never answers one:

- `auth login` fails with `--no-input`, because it signs you in through a browser.
- `feedback` fails with `--no-input` unless you also pass `--no-browser`, because no option
  answers yes to opening a browser.
- `pc sandbox set --confirm --no-input` still waits for you to accept the Windows User Account
  Control (UAC) prompt.

## Output formats

Commands write their result to stdout, and their steps, progress, prompts, warnings, and errors
to stderr.

| Format | Output |
| --- | --- |
| `terminal` | The default. Output designed for reading: a record's fields, a list, or a command's steps and result. |
| `json` | Pretty-printed JSON. |
| `json-compact` | Single-line JSON. |
| `table` | A plain text table, on commands whose page says they accept it. |

For example, `playtest get` shows a playtest's fields:

```console
$ xbox playtest get 11111111-2222-3333-4444-555555555555 --store-id 9N0000000000
Name        Nod Arena alpha
Status      Live
Window      Dec 4 → Dec 18, 2026   14 days · UTC
Audiences   2 audiences
Packages    PC · XBOX Series X|S
ID          11111111-2222-3333-4444-555555555555
Share       msxbox://playtest/?productId=9N0000000001
ETag        "v9"
```

The terminal format is for reading, and its layout and wording can change in any release. It's
the default even when stdout is a pipe or a file, which then gets the same text without color or
animation. Setting the `NO_COLOR` environment variable also turns color off.

To change the default for every command, set the `XBOX_OUTPUT` environment variable to one of
these formats; `--output` still wins. A command without a table view ignores
`XBOX_OUTPUT=table` and writes its terminal format. See [Configuration](configuration.md#settings).

Colors adapt to a light or dark terminal background. If they're wrong for yours, set the
`COLORFGBG` environment variable to `0;15` for a light background or `15;0` for a dark one.

PlayFab commands wrap each JSON result in a response envelope that `--data-only` removes; see
[Response envelope](commands/playfab.md#response-envelope). `--data-only` affects only JSON
output.

File operations, such as `playfab file upload`, write nothing to stdout and report what they
did on stderr; see [Files](commands/playfab/file.md#output).

### Table output

Tables are for reading at a terminal, and their columns might change in any release. A command
without a table view refuses `table`:

```console
$ xbox playfab api /Admin/GetTitleData --output table
✗ Error       Output format 'table' is not available for this command, because it does not declare a
              table view. Omit --output to get this command's default output.
```

### Progress

Commands that read many pages, such as `game list`, or wait on a request or job, such as
`xbl config publish` and `game create`, show their progress on one line of stderr:
`⠋ Reading games...  1646 found · 25 pages  [1m 24s]`. The line appears only when stderr is a
terminal, and it's erased before the result.

## Exit codes

These exit codes are shared by every command. Commands that change something can add their
own, such as `3` when a change's outcome is unknown, and their pages list them.

| Exit code | Meaning |
| --- | --- |
| `0` | The command succeeded. |
| `1` | The command failed. The error is on stderr. |
| `130` | You pressed Ctrl+C while the command was reading, waiting, or asking for confirmation. Ctrl+C at a confirmation prompt changes nothing. Nothing more is written, unless the command had already sent a change, as described below. |

A failed command writes its error to stderr as rows: a row naming the failure, followed by
rows such as its HTTP status and correlation ID when it has them. The wording can change in any
release. With `--output json` or `json-compact`, these failures are written as JSON on stderr
instead, indented or on one line:

- A PlayFab error; see [PlayFab error responses](playfab-api.md#error-responses).
- An error the service returns to an `xbl` or `test-account` command; see
  [XBOX services errors](commands/xbl.md#errors) and
  [Errors when reading batches](commands/test-account.md#errors-when-reading-batches).
- A failure of `auth status`; see [Auth](commands/auth.md#auth-status).
- A `playfab title-data set` or `delete` that stops partway; see
  [When a multi-key write stops partway](commands/playfab/title-data.md#when-a-multi-key-write-stops-partway).

Other failures are rows whatever `--output` is. With `--confirm`, a command that would ask before
a change still writes the rows that say what it changes to stderr, before its result or error, so
stderr can hold more than the JSON document; see [What asks first](safety.md#what-asks-first).
A usage error, such as an unknown command or option, writes the error and usage to stderr; see
[Help](commands/help.md).

If you press Ctrl+C after a command sent a change, it says on stderr whether the change might
have been made. It exits with the code its page documents, or `1` for a PlayFab command. Check
before you run it again; see
[An interrupted write reports that its outcome is unknown](safety.md#an-interrupted-write-reports-that-its-outcome-is-unknown).

## Safety

Many commands change production titles, sellers, and games, and only PlayFab operations whose
names start with `Get`, `List`, or `Search` are read-only. Read
[Safety and destructive operations](safety.md) before you run commands that change something.
