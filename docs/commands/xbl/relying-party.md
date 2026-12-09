---
title: Relying parties
description: List, get, create, and save a seller account's relying parties, which set the tokens XBOX services issue a game for your web services.
---

# Relying parties

A relying party sets the tokens XBOX services issue a game for one of your web services: their
audience, the claims they carry, how long they last, and the certificate they're encrypted to.
When a game asks for a token for a URL that its title's single sign-on endpoints map to a relying
party, XBOX services issue a token for that relying party. `xbox xbl relying-party` lists, gets,
creates, and saves the relying parties of a seller account. Reading them needs the Partner Center
**Relying parties** Read permission, and creating or saving them needs **Relying parties** Write.
`create` without `--business-partner`, or with a business partner's name, also reads the account's
business partners, which needs **Relying parties** Read or **Business partners** Read.

Like every `xbl` command, these commands are Experimental: their options and output might change
or be removed. See [Experimental commands](../../cli-command-lifecycle.md).

| Command | Effect |
| --- | --- |
| `relying-party list` | List the account's relying parties. |
| `relying-party get <name>` | Get one relying party. |
| `relying-party create <name>` | Create a relying party, and save its settings to the account's draft. Asks first. |
| `relying-party save <name>` | Save changes to a relying party's settings in the account's draft. |

> [!CAUTION]
> `create` registers the relying party's name across XBOX services at once, before you publish.
> Nobody can rename, delete, or reuse it, and its business partner can't be changed.

`create` and `save` change the account's draft. Players' tokens change only after you publish it
with [`xbl config publish --scope account`](../xbl.md#account-publishing). For how a web service
uses relying parties, see
[Setting up web services at Partner Center](https://docs.xbox.com/services/xbox-services/fundamentals/s2s-auth-calls/custom-service-config/web-services/live-web-services)
in the XBOX developer documentation. To map the URLs your game calls to a relying party, see
[Single sign-on endpoints](../../xbox-services-settings.md#single-sign-on-endpoints).

## Make the encryption certificate

Your service decrypts its tokens with the certificate's private key, which stays with your service.
`create` and `save` take only the public certificate, DER or PEM. They refuse a file that holds a
private key, such as a `.pfx`, before they send anything. For example, OpenSSL writes a new private
key to `rp-key.pem`, protected by a pass phrase it asks for, and its public certificate to `rp.cer`:

```bash
openssl req -x509 -newkey rsa:2048 -sha256 -days 730 -subj "/CN=api.nodpublishers.com" -keyout rp-key.pem -out rp.cer
```

## Options

| Option | Command | Required | Description |
| --- | --- | --- | --- |
| `<name>` | `get`, `create`, `save` | Yes | The relying party's name, such as `rp://api.nodpublishers.com/`. `rp://` and the trailing `/` are optional. For `create`, a host name such as `api.nodpublishers.com`, which becomes `rp://api.nodpublishers.com/`. It doesn't have to be your service's address. |
| `--certificate-file <path>` | `create`, `save` | For `create` | The public certificate that its tokens are encrypted to. On `save`, it replaces the current one. |
| `--business-partner <id-or-name>` | `create` | When the account has more than one business partner, unless you choose at the prompt | The [business partner](business-partner.md) that owns it, by its ID or name. See [Choose its business partner](#choose-its-business-partner). |
| `--lifetime-hours <hours>` | `create`, `save` | No | How long its tokens last, from 1 to 720 hours. `create` defaults to 16, as Partner Center does. |
| `--jku-enabled <true\|false>` | `create`, `save` | No | Whether its tokens carry a `jku` header, the address of the keys XBOX services sign them with, so your service follows key changes. `create` defaults to `true`, as Partner Center does. Partner Center strongly recommends it; otherwise your service must update the token signing certificate by hand. |
| `--claim <name\|uri>` | `create` | No | A claim its tokens carry, by short name or claim type URI. Repeat for more. Without it, the relying party gets its business partner type's default claims. See [Claims](#claims). |
| `--add-claim <name\|uri>` | `save` | No | A claim to add, keeping the others. Repeat for more. |
| `--remove-claim <name\|uri>` | `save` | No | A claim to remove, keeping the others. Repeat for more. It can't name a claim that `--add-claim` names. |
| `--confirm` (`--yes`, `-y`) | `create` | No | Create without asking. |
| `--seller-id <id>` | all | No | Partner Center seller ID. Defaults as [Context](../context.md) describes, then to your only seller. |
| `--output <format>` | all | No | `terminal` (default), `table`, `json`, or `json-compact`. |

`save` changes only the settings you pass, and needs at least one of them.

### Choose its business partner

Without `--business-partner`, `create` reads the account's business partners:

| The account has | `create` |
| --- | --- |
| None | Lets XBOX services create the account's default business partner to own it. |
| One | Uses it, and names it when it asks you to confirm. |
| More than one, at a terminal without `--confirm` or `--no-input` | Lists them, numbered, and asks which owns it, then names it when it asks you to confirm. Press Enter without a number to cancel. |
| More than one, with `--confirm` or [`--no-input`](../../commands.md#prompts), or without a terminal | Fails, creates nothing, and lists their names and IDs. Run it again with `--business-partner`. |

`--business-partner` takes a business partner's ID or name, as `business-partner list` shows it,
and `create` names that business partner when it asks you to confirm. An ID is used without reading
the business partners. A name must match exactly one of them, as
[Name a business partner](business-partner.md#name-a-business-partner) describes. The default
business partner often has no name, so pass its ID.

### Claims

A claim is a piece of information about the player, device, or title that a token carries. Pass a
claim to `--claim`, `--add-claim`, or `--remove-claim` by its short name, such as `gtg`, in any case,
or by its claim type URI, as `relying-party get` lists them. With [completion](../completion.md)
enabled, Tab completes a short name. XBOX services refuse a claim the business partner's
type doesn't allow.

| Short name | Claim | Claim type URI | Every relying party carries it |
| --- | --- | --- | --- |
| `dlt` | Delegation token | `http://schemas.microsoft.com/xbox/2011/07/claims/delegationtoken` | No |
| `ddm` | Device debug | `http://schemas.microsoft.com/xbox/2012/11/claims/device/debug` | No |
| `dty` | Device type | `http://schemas.microsoft.com/xbox/2011/07/claims/device/type` | No |
| `gtg` | Gamertag | `http://schemas.microsoft.com/xbox/2011/07/claims/user/gamertag` | No |
| `prv` | Privileges | `http://schemas.microsoft.com/xbox/2011/07/claims/user/privileges` | No |
| `sbx` | Sandbox ID | `http://schemas.microsoft.com/xbox/2013/05/claims/sandbox/id` | No |
| `tid` | Title ID | `http://schemas.microsoft.com/xbox/2011/07/claims/title/id` | No |
| `ptx` | Partner XBOX user ID | `http://schemas.microsoft.com/xbox/2011/07/claims/user/pxuid` | No |
| `pdi` | Partner device ID | `http://schemas.microsoft.com/xbox/2011/07/claims/device/pdid` | No |
| `did` | Device ID | `http://schemas.microsoft.com/xbox/2011/07/claims/device/id` | No |
| `xid` | XBOX user ID | `http://schemas.microsoft.com/xbox/2011/07/claims/user/xuid` | No |
| `upi` | User Pairwise ID | `http://schemas.microsoft.com/xbox/2013/03/claims/user/pwid` | No |
| `agg` | Age group | `http://schemas.microsoft.com/xbox/2011/07/claims/user/agegroup` | Yes |
| `dtt` | Device test | `http://schemas.microsoft.com/xbox/2013/03/claims/device/test` | Yes |
| `cnf` | Proof key | `http://schemas.microsoft.com/xbox/2013/03/claims/proofkey` | Yes |
| `ugs` | User guest | `http://schemas.microsoft.com/xbox/2013/06/claims/user/guest` | Yes |
| `uhs` | User hash | `http://schemas.microsoft.com/xbox/2013/03/claims/user/hash` | Yes |
| `uts` | User test | `http://schemas.microsoft.com/xbox/2013/04/claims/user/test` | Yes |

The claims every relying party carries are always added, and `--remove-claim` refuses them.

With `--claim`, `create` gives the relying party only the claims you pass. Without it, `create` gives
it the default claims for its business partner's type, which
[`business-partner list`](business-partner.md) shows, and stderr names them:

```console
Relying party rp://api.nodpublishers.com/ has the default claims for its business partner's type: dlt, ddm, dty, gtg, prv, sbx, tid, ptx, plus the ones every relying party carries. To remove one, run 'xbox xbl relying-party save' with --remove-claim.
```

| Business partner type | Default claims |
| --- | --- |
| `Partner` | Delegation token (dlt), Device debug (ddm), Device type (dty), Gamertag (gtg), Privileges (prv), Sandbox ID (sbx), Title ID (tid), and Partner XBOX user ID (ptx) |
| `LegacyAnonymized` | The `Partner` ones, and Partner device ID (pdi) |
| `Legacy` | The `Partner` ones, Device ID (did), and XBOX user ID (xid) |
| `Internal` or `LegacyPartner` | None |

Partner Center doesn't recommend the User Pairwise ID (upi) claim. Use the Partner XBOX user ID (ptx)
claim instead.

To change a relying party's claims, including the defaults it was created with, use `save` with
`--add-claim` and `--remove-claim`. `save` changes only the claims you name and keeps the others, so
two saves made at the same time both keep their claim changes. Added claims follow the ones already
there. This removes the gamertag claim and adds the Partner device ID claim:

```bash
xbox xbl relying-party save rp://api.nodpublishers.com/ --remove-claim gtg --add-claim pdi --seller-id 1234567
```

## Examples

List the account's relying parties:

```bash
xbox xbl relying-party list --output table
```

Create a relying party for `api.nodpublishers.com`, with tokens encrypted to `rp.cer`:

```bash
xbox xbl relying-party create api.nodpublishers.com --certificate-file rp.cer --seller-id 1234567
```

Create it for a business partner that [`business-partner list`](business-partner.md) shows, without asking:

```bash
xbox xbl relying-party create api.nodpublishers.com --certificate-file rp.cer --business-partner "Nod Arena services" --seller-id 1234567 --confirm
```

Change its tokens' lifetime to 4 hours:

```bash
xbox xbl relying-party save rp://api.nodpublishers.com/ --lifetime-hours 4 --seller-id 1234567
```

Replace its certificate:

```bash
xbox xbl relying-party save rp://api.nodpublishers.com/ --certificate-file rp-2028.cer --seller-id 1234567
```

Then publish the account's configuration, so players' tokens change:

```bash
xbox xbl config publish --scope account --seller-id 1234567
```

## Output

By default, `list` shows a row for each relying party, and `get`, `create`, and `save` show its
settings; `create` and `save` first say what they did. With `--output json`, `get`, `create`, and
`save` write the relying party:

```json
{
  "name": "rp://api.nodpublishers.com/",
  "fileName": "relyingparty-22222222-3333-4444-5555-666666666666.xml",
  "businessPartnerId": "11111111-2222-3333-4444-555555555555",
  "lifetimeInHours": 16,
  "encryptionType": "PublicKeyEncryption",
  "jkuEnabled": true,
  "claims": [
    "http://schemas.microsoft.com/xbox/2011/07/claims/user/agegroup",
    "http://schemas.microsoft.com/xbox/2011/07/claims/user/gamertag"
  ],
  "encryptionCertificate": {
    "thumbprint": "9F1C2D3E4F5A6B7C8D9E0F1A2B3C4D5E6F7A8B9C",
    "subject": "CN=api.nodpublishers.com",
    "notBefore": "2026-11-20T16:31:40+00:00",
    "notAfter": "2028-11-19T16:31:40+00:00"
  }
}
```

| Field | Value |
| --- | --- |
| `name` | Its name, the audience of its tokens. |
| `fileName` | Its document in the account's configuration, which [`xbl config download --scope account`](../xbl.md#config-download-and-config-save) downloads. |
| `businessPartnerId` | The business partner that owns it. |
| `lifetimeInHours` | How long its tokens last. |
| `encryptionType` | How its tokens are encrypted, such as `PublicKeyEncryption`, which `create` sets. `null` means its settings were never saved, so XBOX services don't issue its tokens; see [Errors](#errors). |
| `jkuEnabled` | Whether its tokens carry a `jku` header. |
| `claims` | The claim type URIs its tokens carry. |
| `encryptionCertificate` | The certificate its tokens are encrypted to: its SHA-1 `thumbprint`, its `subject`, and when it's valid, from `notBefore` to `notAfter`. The certificate itself isn't returned. |

`list` writes them as an array, by name. They come from the account's draft, so
they include changes that aren't published yet; [`config status --scope account`](../xbl.md#config-list-and-config-status)
shows what isn't. The table shows `NAME`, `BUSINESS PARTNER ID`, `LIFETIME HOURS`, and
`CERTIFICATE EXPIRES`, the date the certificate expires.

On stderr, `create` and `save` end with the command that publishes the change:

```text
· Next        xbox xbl config publish --scope account --seller-id 1234567
```

Before that row, they warn when the relying party's tokens don't carry a `jku` header, or when it
carries the upi claim, as Partner Center's relying party page does.

## Exit codes

| Exit code | Meaning |
| --- | --- |
| `0` | The command succeeded. |
| `1` | The command failed. For `create` and `save`, nothing changed: the request wasn't sent, or the service refused it. The exception is `relying_party_settings_not_saved`; see [Errors](#errors). |
| `3` | `create` or `save` was sent, but its outcome is unknown. Check the relying party with the `relying-party get` command that stderr shows. Running the same command again is safe. |
| `130` | You pressed Ctrl+C while `create` read the account's business partners or asked you a question. Nothing was created. |

## Errors

A refused request exits `1` and writes its error to stderr, as [Errors](../xbl.md#errors)
describes. These are the ones you're most likely to see:

| `code` | Cause |
| --- | --- |
| `relying_party_not_found` | The account has no relying party with that name. `list` shows their names. |
| `relying_party_exists` | `create` of a name the account already has. Change its settings with `save`. If its settings were never saved, run `create` again with the business partner that the error's detail names as `--business-partner`. |
| `relying_party_name_taken` | Another account has the name. Names are unique across XBOX services, so choose another. |
| `relying_party_settings_not_saved` | `create` registered the name, but its settings weren't saved, so XBOX services don't issue its tokens. Fix what the error's detail or validation messages name, then run `create` again with the same name and business partner. |
| `business_partner_not_found` | `--business-partner` is an ID that none of the account's business partners has. [`business-partner list`](business-partner.md) lists them. |
| `validation_failed` | XBOX services refused the settings, such as a claim the business partner's type doesn't allow. The error lists each message, in a `Check` row or under `validation`. |
| `xbox_access_denied` | You don't have the Partner Center **Relying parties** Read permission, which `list` and `get` need. |
| `xbox_permission_denied` | You don't have the Partner Center **Relying parties** Write permission, which `create` and `save` need, or, for `create` without `--business-partner` or with a business partner's name, **Relying parties** Read or **Business partners** Read, which reading the business partners needs. |

A `save` also fails with HTTP 409 when the relying party kept changing while it ran. Run it again.
