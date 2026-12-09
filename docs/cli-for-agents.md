---
title: Using the XBOX CLI from agents
description: How to set up an AI agent to use the XBOX CLI, and how the CLI signs in, chooses a target, writes output, and handles changes an agent makes.
---

# Using the XBOX CLI from agents

The XBOX CLI (`xbox`) is built to be run by AI agents and scripts as well as by people. Its
commands take explicit arguments, write JSON when you pass `--output json` or
`--output json-compact`, and send their errors to stderr with a nonzero exit code. This page is
for people who set up agents, and for agents: how to give an agent the CLI's skill, how to approve
the changes it makes, and how the CLI signs in, chooses what a command acts on, writes output, and
finds the right API.

## Give your agent the skill

The CLI includes an agent skill: Markdown that tells an agent where to start common tasks, to
learn commands from Help, and where to find how XBOX services behave. An agent reads it from the
CLI it's about to run, so it always matches the commands you have:

```bash
xbox --skill
```

To have your agent read it in every session, add a line like this to your project's `AGENTS.md`,
or `CLAUDE.md` for Claude Code:

```markdown
Before running `xbox`, run `xbox --skill` and follow it.
```

## Approving changes

The CLI acts with the signed-in user's permissions, usually admin rights on production titles
and sellers. It can't tell whether a person approved a change, because a command that asks for
confirmation also takes it on the command line. To approve each change yourself, use your
agent's own settings, such as permissions that ask before it runs a shell command.

[Safety and destructive operations](safety.md) lists which commands ask for confirmation and
the options that give it, which commands do something their names don't tell you, and what to
do when a change's outcome is unknown.

## Running without questions

Pass `--no-input` on every call except `xbox auth login`, which signs in through a browser and
refuses it. Without it, a command run in a terminal can stop and wait for an answer. With it, a
command that needs an answer fails instead, and names the option that supplies it, such as
`--confirm` or `--password-file`. `--no-input` turns off only the CLI's own questions, and never
confirms anything.

These commands still need a browser or the user:

- `xbox feedback` fails with `--no-input` unless you also pass `--no-browser`.
- `xbox pc sandbox set` still waits for the user to accept the Windows User Account Control (UAC)
  prompt.

## Signing in

```bash
xbox auth login                          # once, in the system browser
xbox auth status --output json-compact   # {"signedIn":true,"username":"...",...}
```

`auth status` exits with code 0 and reports `{"signedIn":false}` when nobody is signed in. A
nonzero exit means it couldn't check, and the error is on stderr.
PlayFab calls fail unless the signed-in user has Admin permission on the title. See
[Authentication](authentication.md).

## Choosing the title or seller

Pass the title or seller as a flag, such as `--playfab-title-id ABC123`. Without one, a
command uses an `XBOX_` environment variable or a value saved with `xbox context set`; see
[Context](commands/context.md) for which wins. Run `xbox context get --output json-compact` to
see what's saved, and confirm the title with the user once before calling anything
substantive.

## Reading output

Pass `--output json` or `--output json-compact` to every command whose data you read. Without
it, a command writes output designed for people, whose layout and wording can change in any
release, even when stdout is a pipe. Commands that write something other than data, such as
`xbox completion`'s shell script, write it the same way in every format. If you can set an environment variable for every command
you run, you can set `XBOX_OUTPUT=json-compact` once instead. A script you write for the user
should still pass `--output`; see [Output formats](commands.md#output-formats).

Combine `--data-only` and `--output json-compact` to get only the payload, on a single line:

```bash
xbox playfab api /Admin/GetTitleData --playfab-title-id ABC123 --data-only --output json-compact
```

```json
{"Data":{"MyKey":"my-value"}}
```

A failed call exits nonzero and writes its error to stderr. With `--output json` or
`json-compact`, an error a service returns, such as PlayFab's error JSON, is written as JSON;
other failures, and every failure in the default format, are written as rows whose wording can
change in any release. See [Exit codes](commands.md#exit-codes). With `--data-only`, stdout is
empty on an error.

Exit code `130` means the command was stopped with Ctrl+C before it finished. If it stopped at
a confirmation prompt, nothing was changed. If it stopped after sending a change, stderr says
so, and you must check before running it again; see [Exit codes](commands.md#exit-codes).

`playfab file upload`, `download`, and `delete` write nothing to stdout, and their stderr
messages might change between releases. See
[Files](commands/playfab/file.md#output).

Help marks **Experimental** commands, whose interface might change. See
[Experimental commands](cli-command-lifecycle.md).

### Rate limits

When an XBOX service answers HTTP 429, the CLI doesn't resend the request, though commands
that wait for an operation to finish retry a few throttled status reads before giving up. When
the service specifies a wait, the error says how many seconds, and JSON errors also carry it
as `retryAfterSeconds`. A 429 with error code
`rate_limited` means you sent too many requests in a short time.

## Finding the right PlayFab API

`xbox playfab api <api-path>` calls any PlayFab API operation. The path is
`/<Prefix>/<Operation>`, such as `/MultiplayerServer/ListBuildSummariesV2`, and the request
body is the operation's JSON request object. PlayFab documents both:

- The [PlayFab Swagger specs](https://github.com/PlayFab/API_Specs/tree/master/Swagger/PlayFab)
  are machine-readable. Each file lists its operations by path, with their request and
  response schemas and required fields. The files are named for PlayFab's API groups, not
  for the path's first segment, so search the files' `paths` for the operation: `/Catalog`
  and `/Inventory` are in `Economy.swagger.json`, and `/Match`, `/Lobby`, and
  `/MultiplayerServer` are in `Multiplayer.swagger.json`. Each operation's `security` field
  names the credential it accepts: `SecretKey`, `EntityToken`, `SessionTicket`, or `None`
  for operations that need no credential, such as player sign-in calls. Some operations also
  list their allowed entity token types in their description.
- The [PlayFab REST API reference](https://learn.microsoft.com/rest/api/playfab/) covers the
  same operations for people.

The CLI calls with the user's Microsoft Entra ID credentials in place of a title secret key or title
entity token, so operations that need a player `SessionTicket`, or accept only player or
game-server entity tokens, aren't authorized. When a call fails, its error response usually names what's wrong, such as
`InvalidParameter` or `MissingParameter`. See [PlayFab API integration](playfab-api.md) for
more.

In Git Bash on Windows, set `MSYS_NO_PATHCONV=1` for the command, because Git Bash otherwise
converts the API path into a Windows path before the CLI receives it. See
[Running from Git Bash on Windows](commands/playfab/api.md#running-from-git-bash-on-windows).

## Secrets and credentials

- A body passed with `--body` is part of the command line, so it shows in shell history and
  process listings; a body read from a file with `--body-file` doesn't.
  `playfab mps certificate upload` and `playfab mps secret upload` refuse `--body`, because
  their body always holds a secret.
- A service principal's client secret, certificate and its password, and federated token are
  read from files that settings name, not from the settings themselves. See
  [Automation (service principal) authentication](authentication.md#automation-service-principal-authentication).
  `ClientId`, `TenantId`, and OAuth scopes are identifiers, not secrets.
- Some commands return credentials in JSON, such as passwords and pre-authenticated URLs.
  They're listed in [MPS](commands/playfab/mps.md#credentials-in-output),
  [CloudScript](commands/playfab/cloudscript.md#credentials-in-list-output),
  [file](commands/playfab/file.md#output), and [economy](commands/playfab/economy.md#catalog),
  and `playfab api` can return them too.
- PlayFab responses can hold player, inventory, or economy data. Redacting, retaining, and
  controlling access to whatever an agent logs is up to the agent's owner.

## See also

- [Commands](commands.md): the full command reference
- [Safety and destructive operations](safety.md): what asks first, and what does more than its name says
