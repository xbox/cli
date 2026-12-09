// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Generated.Groups;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the "playfab group" command group for the PlayFab Groups (Entity Group) API:
/// managing groups, their roles, members, invitations, applications, and blocks.
///
/// Commands follow a noun → verb structure (e.g. <c>group member add</c>,
/// <c>group role delete</c>) and each sends one <c>/Group/*</c> API call, after a GetGroup lookup
/// when <c>--group</c> is a name or the command deletes.
/// Each command builds a strongly-typed request model (from
/// <see cref="XboxDevCLI.PlayFab.Generated.Groups"/>) from explicit options, then runs it with
/// <see cref="PlayFabCommandHelper.RunAsync{TRequest}"/>, which serializes the request, calls the
/// shared <see cref="PlayFabApiClient"/>, honors the global output options, and surfaces
/// PlayFab error JSON.
/// </summary>
internal static class GroupCommandFactory
{
    // Named once and referenced from both the request builder and the command's metadata, so the
    // path Help advertises is necessarily the path the command calls. They were separate literals
    // on the handful of commands that already declared metadata.
    internal const string CreateGroupPath = "/Group/CreateGroup";
    internal const string GetGroupPath = "/Group/GetGroup";
    internal const string UpdateGroupPath = "/Group/UpdateGroup";
    internal const string DeleteGroupPath = "/Group/DeleteGroup";
    internal const string AddMembersPath = "/Group/AddMembers";
    internal const string RemoveMembersPath = "/Group/RemoveMembers";
    internal const string ChangeMemberRolePath = "/Group/ChangeMemberRole";
    internal const string ListGroupMembersPath = "/Group/ListGroupMembers";
    internal const string IsMemberPath = "/Group/IsMember";
    internal const string CreateRolePath = "/Group/CreateRole";
    internal const string UpdateRolePath = "/Group/UpdateRole";
    internal const string DeleteRolePath = "/Group/DeleteRole";
    internal const string InviteToGroupPath = "/Group/InviteToGroup";
    internal const string AcceptGroupInvitationPath = "/Group/AcceptGroupInvitation";
    internal const string RemoveGroupInvitationPath = "/Group/RemoveGroupInvitation";
    internal const string ListGroupInvitationsPath = "/Group/ListGroupInvitations";
    internal const string ApplyToGroupPath = "/Group/ApplyToGroup";
    internal const string AcceptGroupApplicationPath = "/Group/AcceptGroupApplication";
    internal const string RemoveGroupApplicationPath = "/Group/RemoveGroupApplication";
    internal const string ListGroupApplicationsPath = "/Group/ListGroupApplications";
    internal const string BlockEntityPath = "/Group/BlockEntity";
    internal const string UnblockEntityPath = "/Group/UnblockEntity";
    internal const string ListGroupBlocksPath = "/Group/ListGroupBlocks";
    internal const string ListMembershipPath = "/Group/ListMembership";
    internal const string ListMembershipOpportunitiesPath = "/Group/ListMembershipOpportunities";

    public static Command Create()
    {
        var groups = new Command(
            "group",
            "Manage groups and membership");

        // Top-level group lifecycle.
        groups.Subcommands.Add(AddCreateGroupCommand());
        groups.Subcommands.Add(CreateGetGroupCommand());
        groups.Subcommands.Add(CreateUpdateGroupCommand());
        groups.Subcommands.Add(CreateDeleteGroupCommand());

        // member
        var member = new Command("member", "Manage group members");
        member.Subcommands.Add(CreateMemberAddCommand());
        member.Subcommands.Add(CreateMemberRemoveCommand());
        member.Subcommands.Add(CreateMemberChangeRoleCommand());
        member.Subcommands.Add(CreateMemberListCommand());
        member.Subcommands.Add(CreateMemberIsMemberCommand());
        groups.Subcommands.Add(member);

        // role
        var role = new Command("role", "Manage group roles");
        role.Subcommands.Add(CreateRoleCreateCommand());
        role.Subcommands.Add(CreateRoleUpdateCommand());
        role.Subcommands.Add(CreateRoleDeleteCommand());
        groups.Subcommands.Add(role);

        // invite
        var invite = new Command("invite", "Manage group invitations");
        invite.Subcommands.Add(CreateInviteSendCommand());
        invite.Subcommands.Add(CreateInviteAcceptCommand());
        invite.Subcommands.Add(CreateInviteRemoveCommand());
        invite.Subcommands.Add(CreateInviteListCommand());
        groups.Subcommands.Add(invite);

        // application (requests to join)
        var application = new Command("application", "Manage applications to join a group");
        application.Subcommands.Add(CreateApplicationApplyCommand());
        application.Subcommands.Add(CreateApplicationAcceptCommand());
        application.Subcommands.Add(CreateApplicationRemoveCommand());
        application.Subcommands.Add(CreateApplicationListCommand());
        groups.Subcommands.Add(application);

        // block
        var block = new Command("block", "Manage entities blocked from joining a group");
        block.Subcommands.Add(CreateBlockAddCommand());
        block.Subcommands.Add(CreateBlockRemoveCommand());
        block.Subcommands.Add(CreateBlockListCommand());
        groups.Subcommands.Add(block);

        // membership (for an entity, not a group)
        var membership = new Command("membership", "List the groups an entity belongs to, or could join");
        membership.Subcommands.Add(CreateMembershipListCommand());

        // opportunity: invitations and applications are the entity's outstanding chances to join a
        // group, so they hang off their own noun rather than hiding inside a list-opportunities verb.
        var opportunity = new Command(
            "opportunity",
            "List an entity's outstanding group invitations and applications");
        opportunity.Subcommands.Add(CreateMembershipListOpportunitiesCommand());
        membership.Subcommands.Add(opportunity);

        groups.Subcommands.Add(membership);

        return groups;
    }

    #region Top-level commands

    private static Command AddCreateGroupCommand()
    {
        var groupNameOption = RequiredOption("--group-name", "Group name, unique in the title.");

        var command = new Command("create", "Create a group")
        {
            groupNameOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity that owns the group", EntityRequirement.Optional);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                var (apiPath, request) = BuildCreateGroupCall(parseResult.GetValue(groupNameOption)!, entity?.Id, entity?.Type);
                return RunAsync(client, apiPath, request, output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [CreateGroupPath],
            Output: "The new group's name, ID, roles, and profile version. "
                + "--output json writes the new group, with its ID in Group.Id, its name, roles, and ProfileVersion.",
            Terminal: GroupTerminalViews.Created,
            Examples:
            [
                new("Create a group the title owns", "xbox playfab group create --group-name \"Nod Arena clan\" --playfab-title-id ABC123"),
                new("Create a group a player owns", "xbox playfab group create --group-name \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateGetGroupCommand()
    {
        var groupOption = GroupOption();

        var command = new Command("get", "Get a group and its roles")
        {
            groupOption,
        };

        // GetGroup takes a name or an ID itself, so get sends one request rather than a lookup first.
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
            await WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
            {
                var (apiPath, request) = BuildGetGroupCall(parseResult.GetValue(groupOption)!);
                return RunAsync(client, apiPath, request, output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetGroupPath],
            Output: "The group's name, ID, roles, and profile version. "
                + "--output json writes the response, with GroupName, Group, Roles, AdminRoleId, MemberRoleId, Created, and ProfileVersion.",
            Terminal: GroupTerminalViews.Get,
            Examples:
            [
                new("Get a group by ID", "xbox playfab group get --group 0123456789ABCDEF"),
                new("Get a group by name", "xbox playfab group get --group \"Nod Arena clan\""),
            ]));
    }

    private static Command CreateUpdateGroupCommand()
    {
        var groupOption = GroupOption();
        var groupNameOption = OptionalOption("--group-name", "New name.");
        var adminRoleIdOption = OptionalOption("--admin-role-id", "Existing role to make the administrator role.");
        var memberRoleIdOption = OptionalOption("--member-role-id", "Existing role to make the role new members get.");
        var expectedProfileVersionOption = new Option<double?>("--expected-profile-version")
        {
            Description = "Update only if the group's ProfileVersion is still this.",
        };

        var command = new Command("update", "Rename a group, or change its administrator or member role")
        {
            groupOption,
            groupNameOption,
            adminRoleIdOption,
            memberRoleIdOption,
            expectedProfileVersionOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildUpdateGroupCall(
                groupId,
                parseResult.GetValue(groupNameOption),
                parseResult.GetValue(adminRoleIdOption),
                parseResult.GetValue(memberRoleIdOption),
                parseResult.GetValue(expectedProfileVersionOption)), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [UpdateGroupPath],
            Output: "The group, what changed, and its new profile version, or that nothing changed and why. "
                + "--output json writes the response, with SetResult, OperationReason, and ProfileVersion.",
            Terminal: GroupTerminalViews.Updated(groupOption, groupNameOption, adminRoleIdOption, memberRoleIdOption),
            Examples:
            [
                new("Rename a group", "xbox playfab group update --group \"Nod Arena clan\" --group-name \"Nod Arena champions\" --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateDeleteGroupCommand()
    {
        var groupOption = GroupOption();
        var command = new Command(
            "delete",
            "Delete a group and its roles, invitations, applications, and blocks")
        {
            groupOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            // Find the group first, so the question names the group that will be deleted.
            return await ExecuteAsync(
                parseResult,
                groupOption,
                BuildDeleteGroupCall,
                cancellationToken,
                confirm: (group, ct) => Program.ConfirmDestructiveOperationAsync(
                    parseResult, DeleteGroupPath, GroupRows(group), ct));
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [DeleteGroupPath],
            Output: "The deleted group. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.Deleted(groupOption),
            Examples:
            [
                new("Delete a group", "xbox playfab group delete --group \"Nod Arena clan\" --playfab-title-id ABC123 --confirm"),
            ]));
    }

    #endregion

    #region member commands

    private static Command CreateMemberAddCommand()
    {
        var groupOption = GroupOption();
        var memberIdOption = MemberIdOption("add");
        var memberTypeOption = RequiredOption("--member-type", "Entity type of every member, such as title_player_account.");
        var roleIdOption = OptionalOption("--role-id", "Role to add them to. Default: the group's member role.");

        var command = new Command("add", "Add members to a group or role")
        {
            groupOption,
            memberIdOption,
            memberTypeOption,
            roleIdOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildAddMembersCall(
                groupId,
                MemberIds(parseResult, memberIdOption),
                parseResult.GetValue(memberTypeOption)!,
                parseResult.GetValue(roleIdOption)), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [AddMembersPath],
            Details: "Adds them directly, without an invitation or application.",
            Output: "How many members were added, the group, the role, and the member IDs. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.MembersAdded(groupOption, memberIdOption, roleIdOption),
            Examples:
            [
                new("Add two players", "xbox playfab group member add --group \"Nod Arena clan\" --member-id TITLEPLAYER123 --member-id TITLEPLAYER456 --member-type title_player_account --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateMemberRemoveCommand()
    {
        var groupOption = GroupOption();
        var memberIdOption = MemberIdOption("remove");
        var memberTypeOption = RequiredOption("--member-type", "Entity type of every member, such as title_player_account.");
        var roleIdOption = OptionalOption("--role-id", "Role to remove them from.");

        var command = new Command("remove", "Remove members from a group or role")
        {
            groupOption,
            memberIdOption,
            memberTypeOption,
            roleIdOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildRemoveMembersCall(
                groupId,
                MemberIds(parseResult, memberIdOption),
                parseResult.GetValue(memberTypeOption)!,
                parseResult.GetValue(roleIdOption)), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [RemoveMembersPath],
            Output: "How many members were removed, the group, any role, and the member IDs. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.MembersRemoved(groupOption, memberIdOption, roleIdOption),
            Examples:
            [
                new("Remove two players", "xbox playfab group member remove --group \"Nod Arena clan\" --member-id TITLEPLAYER123 --member-id TITLEPLAYER456 --member-type title_player_account --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateMemberChangeRoleCommand()
    {
        var groupOption = GroupOption();
        var memberIdOption = MemberIdOption("move");
        var memberTypeOption = RequiredOption("--member-type", "Entity type of every member, such as title_player_account.");
        var originRoleIdOption = RequiredOption("--origin-role-id", "Role they're in now.");
        var destinationRoleIdOption = RequiredOption("--destination-role-id", "Existing role to move them to.");

        var command = new Command("change-role", "Move members from one role to another")
        {
            groupOption,
            memberIdOption,
            memberTypeOption,
            originRoleIdOption,
            destinationRoleIdOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildChangeMemberRoleCall(
                groupId,
                MemberIds(parseResult, memberIdOption),
                parseResult.GetValue(memberTypeOption)!,
                parseResult.GetValue(originRoleIdOption)!,
                parseResult.GetValue(destinationRoleIdOption)!), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ChangeMemberRolePath],
            Output: "How many members moved, the group, the roles they moved between, and the member IDs. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.MembersMoved(groupOption, memberIdOption, originRoleIdOption, destinationRoleIdOption),
            Examples:
            [
                new("Make two players officers", "xbox playfab group member change-role --group \"Nod Arena clan\" --member-id TITLEPLAYER123 --member-id TITLEPLAYER456 --member-type title_player_account --origin-role-id members --destination-role-id officers --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateMemberListCommand()
    {
        var groupOption = GroupOption();
        var command = new Command("list", "List a group's members and their roles")
        {
            groupOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildListGroupMembersCall(
                groupId), cancellationToken);
        });

        // Members are listed inside their roles, so the table has a row per member, with its role.
        var table = new TableView(
            nameof(ListGroupMembersResponse.Members),
            [
                new TableColumn(
                    "MEMBER ID",
                    $"{nameof(EntityMemberRole.Members)}.{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Id)}",
                    38),
                new TableColumn(
                    "MEMBER TYPE",
                    $"{nameof(EntityMemberRole.Members)}.{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Type)}",
                    24),
                new TableColumn("ROLE ID", nameof(EntityMemberRole.RoleId), 24),
            ])
        {
            Expand = nameof(EntityMemberRole.Members),
        };

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListGroupMembersPath],
            Output: "A row for each member in each role, with its ID, type, and role. "
                + "--output json writes the response, with Members, a list of roles that each list their members.",
            Terminal: TerminalView.List(table, "member"),
            Examples:
            [
                new("List the members as a table", "xbox playfab group member list --group \"Nod Arena clan\" --output table"),
            ],
            Table: table));
    }

    private static Command CreateMemberIsMemberCommand()
    {
        var groupOption = GroupOption();
        var roleIdOption = OptionalOption("--role-id", "Role to check. Default: any role.");

        var command = new Command("is-member", "Check whether an entity is a member of a group or role")
        {
            groupOption,
            roleIdOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity to check", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildIsMemberCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type,
                    parseResult.GetValue(roleIdOption)), output, stdout, stderr, cancellationToken);
            }));

        // IsMember is the one operation this command family calls that reads without being named
        // Get, List, or Search, so the operation-name rule would classify a membership check as a
        // production mutation. PlayFab documents it as "Checks to see if an entity is a member of
        // a group or role within the group"; the classification is stated rather than derived,
        // the same mechanism `mps asset upload` uses in the opposite direction.
        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [IsMemberPath],
            Output: "Whether the entity is a member, with the entity, group, and role checked. "
                + "--output json writes IsMember: true or false.",
            Terminal: GroupTerminalViews.IsMember(groupOption, entityOptions, roleIdOption),
            Examples:
            [
                new("Check whether a player is in a group", "xbox playfab group member is-member --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123"),
            ],
            Safety: CommandSafety.ReadOnly));
    }

    #endregion

    #region role commands

    private static Command CreateRoleCreateCommand()
    {
        var groupOption = GroupOption();
        var roleIdOption = RequiredOption("--role-id", "New role's ID, unique in the group. You can't change it later.");
        var roleNameOption = RequiredOption("--role-name", "Role's display name.");
        var command = new Command("create", "Create a role in a group")
        {
            groupOption,
            roleIdOption,
            roleNameOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildCreateRoleCall(
                groupId,
                parseResult.GetValue(roleIdOption)!,
                parseResult.GetValue(roleNameOption)!), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [CreateRolePath],
            Output: "The new role's name and ID, its group, and the group's new profile version. "
                + "--output json writes the response, with RoleId, RoleName, and ProfileVersion.",
            Terminal: GroupTerminalViews.RoleCreated(groupOption),
            Examples:
            [
                new("Create an officers role", "xbox playfab group role create --group \"Nod Arena clan\" --role-id officers --role-name Officers --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateRoleUpdateCommand()
    {
        var groupOption = GroupOption();
        var roleIdOption = RequiredOption("--role-id", "Role to rename.");
        var roleNameOption = RequiredOption("--role-name", "New display name.");
        var expectedProfileVersionOption = new Option<double?>("--expected-profile-version")
        {
            Description = "Update only if the group's ProfileVersion is still this.",
        };

        var command = new Command("update", "Rename a role")
        {
            groupOption,
            roleIdOption,
            roleNameOption,
            expectedProfileVersionOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildUpdateRoleCall(
                groupId,
                parseResult.GetValue(roleIdOption)!,
                parseResult.GetValue(roleNameOption)!,
                parseResult.GetValue(expectedProfileVersionOption)), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [UpdateRolePath],
            Output: "The role, its new name, and the group's new profile version, or that nothing changed and why. "
                + "--output json writes the response, with SetResult, OperationReason, and ProfileVersion.",
            Terminal: GroupTerminalViews.RoleUpdated(groupOption, roleIdOption, roleNameOption),
            Examples:
            [
                new("Rename the officers role", "xbox playfab group role update --group \"Nod Arena clan\" --role-id officers --role-name \"Senior officers\" --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateRoleDeleteCommand()
    {
        var groupOption = GroupOption();
        var roleIdOption = RequiredOption("--role-id", "Role to delete.");
        var command = new Command("delete", "Delete a role from a group")
        {
            groupOption,
            roleIdOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var roleId = parseResult.GetValue(roleIdOption)!;

            // Find the group first, as group delete does.
            return await ExecuteAsync(
                parseResult,
                groupOption,
                groupId => BuildDeleteRoleCall(groupId, roleId),
                cancellationToken,
                confirm: (group, ct) => Program.ConfirmDestructiveOperationAsync(
                    parseResult, DeleteRolePath, [.. GroupRows(group), ("Role", roleId)], ct));
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [DeleteRolePath],
            Output: "The deleted role and its group. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.RoleDeleted(groupOption, roleIdOption),
            Examples:
            [
                new("Delete the officers role", "xbox playfab group role delete --group \"Nod Arena clan\" --role-id officers --playfab-title-id ABC123 --confirm"),
            ]));
    }

    #endregion

    #region invite commands

    private static Command CreateInviteSendCommand()
    {
        var groupOption = GroupOption();
        var roleIdOption = OptionalOption("--role-id", "Role the entity joins. Default: the group's member role.");
        var autoAcceptOption = new Option<bool?>("--auto-accept")
        {
            Description = "If the entity already applied, accept its application instead of inviting it: true or false. Default: true.",
        };

        var command = new Command("send", "Invite an entity to join a group")
        {
            groupOption,
            roleIdOption,
            autoAcceptOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity to invite", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildInviteToGroupCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type,
                    parseResult.GetValue(roleIdOption),
                    parseResult.GetValue(autoAcceptOption)), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [InviteToGroupPath],
            Output: "The invited entity, the group, the role, and when the invitation expires. "
                + "--output json writes the response, with InvitedEntity, InvitedByEntity, Group, RoleId, and Expires.",
            Terminal: GroupTerminalViews.Invited,
            Examples:
            [
                new("Invite a player", "xbox playfab group invite send --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
                new("Invite the player with a Nintendo Service Account ID", "xbox playfab group invite send --group \"Nod Arena clan\" --player nintendo/0123456789abcdef --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateInviteAcceptCommand()
    {
        var groupOption = GroupOption();
        var command = new Command("accept", "Accept an invitation to join a group")
        {
            groupOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity that was invited", EntityRequirement.Optional);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildAcceptGroupInvitationCall(
                    groupId,
                    entity?.Id,
                    entity?.Type), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [AcceptGroupInvitationPath],
            Details: "Accepts for the entity, without asking the player.",
            Output: "The group, and the entity that accepted the invitation. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.RequestChanged("Accepted", "Invitation", groupOption, GroupTerminalViews.EntityOrTitle(entityOptions)),
            Examples:
            [
                new("Accept a player's invitation", "xbox playfab group invite accept --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateInviteRemoveCommand()
    {
        var groupOption = GroupOption();
        var command = new Command("remove", "Reject or withdraw an invitation to join a group")
        {
            groupOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity whose invitation to remove", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildRemoveGroupInvitationCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [RemoveGroupInvitationPath],
            Output: "The group, and the entity whose invitation was removed. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.RequestChanged("Removed", "Invitation", groupOption, GroupTerminalViews.Entity(entityOptions)),
            Examples:
            [
                new("Withdraw a player's invitation", "xbox playfab group invite remove --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateInviteListCommand()
    {
        var groupOption = GroupOption();
        var command = new Command("list", "List a group's outstanding invitations")
        {
            groupOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildListGroupInvitationsCall(
                groupId), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListGroupInvitationsPath],
            Output: "A row for each invitation, with the invited entity, its type, the role, and when it expires. "
                + "--output json writes the response, with Invitations.",
            Terminal: GroupTerminalViews.Invitations,
            Examples:
            [
                new("List the invitations as a table", "xbox playfab group invite list --group \"Nod Arena clan\" --output table"),
            ],
            Table: new TableView(
                nameof(ListGroupInvitationsResponse.Invitations),
                [
                    new TableColumn(
                        "INVITED ENTITY",
                        $"{nameof(GroupInvitation.InvitedEntity)}.{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Id)}",
                        38),
                    new TableColumn("ROLE ID", nameof(GroupInvitation.RoleId), 24),
                    new TableColumn("EXPIRES", nameof(GroupInvitation.Expires), 24),
                ])));
    }

    #endregion

    #region application commands

    private static Command CreateApplicationApplyCommand()
    {
        var groupOption = GroupOption();
        var autoAcceptOption = new Option<bool?>("--auto-accept")
        {
            Description = "If the group already invited the entity, accept the invitation instead of applying: true or false. Default: true.",
        };

        var command = new Command("apply", "Apply to join a group")
        {
            groupOption,
            autoAcceptOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity applying", EntityRequirement.Optional);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildApplyToGroupCall(
                    groupId,
                    entity?.Id,
                    entity?.Type,
                    parseResult.GetValue(autoAcceptOption)), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ApplyToGroupPath],
            Details: "Applies for the entity, without asking the player.",
            Output: "The group, the entity that applied, and when the application expires. "
                + "--output json writes the response, with Entity, Group, and Expires.",
            Terminal: GroupTerminalViews.Applied,
            Examples:
            [
                new("Apply for a player", "xbox playfab group application apply --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateApplicationAcceptCommand()
    {
        var groupOption = GroupOption();
        var command = new Command("accept", "Accept an entity's application to join a group")
        {
            groupOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity whose application to accept", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildAcceptGroupApplicationCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [AcceptGroupApplicationPath],
            Output: "The group, and the entity whose application was accepted. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.RequestChanged("Accepted", "Application", groupOption, GroupTerminalViews.Entity(entityOptions)),
            Examples:
            [
                new("Accept a player's application", "xbox playfab group application accept --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateApplicationRemoveCommand()
    {
        var groupOption = GroupOption();

        var command = new Command("remove", "Reject or withdraw an application to join a group")
        {
            groupOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity whose application to remove", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildRemoveGroupApplicationCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [RemoveGroupApplicationPath],
            Output: "The group, and the entity whose application was removed. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.RequestChanged("Removed", "Application", groupOption, GroupTerminalViews.Entity(entityOptions)),
            Examples:
            [
                new("Reject a player's application", "xbox playfab group application remove --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateApplicationListCommand()
    {
        var groupOption = GroupOption();

        var command = new Command("list", "List a group's outstanding applications")
        {
            groupOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildListGroupApplicationsCall(
                groupId), cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListGroupApplicationsPath],
            Output: "A row for each application, with the entity, its type, and when it expires. "
                + "--output json writes the response, with Applications.",
            Terminal: GroupTerminalViews.Applications,
            Examples:
            [
                new("List the applications as a table", "xbox playfab group application list --group \"Nod Arena clan\" --output table"),
            ],
            Table: new TableView(
                nameof(ListGroupApplicationsResponse.Applications),
                [
                    new TableColumn(
                        "ENTITY",
                        $"{nameof(GroupApplication.Entity)}.{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Id)}",
                        38),
                    new TableColumn("EXPIRES", nameof(GroupApplication.Expires), 24),
                ])));
    }

    #endregion

    #region block commands

    private static Command CreateBlockAddCommand()
    {
        var groupOption = GroupOption();

        var command = new Command("add", "Block an entity from joining a group")
        {
            groupOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity to block", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildBlockEntityCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [BlockEntityPath],
            Output: "The blocked entity and the group. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.EntityChanged("Blocked", groupOption, entityOptions),
            Examples:
            [
                new("Block a player", "xbox playfab group block add --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateBlockRemoveCommand()
    {
        var groupOption = GroupOption();

        var command = new Command("remove", "Unblock an entity so it can join a group again")
        {
            groupOption,
        };
        var entityOptions = EntityOptions.AddTo(command, "Entity to unblock", EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                return RunForGroupAsync(client, parseResult.GetValue(groupOption)!, groupId => BuildUnblockEntityCall(
                    groupId,
                    entity!.Value.Id,
                    entity.Value.Type), output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [UnblockEntityPath],
            Output: "The unblocked entity and the group. "
                + "--output json writes the response, whose data is empty.",
            Terminal: GroupTerminalViews.EntityChanged("Unblocked", groupOption, entityOptions),
            Examples:
            [
                new("Unblock a player", "xbox playfab group block remove --group \"Nod Arena clan\" --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123"),
            ]));
    }

    private static Command CreateBlockListCommand()
    {
        var groupOption = GroupOption();

        var command = new Command("list", "List the entities blocked from joining a group")
        {
            groupOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            return await ExecuteAsync(parseResult, groupOption, groupId => BuildListGroupBlocksCall(
                groupId), cancellationToken);
        });

        var table = new TableView(
            nameof(ListGroupBlocksResponse.BlockedEntities),
            [
                new TableColumn(
                    "BLOCKED ENTITY",
                    $"{nameof(GroupBlock.Entity)}.{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Id)}",
                    38),
                new TableColumn(
                    "ENTITY TYPE",
                    $"{nameof(GroupBlock.Entity)}.{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Type)}",
                    24),
            ]);

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListGroupBlocksPath],
            Output: "A row for each blocked entity, with its ID and type. "
                + "--output json writes the response, with BlockedEntities.",
            Terminal: TerminalView.List(table, "blocked entity", "blocked entities"),
            Examples:
            [
                new("List blocked entities as a table", "xbox playfab group block list --group \"Nod Arena clan\" --output table"),
            ],
            Table: table));
    }

    #endregion

    #region membership commands

    private static Command CreateMembershipListCommand()
    {
        var command = new Command("list", "List the groups and roles an entity belongs to");
        var entityOptions = EntityOptions.AddTo(command, "Entity whose groups to list", EntityRequirement.Optional);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                var (apiPath, request) = BuildListMembershipCall(entity?.Id, entity?.Type);
                return RunAsync(client, apiPath, request, output, stdout, stderr, cancellationToken);
            }));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListMembershipPath],
            Output: "A row for each group the entity belongs to, with its name, the entity's roles in it, and its ID. "
                + "--output json writes the response, with Groups.",
            Terminal: GroupTerminalViews.Memberships,
            Examples:
            [
                new("List a player's groups as a table", "xbox playfab group membership list --entity title_player_account/TITLEPLAYER123 --output table"),
                new("List the groups of the player with a PlayFab ID", "xbox playfab group membership list --player master/PLAYER123"),
            ],
            Table: new TableView(
                nameof(ListMembershipResponse.Groups),
                [
                    new TableColumn(
                        "GROUP ID",
                        $"{nameof(GroupWithRoles.Group)}.{nameof(EntityKey.Id)}",
                        38),
                    new TableColumn("GROUP NAME", nameof(GroupWithRoles.GroupName), 36),
                ])));
    }

    private static Command CreateMembershipListOpportunitiesCommand()
    {
        var command = new Command("list", "List an entity's outstanding group invitations and applications");
        var entityOptions = EntityOptions.AddTo(command, "Entity whose invitations and applications to list", EntityRequirement.Optional);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
            {
                var (apiPath, request) = BuildListMembershipOpportunitiesCall(entity?.Id, entity?.Type);
                return RunAsync(client, apiPath, request, output, stdout, stderr, cancellationToken);
            }));

        var table = TableView.Merged(
            "TYPE",
            [
                new TableSource(nameof(ListMembershipOpportunitiesResponse.Invitations), "invitation"),
                new TableSource(nameof(ListMembershipOpportunitiesResponse.Applications), "application"),
            ],
            [
                new TableColumn(
                    "GROUP ID",
                    $"{nameof(GroupInvitation.Group)}.{nameof(EntityKey.Id)}",
                    38),
                new TableColumn("ROLE ID", nameof(GroupInvitation.RoleId), 24)
                {
                    OnlyIn = [nameof(ListMembershipOpportunitiesResponse.Invitations)],
                },
                new TableColumn("EXPIRES", nameof(GroupInvitation.Expires), 24),
            ]);

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListMembershipOpportunitiesPath],
            Output: "A row for each invitation and application, with its type, group, role, and when it expires. "
                + "--output json writes the response, with Invitations and Applications.",
            Terminal: TerminalView.List(table, "opportunity", "opportunities"),
            Examples:
            [
                new("List a player's invitations and applications as a table", "xbox playfab group membership opportunity list --entity title_player_account/TITLEPLAYER123 --output table"),
            ],
            Table: table));
    }

    #endregion

    #region Shared option factories

    private static Option<string> GroupOption() =>
        RequiredOption("--group", "Group name or ID.");

    private static Option<string[]> MemberIdOption(string verb) =>
        OptionValues.RepeatableOption("--member-id", $"Member entity ID to {verb}. Repeat for more.", helpName: "id", required: true);

    #endregion

    #region EntityKey / member helpers

    private static EntityKey Group(string id) => new() { Id = id };

    /// <summary>
    /// Builds an <see cref="EntityKey"/> from an id/type pair, returning <c>null</c> when both
    /// are absent (so an optional entity field is omitted from the request).
    /// </summary>
    private static EntityKey? Entity(string? id, string? type) =>
        id is null && type is null ? null : new EntityKey { Id = id, Type = type };

    /// <summary>
    /// Maps member ids to <see cref="EntityKey"/> values that all share <paramref name="memberType"/>.
    /// </summary>
    internal static List<EntityKey> BuildMembers(IReadOnlyList<string> memberIds, string memberType) =>
        memberIds.Select(id => new EntityKey { Id = id, Type = memberType }).ToList();

    /// <summary>
    /// The member ids a <c>group member</c> command acts on, trimmed and with duplicates dropped,
    /// in the order given.
    /// </summary>
    internal static IReadOnlyList<string> MemberIds(ParseResult parseResult, Option<string[]> memberIdOption) =>
        TrimValues(parseResult.GetValue(memberIdOption)).Distinct().ToList();

    #endregion

    #region Shared executor

    /// <summary>
    /// Sends the request <paramref name="build"/> makes for the ID of the group <paramref name="groupOption"/>
    /// names, through <see cref="RunForGroupAsync"/> and the shared helpers:
    /// <see cref="PlayFabCommandHelper.WithClientAsync"/> builds the client and resolves the global
    /// <c>--output</c> / <c>--data-only</c> options, and <see cref="PlayFabCommandHelper.RunAsync{TRequest}"/>
    /// serializes, calls, and formats the response or error. Returns 0 on success; 1 on failure.
    /// </summary>
    private static Task<int> ExecuteAsync<TRequest>(
        ParseResult parseResult,
        Option<string> groupOption,
        Func<string, (string apiPath, TRequest request)> build,
        CancellationToken cancellationToken,
        Func<FoundGroup, CancellationToken, Task<bool>>? confirm = null)
        where TRequest : class =>
        WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
            RunForGroupAsync(
                client, parseResult.GetValue(groupOption)!, build, output, stdout, stderr, cancellationToken, confirm));

    /// <summary>
    /// Sends the request <paramref name="build"/> makes for the ID of the group <paramref name="group"/>
    /// names. An ID is sent as is; a name is looked up first, and nothing is sent when the service
    /// refuses the lookup. A destructive command passes <paramref name="confirm"/>, which asks about the
    /// group after looking up even an ID, so the question shows its name, and sends nothing unless it
    /// returns <c>true</c>.
    /// </summary>
    private static async Task<int> RunForGroupAsync<TRequest>(
        PlayFabApiClient client,
        string group,
        Func<string, (string apiPath, TRequest request)> build,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        Func<FoundGroup, CancellationToken, Task<bool>>? confirm = null)
        where TRequest : class
    {
        // An ID is sent as is, except to a destructive command, whose question shows the group's name.
        // The question shows the group, so a destructive command doesn't write its own row too.
        var found = IsEntityId(group) && confirm is null
            ? new FoundGroup(group, null)
            : await FindGroupAsync(client, group, announce: confirm is null, stderr, cancellationToken);
        if (found is null)
        {
            return 1;
        }

        if (confirm is not null && !await confirm(found, cancellationToken))
        {
            return 1;
        }

        var (apiPath, request) = build(found.Id);
        return await RunAsync(
            client, apiPath, request, output, stdout, stderr, cancellationToken, confirmedDestructive: confirm is not null);
    }

    /// <summary>A group's ID, and its name when it was looked up and the service returned one.</summary>
    private sealed record FoundGroup(string Id, string? Name);

    /// <summary>The rows a destructive command's question shows for <paramref name="group"/>.</summary>
    private static IEnumerable<(string Label, string? Value)> GroupRows(FoundGroup group) =>
        [("Group", group.Name), ("Group ID", group.Id)];

    /// <summary>
    /// Returns the group <paramref name="value"/> names, by looking it up with
    /// <see cref="BuildGetGroupCall"/>. When <paramref name="announce"/>, writes a row naming the group
    /// found. Returns <c>null</c> after writing the failure when the service refuses the lookup.
    /// </summary>
    private static async Task<FoundGroup?> FindGroupAsync(
        PlayFabApiClient client, string value, bool announce, TextWriter stderr, CancellationToken cancellationToken)
    {
        try
        {
            var (apiPath, request) = BuildGetGroupCall(value);
            var response = await client.CallApiAsync<GetGroupRequest, GetGroupResponse>(
                apiPath, request, cancellationToken);
            var groupId = response.Group?.Id ?? value;
            var name = response.GroupName;
            if (announce)
            {
                // "✓ Group   Nod Arena clan   GROUP123", so the reader sees which group the name chose.
                StepLog.Start().Write(StatusRow.Done(
                    "Group", Line.Plain(name ?? value).In(StyleNames.GridValueSubject), groupId));
            }

            return new FoundGroup(groupId, name);
        }
        catch (PlayFabApiException ex) when (cancellationToken.IsCancellationRequested
            && ex.HttpStatusCode is null or (>= 200 and < 300))
        {
            // Ctrl+C during the lookup, which only reads: stop quietly with 130, as CommandErrorBoundary does.
            // An error status that already arrived is reported instead.
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr, $"--group {value}");
            return null;
        }
    }

    private static bool IsEntityId(string value) =>
        value.Length == 16 && value.All(char.IsAsciiHexDigit);

    #endregion

    #region Build helpers

    internal static (string apiPath, CreateGroupRequest request) BuildCreateGroupCall(
        string groupName, string? entityId, string? entityType) =>
        (CreateGroupPath, new CreateGroupRequest
        {
            GroupName = groupName,
            Entity = Entity(entityId, entityType),
        });

    /// <summary>
    /// Builds a GetGroup request for <paramref name="group"/>: a value shaped like a PlayFab entity ID,
    /// 16 hexadecimal characters, is sent as the group's ID, and anything else as its name.
    /// </summary>
    internal static (string apiPath, GetGroupRequest request) BuildGetGroupCall(string group) =>
        IsEntityId(group)
            // GetGroup already operates on a group, so only the id is sent — no entity type.
            ? (GetGroupPath, new GetGroupRequest { Group = Group(group) })
            : (GetGroupPath, new GetGroupRequest { GroupName = group });

    internal static (string apiPath, UpdateGroupRequest request) BuildUpdateGroupCall(
        string groupId, string? groupName, string? adminRoleId,
        string? memberRoleId, double? expectedProfileVersion) =>
        (UpdateGroupPath, new UpdateGroupRequest
        {
            // UpdateGroup already operates on a group, so only the id is sent — no entity type.
            Group = Group(groupId),
            GroupName = groupName,
            AdminRoleId = adminRoleId,
            MemberRoleId = memberRoleId,
            ExpectedProfileVersion = expectedProfileVersion,
        });

    internal static (string apiPath, DeleteGroupRequest request) BuildDeleteGroupCall(
        string groupId) =>
        (DeleteGroupPath, new DeleteGroupRequest { Group = Group(groupId) });

    internal static (string apiPath, AddMembersRequest request) BuildAddMembersCall(
        string groupId, IReadOnlyList<string> memberIds, string memberType, string? roleId) =>
        (AddMembersPath, new AddMembersRequest
        {
            Group = Group(groupId),
            Members = BuildMembers(memberIds, memberType),
            RoleId = roleId,
        });

    internal static (string apiPath, RemoveMembersRequest request) BuildRemoveMembersCall(
        string groupId, IReadOnlyList<string> memberIds, string memberType, string? roleId) =>
        (RemoveMembersPath, new RemoveMembersRequest
        {
            Group = Group(groupId),
            Members = BuildMembers(memberIds, memberType),
            RoleId = roleId,
        });

    internal static (string apiPath, ChangeMemberRoleRequest request) BuildChangeMemberRoleCall(
        string groupId, IReadOnlyList<string> memberIds, string memberType,
        string originRoleId, string destinationRoleId) =>
        (ChangeMemberRolePath, new ChangeMemberRoleRequest
        {
            Group = Group(groupId),
            Members = BuildMembers(memberIds, memberType),
            OriginRoleId = originRoleId,
            DestinationRoleId = destinationRoleId,
        });

    internal static (string apiPath, ListGroupMembersRequest request) BuildListGroupMembersCall(
        string groupId) =>
        (ListGroupMembersPath, new ListGroupMembersRequest { Group = Group(groupId) });

    internal static (string apiPath, IsMemberRequest request) BuildIsMemberCall(
        string groupId, string entityId, string entityType, string? roleId) =>
        (IsMemberPath, new IsMemberRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
            RoleId = roleId,
        });

    internal static (string apiPath, CreateGroupRoleRequest request) BuildCreateRoleCall(
        string groupId, string roleId, string roleName) =>
        (CreateRolePath, new CreateGroupRoleRequest
        {
            Group = Group(groupId),
            RoleId = roleId,
            RoleName = roleName,
        });

    internal static (string apiPath, UpdateGroupRoleRequest request) BuildUpdateRoleCall(
        string groupId, string roleId, string roleName,
        double? expectedProfileVersion) =>
        (UpdateRolePath, new UpdateGroupRoleRequest
        {
            Group = Group(groupId),
            RoleId = roleId,
            RoleName = roleName,
            ExpectedProfileVersion = expectedProfileVersion,
        });

    internal static (string apiPath, DeleteRoleRequest request) BuildDeleteRoleCall(
        string groupId, string roleId) =>
        (DeleteRolePath, new DeleteRoleRequest
        {
            Group = Group(groupId),
            RoleId = roleId,
        });

    internal static (string apiPath, InviteToGroupRequest request) BuildInviteToGroupCall(
        string groupId, string entityId, string entityType,
        string? roleId, bool? autoAccept) =>
        (InviteToGroupPath, new InviteToGroupRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
            RoleId = roleId,
            AutoAcceptOutstandingApplication = autoAccept,
        });

    internal static (string apiPath, AcceptGroupInvitationRequest request) BuildAcceptGroupInvitationCall(
        string groupId, string? entityId, string? entityType) =>
        (AcceptGroupInvitationPath, new AcceptGroupInvitationRequest
        {
            Group = Group(groupId),
            Entity = Entity(entityId, entityType),
        });

    internal static (string apiPath, RemoveGroupInvitationRequest request) BuildRemoveGroupInvitationCall(
        string groupId, string entityId, string entityType) =>
        (RemoveGroupInvitationPath, new RemoveGroupInvitationRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
        });

    internal static (string apiPath, ListGroupInvitationsRequest request) BuildListGroupInvitationsCall(
        string groupId) =>
        (ListGroupInvitationsPath, new ListGroupInvitationsRequest { Group = Group(groupId) });

    internal static (string apiPath, ApplyToGroupRequest request) BuildApplyToGroupCall(
        string groupId, string? entityId, string? entityType, bool? autoAccept) =>
        (ApplyToGroupPath, new ApplyToGroupRequest
        {
            Group = Group(groupId),
            Entity = Entity(entityId, entityType),
            AutoAcceptOutstandingInvite = autoAccept,
        });

    internal static (string apiPath, AcceptGroupApplicationRequest request) BuildAcceptGroupApplicationCall(
        string groupId, string entityId, string entityType) =>
        (AcceptGroupApplicationPath, new AcceptGroupApplicationRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
        });

    internal static (string apiPath, RemoveGroupApplicationRequest request) BuildRemoveGroupApplicationCall(
        string groupId, string entityId, string entityType) =>
        (RemoveGroupApplicationPath, new RemoveGroupApplicationRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
        });

    internal static (string apiPath, ListGroupApplicationsRequest request) BuildListGroupApplicationsCall(
        string groupId) =>
        (ListGroupApplicationsPath, new ListGroupApplicationsRequest { Group = Group(groupId) });

    internal static (string apiPath, BlockEntityRequest request) BuildBlockEntityCall(
        string groupId, string entityId, string entityType) =>
        (BlockEntityPath, new BlockEntityRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
        });

    internal static (string apiPath, UnblockEntityRequest request) BuildUnblockEntityCall(
        string groupId, string entityId, string entityType) =>
        (UnblockEntityPath, new UnblockEntityRequest
        {
            Group = Group(groupId),
            Entity = new EntityKey { Id = entityId, Type = entityType },
        });

    internal static (string apiPath, ListGroupBlocksRequest request) BuildListGroupBlocksCall(
        string groupId) =>
        (ListGroupBlocksPath, new ListGroupBlocksRequest { Group = Group(groupId) });

    internal static (string apiPath, ListMembershipRequest request) BuildListMembershipCall(
        string? entityId, string? entityType) =>
        (ListMembershipPath, new ListMembershipRequest { Entity = Entity(entityId, entityType) });

    internal static (string apiPath, ListMembershipOpportunitiesRequest request) BuildListMembershipOpportunitiesCall(
        string? entityId, string? entityType) =>
        (ListMembershipOpportunitiesPath, new ListMembershipOpportunitiesRequest
        {
            Entity = Entity(entityId, entityType),
        });

    #endregion
}
