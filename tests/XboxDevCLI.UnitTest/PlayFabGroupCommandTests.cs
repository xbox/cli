// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Safety;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class PlayFabGroupCommandTests
{
    #region Command structure tests

    [Fact]
    public void GroupsCommand_HasExpectedTopLevelSubcommands()
    {
        var command = GroupCommandFactory.Create();

        Assert.Equal("group", command.Name);
        foreach (var name in new[] { "create", "get", "update", "delete", "member", "role", "invite", "application", "block", "membership" })
        {
            Assert.Contains(command.Subcommands, c => c.Name == name);
        }
    }

    [Theory]
    [InlineData("member", new[] { "add", "remove", "change-role", "list", "is-member" })]
    [InlineData("role", new[] { "create", "update", "delete" })]
    [InlineData("invite", new[] { "send", "accept", "remove", "list" })]
    [InlineData("application", new[] { "apply", "accept", "remove", "list" })]
    [InlineData("block", new[] { "add", "remove", "list" })]
    public void GroupsSubgroup_HasExpectedLeafCommands(string subgroup, string[] expected)
    {
        var group = GroupCommandFactory.Create().Subcommands.First(c => c.Name == subgroup);

        Assert.Equal(expected.Length, group.Subcommands.Count);
        foreach (var name in expected)
        {
            Assert.Contains(group.Subcommands, c => c.Name == name);
        }
    }

    [Fact]
    public void MembershipSubgroup_HasListAndOpportunityList()
    {
        var membership = GroupCommandFactory.Create().Subcommands.First(c => c.Name == "membership");

        Assert.Contains(membership.Subcommands, c => c.Name == "list");
        var opportunity = Assert.Single(membership.Subcommands, c => c.Name == "opportunity");
        Assert.Contains(opportunity.Subcommands, c => c.Name == "list");
    }

    [Theory]
    [InlineData("member is-member")]
    [InlineData("invite send")]
    [InlineData("invite remove")]
    [InlineData("application accept")]
    [InlineData("application remove")]
    [InlineData("block add")]
    [InlineData("block remove")]
    public void EntityTargetedCommands_RequireAnEntity(string verb)
    {
        var result = Program.BuildRootCommand().Parse(
            $"playfab group {verb} --group 0123456789ABCDEF", Program.NoResponseFileConfig);

        Assert.Contains(result.Errors, e => e.Message == EntityOptions.RequiredError);
    }

    [Theory]
    [InlineData("create --group-name Guild")]
    [InlineData("invite accept --group 0123456789ABCDEF")]
    [InlineData("application apply --group 0123456789ABCDEF")]
    [InlineData("membership list")]
    [InlineData("membership opportunity list")]
    public void TitleDefaultCommands_DoNotRequireAnEntity(string verb)
    {
        var result = Program.BuildRootCommand().Parse(
            $"playfab group {verb}", Program.NoResponseFileConfig);

        Assert.Empty(result.Errors);
    }

    #endregion

    #region Build-helper mapping tests

    [Fact]
    public void BuildCreateGroupCall_MapsNameAndOptionalOwner()
    {
        var (apiPath, request) = GroupCommandFactory.BuildCreateGroupCall("Guild", "P1", "title_player_account");

        Assert.Equal("/Group/CreateGroup", apiPath);
        Assert.Equal("Guild", request.GroupName);
        Assert.Equal("P1", request.Entity!.Id);
        Assert.Equal("title_player_account", request.Entity!.Type);
    }

    [Fact]
    public void BuildCreateGroupCall_OmitsOwnerWhenNotProvided()
    {
        var (_, request) = GroupCommandFactory.BuildCreateGroupCall("Guild", null, null);

        Assert.Null(request.Entity);
    }

    [Fact]
    public void BuildGetGroupCall_ById_MapsIdWithoutType()
    {
        var (apiPath, request) = GroupCommandFactory.BuildGetGroupCall("0123456789ABCDEF");

        Assert.Equal("/Group/GetGroup", apiPath);
        Assert.Equal("0123456789ABCDEF", request.Group!.Id);
        Assert.Null(request.Group!.Type);
        Assert.Null(request.GroupName);
    }

    [Theory]
    [InlineData("Guild")]
    [InlineData("0123456789ABCDEG")]
    [InlineData("0123456789ABCDE")]
    [InlineData(" Nod Arena clan ")]
    public void BuildGetGroupCall_ByName_MapsNameAndOmitsGroup(string name)
    {
        var (_, request) = GroupCommandFactory.BuildGetGroupCall(name);

        Assert.Null(request.Group);
        Assert.Equal(name, request.GroupName);
    }

    [Fact]
    public void BuildAddMembersCall_MapsEachIdWithSharedType()
    {
        var (apiPath, request) = GroupCommandFactory.BuildAddMembersCall(
            "G1", ["a", "b", "c"], "title_player_account", "admins");

        Assert.Equal("/Group/AddMembers", apiPath);
        Assert.Equal("admins", request.RoleId);
        Assert.NotNull(request.Members);
        Assert.Equal(new[] { "a", "b", "c" }, request.Members!.Select(m => m.Id));
        Assert.All(request.Members!, m => Assert.Equal("title_player_account", m.Type));
    }

    [Fact]
    public void BuildChangeMemberRoleCall_MapsOriginAndDestination()
    {
        var (apiPath, request) = GroupCommandFactory.BuildChangeMemberRoleCall(
            "G1", ["a", "b"], "character", "members", "admins");

        Assert.Equal("/Group/ChangeMemberRole", apiPath);
        Assert.Equal("members", request.OriginRoleId);
        Assert.Equal("admins", request.DestinationRoleId);
        Assert.Equal(2, request.Members!.Count);
    }

    [Fact]
    public void BuildDeleteGroupCall_UsesDeletePath()
    {
        var (apiPath, request) = GroupCommandFactory.BuildDeleteGroupCall("G1");

        Assert.Equal("/Group/DeleteGroup", apiPath);
        Assert.Equal("G1", request.Group!.Id);
    }

    [Fact]
    public void BuildIsMemberCall_MapsGroupEntityAndRole()
    {
        var (apiPath, request) = GroupCommandFactory.BuildIsMemberCall("G1", "P1", "title_player_account", "admins");

        Assert.Equal("/Group/IsMember", apiPath);
        Assert.Equal("G1", request.Group!.Id);
        Assert.Equal("P1", request.Entity!.Id);
        Assert.Equal("admins", request.RoleId);
    }

    [Fact]
    public void BuildInviteToGroupCall_MapsAutoAccept()
    {
        var (apiPath, request) = GroupCommandFactory.BuildInviteToGroupCall("G1", "P1", "title_player_account", null, false);

        Assert.Equal("/Group/InviteToGroup", apiPath);
        Assert.False(request.AutoAcceptOutstandingApplication);
    }

    [Fact]
    public void BuildListMembershipCall_OmitsEntityWhenNotProvided()
    {
        var (apiPath, request) = GroupCommandFactory.BuildListMembershipCall(null, null);

        Assert.Equal("/Group/ListMembership", apiPath);
        Assert.Null(request.Entity);
    }

    #endregion

    #region Member ID input tests

    private const string MemberAdd = "add";
    private const string MemberRemove = "remove";
    private const string MemberChangeRole = "change-role";

    private static string[] MemberCommand(string verb, params string[] memberArgs)
    {
        string[] prefix = ["--disable-telemetry", "playfab", "group", "member", verb, "--group", "0123456789ABCDEF"];
        string[] suffix = verb == MemberChangeRole
            ? ["--member-type", "title_player_account", "--origin-role-id", "members", "--destination-role-id", "officers"]
            : ["--member-type", "title_player_account"];
        return [.. prefix, .. memberArgs, .. suffix];
    }

    [Theory]
    [InlineData(MemberAdd, "/Group/AddMembers")]
    [InlineData(MemberRemove, "/Group/RemoveMembers")]
    [InlineData(MemberChangeRole, "/Group/ChangeMemberRole")]
    public async Task MemberCommand_RepeatedMemberId_SendsEachIdOnceWithSharedType(string verb, string apiPath)
    {
        var result = await PlayFabCommandRunner.InvokeAsync(MemberCommand(
            verb, "--member-id", "TITLEPLAYER123", "--member-id", " TITLEPLAYER456 ", "--member-id", "TITLEPLAYER123"));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(apiPath, result.Handler.LastRequestUri);
        AssertMembers(result.Handler, "TITLEPLAYER123", "TITLEPLAYER456");
    }

    private static void AssertMembers(MockHttpMessageHandler handler, params string[] expectedIds)
    {
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("0123456789ABCDEF", doc.RootElement.GetProperty("Group").GetProperty("Id").GetString());
        var members = doc.RootElement.GetProperty("Members").EnumerateArray().ToList();
        Assert.Equal(expectedIds, members.Select(m => m.GetProperty("Id").GetString()));
        Assert.All(members, m => Assert.Equal("title_player_account", m.GetProperty("Type").GetString()));
    }

    #endregion

    #region Integration tests with PlayFabApiClient

    private static readonly JsonSerializerOptions IgnoreNulls = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public async Task ListGroupMembers_Read_SendsGroupAndCorrectPath()
    {
        var handler = new MockHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":200,"status":"OK","data":{"Members":[]}}""") });
        using var client = PlayFabTestClient.Create(handler);

        var (apiPath, request) = GroupCommandFactory.BuildListGroupMembersCall("G1");
        await client.CallApiAsync(apiPath, JsonSerializer.Serialize(request, IgnoreNulls), CancellationToken.None);

        Assert.Contains("/Group/ListGroupMembers", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("G1", doc.RootElement.GetProperty("Group").GetProperty("Id").GetString());
    }

    [Fact]
    public async Task CreateGroup_Write_SendsGroupNameAndOmitsCustomTags()
    {
        var handler = new MockHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":200,"status":"OK","data":{"GroupName":"Guild"}}""") });
        using var client = PlayFabTestClient.Create(handler);

        var (apiPath, request) = GroupCommandFactory.BuildCreateGroupCall("Guild", null, null);
        await client.CallApiAsync(apiPath, JsonSerializer.Serialize(request, IgnoreNulls), CancellationToken.None);

        Assert.Contains("/Group/CreateGroup", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("Guild", doc.RootElement.GetProperty("GroupName").GetString());
        Assert.False(doc.RootElement.TryGetProperty("CustomTags", out _));
        Assert.False(doc.RootElement.TryGetProperty("Entity", out _));
    }

    [Fact]
    public async Task AddMembers_Write_SendsMembersArrayWithSharedType()
    {
        var handler = new MockHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":200,"status":"OK","data":{}}""") });
        using var client = PlayFabTestClient.Create(handler);

        var (apiPath, request) = GroupCommandFactory.BuildAddMembersCall("G1", ["a", "b"], "title_player_account", null);
        await client.CallApiAsync(apiPath, JsonSerializer.Serialize(request, IgnoreNulls), CancellationToken.None);

        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        var members = doc.RootElement.GetProperty("Members").EnumerateArray().ToList();
        Assert.Equal(2, members.Count);
        Assert.Equal("a", members[0].GetProperty("Id").GetString());
        Assert.All(members, m => Assert.Equal("title_player_account", m.GetProperty("Type").GetString()));
        Assert.False(doc.RootElement.TryGetProperty("RoleId", out _));
    }

    [Fact]
    public async Task DeleteGroup_WithoutConfirmation_IsBlockedByDestructiveGuard()
    {
        var handler = new MockHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":200,"status":"OK","data":{}}""") });
        using var client = PlayFabTestClient.Create(handler);

        var (apiPath, request) = GroupCommandFactory.BuildDeleteGroupCall("G1");

        await Assert.ThrowsAsync<DestructiveOperationNotConfirmedException>(
            () => client.CallApiAsync(apiPath, JsonSerializer.Serialize(request, IgnoreNulls), CancellationToken.None));
        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task DeleteGroup_WithConfirmation_SendsDeleteRequest()
    {
        var handler = new MockHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":200,"status":"OK","data":{}}""") });
        using var client = PlayFabTestClient.Create(handler);

        var (apiPath, request) = GroupCommandFactory.BuildDeleteGroupCall("G1");
        await client.CallApiAsync(apiPath, JsonSerializer.Serialize(request, IgnoreNulls), CancellationToken.None, confirmedDestructive: true);

        Assert.Contains("/Group/DeleteGroup", handler.LastRequestUri);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("G1", doc.RootElement.GetProperty("Group").GetProperty("Id").GetString());
    }

    #endregion

    #region Terminal views

    private static readonly TerminalCapabilities Terminal = new(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100);

    [Fact]
    public async Task Get_ShowsTheGroupsFieldsWithItsRoleIds()
    {
        var (exitCode, stdout, _) = await RenderAsync(
            """{"GroupName":"Nod Arena clan","Group":{"Id":"0123456789ABCDEF","Type":"group"},"AdminRoleId":"admins","MemberRoleId":"members","Roles":{"admins":"Administrators","members":"Members"},"Created":"2026-12-01T17:30:00Z","ProfileVersion":3}""",
            "group", "get", "--group", "0123456789ABCDEF");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines(
                "Name              Nod Arena clan",
                "Group ID          0123456789ABCDEF",
                "Roles             admins · members",
                "Admin role        admins",
                "Member role       members",
                "Created           Dec 1, 2026 17:30 UTC",
                "Profile version   3"),
            stdout);
    }

    [Fact]
    public async Task MemberAdd_NamesTheMembersFromItsOptions()
    {
        var (exitCode, stdout, _) = await RenderAsync(
            "{}",
            "group", "member", "add", "--group", "0123456789ABCDEF", "--member-id", "TITLEPLAYER123", "--member-id", "TITLEPLAYER456", "--member-type", "title_player_account");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines(
                "● Added       2 members",
                "  Group       0123456789ABCDEF",
                "  Role        Member role",
                "  Members     TITLEPLAYER123 · TITLEPLAYER456"),
            stdout);
    }

    [Fact]
    public async Task Update_ThatChangesNothing_SaysWhy()
    {
        var (exitCode, stdout, _) = await RenderAsync(
            """{"SetResult":"None","OperationReason":"The profile version is 4, not 3.","ProfileVersion":4}""",
            "group", "update", "--group", "0123456789ABCDEF", "--group-name", "Nod Arena clan", "--expected-profile-version", "3");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines(
                "! Skipped     0123456789ABCDEF            The profile version is 4, not 3.",
                "  Name        Nod Arena clan",
                "  Profile version  4"),
            stdout);
    }

    [Fact]
    public async Task InviteList_ShowsEachInvitationWithItsExpiryInUtc()
    {
        var (exitCode, stdout, _) = await RenderAsync(
            """{"Invitations":[{"InvitedEntity":{"Key":{"Id":"TITLEPLAYER123","Type":"title_player_account"}},"RoleId":"members","Expires":"2026-12-08T17:30:00Z"}]}""",
            "group", "invite", "list", "--group", "0123456789ABCDEF");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines(
                "ENTITY          TYPE                  ROLE     EXPIRES",
                "TITLEPLAYER123  title_player_account  members  Dec 8, 2026 17:30 UTC",
                string.Empty,
                "1 invitation"),
            stdout);
    }

    [Fact]
    public async Task MembershipList_ShowsTheEntitysRolesInEachGroup()
    {
        var (exitCode, stdout, _) = await RenderAsync(
            """{"Groups":[{"GroupName":"Nod Arena clan","Group":{"Id":"0123456789ABCDEF","Type":"group"},"Roles":[{"RoleId":"admins","RoleName":"Administrators"},{"RoleId":"members","RoleName":"Members"}]}]}""",
            "group", "membership", "list");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines(
                "NAME            ROLES             GROUP ID",
                "Nod Arena clan  admins · members  0123456789ABCDEF",
                string.Empty,
                "1 group"),
            stdout);
    }

    [Fact]
    public async Task JsonOutput_WritesTheResponse()
    {
        var (exitCode, stdout, _) = await RenderAsync(
            """{"IsMember":true}""",
            "group", "member", "is-member", "--group", "0123456789ABCDEF", "--entity-id", "TITLEPLAYER123", "--entity-type", "title_player_account", "--output", "json-compact", "--data-only");

        Assert.Equal(0, exitCode);
        Assert.Equal("""{"IsMember":true}""" + Environment.NewLine, stdout);
    }

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));

    private static Task<(int ExitCode, string Stdout, string Stderr)> RenderAsync(string data, params string[] args) =>
        RenderAsync(
            new MockHttpMessageHandler(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"code":200,"status":"OK","data":{{data}}}""") }),
            args);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RenderAsync(HttpMessageHandler handler, params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Program.ApiClientFactory = _ => PlayFabTestClient.Create(handler);
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            using var _ = TerminalStream.Simulate(Terminal);
            var parseResult = Program.BuildRootCommand().Parse(
                ["--disable-telemetry", "playfab", .. args, "--playfab-title-id", "ABC123"],
                Program.NoResponseFileConfig);
            Assert.Empty(parseResult.Errors);
            var exitCode = await parseResult.InvokeAsync();
            return (exitCode, stdout.ToString(), TestEnvironment.WithoutEndpointWarnings(stderr.ToString()));
        }
        finally
        {
            Program.ApiClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    #endregion

    #region Finding a group by name or ID

    // Any refusal of the lookup is reported as the service sent it; the error code doesn't matter.
    private const string Refused =
        """{"code":400,"status":"BadRequest","error":"InvalidParams","errorCode":1000,"errorMessage":"Invalid input parameters"}""";

    private const string FoundByName =
        """{"code":200,"status":"OK","data":{"Group":{"Id":"GROUP123","Type":"group"},"GroupName":"Nod Arena clan"}}""";

    private const string FoundById =
        """{"code":200,"status":"OK","data":{"Group":{"Id":"0123456789ABCDEF","Type":"group"},"GroupName":"Nod Arena clan"}}""";

    private const string Ok = """{"code":200,"status":"OK","data":{}}""";

    private const string GroupIdValue = "0123456789ABCDEF";

    [Fact]
    public async Task Group_ThatIsAnId_IsSentWithoutALookupOrARow()
    {
        var handler = Answering(Ok);

        var (exitCode, _, stderr) = await RenderAsync(
            handler, "group", "member", "list", "--group", GroupIdValue, "--output", "json-compact");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(["/Group/ListGroupMembers"], Paths(handler));
        Assert.Equal(GroupIdValue, GroupId(handler.Requests[0].Text));
    }

    [Fact]
    public async Task Group_ThatIsAName_IsNamedOnStderr_AndItsIdIsSent()
    {
        var handler = Answering(FoundByName);

        var (exitCode, _, stderr) = await RenderAsync(
            handler, "group", "member", "list", "--group", "Nod Arena clan", "--output", "json-compact");

        Assert.Equal(0, exitCode);
        Assert.Matches(@"^✓ Group +Nod Arena clan +GROUP123\r?\n$", stderr);
        Assert.Equal(["/Group/GetGroup", "/Group/ListGroupMembers"], Paths(handler));
        using (var lookup = JsonDocument.Parse(handler.Requests[0].Text))
        {
            Assert.Equal("Nod Arena clan", lookup.RootElement.GetProperty("GroupName").GetString());
        }

        Assert.Equal("GROUP123", GroupId(handler.Requests[1].Text));
    }

    [Fact]
    public async Task Group_ThatMatchesNothing_WritesTheServiceJsonError_WithoutSendingTheCommand()
    {
        var handler = Answering(Refused, HttpStatusCode.BadRequest);

        var (exitCode, _, stderr) = await RenderAsync(
            handler, "group", "member", "list", "--group", "Nod Rally clan", "--output", "json-compact");

        Assert.Equal(1, exitCode);
        using var error = JsonDocument.Parse(stderr);
        Assert.Equal("InvalidParams", error.RootElement.GetProperty("error").GetString());
        Assert.Equal(1000, error.RootElement.GetProperty("errorCode").GetInt32());
        Assert.Equal("--group Nod Rally clan", error.RootElement.GetProperty("lookup").GetString());
        Assert.Equal(["/Group/GetGroup"], Paths(handler));
    }

    [Theory]
    [InlineData("Nod Arena clan", FoundByName, "GROUP123")]
    [InlineData(GroupIdValue, FoundById, GroupIdValue)]
    public async Task Delete_ConfirmsWithTheNameAndId_ThenDeletesThatId(string group, string lookup, string groupId)
    {
        var handler = Answering(lookup);

        var (exitCode, _, stderr) = await RenderAsync(
            handler, "group", "delete", "--group", group, "--confirm", "--output", "json-compact");

        Assert.Equal(0, exitCode);
        Assert.Matches(
            $@"^✓ Title +ABC123\r?\n✓ Group +Nod Arena clan\r?\n✓ Group ID +{groupId}\r?\n! Destructive +/Group/DeleteGroup +Can't be undone\r?\n✓ Confirm +DeleteGroup on ABC123\? +--confirm\r?\n$",
            stderr);
        Assert.Equal(["/Group/GetGroup", "/Group/DeleteGroup"], Paths(handler));
        Assert.Equal(groupId, GroupId(handler.Requests[^1].Text));
    }

    private static string? GroupId(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("Group").GetProperty("Id").GetString();
    }

    /// <summary>Answers the lookup with <paramref name="lookup"/>, and every other request with success.</summary>
    private static RoutingHttpHandler Answering(string lookup, HttpStatusCode status = HttpStatusCode.OK) =>
        new(request => request.Path == "/Group/GetGroup" ? RoutingHttpHandler.Json(lookup, status) : RoutingHttpHandler.Json(Ok));

    private static string[] Paths(RoutingHttpHandler handler) => [.. handler.Requests.Select(request => request.Path)];

    #endregion
}
