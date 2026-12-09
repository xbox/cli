---
title: Known issues
description: Problems and unfinished features in the latest release of the XBOX CLI, and how to work around them.
---

# Known issues

This page lists the known problems in the latest release of the XBOX CLI, including
unfinished features. If your problem is listed here, you don't need to report it.

Only the latest release is supported. [`xbox upgrade`](commands/upgrade.md) tells you whether
a newer one is available. An entry marked **Fixed** is fixed in the latest release, and it's
removed in the next one.

## If your problem isn't listed

1. Check that you're running the latest release with [`xbox upgrade`](commands/upgrade.md).
2. Search the [existing issues](https://github.com/xbox/cli/issues).
3. If it hasn't been reported, report it with [`xbox feedback`](commands/feedback.md), which
   opens a bug report with your environment details filled in. Issues are public, so leave
   out anything you wouldn't share publicly.

## Signing in and permissions

### `xbox game`, `xbox xbl`, and similar commands don't accept service principals yet

A service principal can sign in, but the `age-rating`, `audience`, `game`, `package`, `playtest`, `sandbox`,
`seller`, `store-listing`, `test-account`, and `xbl` commands fail with an authorization error
when it runs them, because the service they call doesn't accept service principals yet.

**Workaround:** run those commands as a signed-in user. `xbox playfab` commands work with a
service principal once a person grants it access with
[`xbox playfab service-principal set`](commands/playfab/service-principal.md). See
[Automation (service principal) authentication](authentication.md#automation-service-principal-authentication).

### Commands are denied for some sellers when you belong to more than one

If you belong to more than one Partner Center seller, commands for XBOX services
configuration, test accounts, packages, playtests, and audiences can be denied for every
seller except the one you last selected in Partner Center.

**Workaround:** select the seller you want in Partner Center, then run the command again.

### `xbox seller list` sometimes leaves out one of your sellers

If you belong to more than one Partner Center seller, [`xbox seller list`](commands/seller.md)
sometimes leaves one of them out without an error, and the next run might list it. While it's
missing, commands for that seller, such as [`xbox audience list`](commands/audience.md), can
be denied, and selecting it in Partner Center isn't known to help.

### `xbox game` commands ignore `--seller-id`

These commands use the seller you last selected in Partner Center, not the one you pass with
`--seller-id` or save in [context](commands/context.md):

- [`xbox game list`, `xbox game get`, and `xbox game create`](commands/game.md)
- [`xbox store-listing get`](commands/store-listing.md)
- [`xbox age-rating get`](commands/age-rating.md)

As a result, `game create` can create the game in another seller, and `store-listing get`
and `age-rating get` don't find a game of another of your sellers.

A seller ID that isn't yours, such as a mistyped one, doesn't make these commands fail. They still
use the seller you last selected in Partner Center.

**Workaround:** select the seller you want in Partner Center, then check that `xbox game list`
shows its games before you create one. The change can take up to 15 minutes to reach the CLI.

### `xbox sandbox` commands show only global sandboxes

When the seller you pass with `--seller-id` or save in [context](commands/context.md) isn't the
one you last selected in Partner Center,
[`xbox sandbox list` and `xbox sandbox get`](commands/sandbox.md) find only the `CERT`,
`CERT.DEBUG`, and `RETAIL` sandboxes, without failing. `xbox sandbox list --owned` lists no
sandboxes, and `xbox sandbox get` with a sandbox number doesn't find the sandbox.
`xbox sandbox create` acts on the seller you last selected:

- With a sandbox ID that starts with that seller's
  [account moniker](commands/sandbox.md#sandbox-numbers), it creates the sandbox there, then
  exits `4` because it can't read the sandbox back. Don't create it again.
- With a sandbox number or `--free-number`, the sandbox ID starts with the moniker of the seller
  you passed, so the creation job fails, the command exits `2`, and nothing is created.
  `--free-number` also names number `0` as free, even when that seller already uses it.

**Workaround:** select the seller you want in Partner Center, then run the command again with
that seller. The change can take up to 15 minutes to reach the CLI.

## Testing with playtests and audiences

### `xbox audience list` can time out

**Fixed**

[`xbox audience list`](commands/audience.md) no longer times out.

## XBOX services configuration

### Some downloaded XML documents declare the wrong encoding

Some published XML documents that
[`xbox xbl config download --view published`](commands/xbl.md) saves, such as
`mpsdtitleinfo.xml` and `titlename-localization.xml`, declare `encoding="utf-16"` but are
encoded as UTF-8, so an XML reader that trusts the declaration fails to load them.

**Workaround:** decode the file as UTF-8 before you parse it.

### `xbl config status` and `config diff` can leave out changes after some publishes

After a publish of an older version (`xbox xbl config publish --configset`), the change
descriptions that
[`xbox xbl config status`](commands/xbl.md#what-each-change-is) and `xbox xbl config diff` show can leave out saves that
publish didn't include, and still say `ready`. Each document's `state`, which compares the
draft with what's published, is still right.

**Workaround:** trust `state` for whether a document differs. To see every difference, run
`xbox xbl config diff --lines`, which shows each changed line of the draft against the published version.

### `xbl config history` fails on some histories longer than one page

[`xbox xbl config history`](commands/xbl.md#config-history) reads a sandbox's history 100
entries at a time. For some sandboxes, the request for the second 100 is rejected, and the
command lists no entries and exits `1` with HTTP 502 and `downstream_request_rejected`.

**Workaround:** pass `--limit 50` without `--action` or `--feature`, so the command stops
before it asks for more entries. A `--limit` of up to 100 also works, but entries older than the
newest 100 of an affected sandbox can't be read yet.

```bash
xbox xbl config history --sandbox-id XDKS.1 --limit 50
```

## Scripts and agents

### Most commands exit 1 when it's unknown whether a change went through

A few commands exit `3` when they can't tell whether a change was made, such as when the
request times out after it's sent, and their pages say so. Every other command, including
every PlayFab command, exits `1` for every failure, so a script can't tell this case from a
change that wasn't made.

**Workaround:** when a command that changes something fails, check the current state before
running it again.
