// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using XboxDevCLI.PlayFab.Generated.Groups;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>How <c>xbox playfab group</c> shows its results in the terminal format.</summary>
/// <remarks>
/// Most Groups operations return an empty response, so a change names what it acted on from the
/// command's own options.
/// </remarks>
internal static class GroupTerminalViews
{
    private const string EntityId = $"{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Id)}";
    private const string EntityType = $"{nameof(EntityWithLineage.Key)}.{nameof(EntityKey.Type)}";

    /// <summary>One group, as labeled fields.</summary>
    internal static TerminalView Get { get; } = TerminalView.Rows(context =>
    [
        StatusRow.Field("Name", TerminalValues.Text(context.Payload, nameof(GetGroupResponse.GroupName)).In(StyleNames.GridValueSubject)),
        .. GroupFields(context.Payload),
    ]);

    /// <summary>A created group: its name, then its fields.</summary>
    internal static TerminalView Created { get; } = TerminalView.Outcome(
        context => StatusRow.Done("Created", TerminalValues.Text(context.Payload, nameof(CreateGroupResponse.GroupName)).In(StyleNames.GridValueSubject)),
        context => GroupFields(context.Payload));

    /// <summary>The groups an entity belongs to, a row each, with the roles it has in each.</summary>
    internal static TerminalView Memberships { get; } = TerminalView.Collection(
        nameof(ListMembershipResponse.Groups),
        "group",
        TerminalColumn.Of("NAME", nameof(GroupWithRoles.GroupName), 32),
        new TerminalColumn("ROLES", group => RoleIds(group), 32),
        TerminalColumn.Of("GROUP ID", $"{nameof(GroupWithRoles.Group)}.{nameof(EntityKey.Id)}", 38));

    /// <summary>A group's outstanding invitations, a row each.</summary>
    internal static TerminalView Invitations { get; } = TerminalView.Collection(
        nameof(ListGroupInvitationsResponse.Invitations),
        "invitation",
        TerminalColumn.Of("ENTITY", $"{nameof(GroupInvitation.InvitedEntity)}.{EntityId}", 38),
        TerminalColumn.Of("TYPE", $"{nameof(GroupInvitation.InvitedEntity)}.{EntityType}", 24),
        TerminalColumn.Of("ROLE", nameof(GroupInvitation.RoleId), 24),
        TimeColumn("EXPIRES", nameof(GroupInvitation.Expires)));

    /// <summary>A group's outstanding applications, a row each.</summary>
    internal static TerminalView Applications { get; } = TerminalView.Collection(
        nameof(ListGroupApplicationsResponse.Applications),
        "application",
        TerminalColumn.Of("ENTITY", $"{nameof(GroupApplication.Entity)}.{EntityId}", 38),
        TerminalColumn.Of("TYPE", $"{nameof(GroupApplication.Entity)}.{EntityType}", 24),
        TimeColumn("EXPIRES", nameof(GroupApplication.Expires)));

    /// <summary>A sent invitation: who was invited, then the group, role, and when it expires.</summary>
    internal static TerminalView Invited { get; } = TerminalView.Outcome(
        context => StatusRow.Done(
            "Invited",
            TerminalValues.Text(context.Payload, $"{nameof(InviteToGroupResponse.InvitedEntity)}.{EntityId}").In(StyleNames.GridValueSubject),
            TerminalValues.Text(context.Payload, $"{nameof(InviteToGroupResponse.InvitedEntity)}.{EntityType}")),
        context =>
        [
            StatusRow.Field("Group", TerminalValues.Text(context.Payload, $"{nameof(InviteToGroupResponse.Group)}.{nameof(EntityKey.Id)}")),
            StatusRow.Field("Role", TerminalValues.Text(context.Payload, nameof(InviteToGroupResponse.RoleId))),
            StatusRow.Field("Expires", TerminalValues.Time(context.Payload, nameof(InviteToGroupResponse.Expires))),
        ]);

    /// <summary>A sent application: the group, then who applied and when it expires.</summary>
    internal static TerminalView Applied { get; } = TerminalView.Outcome(
        context => StatusRow.Done(
            "Applied",
            TerminalValues.Text(context.Payload, $"{nameof(ApplyToGroupResponse.Group)}.{nameof(EntityKey.Id)}").In(StyleNames.GridValueSubject)),
        context =>
        [
            StatusRow.Field(
                "Entity",
                TerminalValues.Text(context.Payload, $"{nameof(ApplyToGroupResponse.Entity)}.{EntityId}"),
                TerminalValues.Text(context.Payload, $"{nameof(ApplyToGroupResponse.Entity)}.{EntityType}")),
            StatusRow.Field("Expires", TerminalValues.Time(context.Payload, nameof(ApplyToGroupResponse.Expires))),
        ]);

    /// <summary>A deleted group.</summary>
    internal static TerminalView Deleted(Option<string> groupId) =>
        TerminalView.Outcome(context => StatusRow.Done("Deleted", Subject(Value(context, groupId))));

    /// <summary>
    /// An updated group: its ID, then what the command changed and its new profile version, or
    /// that nothing changed and why.
    /// </summary>
    internal static TerminalView Updated(
        Option<string> groupId,
        Option<string?> groupName,
        Option<string?> adminRoleId,
        Option<string?> memberRoleId) =>
        Update(
            context => Value(context, groupId),
            context =>
            [
                .. Changed(context, "Name", groupName),
                .. Changed(context, "Admin role", adminRoleId),
                .. Changed(context, "Member role", memberRoleId),
            ]);

    /// <summary>A created role: its name, then its ID, group, and the group's new profile version.</summary>
    internal static TerminalView RoleCreated(Option<string> groupId) => TerminalView.Outcome(
        context => StatusRow.Done("Created", TerminalValues.Text(context.Payload, nameof(CreateGroupRoleResponse.RoleName)).In(StyleNames.GridValueSubject)),
        context =>
        [
            StatusRow.Field("Role ID", TerminalValues.Text(context.Payload, nameof(CreateGroupRoleResponse.RoleId))),
            StatusRow.Field("Group", Value(context, groupId)),
            StatusRow.Field("Profile version", TerminalValues.Text(context.Payload, nameof(CreateGroupRoleResponse.ProfileVersion))),
        ]);

    /// <summary>An updated role: its ID, then its new name, its group, and the group's new profile version.</summary>
    internal static TerminalView RoleUpdated(Option<string> groupId, Option<string> roleId, Option<string> roleName) =>
        Update(
            context => Value(context, roleId),
            context =>
            [
                StatusRow.Field("Name", Value(context, roleName)),
                StatusRow.Field("Group", Value(context, groupId)),
            ]);

    /// <summary>A deleted role, and its group.</summary>
    internal static TerminalView RoleDeleted(Option<string> groupId, Option<string> roleId) => TerminalView.Outcome(
        context => StatusRow.Done("Deleted", Subject(Value(context, roleId))),
        context => [StatusRow.Field("Group", Value(context, groupId))]);

    /// <summary>
    /// Members added to, removed from, or moved between roles of a group: how many, then the
    /// group, the role, and the members.
    /// </summary>
    /// <param name="change">The past-tense verb, such as <c>Added</c>.</param>
    /// <param name="groupId">The group's option.</param>
    /// <param name="memberIds">The members' options.</param>
    /// <param name="role">The role row, or <c>null</c> to leave it out.</param>
    private static TerminalView MembersChanged(
        string change,
        Option<string> groupId,
        GroupCommandFactory.MemberIdOptions memberIds,
        Func<TerminalContext, Line?> role) => TerminalView.Outcome(
        context =>
        {
            var ids = context.ParseResult is { } parseResult ? memberIds.Ids(parseResult) : [];
            return StatusRow.Done(change, TerminalValues.Count(ids.Count, "member").In(StyleNames.GridValueSubject));
        },
        context => MemberRows(context, groupId, memberIds, role(context)));

    /// <summary>Members added to a group, to the role named or the group's member role.</summary>
    internal static TerminalView MembersAdded(
        Option<string> groupId,
        GroupCommandFactory.MemberIdOptions memberIds,
        Option<string?> roleId) =>
        MembersChanged("Added", groupId, memberIds, context => Line.Plain(context.Option(roleId) ?? "Member role"));

    /// <summary>Members removed from a group, or from the role named.</summary>
    internal static TerminalView MembersRemoved(
        Option<string> groupId,
        GroupCommandFactory.MemberIdOptions memberIds,
        Option<string?> roleId) =>
        MembersChanged("Removed", groupId, memberIds, context => context.Option(roleId) is { } role ? Line.Plain(role) : null);

    /// <summary>Members moved from one role to another.</summary>
    internal static TerminalView MembersMoved(
        Option<string> groupId,
        GroupCommandFactory.MemberIdOptions memberIds,
        Option<string> originRoleId,
        Option<string> destinationRoleId) =>
        MembersChanged("Moved", groupId, memberIds, context => Line.Range(Value(context, originRoleId), Value(context, destinationRoleId)));

    /// <summary>Whether an entity is a member of a group, or of one of its roles.</summary>
    internal static TerminalView IsMember(
        Option<string> groupId,
        EntityOptions entity,
        Option<string?> roleId) => TerminalView.Rows(context =>
        [
            StatusRow.Field("Member", TerminalValues.Text(context.Payload, nameof(IsMemberResponse.IsMember)).In(StyleNames.GridValueSubject)),
            StatusRow.Field("Entity", Id(context, entity), Type(context, entity)),
            StatusRow.Field("Group", Value(context, groupId)),
            StatusRow.Field("Role", context.Option(roleId) is { } role ? Line.Plain(role) : Line.Plain("Any role")),
        ]);

    /// <summary>
    /// A change to an entity, such as blocking it: the entity and its type, then the group.
    /// </summary>
    internal static TerminalView EntityChanged(
        string change,
        Option<string> groupId,
        EntityOptions entity) => TerminalView.Outcome(
        context => StatusRow.Done(change, Subject(Id(context, entity)), Type(context, entity)),
        context => [StatusRow.Field("Group", Value(context, groupId))]);

    /// <summary>
    /// A change to an invitation or application, such as accepting it: what changed, then the
    /// group and the entity it's for, or the title when the command names none.
    /// </summary>
    /// <param name="change">The past-tense verb, such as <c>Accepted</c>.</param>
    /// <param name="noun">What changed, such as <c>Invitation</c>.</param>
    /// <param name="groupId">The group's option.</param>
    /// <param name="entity">The entity's ID and type.</param>
    internal static TerminalView RequestChanged(
        string change,
        string noun,
        Option<string> groupId,
        Func<TerminalContext, (Line Id, Line Type)> entity) => TerminalView.Outcome(
        context => StatusRow.Done(change, Subject(noun)),
        context =>
        {
            var (id, type) = entity(context);
            return [StatusRow.Field("Group", Value(context, groupId)), StatusRow.Field("Entity", id, type)];
        });

    /// <summary>The entity a command requires.</summary>
    internal static Func<TerminalContext, (Line Id, Line Type)> Entity(EntityOptions entity) =>
        context => (Id(context, entity), Type(context, entity));

    /// <summary>The entity a command names, or the title when it names none.</summary>
    internal static Func<TerminalContext, (Line Id, Line Type)> EntityOrTitle(EntityOptions entity) =>
        context => Named(context, entity) is { } named
            ? (Line.Plain(named.Id), Line.Plain(named.Type))
            : (Line.Plain("The title"), Line.Empty);

    private static TerminalView Update(Func<TerminalContext, Line> subject, Func<TerminalContext, IEnumerable<StatusRow>> fields) =>
        TerminalView.Outcome(
            context => TerminalValues.Read(context.Payload, nameof(UpdateGroupResponse.SetResult)) is { ValueKind: JsonValueKind.String } result
                && result.GetString() == nameof(OperationTypes.None)
                    ? StatusRow.Warning("Unchanged", Subject(subject(context)), TerminalValues.Text(context.Payload, nameof(UpdateGroupResponse.OperationReason)))
                    : StatusRow.Done("Updated", Subject(subject(context))),
            context =>
            [
                .. fields(context),
                StatusRow.Field("Profile version", TerminalValues.Text(context.Payload, nameof(UpdateGroupResponse.ProfileVersion))),
            ]);

    private static IEnumerable<StatusRow> MemberRows(
        TerminalContext context,
        Option<string> groupId,
        GroupCommandFactory.MemberIdOptions memberIds,
        Line? role)
    {
        yield return StatusRow.Field("Group", Value(context, groupId));
        if (role is not null)
        {
            yield return StatusRow.Field("Role", role);
        }

        var ids = context.ParseResult is { } parseResult ? memberIds.Ids(parseResult) : [];
        yield return StatusRow.Field("Members", Line.Join(ids.Select(id => (Line?)Line.Plain(id))));
    }

    private static IEnumerable<StatusRow> GroupFields(JsonElement group)
    {
        yield return StatusRow.Field("Group ID", TerminalValues.Text(group, $"{nameof(GetGroupResponse.Group)}.{nameof(EntityKey.Id)}"));
        yield return StatusRow.Field("Roles", RoleIds(group));
        yield return StatusRow.Field("Admin role", TerminalValues.Text(group, nameof(GetGroupResponse.AdminRoleId)));
        yield return StatusRow.Field("Member role", TerminalValues.Text(group, nameof(GetGroupResponse.MemberRoleId)));
        yield return StatusRow.Field("Created", TerminalValues.Time(group, nameof(GetGroupResponse.Created)));
        yield return StatusRow.Field("Profile version", TerminalValues.Text(group, nameof(GetGroupResponse.ProfileVersion)));
    }

    private static IEnumerable<StatusRow> Changed(TerminalContext context, string label, Option<string?> option)
    {
        if (context.Option(option) is { } value)
        {
            yield return StatusRow.Field(label, value);
        }
    }

    /// <summary>
    /// A group's role IDs, from either shape the service returns them in: an object from role ID
    /// to name for one group, or a list of roles for each group an entity belongs to.
    /// </summary>
    private static Line RoleIds(JsonElement group)
    {
        IEnumerable<string?> ids = TerminalValues.Read(group, nameof(GetGroupResponse.Roles)) switch
        {
            { ValueKind: JsonValueKind.Object } roles => roles.EnumerateObject().Select(role => role.Name),
            { ValueKind: JsonValueKind.Array } roles => roles.EnumerateArray()
                .Select(role => TerminalValues.Read(role, nameof(GroupRole.RoleId)) is { ValueKind: JsonValueKind.String } id ? id.GetString() : null),
            _ => [],
        };
        var line = Line.Join(ids.Select(id => (Line?)Line.Plain(id)));
        return line.IsEmpty ? TerminalValues.Missing : line;
    }

    private static TerminalColumn TimeColumn(string header, string property) =>
        new(header, record => TerminalValues.Time(record, property), 24);

    private static Line Value(TerminalContext context, Option<string> option) =>
        context.ParseResult?.GetValue(option) is { } value && !string.IsNullOrWhiteSpace(value)
            ? Line.Plain(value.Trim())
            : TerminalValues.Missing;

    private static EntityRef? Named(TerminalContext context, EntityOptions entity) =>
        context.ParseResult is { } parseResult ? entity.Named(parseResult) : null;

    private static Line Id(TerminalContext context, EntityOptions entity) =>
        Named(context, entity) is { } named ? Line.Plain(named.Id) : TerminalValues.Missing;

    private static Line Type(TerminalContext context, EntityOptions entity) =>
        Named(context, entity) is { } named ? Line.Plain(named.Type) : TerminalValues.Missing;

    private static Line Subject(Line value) => value.In(StyleNames.GridValueSubject);
}
