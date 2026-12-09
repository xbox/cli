// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Generated.Multiplayer;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Builds the <c>mps</c> command group for PlayFab Multiplayer Server (MPS).
///
/// Commands follow a noun → verb structure (e.g. <c>mps build alias create</c>,
/// <c>mps server shutdown</c>) consistent with the rest of the CLI, and their verbs track the
/// underlying PlayFab API operations (Get/List/Create/Delete/Update/Upload/…). They cover the
/// same MPS surface as the deprecated
/// <see href="https://github.com/PlayFab/MpsPowershell">MpsPowershell</see> module, but there is
/// no <c>Set-PfTitle</c> step: authentication uses the Entra ID developer identity established
/// with <c>login</c>, and the request body is supplied via <c>--body</c> or <c>--body-file</c>.
/// The commands whose request body carries a credential (see <see cref="SecretBodies"/>) take it
/// only from <c>--body-file</c>.
/// </summary>
internal static partial class MpsCommandFactory
{
    /// <summary>
    /// Describes a single MPS leaf command: its command path under <c>mps</c>
    /// (e.g. <c>["build", "alias", "create"]</c>), the PlayFab API path it calls, and its Help.
    /// </summary>
    /// <param name="Path">The command path segments under <c>mps</c> (noun groups then verb).</param>
    /// <param name="ApiPath">The PlayFab API path to call (e.g. <c>/MultiplayerServer/GetBuild</c>).</param>
    /// <param name="Description">Help's first line: what the command does, as a verb phrase.</param>
    /// <param name="Examples">Captioned invocations for Help's EXAMPLES section.</param>
    /// <param name="Output">
    /// Help's OUTPUT section, when it says more than the terminal view's: what the terminal format
    /// shows, then what <c>--output json</c> writes.
    /// </param>
    /// <param name="Details">What the name and first line don't say, such as an effect it hides.</param>
    internal sealed record MpsApiCommand(
        string[] Path,
        string ApiPath,
        string Description,
        CommandExample[] Examples,
        string? Output = null,
        string? Details = null);

    /// <summary>
    /// The MPS leaf commands that map one-to-one to a single Multiplayer Server API call,
    /// expressed as a noun → verb tree. The three build-creation variants (collapsed into
    /// <c>build create --type</c>, see <see cref="BuildCreateEndpoints"/>) and the asset upload
    /// (<c>asset upload</c>) are added separately because they don't map one-to-one.
    /// </summary>
    internal static readonly IReadOnlyList<MpsApiCommand> ApiCommands = new MpsApiCommand[]
    {
        // title
        new(["title", "enable"], "/MultiplayerServer/EnableMultiplayerServersForTitle",
            "Enable Multiplayer Servers for a title",
            [new("Enable Multiplayer Servers for a title", "xbox playfab mps title enable --playfab-title-id ABC123")]),
        new(["title", "status"], "/MultiplayerServer/GetTitleEnabledForMultiplayerServersStatus",
            "Show whether Multiplayer Servers is enabled for a title",
            [new("Check whether the title can host servers", "xbox playfab mps title status")],
            Output: "Whether Multiplayer Servers is enabled for the title: Enabled, Initializing, or Disabled. "
                + "--output json writes it as Status."),

        // build
        new(["build", "get"], "/MultiplayerServer/GetBuild",
            "Get a multiplayer server build's settings and status",
            [new("Get a build", "xbox playfab mps build get --build 11111111-2222-3333-4444-555555555555")]),
        new(["build", "list"], "/MultiplayerServer/ListBuildSummariesV2",
            "List a title's multiplayer server builds",
            [new("List the builds as a table", "xbox playfab mps build list --output table")]),
        new(["build", "update-name"], "/MultiplayerServer/UpdateBuildName",
            "Rename a multiplayer server build",
            [new("Rename a build to the BuildName in build-name.json", "xbox playfab mps build update-name --build 11111111-2222-3333-4444-555555555555 --body-file build-name.json --playfab-title-id ABC123")]),
        new(["build", "delete"], "/MultiplayerServer/DeleteBuild",
            "Delete a multiplayer server build",
            [new("Delete a build", "xbox playfab mps build delete --build 11111111-2222-3333-4444-555555555555 --playfab-title-id ABC123")]),

        // build alias
        new(["build", "alias", "get"], "/MultiplayerServer/GetBuildAlias",
            "Get a build alias and the builds it selects",
            [new("Get a build alias", "xbox playfab mps build alias get --alias 11111111-2222-3333-4444-555555555555")]),
        new(["build", "alias", "list"], "/MultiplayerServer/ListBuildAliases",
            "List a title's build aliases",
            [new("List the build aliases as a table", "xbox playfab mps build alias list --output table")]),
        new(["build", "alias", "create"], "/MultiplayerServer/CreateBuildAlias",
            "Create a build alias, a name that selects one or more builds",
            [new("Create the alias in create-build-alias.json", "xbox playfab mps build alias create --body-file create-build-alias.json --playfab-title-id ABC123")],
            Output: "The new alias's name and ID, and a row per build it selects. --output json writes the new "
                + "alias, with its AliasId."),
        new(["build", "alias", "update"], "/MultiplayerServer/UpdateBuildAlias",
            "Change a build alias's name or the builds it selects",
            [new("Update an alias from build-alias.json", "xbox playfab mps build alias update --alias 11111111-2222-3333-4444-555555555555 --body-file build-alias.json --playfab-title-id ABC123")]),
        new(["build", "alias", "delete"], "/MultiplayerServer/DeleteBuildAlias",
            "Delete a build alias",
            [new("Delete a build alias", "xbox playfab mps build alias delete --alias 11111111-2222-3333-4444-555555555555 --playfab-title-id ABC123")]),

        // build region
        new(["build", "region", "update"], "/MultiplayerServer/UpdateBuildRegion",
            "Change a build's settings in one region",
            [new("Apply the region settings in build-region.json", "xbox playfab mps build region update --build 11111111-2222-3333-4444-555555555555 --body-file build-region.json --playfab-title-id ABC123")]),
        new(["build", "region", "update-all"], "/MultiplayerServer/UpdateBuildRegions",
            "Set a build's regions and their settings in one request",
            [new("Apply the regions in build-regions.json", "xbox playfab mps build region update-all --build 11111111-2222-3333-4444-555555555555 --body-file build-regions.json --playfab-title-id ABC123")],
            Details: "Removes every region of the build that the request leaves out, and shuts down the servers in them."),
        new(["build", "region", "delete"], "/MultiplayerServer/DeleteBuildRegion",
            "Remove a region from a multiplayer server build",
            [new("Remove EastUs from a build", "xbox playfab mps build region delete --build 11111111-2222-3333-4444-555555555555 --region EastUs --playfab-title-id ABC123")]),

        // server (running sessions)
        new(["server", "get"], "/MultiplayerServer/GetMultiplayerServerDetails",
            "Get a server session's state, address, and connected players",
            [new("Get a server session", "xbox playfab mps server get --session-id 11111111-2222-3333-4444-555555555555")]),
        new(["server", "list"], "/MultiplayerServer/ListMultiplayerServers",
            "List a build's server sessions in a region",
            [new("List a build's servers in EastUs as a table", "xbox playfab mps server list --build 11111111-2222-3333-4444-555555555555 --region EastUs --output table")]),
        new(["server", "list-archived"], "/MultiplayerServer/ListArchivedMultiplayerServers",
            "List a build's stopped servers in a region",
            [new("List a build's stopped servers in EastUs as a table", "xbox playfab mps server list-archived --build 11111111-2222-3333-4444-555555555555 --region EastUs --output table")]),
        new(["server", "request"], "/MultiplayerServer/RequestMultiplayerServer",
            "Request a server session from a build in one of your preferred regions",
            [new("Request the server described in request-server.json", "xbox playfab mps server request --body-file request-server.json --playfab-title-id ABC123")],
            Output: "The server's ID, state, and region, then its session ID, address, ports, connected players, "
                + "build ID, and VM ID. --output json writes the server players connect to: its IPV4Address, FQDN, "
                + "Ports, SessionId, and ServerId."),
        new(["server", "shutdown"], "/MultiplayerServer/ShutdownMultiplayerServer",
            "Shut down a server session",
            [new("Shut down a server session", "xbox playfab mps server shutdown --session-id 11111111-2222-3333-4444-555555555555 --playfab-title-id ABC123")],
            Details: "The game server gets up to 15 minutes to shut down gracefully, and is then stopped."),
        new(["server", "get-logs"], "/MultiplayerServer/GetMultiplayerServerLogs",
            "Get a URL to download a stopped server's logs from",
            [new("Get a stopped server's logs", "xbox playfab mps server get-logs --server-id SERVER123")],
            Output: "That the logs have a download URL, which shows as ********. --output json writes the URL as "
                + "LogDownloadUrl, a pre-authenticated URL that grants access to the logs."),
        new(["server", "get-session-logs"], "/MultiplayerServer/GetMultiplayerSessionLogsBySessionId",
            "Get a URL to download a stopped server's logs from, by session ID",
            [new("Get the logs of a session's stopped server", "xbox playfab mps server get-session-logs --session-id 11111111-2222-3333-4444-555555555555")],
            Output: "That the logs have a download URL, which shows as ********. --output json writes the URL as "
                + "LogDownloadUrl, a pre-authenticated URL that grants access to the logs."),

        // asset
        new(["asset", "list"], "/MultiplayerServer/ListAssetSummaries",
            "List a title's multiplayer server assets",
            [new("List the assets as a table", "xbox playfab mps asset list --output table")]),
        new(["asset", "delete"], "/MultiplayerServer/DeleteAsset",
            "Delete a multiplayer server asset",
            [new("Delete an asset", "xbox playfab mps asset delete --asset-name gameserver.zip --playfab-title-id ABC123")]),
        new(["asset", "get-upload-url"], "/MultiplayerServer/GetAssetUploadUrl",
            "Get a URL to upload a multiplayer server asset to",
            [new("Get a URL to upload gameserver.zip to", "xbox playfab mps asset get-upload-url --asset-name gameserver.zip")],
            Output: "The asset's file name. The upload URL shows as ********, as it does with --output table. "
                + "--output json writes it as AssetUploadUrl, a pre-authenticated URL that "
                + "grants upload access."),
        new(["asset", "get-download-url"], "/MultiplayerServer/GetAssetDownloadUrl",
            "Get a URL to download a multiplayer server asset from",
            [new("Get a URL to download gameserver.zip from", "xbox playfab mps asset get-download-url --asset-name gameserver.zip")],
            Output: "The asset's file name. The download URL shows as ********, as it does with --output table. "
                + "--output json writes it as AssetDownloadUrl, a pre-authenticated URL that "
                + "grants download access."),

        // certificate
        new(["certificate", "list"], "/MultiplayerServer/ListCertificateSummaries",
            "List a title's multiplayer server certificates",
            [new("List the certificates as a table", "xbox playfab mps certificate list --output table")]),
        new(["certificate", "upload"], "/MultiplayerServer/UploadCertificate",
            "Upload a certificate for a title's game servers",
            [new("Upload the certificate in certificate.json", "xbox playfab mps certificate upload --body-file ./certificate.json --playfab-title-id ABC123")]),
        new(["certificate", "delete"], "/MultiplayerServer/DeleteCertificate",
            "Delete a multiplayer server certificate",
            [new("Delete a certificate", "xbox playfab mps certificate delete --name nod-arena-tls --playfab-title-id ABC123")]),

        // secret
        new(["secret", "list"], "/MultiplayerServer/ListSecretSummaries",
            "List a title's multiplayer server secrets",
            [new("List the secrets as a table", "xbox playfab mps secret list --output table")]),
        new(["secret", "upload"], "/MultiplayerServer/UploadSecret",
            "Upload a secret for a title's game servers",
            [new("Upload the secret in secret.json", "xbox playfab mps secret upload --body-file ./secret.json --playfab-title-id ABC123")]),
        new(["secret", "delete"], "/MultiplayerServer/DeleteSecret",
            "Delete a multiplayer server secret",
            [new("Delete a secret", "xbox playfab mps secret delete --name nod-arena-api-key --playfab-title-id ABC123")]),

        // container-image
        new(["container-image", "list"], "/MultiplayerServer/ListContainerImages",
            "List a title's custom container images",
            [new("List the images as a table", "xbox playfab mps container-image list --output table")]),
        new(["container-image", "list-tags"], "/MultiplayerServer/ListContainerImageTags",
            "List a custom container image's tags",
            [new("List an image's tags as a table", "xbox playfab mps container-image list-tags --image nod-arena-server --output table")]),
        new(["container-image", "untag"], "/MultiplayerServer/UntagContainerImage",
            "Remove a tag from a custom container image",
            [new("Remove the 1.0.2 tag", "xbox playfab mps container-image untag --image nod-arena-server --tag 1.0.2 --playfab-title-id ABC123")]),
        new(["container-image", "repository", "delete"], "/MultiplayerServer/DeleteContainerImageRepository",
            "Delete a custom container image and all its tags",
            [new("Delete an image", "xbox playfab mps container-image repository delete --image nod-arena-server --playfab-title-id ABC123")]),

        // container-registry
        new(["container-registry", "credentials", "get"], "/MultiplayerServer/GetContainerRegistryCredentials",
            "Get the credentials for pushing images to a title's container registry",
            [new("Get the registry's address and username", "xbox playfab mps container-registry credentials get --output table")],
            Output: "The registry's DNS name and username. The password shows as ********, as it does with "
                + "--output table. --output json writes DnsName, Username, and Password."),
        new(["container-registry", "credentials", "rollover"], "/MultiplayerServer/RolloverContainerRegistryCredentials",
            "Replace the credentials for a title's container registry",
            [new("Replace the registry credentials", "xbox playfab mps container-registry credentials rollover --playfab-title-id ABC123")],
            Output: "The registry's DNS name and new username. The new password shows as ********; "
                + "'xbox playfab mps container-registry credentials get --output json' writes it without rolling over "
                + "again. --output json writes the new DnsName, Username, and Password."),

        // quota
        new(["quota", "get"], "/MultiplayerServer/GetTitleMultiplayerServersQuotas",
            "Get a title's Multiplayer Servers core quotas",
            [new("Get the title's quotas", "xbox playfab mps quota get")],
            Output: "A row per region and VM family, with how many of its cores are available. --output json "
                + "writes Quotas.CoreCapacities: the cores available and in total, by region and VM family."),
        new(["quota", "change", "get"], "/MultiplayerServer/GetTitleMultiplayerServersQuotaChange",
            "Get a quota change request and whether it's approved",
            [new("Get a quota change request as a table", "xbox playfab mps quota change get --request-id 11111111-2222-3333-4444-555555555555 --output table")]),
        new(["quota", "change", "list"], "/MultiplayerServer/ListTitleMultiplayerServersQuotaChanges",
            "List a title's quota change requests",
            [new("List the quota change requests as a table", "xbox playfab mps quota change list --output table")]),
        new(["quota", "change", "create"], "/MultiplayerServer/CreateTitleMultiplayerServersQuotaChange",
            "Request a change to a title's Multiplayer Servers quotas",
            [new("Request the change in create-quota-change.json", "xbox playfab mps quota change create --body-file create-quota-change.json --playfab-title-id ABC123")],
            Output: "The request's ID, and whether it was approved or is pending review. --output json writes "
                + "RequestId and WasApproved. A request that isn't approved at once is reviewed: check it with quota "
                + "change get."),

        // quality of service
        new(["qos-server", "list"], "/MultiplayerServer/ListQosServersForTitle",
            "List the quality of service (QoS) servers for a title's regions",
            [new("List the QoS servers as a table", "xbox playfab mps qos-server list --output table")]),
        new(["party-qos-server", "list"], "/MultiplayerServer/ListPartyQosServers",
            "List the quality of service (QoS) servers for PlayFab Party",
            [new("List the Party QoS servers as a table", "xbox playfab mps party-qos-server list --output table")]),

        // virtual-machine
        new(["virtual-machine", "list"], "/MultiplayerServer/ListVirtualMachineSummaries",
            "List the virtual machines (VMs) hosting a build in a region",
            [new("List a build's VMs in EastUs as a table", "xbox playfab mps virtual-machine list --build 11111111-2222-3333-4444-555555555555 --region EastUs --output table")]),

        // remote-user / remote-login
        new(["remote-user", "create"], "/MultiplayerServer/CreateRemoteUser",
            "Create a user for signing in to a build's VM remotely",
            [new("Create the user in remote-user.json on a VM", "xbox playfab mps remote-user create --build 11111111-2222-3333-4444-555555555555 --region EastUs --vm-id VM123 --body-file remote-user.json --playfab-title-id ABC123")],
            Output: "The remote user's name, its password, and when it expires. The password can't be retrieved "
                + "later. --output json writes Username, Password, and ExpirationTime. The user expires after one day "
                + "unless the request sets ExpirationTime."),
        new(["remote-user", "delete"], "/MultiplayerServer/DeleteRemoteUser",
            "Delete a user for signing in to a build's VM remotely",
            [new("Delete the user in remote-user.json from a VM", "xbox playfab mps remote-user delete --build 11111111-2222-3333-4444-555555555555 --region EastUs --vm-id VM123 --body-file remote-user.json --playfab-title-id ABC123")]),
        new(["remote-login", "get-endpoint"], "/MultiplayerServer/GetRemoteLoginEndpoint",
            "Get the address and port for signing in to a build's VM remotely",
            [new("Get a VM's remote sign-in address", "xbox playfab mps remote-login get-endpoint --build 11111111-2222-3333-4444-555555555555 --region EastUs --vm-id VM123")]),

        // party
        new(["party", "request"], "/Party/RequestPartyService",
            "Request a PlayFab Party session in one of your preferred regions",
            [new("Request the party described in request-party.json", "xbox playfab mps party request --body-file request-party.json --playfab-title-id ABC123")],
            Output: "The party's ID and invitation ID. --output json writes PartyId, InvitationId, and "
                + "SerializedNetworkDescriptor, which players join the party with."),
    };

    /// <summary>
    /// The <c>mps build create --type</c> values mapped to their underlying build-creation API
    /// endpoints. A single <c>create</c> command fans out to these by container model.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> BuildCreateEndpoints =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["managed"] = "/MultiplayerServer/CreateBuildWithManagedContainer",
            ["custom"] = "/MultiplayerServer/CreateBuildWithCustomContainer",
            ["process"] = "/MultiplayerServer/CreateBuildWithProcessBasedServer",
        };

    /// <summary>
    /// The one PlayFab operation <c>mps asset upload</c> calls; the bytes then go to the storage
    /// URL it returns.
    /// </summary>
    internal const string GetAssetUploadUrlPath = "/MultiplayerServer/GetAssetUploadUrl";

    /// <summary>
    /// Human-readable descriptions for the intermediate noun groups, keyed by their space-joined
    /// path (e.g. <c>"build alias"</c>). Groups without an entry fall back to a generic description.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> GroupDescriptions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["build"] = "Manage multiplayer server builds.",
            ["build alias"] = "Manage multiplayer server build aliases.",
            ["build region"] = "Manage a multiplayer server build's regions.",
            ["server"] = "Manage running multiplayer server sessions.",
            ["asset"] = "Manage multiplayer server game assets.",
            ["certificate"] = "Manage multiplayer server game certificates.",
            ["secret"] = "Manage multiplayer server game secrets.",
            ["container-image"] = "Manage custom container images.",
            ["container-image repository"] = "Manage container image repositories.",
            ["container-registry"] = "Manage the container registry.",
            ["container-registry credentials"] = "Manage container registry credentials.",
            ["quota"] = "View multiplayer server quotas.",
            ["quota change"] = "Manage multiplayer server quota change requests.",
            ["qos-server"] = "Quality of service (QoS) servers for the title.",
            ["party-qos-server"] = "Quality of service (QoS) servers for Party.",
            ["virtual-machine"] = "Multiplayer server virtual machines.",
            ["remote-user"] = "Manage remote users for build VMs.",
            ["remote-login"] = "Remote login endpoints for build VMs.",
            ["title"] = "Title-level multiplayer server settings.",
            ["party"] = "PlayFab Party.",
        };

    /// <summary>
    /// Builds the top-level <c>mps</c> command and its noun → verb sub-command tree.
    /// </summary>
    public static Command CreateMpsCommand()
    {
        var mpsCommand = new Command(
            "mps",
            "Manage Multiplayer Servers (MPS)");

        var groups = new Dictionary<string, Command>(StringComparer.Ordinal);

        Command GetOrCreateGroup(IReadOnlyList<string> groupPath)
        {
            var parent = mpsCommand;
            for (var i = 0; i < groupPath.Count; i++)
            {
                var key = string.Join(' ', groupPath.Take(i + 1));
                if (!groups.TryGetValue(key, out var group))
                {
                    var description = GroupDescriptions.TryGetValue(key, out var d) ? d : $"{groupPath[i]} commands.";
                    group = new Command(groupPath[i], description);
                    parent.Subcommands.Add(group);
                    groups[key] = group;
                }

                parent = group;
            }

            return parent;
        }

        foreach (var apiCommand in ApiCommands)
        {
            var groupPath = apiCommand.Path[..^1];
            var verb = apiCommand.Path[^1];
            var parent = GetOrCreateGroup(groupPath);
            parent.Subcommands.Add(CreateApiCommand(verb, apiCommand));
        }

        // Commands that don't map one-to-one to a single API path:
        GetOrCreateGroup(new[] { "build" }).Subcommands.Add(CreateBuildCreateCommand());
        GetOrCreateGroup(new[] { "asset" }).Subcommands.Add(CreateAssetUploadCommand());

        return mpsCommand;
    }

    /// <summary>
    /// Table views for the MPS commands whose responses are a flat array of records.
    /// </summary>
    /// <remarks>
    /// Keyed by API path rather than CLI path so a future rename of the command tree cannot
    /// silently detach a view from its command. Deliberately sparse: most MPS operations return a
    /// single object or a nested shape that a flat table would have to discard fields to render.
    /// </remarks>
    internal static readonly Dictionary<string, TableView> TableViews = new(StringComparer.Ordinal)
    {
        ["/MultiplayerServer/ListBuildSummariesV2"] = new(
            nameof(ListBuildSummariesResponse.BuildSummaries),
            [
                new TableColumn("BUILD ID", nameof(BuildSummary.BuildId), 38),
                new TableColumn("NAME", nameof(BuildSummary.BuildName), 40),
                new TableColumn("CREATED", nameof(BuildSummary.CreationTime), 24),
            ]),
        ["/MultiplayerServer/ListBuildAliases"] = new(
            nameof(ListBuildAliasesResponse.BuildAliases),
            [
                new TableColumn("ALIAS ID", nameof(BuildAliasDetailsResponse.AliasId), 38),
                new TableColumn("NAME", nameof(BuildAliasDetailsResponse.AliasName), 40),
            ]),
        ["/MultiplayerServer/ListCertificateSummaries"] = new(
            nameof(ListCertificateSummariesResponse.CertificateSummaries),
            [
                new TableColumn("NAME", nameof(CertificateSummary.Name), 40),
                new TableColumn("THUMBPRINT", nameof(CertificateSummary.Thumbprint), 44),
            ]),
        ["/MultiplayerServer/ListQosServersForTitle"] = new(
            nameof(ListQosServersForTitleResponse.QosServers),
            [
                new TableColumn("REGION", nameof(QosServer.Region), 24),
                new TableColumn("SERVER URL", nameof(QosServer.ServerUrl), 60),
            ]),
        ["/MultiplayerServer/ListPartyQosServers"] = new(
            nameof(ListPartyQosServersResponse.QosServers),
            [
                new TableColumn("REGION", nameof(QosServer.Region), 24),
                new TableColumn("SERVER URL", nameof(QosServer.ServerUrl), 60),
            ]),
        ["/MultiplayerServer/ListMultiplayerServers"] = new(
            nameof(ListMultiplayerServersResponse.MultiplayerServerSummaries),
            [
                new TableColumn("SERVER ID", nameof(MultiplayerServerSummary.ServerId), 38),
                new TableColumn("REGION", nameof(MultiplayerServerSummary.Region), 20),
                new TableColumn("STATE", nameof(MultiplayerServerSummary.State), 14),
                // Deliberately not ConnectedPlayers: it is a List<ConnectedPlayer>, and a column
                // pointing at a collection renders the raw JSON truncated to the column width.
                new TableColumn("SESSION ID", nameof(MultiplayerServerSummary.SessionId), 38),
            ]),
        ["/MultiplayerServer/ListArchivedMultiplayerServers"] = new(
            nameof(ListMultiplayerServersResponse.MultiplayerServerSummaries),
            [
                new TableColumn("SERVER ID", nameof(MultiplayerServerSummary.ServerId), 38),
                new TableColumn("REGION", nameof(MultiplayerServerSummary.Region), 20),
                new TableColumn("STATE", nameof(MultiplayerServerSummary.State), 14),
                new TableColumn("LAST TRANSITION", nameof(MultiplayerServerSummary.LastStateTransitionTime), 24),
            ]),
        ["/MultiplayerServer/ListAssetSummaries"] = new(
            nameof(ListAssetSummariesResponse.AssetSummaries),
            [
                new TableColumn("FILE NAME", nameof(AssetSummary.FileName), 60),
            ]),
        ["/MultiplayerServer/ListSecretSummaries"] = new(
            nameof(ListSecretSummariesResponse.SecretSummaries),
            [
                new TableColumn("NAME", nameof(SecretSummary.Name), 40),
                new TableColumn("VERSION", nameof(SecretSummary.Version), 12),
                new TableColumn("EXPIRES", nameof(SecretSummary.ExpirationDate), 24),
            ]),
        ["/MultiplayerServer/ListVirtualMachineSummaries"] = new(
            nameof(ListVirtualMachineSummariesResponse.VirtualMachines),
            [
                new TableColumn("VM ID", nameof(VirtualMachineSummary.VmId), 40),
                new TableColumn("STATE", nameof(VirtualMachineSummary.State), 16),
                new TableColumn("HEALTH", nameof(VirtualMachineSummary.HealthStatus), 16),
            ]),
        ["/MultiplayerServer/ListTitleMultiplayerServersQuotaChanges"] = new(
            nameof(ListTitleMultiplayerServersQuotaChangesResponse.Changes),
            [
                new TableColumn("REQUEST ID", nameof(QuotaChange.RequestId), 38),
                new TableColumn("DESCRIPTION", nameof(QuotaChange.ChangeDescription), 40),
                new TableColumn("PENDING", nameof(QuotaChange.IsPendingReview), 9),
                new TableColumn("APPROVED", nameof(QuotaChange.WasApproved), 9),
            ]),

        // Scalar collections: the array holds bare strings, so the single column reads the
        // element itself rather than a property of it.
        ["/MultiplayerServer/ListContainerImages"] = new(
            nameof(ListContainerImagesResponse.Images),
            [
                new TableColumn("IMAGE", string.Empty, 72),
            ]),
        ["/MultiplayerServer/ListContainerImageTags"] = new(
            nameof(ListContainerImageTagsResponse.Tags),
            [
                new TableColumn("TAG", string.Empty, 72),
            ]),

        // Record views: one object, rendered as a one-row table. Columns are kept to the few
        // fields worth seeing at a glance, because a row has to fit across a terminal — anyone
        // who wants the full response wants JSON.
        ["/MultiplayerServer/GetBuild"] = TableView.Record(
            [
                new TableColumn("BUILD ID", nameof(GetBuildResponse.BuildId), 38),
                new TableColumn("NAME", nameof(GetBuildResponse.BuildName), 40),
                new TableColumn("STATUS", nameof(GetBuildResponse.BuildStatus), 14),
                new TableColumn("OS", nameof(GetBuildResponse.OsPlatform), 10),
                new TableColumn("VM SIZE", nameof(GetBuildResponse.VmSize), 20),
            ]),
        ["/MultiplayerServer/GetBuildAlias"] = TableView.Record(
            [
                new TableColumn("ALIAS ID", nameof(BuildAliasDetailsResponse.AliasId), 38),
                new TableColumn("NAME", nameof(BuildAliasDetailsResponse.AliasName), 60),
            ]),
        ["/MultiplayerServer/GetMultiplayerServerDetails"] = TableView.Record(
            [
                new TableColumn("SERVER ID", nameof(GetMultiplayerServerDetailsResponse.ServerId), 38),
                new TableColumn("STATE", nameof(GetMultiplayerServerDetailsResponse.State), 14),
                new TableColumn("REGION", nameof(GetMultiplayerServerDetailsResponse.Region), 16),
                new TableColumn("SESSION ID", nameof(GetMultiplayerServerDetailsResponse.SessionId), 38),
                new TableColumn("IPV4 ADDRESS", nameof(GetMultiplayerServerDetailsResponse.IPV4Address), 16),
            ]),
        ["/MultiplayerServer/GetTitleEnabledForMultiplayerServersStatus"] = TableView.Record(
            [
                new TableColumn("STATUS", nameof(GetTitleEnabledForMultiplayerServersStatusResponse.Status), 24),
            ]),
        ["/MultiplayerServer/GetRemoteLoginEndpoint"] = TableView.Record(
            [
                new TableColumn("IPV4 ADDRESS", nameof(GetRemoteLoginEndpointResponse.IPV4Address), 16),
                new TableColumn("PORT", nameof(GetRemoteLoginEndpointResponse.Port), 8),
            ]),
        // Both asset URLs carry a pre-authenticated signature, so they are bearer credentials in
        // the same sense as the registry password below, and are masked for the same reason.
        ["/MultiplayerServer/GetAssetUploadUrl"] = TableView.Record(
            [
                new TableColumn("FILE NAME", nameof(GetAssetUploadUrlResponse.FileName), 40),
                new TableColumn(
                    "UPLOAD URL",
                    nameof(GetAssetUploadUrlResponse.AssetUploadUrl),
                    12,
                    Redact: true),
            ]),
        ["/MultiplayerServer/GetAssetDownloadUrl"] = TableView.Record(
            [
                new TableColumn("FILE NAME", nameof(GetAssetDownloadUrlResponse.FileName), 40),
                new TableColumn(
                    "DOWNLOAD URL",
                    nameof(GetAssetDownloadUrlResponse.AssetDownloadUrl),
                    14,
                    Redact: true),
            ]),
        // The password is a reusable registry credential. It is redacted here, as in the terminal
        // format, because a table ends up in screenshots, pasted chat, and terminal scrollback;
        // the JSON formats still return it.
        ["/MultiplayerServer/GetContainerRegistryCredentials"] = TableView.Record(
            [
                new TableColumn("DNS NAME", nameof(GetContainerRegistryCredentialsResponse.DnsName), 48),
                new TableColumn("USERNAME", nameof(GetContainerRegistryCredentialsResponse.Username), 32),
                new TableColumn(
                    "PASSWORD",
                    nameof(GetContainerRegistryCredentialsResponse.Password),
                    12,
                    Redact: true),
            ]),

        // The change itself is nested one level down, so the view names it rather than reading
        // the response root.
        ["/MultiplayerServer/GetTitleMultiplayerServersQuotaChange"] = TableView.Record(
            nameof(GetTitleMultiplayerServersQuotaChangeResponse.Change),
            [
                new TableColumn("REQUEST ID", nameof(QuotaChange.RequestId), 38),
                new TableColumn("DESCRIPTION", nameof(QuotaChange.ChangeDescription), 40),
                new TableColumn("PENDING", nameof(QuotaChange.IsPendingReview), 8),
                new TableColumn("APPROVED", nameof(QuotaChange.WasApproved), 8),
            ]),
    };

    /// <summary>
    /// The MPS list operations that return one page per call, with the request field that sizes a
    /// page and the field that carries the next-page token.
    /// </summary>
    /// <remarks>
    /// Keyed by API path for the same reason as <see cref="TableViews"/>. Each entry names its own
    /// request and response types so a regeneration that renames a field breaks the build, and
    /// <c>CommandPagingTests</c> checks both fields exist on the models the operation uses.
    /// <c>quota change list</c> is absent because its request and response carry no paging fields.
    /// </remarks>
    private static readonly Dictionary<string, CommandPaging> PagedOperations = new(StringComparer.Ordinal)
    {
        ["/MultiplayerServer/ListBuildSummariesV2"] = new(
            nameof(ListBuildSummariesRequest.PageSize), nameof(ListBuildSummariesResponse.SkipToken)),
        ["/MultiplayerServer/ListBuildAliases"] = new(
            nameof(ListBuildAliasesRequest.PageSize), nameof(ListBuildAliasesResponse.SkipToken)),
        ["/MultiplayerServer/ListMultiplayerServers"] = new(
            nameof(ListMultiplayerServersRequest.PageSize), nameof(ListMultiplayerServersResponse.SkipToken)),
        ["/MultiplayerServer/ListArchivedMultiplayerServers"] = new(
            nameof(ListMultiplayerServersRequest.PageSize), nameof(ListMultiplayerServersResponse.SkipToken)),
        ["/MultiplayerServer/ListAssetSummaries"] = new(
            nameof(ListAssetSummariesRequest.PageSize), nameof(ListAssetSummariesResponse.SkipToken)),
        ["/MultiplayerServer/ListCertificateSummaries"] = new(
            nameof(ListCertificateSummariesRequest.PageSize), nameof(ListCertificateSummariesResponse.SkipToken)),
        ["/MultiplayerServer/ListSecretSummaries"] = new(
            nameof(ListSecretSummariesRequest.PageSize), nameof(ListSecretSummariesResponse.SkipToken)),
        ["/MultiplayerServer/ListContainerImages"] = new(
            nameof(ListContainerImagesRequest.PageSize), nameof(ListContainerImagesResponse.SkipToken)),
        ["/MultiplayerServer/ListContainerImageTags"] = new(
            nameof(ListContainerImageTagsRequest.PageSize), nameof(ListContainerImageTagsResponse.SkipToken)),
        ["/MultiplayerServer/ListVirtualMachineSummaries"] = new(
            nameof(ListVirtualMachineSummariesRequest.PageSize), nameof(ListVirtualMachineSummariesResponse.SkipToken)),
    };

    /// <summary>
    /// The MPS operations whose request body carries a credential, keyed by API path, with the
    /// request's fields for the <c>--body-file</c> description. Their commands take the body only
    /// from <c>--body-file</c>, a path or <c>-</c> for stdin, and refuse <c>--body</c>: an inline
    /// value lands in shell history, process listings, and agent transcripts.
    /// </summary>
    private static readonly Dictionary<string, string> SecretBodies = new(StringComparer.Ordinal)
    {
        ["/MultiplayerServer/UploadCertificate"] =
            $"Fields: {nameof(UploadCertificateRequest.GameCertificate)} " +
            $"({nameof(Certificate.Name)}, {nameof(Certificate.Base64EncodedValue)}, " +
            $"{nameof(Certificate.Password)}), {nameof(UploadCertificateRequest.ForceUpdate)}, " +
            $"{nameof(UploadCertificateRequest.CustomTags)}.",
        ["/MultiplayerServer/UploadSecret"] =
            $"Fields: {nameof(UploadSecretRequest.GameSecret)} " +
            $"({nameof(Secret.Name)}, {nameof(Secret.Value)}, {nameof(Secret.ExpirationDate)}), " +
            $"{nameof(UploadSecretRequest.ForceUpdate)}, {nameof(UploadSecretRequest.CustomTags)}.",
    };

    /// <summary>
    /// The refusal for an inline <c>--body</c> on a command in <see cref="SecretBodies"/>. It never
    /// repeats the value, since stderr ends up in logs.
    /// </summary>
    internal const string InlineSecretBodyRefusal =
        "--body isn't accepted here, because this command's request body holds a secret, and an " +
        "inline value is kept in shell history and process listings. Put the JSON in a file and " +
        "pass --body-file <path>, or pass --body-file - to read it from stdin.";

    /// <summary>
    /// A named option that sets one top-level field of an MPS request body, so a common request
    /// doesn't need hand-written JSON.
    /// </summary>
    /// <param name="Option">The option's name, such as <c>--build</c>.</param>
    /// <param name="Field">The request field it sets, written with <c>nameof</c> on the request model.</param>
    /// <param name="HelpName">What the value is, for Help's usage line.</param>
    /// <param name="Description">The option's Help description.</param>
    internal sealed record NamedField(string Option, string Field, string HelpName, string Description);

    private static NamedField Build(string field) =>
        new("--build", field, "build", $"Build ID or name. Sets {field}.");

    private static NamedField Alias(string field) =>
        new("--alias", field, "alias", $"Build alias ID or name. Sets {field}.");

    private static NamedField Region(string field) =>
        new("--region", field, "region", $"Azure region, such as EastUs. Sets {field}.");

    private static NamedField SessionId(string field) =>
        new("--session-id", field, "id", $"Server session ID. Sets {field}.");

    private static NamedField VmId(string field) =>
        new("--vm-id", field, "id", $"VM ID, from virtual-machine list. Sets {field}.");

    private static NamedField Image(string field) =>
        new("--image", field, "name", $"Container image name. Sets {field}.");

    private static NamedField AssetName(string field) =>
        new("--asset-name", field, "name", $"Asset name, such as gameserver.zip. Sets {field}.");

    /// <summary>
    /// The named options each MPS command takes, keyed by API path. Each sets a field of the
    /// request body; <c>--body</c> or <c>--body-file</c> supplies the rest, and setting the same
    /// field both ways is an error. <c>--build</c> and <c>--alias</c> also take a name, and
    /// <c>--region</c> defaults to the build's only region; see <see cref="ResolveNamedFieldsAsync"/>.
    /// Every other value is used as given.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, NamedField[]> NamedFields =
        new Dictionary<string, NamedField[]>(StringComparer.Ordinal)
        {
            ["/MultiplayerServer/GetBuild"] = [Build(nameof(GetBuildRequest.BuildId))],
            ["/MultiplayerServer/UpdateBuildName"] = [Build(nameof(UpdateBuildNameRequest.BuildId))],
            ["/MultiplayerServer/DeleteBuild"] = [Build(nameof(DeleteBuildRequest.BuildId))],
            ["/MultiplayerServer/GetBuildAlias"] = [Alias(nameof(GetBuildAliasRequest.AliasId))],
            ["/MultiplayerServer/UpdateBuildAlias"] = [Alias(nameof(UpdateBuildAliasRequest.AliasId))],
            ["/MultiplayerServer/DeleteBuildAlias"] = [Alias(nameof(DeleteBuildAliasRequest.AliasId))],
            ["/MultiplayerServer/UpdateBuildRegion"] = [Build(nameof(UpdateBuildRegionRequest.BuildId))],
            ["/MultiplayerServer/UpdateBuildRegions"] = [Build(nameof(UpdateBuildRegionsRequest.BuildId))],
            ["/MultiplayerServer/DeleteBuildRegion"] =
            [
                Build(nameof(DeleteBuildRegionRequest.BuildId)),
                Region(nameof(DeleteBuildRegionRequest.Region)),
            ],
            ["/MultiplayerServer/GetMultiplayerServerDetails"] =
                [SessionId(nameof(GetMultiplayerServerDetailsRequest.SessionId))],
            ["/MultiplayerServer/ListMultiplayerServers"] =
            [
                Build(nameof(ListMultiplayerServersRequest.BuildId)),
                Region(nameof(ListMultiplayerServersRequest.Region)),
            ],
            ["/MultiplayerServer/ListArchivedMultiplayerServers"] =
            [
                Build(nameof(ListMultiplayerServersRequest.BuildId)),
                Region(nameof(ListMultiplayerServersRequest.Region)),
            ],
            ["/MultiplayerServer/ShutdownMultiplayerServer"] =
                [SessionId(nameof(ShutdownMultiplayerServerRequest.SessionId))],
            ["/MultiplayerServer/GetMultiplayerServerLogs"] =
            [
                new("--server-id", nameof(GetMultiplayerServerLogsRequest.ServerId), "id",
                    $"ID of a stopped server, from server list-archived. Sets {nameof(GetMultiplayerServerLogsRequest.ServerId)}."),
            ],
            ["/MultiplayerServer/GetMultiplayerSessionLogsBySessionId"] =
                [SessionId(nameof(GetMultiplayerSessionLogsBySessionIdRequest.SessionId))],
            ["/MultiplayerServer/DeleteAsset"] = [AssetName(nameof(DeleteAssetRequest.FileName))],
            ["/MultiplayerServer/GetAssetUploadUrl"] = [AssetName(nameof(GetAssetUploadUrlRequest.FileName))],
            ["/MultiplayerServer/GetAssetDownloadUrl"] = [AssetName(nameof(GetAssetDownloadUrlRequest.FileName))],
            ["/MultiplayerServer/DeleteCertificate"] =
            [
                new("--name", nameof(DeleteCertificateRequest.Name), "name",
                    $"Certificate name. Sets {nameof(DeleteCertificateRequest.Name)}."),
            ],
            ["/MultiplayerServer/DeleteSecret"] =
            [
                new("--name", nameof(DeleteSecretRequest.Name), "name",
                    $"Secret name. Sets {nameof(DeleteSecretRequest.Name)}."),
            ],
            ["/MultiplayerServer/ListContainerImageTags"] = [Image(nameof(ListContainerImageTagsRequest.ImageName))],
            ["/MultiplayerServer/UntagContainerImage"] =
            [
                Image(nameof(UntagContainerImageRequest.ImageName)),
                new("--tag", nameof(UntagContainerImageRequest.Tag), "tag",
                    $"Tag to remove. Sets {nameof(UntagContainerImageRequest.Tag)}."),
            ],
            ["/MultiplayerServer/DeleteContainerImageRepository"] = [Image(nameof(DeleteContainerImageRequest.ImageName))],
            ["/MultiplayerServer/GetTitleMultiplayerServersQuotaChange"] =
            [
                new("--request-id", nameof(GetTitleMultiplayerServersQuotaChangeRequest.RequestId), "id",
                    $"Quota change request ID, from quota change list. Sets {nameof(GetTitleMultiplayerServersQuotaChangeRequest.RequestId)}."),
            ],
            ["/MultiplayerServer/ListVirtualMachineSummaries"] =
            [
                Build(nameof(ListVirtualMachineSummariesRequest.BuildId)),
                Region(nameof(ListVirtualMachineSummariesRequest.Region)),
            ],
            ["/MultiplayerServer/CreateRemoteUser"] =
            [
                Build(nameof(CreateRemoteUserRequest.BuildId)),
                Region(nameof(CreateRemoteUserRequest.Region)),
                VmId(nameof(CreateRemoteUserRequest.VmId)),
            ],
            ["/MultiplayerServer/DeleteRemoteUser"] =
            [
                Build(nameof(DeleteRemoteUserRequest.BuildId)),
                Region(nameof(DeleteRemoteUserRequest.Region)),
                VmId(nameof(DeleteRemoteUserRequest.VmId)),
            ],
            ["/MultiplayerServer/GetRemoteLoginEndpoint"] =
            [
                Build(nameof(GetRemoteLoginEndpointRequest.BuildId)),
                Region(nameof(GetRemoteLoginEndpointRequest.Region)),
                VmId(nameof(GetRemoteLoginEndpointRequest.VmId)),
            ],
        };

    private static Option<string?> CreateBodyOption() => new("--body")
    {
        Description = "JSON request body. Default: {}.",
        HelpName = "json",
    };

    private static Option<string?> CreateBodyFileOption() => new("--body-file")
    {
        Description = "File holding the JSON request body, or - for stdin.",
        HelpName = "path",
    };

    private static Command CreateApiCommand(string name, MpsApiCommand apiCommand)
    {
        var apiPath = apiCommand.ApiPath;
        var secretFields = SecretBodies.GetValueOrDefault(apiPath);

        var bodyFileOption = CreateBodyFileOption();

        var command = new Command(name, apiCommand.Description)
        {
            bodyFileOption,
        };

        if (secretFields is null)
        {
            var bodyOption = CreateBodyOption();
            command.Options.Insert(0, bodyOption);

            var namedOptions = new List<(NamedField Field, Option<string?> Option)>();
            foreach (var field in NamedFields.GetValueOrDefault(apiPath) ?? [])
            {
                var option = new Option<string?>(field.Option)
                {
                    Description = field.Description,
                    HelpName = field.HelpName,
                };
                if (field.Option == "--region")
                {
                    // A destructive command gets no default region, because the region names what it removes.
                    if (!DestructiveOperations.IsDestructive(apiPath))
                    {
                        option.Description += " Default: with --build, the build's region when it runs in only one.";
                    }

                    // Suggests regions without checking them: PlayFab adds regions before the
                    // generated enum has them, and it refuses a misspelled one itself.
                    option.CompletionSources.Add(Enum.GetNames<AzureRegion>());
                }

                command.Options.Insert(namedOptions.Count, option);
                namedOptions.Add((field, option));
            }

            command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
                await Program.InvokeApiAsync(
                    parseResult,
                    apiPath,
                    parseResult.GetValue(bodyOption),
                    parseResult.GetValue(bodyFileOption),
                    cancellationToken,
                    namedOptions
                        .Select(n => (n.Field, Value: parseResult.GetValue(n.Option)))
                        .Where(n => n.Value is not null)
                        .Select(n => new Program.RequestField(n.Field.Option, n.Field.Field, n.Value!))
                        .ToList(),
                    namedOptions.Any(n => n.Field.Option is "--build" or "--alias")
                        ? (client, body, fields, ct) => ResolveNamedFieldsAsync(
                            client, apiPath, body, fields, PlayFabCommandHelper.RecoveryOptions(parseResult), ct)
                        : null));
        }
        else
        {
            // --body is the other MPS commands' way in, so it gets guidance here rather than a
            // generic parse error. Hidden, and only ever refused. It takes every argument after it,
            // and repeats, so the parser never reports a fragment of an inline body, such as one
            // the shell split on a space, as an unrecognized argument and repeats it on stderr.
            var refusedBodyOption = new Option<string[]>("--body")
            {
                Hidden = true,
                Arity = ArgumentArity.ZeroOrMore,
                AllowMultipleArgumentsPerToken = true,
            };
            refusedBodyOption.Validators.Add(result => result.AddError(InlineSecretBodyRefusal));
            command.Options.Insert(0, refusedBodyOption);

            bodyFileOption.Description += " " + secretFields;
            // Without a body there's nothing to upload, so fail before sign-in rather than send {}.
            bodyFileOption.Required = true;
            command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
                await Program.InvokeApiAsync(
                    parseResult,
                    apiPath,
                    body: null,
                    parseResult.GetValue(bodyFileOption),
                    cancellationToken));
        }

        // Recording the API path lets Help describe the command's safety from the operation it
        // actually invokes, rather than inferring it from the friendly CLI verb. The table view,
        // where one exists, is what makes `--output table` available for this command.
        var terminal = MpsTerminalViews.ByApiPath[apiPath];
        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [apiPath],
            Output: apiCommand.Output ?? terminal.Help,
            Examples: apiCommand.Examples,
            Details: apiCommand.Details,
            Table: TableViews.GetValueOrDefault(apiPath),
            Paging: PagedOperations.GetValueOrDefault(apiPath),
            Terminal: terminal.View));
    }

    /// <summary>
    /// Builds <c>mps build create</c>, which creates a multiplayer server build. <c>--type</c>
    /// selects the container model and maps to the matching CreateBuild* API (see
    /// <see cref="BuildCreateEndpoints"/>).
    /// </summary>
    private static Command CreateBuildCreateCommand()
    {
        var typeOption = new Option<string>("--type")
        {
            Description = "Container model: managed, custom, or process. Each calls its own PlayFab API.",
            Required = true,
        };

        typeOption.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && !BuildCreateEndpoints.ContainsKey(result.Tokens[0].Value))
            {
                result.AddError($"Invalid value for --type. Allowed values: {string.Join(", ", BuildCreateEndpoints.Keys)}.");
            }
        });
        typeOption.CompletionSources.Add([.. BuildCreateEndpoints.Keys]);

        var bodyOption = CreateBodyOption();
        var bodyFileOption = CreateBodyFileOption();

        var command = new Command("create", "Create a multiplayer server build")
        {
            typeOption,
            bodyOption,
            bodyFileOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var type = parseResult.GetValue(typeOption)!;
            var apiPath = BuildCreateEndpoints[type];
            var body = parseResult.GetValue(bodyOption);
            var bodyFile = parseResult.GetValue(bodyFileOption);
            return await Program.InvokeApiAsync(parseResult, apiPath, body, bodyFile, cancellationToken);
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [.. BuildCreateEndpoints.Values],
            Output: "The new build's name, ID, platform, VM size, regions, and when it was created. --output json "
                + "writes the new build, with its BuildId.",
            Examples:
            [
                new("Create a build that runs in a managed container", "xbox playfab mps build create --type managed --body-file create-build.json --playfab-title-id ABC123"),
                new("Create a build from your own container image", "xbox playfab mps build create --type custom --body-file create-container-build.json --playfab-title-id ABC123"),
            ],
            Terminal: MpsTerminalViews.BuildCreated.View));
    }

    /// <summary>
    /// Builds <c>mps asset upload</c>, which uploads a local file to PlayFab as a multiplayer
    /// server asset. It first requests an asset upload URL, then uploads the file as a block blob
    /// to Azure Storage.
    /// </summary>
    private static Command CreateAssetUploadCommand()
    {
        var filePathOption = new Option<string>("--file")
        {
            Description = "Local file to upload.",
            HelpName = "path",
            Required = true,
        };

        var assetNameOption = new Option<string?>("--asset-name")
        {
            Description = "Asset name. Default: the file's name.",
            HelpName = "name",
        };

        var bufferSizeOption = new Option<int>("--buffer-size")
        {
            Description = "Size of each uploaded block, in bytes. Default: 4194304 (4 MiB).",
            HelpName = "bytes",
            DefaultValueFactory = _ => 4 * 1024 * 1024,
        };

        var command = new Command("upload", "Upload a local file as a multiplayer server asset")
        {
            filePathOption,
            assetNameOption,
            bufferSizeOption,
        };

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var filePath = parseResult.GetValue(filePathOption)!;
            var assetName = parseResult.GetValue(assetNameOption);
            var bufferSize = parseResult.GetValue(bufferSizeOption);
            return await UploadAssetAsync(parseResult, filePath, assetName, bufferSize, cancellationToken);
        });

        // GetAssetUploadUrl is a read operation, but the command does not stop there: it writes
        // the file over the URL it gets back, which adds the asset to the title. Classifying this
        // from the one PlayFab operation it calls would report a write as a read, so the effect is
        // stated explicitly and the operation is left in LEARN MORE where it belongs.
        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetAssetUploadUrlPath],
            Safety: CommandSafety.Mutates,
            Output: "The asset's name once it's uploaded. --output json writes AssetName and Status, which is Uploaded.",
            Examples:
            [
                new("Upload a file as an asset of the same name", "xbox playfab mps asset upload --file ./gameserver.zip --playfab-title-id ABC123"),
                new("Upload a file under another asset name", "xbox playfab mps asset upload --file ./build/server.zip --asset-name gameserver.zip --playfab-title-id ABC123"),
            ],
            Terminal: MpsTerminalViews.AssetUploaded.View));
    }

    private static async Task<int> UploadAssetAsync(
        ParseResult parseResult,
        string filePath,
        string? assetName,
        int bufferSize,
        CancellationToken cancellationToken)
    {
        if (bufferSize <= 0)
        {
            ErrorWriter.WriteMessage("--buffer-size must be a positive number of bytes.", Console.Error);
            return 1;
        }

        if (!File.Exists(filePath))
        {
            ErrorWriter.WriteMessage($"File not found: {filePath}", Console.Error);
            return 1;
        }

        if (assetName is null)
        {
            assetName = Path.GetFileName(filePath);
            Console.Error.WriteLine($"Using asset name \"{TerminalText.SingleLine(assetName)}\", the file's name.");
        }

        var output = OutputOptions.From(parseResult);

        try
        {
            using var client = PlayFabCommandHelper.CreateClient(parseResult);

            var uploadUrlRequest = JsonSerializer.Serialize(new Dictionary<string, string> { ["FileName"] = assetName });
            var uploadUrlResponse = await client.CallApiAsync(GetAssetUploadUrlPath, uploadUrlRequest, cancellationToken: cancellationToken);

            var assetUploadUrl = ExtractAssetUploadUrl(uploadUrlResponse);
            if (assetUploadUrl == null)
            {
                ErrorWriter.WriteMessage("The GetAssetUploadUrl response did not contain an AssetUploadUrl.", Console.Error);
                return 1;
            }

            using var httpClient = new HttpClient();
            await UploadBlockBlobAsync(httpClient, assetUploadUrl, filePath, bufferSize, cancellationToken);

            var result = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["AssetName"] = assetName,
                ["Status"] = "Uploaded",
            });
            ResultWriter.Write(result, output, Console.Out, Console.Error, envelope: false);
            return 0;
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, Console.Error);
            return 1;
        }
        catch (Exception ex) when (CommandErrorBoundary.IsExpected(ex)
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // A block that timed out is reported too. Ctrl-C isn't caught, so it stops the command quietly.
            if (ex is OperationCanceledException)
            {
                TelemetryRecorder.RecordError(TelemetryErrorTypes.Transport);
            }
            else
            {
                TelemetryRecorder.RecordError(ex);
            }

            ErrorWriter.WriteMessage($"Asset upload failed: {TerminalText.Message(NetworkErrors.Describe(ex))}", Console.Error);
            return 1;
        }
    }

    private static string? ExtractAssetUploadUrl(string getAssetUploadUrlResponse)
    {
        using var doc = JsonDocument.Parse(getAssetUploadUrlResponse);
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("AssetUploadUrl", out var url) &&
            url.ValueKind == JsonValueKind.String)
        {
            return url.GetString();
        }

        return null;
    }

    /// <summary>
    /// Uploads <paramref name="filePath"/> to the supplied Azure Storage block blob SAS URL,
    /// staging the file in fixed-size blocks and committing the block list, including per-block
    /// retries.
    /// </summary>
    internal static async Task UploadBlockBlobAsync(
        HttpClient httpClient,
        string assetUploadUrl,
        string filePath,
        int bufferSize,
        CancellationToken cancellationToken)
    {
        const int maxRetries = 5;

        await using var fileStream = File.OpenRead(filePath);
        var buffer = new byte[bufferSize];
        var blockNum = 0;
        var base64BlockIds = new List<string>();

        var numBytesRead = await fileStream.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken);
        while (numBytesRead > 0)
        {
            string? base64BlockId = null;
            Exception? lastError = null;

            for (var numFailures = 0; numFailures < maxRetries; numFailures++)
            {
                try
                {
                    // Include numFailures in the blockId so we never attempt to reupload an existing blockId.
                    var blockId = $"{blockNum}_{numFailures}".PadLeft(15, '0');
                    base64BlockId = Convert.ToBase64String(Encoding.UTF8.GetBytes(blockId));

                    var uri = $"{assetUploadUrl}&comp=block&blockId={Uri.EscapeDataString(base64BlockId)}";
                    using var content = new ByteArrayContent(buffer, 0, numBytesRead);
                    using var response = await httpClient.PutAsync(uri, content, cancellationToken);
                    TelemetryRecorder.RecordResponseStatus((int)response.StatusCode);
                    response.EnsureSuccessStatusCode();

                    lastError = null;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lastError = ex;
                    base64BlockId = null;
                }
            }

            if (lastError != null || base64BlockId == null)
            {
                if (lastError is not null)
                {
                    TelemetryRecorder.RecordError(lastError);
                }

                throw new InvalidOperationException(
                    $"Failed to upload block {blockNum} after {maxRetries} retries. " +
                    $"Last error: {(lastError is null ? null : NetworkErrors.Describe(lastError))}",
                    lastError);
            }

            base64BlockIds.Add(base64BlockId);
            blockNum++;
            numBytesRead = await fileStream.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken);
        }

        var blockList = new StringBuilder();
        blockList.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        blockList.AppendLine("<BlockList>");
        foreach (var id in base64BlockIds)
        {
            blockList.AppendLine($"<Uncommitted>{id}</Uncommitted>");
        }

        blockList.AppendLine("</BlockList>");

        var blockListUri = $"{assetUploadUrl}&comp=blocklist";
        using var blockListContent = new StringContent(blockList.ToString(), Encoding.UTF8);
        blockListContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using var blockListResponse = await httpClient.PutAsync(blockListUri, blockListContent, cancellationToken);
        TelemetryRecorder.RecordResponseStatus((int)blockListResponse.StatusCode);
        blockListResponse.EnsureSuccessStatusCode();
    }
}
