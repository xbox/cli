// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>How <c>xbox xbl</c> shows its results in the terminal format.</summary>
/// <remarks>
/// Partner Center responses have no generated models, so fields are named as the service, or the
/// CLI's own output, names them.
/// </remarks>
internal static class XboxLiveTerminalViews
{
    // config list

    /// <summary>A title's configuration sets, a row each.</summary>
    internal static TerminalView ConfigurationSets { get; } = TerminalView.Collection(
        string.Empty,
        "configuration set",
        new TerminalColumn("CONFIGURATION", set => ConfigurationName(String(set, "scope"), String(set, "sandbox")), 24),
        TerminalColumn.Of("DRAFT", "draft.version", 12),
        TerminalColumn.Of("PUBLISHED", "published.version", 12),
        TerminalColumn.Of("LAST PUBLISH", "lastPublish.status", 16),
        TerminalColumn.Of("UNPUBLISHED", "hasChanges", 11));

    // config status

    /// <summary>A configuration's versions, its last publish, and the documents that differ.</summary>
    internal static TerminalView ConfigurationStatus { get; } = TerminalView.Rows(context => StatusRows(
        context.Payload.Deserialize<XboxLiveConfigurationStatus>(ConfigStatusCommandFactory.OutputJson)!));

    private static IEnumerable<StatusRow> StatusRows(XboxLiveConfigurationStatus status)
    {
        bool title = string.Equals(status.Scope, XboxLiveConfigurationScopes.Title, StringComparison.OrdinalIgnoreCase);
        yield return StatusRow.Field(
            "Configuration",
            Line.Plain(ConfigurationName(status.Scope, status.Sandbox)).In(StyleNames.GridValueSubject),
            status.Scid is { } scid ? scid.ToString("D") : null);
        yield return StatusRow.Field("Published", Version(status.Published, "Never"), Saved(status.Published));
        yield return StatusRow.Field("Draft", Version(status.Draft, "Never saved"), Saved(status.Draft));
        if (status.TitleDraft is { Version: not null } titleDraft)
        {
            yield return StatusRow.Field("Title draft", Version(titleDraft, "Never saved"), Saved(titleDraft));
        }

        if (status.LastPublish is { } publish)
        {
            yield return StatusRow.Field("Last publish", publish.Status ?? "-", publish.Message);
        }

        XboxLiveDocumentStatus[] differing =
        [
            .. (status.Documents ?? []).Where(document => document.State is not null
                && !string.Equals(document.State, XboxLiveDocumentStates.Same, StringComparison.OrdinalIgnoreCase)),
        ];
        int eachSandbox = (status.Documents ?? []).Count(document => document.State is null);
        yield return StatusRow.Field(
            "Unpublished",
            differing.Length == 0 ? Line.Plain("None") : TerminalValues.Count(differing.Length, "document"),
            title && eachSandbox > 0
                ? TerminalValues.Count(eachSandbox, "more document publishes", "more documents publish").Then(" with each sandbox")
                : null);
        foreach (XboxLiveDocumentStatus document in differing)
        {
            yield return StatusRow.Field(string.Empty, document.Name ?? "-", Changes(document.State, document.Changes, document.DescriptionStatus));
        }
    }

    // config diff

    /// <summary>The two sides compared, and the documents that differ.</summary>
    internal static TerminalView ConfigurationDiff { get; } = TerminalView.Rows(context => DiffRows(
        context.Payload.Deserialize<XboxLiveConfigurationDiff>(ConfigDiffCommandFactory.OutputJson)!));

    private static IEnumerable<StatusRow> DiffRows(XboxLiveConfigurationDiff diff)
    {
        yield return StatusRow.Field("Old", diff.Old.Describe(diff.Scope), Side(diff.Old));
        yield return StatusRow.Field("New", diff.New.Describe(diff.Scope), Side(diff.New));
        XboxLiveDocumentDiff[] documents = [.. diff.Features.SelectMany(feature => feature.Documents)];
        XboxLiveDocumentDiff[] differing = [.. documents.Where(document => document.State != XboxLiveDocumentDifferences.Same)];
        int same = documents.Length - differing.Length;
        yield return StatusRow.Field(
            "Differences",
            differing.Length == 0 ? Line.Plain("None") : TerminalValues.Count(differing.Length, "document"),
            same > 0 ? TerminalValues.Count(same, "document").Then(" the same") : null);
        foreach (XboxLiveDocumentDiff document in differing)
        {
            yield return StatusRow.Field(string.Empty, document.Name, Changes(document.State, document.Changes, document.DescriptionStatus));
        }
    }

    // config history

    /// <summary>A sandbox configuration's saves, publishes, and copies, newest first.</summary>
    internal static TerminalView History { get; } = TerminalView.Collection(
        "entries",
        "entry",
        "entries",
        TerminalColumn.Of("VERSION", "version", 10),
        TerminalColumn.Of("ACTION", "action", 7),
        new TerminalColumn("TIME", entry => TerminalValues.Time(entry, "time"), 22),
        new TerminalColumn("AUTHOR", HistoryAuthor, 24),
        new TerminalColumn("CHANGES", HistoryChanges, 60));

    /// <summary>The author's name, or their ID when the service has no name, such as for an XBOX service.</summary>
    private static Line HistoryAuthor(JsonElement entry) =>
        (String(entry, "author.name") ?? String(entry, "author.id")) is { } author
            ? Line.Plain(author)
            : TerminalValues.Missing;

    private static Line HistoryChanges(JsonElement entry)
    {
        Line[] descriptions =
        [
            .. (TerminalValues.Read(entry, "documents") is { ValueKind: JsonValueKind.Array } documents
                ? documents.EnumerateArray()
                : [])
                .Select(document => String(document, "description"))
                .Where(description => !string.IsNullOrWhiteSpace(description))
                .Select(description => Line.Plain(description)),
        ];
        return descriptions.Length > 0
            ? Line.Join(descriptions)
            : TerminalValues.Text(entry, "message");
    }

    // config download, save, restore, and publish

    /// <summary>What <c>config download</c> saved.</summary>
    internal static IEnumerable<StatusRow> Downloaded(
        XboxLiveScope scope, string? sandbox, string view, ulong version, int files, string directory, string etagFile) =>
    [
        StatusRow.Downloaded(
            FormattableString.Invariant($"{Capitalize(view)} version {version}"),
            TerminalValues.Count(files, "file")),
        StatusRow.Field("Configuration", ConfigurationName(XboxLiveConfigurationScopes.Name(scope), sandbox)),
        StatusRow.Field("Folder", directory),
        StatusRow.Field("ETag file", etagFile),
    ];

    /// <summary>
    /// What <c>config save</c> did with the documents. <paramref name="configuration"/>, when set, names the
    /// configuration the save used.
    /// </summary>
    internal static IEnumerable<StatusRow> Saved(
        XboxLiveScope scope,
        string? sandbox,
        bool validateOnly,
        bool failed,
        bool committed,
        int files,
        string? etagFile,
        StatusRow? configuration = null)
    {
        string name = ConfigurationName(XboxLiveConfigurationScopes.Name(scope), sandbox);
        Line documents = Subject(TerminalValues.Count(files, "document"));
        yield return failed
            ? StatusRow.Failed(validateOnly ? "Invalid" : "Not saved", documents, "Nothing was saved")
            : committed
                ? StatusRow.Outcome("Saved", documents, $"to the {name} draft")
                : StatusRow.Outcome("Validated", documents, validateOnly ? "Not saved" : null);
        yield return StatusRow.Field("Draft", name);
        if (configuration is not null)
        {
            yield return configuration;
        }

        if (etagFile is not null)
        {
            yield return StatusRow.Field("ETag file", etagFile);
        }
    }

    /// <summary>
    /// What <c>config restore</c> put back in the draft, or would. <paramref name="configuration"/>, when set, names
    /// the configuration the restore used.
    /// </summary>
    internal static IEnumerable<StatusRow> Restored(
        XboxLiveRestoreResult result, string draft, bool failed, StatusRow? configuration = null)
    {
        Line version = Subject(FormattableString.Invariant($"Version {result.Version}"));
        bool committed = !result.ValidateOnly && !failed && result.Result?.Committed == true;
        yield return result.Restored.Count == 0
            ? StatusRow.Outcome("Unchanged", version, "Nothing to restore")
            : failed
                ? StatusRow.Failed(result.ValidateOnly ? "Invalid" : "Not saved", version, "Nothing was saved")
                : committed
                    ? StatusRow.Outcome("Restored", version, $"to the {draft} draft")
                    : StatusRow.Outcome("Validated", version, result.ValidateOnly ? "Not saved" : null);
        yield return StatusRow.Field("Restored", Names(result.Restored));
        if (result.Kept.Count > 0)
        {
            yield return StatusRow.Field("Kept", Names(result.Kept), "Not in the version");
        }

        if (configuration is not null)
        {
            yield return configuration;
        }

        if (result.Undo is { } undo)
        {
            yield return StatusRow.Field("Undo", undo);
        }
    }

    /// <summary>
    /// How a publish ended: <paramref name="status"/> is the service's, or the job's final status.
    /// <paramref name="target"/> names what was published, such as a sandbox. A finished publish says what it
    /// published in its own row, as in <c>● Published   RETAIL   from XDKS.1 · version 52</c>.
    /// <paramref name="configuration"/>, when set, names the configuration the publish used.
    /// </summary>
    internal static IEnumerable<StatusRow> Published(
        string target,
        string? source,
        bool validateOnly,
        string status,
        string? version,
        string? jobId,
        string? message,
        StatusRow? configuration = null)
    {
        // The service can send a message that's only spaces, which says nothing.
        message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        Line subject = Subject(target);
        bool published = !validateOnly && string.Equals(status, "Success", StringComparison.OrdinalIgnoreCase);
        yield return validateOnly
            ? StatusRow.Outcome("Validated", subject, "Not published")
            : status.ToUpperInvariant() switch
            {
                "SUCCESS" => StatusRow.Outcome("Published", subject, Line.Join([
                    source is null ? null : Line.Plain($"from {source}"),
                    version is null ? null : Line.Plain($"version {version}"),
                    message is null ? null : Line.Plain(message),
                ])),
                "ALREADYPUBLISHED" => StatusRow.Outcome("Unchanged", subject, "Nothing to publish"),
                "RUNNING" => StatusRow.Outcome("Started", subject, "Publishing continues on the service"),
                _ => StatusRow.Failed(status, subject, message),
            };
        if (!published && source is not null)
        {
            yield return StatusRow.Field("Source", source, version is null ? null : $"version {version}");
        }
        else if (!published && version is not null)
        {
            yield return StatusRow.Field("Version", version);
        }

        if (configuration is not null)
        {
            yield return configuration;
        }

        if (jobId is not null)
        {
            yield return StatusRow.Field("Job ID", jobId);
        }
    }

    // schema

    /// <summary>The schema types, a row each.</summary>
    internal static TerminalView SchemaTypes { get; } = TerminalView.Collection(
        string.Empty,
        "schema type",
        new TerminalColumn("TYPE", TerminalValues.Text, 60));

    /// <summary>One schema type's versions, a row each.</summary>
    internal static TerminalView SchemaVersions { get; } = TerminalView.Collection(
        string.Empty,
        "schema version",
        TerminalColumn.Of("VERSION", "version", 8),
        TerminalColumn.Of("NAMESPACE", "namespace", 80));

    /// <summary>One schema version.</summary>
    internal static TerminalView Schema { get; } = TerminalView.Record(
        new TerminalField("Type", "type", Subject: true),
        new TerminalField("Version", "version"),
        new TerminalField("Namespace", "namespace"));

    /// <summary>The schemas saved: one, by its path, or how many, by their folder.</summary>
    internal static TerminalView SchemasDownloaded { get; } = TerminalView.Outcome(context =>
        context.Payload.ValueKind == JsonValueKind.Array
            ? StatusRow.Downloaded(
                TerminalValues.Count(context.Payload.GetArrayLength(), "schema"),
                context.Payload.EnumerateArray().Select(path => Path.GetDirectoryName(path.GetString())).FirstOrDefault())
            : StatusRow.Downloaded(
                FormattableString.Invariant($"{String(context.Payload, "type")} version {TerminalValues.Text(context.Payload, "version").ToPlainText()}"),
                String(context.Payload, "path")));

    // achievement-image

    /// <summary>A title's achievement images, a row each.</summary>
    internal static TerminalView Images { get; } = TerminalView.Collection(
        string.Empty,
        "image",
        TerminalColumn.Of("ASSET ID", "assetId", 36),
        new TerminalColumn("FILE", CdnFileName, 36),
        new TerminalColumn("SIZE", ImageSize, 11),
        TerminalColumn.Of("TYPE", "imageType", 12),
        TerminalColumn.Of("PUBLIC", "isPublic", 6));

    /// <summary>One achievement image.</summary>
    internal static TerminalView Image { get; } = TerminalView.Rows(context => ImageFields(context.Payload, assetId: true));

    /// <summary>An uploaded achievement image: its asset ID, which achievements name as their icon, then its fields.</summary>
    internal static TerminalView ImageUploaded { get; } = TerminalView.Outcome(
        context => StatusRow.Uploaded(TerminalValues.Text(context.Payload, "assetId"), "Use it as an achievement's iconImageId"),
        context => ImageFields(context.Payload, assetId: false));

    private static IEnumerable<StatusRow> ImageFields(JsonElement image, bool assetId)
    {
        if (assetId)
        {
            yield return StatusRow.Field("Asset ID", Subject(TerminalValues.Text(image, "assetId")));
        }

        yield return StatusRow.Field("File", CdnFileName(image));
        yield return StatusRow.Field("Size", ImageSize(image));
        yield return StatusRow.Field("Type", TerminalValues.Text(image, "imageType"), TerminalValues.Read(image, "isPublic") is { ValueKind: JsonValueKind.True } ? "Public" : null);
        yield return StatusRow.Field("URL", Link(image, "cdnUrl"));
    }

    /// <summary>The images saved, and where each one's folder is.</summary>
    internal static TerminalView ImagesDownloaded { get; } = TerminalView.Outcome(
        context => StatusRow.Downloaded(TerminalValues.Count(Items(context.Payload).Count(), "image"), "with thumbnails"),
        context => Items(context.Payload).Select(download =>
            StatusRow.Field(string.Empty, TerminalValues.Text(download, "assetId"), String(download, "destination"))));

    // global-storage

    /// <summary>How much of its quota a sandbox's global storage uses.</summary>
    internal static TerminalView StorageUsage { get; } = TerminalView.Rows(context =>
    {
        long? used = Long(context.Payload, "usedBytes");
        long? quota = Long(context.Payload, "quotaBytes");
        return
        [
            StatusRow.Field(
                "Used",
                used is { } bytes ? Bytes(bytes) : TerminalValues.Missing,
                used is { } part && quota is { } whole && whole > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{part * 100.0 / whole:0.#}% of the quota")
                    : null),
            StatusRow.Field("Quota", quota is { } limit ? Bytes(limit) : TerminalValues.Missing),
        ];
    });

    /// <summary>A sandbox's global storage files, a row each.</summary>
    internal static TerminalView StorageFiles { get; } = TerminalView.Collection(
        string.Empty,
        "file",
        TerminalColumn.Of("PATH", "path", 60),
        TerminalColumn.Of("TYPE", "type", 6),
        new TerminalColumn("SIZE", file => Long(file, "size") is { } size ? Bytes(size) : TerminalValues.Missing, 16),
        new TerminalColumn("UPLOADED", file => TerminalValues.Time(file, "clientFileTime"), 22));

    // binding

    /// <summary>A game's binding.</summary>
    internal static TerminalView Binding { get; } = TerminalView.Rows(context =>
        [StatusRow.Field("Game", Subject(TerminalValues.Text(context.Payload, "storeId"))), .. BindingFields(context.Payload)]);

    /// <summary>How a bind ended, then the binding.</summary>
    internal static TerminalView Bound { get; } = TerminalView.Outcome(
        context => BindingOutcome(context.Payload, String(context.Payload, "primaryTitleId") is { } primary
            ? StatusRow.Outcome("Bound", TerminalValues.Text(context.Payload, "storeId"), $"to {primary}")
            : StatusRow.Failed("Not bound", Subject(TerminalValues.Text(context.Payload, "storeId")))),
        context => BindingFields(context.Payload));

    /// <summary>
    /// How an unbind ended, then the binding. A game still bound hasn't finished unbinding, as after
    /// <c>--no-wait</c>, unless the unbind failed.
    /// </summary>
    internal static TerminalView Unbound { get; } = TerminalView.Outcome(
        context => String(context.Payload, "primaryTitleId") is not { } primary
            ? BindingOutcome(
                context.Payload,
                StatusRow.Outcome("Unbound", TerminalValues.Text(context.Payload, "storeId"), "Uses its own configuration"))
            : string.Equals(String(context.Payload, "status"), "Failed", StringComparison.OrdinalIgnoreCase)
                ? StatusRow.Failed("Failed", Subject(TerminalValues.Text(context.Payload, "storeId")), $"Still bound to {primary}")
                : BindingStarted(context.Payload),
        context => BindingFields(context.Payload));

    private static StatusRow BindingStarted(JsonElement binding) =>
        StatusRow.Outcome("Started", TerminalValues.Text(binding, "storeId"), "Continues on the service");

    private static StatusRow BindingOutcome(JsonElement binding, StatusRow finished) =>
        String(binding, "status")?.ToUpperInvariant() switch
        {
            "RUNNING" => BindingStarted(binding),
            "FAILED" => StatusRow.Failed("Failed", Subject(TerminalValues.Text(binding, "storeId")), String(binding, "statusMessage")),
            _ => finished,
        };

    private static IEnumerable<StatusRow> BindingFields(JsonElement binding) =>
    [
        StatusRow.Field("Title ID", TerminalValues.Text(binding, "titleId")),
        StatusRow.Field("Bound to", TerminalValues.Text(binding, "primaryTitleId")),
        StatusRow.Field("Bound with", TerminalValues.Text(binding, "boundStoreIds")),
        StatusRow.Field("Status", TerminalValues.Text(binding, "status"), String(binding, "statusMessage")),
    ];

    // web-service

    /// <summary>The seller's web services, a row each.</summary>
    internal static TerminalView WebServices { get; } = TerminalView.Collection(
        string.Empty,
        "web service",
        TerminalColumn.Of("NAME", "name", 32),
        TerminalColumn.Of("WEB SERVICE ID", "webServiceId", 36),
        TerminalColumn.Of("TELEMETRY", "telemetryAccess", 9),
        TerminalColumn.Of("APP CHANNELS", "appChannelsAccess", 12));

    /// <summary>One web service.</summary>
    internal static TerminalView WebService { get; } = TerminalView.Rows(context =>
        [StatusRow.Field("Name", Subject(TerminalValues.Text(context.Payload, "name"))), .. WebServiceFields(context.Payload)]);

    /// <summary>A web service a change created, updated, or deleted, named by <paramref name="change"/>.</summary>
    internal static TerminalView WebServiceChanged(string change) => TerminalView.Outcome(
        context => StatusRow.Outcome(change, TerminalValues.Text(context.Payload, "name"), String(context.Payload, "webServiceId")),
        context => WebServiceFields(context.Payload).Skip(1));

    private static IEnumerable<StatusRow> WebServiceFields(JsonElement service) =>
    [
        StatusRow.Field("ID", TerminalValues.Text(service, "webServiceId")),
        StatusRow.Field("Partner ID", TerminalValues.Text(service, "businessPartnerId")),
        StatusRow.Field("Telemetry", TerminalValues.Text(service, "telemetryAccess")),
        StatusRow.Field("App channels", TerminalValues.Text(service, "appChannelsAccess")),
    ];

    /// <summary>A certificate created for a web service, and where it's saved.</summary>
    internal static TerminalView CertificateCreated { get; } = TerminalView.Outcome(
        context => StatusRow.Outcome("Saved", TerminalValues.Text(context.Payload, "file"), "New certificate"),
        context =>
        [
            StatusRow.Field("Service ID", TerminalValues.Text(context.Payload, "webServiceId")),
            StatusRow.Field("Sandbox", String(context.Payload, "sandbox") ?? "Every sandbox"),
            StatusRow.Field("Thumbprint", TerminalValues.Text(context.Payload, "thumbprint")),
            StatusRow.Field("Expires", TerminalValues.Time(context.Payload, "notAfter")),
        ]);

    // relying-party

    /// <summary>A seller account's relying parties, a row each.</summary>
    internal static TerminalView RelyingParties { get; } = TerminalView.Collection(
        string.Empty,
        "relying party",
        "relying parties",
        TerminalColumn.Of("NAME", "name", 48),
        new TerminalColumn("LIFETIME", Lifetime, 10),
        new TerminalColumn("CERTIFICATE EXPIRES", party => Date(party, "encryptionCertificate.notAfter"), 19),
        TerminalColumn.Of("BUSINESS PARTNER", "businessPartnerId", 36));

    /// <summary>One relying party.</summary>
    internal static TerminalView RelyingParty { get; } = TerminalView.Rows(context =>
        [StatusRow.Field("Name", Subject(TerminalValues.Text(context.Payload, "name"))), .. RelyingPartyFields(context.Payload)]);

    /// <summary>A relying party a change created or saved, named by <paramref name="change"/>.</summary>
    internal static TerminalView RelyingPartyChanged(string change) => TerminalView.Outcome(
        context => StatusRow.Outcome(change, TerminalValues.Text(context.Payload, "name"), "In the account's draft"),
        context => RelyingPartyFields(context.Payload));

    private static IEnumerable<StatusRow> RelyingPartyFields(JsonElement party) =>
    [
        StatusRow.Field("Partner ID", TerminalValues.Text(party, "businessPartnerId")),
        StatusRow.Field("Lifetime", Lifetime(party)),
        StatusRow.Field(
            "Encryption",
            TerminalValues.Text(party, "encryptionType"),
            Line.Join(
            [
                String(party, "encryptionCertificate.subject") is { } subject ? Line.Plain(subject) : null,
                TerminalValues.Read(party, "encryptionCertificate.notAfter") is { ValueKind: JsonValueKind.String }
                    ? Line.Plain("expires ").Then(Date(party, "encryptionCertificate.notAfter"))
                    : null,
            ])),
        StatusRow.Field("JKU", TerminalValues.Text(party, "jkuEnabled")),
        .. Claims(party),
    ];

    /// <summary>
    /// A row per claim, labeled once, so each claim can be read against
    /// <c>relying-party save --add-claim</c> and <c>--remove-claim</c>.
    /// </summary>
    private static IEnumerable<StatusRow> Claims(JsonElement party)
    {
        string?[] claims = TerminalValues.Read(party, "claims") is { ValueKind: JsonValueKind.Array } list
            ? [.. list.EnumerateArray().Select(claim => claim.ValueKind == JsonValueKind.String ? claim.GetString() : claim.GetRawText())]
            : [];
        if (claims.Length == 0)
        {
            return [StatusRow.Field("Claims", TerminalValues.Missing)];
        }

        return claims.Select((claim, index) => StatusRow.Field(index == 0 ? "Claims" : string.Empty, Line.Plain(claim)));
    }

    // business-partner

    /// <summary>A seller account's business partners, a row each.</summary>
    internal static TerminalView BusinessPartners { get; } = TerminalView.Collection(
        string.Empty,
        "business partner",
        new TerminalColumn("NAME", PartnerName, 40),
        TerminalColumn.Of("TYPE", "type", 16),
        TerminalColumn.Of("DEFAULT", "isDefault", 7),
        TerminalColumn.Of("BUSINESS PARTNER ID", "businessPartnerId", 36));

    /// <summary>One business partner.</summary>
    internal static TerminalView BusinessPartner { get; } = TerminalView.Rows(context =>
        [StatusRow.Field("Name", Subject(PartnerName(context.Payload))), .. BusinessPartnerFields(context.Payload)]);

    /// <summary>A business partner a change created or saved, named by <paramref name="change"/>.</summary>
    internal static TerminalView BusinessPartnerChanged(string change) => TerminalView.Outcome(
        context => StatusRow.Outcome(change, PartnerName(context.Payload), "In the account's draft"),
        context => BusinessPartnerFields(context.Payload));

    private static IEnumerable<StatusRow> BusinessPartnerFields(JsonElement partner) =>
    [
        StatusRow.Field("ID", TerminalValues.Text(partner, "businessPartnerId")),
        StatusRow.Field("Type", TerminalValues.Text(partner, "type")),
        StatusRow.Field("Default", TerminalValues.Text(partner, "isDefault")),
    ];

    // Shared formats.

    /// <summary>A configuration set by name: its sandbox, or <c>Title</c> or <c>Account</c>.</summary>
    internal static string ConfigurationName(string? scope, string? sandbox) =>
        !string.IsNullOrEmpty(sandbox) ? sandbox
        : string.Equals(scope, XboxLiveConfigurationScopes.Title, StringComparison.OrdinalIgnoreCase) ? "Title"
        : string.Equals(scope, XboxLiveConfigurationScopes.Account, StringComparison.OrdinalIgnoreCase) ? "Account"
        : scope ?? "-";

    /// <summary>A byte count, as in <c>12,345 bytes</c>.</summary>
    internal static Line Bytes(long bytes) =>
        Line.Plain(string.Create(CultureInfo.InvariantCulture, $"{bytes:N0} {(bytes == 1 ? "byte" : "bytes")}"));

    private static Line Subject(Line value) => value.In(StyleNames.GridValueSubject);

    private static Line Version(XboxLiveConfigurationVersion? version, string never) =>
        version?.Version is { } number
            ? Line.Plain(string.Create(CultureInfo.InvariantCulture, $"Version {number}"))
            : Line.Plain(never);

    private static Line? Saved(XboxLiveConfigurationVersion? version) =>
        version?.Version is null
            ? null
            : Line.Join([
                version.Time is { } time
                    ? time.UtcDateTime.ToString("MMM d, yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture)
                    : null,
                version.UserName ?? version.User,
            ]);

    private static Line? Side(XboxLiveDiffSide side) =>
        side.View == XboxLiveSideViews.Files
            ? TerminalValues.Count(side.Files?.Count ?? 0, "file")
            : Saved(new XboxLiveConfigurationVersion
            {
                Version = side.Version,
                Time = side.Time,
                User = side.User,
                UserName = side.UserName,
            });

    private static Line Changes(string? state, IReadOnlyList<XboxLiveDocumentChange>? changes, string? descriptionStatus) =>
        Line.Join([
            state,
            .. (changes ?? []).Select(change => (Line?)change.Description),
            string.Equals(descriptionStatus, XboxLiveDescriptionStatuses.Pending, StringComparison.Ordinal)
                ? "description pending"
                : null,
        ]);

    private static Line Names(IReadOnlyList<string> names) =>
        names.Count == 0 ? TerminalValues.Missing : Line.Join(names.Select(name => (Line?)name));

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static IEnumerable<JsonElement> Items(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Array ? payload.EnumerateArray() : [payload];

    private static Line CdnFileName(JsonElement image) =>
        AchievementImageCdnFileName.FromUrl(String(image, "cdnUrl")) is { } name ? Line.Plain(name) : TerminalValues.Missing;

    private static Line ImageSize(JsonElement image) =>
        Long(image, "widthInPixels") is { } width && Long(image, "heightInPixels") is { } height
            ? Line.Plain(string.Create(CultureInfo.InvariantCulture, $"{width}x{height}"))
            : TerminalValues.Missing;

    private static Line Lifetime(JsonElement party) =>
        Long(party, "lifetimeInHours") is { } hours ? TerminalValues.Count((int)hours, "hour") : TerminalValues.Missing;

    private static Line PartnerName(JsonElement partner) =>
        String(partner, "name") is { Length: > 0 } name
            ? Line.Plain(name)
            : TerminalValues.Read(partner, "isDefault") is { ValueKind: JsonValueKind.True }
                ? Line.Styled("(default)", StyleNames.GridDetail)
                : TerminalValues.Missing;

    private static Line Link(JsonElement element, string path) =>
        TerminalValues.Read(element, path) is { ValueKind: JsonValueKind.String } value ? TerminalValues.Link(value) : TerminalValues.Missing;

    private static Line Date(JsonElement element, string path) =>
        String(element, path) is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
                ? Line.Plain(date.UtcDateTime.ToString("MMM d, yyyy", CultureInfo.InvariantCulture))
                : TerminalValues.Missing;

    private static string? String(JsonElement element, string path) =>
        TerminalValues.Read(element, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long? Long(JsonElement element, string path) =>
        TerminalValues.Read(element, path) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long number)
            ? number
            : null;
}
