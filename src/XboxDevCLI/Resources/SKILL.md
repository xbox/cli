---
name: xbox-cli
description: "How to use the XBOX CLI (`xbox`): where to start common tasks, how to learn its commands, and where to find how XBOX services behave. Use when the user asks to read or change XBOX games or their services in Partner Center (games, sellers, sandboxes, playtests, test accounts, audiences, Store listings), XBOX services configuration (achievements, publishing, relying parties, web services), or PlayFab (titles, title data, Multiplayer Servers (MPS), Economy catalogs, matchmaking, and any PlayFab API), or to run `xbox`."
---

# XBOX CLI

`xbox` reads and changes XBOX games and their services in Partner Center, XBOX services, and
PlayFab, as the signed-in user.

## Learn the commands

Read a command's Help before you run it. The installed `xbox` is the authority for its
commands, options, output, and exit codes:

```bash
xbox --help
xbox help playtest create
```

To read a command's result, pass `--output json-compact`, which writes it as one line of JSON.
Pass `--no-input` on every call except `xbox auth login`, so a command fails instead of waiting
for an answer:

```bash
xbox game list --no-input --output json-compact
```

## Common tasks

Each guide is a Markdown page you can fetch.

| Task | Start with | Guide |
| --- | --- | --- |
| Find a game and its IDs | `xbox game list` | https://docs.xbox.com/tools/xbox-cli/commands/game.md |
| Create, publish, and share a playtest | `xbox package list --store-id <store-id>` | https://docs.xbox.com/tools/xbox-cli/first-playtest.md |
| Prepare XBOX services for a playtest | `xbox xbl config status --title-id <title-id> --sandbox-id <sandbox-id>` | https://docs.xbox.com/tools/xbox-cli/xbox-services-in-a-playtest.md |
| Change an XBOX services setting | `xbox xbl config download --title-id <title-id> --sandbox-id <sandbox-id> --view draft --dest <dir>` | https://docs.xbox.com/tools/xbox-cli/xbox-services-settings.md |
| Call any PlayFab API | `xbox playfab api <api-path>` | https://docs.xbox.com/tools/xbox-cli/playfab-api.md |
| Diagnose unhealthy MPS builds | `xbox playfab mps build list` | https://docs.xbox.com/tools/xbox-cli/commands/playfab/mps.md |

## How XBOX services behave

Help says what a command does. How the services behave, such as what a publish makes live,
what can't be changed later, and what a service's error means, is in the XBOX developer
documentation:

- Search it with the MCP server at https://docs.xbox.com/mcp, when it's connected.
- Otherwise, start from its index at https://docs.xbox.com/llms.txt, and fetch any page as
  Markdown by adding `.md` to its URL.

## Changes

A command that changes something acts on the seller, title, and sandbox its options name. An
option left out takes the default its Help gives. For some, that's the option's `XBOX_`
variable, then the value saved with `xbox context set`, which `xbox context get` shows. As it
runs, the command writes each value it took from a variable or saved context, and where the
value came from, to stderr.

A few changes can't be undone, such as creating a game, a sandbox, a business partner, or a
relying party, or publishing achievements to RETAIL.
