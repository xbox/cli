---
title: Safety and destructive operations
description: Which XBOX CLI commands only read, which ask before they change something, which do something their names don't tell you, and what to do when a change's outcome is unknown.
---

# Safety and destructive operations

The XBOX CLI acts with your permissions, often on production titles and sellers. For setting up an
AI agent and approving its changes, see [Using the XBOX CLI from agents](cli-for-agents.md).

A command takes its title, seller, or sandbox from a flag, an `XBOX_` environment variable, or a
value saved with `xbox context set`. A command that changes something names on stderr each
value you didn't pass on its command line, and the game it finds for an XBOX title, so check
them before a production change. A destructive operation whose target the title decides, such
as `playfab file delete --entity title`, refuses a title you didn't pass. See
[Context](commands/context.md#values-that-dont-come-from-the-command-line).

## What's read-only

A PlayFab operation is read-only only if its name starts with `Get`, `List`, or `Search`, such
as `/Admin/GetTitleData` or `/MultiplayerServer/ListBuildSummariesV2`. Every other operation
changes something. This matters most for `xbox playfab api <api-path>`, where you type the
operation's path, not a command name.

## What asks first

Most commands that change something run without asking. These ask first in a terminal, and
without one, they refuse unless you pass `--confirm` (`--yes`, `-y`):

| Command | When it needs confirmation |
| --- | --- |
| Any PlayFab `Delete*` or `Shutdown*` operation, or `UpdateBuildRegions`, `UntagContainerImage`, `RolloverContainerRegistryCredentials`, or `UnregisterFunction`, through any command, including `playfab api` | Always |
| `playfab economy inventory operation execute` | When the batch contains a `Delete` operation. It refuses without `--confirm`, even in a terminal. |
| `playfab api-policy set --overwrite` | Always. It refuses without `--confirm`, even in a terminal. |
| `playfab api /Admin/UpdatePolicy` with `"OverwritePolicy": true` in the body | Always. It also needs the title passed with `--playfab-title-id`. |
| [`playfab service-principal revoke`](commands/playfab/service-principal.md) | Always. It refuses without `--confirm`, even in a terminal. |
| [`playfab title-data delete`](commands/playfab/title-data.md), [`playfab player-data delete`](commands/playfab/player-data.md) | Always |
| [`audience create`, `audience update`, `audience access-code request`](commands/audience.md) | Always, except `audience update --dry-run`, which only reads. |
| [`game create`](commands/game.md) | Always |
| [`playtest create`, `update`, `publish`, `delete`](commands/playtest.md) | Always |
| [`sandbox create`](commands/sandbox.md) | Always |
| [`test-account batch create`, `update`, `delete`](commands/test-account.md) | Always |
| [`xbl binding create`, `delete`](commands/xbl/binding.md) | Always |
| [`xbl business-partner create`](commands/xbl/business-partner.md) | Always |
| [`xbl global-storage delete`](commands/xbl/global-storage.md) | Always |
| [`xbl relying-party create`](commands/xbl/relying-party.md) | Always |
| [`xbl web-service delete`, `certificate create`](commands/xbl/web-service.md) | Always |
| [`xbl config publish`](commands/xbl.md#config-publish) | To RETAIL, CERT, or CERT.DEBUG, with `--scope title` or `--scope account`, or from another sandbox. Never with `--validate-only`. |
| [`xbl config save`, `xbl config restore`, `xbl config publish`, `xbl achievement-image upload`](commands/xbl.md#title-targeting) by `--title-id` | When other titles share the configuration. `--allow-shared-configuration` gives that confirmation; `--confirm` doesn't. |
| [`pc sandbox set`](commands/pc.md) | Always |

Before a command asks, it shows what it changes as rows on stderr, such as where the change
happens and each value it sets. The other PlayFab operations above, and `title-data delete` and
`player-data delete`, show the operation, the title, and what you named, such as a build ID or
keys, then ask you to type `yes`; `y` isn't enough. With `--confirm`, a command that asks shows
the same rows on stderr and doesn't ask, except `xbl config publish`.
[`--no-input`](commands.md#prompts) turns off every question in the table, as if there were no
terminal, and never confirms anything.

Pressing Ctrl+C at a confirmation prompt changes nothing. The command usually exits `130`
without writing anything more; a few exit `1` and say that nothing was changed.

## What a command's name doesn't tell you

- [`game create`](commands/game.md#creating-a-game),
  [`sandbox create`](commands/sandbox.md#creating-a-sandbox), and
  [`xbl business-partner create`](commands/xbl/business-partner.md) make something that cannot be
  deleted by the CLI or in Partner Center.
- [`xbl relying-party create`](commands/xbl/relying-party.md) registers the relying party's name
  across XBOX services at once, though its settings wait for an account publish. Nobody can rename,
  delete, or reuse the name.
- If [`playfab service-principal set`](commands/playfab/service-principal.md) fails, the service
  principal might have no access in the studio until a `set` succeeds, which can stop a
  pipeline that signs in as it. Pass `--expected-version` so `set` fails instead of overwriting
  someone else's change.
- [`playfab mps build region update-all`](commands/playfab/mps.md) removes every region of the
  build that the request leaves out, and shuts down the servers in them.
- [`playfab privacy export`](commands/playfab/privacy.md) emails the player's data, from every
  title of the publisher they played, to the title's notification email address. The export
  and its email can't be recalled.
- [`xbl config publish`](commands/xbl.md#cross-sandbox-publishing-replaces-global-title-storage-files)
  from another sandbox replaces the destination's global title storage files with the
  source's, and deletes files only the destination has. The deleted files can't be recovered.
- [`xbl config publish --scope title`](commands/xbl.md#title-wide-publishing) publishes the
  title-wide configuration, which every sandbox uses, RETAIL included. Its stats system,
  privilege, and single sign-on changes go live in each sandbox only when that sandbox publishes.
- [`xbl binding create`](commands/xbl/binding.md) publishes the title-wide configuration of both
  games, and `xbl binding delete` publishes the game's own, as `xbl config publish --scope title`
  does. A title-wide change that was saved but not published, such as title names in
  `productdeveloper.xml`, goes live in every sandbox, RETAIL included.
- A save to the title draft changes no sandbox, but the next publish of any sandbox, RETAIL
  included, makes the title draft's stats and achievements systems, privileges, and single sign-on
  endpoints live there, whoever runs it. See
  [XBOX services settings](xbox-services-settings.md#change-a-title-setting).
- Any publish to RETAIL applies the embargo date saved in the title draft, including a
  teammate's unpublished save. It can start an embargo that hides a released game's XBOX services
  data from its players, or end one and expose an unreleased game's. Before you publish to RETAIL,
  [check the saved embargo](xbox-services-settings.md#embargo).
- [`xbl web-service certificate create`](commands/xbl/web-service.md#creating-a-certificate)
  creates a certificate that works for about 18 months and that neither the CLI nor Partner Center
  can revoke; [Web services](commands/xbl/web-service.md) says how to have XBOX revoke one whose
  key leaked. [`xbl web-service delete`](commands/xbl/web-service.md) doesn't take away the web
  service's access, so its certificates keep working, with that access, until they expire.

## An interrupted write reports that its outcome is unknown

If a change is interrupted after the CLI sends it, such as by Ctrl+C, a timeout, or a lost
connection, or the service answers with an HTTP 5xx error, the change might have been applied.
The command says its outcome is unknown, as in this PlayFab error:

```text
✗ Request failed  /Admin/SetTitleData may have reached PlayFab, but the request was canceled, so its outcome is unknown. Check whether it was applied before retrying.
```

| Commands | Exit code when the outcome is unknown |
| --- | --- |
| `audience create`, `update`, and `access-code request`, `game create`, `playtest create`, `update`, `publish`, and `delete`, `sandbox create`, `test-account batch create`, `update`, and `delete`, `xbl binding create` and `delete`, `xbl business-partner create` and `save`, `xbl achievement-image upload`, `xbl config save`, `restore`, and `publish`, `xbl global-storage upload` and `delete`, `xbl relying-party create` and `save`, and `xbl web-service create`, `update`, `delete`, and `certificate create` | `3` |
| Other commands, including every `playfab` command | `1`. When PlayFab answered with an error, stderr ends with an `Outcome` row that says so, or, with `--output json` or `json-compact`, PlayFab's error JSON on stderr has an `outcomeUnknown` field. |

Read the affected state before running the change again. Commands outside `playfab` print a
read-only command to check with. After
[`xbl web-service certificate create`](commands/xbl/web-service.md#exit-codes), there's nothing to
read: a certificate created then can't be retrieved, so run the command again. The CLI never
retries a change on its own.

Pressing Ctrl+C while a command waits for an accepted job stops only the wait; the job keeps
running. Some commands that wait for a job exit with `4` when the request was accepted but the
wait ended. Don't run them again; see the command's page for how to keep waiting. The exception is
[`xbl config publish --scope account`](commands/xbl.md#account-publishing), which is safe to run
again.
