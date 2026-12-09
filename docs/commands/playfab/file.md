---
title: Files
description: List, download, upload, and delete entity files through the PlayFab File API.
---

# Files

`playfab file` manages the files stored on a PlayFab entity, such as a player.

```text
xbox playfab file <command> [flags]
```

Name the entity whose files to use with `--entity <type>/<id>`, such as
`--entity title_player_account/TITLEPLAYER123`, or with `--entity title` for the title's own
files. You can pass `--entity-type` and `--entity-id` instead, but not both forms. For a
player, pass their title player account ID, not their master player account ID, or name the
player with [`--player`](player.md#name-a-player-with---player), such as `--player PLAYER123` or
`--player psn/1000000000000000001`.

Every command needs an entity or a player. PlayFab runs these commands as the title, which can read and
change any player's files; see
[How PlayFab authentication works](../../authentication.md#how-playfab-authentication-works).

| Command | PlayFab API path | Description |
| --- | --- | --- |
| `playfab file list` | `/File/GetFiles` | List an entity's files. |
| `playfab file download` | `/File/GetFiles` | Download one file. |
| `playfab file upload` | `/File/InitiateFileUploads`, `/File/FinalizeFileUploads`, and `/File/AbortFileUploads` if the upload fails | Upload one local file, adding or replacing it. |
| `playfab file delete` | `/File/DeleteFiles` | Delete one or more files. Asks first; see [Safety and destructive operations](../../safety.md). |

## Output

`playfab file list` shows each file's name, size, and when it was last modified.
`--output json` writes the files' metadata as JSON, keyed by file name, and
`--output table` shows `FILE NAME`, `LAST MODIFIED`, and `CHECKSUM`.

The `DownloadUrl` values that `--output json` writes are shared access signature (SAS) URLs:
anyone holding one can download the file for a limited time. The default output and table
output omit these URLs.

The raw [`playfab api`](api.md) response from
[`/File/GetFiles`](https://learn.microsoft.com/rest/api/playfab/data/file/get-files) also
contains download URLs.
[`/File/InitiateFileUploads`](https://learn.microsoft.com/rest/api/playfab/data/file/initiate-file-uploads)
returns `UploadUrl` values granting upload access for five minutes.
`file download` and `file upload` use these URLs without printing them, including with
`--verbose`.

`upload`, `download`, and `delete` are file operations, like `cp` and `rm`. They write
nothing to stdout, and report what they did on stderr:

| Command | stderr on success |
| --- | --- |
| `playfab file upload` | The local file when it starts, then the file's name and size |
| `playfab file download` | The file's name and size, and the path it saved the file to |
| `playfab file delete` | The names of the files it deleted |

These messages might change between releases. These three commands don't accept
`--output table`, and `--output` and `--data-only` don't change what they write on success.
With `--output json` or `json-compact`, a PlayFab error is written as JSON; see
[PlayFab error responses](../../playfab-api.md#error-responses).

## `playfab file list`

```bash
xbox playfab file list --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123
xbox playfab file list --entity title_player_account/TITLEPLAYER123 --output table --playfab-title-id ABC123
```

## `playfab file download`

| Option | Required | Description |
| --- | --- | --- |
| `--entity <type/id>` | Yes, or `--player` | The entity whose files to use, or `title`. |
| `--player <player>` | Yes, or `--entity` | The player whose files to use, by PlayFab ID, title player account, or platform ID. See [`--player`](player.md#name-a-player-with---player). |
| `--name <name>` | Yes | Name of the file to download. |
| `--dest <dest>` | No | Local path to write. Defaults to the file's name in the current directory. Pass it when that name isn't valid locally. `-` for stdout isn't supported. |

`download` replaces a local file that's already at the destination path.

```bash
xbox playfab file download --entity title_player_account/TITLEPLAYER123 --name data.json --dest data.json --playfab-title-id ABC123
```

When the entity has no file with that name, the error shows the `file list` command to run:

```console
$ xbox playfab file download --entity title_player_account/TITLEPLAYER123 --name save.json --playfab-title-id ABC123
✗ Error       File 'save.json' not found on this entity. To see its files, run:
              xbox playfab file list --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123
```

## `playfab file upload`

| Option | Required | Description |
| --- | --- | --- |
| `--entity <type/id>` | Yes, or `--player` | The entity whose files to use, or `title`. |
| `--player <player>` | Yes, or `--entity` | The player whose files to use, by PlayFab ID, title player account, or platform ID. See [`--player`](player.md#name-a-player-with---player). |
| `--file <file>` | Yes | Path to the local file to upload. `-` for stdin isn't supported. |
| `--name <name>` | No | Name to store the file under. Defaults to the local file's name. |

```console
$ xbox playfab file upload --entity title_player_account/TITLEPLAYER123 --file save.json --playfab-title-id ABC123
· Source      D:\NodArena\save.json
↑ Uploaded    save.json                   2,048 bytes
```

### If an upload fails

While an upload is in progress, PlayFab blocks every other upload to the entity's files,
including the game's own, which fail with `EntityFileOperationPending`. So when an upload
fails partway, or you press Ctrl+C, the CLI cancels it and says on stderr whether that
worked. When the cancel works, the entity's files are unchanged.

When the CLI can't cancel the upload, or can't tell whether the upload or the cancel applied,
it says so. It prints the command that cancels the pending upload and, when the file might
have changed, the `file list` command to check. Run the cancel command only if later uploads
fail with `EntityFileOperationPending`, because it also cancels an upload of that file that
the game started.

## `playfab file delete`

| Argument / option | Required | Description |
| --- | --- | --- |
| `<names...>` | Yes | One or more file names to delete. |
| `--entity <type/id>` | Yes, or `--player` | The entity whose files to delete, or `title`. |
| `--player <player>` | Yes, or `--entity` | The player whose files to delete, by PlayFab ID, title player account, or platform ID. See [`--player`](player.md#name-a-player-with---player). |
| `--confirm`, `--yes`, `-y` | Outside an interactive terminal | Confirm the deletion. |

```bash
xbox playfab file delete data.json --entity title_player_account/TITLEPLAYER123 --confirm --playfab-title-id ABC123
```

Before it asks, `delete` names the title and whose files go. With `--entity title`, it deletes
the title's own files. With `--entity title`, or a `--player` it looks up, such as
`--player steam/76561190000000001`, you must name the title with `--playfab-title-id`; see
[Values that don't come from the command line](../context.md#values-that-dont-come-from-the-command-line).

```bash
xbox playfab file delete data.json --entity title --confirm --playfab-title-id ABC123
```
