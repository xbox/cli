// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.PlayFab.Generated.Multiplayer;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>How <c>xbox playfab mps</c> shows its results in the terminal format.</summary>
internal static class MpsTerminalViews
{
    /// <summary>The detail beside a masked credential, saying how to see it.</summary>
    private const string RedactedDetail = "Shown with --output json";

    // Rolling over again to see the password would replace it a second time.
    private const string RolloverPasswordDetail = "Shown by credentials get --output json";

    /// <summary>A command's terminal view, and the OUTPUT section of its Help.</summary>
    /// <param name="View">The view the terminal format renders.</param>
    /// <param name="Help">What the terminal format shows, and what <c>--output json</c> writes.</param>
    internal sealed record MpsOutput(TerminalView View, string Help);

    /// <summary>
    /// The views of the commands that call one MPS operation each, keyed by API path, as the
    /// table views are.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, MpsOutput> ByApiPath = new Dictionary<string, MpsOutput>(StringComparer.Ordinal)
    {
        // title
        ["/MultiplayerServer/EnableMultiplayerServersForTitle"] = new(
            TerminalView.Outcome(
                _ => StatusRow.Done("Enabled", Subject("Multiplayer servers")),
                context => [StatusRow.Field("Status", TerminalValues.Text(context.Payload, nameof(EnableMultiplayerServersForTitleResponse.Status)))]),
            "Says that multiplayer servers were enabled, and the title's status, such as Initializing."),
        ["/MultiplayerServer/GetTitleEnabledForMultiplayerServersStatus"] = new(
            TerminalView.Record(new TerminalField("Status", nameof(GetTitleEnabledForMultiplayerServersStatusResponse.Status), Subject: true)),
            "Whether multiplayer servers are enabled for the title: Enabled, Initializing, or Disabled."),

        // build
        ["/MultiplayerServer/GetBuild"] = new(
            TerminalView.Rows(context => BuildFields(context.Payload, name: true)),
            "The build's name, ID, status, platform, VM size, regions, and when it was created."),
        ["/MultiplayerServer/ListBuildSummariesV2"] = new(
            TerminalView.Collection(
                nameof(ListBuildSummariesResponse.BuildSummaries),
                "build",
                TerminalColumn.Of("NAME", nameof(BuildSummary.BuildName), 32),
                TerminalColumn.Of("BUILD ID", nameof(BuildSummary.BuildId), 36),
                new TerminalColumn("REGIONS", build => Regions(build, nameof(BuildSummary.RegionConfigurations)), 30),
                new TerminalColumn("CREATED", build => TerminalValues.Time(build, nameof(BuildSummary.CreationTime)), 24)),
            "A row per build, with its name, ID, regions, and when it was created. " +
            "--output json also includes SkipToken."),
        ["/MultiplayerServer/UpdateBuildName"] = new(
            Changed("Renamed", "Build"),
            "Says that the build was renamed. --output json writes the response, an empty object."),
        ["/MultiplayerServer/DeleteBuild"] = new(
            Changed("Deleted", "Build"),
            "Says that the build was deleted. --output json writes the response, an empty object."),

        // build alias
        ["/MultiplayerServer/GetBuildAlias"] = new(
            TerminalView.Rows(context => AliasFields(context.Payload, name: true)),
            "The alias's name and ID, and a row per build it selects, with the build's weight."),
        ["/MultiplayerServer/ListBuildAliases"] = new(
            TerminalView.Collection(
                nameof(ListBuildAliasesResponse.BuildAliases),
                "build alias",
                "build aliases",
                TerminalColumn.Of("NAME", nameof(BuildAliasDetailsResponse.AliasName), 32),
                TerminalColumn.Of("ALIAS ID", nameof(BuildAliasDetailsResponse.AliasId), 36),
                new TerminalColumn("BUILDS", alias => TerminalValues.Count(AliasBuilds(alias).Count(), "build"), 10)),
            "A row per build alias, with its name, ID, and how many builds it selects. " +
            "--output json also includes SkipToken."),
        ["/MultiplayerServer/CreateBuildAlias"] = new(
            AliasChanged("Created"),
            "The created alias's name and ID, and a row per build it selects."),
        ["/MultiplayerServer/UpdateBuildAlias"] = new(
            AliasChanged("Updated"),
            "The updated alias's name and ID, and a row per build it selects."),
        ["/MultiplayerServer/DeleteBuildAlias"] = new(
            Changed("Deleted", "Build alias"),
            "Says that the build alias was deleted. --output json writes the response, an empty object."),

        // build region
        ["/MultiplayerServer/UpdateBuildRegion"] = new(
            Changed("Updated", "Build region"),
            "Says that the build's region was updated. --output json writes the response, an empty object."),
        ["/MultiplayerServer/UpdateBuildRegions"] = new(
            Changed("Updated", "Build regions"),
            "Says that the build's regions were updated. --output json writes the response, an empty object."),
        ["/MultiplayerServer/DeleteBuildRegion"] = new(
            Changed("Removed", "Build region"),
            "Says that the region was removed from the build. --output json writes the response, an empty object."),

        // server
        ["/MultiplayerServer/GetMultiplayerServerDetails"] = new(
            TerminalView.Rows(context => ServerFields(context.Payload, id: true)),
            "The server's ID, state, region, session ID, address, ports, connected players, build ID, and VM ID."),
        ["/MultiplayerServer/ListMultiplayerServers"] = new(
            TerminalView.Collection(
                nameof(ListMultiplayerServersResponse.MultiplayerServerSummaries),
                "server",
                TerminalColumn.Of("SERVER ID", nameof(MultiplayerServerSummary.ServerId), 36),
                TerminalColumn.Of("STATE", nameof(MultiplayerServerSummary.State), 14),
                TerminalColumn.Of("REGION", nameof(MultiplayerServerSummary.Region), 20),
                new TerminalColumn("PLAYERS", server => Players(server, nameof(MultiplayerServerSummary.ConnectedPlayers)), 12),
                TerminalColumn.Of("SESSION ID", nameof(MultiplayerServerSummary.SessionId), 36)),
            "A row per server, with its ID, state, region, connected players, and session ID. " +
            "--output json also includes SkipToken."),
        ["/MultiplayerServer/ListArchivedMultiplayerServers"] = new(
            TerminalView.Collection(
                nameof(ListMultiplayerServersResponse.MultiplayerServerSummaries),
                "archived server",
                TerminalColumn.Of("SERVER ID", nameof(MultiplayerServerSummary.ServerId), 36),
                TerminalColumn.Of("STATE", nameof(MultiplayerServerSummary.State), 14),
                TerminalColumn.Of("REGION", nameof(MultiplayerServerSummary.Region), 20),
                new TerminalColumn("LAST CHANGE", server => TerminalValues.Time(server, nameof(MultiplayerServerSummary.LastStateTransitionTime)), 24)),
            "A row per archived server, with its ID, state, region, and when its state last changed. " +
            "--output json also includes SkipToken."),
        ["/MultiplayerServer/RequestMultiplayerServer"] = new(
            TerminalView.Outcome(
                context => StatusRow.Done(
                    "Requested",
                    TerminalValues.Text(context.Payload, nameof(RequestMultiplayerServerResponse.ServerId)).In(StyleNames.GridValueSubject),
                    Line.Join(
                    [
                        TerminalValues.Text(context.Payload, nameof(RequestMultiplayerServerResponse.State)),
                        TerminalValues.Text(context.Payload, nameof(RequestMultiplayerServerResponse.Region)),
                    ])),
                context => ServerFields(context.Payload, id: false)),
            "The server's ID, state, and region, then its session ID, address, ports, connected players, build ID, " +
            "and VM ID."),
        ["/MultiplayerServer/ShutdownMultiplayerServer"] = new(
            Changed("Shut down", "Server"),
            "Says that the server was shut down. --output json writes the response, an empty object."),
        ["/MultiplayerServer/GetMultiplayerServerLogs"] = new(
            LogUrl(),
            "That the logs have a download URL, which shows as ********. --output json writes the URL."),
        ["/MultiplayerServer/GetMultiplayerSessionLogsBySessionId"] = new(
            LogUrl(),
            "That the logs have a download URL, which shows as ********. --output json writes the URL."),

        // asset
        ["/MultiplayerServer/ListAssetSummaries"] = new(
            TableList("/MultiplayerServer/ListAssetSummaries", "asset"),
            "A row per asset, with its file name. --output json also includes SkipToken."),
        ["/MultiplayerServer/DeleteAsset"] = new(
            Changed("Deleted", "Asset"),
            "Says that the asset was deleted. --output json writes the response, an empty object."),
        ["/MultiplayerServer/GetAssetUploadUrl"] = new(
            AssetUrl("Upload URL", nameof(GetAssetUploadUrlResponse.FileName)),
            "The asset's file name. The upload URL shows as ********; --output json writes it."),
        ["/MultiplayerServer/GetAssetDownloadUrl"] = new(
            AssetUrl("Download URL", nameof(GetAssetDownloadUrlResponse.FileName)),
            "The asset's file name. The download URL shows as ********; --output json writes it."),

        // certificate
        ["/MultiplayerServer/ListCertificateSummaries"] = new(
            TableList("/MultiplayerServer/ListCertificateSummaries", "certificate"),
            "A row per certificate, with its name and thumbprint. " +
            "--output json also includes SkipToken."),
        ["/MultiplayerServer/UploadCertificate"] = new(
            Changed("Uploaded", "Certificate"),
            "Says that the certificate was uploaded. --output json writes the response, an empty object."),
        ["/MultiplayerServer/DeleteCertificate"] = new(
            Changed("Deleted", "Certificate"),
            "Says that the certificate was deleted. --output json writes the response, an empty object."),

        // secret
        ["/MultiplayerServer/ListSecretSummaries"] = new(
            TerminalView.Collection(
                nameof(ListSecretSummariesResponse.SecretSummaries),
                "secret",
                TerminalColumn.Of("NAME", nameof(SecretSummary.Name), 40),
                TerminalColumn.Of("VERSION", nameof(SecretSummary.Version), 12),
                new TerminalColumn("EXPIRES", secret => TerminalValues.Time(secret, nameof(SecretSummary.ExpirationDate)), 24)),
            "A row per secret, with its name, version, and when it expires. " +
            "--output json also includes SkipToken."),
        ["/MultiplayerServer/UploadSecret"] = new(
            Changed("Uploaded", "Secret"),
            "Says that the secret was uploaded. --output json writes the response, an empty object."),
        ["/MultiplayerServer/DeleteSecret"] = new(
            Changed("Deleted", "Secret"),
            "Says that the secret was deleted. --output json writes the response, an empty object."),

        // container-image
        ["/MultiplayerServer/ListContainerImages"] = new(
            TableList("/MultiplayerServer/ListContainerImages", "image"),
            "A row per container image. --output json also includes SkipToken."),
        ["/MultiplayerServer/ListContainerImageTags"] = new(
            TableList("/MultiplayerServer/ListContainerImageTags", "tag"),
            "A row per tag of the image. --output json also includes SkipToken."),
        ["/MultiplayerServer/UntagContainerImage"] = new(
            Changed("Untagged", "Container image"),
            "Says that the tag was removed from the image. --output json writes the response, an empty object."),
        ["/MultiplayerServer/DeleteContainerImageRepository"] = new(
            Changed("Deleted", "Container image repository"),
            "Says that the repository was deleted. --output json writes the response, an empty object."),

        // container-registry
        ["/MultiplayerServer/GetContainerRegistryCredentials"] = new(
            TerminalView.Rows(context => RegistryFields(context.Payload, dnsName: true)),
            "The registry's DNS name and username. The password shows as ********; --output json writes it."),
        ["/MultiplayerServer/RolloverContainerRegistryCredentials"] = new(
            TerminalView.Outcome(
                context => StatusRow.Done(
                    "Rolled over",
                    TerminalValues.Text(context.Payload, nameof(RolloverContainerRegistryCredentialsResponse.DnsName)).In(StyleNames.GridValueSubject)),
                context => RegistryFields(context.Payload, dnsName: false, RolloverPasswordDetail)),
            "The registry's DNS name and its new username. The new password shows as ********; " +
            "'xbox playfab mps container-registry credentials get --output json' writes it, without rolling over again."),

        // quota
        ["/MultiplayerServer/GetTitleMultiplayerServersQuotas"] = new(
            TerminalView.Rows(context => CoreQuotas(context.Payload)),
            "A row per region and VM family, with how many of its cores are available."),
        ["/MultiplayerServer/GetTitleMultiplayerServersQuotaChange"] = new(
            TerminalView.RecordAt(
                nameof(GetTitleMultiplayerServersQuotaChangeResponse.Change),
                new TerminalField("Request ID", nameof(QuotaChange.RequestId), Subject: true),
                new TerminalField("Description", nameof(QuotaChange.ChangeDescription)),
                new TerminalField("Status", string.Empty, ReviewStatus),
                new TerminalField("Changes", nameof(QuotaChange.Changes), CoreLimitChanges),
                new TerminalField("Notes", nameof(QuotaChange.Notes)),
                new TerminalField("Review", nameof(QuotaChange.ReviewComments))),
            "The request's ID, description, review status, the core limits it asks for, and any notes and review " +
            "comments."),
        ["/MultiplayerServer/ListTitleMultiplayerServersQuotaChanges"] = new(
            TerminalView.Collection(
                nameof(ListTitleMultiplayerServersQuotaChangesResponse.Changes),
                "quota change",
                TerminalColumn.Of("REQUEST ID", nameof(QuotaChange.RequestId), 36),
                TerminalColumn.Of("DESCRIPTION", nameof(QuotaChange.ChangeDescription), 40),
                new TerminalColumn("STATUS", ReviewStatus, 14)),
            "A row per quota change request, with its ID, description, and review status."),
        ["/MultiplayerServer/CreateTitleMultiplayerServersQuotaChange"] = new(
            TerminalView.Outcome(
                context => StatusRow.Done(
                    "Requested",
                    TerminalValues.Text(context.Payload, nameof(CreateTitleMultiplayerServersQuotaChangeResponse.RequestId)).In(StyleNames.GridValueSubject),
                    Bool(context.Payload, nameof(CreateTitleMultiplayerServersQuotaChangeResponse.WasApproved)) ? "Approved" : "Pending review")),
            "The request's ID, and whether it was approved or is pending review."),

        // quality of service
        ["/MultiplayerServer/ListQosServersForTitle"] = new(
            TableList("/MultiplayerServer/ListQosServersForTitle", "QoS server"),
            "A row per QoS server, with its region and URL."),
        ["/MultiplayerServer/ListPartyQosServers"] = new(
            TableList("/MultiplayerServer/ListPartyQosServers", "QoS server"),
            "A row per QoS server, with its region and URL."),

        // virtual-machine
        ["/MultiplayerServer/ListVirtualMachineSummaries"] = new(
            TableList("/MultiplayerServer/ListVirtualMachineSummaries", "virtual machine"),
            "A row per VM, with its ID, state, and health. --output json also includes SkipToken."),

        // remote-user / remote-login
        ["/MultiplayerServer/CreateRemoteUser"] = new(
            TerminalView.Outcome(
                context => StatusRow.Done(
                    "Created",
                    TerminalValues.Text(context.Payload, nameof(CreateRemoteUserResponse.Username)).In(StyleNames.GridValueSubject)),
                context =>
                [
                    // The service returns the password only here, so it's shown rather than masked.
                    StatusRow.Field("Password", TerminalValues.Text(context.Payload, nameof(CreateRemoteUserResponse.Password)), "Shown only now"),
                    StatusRow.Field("Expires", TerminalValues.Time(context.Payload, nameof(CreateRemoteUserResponse.ExpirationTime))),
                ]),
            "The remote user's name, its password, and when it expires. The service returns the password only " +
            "once, so save it now."),
        ["/MultiplayerServer/DeleteRemoteUser"] = new(
            Changed("Deleted", "Remote user"),
            "Says that the remote user was deleted. --output json writes the response, an empty object."),
        ["/MultiplayerServer/GetRemoteLoginEndpoint"] = new(
            TerminalView.Record(
                new TerminalField("Address", nameof(GetRemoteLoginEndpointResponse.IPV4Address), Subject: true),
                new TerminalField("Port", nameof(GetRemoteLoginEndpointResponse.Port))),
            "The VM's IPv4 address and remote sign-in port."),

        // party
        ["/Party/RequestPartyService"] = new(
            TerminalView.Outcome(
                context => StatusRow.Done(
                    "Requested",
                    TerminalValues.Text(context.Payload, nameof(RequestPartyServiceResponse.PartyId)).In(StyleNames.GridValueSubject)),
                context => [StatusRow.Field("Invitation ID", TerminalValues.Text(context.Payload, nameof(RequestPartyServiceResponse.InvitationId)))]),
            "The party's ID and invitation ID. --output json also includes the party's serialized network descriptor."),
    };

    /// <summary>
    /// <c>mps build create</c>, whose three operations each return the created build. Their
    /// responses name the fields alike, so the managed container's model stands for all three.
    /// </summary>
    internal static MpsOutput BuildCreated { get; } = new(
        TerminalView.Outcome(
            context => StatusRow.Done(
                "Created",
                TerminalValues.Text(context.Payload, nameof(CreateBuildWithManagedContainerResponse.BuildName)).In(StyleNames.GridValueSubject)),
            context => BuildFields(context.Payload, name: false)),
        "The created build's name, ID, platform, VM size, regions, and when it was created.");

    /// <summary>
    /// <c>mps asset upload</c>, whose result the CLI writes itself: a JSON object with
    /// <c>AssetName</c> and <c>Status</c>.
    /// </summary>
    internal static MpsOutput AssetUploaded { get; } = new(
        TerminalView.Outcome(context => StatusRow.Done("Uploaded", TerminalValues.Text(context.Payload, "AssetName").In(StyleNames.GridValueSubject))),
        "The asset's name once it's uploaded. --output json writes a JSON object with AssetName and Status.");

    /// <summary>A change whose response is empty, named by what it changed, as in <c>✓ Deleted   Build</c>.</summary>
    private static TerminalView Changed(string verb, string what) =>
        TerminalView.Outcome(_ => StatusRow.Done(verb, Subject(what)));

    private static TerminalView AliasChanged(string verb) => TerminalView.Outcome(
        context => StatusRow.Done(
            verb,
            TerminalValues.Text(context.Payload, nameof(BuildAliasDetailsResponse.AliasName)).In(StyleNames.GridValueSubject)),
        context => AliasFields(context.Payload, name: false));

    private static TerminalView AssetUrl(string label, string fileName) => TerminalView.Rows(context =>
    [
        StatusRow.Field("File name", TerminalValues.Text(context.Payload, fileName).In(StyleNames.GridValueSubject)),
        StatusRow.Field(label, TableColumn.RedactedCell, RedactedDetail),
    ]);

    private static TerminalView LogUrl() => TerminalView.Rows(_ =>
        [StatusRow.Field("Log URL", TableColumn.RedactedCell, RedactedDetail)]);

    // A list with the columns of the operation's table view, for a list that shows what its table does.
    private static TerminalView TableList(string apiPath, string noun) =>
        TerminalView.List(MpsCommandFactory.TableViews[apiPath], noun);

    /// <summary>
    /// A build's fields: its name and status when <paramref name="name"/> is set, as for
    /// <c>build get</c>, then its ID, platform, VM size, regions, and creation time.
    /// </summary>
    private static IEnumerable<StatusRow> BuildFields(JsonElement build, bool name)
    {
        if (name)
        {
            yield return StatusRow.Field("Name", TerminalValues.Text(build, nameof(GetBuildResponse.BuildName)).In(StyleNames.GridValueSubject));
        }

        yield return StatusRow.Field("Build ID", TerminalValues.Text(build, nameof(GetBuildResponse.BuildId)));
        if (name)
        {
            yield return StatusRow.Field("Status", TerminalValues.Text(build, nameof(GetBuildResponse.BuildStatus)));
        }

        yield return StatusRow.Field("Platform", Line.Join(
        [
            Optional(build, nameof(GetBuildResponse.OsPlatform)),
            Optional(build, nameof(GetBuildResponse.ContainerFlavor)),
        ]) is { IsEmpty: false } platform ? platform : TerminalValues.Missing);
        yield return StatusRow.Field(
            "VM size",
            TerminalValues.Text(build, nameof(GetBuildResponse.VmSize)),
            TerminalValues.Read(build, nameof(GetBuildResponse.MultiplayerServerCountPerVm)) is { ValueKind: JsonValueKind.Number } count
                && count.TryGetInt32(out var servers)
                ? TerminalValues.Count(servers, "server per VM", "servers per VM")
                : null);
        yield return StatusRow.Field("Regions", Regions(build, nameof(GetBuildResponse.RegionConfigurations)));
        yield return StatusRow.Field("Created", TerminalValues.Time(build, nameof(GetBuildResponse.CreationTime)));
    }

    /// <summary>An alias's name, when <paramref name="name"/> is set, its ID, and a row per build it selects.</summary>
    private static IEnumerable<StatusRow> AliasFields(JsonElement alias, bool name)
    {
        if (name)
        {
            yield return StatusRow.Field("Name", TerminalValues.Text(alias, nameof(BuildAliasDetailsResponse.AliasName)).In(StyleNames.GridValueSubject));
        }

        yield return StatusRow.Field("Alias ID", TerminalValues.Text(alias, nameof(BuildAliasDetailsResponse.AliasId)));
        var builds = AliasBuilds(alias).ToList();
        if (builds.Count == 0)
        {
            yield return StatusRow.Field("Builds", TerminalValues.Missing);
        }

        foreach (var (build, index) in builds.Select((build, index) => (build, index)))
        {
            yield return StatusRow.Field(
                index == 0 ? "Builds" : string.Empty,
                build.Name,
                Line.Plain("weight ").Then(TerminalValues.Text(build.Value)));
        }
    }

    /// <summary>The builds an alias selects, with their weights, from every selection criterion.</summary>
    private static IEnumerable<JsonProperty> AliasBuilds(JsonElement alias) =>
        TerminalValues.Read(alias, nameof(BuildAliasDetailsResponse.BuildSelectionCriteria)) is { ValueKind: JsonValueKind.Array } criteria
            ? criteria.EnumerateArray()
                .Select(criterion => TerminalValues.Read(criterion, nameof(BuildSelectionCriterion.BuildWeightDistribution)))
                .Where(weights => weights is { ValueKind: JsonValueKind.Object })
                .SelectMany(weights => weights!.Value.EnumerateObject())
            : [];

    /// <summary>A server's fields: its ID when <paramref name="id"/> is set, and its state and region, then the rest.</summary>
    private static IEnumerable<StatusRow> ServerFields(JsonElement server, bool id)
    {
        if (id)
        {
            yield return StatusRow.Field("Server ID", TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.ServerId)).In(StyleNames.GridValueSubject));
            yield return StatusRow.Field(
                "State",
                TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.State)),
                Optional(server, nameof(GetMultiplayerServerDetailsResponse.LastStateTransitionTime), TerminalValues.Time) is { } since
                    ? Line.Plain("since ").Then(since)
                    : null);
            yield return StatusRow.Field("Region", TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.Region)));
        }

        yield return StatusRow.Field("Session ID", TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.SessionId)));
        yield return StatusRow.Field(
            "Address",
            TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.IPV4Address)),
            Optional(server, nameof(GetMultiplayerServerDetailsResponse.FQDN)));
        yield return StatusRow.Field("Ports", Ports(server));
        yield return StatusRow.Field("Players", Players(server, nameof(GetMultiplayerServerDetailsResponse.ConnectedPlayers)));
        yield return StatusRow.Field("Build ID", TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.BuildId)));
        yield return StatusRow.Field("VM ID", TerminalValues.Text(server, nameof(GetMultiplayerServerDetailsResponse.VmId)));
    }

    /// <summary>The registry's DNS name, when <paramref name="dnsName"/> is set, its username, and its password, masked.</summary>
    private static IEnumerable<StatusRow> RegistryFields(JsonElement credentials, bool dnsName, string passwordDetail = RedactedDetail)
    {
        if (dnsName)
        {
            yield return StatusRow.Field(
                "DNS name",
                TerminalValues.Text(credentials, nameof(GetContainerRegistryCredentialsResponse.DnsName)).In(StyleNames.GridValueSubject));
        }

        yield return StatusRow.Field("Username", TerminalValues.Text(credentials, nameof(GetContainerRegistryCredentialsResponse.Username)));
        yield return StatusRow.Field("Password", TableColumn.RedactedCell, passwordDetail);
    }

    /// <summary>A row per region and VM family, as in <c>EastUs   Dasv4   40 of 100 cores available</c>.</summary>
    private static IEnumerable<StatusRow> CoreQuotas(JsonElement response)
    {
        var path = $"{nameof(GetTitleMultiplayerServersQuotasResponse.Quotas)}.{nameof(TitleMultiplayerServersQuotas.CoreCapacities)}";
        if (TerminalValues.Read(response, path) is not { ValueKind: JsonValueKind.Array } capacities
            || capacities.GetArrayLength() == 0)
        {
            yield return StatusRow.Field("Core quotas", TerminalValues.Missing);
            yield break;
        }

        foreach (var capacity in capacities.EnumerateArray())
        {
            yield return StatusRow.Field(
                String(capacity, nameof(CoreCapacity.Region)) ?? "-",
                TerminalValues.Text(capacity, nameof(CoreCapacity.VmFamily)),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Number(capacity, nameof(CoreCapacity.Available))} of {Number(capacity, nameof(CoreCapacity.Total))} cores available"));
        }
    }

    /// <summary>A quota change's review status: pending, approved, or not approved.</summary>
    private static Line ReviewStatus(JsonElement change) =>
        Bool(change, nameof(QuotaChange.IsPendingReview)) ? "Pending review"
        : Bool(change, nameof(QuotaChange.WasApproved)) ? "Approved"
        : "Not approved";

    /// <summary>The core limits a quota change asks for, as in <c>EastUs Dasv4: 100 cores</c>.</summary>
    private static Line CoreLimitChanges(JsonElement changes) =>
        changes.ValueKind == JsonValueKind.Array && changes.GetArrayLength() > 0
            ? Line.Join(changes.EnumerateArray().Select(change => (Line?)Line.Plain(string.Create(
                CultureInfo.InvariantCulture,
                $"{String(change, nameof(CoreCapacityChange.Region))} {String(change, nameof(CoreCapacityChange.VmFamily))}: " +
                $"{Number(change, nameof(CoreCapacityChange.NewCoreLimit))} cores"))))
            : TerminalValues.Missing;

    /// <summary>The regions of a build, as in <c>EastUs · WestUs</c>.</summary>
    private static Line Regions(JsonElement build, string property) =>
        TerminalValues.Read(build, property) is { ValueKind: JsonValueKind.Array } regions && regions.GetArrayLength() > 0
            ? Line.Join(regions.EnumerateArray().Select(region => Optional(region, nameof(BuildRegion.Region))))
            : TerminalValues.Missing;

    /// <summary>A server's ports, as in <c>game 30000/UDP</c>.</summary>
    private static Line Ports(JsonElement server) =>
        TerminalValues.Read(server, nameof(GetMultiplayerServerDetailsResponse.Ports)) is { ValueKind: JsonValueKind.Array } ports
            && ports.GetArrayLength() > 0
            ? Line.Join(ports.EnumerateArray().Select(port => (Line?)Line.Plain(string.Create(
                CultureInfo.InvariantCulture,
                $"{String(port, nameof(Port.Name))} {Number(port, nameof(Port.Num))}/{String(port, nameof(Port.Protocol))}"))))
            : TerminalValues.Missing;

    private static Line Players(JsonElement server, string property) =>
        TerminalValues.Count(
            TerminalValues.Read(server, property) is { ValueKind: JsonValueKind.Array } players ? players.GetArrayLength() : 0,
            "player");

    private static Line Subject(string text) => Line.Styled(text, StyleNames.GridValueSubject);

    /// <summary>The value at <paramref name="property"/>, formatted, or <c>null</c> when it's missing.</summary>
    private static Line? Optional(JsonElement element, string property, Func<JsonElement, Line>? format = null) =>
        TerminalValues.Read(element, property) is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value
            ? format is null ? TerminalValues.Text(value) : format(value)
            : null;

    private static string? String(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string Number(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.Number } value ? value.GetRawText() : "-";

    private static bool Bool(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.True };
}
