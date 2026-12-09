---
title: Age rating
description: Get the age ratings of a game in Partner Center, the rating each rating system gave it.
---

# Age rating

Age ratings tell players which ages a game suits, such as E from the Entertainment Software
Rating Board (ESRB) in North America, or 3 from Pan European Game Information (PEGI) in Europe.
Partner Center assigns them from the age ratings questionnaire you complete for the game, and
your game needs them before you can [publish a playtest](playtest.md) or submit it for
certification.

`age-rating get` shows a game's age ratings, so you can check them before you publish. To
complete or change them, use Partner Center; see
[Configure age ratings](https://docs.xbox.com/publishing/game-publishing/concepts/age-ratings).

The command reads the age ratings as they are in Partner Center now. The Microsoft Store shows
your changes only after you publish a submission, so the two can differ.

The command reads a game of one seller, from `--seller-id` or your saved seller; see
[Context](context.md). If you belong to several sellers, see
[this known issue](../known-issues.md#xbox-game-commands-ignore---seller-id): Partner Center reads
the game from the seller you last selected there.

The command is Experimental: its options and output might change. See
[Experimental commands](../cli-command-lifecycle.md).

## Commands

| Command | Description |
| --- | --- |
| `age-rating get` | Get a game's age ratings, a rating for each rating system. |

## Options

| Option | Required | Description |
| --- | --- | --- |
| `--store-id <id>` | One of the two, or a saved title | The game's Store ID, such as `9N0000000000`. |
| `--title-id <id>` | One of the two, or a saved title | The game's XBOX title ID, not its PlayFab title ID, such as `1234ABCD`. Without `--store-id`, it defaults to your saved title; see [Context](context.md). If it matches several games, the error lists them by name and Store ID, so you can pass one with `--store-id`. |
| `--seller-id <id>` | If not saved | Partner Center seller ID. See [Context](context.md). |
| `--base-url <url>` | No | Base URL for requests, overriding the `XboxPartner:BaseUrl` configuration key. |
| `--output <format>` | No | `terminal` (default), `json`, `json-compact`, or `table`, which writes a row for each rating system. |

## Reading age ratings

By default, the command shows the game's Store ID, how far its age ratings questionnaire has
got, and each rating system's rating:

```bash
xbox age-rating get --store-id 9N0000000000
```

```text
Store ID   9N0000000000
Status     Complete
ESRB       E
PEGI       3
```

With `--output json`, it writes the same information as a JSON object. Each `level` includes
its rating system, such as `ESRB:E`:

```json
{
  "storeId": "9N0000000000",
  "status": "Complete",
  "ageRatings": [
    { "ratingSystem": "ESRB", "level": "ESRB:E" },
    { "ratingSystem": "PEGI", "level": "PEGI:3" }
  ]
}
```

`status` is `NotStarted`, `InProgress`, or `Complete`. A game that hasn't been rated yet is
`NotStarted`, with a single rating, `Microsoft:UR` (unrated). Until the questionnaire is
complete, the ratings can still change. `status` is `null` when Partner Center doesn't report
one.

If the questionnaire isn't complete, the command still succeeds, and warns you on stderr:

```text
! The age ratings questionnaire of game 9N0000000000 isn't complete (NotStarted). Complete it in Partner Center: https://partner.microsoft.com/dashboard/products/9N0000000000/ageratings/summary
```

If `status` is `null`, the command also succeeds, and warns that the ratings might not be final:

```text
! Partner Center didn't report the status of the age ratings questionnaire of game 9N0000000000, so its ratings might not be final. Check it in Partner Center: https://partner.microsoft.com/dashboard/products/9N0000000000/ageratings/summary
```

## Errors

Failures go to stderr, with the HTTP status and the correlation ID, and exit `1`. With
`--output json` or `--output json-compact`, a failure the service returns is written as a JSON
object with its `status`, `title`, `detail`, and, when the service gives one, `code`.

| Status | Meaning |
| --- | --- |
| 403 | The request was refused. The error says why: for example, you must sign in as a user rather than a service principal, or you need access to age ratings, which an account owner of the seller can give you in Partner Center. |
| 404 | With the code `game_not_found`, the Store ID belongs to a product that isn't a game, such as an app. Otherwise, your seller has no age ratings for that Store ID: check the `--store-id` or `--title-id` that named the game, and if you belong to several sellers, select the game's seller in Partner Center; see [this known issue](../known-issues.md#xbox-game-commands-ignore---seller-id). |
| 502 | Partner Center couldn't read the age ratings. Try again later. |

For other failures, the command shows the service's message.
