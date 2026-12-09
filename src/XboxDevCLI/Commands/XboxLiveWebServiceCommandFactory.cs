// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.Commands.XboxLiveCommandSupport;

namespace XboxDevCLI.Commands;

/// <summary>
/// Builds <c>xbox xbl web-service</c>, which lists, gets, creates, updates, and deletes the seller's web
/// services, the identities a game's own services use to call XBOX services, and creates their certificates.
/// </summary>
internal static partial class XboxLiveWebServiceCommandFactory
{
    private const string WebServiceIdFormat = "A GUID, such as 11111111-2222-3333-4444-555555555555.";

    private const string BusinessPartnerNotFoundCode = "business_partner_not_found";

    private static readonly TableColumn[] Columns =
    [
        new("WEB SERVICE ID", Camel(nameof(XboxLiveWebService.WebServiceId)), 36),
        new("NAME", Camel(nameof(XboxLiveWebService.Name)), 40),
        new("BUSINESS PARTNER", Camel(nameof(XboxLiveWebService.BusinessPartnerId)), 36),
        new("TELEMETRY", Camel(nameof(XboxLiveWebService.TelemetryAccess)), 9),
        new("APP CHANNELS", Camel(nameof(XboxLiveWebService.AppChannelsAccess)), 12),
    ];

    // `list` writes a bare array; the collection name only names it in errors.
    private static readonly TableView ListTable = new("webServices", Columns);

    private static readonly TableView WebServiceTable = TableView.Record(Columns);

    public static Command Create(TestAccountCommandDependencies? dependencies = null, bool? windows = null)
    {
        dependencies ??= TestAccountCommandDependencies.Default;
        var webService = new Command(
            "web-service",
            "List, get, create, update, and delete the web services your own services use to call XBOX services, "
                + "and create their certificates");
        webService.Subcommands.Add(CreateList());
        webService.Subcommands.Add(CreateGet());
        webService.Subcommands.Add(CreateCreate());
        webService.Subcommands.Add(CreateUpdate());
        webService.Subcommands.Add(CreateDelete(dependencies));
        var certificate = new Command("certificate", "Create certificates that let your own service sign in as a web service");
        certificate.Subcommands.Add(CreateCertificateCreate(dependencies, windows ?? OperatingSystem.IsWindows()));
        webService.Subcommands.Add(certificate);
        return webService;
    }

    private static Command CreateList()
    {
        var seller = new XdtsSellerOption();
        var command = new Command("list", "List the seller's web services");
        seller.AddTo(command);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, async (client, sellerId) =>
            {
                string services;
                using (var progress = ListProgress.Start("Reading web services"))
                {
                    services = await client.ListWebServicesAsync(sellerId, cancellationToken, progress.PageRead);
                }

                Write(result, services);
                return 0;
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output: "A row per web service: its name, ID, and whether it has telemetry and app channels access. "
                + "--output json writes an array of the web services, by ID, each with its webServiceId, name, "
                + "businessPartnerId, the business partner it acts for, telemetryAccess, and appChannelsAccess.",
            Examples:
            [
                new("List the seller's web services", "xbox xbl web-service list"),
                new("List them as a table", "xbox xbl web-service list --output table"),
            ],
            Terminal: XboxLiveTerminalViews.WebServices,
            Table: ListTable));
    }

    private static Command CreateGet()
    {
        var seller = new XdtsSellerOption();
        var id = CreateWebServiceIdArgument("ID of the web service, as web-service list shows it.");
        var command = new Command("get", "Get one web service") { id };
        seller.AddTo(command);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ReadAsync(
                result,
                seller,
                "Reading the web service",
                async (client, sellerId) => (await client.GetWebServiceAsync(
                    sellerId, Guid.Parse(result.GetRequiredValue(id)), cancellationToken)).Body,
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output: "The web service's name, ID, business partner, and access. --output json writes the fields "
                + "web-service list writes for each.",
            Examples:
            [
                new("Get a web service", "xbox xbl web-service get 11111111-2222-3333-4444-555555555555"),
                new("Get it as a table", "xbox xbl web-service get 11111111-2222-3333-4444-555555555555 --output table"),
            ],
            Terminal: XboxLiveTerminalViews.WebService,
            Table: WebServiceTable));
    }

    private static Command CreateCreate()
    {
        var seller = new XdtsSellerOption();
        var name = new Option<string>("--name")
        {
            HelpName = "name",
            Description = "Name, 1 to 100 characters, such as the host your service runs on, without <, >, &, ', "
                + "or \".",
            Required = true,
        };
        var telemetry = new Option<bool>("--telemetry-access")
        {
            Description = "Let it read telemetry for every game of the seller.",
        };
        var appChannels = new Option<bool>("--app-channels-access")
        {
            Description = "Let it publish app channels to consoles, as a media provider.",
        };
        var businessPartner = BusinessPartnerLookup.CreateOption(
            "Business partner it acts for, by ID or name. Can't be changed later. Default: the seller's default "
            + "business partner.");
        var command = new Command("create", "Create a web service");
        seller.AddTo(command);
        command.Options.Add(name);
        command.Options.Add(telemetry);
        command.Options.Add(appChannels);
        command.Options.Add(businessPartner);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, async (client, sellerId) =>
            {
                string serviceName = result.GetRequiredValue(name);
                string shown = XboxPartnerCommandSupport.ForTerminal(serviceName);
                Guid? businessPartnerId = null;
                if (result.GetValue(businessPartner) is { } requested)
                {
                    if (await BusinessPartnerLookup.FindAsync(client, result, sellerId, requested, cancellationToken)
                        is not { } target)
                    {
                        return 1;
                    }

                    BusinessPartnerLookup.WriteFound(target);
                    businessPartnerId = target.Id;
                }

                return await ChangeAsync(
                    result,
                    new Change(
                        $"Creating web service '{shown}'",
                        "no web service was created",
                        $"whether web service '{shown}' was created",
                        "Before you create it again, check with: "
                            + CheckCommand(result, sellerId, "xbl", "web-service", "list")),
                    (correlationId, onSending) => client.CreateWebServiceAsync(
                        sellerId, serviceName, result.GetValue(telemetry), result.GetValue(appChannels),
                        businessPartnerId, correlationId, cancellationToken, onSending),
                    service => $"Created web service {service.WebServiceId:D} "
                        + $"({XboxPartnerCommandSupport.ForTerminal(service.Name)}).",
                    cancellationToken,
                    explain: exception =>
                        TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code")
                            == BusinessPartnerNotFoundCode
                            ? "To see the seller's business partners, run: "
                                + CheckCommand(result, sellerId, "xbl", "business-partner", "list")
                            : null);
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Creates it for the business partner --business-partner names, or the seller's default "
                + "business partner. Its business partner can't be changed later.",
            Output: "The web service it created, with its ID, then its business partner and access. --output json "
                + "writes the new web service as web-service get does.",
            Examples:
            [
                new("Create a web service", "xbox xbl web-service create --name \"Nod Arena matchmaker\" --seller-id 1234567"),
                new("Create one that can read the seller's game telemetry", "xbox xbl web-service create --name stats.nodpublishers.com --telemetry-access --seller-id 1234567"),
                new("Create one for another business partner", "xbox xbl web-service create --name \"Nod Arena matchmaker\" --business-partner \"Nod Arena services\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.WebServiceChanged("Created"),
            Table: WebServiceTable));
    }

    private static Command CreateUpdate()
    {
        var seller = new XdtsSellerOption();
        var id = CreateWebServiceIdArgument("ID of the web service to change.");
        var name = new Option<string?>("--name")
        {
            HelpName = "name",
            Description = "New name, 1 to 100 characters, without <, >, &, ', or \".",
        };
        var telemetry = new Option<bool?>("--telemetry-access")
        {
            HelpName = "true|false",
            Description = "true to let it read telemetry for every game of the seller, false to stop it. Default: "
                + "unchanged.",
        };
        var appChannels = new Option<bool?>("--app-channels-access")
        {
            HelpName = "true|false",
            Description = "true to let it publish app channels to consoles, false to stop it. Default: unchanged.",
        };
        var command = new Command("update", "Rename a web service, or change its access") { id };
        seller.AddTo(command);
        command.Options.Add(name);
        command.Options.Add(telemetry);
        command.Options.Add(appChannels);
        command.Validators.Add(result =>
        {
            if (result.GetResult(name) is null && result.GetResult(telemetry) is null
                && result.GetResult(appChannels) is null)
            {
                result.AddError("Pass at least one change: --name, --telemetry-access, or --app-channels-access.");
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, (client, sellerId) =>
            {
                Guid webServiceId = Guid.Parse(result.GetRequiredValue(id));
                return ChangeAsync(
                    result,
                    new Change(
                        $"Updating web service {webServiceId:D}",
                        $"web service {webServiceId:D} wasn't changed",
                        $"whether web service {webServiceId:D} was changed",
                        "Check it, and run the update again if it doesn't show the change: "
                            + CheckCommand(result, sellerId, "xbl", "web-service", "get", webServiceId.ToString("D"))),
                    (correlationId, onSending) => client.UpdateWebServiceAsync(
                        sellerId, webServiceId, result.GetValue(name), result.GetValue(telemetry),
                        result.GetValue(appChannels), correlationId, cancellationToken, onSending),
                    service => $"Updated web service {service.WebServiceId:D}.",
                    cancellationToken);
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Output: "The web service it updated, then its business partner and access. --output json writes the web "
                + "service after the change, as web-service get does.",
            Examples:
            [
                new("Rename a web service", "xbox xbl web-service update 11111111-2222-3333-4444-555555555555 --name \"Nod Arena matchmaker EU\" --seller-id 1234567"),
                new("Stop it reading telemetry", "xbox xbl web-service update 11111111-2222-3333-4444-555555555555 --telemetry-access false --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Changed."),
                new(1, "Not changed: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.WebServiceChanged("Updated"),
            Table: WebServiceTable));
    }

    private static Command CreateDelete(TestAccountCommandDependencies dependencies)
    {
        var seller = new XdtsSellerOption();
        var id = CreateWebServiceIdArgument("ID of the web service to delete.");
        var confirm = CreateConfirmOption("Delete without asking first.");
        var command = new Command("delete", "Delete a web service") { id };
        seller.AddTo(command);
        command.Options.Add(confirm);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, (client, sellerId) =>
            {
                Guid webServiceId = Guid.Parse(result.GetRequiredValue(id));
                return ChangeAsync(
                    result,
                    new Change(
                        $"Deleting web service {webServiceId:D}",
                        $"web service {webServiceId:D} wasn't deleted",
                        $"whether web service {webServiceId:D} was deleted",
                        "Check with: "
                            + CheckCommand(result, sellerId, "xbl", "web-service", "get", webServiceId.ToString("D"))
                            + Environment.NewLine + "A web_service_not_found error means it was deleted."),
                    (correlationId, onSending) => client.DeleteWebServiceAsync(
                        sellerId, webServiceId, correlationId, cancellationToken, onSending),
                    service => $"Deleted web service {service.WebServiceId:D} "
                        + $"({XboxPartnerCommandSupport.ForTerminal(service.Name)}).",
                    cancellationToken,
                    async () =>
                    {
                        XboxLiveWebService service;
                        using (RequestProgress.Start("Reading the web service"))
                        {
                            service = (await client.GetWebServiceAsync(sellerId, webServiceId, cancellationToken)).Value;
                        }

                        string name = XboxPartnerCommandSupport.ForTerminal(service.Name);
                        var log = StepLog.Start();
                        log.Write(StatusRow.Done(
                            "Web service",
                            Line.Plain(name).In(StyleNames.GridValueSubject),
                            Line.Join([Line.Plain(webServiceId.ToString("D")), Seller(sellerId)])));
                        log.Write(StatusRow.Field("Partner ID", $"{service.BusinessPartnerId:D}"));
                        bool confirmed = IsConfirmed(result, confirm);
                        return await ChangeSteps.ConfirmAsync(
                            confirmed,
                            dependencies.Prompt,
                            [
                                StatusRow.Warning(
                                    "Delete",
                                    "Can't be undone",
                                    "Deleting the service takes away none of its access: certificates created for it "
                                        + "keep working, with that access, until they expire"),
                                StatusRow.Warning(
                                    "Games",
                                    "Fail validation",
                                    "A game whose access policies name the service fails its next configuration "
                                        + "validation until you remove the service from them"),
                                // With --confirm, the delete goes ahead, so there's no choice left to offer.
                                .. confirmed
                                    ? []
                                    : new[]
                                    {
                                        StatusRow.Info("Instead", "Keep the service", "Take away its access instead"),
                                        Note("Remove the service from your games' access policies. Access is revoked "
                                            + "in the background; deleting the service stops that revocation."),
                                        Note("To turn off its telemetry and app channels access, run:"),
                                        Note(SellerCommand(
                                            result, sellerId, "xbl", "web-service", "update", webServiceId.ToString("D"),
                                            "--telemetry-access", "false", "--app-channels-access", "false")),
                                    },
                            ],
                            ChangeSteps.Question("Delete", name),
                            "Nothing was deleted.",
                            cancellationToken);
                    });
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Can't be undone, and takes away none of the web service's access: its certificates keep "
                + "working until they expire, about 18 months after they're created. To stop using a web service, "
                + "keep it: remove it from your games' access policies, and turn off its access with xbox xbl "
                + "web-service update.",
            Output: "The web service it deleted, then its business partner and access as they were. --output json "
                + "writes the web service as it was, as web-service get does.",
            Examples:
            [
                new("Delete a web service", "xbox xbl web-service delete 11111111-2222-3333-4444-555555555555 --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Deleted."),
                new(1, "Not deleted: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.WebServiceChanged("Deleted"),
            Table: WebServiceTable));
    }

    // Guidance under the rows, aligned with their values.
    private static StatusRow Note(string text) => StatusRow.Field(string.Empty, Line.Styled(text, StyleNames.GridDetail));

    private static Argument<string> CreateWebServiceIdArgument(string description)
    {
        var argument = new Argument<string>("web-service-id") { Description = description };
        argument.Validators.Add(ValidateGuid(id => $"Invalid web service ID '{id}'. {WebServiceIdFormat}"));
        return argument;
    }
}
