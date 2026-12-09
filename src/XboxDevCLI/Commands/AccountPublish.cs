// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// <c>xbl config publish --scope account</c>: publishes the seller account's configuration, such as its
/// relying parties and business partners. XBOX services report no status for an account publish, so the
/// wait reads the account's published version instead, which a publish that fails leaves unchanged. Any
/// publish of the account raises it, so a rise says only that this publish or another one committed.
/// </summary>
internal static class AccountPublish
{
    private const string RunningStatus = "Running";

    /// <summary>
    /// Asks first unless <paramref name="validateOnly"/> or <paramref name="confirmed"/>, sends the publish, and
    /// writes its result. When <paramref name="follow"/> is set and a publish starts, says how to check it, and
    /// waits for it unless <see cref="PublishFollowUp.Timeout"/> is null.
    /// </summary>
    internal static async Task<int> RunAsync(
        XboxPartnerClient client,
        long? sellerId,
        bool validateOnly,
        bool confirmed,
        TerminalPrompt prompt,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        string recoveryOptions,
        PublishFollowUp? follow,
        CancellationToken cancellationToken)
    {
        if (!validateOnly && !confirmed)
        {
            try
            {
                if (!await ConfirmAsync(sellerId, prompt, stderr, cancellationToken).ConfigureAwait(false))
                {
                    return 1;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                PublishCommandFactory.WriteCanceled(stderr);
                return 1;
            }
        }

        var log = new StepLog(TerminalStream.For(stderr));

        string check = $"{CliIdentity.CommandName} xbl config status --scope account" +
            (sellerId is { } seller ? $" --seller-id {seller.ToString(CultureInfo.InvariantCulture)}" : "") +
            recoveryOptions;
        var sent = false;
        string? sentCorrelationId = null;
        var publishing = Stopwatch.StartNew();
        try
        {
            XboxPartnerOperationResult<XboxLiveAccountPublishResponse> response;
            try
            {
                response = await log.RunAsync(
                    validateOnly ? "Validate" : "Publish",
                    Describe(validateOnly),
                    () => client.PublishXboxLiveAccountConfigurationAsync(
                        sellerId,
                        validateOnly,
                        cancellationToken,
                        onSending: correlationId =>
                        {
                            sent = true;
                            sentCorrelationId = correlationId;
                        }),
                    _ => null,
                    settleFailure: false).ConfigureAwait(false);
            }
            catch (Exception ex) when (!validateOnly && sent && XboxPartnerCommandSupport.IsUncertainSubmission(ex))
            {
                XboxPartnerCommandSupport.WriteUncertainCause(ex, stderr, cancellationToken, sentCorrelationId);
                log.Write(StatusRow.Warning("Publish", "Outcome unknown", "It is unknown whether the account publish started"));
                WriteHowToCheck(log, check);
                return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
            }

            XboxLiveAccountPublishResponse result = response.Value;
            PublishCommandFactory.WriteDiagnostics(result.Validation, stderr);
            if (string.Equals(result.Status, PublishCommandFactory.AlreadyPublishedStatus, StringComparison.OrdinalIgnoreCase))
            {
                log.Write(StatusRow.Info(
                    "Publish", "Not started", "Nothing changed in the account configuration since its last publish"));
            }

            string body = response.Body;
            string status = result.Status!;
            ulong? published = null;
            if (follow is not null &&
                string.Equals(result.Status, RunningStatus, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(result.JobId))
            {
                string job = XboxPartnerCommandSupport.ForTerminal(result.JobId);
                StatusRow? started = StatusRow.Done("Publish", "Started", $"job {job}");
                if (XboxPartnerCommandSupport.ShowsJob(output.ParseResult, follow.Timeout is null, stderr))
                {
                    log.Write(started);
                    started = null;
                }

                if (follow.Timeout is not { } timeout)
                {
                    log.Note($"Publishing continues on the service. Check it with: {check}");
                }
                else
                {
                    published = await WaitAsync(
                        client, sellerId, result.PreviousPublishedVersion, job, started, timeout, follow.Dependencies,
                        check, stderr, log, cancellationToken).ConfigureAwait(false);
                    if (published is null)
                    {
                        return PublishCommandFactory.PublishNotFinishedExitCode;
                    }

                    // The job's own outcome is unknown, so status stays the publish's Running.
                    JsonObject finished = JsonNode.Parse(body)!.AsObject();
                    finished["publishedVersion"] = published.Value;
                    body = finished.ToJsonString();
                    log.Write(StatusRow.Done(
                        "Publish",
                        string.Create(CultureInfo.InvariantCulture, $"Version {published.Value}"),
                        "The account's published version rose"));
                    log.Note(
                        "This publish or another one committed. XBOX services start using the published " +
                        "configuration once it reaches them, which the CLI can't see.");
                }
            }

            if (output.IsTerminal)
            {
                ResultWriter.WriteAfterSteps(
                    body,
                    output,
                    () => XboxLiveTerminalViews.Published(
                        "Account configuration",
                        source: null,
                        validateOnly,
                        published is null ? status : "Success",
                        (published ?? result.SourceVersion)?.ToString(CultureInfo.InvariantCulture),
                        result.JobId,
                        message: null),
                    stdout,
                    stderr,
                    envelope: false,
                    elapsed: published is null ? null : publishing.Elapsed);
                return 0;
            }

            stdout.WriteLine(output.TableView is not null
                ? XboxPartnerTableFormatter.FormatRows(
                    output.TableView,
                    [
                        [
                            status,
                            "account",
                            "account",
                            validateOnly.ToString(),
                            result.SourceVersion?.ToString(CultureInfo.InvariantCulture) ?? "latest",
                        ],
                    ])
                : PlayFabApiClient.FormatJson(body, output.IsCompact));
            return 0;
        }
        catch (OperationCanceledException) when (!validateOnly && !sent && cancellationToken.IsCancellationRequested)
        {
            log.Note("Canceled before the request was sent, so the account publish didn't start.");
            return 1;
        }
    }

    /// <summary>
    /// Says how to tell whether the draft is live once the CLI lost track of a publish. The published version
    /// can't tell, because another publish of the account raises it too, and a save since the publish keeps
    /// hasChanges true even when the publish landed. Running it again is safe, because the service publishes only
    /// what isn't live yet, and starts nothing once it is.
    /// </summary>
    private static void WriteHowToCheck(StepLog log, string check)
    {
        log.Note($"Check with: {check}");
        log.Note(
            "The draft is live if hasChanges is false. If not, running the publish again is safe, because it " +
            "publishes only what isn't live yet.");
    }

    private static string Describe(bool validateOnly) =>
        validateOnly ? "Validating the account publish" : "Publishing the account configuration";

    /// <summary>
    /// Says what the publish changes, and asks at a terminal. Without one it refuses. The account's
    /// configuration reaches RETAIL, as the title-wide configuration does.
    /// </summary>
    private static Task<bool> ConfirmAsync(
        long? sellerId,
        TerminalPrompt prompt,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var log = new StepLog(TerminalStream.For(stderr));
        log.Write(StatusRow.Info(
            "Publish",
            "Account configuration",
            Line.Join([
                Line.Plain("latest working configuration"),
                sellerId is { } seller ? Line.Plain($"seller {seller.ToString(CultureInfo.InvariantCulture)}") : null,
            ])));
        ErrorWriter.WriteWarning(
            "The account's configuration applies to the whole seller account, in every sandbox, RETAIL included.", stderr);
        return log.ConfirmAsync(
            confirmed: false, prompt, "Publish the account configuration?", cancellationToken, "Nothing was published");
    }

    /// <summary>
    /// Reads the account's published version, as config status does, until it passes
    /// <paramref name="previous"/>, the one before the publish, or <paramref name="timeout"/> passes. Returns
    /// the new version, or null after saying on stderr why waiting ended and how to tell whether the draft is live.
    /// Waiting that ends without the new version writes <paramref name="started"/>, the row naming the job, first,
    /// unless it's null because it was written already.
    /// </summary>
    private static async Task<ulong?> WaitAsync(
        XboxPartnerClient client,
        long? sellerId,
        ulong? previous,
        string job,
        StatusRow? started,
        TimeSpan timeout,
        XboxPartnerJobDependencies dependencies,
        string check,
        TextWriter stderr,
        StepLog log,
        CancellationToken cancellationToken)
    {
        string waited = TestAccountCommandFactory.FormatDuration(timeout);
        ulong? published = null;
        try
        {
            await log.RunAsync(
                "Publish",
                Describe(validateOnly: false),
                () => XboxPartnerPoller.PollAsync(
                    async token => XboxPartnerCommandSupport.DeserializeResponse<XboxLiveConfigurationGetResponse>(
                        await PublishCommandFactory.ReadStatusAsync(() => client.GetXboxLiveConfigurationStatusAsync(
                            sellerId, XboxLiveScope.Account, null, null, token)).ConfigureAwait(false),
                        "configuration status").PublishedVersion,
                    version =>
                    {
                        published = version > (previous ?? 0) ? version : null;
                        return published is not null;
                    },
                    retryAfter => retryAfter is { } after
                        ? TestAccountJobWaiter.Clamp(after)
                        : TestAccountJobWaiter.DefaultInterval,
                    timeout,
                    dependencies.DelayAsync,
                    dependencies.GetUtcNow,
                    cancellationToken),
                _ => null,
                settleFailure: false,
                // No held row means the job showed at once, so the wait shows too.
                waiting: started is null
                    ? StatusRow.Info("Wait", $"Up to {waited}", "for the account's published version to rise")
                    : null).ConfigureAwait(false);

            if (published is not null)
            {
                return published;
            }

            WriteStarted();
            log.Write(StatusRow.Warning("Publish", "Not landed", $"Job {job} didn't land within {waited}"));
            log.Note("It might still be running, or it might have failed; XBOX services don't report which.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            WriteStarted();
            log.Write(StatusRow.Warning("Publish", "Stopped waiting", $"job {job}"));
        }
        catch (XboxPartnerApiException exception)
        {
            WriteStarted();
            XboxPartnerCommandSupport.WriteProblem(
                XboxPartnerCommandErrorFormatter.Format(exception, compact: true), stderr);
            log.Write(StatusRow.Warning("Publish", "Unreadable", "Couldn't read the account's published version"));
        }
        catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception))
        {
            WriteStarted();
            XboxPartnerCommandSupport.WriteError(
                $"Request failed: {TerminalText.SingleLine(exception.Message)}",
                (exception as XboxPartnerResponseException)?.CorrelationId ?? XboxPartnerClient.TransportCorrelationId(exception),
                stderr);
            log.Write(StatusRow.Warning("Publish", "Unreadable", "Couldn't read the account's published version"));
        }

        WriteHowToCheck(log, check);
        return null;

        void WriteStarted()
        {
            if (started is not null)
            {
                log.Write(started);
            }
        }
    }
}
