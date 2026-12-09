// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.Commands.XboxLiveCommandSupport;

namespace XboxDevCLI.Commands;

/// <summary>
/// Builds <c>xbox xbl business-partner</c>, which lists, gets, creates, and renames a seller account's business
/// partners: the identities that own its relying parties and web services.
/// </summary>
internal static class BusinessPartnerCommandFactory
{
    private const string RecordOutput = "businessPartnerId, name, type, and isDefault";

    private const string ReadPermission =
        "Needs Partner Center's Relying parties Read or Business partners Read permission.";

    private const string WriteDetails =
        "xbox xbl config publish --scope account makes the account's draft live. Needs Partner Center's Relying "
        + "parties Write or Business partners Write permission.";

    // Least privileged first, the order Partner Center offers them in.
    private static readonly string[] Types = ["Partner", "LegacyPartner", "LegacyAnonymized", "Legacy", "Internal"];

    private static readonly TableColumn[] Columns =
    [
        new("ID", Camel(nameof(XboxLiveBusinessPartner.BusinessPartnerId)), 36),
        new("NAME", Camel(nameof(XboxLiveBusinessPartner.Name)), 60),
        new("TYPE", Camel(nameof(XboxLiveBusinessPartner.Type)), 16),
        new("DEFAULT", Camel(nameof(XboxLiveBusinessPartner.IsDefault)), 7),
    ];

    // `list` writes a bare array; the collection name only names it in errors.
    private static readonly TableView ListTable = new("businessPartners", Columns);

    private static readonly TableView RecordTable = TableView.Record(Columns);

    public static Command Create(XboxPartnerJobDependencies? dependencies = null)
    {
        var businessPartner = new Command(
            "business-partner",
            "List, get, create, and save business partners, which own a seller account's relying parties and web services");
        businessPartner.Subcommands.Add(CreateList());
        businessPartner.Subcommands.Add(CreateGet());
        businessPartner.Subcommands.Add(CreateCreate(dependencies ?? XboxPartnerJobDependencies.Default));
        businessPartner.Subcommands.Add(CreateSave());
        return businessPartner;
    }

    private static Command CreateList()
    {
        var seller = new XdtsSellerOption();
        var command = new Command("list", "List a seller account's business partners");
        seller.AddTo(command);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ReadAsync(
                result,
                seller,
                "Reading business partners",
                (client, sellerId) => client.ListBusinessPartnersAsync(sellerId, cancellationToken),
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Details: ReadPermission,
            Output: "A row per business partner: its name, type, whether it's the default, and its ID. --output json "
                + "writes an array of the business partners in the account's draft, the default one first, or none "
                + "until the account has a relying party. Each has its " + RecordOutput + ".",
            Examples:
            [
                new("List the account's business partners", "xbox xbl business-partner list"),
                new("List them as a table", "xbox xbl business-partner list --output table"),
            ],
            Terminal: XboxLiveTerminalViews.BusinessPartners,
            Table: ListTable));
    }

    private static Command CreateGet()
    {
        var seller = new XdtsSellerOption();
        var businessPartner = CreateBusinessPartnerArgument();
        var command = new Command("get", "Get one business partner");
        command.Arguments.Add(businessPartner);
        seller.AddTo(command);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, async (client, sellerId) =>
            {
                if (await BusinessPartnerLookup.FindAsync(
                    client, result, sellerId, result.GetRequiredValue(businessPartner), cancellationToken) is not { } target)
                {
                    return 1;
                }

                string body;
                using (RequestProgress.Start("Reading the business partner"))
                {
                    body = (await client.GetBusinessPartnerAsync(sellerId, target.Id, cancellationToken)).Body;
                }

                Write(result, body);
                return 0;
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Details: ReadPermission,
            Output: "The business partner's name, ID, type, and whether it's the default. --output json writes the "
                + "business partner in the account's draft: its " + RecordOutput + ".",
            Examples:
            [
                new("Get a business partner", "xbox xbl business-partner get 11111111-2222-3333-4444-555555555555"),
                new("Get a business partner by its name", "xbox xbl business-partner get \"Nod Arena services\""),
                new("Get it as a table", "xbox xbl business-partner get 11111111-2222-3333-4444-555555555555 --output table"),
            ],
            Terminal: XboxLiveTerminalViews.BusinessPartner,
            Table: RecordTable));
    }

    private static Command CreateCreate(XboxPartnerJobDependencies dependencies)
    {
        var seller = new XdtsSellerOption();
        var name = CreateNameOption("Name of the business partner.");
        var type = new Option<string?>("--type")
        {
            HelpName = "type",
            Description = "A type this account's business partners already have: Partner, LegacyPartner, "
                + "LegacyAnonymized, Legacy, or Internal, from least to most privileged. Default: the least privileged of those.",
        };
        type.AcceptOnlyFromAmong(Types);
        var confirm = CreateConfirmOption("Create without asking first.");
        var command = new Command("create", "Create a business partner in the account's draft");
        seller.AddTo(command);
        command.Options.Add(name);
        command.Options.Add(type);
        command.Options.Add(confirm);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, (client, sellerId) =>
            {
                string businessPartner = result.GetRequiredValue(name).Trim();
                string shown = XboxPartnerCommandSupport.ForTerminal(businessPartner);
                string? partnerType = result.GetValue(type);
                var request = new XboxLiveCreateBusinessPartnerRequest(sellerId, businessPartner, partnerType);
                return ChangeAsync(
                    result,
                    new Change(
                        $"Creating business partner '{shown}'",
                        "no business partner was created",
                        $"whether business partner '{shown}' was created",
                        $"Check with: {CheckCommand(result, sellerId, "xbl", "business-partner", "list")}. "
                            + "Don't run the create again until you've checked: another create adds a second business "
                            + "partner."),
                    (correlationId, onSending) =>
                        client.CreateBusinessPartnerAsync(request, correlationId, cancellationToken, onSending),
                    _ => string.Empty,
                    cancellationToken,
                    () => ChangeSteps.ConfirmAsync(
                        IsConfirmed(result, confirm),
                        dependencies.Prompt,
                        [
                            StatusRow.Done(
                                "Business partner",
                                Line.Plain(shown).In(StyleNames.GridValueSubject),
                                Line.Join(["Account draft", Seller(sellerId)])),
                            StatusRow.Done(
                                "Type",
                                partnerType ?? "Least privileged",
                                partnerType is null ? "Of the types the account's business partners have" : null),
                            StatusRow.Warning(
                                "Create", "Can't be undone", "It can't be deleted, and its type can't be changed"),
                        ],
                        ChangeSteps.Question("Create", shown),
                        "No business partner was created.",
                        cancellationToken),
                    exception => TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code")
                        is "no_business_partners"
                        ? "Run 'xbox xbl relying-party create' to create the account's first relying party."
                        : null,
                    next: Saved(result, sellerId));
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Nobody can delete a business partner or change its type, which decides the claims its relying "
                + "parties can carry. " + WriteDetails,
            Output: "The business partner it created, then its ID, type, and whether it's the default. --output json "
                + "writes the business partner as business-partner get does.",
            Examples:
            [
                new("Create a business partner", "xbox xbl business-partner create --name \"Nod Arena services\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.BusinessPartnerChanged("Created"),
            Table: RecordTable));
    }

    private static Command CreateSave()
    {
        var seller = new XdtsSellerOption();
        var target = CreateBusinessPartnerArgument();
        var name = CreateNameOption("New name, the only setting a business partner can change.");
        var command = new Command("save", "Rename a business partner in the account's draft");
        command.Arguments.Add(target);
        seller.AddTo(command);
        command.Options.Add(name);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, async (client, sellerId) =>
            {
                if (await BusinessPartnerLookup.FindAsync(
                    client, result, sellerId, result.GetRequiredValue(target), cancellationToken) is not { } found)
                {
                    return 1;
                }

                BusinessPartnerLookup.WriteFound(found);
                Guid businessPartner = found.Id;
                var request = new XboxLiveUpdateBusinessPartnerRequest(
                    sellerId, businessPartner, result.GetRequiredValue(name).Trim());
                return await ChangeAsync(
                    result,
                    new Change(
                        $"Saving business partner {businessPartner:D}",
                        $"business partner {businessPartner:D} wasn't renamed",
                        $"whether business partner {businessPartner:D} was renamed",
                        "Check with: "
                            + CheckCommand(result, sellerId, "xbl", "business-partner", "get", businessPartner.ToString("D"))
                            + ". Running the same save again is safe."),
                    (correlationId, onSending) =>
                        client.UpdateBusinessPartnerAsync(request, correlationId, cancellationToken, onSending),
                    _ => string.Empty,
                    cancellationToken,
                    next: Saved(result, sellerId));
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: WriteDetails,
            Output: "The business partner it saved, then its ID, type, and whether it's the default. --output json "
                + "writes the business partner as business-partner get does.",
            Examples:
            [
                new("Rename a business partner", "xbox xbl business-partner save 11111111-2222-3333-4444-555555555555 --name \"Nod Arena services\" --seller-id 1234567"),
                new("Rename a business partner, finding it by its current name", "xbox xbl business-partner save \"Nod Arena services\" --name \"Nod Arena backend\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Saved."),
                new(1, "Not saved: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.BusinessPartnerChanged("Saved"),
            Table: RecordTable));
    }

    private static Argument<string> CreateBusinessPartnerArgument()
    {
        var businessPartner = new Argument<string>("business-partner")
        {
            Description = "ID or name of the business partner, as business-partner list shows it.",
        };
        businessPartner.Validators.Add(BusinessPartnerLookup.ValidateNotEmpty("The business partner"));
        return businessPartner;
    }

    private static Option<string> CreateNameOption(string description)
    {
        var option = new Option<string>("--name") { HelpName = "text", Description = description, Required = true };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
            {
                result.AddError("Invalid --name: it can't be empty.");
            }
        });
        return option;
    }
}
