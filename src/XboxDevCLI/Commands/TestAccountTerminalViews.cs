// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>How <c>xbox test-account</c> shows batches, accounts, and jobs in the terminal format.</summary>
internal static class TestAccountTerminalViews
{
    /// <summary>The batches of <c>batch list</c>, newest first.</summary>
    internal static TerminalView BatchList { get; } = Batches(sandboxes: false);

    /// <summary>The batches of <c>batch list --include-sandboxes</c>, with each batch's sandboxes.</summary>
    internal static TerminalView BatchListWithSandboxes { get; } = Batches(sandboxes: true);

    private static TerminalView Batches(bool sandboxes) => TerminalView.Collection(
        Camel(nameof(TestAccountBatchesResponse.Batches)),
        "batch",
        "batches",
        [
            TerminalColumn.Of("BATCH ID", Camel(nameof(TestAccountBatch.Id)), 20),
            TerminalColumn.Of("EMAIL TEMPLATE", Camel(nameof(TestAccountBatch.EmailTemplate)), 40),
            TerminalColumn.Of("SIZE", Camel(nameof(TestAccountBatch.BatchSize)), 6),
            new TerminalColumn("STATE", batch => State(batch), 8),
            new TerminalColumn("EXPIRES", batch => Date(batch, Camel(nameof(TestAccountBatch.AccessExpirationDate))), 12),
            .. sandboxes ? [TerminalColumn.Of("SANDBOXES", Camel(nameof(TestAccountBatch.SandboxAccess)), 60)] : Array.Empty<TerminalColumn>(),
        ]);

    /// <summary>One batch: what it is, then its accounts, a row each.</summary>
    internal static TerminalView Batch { get; } = TerminalView.Rows(context =>
    {
        var batch = TerminalValues.Read(context.Payload, Camel(nameof(TestAccountBatchResponse.Batch))) ?? default;
        var accounts = TerminalValues.Read(context.Payload, Camel(nameof(TestAccountBatchResponse.Accounts))) is
            { ValueKind: JsonValueKind.Array } list
                ? list.EnumerateArray().OrderBy(account => String(account, Camel(nameof(TestAccount.Email))), StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        var size = TerminalValues.Read(batch, Camel(nameof(TestAccountBatch.BatchSize)));
        List<StatusRow> rows =
        [
            StatusRow.Field("Batch ID", TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.Id))).In(StyleNames.GridValueSubject)),
            StatusRow.Field("Template", TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.EmailTemplate)))),
            StatusRow.Field(
                "State",
                State(batch),
                IsComplete(batch) ? null : TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.Progress)))),
            StatusRow.Field(
                "Accounts",
                TerminalValues.Count(accounts.Count, "account"),
                size is { ValueKind: JsonValueKind.Number } total && total.GetInt32() != accounts.Count
                    ? string.Create(CultureInfo.InvariantCulture, $"of {total.GetInt32()} in the batch")
                    : null),
            StatusRow.Field("Sandboxes", TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.SandboxAccess)))),
            StatusRow.Field("Tags", TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.Keywords)))),
            StatusRow.Field("Expires", TerminalValues.Time(batch, Camel(nameof(TestAccountBatch.AccessExpirationDate)))),
        ];
        rows.AddRange(accounts.Select((account, index) => StatusRow.Field(
            index == 0 ? "Account" : string.Empty,
            TerminalValues.Text(account, Camel(nameof(TestAccount.Email))),
            Line.Join(
            [
                TerminalValues.Text(account, Camel(nameof(TestAccount.Gamertag))),
                TerminalValues.Text(account, Camel(nameof(TestAccount.Xuid))),
                IsTrue(account, Camel(nameof(TestAccount.IsDeleted))) ? Line.Plain("deleted") : null,
            ]))));
        return rows;
    });

    /// <summary>The account <c>test-account get</c> found, and its batch.</summary>
    internal static TerminalView Lookup { get; } = TerminalView.Rows(context =>
    {
        var account = TerminalValues.Read(context.Payload, Camel(nameof(TestAccountLookupResult.Account))) ?? default;
        var batch = TerminalValues.Read(context.Payload, Camel(nameof(TestAccountLookupResult.Batch))) ?? default;
        var expired = IsTrue(context.Payload, Camel(nameof(TestAccountLookupResult.Expired)));
        return
        [
            StatusRow.Field("Gamertag", TerminalValues.Text(account, Camel(nameof(TestAccount.Gamertag))).In(StyleNames.GridValueSubject)),
            StatusRow.Field("Email", TerminalValues.Text(account, Camel(nameof(TestAccount.Email)))),
            StatusRow.Field("XUID", TerminalValues.Text(account, Camel(nameof(TestAccount.Xuid)))),
            .. IsTrue(account, Camel(nameof(TestAccount.IsDeleted))) ? [StatusRow.Field("Deleted", "Yes")] : Array.Empty<StatusRow>(),
            StatusRow.Field("Batch ID", TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.Id))), TerminalValues.Text(batch, Camel(nameof(TestAccountBatch.EmailTemplate)))),
            StatusRow.Field(
                "Access",
                expired ? "Expired" : "Active",
                TerminalValues.Time(batch, Camel(nameof(TestAccountBatch.AccessExpirationDate)))),
        ];
    });

    /// <summary>
    /// A creation job: the state it's in, headed by its batch, with how many accounts it created,
    /// then its job ID, progress, and error. <paramref name="succeeded"/> names a job that succeeded.
    /// </summary>
    internal static TerminalView Job(string succeeded) => TerminalView.Outcome(
        context =>
        {
            var job = context.Payload;
            var batch = BatchName(job, nameof(TestAccountJob.BatchId));
            var created = string.Create(
                CultureInfo.InvariantCulture,
                $"{Number(job, nameof(TestAccountJob.Succeeded))} of {Number(job, nameof(TestAccountJob.Total))} created");
            return String(job, Camel(nameof(TestAccountJob.State))) switch
            {
                var state when string.Equals(state, "succeeded", StringComparison.OrdinalIgnoreCase) =>
                    StatusRow.Outcome(succeeded, batch, created),
                var state when string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase) =>
                    StatusRow.Failed("Failed", batch, created),
                var state => StatusRow.Outcome(Capitalize(state ?? "Running"), batch, created),
            };
        },
        context =>
        {
            var job = context.Payload;
            List<StatusRow> rows = [StatusRow.Field("Job ID", TerminalValues.Text(job, Camel(nameof(TestAccountJob.JobId))))];
            if (String(job, Camel(nameof(TestAccountJob.Progress))) is { Length: > 0 } progress)
            {
                rows.Add(StatusRow.Field("Progress", XboxPartnerTableFormatter.NormalizeCell(progress)));
            }

            var code = String(job, Camel(nameof(TestAccountJob.ErrorCode)));
            var message = String(job, Camel(nameof(TestAccountJob.ErrorMessage)));
            if (!string.IsNullOrWhiteSpace(code) || !string.IsNullOrWhiteSpace(message))
            {
                // A line break in the service's text separates words, so it becomes a space.
                rows.Add(StatusRow.Field("Error", Line.Join(
                [
                    Line.Plain(XboxPartnerTableFormatter.NormalizeCell(code ?? string.Empty)),
                    Line.Plain(XboxPartnerTableFormatter.NormalizeCell(message ?? string.Empty)),
                ])));
            }

            return rows;
        });

    /// <summary>A batch delete: deleted, or still deleting, with the batch's template and size.</summary>
    internal static TerminalView Deletion { get; } = TerminalView.Outcome(
        context =>
        {
            var deletion = context.Payload;
            var batch = BatchName(deletion, nameof(TestAccountBatchDeletion.BatchId));
            var detail = Line.Join(
            [
                TerminalValues.Text(deletion, Camel(nameof(TestAccountBatchDeletion.EmailTemplate))),
                TerminalValues.Read(deletion, Camel(nameof(TestAccountBatchDeletion.BatchSize))) is { ValueKind: JsonValueKind.Number } size
                    ? TerminalValues.Count(size.GetInt32(), "account")
                    : null,
            ]);
            var state = String(deletion, Camel(nameof(TestAccountBatchDeletion.State)));
            return string.Equals(state, "deleted", StringComparison.OrdinalIgnoreCase)
                ? StatusRow.Outcome("Deleted", batch, detail)
                : StatusRow.Outcome(Capitalize(state ?? "Deleting"), batch, detail);
        },
        context => [StatusRow.Field("Job ID", TerminalValues.Text(context.Payload, Camel(nameof(TestAccountBatchDeletion.JobId))))]);

    /// <summary>A batch update: the values the batch has once it completes.</summary>
    internal static TerminalView Update { get; } = TerminalView.Outcome(
        context =>
        {
            var update = context.Payload;
            var batch = BatchName(update, nameof(TestAccountBatchUpdate.BatchId));
            var state = String(update, Camel(nameof(TestAccountBatchUpdate.State)));
            return state switch
            {
                _ when string.Equals(state, "updated", StringComparison.OrdinalIgnoreCase) => StatusRow.Outcome("Updated", batch),
                _ when string.Equals(state, "unchanged", StringComparison.OrdinalIgnoreCase) =>
                    StatusRow.Outcome("Unchanged", batch, "Nothing needed to change"),
                _ => StatusRow.Outcome(Capitalize(state ?? "Updating"), batch),
            };
        },
        context =>
        [
            StatusRow.Field("Sandboxes", TerminalValues.Text(context.Payload, Camel(nameof(TestAccountBatchUpdate.Sandboxes)))),
            StatusRow.Field("Expires", TerminalValues.Time(context.Payload, Camel(nameof(TestAccountBatchUpdate.AccessExpirationDate)))),
            StatusRow.Field("Tags", TerminalValues.Text(context.Payload, Camel(nameof(TestAccountBatchUpdate.Keywords)))),
            StatusRow.Field("Job ID", TerminalValues.Text(context.Payload, Camel(nameof(TestAccountBatchUpdate.JobId)))),
        ]);

    private static Line BatchName(JsonElement element, string property) =>
        Line.Plain($"Batch {TerminalValues.Text(element, Camel(property)).ToPlainText()}").In(StyleNames.GridValueSubject);

    private static Line State(JsonElement batch) =>
        TerminalValues.Read(batch, Camel(nameof(TestAccountBatch.IsComplete))) is { ValueKind: JsonValueKind.True or JsonValueKind.False }
            ? XboxPartnerCommandSupport.TestAccountState(IsComplete(batch))
            : TerminalValues.Missing;

    private static bool IsComplete(JsonElement batch) => IsTrue(batch, Camel(nameof(TestAccountBatch.IsComplete)));

    private static bool IsTrue(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.True };

    private static string Number(JsonElement element, string property) =>
        TerminalValues.Read(element, Camel(property)) is { ValueKind: JsonValueKind.Number } value ? value.GetRawText() : "?";

    // A date in UTC, as in Dec 4, 2026, for a column too narrow for the time.
    private static Line Date(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value
            && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
                ? Line.Plain(date.ToUniversalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture))
                : TerminalValues.Missing;

    private static string? String(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
