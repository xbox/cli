---
title: Upgrade
description: Check for a newer stable release of the CLI, and install it through WinGet or Homebrew.
---

# Upgrade

`xbox upgrade` checks GitHub for a newer stable release and, if there is one, tells you how to
install it. If you installed the CLI with WinGet or Homebrew, `xbox upgrade --install` installs the
release through it. You don't need to sign in.

```bash
xbox upgrade
```

## Options

| Option | Description |
| --- | --- |
| `--check` | Check for a newer release without installing it. This is the default, so `xbox upgrade` and `xbox upgrade --check` do the same thing. |
| `--install` | Install a newer release through WinGet or Homebrew, whichever installed the CLI. Can't be used with `--check`. See [Install an update](#install-an-update). |
| `--output <format>` | `terminal` (default), `json`, or `json-compact`. `table` isn't available. |

`--confirm` (`--yes`, `-y`) is refused, because `--install` doesn't ask before it installs.

## Install an update

If you installed the CLI with WinGet or Homebrew, install a newer release through it:

```bash
xbox upgrade --install
```

- **WinGet:** Windows can't replace the CLI while it runs, so `xbox upgrade` starts WinGet and
  exits. Your prompt returns while WinGet updates the CLI, and WinGet writes its progress below it.
  Wait for it to finish before you use that terminal or run `xbox` again.
- **Homebrew:** `xbox upgrade` runs `brew update` and then `brew upgrade xbox/tap/cli`, with the
  Homebrew that installed the CLI, and waits for them, showing their progress. `brew update`
  updates Homebrew and its lists of packages, but doesn't upgrade any other package.

If the same installation of `xbox` is running somewhere else, such as in another terminal,
`--install` fails and lists those process IDs; close them, and run it again.

A release can reach WinGet and Homebrew hours after it appears on GitHub. Until then, WinGet
reports that no newer package is available, and `xbox upgrade --install` fails for Homebrew. Try
again later.

`--install` changes only a copy in WinGet's or Homebrew's own folders. For any other copy, such as
a ZIP installation or one you installed with `winget install --location`, it fails before it
checks for a release; to update it, see [Check for updates](../installation.md#check-for-updates).

## Update notice

At most once a day, while a command runs at a terminal, the CLI also checks GitHub for a newer
stable release. If there is one, and the command succeeds, it writes a row like this to stderr
after the command's output:

```text
! Update      0.6.1 → 0.7.0               Run xbox upgrade --install
```

When WinGet or Homebrew didn't install the CLI, the row says `Run xbox upgrade` instead. The CLI
doesn't check in CI, when stderr isn't a terminal, or with `--output json` or `json-compact`, and
the notice never changes what a command writes to stdout, or its exit code. To turn it off, set
`XBOX_UPDATECHECK__ENABLED` to `false`; see
[Environment variables](../configuration.md#environment-variables).

## Result

By default, a successful check shows the running version and whether it's the latest stable
release. When a newer release is available, it shows the newer version, its release notes, and
`xbox upgrade --install` if WinGet or Homebrew installed the CLI, or the installation guide
otherwise.

With `--output json`, a successful check writes one JSON object to stdout:

| Field | Description |
| --- | --- |
| `schemaVersion` | `1`. |
| `currentVersion` | The running version, the same one `xbox --version` shows. |
| `latestVersion` | The latest stable release, without the leading `v`. |
| `updateAvailable` | `true` when the latest stable release is newer than the running version. |
| `releaseNotesUrl` | The release's page on GitHub. |
| `message` | A summary for people to read. |
| `instructions` | How to update, when `updateAvailable` is `true` and `--install` didn't start or finish an update; otherwise an empty array. |
| `packageManager` | `WinGet` or `Homebrew`, when it installed the CLI; otherwise `null`. |
| `install` | Only with `--install`: `command`, the command it ran or started, and `status`, which is `upToDate` when there's no newer release, `started` when WinGet updates the CLI once it exits, or `updated` when Homebrew updated it. |

```bash
xbox upgrade --output json-compact
```

```json
{"schemaVersion":1,"currentVersion":"1.2.0","latestVersion":"1.3.0","updateAvailable":true,"releaseNotesUrl":"https://github.com/xbox/cli/releases/tag/v1.3.0","message":"A newer stable XBOX CLI release is available. Update using the instructions below.","instructions":["..."],"packageManager":"WinGet"}
```

## Exit codes

| Exit code | Meaning |
| --- | --- |
| `0` | The check succeeded, whether or not an update is available; the output says which, and JSON output's `updateAvailable`. With `--install`, the CLI was up to date, Homebrew updated it, or WinGet started. |
| `1` | The check failed, or `--install` didn't update the CLI; stderr says why. stdout is empty. |
| `130` | You pressed Ctrl+C, and stdout is empty. If Homebrew was updating the CLI, it might still finish or undo the update; run `xbox --version` to see which version you have. |

The check doesn't sign in to GitHub. An HTTP 404 means it found no public stable release, and an
HTTP 403 or 429 means GitHub refused or rate-limited the request. In either case, open the
[releases page](https://github.com/xbox/cli/releases) in your browser instead.
