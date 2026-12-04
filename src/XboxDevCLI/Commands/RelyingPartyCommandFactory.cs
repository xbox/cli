// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;
using static XboxDevCLI.Commands.XboxLiveCommandSupport;

namespace XboxDevCLI.Commands;

/// <summary>
/// Builds <c>xbox xbl relying-party</c>, which lists, gets, creates, and saves a seller account's relying parties:
/// the audiences of the tokens XBOX services issue a game for its web services.
/// </summary>
internal static class RelyingPartyCommandFactory
{
    private const string RecordOutput =
        "name; fileName, its document in the account's configuration; businessPartnerId; lifetimeInHours; "
        + "encryptionType, null until its settings are saved; jkuEnabled; claims; and encryptionCertificate";

    private const string ReadPermission = "Needs Partner Center's Relying parties Read permission.";

    private const string WritePermission = "Needs Partner Center's Relying parties Write permission.";

    private const string PublishNote = "xbox xbl config publish --scope account makes the account's draft live.";

    private const string NameDescription =
        "Name of the relying party, such as rp://api.nodpublishers.com/. rp:// and the trailing / are optional.";

    private static readonly TableColumn[] Columns =
    [
        new("NAME", Camel(nameof(XboxLiveRelyingParty.Name)), 60),
        new("BUSINESS PARTNER ID", Camel(nameof(XboxLiveRelyingParty.BusinessPartnerId)), 36),
        new("LIFETIME HOURS", Camel(nameof(XboxLiveRelyingParty.LifetimeInHours)), 14),
        new(
            "CERTIFICATE EXPIRES",
            $"{Camel(nameof(XboxLiveRelyingParty.EncryptionCertificate))}.{Camel(nameof(XboxLiveRelyingPartyCertificate.NotAfter))}",
            19,
            Transform: ExpiryDate),
    ];

    // `list` writes a bare array; the collection name only names it in errors.
    private static readonly TableView ListTable = new("relyingParties", Columns);

    private static readonly TableView RecordTable = TableView.Record(Columns);

    public static Command Create(XboxPartnerJobDependencies? dependencies = null)
    {
        var relyingParty = new Command(
            "relying-party",
            "List, get, create, and save relying parties, which set the tokens XBOX services issue for your web services");
        relyingParty.Subcommands.Add(CreateList());
        relyingParty.Subcommands.Add(CreateGet());
        relyingParty.Subcommands.Add(CreateCreate(dependencies ?? XboxPartnerJobDependencies.Default));
        relyingParty.Subcommands.Add(CreateSave());
        return relyingParty;
    }

    private static Command CreateList()
    {
        var seller = new XdtsSellerOption();
        var command = new Command("list", "List a seller account's relying parties");
        seller.AddTo(command);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ReadAsync(
                result,
                seller,
                "Reading relying parties",
                (client, sellerId) => client.ListRelyingPartiesAsync(sellerId, cancellationToken),
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Details: ReadPermission,
            Output: "A row per relying party: its name, token lifetime, when its certificate expires, and its business "
                + "partner. --output json writes an array of the relying parties in the account's draft, by name. "
                + "Each has its " + RecordOutput + ".",
            Examples:
            [
                new("List the account's relying parties", "xbox xbl relying-party list"),
                new("List them as a table", "xbox xbl relying-party list --output table"),
            ],
            Terminal: XboxLiveTerminalViews.RelyingParties,
            Table: ListTable));
    }

    private static Command CreateGet()
    {
        var seller = new XdtsSellerOption();
        var name = CreateNameArgument(NameDescription);
        var command = new Command("get", "Get one relying party");
        command.Arguments.Add(name);
        seller.AddTo(command);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ReadAsync(
                result,
                seller,
                "Reading the relying party",
                async (client, sellerId) => (await client.GetRelyingPartyAsync(
                    sellerId, result.GetRequiredValue(name).Trim(), cancellationToken)).Body,
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Details: ReadPermission,
            Output: "The relying party's name, business partner, token lifetime, encryption, JKU setting, certificate, "
                + "and a row for each claim. --output json writes the relying party in the account's draft: its "
                + RecordOutput + ".",
            Examples:
            [
                new("Get a relying party", "xbox xbl relying-party get rp://api.nodpublishers.com/"),
                new("Get it by host name, as a table", "xbox xbl relying-party get api.nodpublishers.com --output table"),
            ],
            Terminal: XboxLiveTerminalViews.RelyingParty,
            Table: RecordTable));
    }

    private static Command CreateCreate(XboxPartnerJobDependencies dependencies)
    {
        var seller = new XdtsSellerOption();
        var name = CreateNameArgument(
            "Name, the audience of its tokens: a host name such as api.nodpublishers.com, which becomes "
            + "rp://api.nodpublishers.com/.");
        var certificateFile = CreateCertificateFileOption(
            "Public certificate (.cer), DER or PEM, to encrypt its tokens to. A file holding a private key is "
            + "refused.");
        certificateFile.Required = true;
        var businessPartner = new Option<string?>("--business-partner-id")
        {
            HelpName = "id",
            Description = "Business partner that owns it, as business-partner list shows it. It can't be changed "
                + "later. Default: the account's only one, or a prompt when it has more.",
        };
        businessPartner.Validators.Add(ValidateGuid(id =>
            $"Invalid --business-partner-id '{id}': it must be a GUID, such as 11111111-2222-3333-4444-555555555555."));
        var lifetime = CreateLifetimeOption(" Default: 16.");
        var jku = CreateJkuOption(" Default: true.");
        var claims = CreateClaimOption(
            "--claim",
            "A claim its tokens carry. Default: its business partner type's default claims, which stderr lists.");
        var confirm = CreateConfirmOption("Create without asking first.");
        var command = new Command("create", "Create a relying party, and save its settings to the account's draft");
        command.Arguments.Add(name);
        seller.AddTo(command);
        command.Options.Add(certificateFile);
        command.Options.Add(businessPartner);
        command.Options.Add(lifetime);
        command.Options.Add(jku);
        command.Options.Add(claims);
        command.Options.Add(confirm);
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, async (client, sellerId) =>
            {
                RelyingPartyCertificate certificate = ReadCertificate(result.GetRequiredValue(certificateFile)!);
                string relyingParty = CompleteName(result.GetRequiredValue(name));
                string shown = XboxPartnerCommandSupport.ForTerminal(relyingParty);
                string[]? requestedClaims = ReadClaims(result, claims);
                bool confirmed = IsConfirmed(result, confirm);
                TerminalPrompt prompt = dependencies.Prompt;
                Guid? requested = result.GetValue(businessPartner) is { } id ? Guid.Parse(id) : null;
                Owner? owner = await ChooseOwnerAsync(
                    client, sellerId, requested, confirmed, prompt, cancellationToken);
                if (owner is null)
                {
                    return 1;
                }

                var request = new XboxLiveCreateRelyingPartyRequest(
                    sellerId,
                    relyingParty,
                    certificate.Base64,
                    owner.Id,
                    result.GetValue(lifetime),
                    result.GetValue(jku),
                    requestedClaims);
                return await ChangeAsync(
                    result,
                    new Change(
                        $"Creating relying party {shown}",
                        "no relying party was created",
                        $"whether relying party {shown} was created",
                        $"Check with: {CheckCommand(result, sellerId, relyingParty)}. Running the same create again "
                            + "is safe: it saves nothing over a relying party whose settings are saved."),
                    (correlationId, onSending) =>
                        client.CreateRelyingPartyAsync(request, correlationId, cancellationToken, onSending),
                    created => requestedClaims is null
                        ? string.Join(Environment.NewLine, [DefaultClaims(created, shown), .. Warnings(created)])
                        : string.Join(Environment.NewLine, Warnings(created)),
                    cancellationToken,
                    () => ChangeSteps.ConfirmAsync(
                        confirmed,
                        prompt,
                        [
                            StatusRow.Done(
                                "Relying party",
                                Line.Plain(shown).In(StyleNames.GridValueSubject),
                                Line.Join(["Account draft", Seller(sellerId)])),
                            StatusRow.Done("Owner", owner.Name, owner.Detail),
                            StatusRow.Done(
                                "Encrypt to",
                                certificate.Subject,
                                Line.Join([
                                    $"thumbprint {certificate.Thumbprint}",
                                    "expires " + certificate.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                ])),
                            StatusRow.Warning(
                                "Create",
                                "Can't be undone",
                                "Its name is unique across XBOX services: nobody can rename, delete, or reuse it, and "
                                    + "its business partner can't be changed"),
                        ],
                        ChangeSteps.Question("Create", shown),
                        "No relying party was created.",
                        cancellationToken),
                    exception => TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") switch
                    {
                        "relying_party_exists" =>
                            "To change its settings, run 'xbox xbl relying-party save'. If its settings were never "
                            + "saved, create it again with that business partner's ID as --business-partner-id.",
                        "relying_party_settings_not_saved" =>
                            "To save them, run 'xbox xbl relying-party create' again with the same name and business "
                            + "partner. If the error lists validation messages, change the settings they name first.",
                        _ => null,
                    },
                    next: Saved(result, sellerId));
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Registers the name across XBOX services at once, before you publish: nobody can rename, delete, "
                + "or reuse it, and its business partner can't be changed. "
                + PublishNote + " " + WritePermission,
            Output: "The relying party it created, then its settings. --output json writes the relying party as "
                + "relying-party get does.",
            Examples:
            [
                new("Create a relying party with tokens encrypted to rp.cer", "xbox xbl relying-party create api.nodpublishers.com --certificate-file rp.cer --seller-id 1234567"),
                new("Create one for another business partner, with 4-hour tokens", "xbox xbl relying-party create api.nodpublishers.com --certificate-file rp.cer --business-partner-id 11111111-2222-3333-4444-555555555555 --lifetime-hours 4 --seller-id 1234567"),
                new("Create one whose tokens carry only the ptx and gtg claims", "xbox xbl relying-party create api.nodpublishers.com --certificate-file rp.cer --claim ptx --claim gtg --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent. With relying_party_settings_not_saved, the name was registered without its settings."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.RelyingPartyChanged("Created"),
            Table: RecordTable));
    }

    /// <summary>
    /// Decides which business partner owns a new relying party. A requested one is sent as is, without reading the
    /// business partners, so creating needs only the Write permission. Otherwise the only one is used, and none
    /// means the service creates the default one. With more than one, a terminal picks one, and anything else
    /// fails, because a relying party's business partner can't be changed.
    /// </summary>
    private static async Task<Owner?> ChooseOwnerAsync(
        XboxPartnerClient client,
        long? sellerId,
        Guid? requested,
        bool confirmed,
        TerminalPrompt prompt,
        CancellationToken cancellationToken)
    {
        if (requested is { } requestedId)
        {
            return new Owner(requestedId, $"Business partner {requestedId:D}", null);
        }

        string body;
        using (RequestProgress.Start("Reading business partners"))
        {
            body = await client.ListBusinessPartnersAsync(sellerId, cancellationToken);
        }

        XboxLiveBusinessPartner[] partners =
            JsonSerializer.Deserialize<XboxLiveBusinessPartner[]>(body, JsonSerializerOptions.Web) ?? [];
        if (partners.Length == 0)
        {
            return new Owner(null, "New default business partner", "The account's first");
        }

        if (partners.Length == 1)
        {
            return OwnerOf(partners[0]);
        }

        var log = StepLog.Start();
        if (confirmed || !prompt.IsInteractive)
        {
            log.Write(StatusRow.Failed(
                "Choose",
                "Not chosen",
                (sellerId is { } id ? $"Seller {id.ToString(CultureInfo.InvariantCulture)}" : "Your seller account")
                    + $" has {partners.Length} business partners"));
            WritePartners(log, partners, numbered: false);
            log.Note("Choose the one that owns the relying party with --business-partner-id. It can't be changed later.");
            TelemetryRecorder.RecordError(TelemetryErrorTypes.Usage);
            return null;
        }

        log.Write(StatusRow.Info("Choose", "Business partner", "It can't be changed later"));
        WritePartners(log, partners, numbered: true);
        while (true)
        {
            string? answer = (await prompt.AskAsync(
                log,
                "Which business partner owns it?",
                FormattableString.Invariant($"[1-{partners.Length}]"),
                cancellationToken,
                "Choose").ConfigureAwait(false))?.Trim();
            if (string.IsNullOrEmpty(answer))
            {
                log.Write(StatusRow.Failed("Choose", "Canceled", "No relying party was created"));
                TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
                return null;
            }

            if (int.TryParse(answer, NumberStyles.None, CultureInfo.InvariantCulture, out int choice)
                && choice >= 1
                && choice <= partners.Length)
            {
                return OwnerOf(partners[choice - 1]);
            }

            log.Note(FormattableString.Invariant($"Enter a number from 1 to {partners.Length}, or press Enter to cancel."));
        }
    }

    private static void WritePartners(StepLog log, XboxLiveBusinessPartner[] partners, bool numbered)
    {
        for (int index = 0; index < partners.Length; index++)
        {
            XboxLiveBusinessPartner partner = partners[index];
            string name = string.IsNullOrWhiteSpace(partner.Name) ? "(no name)" : partner.Name;
            string detail = string.Join(
                "  ",
                new[] { partner.BusinessPartnerId, partner.Type, partner.IsDefault == true ? "Default" : null }
                    .Where(part => !string.IsNullOrEmpty(part)));
            log.Write(StatusRow.Field(
                string.Empty,
                numbered ? FormattableString.Invariant($"{index + 1}. {name}") : name,
                detail));
        }
    }

    // The service gives a relying party without a business partner ID to the default one.
    private static Owner OwnerOf(XboxLiveBusinessPartner partner)
    {
        string id = partner.BusinessPartnerId ?? string.Empty;
        return new(
            partner.IsDefault == true ? null : Guid.Parse(partner.BusinessPartnerId!),
            string.IsNullOrWhiteSpace(partner.Name) ? $"Business partner {id}" : partner.Name,
            string.IsNullOrWhiteSpace(partner.Name) ? null : id);
    }

    /// <summary>
    /// The business partner a new relying party is created for, and how the confirmation names it: its name, or its
    /// ID when it has none, with its ID beside a name.
    /// </summary>
    private sealed record Owner(Guid? Id, Line Name, Line? Detail);

    private static Command CreateSave()
    {
        var seller = new XdtsSellerOption();
        var name = CreateNameArgument(NameDescription);
        var certificateFile = CreateCertificateFileOption(
            "New public certificate (.cer), DER or PEM, to encrypt its tokens to. A file holding a private key is "
            + "refused.");
        var lifetime = CreateLifetimeOption(string.Empty);
        var jku = CreateJkuOption(" Default: unchanged.");
        var addClaims = CreateClaimOption("--add-claim", "A claim to add, keeping the others.");
        var removeClaims = CreateClaimOption("--remove-claim", string.Empty);
        removeClaims.Description = "A claim to remove, keeping the others, named as for --add-claim. The claims every "
            + "relying party carries, such as agg (Age group), can't be removed.";
        var command = new Command("save", "Save changes to a relying party's settings in the account's draft");
        command.Arguments.Add(name);
        seller.AddTo(command);
        command.Options.Add(certificateFile);
        command.Options.Add(lifetime);
        command.Options.Add(jku);
        command.Options.Add(addClaims);
        command.Options.Add(removeClaims);
        command.Validators.Add(commandResult =>
        {
            if (new Option[] { certificateFile, lifetime, jku, addClaims, removeClaims }
                .All(option => commandResult.GetResult(option) is null))
            {
                commandResult.AddError(
                    "Pass --certificate-file, --lifetime-hours, --jku-enabled, --add-claim, or --remove-claim: "
                    + "there's nothing to change.");
                return;
            }

            if (commandResult.GetResult(removeClaims) is { } removed)
            {
                var addedUris = (commandResult.GetResult(addClaims)?.Tokens ?? [])
                    .Select(token => RelyingPartyClaims.Resolve(token.Value))
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var token in removed.Tokens)
                {
                    if (RelyingPartyClaims.Resolve(token.Value) is not { } uri)
                    {
                        continue;
                    }

                    if (RelyingPartyClaims.Mandatory(uri) is { } claim)
                    {
                        commandResult.AddError(
                            $"Every relying party carries the {claim.Name} ({claim.ShortName}) claim, so it can't be "
                            + "removed.");
                        return;
                    }

                    if (addedUris.Contains(uri))
                    {
                        commandResult.AddError(
                            $"--add-claim and --remove-claim both name '{TerminalText.SingleLine(token.Value)}'. "
                            + "Pass each claim to only one of them.");
                        return;
                    }
                }
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            RunAsync(result, seller, async (client, sellerId) =>
            {
                RelyingPartyCertificate? certificate = result.GetValue(certificateFile) is { } path
                    ? ReadCertificate(path)
                    : null;
                string relyingParty = result.GetRequiredValue(name).Trim();
                string shown = XboxPartnerCommandSupport.ForTerminal(relyingParty);
                var request = new XboxLiveUpdateRelyingPartyRequest(
                    sellerId,
                    relyingParty,
                    certificate?.Base64,
                    result.GetValue(lifetime),
                    result.GetValue(jku),
                    AddClaims: ReadClaims(result, addClaims),
                    RemoveClaims: ReadClaims(result, removeClaims));
                return await ChangeAsync(
                    result,
                    new Change(
                        $"Saving relying party {shown}",
                        $"relying party {shown} wasn't changed",
                        $"whether relying party {shown} was changed",
                        $"Check with: {CheckCommand(result, sellerId, relyingParty)}. Running the same save again is "
                            + "safe."),
                    (correlationId, onSending) =>
                        client.UpdateRelyingPartyAsync(request, correlationId, cancellationToken, onSending),
                    saved => string.Join(Environment.NewLine, Warnings(saved)),
                    cancellationToken,
                    next: Saved(result, sellerId));
            }, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Keeps whatever you don't pass. " + PublishNote + " " + WritePermission,
            Output: "The relying party it saved, then its settings. --output json writes the relying party as "
                + "relying-party get does.",
            Examples:
            [
                new("Make its tokens last 4 hours", "xbox xbl relying-party save rp://api.nodpublishers.com/ --lifetime-hours 4 --seller-id 1234567"),
                new("Replace its certificate", "xbox xbl relying-party save rp://api.nodpublishers.com/ --certificate-file rp-2028.cer --seller-id 1234567"),
                new("Add the ptx claim and remove upi", "xbox xbl relying-party save rp://api.nodpublishers.com/ --add-claim ptx --remove-claim upi --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Saved."),
                new(1, "Not saved: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: XboxLiveTerminalViews.RelyingPartyChanged("Saved"),
            Table: RecordTable));
    }

    private static string CheckCommand(ParseResult result, long? sellerId, string relyingParty) =>
        XboxLiveCommandSupport.CheckCommand(
            result, sellerId, "xbl", "relying-party", "get", ShellQuoting.Quote(relyingParty));

    /// <summary>
    /// Names the claims a create without --claim was given by default, from the created relying party, leaving out
    /// the ones every relying party carries.
    /// </summary>
    private static string DefaultClaims(XboxLiveRelyingParty relyingParty, string shown)
    {
        string[] defaults = (relyingParty.Claims ?? [])
            .Where(uri => RelyingPartyClaims.Mandatory(uri) is null)
            .Select(uri => RelyingPartyClaims.ByUri.TryGetValue(uri, out var claim) ? claim.ShortName : uri)
            .ToArray();
        return defaults.Length == 0
            ? $"Relying party {shown} has no default claims for its business partner's type, only the ones every "
                + "relying party carries. To add one, run 'xbox xbl relying-party save' with --add-claim."
            : $"Relying party {shown} has the default claims for its business partner's type: "
                + $"{string.Join(", ", defaults)}, plus the ones every relying party carries. To remove one, run "
                + "'xbox xbl relying-party save' with --remove-claim.";
    }

    /// <summary>
    /// What Partner Center's relying party page warns of in saved settings: <c>jku</c> off, which it shows for every
    /// encryption type but a shared key, and the upi claim.
    /// </summary>
    private static IEnumerable<string> Warnings(XboxLiveRelyingParty relyingParty)
    {
        if (relyingParty is { JkuEnabled: false, EncryptionType: not "SharedKeyEncryption" })
        {
            yield return "Warning: JKU is strongly recommended. Without it, your service must update the token signing "
                + "certificate by hand. To turn it on, run 'xbox xbl relying-party save' with --jku-enabled true.";
        }

        RelyingPartyClaim pairwise = RelyingPartyClaims.Named("upi");
        if (relyingParty.Claims?.Contains(pairwise.Uri) == true)
        {
            RelyingPartyClaim partnerXuid = RelyingPartyClaims.Named("ptx");
            yield return $"Warning: the {pairwise.Name} ({pairwise.ShortName}) claim, {pairwise.Uri}, isn't "
                + $"recommended. Use the {partnerXuid.Name} ({partnerXuid.ShortName}) claim, {partnerXuid.Uri}, instead.";
        }
    }

    /// <summary>The date, in UTC, of a date and time such as <c>2028-11-18T16:31:40+00:00</c>.</summary>
    private static string ExpiryDate(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ValueKind == JsonValueKind.String ? value.GetString()! : "-";

    /// <summary>
    /// Completes a new relying party's name as Partner Center does: <c>rp://</c> and the trailing <c>/</c> when
    /// they're missing.
    /// </summary>
    private static string CompleteName(string name)
    {
        string trimmed = name.Trim();
        string completed = trimmed.StartsWith("rp://", StringComparison.Ordinal) ? trimmed : "rp://" + trimmed;
        return completed.EndsWith('/') ? completed : completed + "/";
    }

    /// <summary>
    /// A relying party's encryption certificate: its DER bytes in base64, which are sent, and what the prompt shows.
    /// </summary>
    private sealed record RelyingPartyCertificate(string Base64, string Subject, string Thumbprint, DateTime NotAfter);

    /// <summary>
    /// Reads one public X.509 certificate, DER or PEM. A PKCS#12 file, or anything else holding a private key, is
    /// refused before anything is sent: the private key stays with the developer's service.
    /// </summary>
    private static RelyingPartyCertificate ReadCertificate(string path)
    {
        string shown = TerminalText.SingleLine(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            throw new IOException(
                $"The certificate file '{shown}' could not be read: {TerminalText.SingleLine(exception.Message)}",
                exception);
        }

        // The text check comes first, because on macOS the content type check fails on a file that isn't a certificate.
        bool holdsPrivateKey = Encoding.ASCII.GetString(bytes).Contains("PRIVATE KEY", StringComparison.Ordinal);
        try
        {
            if (holdsPrivateKey || X509Certificate2.GetCertContentType(bytes) == X509ContentType.Pkcs12)
            {
                throw new InvalidOperationException(
                    $"The certificate file '{shown}' holds a private key, so nothing was sent. Pass only the public "
                    + "certificate (.cer); the private key stays with your service.");
            }

            using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(bytes);
            return new RelyingPartyCertificate(
                Convert.ToBase64String(certificate.RawData), certificate.Subject, certificate.Thumbprint, certificate.NotAfter);
        }
        // GetCertContentType throws ArgumentException for an empty file.
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            throw new InvalidDataException(
                $"The certificate file '{shown}' isn't an X.509 certificate (.cer) in DER or PEM.", exception);
        }
    }

    private static Argument<string> CreateNameArgument(string description)
    {
        var name = new Argument<string>("name") { Description = description };
        name.Validators.Add(argument =>
        {
            if (argument.Tokens.Count > 0 && string.IsNullOrWhiteSpace(argument.Tokens[0].Value))
            {
                argument.AddError("Invalid relying party name: it can't be empty.");
            }
        });
        return name;
    }

    private static Option<string?> CreateCertificateFileOption(string description) =>
        new("--certificate-file") { HelpName = "path", Description = description };

    private static Option<int?> CreateLifetimeOption(string defaultDescription) =>
        new("--lifetime-hours")
        {
            HelpName = "hours",
            Description = $"How long its tokens last, from 1 to 720 hours.{defaultDescription}",
        };

    private static Option<bool?> CreateJkuOption(string defaultDescription) =>
        new("--jku-enabled")
        {
            HelpName = "true|false",
            Description = "Whether its tokens carry a jku header, so your service follows signing key changes."
                + defaultDescription,
        };

    private static Option<string[]> CreateClaimOption(string name, string description)
    {
        var claim = new Option<string[]>(name)
        {
            HelpName = "name|uri",
            Description = description + " A short name or a claim type URI; repeat for more. Short names: "
                + string.Join(", ", RelyingPartyClaims.All.Where(item => !item.Mandatory)
                    .Select(item => $"{item.ShortName} ({item.Name})")) + ".",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        claim.CompletionSources.Add(RelyingPartyClaims.ChoosableShortNames);
        claim.Validators.Add(result =>
        {
            // Arity counts the values of every option together, so one without a value would drop out of the list.
            if (result.Tokens.Count != result.IdentifierTokenCount)
            {
                result.AddError($"Each {name} requires a claim short name or claim type URI.");
                return;
            }

            foreach (var token in result.Tokens)
            {
                if (RelyingPartyClaims.Resolve(token.Value) is null)
                {
                    result.AddError(
                        $"Invalid {name} '{TerminalText.SingleLine(token.Value)}': pass a claim short name, such as "
                        + $"gtg, or a claim type URI. Short names: {string.Join(", ", RelyingPartyClaims.ChoosableShortNames)}.");
                    return;
                }
            }
        });
        return claim;
    }

    // Null when the option isn't passed, so the service keeps the claims, or uses its defaults on create.
    private static string[]? ReadClaims(ParseResult result, Option<string[]> claims) =>
        result.GetResult(claims) is null
            ? null
            : [.. result.GetRequiredValue(claims).Select(value => RelyingPartyClaims.Resolve(value)!).Distinct(StringComparer.Ordinal)];
}
