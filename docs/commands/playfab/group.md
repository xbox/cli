---
title: Groups
description: Manage PlayFab entity groups and their roles, members, invitations, applications, and blocks.
---

# Groups

The `playfab group` command family is Experimental. Its CLI interface might change
or be removed based on feedback.

Manage PlayFab entity groups and their roles, members, invitations, applications, and
blocks, and list the groups an entity belongs to.

Most commands target a group with `--group`, which takes the group's name or ID. A value of
16 hexadecimal characters, such as `0123456789ABCDEF`, is a group ID; anything else is a name.
Name an entity with `--entity <type>/<id>`, such as
`--entity title_player_account/TITLEPLAYER123`, or `--entity title` for the title. You can
pass `--entity-type` and `--entity-id` instead, but not both forms. For a player, pass their
title player account ID, not their master player account ID, or name the player with
[`--player`](player.md#name-a-player-with---player), such as `--player PLAYER123` or
`--player nintendo/0123456789abcdef`. `group member add`, `remove`, and `change-role` don't
take `--player`.

PlayFab runs these commands as the title, which can act for any player. `member add` adds a
player without an invitation or application, and `invite accept` and `application apply` act
for the entity named by `--entity`. Commands whose entity is optional act for the title itself
when you omit it. See
[How PlayFab authentication works](../../authentication.md#how-playfab-authentication-works).

`group delete` and `group role delete` ask first in a terminal, and need `--confirm`
elsewhere. Other commands that change a group, including `group member remove`, run
without asking. See [Safety and destructive operations](../../safety.md).

## Group lifecycle

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group create` | `/Group/CreateGroup` | `--group-name` required; optional owner `--entity`. |
| `playfab group get` | `/Group/GetGroup` | `--group` required. |
| `playfab group update` | `/Group/UpdateGroup` | `--group` required; optional new `--group-name`, `--admin-role-id`, `--member-role-id`, `--expected-profile-version`. |
| `playfab group delete` | `/Group/DeleteGroup` | `--group` required. |

## Group members

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group member add` | `/Group/AddMembers` | `--group`, `--member-id`, `--member-type` required; optional `--role-id`. |
| `playfab group member remove` | `/Group/RemoveMembers` | `--group`, `--member-id`, `--member-type` required; optional `--role-id`. |
| `playfab group member change-role` | `/Group/ChangeMemberRole` | `--group`, `--member-id`, `--member-type`, `--origin-role-id`, and `--destination-role-id` required. |
| `playfab group member list` | `/Group/ListGroupMembers` | `--group` required. |
| `playfab group member is-member` | `/Group/IsMember` | `--group`, and `--entity` or `--player`, required; optional `--role-id`. Only reads. |

`member add`, `member remove`, and `member change-role` act on several members at once: repeat
`--member-id` for each one, and they all share `--member-type`. A repeated ID is sent once.

```bash
xbox playfab group member add --group "Nod Arena clan" --member-id TITLEPLAYER123 --member-id TITLEPLAYER456 --member-type title_player_account --playfab-title-id ABC123
```

## Group roles

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group role create` | `/Group/CreateRole` | `--group`, `--role-id`, and `--role-name` required. |
| `playfab group role update` | `/Group/UpdateRole` | `--group`, `--role-id`, and `--role-name` required; optional `--expected-profile-version`. |
| `playfab group role delete` | `/Group/DeleteRole` | `--group` and `--role-id` required. |

## Group invitations

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group invite send` | `/Group/InviteToGroup` | `--group`, and `--entity` or `--player`, required; optional `--role-id`, `--auto-accept`. |
| `playfab group invite accept` | `/Group/AcceptGroupInvitation` | `--group` required; optional accepting `--entity`. |
| `playfab group invite remove` | `/Group/RemoveGroupInvitation` | `--group`, and `--entity` or `--player`, required. |
| `playfab group invite list` | `/Group/ListGroupInvitations` | `--group` required. |

`--auto-accept` defaults to `true` for `invite send`: when the entity has already applied
to the group, PlayFab accepts the application instead of sending an invitation.

## Group applications

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group application apply` | `/Group/ApplyToGroup` | `--group` required; optional applicant `--entity`, `--auto-accept`. |
| `playfab group application accept` | `/Group/AcceptGroupApplication` | `--group`, and `--entity` or `--player`, required. |
| `playfab group application remove` | `/Group/RemoveGroupApplication` | `--group`, and `--entity` or `--player`, required. |
| `playfab group application list` | `/Group/ListGroupApplications` | `--group` required. |

`--auto-accept` defaults to `true` for `application apply`: when the group has already
invited the entity, PlayFab accepts the invitation instead of creating an application.

## Group blocks

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group block add` | `/Group/BlockEntity` | `--group`, and `--entity` or `--player`, required. |
| `playfab group block remove` | `/Group/UnblockEntity` | `--group`, and `--entity` or `--player`, required. |
| `playfab group block list` | `/Group/ListGroupBlocks` | `--group` required. |

## Entity memberships

| Command | PlayFab API path | Options |
| --- | --- | --- |
| `playfab group membership list` | `/Group/ListMembership` | Optional `--entity`; omit it to target the title. |
| `playfab group membership opportunity list` | `/Group/ListMembershipOpportunities` | Optional `--entity`; omit it to target the title. |

## Table output

These commands accept `--output table`; the others don't. See
[Table output](../../commands.md#table-output).

| Command | Columns |
| --- | --- |
| `playfab group member list` | `MEMBER ID`, `MEMBER TYPE`, `ROLE ID` |
| `playfab group invite list` | `INVITED ENTITY`, `ROLE ID`, `EXPIRES` |
| `playfab group application list` | `ENTITY`, `EXPIRES` |
| `playfab group block list` | `BLOCKED ENTITY`, `ENTITY TYPE` |
| `playfab group membership list` | `GROUP ID`, `GROUP NAME` |
| `playfab group membership opportunity list` | `TYPE`, `GROUP ID`, `ROLE ID`, `EXPIRES` |

`member list` has a row for each member in each role, so a member in two roles has two
rows, and a role with no members has one row with `-` for the member.
`membership opportunity list` shows invitations and applications in one table: `TYPE` is
`invitation` or `application`, and `ROLE ID` is `-` for an application.

## Examples

Read a group, list its members, check whether a player belongs to it, and list its
outstanding invitations:

```bash
xbox playfab group get --group 0123456789ABCDEF --playfab-title-id ABC123
xbox playfab group member list --group "Nod Arena clan" --data-only --output json-compact --playfab-title-id ABC123
xbox playfab group member is-member --group "Nod Arena clan" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123
xbox playfab group invite list --group "Nod Arena clan" --output table --playfab-title-id ABC123
```

Invite a player to the group:

```bash
xbox playfab group invite send --group "Nod Arena clan" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123
```

Delete the group:

```bash
xbox playfab group delete --group "Nod Arena clan" --confirm --playfab-title-id ABC123
```
