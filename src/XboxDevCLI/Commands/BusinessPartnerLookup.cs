// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;
using static XboxDevCLI.Commands.XboxLiveCommandSupport;

namespace XboxDevCLI.Commands;

/// <summary>
/// Finds the business partner a command names, by ID or by name: a value that parses as a GUID is an ID, and
/// anything else is a name.
/// </summary>
internal static class BusinessPartnerLookup
{
    /// <summary>A business partner a command names: its ID, and the business partner when it was named by its name.</summary>
    internal sealed record Target(Guid Id, XboxLiveBusinessPartner? Partner);

    /// <summary>The --business-partner option of a create command, which takes a business partner's ID or name.</summary>
    public static Option<string?> CreateOption(string description)
    {
        var option = new Option<string?>("--business-partner") { HelpName = "id-or-name", Description = description };
        option.Validators.Add(ValidateNotEmpty("--business-partner"));
        return option;
    }

    /// <summary>Refuses an empty value, which would match a business partner without a name.</summary>
    public static Action<SymbolResult> ValidateNotEmpty(string subject) => result =>
    {
        if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
        {
            result.AddError(
                $"{subject} can't be empty. Pass a business partner's ID or name, as 'xbox xbl business-partner list' "
                + "shows it.");
        }
    };

    /// <summary>
    /// Finds the business partner <paramref name="value"/> names. An ID is used as it is, without a request. A name
    /// must match exactly one of the account's business partners, ignoring case; otherwise the failure, with the
    /// business partners it matched, is written to stderr, and this returns null.
    /// </summary>
    public static async Task<Target?> FindAsync(
        XboxPartnerClient client,
        ParseResult result,
        long? sellerId,
        string value,
        CancellationToken cancellationToken)
    {
        string name = value.Trim();
        if (Guid.TryParse(name, out Guid id))
        {
            return new Target(id, null);
        }

        XboxLiveBusinessPartner[] matches =
        [
            .. (await ReadAllAsync(client, sellerId, "Finding business partner", cancellationToken))
                .Where(partner => NameMatch.Is(partner.Name, name)),
        ];
        if (matches.Length == 1)
        {
            return new Target(Guid.Parse(matches[0].BusinessPartnerId!), matches[0]);
        }

        ErrorWriter.WriteRows(
            Rows(name, matches, CheckCommand(result, sellerId, "xbl", "business-partner", "list")), Console.Error);
        TelemetryRecorder.RecordError(TelemetryErrorTypes.Usage);
        return null;
    }

    /// <summary>Reads the account's business partners, showing <paramref name="progress"/> while it waits.</summary>
    public static async Task<XboxLiveBusinessPartner[]> ReadAllAsync(
        XboxPartnerClient client,
        long? sellerId,
        string progress,
        CancellationToken cancellationToken)
    {
        string body;
        using (RequestProgress.Start(progress))
        {
            body = await client.ListBusinessPartnersAsync(sellerId, cancellationToken);
        }

        return JsonSerializer.Deserialize<XboxLiveBusinessPartner[]>(body, JsonSerializerOptions.Web) ?? [];
    }

    /// <summary>
    /// "✓ Business partner   Nod Arena services   11111111-…", for a business partner found by its name, so the reader
    /// sees which one a change is for.
    /// </summary>
    public static void WriteFound(Target target)
    {
        if (target.Partner is { } partner)
        {
            StepLog.Start().Write(StatusRow.Done(
                "Business partner",
                Line.Plain(partner.Name).In(StyleNames.GridValueSubject),
                partner.BusinessPartnerId));
        }
    }

    private static IEnumerable<StatusRow> Rows(string name, XboxLiveBusinessPartner[] matches, string listCommand) =>
        NameMatch.FailureRows(
            "account",
            "business partner",
            name,
            matches.Length,
            listCommand,
            matches.Select(match => StatusRow.Field(
                "Business partner",
                match.BusinessPartnerId,
                Line.Join(
                [
                    string.Equals(match.Name?.Trim(), name, StringComparison.Ordinal) ? null : match.Name,
                    match.Type,
                    match.IsDefault == true ? "Default" : null,
                ]))));
}
