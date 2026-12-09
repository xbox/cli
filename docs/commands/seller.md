---
title: Seller
description: List the Partner Center sellers available to the signed-in developer.
---

# Seller

`xbox seller list` lists the Partner Center sellers you belong to:

```bash
xbox seller list --output table
```

Save the ID of the one you use with [`xbox context set`](context.md), so later commands use it:

```bash
xbox context set seller-id <SELLER_ID>
```

If you belong to several sellers and one is missing, see
[this known issue](../known-issues.md#xbox-seller-list-sometimes-leaves-out-one-of-your-sellers).

## Commands

| Command | Description |
| --- | --- |
| `seller list` | List the sellers associated with the signed-in developer. |

## Options

| Option | Description |
| --- | --- |
| `--base-url <url>` | Base URL for requests, overriding the `XboxPartner:BaseUrl` configuration key. |
| `--output <format>` | `terminal` (default), `json`, `json-compact`, or `table`. |

By default, `seller list` shows each seller's name and seller ID. `--output json` writes a JSON
object with a `sellers` array. `seller list` accepts `--output table`, with `SELLER ID` and `NAME`
columns. A failure exits `1` with the error on stderr.

If your account doesn't belong to any seller, `seller list` either fails with exit `1` and an error
that says where to start, or returns an empty list, exits `0`, and writes where to start on stderr.
See [How commands use saved values](context.md#how-commands-use-saved-values).
