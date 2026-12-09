---
title: PlayFab API integration
description: Find and call PlayFab APIs from the terminal with your Microsoft Entra ID developer credentials instead of a title secret key.
---

# PlayFab API integration

The XBOX CLI can call any PlayFab API that accepts a title secret key or a title
entity token, using your Microsoft Entra ID developer credentials instead. APIs that accept
only player or game-server entity tokens aren't authorized this way.

You need the **Admin** permission on the PlayFab title. See
[How PlayFab authentication works](authentication.md#how-playfab-authentication-works).

## Setup

Sign in, save your PlayFab title ID as the default, and make a read-only request.
Replace `ABC123` with your title ID.

```bash
xbox auth login
xbox context set playfab-title-id ABC123
xbox playfab api /Admin/GetTitleData
```

To use another title for one command, pass `--playfab-title-id`. See
[Context](commands/context.md).

## Finding an API

PlayFab documents every operation, its request and response schemas, which fields are
required, and which credentials it accepts:

- The [PlayFab REST API reference](https://learn.microsoft.com/rest/api/playfab/) is
  written for people.
- The [PlayFab Swagger specs](https://github.com/PlayFab/API_Specs/tree/master/Swagger/PlayFab)
  are machine-readable. The files are named for PlayFab's API groups, not for the path's
  first segment, so search the files' `paths` for the operation. For example, `/Catalog`
  and `/Inventory` are in `Economy.swagger.json`, and `/Match`, `/Lobby`, and
  `/MultiplayerServer` are in `Multiplayer.swagger.json`.
- Each operation's `security` field names the credential it accepts: `SecretKey` (a title
  secret key), `EntityToken`, `SessionTicket` (a player session), or `None`. Some
  operations also list their allowed entity token types in their description.

The API path is `/<Prefix>/<Operation>`, such as `/Admin/GetTitleData`, and the request
body is the operation's JSON request object.

## Examples

These examples call the API with [`playfab api`](commands/playfab/api.md), which has the
full option reference. `Delete*` and `Shutdown*` operations, and the others listed in
[What asks first](safety.md#what-asks-first), ask first in a terminal, and need `--confirm`
elsewhere. For title data, [`playfab title-data`](commands/playfab/title-data.md) sends the
same requests without a request body.

### Get title data

```bash
xbox playfab api /Admin/GetTitleData --output json
```

```json
{
  "code": 200,
  "status": "OK",
  "data": {
    "Data": {
      "SettingA": "the value",
      "SettingB": "another value"
    }
  }
}
```

### Get one title data key

Pipe the request body to `--body-file -`, which works in every shell, including
[Windows PowerShell 5.1](#windows-powershell-51):

```bash
echo '{"Keys":["MyKey"]}' | xbox playfab api /Admin/GetTitleData --body-file -
```

### Set title data

```bash
echo '{ "Key": "MyKey", "Value": "my-value" }' | xbox playfab api /Admin/SetTitleData --body-file - --playfab-title-id ABC123 --output json
```

```json
{
  "code": 200,
  "status": "OK",
  "data": {}
}
```

Or read it from a file with `--body-file`, here in PowerShell:

```powershell
'{ "Key": "MyKey", "Value": "my-value" }' > data.json
xbox playfab api /Admin/SetTitleData --body-file data.json --playfab-title-id ABC123
```

### Get only the data, on one line

`--data-only` drops the response envelope, and `--output json-compact` writes single-line
JSON:

```bash
xbox playfab api /Admin/GetTitleData --data-only --output json-compact
```

```json
{"Data":{"MyKey":"my-value"}}
```

## Windows PowerShell 5.1

Windows PowerShell 5.1 drops the double quotes inside an argument, so JSON passed inline with
`--body` arrives as invalid JSON. Pipe it to `--body-file -` instead, as the examples do.
PowerShell 7.3 and later pass `--body` unchanged.

If the JSON has characters outside ASCII, first run
`$OutputEncoding = [System.Text.UTF8Encoding]::new()`, or they arrive as `?`.

## Error responses

A failed call exits with code `1`:

- When PlayFab returns an error, the command writes the error's name, message, HTTP status,
  and error code to stderr, with each field PlayFab rejected and how long to wait when PlayFab
  says. A response that isn't a PlayFab error is written as it arrived.
- With `--output json` or `json-compact`, a PlayFab error is PlayFab's error JSON on stderr
  instead. When the call might have changed something, the JSON also has an `outcomeUnknown`
  field that says so; see
  [An interrupted write reports that its outcome is unknown](safety.md#an-interrupted-write-reports-that-its-outcome-is-unknown).
  When the error came from looking up a [`--player`](commands/playfab/player.md#name-a-player-with---player)
  or a [`--group`](commands/playfab/group.md) name, the JSON has a `lookup` field naming it, such as
  `"lookup": "--player steam/76561190000000001"`, and the command's own request wasn't sent.
- Other failures, such as network errors, write a row with their message to stderr, whatever
  `--output` is.
- With `--data-only`, stdout is empty on an error.
