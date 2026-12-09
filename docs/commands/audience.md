---
title: Audience
description: List, get, create, and update the Playtest audiences of a Partner Center seller, and request their access codes.
---

# Audience

A Playtest audience is a named group of testers that a seller can offer a playtest to. The `audience`
commands list and get a seller's Playtest audiences, create one, change its details or replace
its members, and request access codes for it. They don't show the seller's other Partner Center
customer groups. Each audience has a
GUID, such as `11111111-2222-3333-4444-555555555555`, that you pass to the commands below. Numeric
customer group IDs aren't supported.

`audience` is Experimental: its commands, options, and output might change or be removed. See
[Experimental commands](../cli-command-lifecycle.md). Listing and getting audiences needs Partner
Center's customer groups Read permission for the seller, and creating and updating them needs
Write. Requesting access codes needs Write, and listing or downloading them needs Read.

## Commands

| Command | Description |
| --- | --- |
| `audience list` | List the seller's Playtest audiences. |
| `audience get <audience-id>` | Get one audience, with its members. |
| `audience create` | Create a Playtest audience. |
| `audience update <audience-id>` | Change an audience's name or the text players see, or replace its complete member list. |
| `audience access-code request` | Request Playtest access codes for an audience. |
| `audience access-code list` | List an audience's code requests and how many codes it can still request. |
| `audience access-code download <request-id>` | Download the codes of a Ready request. |

The CLI can't delete an audience; do that in Partner Center.

## Arguments and options

| Argument or option | Applies to | Required | Description |
| --- | --- | --- | --- |
| `<audience-id>` | `get`, `update` | Yes | Audience GUID, as `list` returns it. |
| `--audience-id <id>` | every `access-code` command | Yes | Audience GUID, as `audience list` returns it. |
| `--name <text>` | `list` | No | List only audiences whose name contains this text, ignoring case. |
| `--name <text>` | `create`, `update` | `create` | Name of the audience, up to 200 characters. Must be unique among the seller's Playtest audiences. |
| `--player-title <text>` | `create`, `update` | `create` | The title players see, up to 200 characters. |
| `--player-description <text>` | `create`, `update` | No | The description players see, up to 2,000 characters. On `update`, an empty value clears it. |
| `--name <text>` | `access-code request` | Yes | A name for the request, to find it later. Spaces around it are removed, and it can have up to 100 characters, with no line breaks, tabs, or other control or formatting characters. |
| `<request-id>` | `access-code download` | Yes | GUID of a code request, as `access-code list` returns it. |
| `--quantity <count>` | `access-code request` | Yes | How many codes to request, at least 1. Partner Center limits it to what the audience's allowance has left and to the most one request can ask for. |
| `--codes-only` | `access-code download` | No | Write only the codes, one per line. Can't be combined with `--output`. |
| `--members-only` | `get` | No | Write only the members, one per line, in the [members file](#members-files) format. Can't be combined with `--output`. |
| `--members-file <path>` | `create`, `update` | No | File listing the members. See [Members files](#members-files). |
| `--idempotency-key <key>` | `create`, `access-code request` | No | Makes a repeated command return what the first one made, so a retry never creates a second audience or orders the codes twice. 1 to 50 printable ASCII characters. Default: a new GUID. |
| `--if-match <etag>` | `update` | No | Change the name, title, or description only if the audience still has this etag, from `get --output json`. Default: the etag it has now. |
| `--confirm` (`--yes`, `-y`) | `create`, `update`, `access-code request` | No | Skip the confirmation prompt. Without it, the command asks in a terminal and fails otherwise. |
| `--dry-run` | `update` | No | Show the changes without making them. See [Previewing an update](#previewing-an-update). |
| `--seller-id <id>` | all | If not saved | Partner Center seller ID. See [Context](context.md). |
| `--base-url <url>` | all | No | Base URL for requests, overriding the `XboxPartner:BaseUrl` configuration key. |
| `--output <format>` | all | No | `terminal` (default), `json`, `json-compact`, or `table`. `update --dry-run` and the `access-code` commands don't accept `table`. |

## Output

By default, `audience get` shows the audience's name, title, description, ID, seat limit, and
members. `audience list` shows each audience's name, title, and ID, a row each, and `create` and
`update` show the audience's name, title, and ID.

With `--output json`, `audience get` writes one audience:

```json
{
  "id": "11111111-2222-3333-4444-555555555555",
  "name": "Nod Arena testers",
  "playerTitle": "Nod Arena alpha",
  "playerDescription": "Closed alpha for Nod Arena",
  "accessCodesEnabled": false,
  "createdAt": "2026-12-01T17:00:00Z",
  "memberCount": 1,
  "seatLimit": 100,
  "members": ["dev@nodpublishers.com"],
  "etag": "AAAAAAAB"
}
```

| Field | Description |
| --- | --- |
| `id` | The audience GUID. Pass it to other commands unchanged. |
| `name` | The audience name. |
| `playerTitle` | The title players see. |
| `playerDescription` | The description players see, or `null`. |
| `accessCodesEnabled` | Whether any access codes have been requested for the audience. |
| `createdAt` | When the audience was created. |
| `memberCount` | The number of members. An audience with no members shows `0`. |
| `seatLimit` | The most members the audience can have, counting access codes requested for it, or `null` when there is no limit. |
| `members` | The stored members. |
| `etag` | The audience's version. Pass it to `update --if-match` so the update fails if the audience changed since you read it. |

`audience list` writes an `audiences` array of audiences with only `id`, `name`, and `playerTitle`
reliably set: a listed audience has `null` for `memberCount`, `members`, `seatLimit`, and `etag`, and its name can be
out of date, so run `get` for them. It writes `{"audiences":[]}` when there are none. `create` and
`update` write the audience as the service returns it, which might not include its `members`; run
`get` for them. `update --dry-run` writes the changes instead; see
[Previewing an update](#previewing-an-update).

With `--output table`, `list`, `get`, `create`, and `update` show `ID`, `NAME`, and `TITLE` columns. `get`, `create`, and
`update` add a row per member returned, with a `MEMBERS` column holding the number of members
returned and a `MEMBER` column holding the member:

```text
ID                                    NAME               TITLE            MEMBERS  MEMBER
------------------------------------  -----------------  ---------------  -------  ---------------------
11111111-2222-3333-4444-555555555555  Nod Arena testers  Nod Arena alpha  2        dev@nodpublishers.com
11111111-2222-3333-4444-555555555555  Nod Arena testers  Nod Arena alpha  2        qa@nodpublishers.com
```

An audience with no members gets one row, with `0` under `MEMBERS` and `-` under `MEMBER`. After
`create`, or an `update` without `--members-file`, which don't return members, `MEMBERS` is `-`
too. The `list` table doesn't show members.

`audience get --members-only` writes only the audience's members as text, one per line, and
nothing when it has none:

```text
dev@nodpublishers.com
tester@nodpublishers.com
```

## Creating an audience

```bash
xbox audience create --name "Nod Arena testers" --player-title "Nod Arena alpha" --members-file testers.txt --seller-id 1234567
```

Without `--members-file`, the audience has no members. `create` sends an idempotency key, so a
request that timed out can be sent again without creating a second audience. If the outcome is
unknown, or the service reports that another request with the same key is still creating the
audience, the command exits `3` and prints the same command with `--idempotency-key` set; run it as
shown.

## Updating an audience

Pass `--name`, `--player-title`, `--player-description`, `--members-file`, or several; what you
leave out is kept. This renames an audience:

```bash
xbox audience update 11111111-2222-3333-4444-555555555555 --name "Nod Arena beta testers" --seller-id 1234567
```

This replaces its members with the addresses in `testers.txt`:

```bash
xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt --seller-id 1234567
```

This clears the description players see:

```bash
xbox audience update 11111111-2222-3333-4444-555555555555 --player-description "" --seller-id 1234567
```

> [!WARNING]
> `--members-file` replaces the complete member list. Members not in the file are removed, and an
> empty file removes every member.

To add or remove one member:

1. Save the current members to `testers.txt`:

   ```bash
   xbox audience get 11111111-2222-3333-4444-555555555555 --members-only > testers.txt
   ```

2. Check that `testers.txt` lists the members you expect. If `get` failed, the file is empty, and
   passing it removes every member.
3. Add or remove lines in `testers.txt`.
4. Replace the members with the list in the file:

   ```bash
   xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt --seller-id 1234567
   ```

5. Check the result:

   ```bash
   xbox audience get 11111111-2222-3333-4444-555555555555 --members-only
   ```

To change the name, title, or description, the command sends an etag, either the `--if-match` you
pass or the audience's current one. In a terminal without `--confirm`, that's the version the
command read to show you the changes, so the update fails if the audience changed after that.
With `--confirm`, or without a terminal, it reads the audience just before sending, so a change you
reviewed earlier with `get` isn't protected. To protect that version, pass its `etag` from
`get --output json` as `--if-match`. If the audience changed in the meantime, the update
fails with a version conflict and changes nothing; read it again with `get` and retry.
`--if-match` applies only to the name, title, and description, so passing it with only
`--members-file` fails before anything is sent.

If the details change but the members might not have, the command says so and exits `3`. Check with
`get`, and if the members differ, run `update` again with only `--members-file`.

### Previewing an update

In a terminal without `--confirm`, `update` reads the audience first and shows the changes and
the members it adds and removes before it asks:

```console
$ xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt --seller-id 1234567
✓ Audience    Nod Arena testers           1 member
  Members     1 member → 2 members        1 added · 0 removed
              + tester@nodpublishers.com

? Confirm     Update "Nod Arena testers"?  [y/N]
```

The prompt lists up to 10 added and 10 removed members. With `--confirm`, `update` doesn't read
the audience to preview it, so it shows only what you passed.

`--dry-run` reads the audience and shows the changes the update would make, without changing
the audience or asking: each changed detail, the member counts before and after, and each member
added and removed. With `--output json`, it writes the changes as JSON:

```bash
xbox audience update 11111111-2222-3333-4444-555555555555 --name "Nod Arena beta testers" --members-file testers.txt --seller-id 1234567 --dry-run --output json
```

```json
{
  "id": "11111111-2222-3333-4444-555555555555",
  "name": {
    "current": "Nod Arena testers",
    "new": "Nod Arena beta testers"
  },
  "members": {
    "currentCount": 1,
    "newCount": 2,
    "added": ["tester@nodpublishers.com"],
    "removed": []
  }
}
```

`name`, `playerTitle`, and `playerDescription` appear only when you pass the matching option, and
`members` only with `--members-file`. `added` and `removed` list every change. A dry run exits `0`,
but the service doesn't check the update, so it can still be rejected.

## Access codes

Access codes let players join an audience by redeeming a code. Each audience has an allowance of
codes it can still request, and each request asks for a number of them.

- `access-code request` asks Partner Center for the codes. A successful request is normally
  `Ready`: download it next. A request with any other status, such as `Requested`, has no codes to
  download and won't get any, and the command exits `2`. Codes can't be returned, so they count
  against the allowance even if you never download them.
- `access-code list` shows how many codes the audience can still request, the most one request can
  ask for, and each request's name, status, number of codes, and ID.
- `access-code download` gets a `Ready` request's codes. A request that isn't `Ready` fails and
  changes nothing; run `access-code list` to see its status.

Each code lets the first player who redeems it join the audience, and stays valid until then, so
anyone who has an unredeemed code can join. By default `download` shows only how many codes there
are. `--codes-only` writes them to stdout, one per line, and `--output json`, or
`XBOX_OUTPUT=json`, writes them in a `codes` array.

With `--output json`, `request` writes the request:

```json
{
  "requestId": "22222222-3333-4444-5555-666666666666",
  "quantity": 50,
  "status": "Ready",
  "createdAt": "2026-12-01T17:00:00Z",
  "name": "Nod Arena alpha"
}
```

`list` writes these requests in a `requests` array, with `remainingCodeAllowance`, how many more
codes the audience can request, and `maxCodesPerRequest`, the most one request can ask for.
`download` writes `requestId` and a `codes` array.

## Members files

A members file is UTF-8 or UTF-16 text with one email address per line, up to 1000 members:

```text
dev@nodpublishers.com
tester@nodpublishers.com
```

Blank lines and spaces around each line are ignored. A member listed more than once, even with
different capitalization, is sent once, as first written. Each line must be a plain email address,
without a name, angle brackets, or invisible characters. If a line isn't, `create` and `update`
send nothing and name the lines to fix, counting blank lines. For example, this file:

```text
dev@nodpublishers.com

Dev Lead <lead@nodpublishers.com>
```

fails with this error:

```text
The members file 'testers.txt' has lines to fix, so nothing was sent:
  line 3: not a plain email address
```

The service checks each member too, but a stored member isn't proof that it resolves to an account
that can see content targeted to the audience.

## Exit codes

| Exit code | Meaning |
| --- | --- |
| `0` | The command succeeded. |
| `1` | The command failed, and nothing changed. The exception is a refused retry of `create`, which can leave a partly created audience (see below). |
| `2` | `access-code request` made a request that isn't `Ready`, so it has no codes to download. |
| `3` | `create`, `update`, or `access-code request` sent its request, but its outcome is unknown, or `update` changed the details but the members might not have changed. Stderr has the correlation ID when the request reached the service. |

After exit `3`:

- After `create`, run the command that stderr shows, which sends the same idempotency key, so the
  audience isn't created twice. If the retry is refused, check with `audience list` whether the
  audience exists before creating it with a new key.
- After `access-code request`, run the command that stderr shows, which sends the same idempotency
  key. To check first, run `access-code list`.
- After `update`, run `xbox audience get <audience-id>` to check its details and members. If stderr
  says the change might not have been applied, run the same command again, which is safe to repeat.

## Errors

Errors go to stderr with guidance for the HTTP status, then the status, the service's error detail
when there is one, and the correlation ID, a row each, whatever `--output` is. `--verbose` adds
the service's response, which can include members.
The wording might change between releases.

A 403 can mean a missing permission, that you don't belong to the seller, or that playtests
aren't enabled for it. On `list` and `get`, and when `update` reads the audience, a refusal can
instead appear as a 502; check the error detail for the cause. A name already in use, too many members for the audience's seat limit, and
an idempotency key already used for a different audience fail without changing anything. A title
over 200 characters or a description over 2,000 is refused before anything is sent. If a retry
with the same idempotency key is rejected, an audience might have been left partly created; run
`xbox audience list` to check it, and if it's there but unusable, [contact support](../../SUPPORT.md).

## Examples

List and get audiences:

```bash
xbox audience list --name testers
xbox audience list --output table
xbox audience get 11111111-2222-3333-4444-555555555555
xbox audience get 11111111-2222-3333-4444-555555555555 --members-only
```

Create an audience without the confirmation prompt:

```bash
xbox audience create --name "Nod Arena testers" --player-title "Nod Arena alpha" --members-file testers.txt --seller-id 1234567 --confirm
```

Request codes, then see the requests:

```bash
xbox audience access-code request --audience-id 11111111-2222-3333-4444-555555555555 --quantity 50 --name "Nod Arena alpha" --seller-id 1234567
```

```bash
xbox audience access-code list --audience-id 11111111-2222-3333-4444-555555555555
```

Save a request's codes to a file, one per line:

```bash
xbox audience access-code download 22222222-3333-4444-5555-666666666666 --audience-id 11111111-2222-3333-4444-555555555555 --codes-only > codes.txt
```

In Windows PowerShell 5.1, `>` saves the file as UTF-16, which some tools can't read. PowerShell 7
and later save it as UTF-8.

Preview replacing an audience's members:

```bash
xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt --seller-id 1234567 --dry-run
```
