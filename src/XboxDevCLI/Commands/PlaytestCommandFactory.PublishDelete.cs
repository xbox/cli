// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static partial class PlaytestCommandFactory
{
    /// <summary>Exit code when the publish job finished, but the playtest's status is PublishFailed.</summary>
    internal const int PublishFailedExitCode = 2;

    /// <summary>Exit code when the publish was queued, but the wait ended before it finished.</summary>
    internal const int PublishNotFinishedExitCode = 4;

    internal static readonly TimeSpan PublishPollInterval = TimeSpan.FromSeconds(10);

    internal const string AgeRatingHint =
        "To fix this, complete the age-rating questionnaire in Partner Center.";

    /// <summary>Exit code when the delete was queued, but the wait ended before it finished.</summary>
    internal const int DeleteNotFinishedExitCode = PublishNotFinishedExitCode;

    private const string PublishFailedStatus = "PublishFailed";
    private const string DeletedStatus = "Deleted";

    private static Option<bool> CreateConfirmOption(string description) =>
        new("--confirm", "--yes", "-y") { Description = description };

    private static bool IsConfirmed(ParseResult result, Option<bool> confirm) =>
        result.GetResult(confirm) is { Implicit: false }
            ? result.GetValue(confirm)
            : result.GetValue(Program.ConfirmOption);

    private static Command CreatePublishCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var playtest = CreatePlaytestArgument();
        var confirm = CreateConfirmOption("Publish without asking first.");
        var noWait = new Option<bool>("--no-wait")
        {
            Description = "Return once the publish is queued.",
        };
        var timeout = TestAccountCommandFactory.CreateTimeoutOption("the publish to finish");
        var game = XboxPartnerGameResolver.CreateGameOptions();
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("publish", "Publish a playtest, and wait until it's scheduled or live")
        {
            playtest, confirm, noWait, timeout, game.StoreId, game.TitleId, seller, baseUrl,
        };
        command.Validators.Add(result =>
        {
            XboxPartnerGameResolver.RequireOneGame(result, game);
            if (result.GetFlag(noWait) && result.GetResult(timeout) is { Implicit: false })
            {
                result.AddError("--no-wait and --timeout cannot be combined.");
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, game, seller, baseUrl, clientFactory,
                async (client, url, sellerId, storeId) =>
                {
                    var log = StepLog.Start();
                    if (XboxPartnerGameResolver.IsNamedByStoreId(result, game))
                    {
                        log.Write(StatusRow.Done("Game", storeId));
                    }

                    var (id, summary) = await ReadPlaytestAsync(
                        log, client, url, sellerId, storeId, result.GetRequiredValue(playtest), cancellationToken,
                        includeWindow: true);
                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result,
                        $"playtest get {ShellQuoting.Quote(id)} {XboxPartnerGameResolver.FollowUpOption(result, game, storeId)}",
                        sellerId);
                    if (UsableEtag(log, summary.Etag, id) is not { } etag)
                    {
                        return 1;
                    }

                    var initialStatus = summary.Status;
                    var readiness = await log.RunAsync(
                        "Readiness",
                        "Checking XBOX services setup",
                        () => ReadReadinessAsync(result, client, url, sellerId, storeId, id, cancellationToken),
                        read => read switch
                        {
                            null => StatusRow.Info("Readiness", "Skipped", "The checks couldn't run"),
                            { Warnings.Count: 0 } => StatusRow.Done(
                                "Readiness", "Passed", Line.Join(read.Passed.Select(check => (Line?)Line.Plain(check)))),
                            _ => StatusRow.Warning("Readiness", $"{read.Warnings.Count} to review"),
                        });
                    var readinessWarnings = readiness?.Warnings;
                    foreach (var warning in readinessWarnings ?? [])
                    {
                        WriteMessage(log, warning);
                    }

                    var name = summary.Name ?? id;
                    if (!await log.ConfirmAsync(
                        IsConfirmed(result, confirm),
                        dependencies.Prompt,
                        readinessWarnings is { Count: > 0 } ? $"Publish \"{name}\" anyway?" : $"Publish \"{name}\"?",
                        cancellationToken))
                    {
                        return 1;
                    }

                    var correlationId = Guid.NewGuid().ToString();
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Publishing playtest {id} with If-Match {etag} and correlation ID {correlationId}.");
                    var sent = false;
                    var publishing = Stopwatch.StartNew();
                    string json;
                    try
                    {
                        json = await log.RunAsync(
                            "Publish",
                            $"Publishing {name}",
                            () => client.PublishPlaytestAsync(
                                url, sellerId, storeId, id, etag, correlationId, cancellationToken,
                                onSending: () => sent = true),
                            response => PlaytestFields.ReadMessages(response, "warnings").Count > 0
                                ? StatusRow.Warning("Publish", "Queued with warnings", JobDetail(response))
                                : XboxPartnerCommandSupport.ShowsJob(result, result.GetValue(noWait))
                                    ? StatusRow.Done("Publish", "Queued", JobDetail(response))
                                    : null,
                            outcomeUnknown: exception => sent && XboxPartnerCommandSupport.IsUncertainSubmission(exception));
                    }
                    catch (OperationCanceledException) when (!sent && cancellationToken.IsCancellationRequested)
                    {
                        log.Note($"Canceled before the request was sent, so playtest {id} wasn't published.");
                        return 1;
                    }
                    catch (XboxPartnerApiException exception)
                        when (exception.StatusCode == HttpStatusCode.UnprocessableEntity
                            && TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == "playtest_publish_blocked"
                            && PlaytestFields.ReadMessages(exception.ResponseBody, "validation") is { Count: > 0 } checks)
                    {
                        log.Write(StatusRow.Field("ID", id));
                        XboxPartnerCommandSupport.WriteCorrelationRow(exception.CorrelationId);
                        log.Note("The playtest wasn't published, because these checks failed:");
                        WriteChecks(log, checks);
                        return 1;
                    }
                    catch (XboxPartnerApiException exception)
                        when (exception.StatusCode == HttpStatusCode.PreconditionFailed)
                    {
                        XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
                        log.Note("The playtest changed after it was read, so it wasn't published. Read it again, check it, and retry. To read it, run:");
                        log.Note(recovery);
                        return 1;
                    }
                    catch (Exception exception) when (sent && XboxPartnerCommandSupport.IsUncertainSubmission(exception))
                    {
                        log.Note("The playtest publish was interrupted or its response could not be verified; "
                            + "it is unknown whether it was queued.");
                        log.Note($"Check the playtest's status before publishing again with: {recovery}");
                        XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken, correlationId);
                        return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
                    }
                    catch (XboxPartnerApiException)
                    {
                        log.Write(StatusRow.Field("ID", id));
                        throw;
                    }

                    WriteChecks(log, PlaytestFields.ReadMessages(json, "warnings"));
                    if (PlaytestFields.ReadResponseString(json, "publishJobId") is { Length: > 0 } jobId)
                    {
                        Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                            () => $"Publish job: {XboxPartnerCommandSupport.ForTerminal(jobId)}");
                    }

                    if (result.GetValue(noWait))
                    {
                        WriteResult(result, json, () =>
                            [StatusRow.Outcome("Queued", name, "Publishing continues on the service")]);
                        log.Note($"Check its status with: {recovery}");
                        return 0;
                    }

                    return await WaitForPlaytestAsync(
                        PublishWait(result, name, publishing), log, result, client, url, sellerId, storeId, id, initialStatus, etag,
                        TestAccountCommandFactory.ReadTimeout(result, timeout), recovery, dependencies,
                        cancellationToken);
                },
                cancellationToken,
                writing: true));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Stage: CommandStage.Experimental,
            Terminal: TerminalView.Rendered,
            Details:
                "Offers the playtest to its audiences from its start date. Ctrl+C stops waiting, not the publish.",
            Output:
                "Once the playtest is Scheduled, Live, or PublishFailed, the state it ended in, then its window, " +
                "audiences, packages, and share link; with --no-wait, that the publish is queued. --output json " +
                "writes the playtest as playtest get does, or with --no-wait, publishJobId and warnings. Nothing " +
                "is written to stdout on exit 1, 3, or 4.",
            Examples:
            [
                new("Publish a playtest", "xbox playtest publish 11111111-2222-3333-4444-555555555555 --store-id 9N0000000000"),
                new("Publish a playtest by its name", "xbox playtest publish \"Nod Arena alpha\" --store-id 9N0000000000"),
                new("Start publishing without waiting for it", "xbox playtest publish 11111111-2222-3333-4444-555555555555 --title-id 1234ABCD --no-wait"),
            ],
            ExitCodes:
            [
                new(0, "Scheduled or live, or queued with --no-wait."),
                new(1, "Not published: the request or a check refused it, or nothing was sent."),
                new(2, "The publish failed: the playtest is PublishFailed."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
                new(4, "Queued, but the wait ended before it finished. stderr gives a command to check it."),
            ]));
    }

    private static Command CreateDeleteCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var playtest = CreatePlaytestArgument();
        var confirm = CreateConfirmOption("Delete without asking first.");
        var game = XboxPartnerGameResolver.CreateGameOptions();
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var noWait = new Option<bool>("--no-wait")
        {
            Description = "Return once the delete is queued.",
        };
        var timeout = TestAccountCommandFactory.CreateTimeoutOption("the delete to finish");
        var command = new Command("delete", "Delete a playtest, and wait until it's deleted")
        {
            playtest, confirm, noWait, timeout, game.StoreId, game.TitleId, seller, baseUrl,
        };
        command.Validators.Add(result =>
        {
            XboxPartnerGameResolver.RequireOneGame(result, game);
            if (result.GetFlag(noWait) && result.GetResult(timeout) is { Implicit: false })
            {
                result.AddError("--no-wait and --timeout cannot be combined.");
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, game, seller, baseUrl, clientFactory,
                async (client, url, sellerId, storeId) =>
                {
                    var log = StepLog.Start();
                    if (XboxPartnerGameResolver.IsNamedByStoreId(result, game))
                    {
                        log.Write(StatusRow.Done("Game", storeId));
                    }

                    var (id, summary) = await ReadPlaytestAsync(
                        log, client, url, sellerId, storeId, result.GetRequiredValue(playtest), cancellationToken);
                    log.Write(StatusRow.Field("ID", id));
                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result,
                        $"playtest get {ShellQuoting.Quote(id)} {XboxPartnerGameResolver.FollowUpOption(result, game, storeId)}",
                        sellerId);
                    if (UsableEtag(log, summary.Etag) is not { } etag)
                    {
                        return 1;
                    }

                    var name = summary.Name ?? id;
                    log.Write(StatusRow.Warning(
                        "Delete",
                        "Can't be undone",
                        string.Equals(summary.Status, "Live", StringComparison.OrdinalIgnoreCase)
                            ? "Its players lose access to it"
                            : null));
                    if (!await log.ConfirmAsync(
                        IsConfirmed(result, confirm),
                        dependencies.Prompt,
                        $"Delete \"{name}\"?",
                        cancellationToken))
                    {
                        return 1;
                    }

                    var correlationId = Guid.NewGuid().ToString();
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Deleting playtest {id} with If-Match {etag} and correlation ID {correlationId}.");
                    var sent = false;
                    var deleting = Stopwatch.StartNew();
                    string json;
                    try
                    {
                        json = await log.RunAsync(
                            "Delete",
                            $"Deleting {name}",
                            () => client.DeletePlaytestAsync(
                                url, sellerId, storeId, id, etag, correlationId, cancellationToken,
                                onSending: () => sent = true),
                            response => IsDeleted(response) || !result.GetValue(noWait)
                                ? null
                                : StatusRow.Done("Delete", "Queued", JobDetail(response, "deleteJobId")),
                            outcomeUnknown: exception => sent && XboxPartnerCommandSupport.IsUncertainSubmission(exception));
                    }
                    catch (OperationCanceledException) when (!sent && cancellationToken.IsCancellationRequested)
                    {
                        log.Note($"Canceled before the request was sent, so playtest {id} wasn't deleted.");
                        return 1;
                    }
                    catch (XboxPartnerApiException exception)
                        when (exception.StatusCode == HttpStatusCode.PreconditionFailed)
                    {
                        XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
                        log.Note("The playtest changed after it was read, or a delete is already queued. "
                            + "Wait a minute, then read it again before deleting again. To read it, run:");
                        log.Note(recovery);
                        return 1;
                    }
                    catch (Exception exception) when (sent && XboxPartnerCommandSupport.IsUncertainSubmission(exception))
                    {
                        log.Note("The playtest delete was interrupted or its response could not be verified; "
                            + "it is unknown whether it was queued.");
                        log.Note($"Check the playtest before deleting again with: {recovery}");
                        XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken, correlationId);
                        return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
                    }

                    if (IsDeleted(json))
                    {
                        WriteResult(result, json, () => [StepLog.WithElapsed(StatusRow.Outcome("Deleted", name), deleting.Elapsed)]);
                        return 0;
                    }

                    if (result.GetValue(noWait))
                    {
                        WriteResult(result, json, () =>
                            [StatusRow.Outcome("Queued", name, "Deleting continues on the service")]);
                        log.Note($"Check it with: {recovery}");
                        return 0;
                    }

                    return await WaitForPlaytestAsync(
                        DeleteWait(result, name, json, deleting), log, result, client, url, sellerId, storeId, id,
                        summary.Status, etag, TestAccountCommandFactory.ReadTimeout(result, timeout),
                        recovery, dependencies, cancellationToken);
                },
                cancellationToken,
                writing: true));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Stage: CommandStage.Experimental,
            Terminal: TerminalView.Rendered,
            Details: "You can't undo the delete. Ctrl+C stops waiting, not the delete.",
            Output:
                "Once the playtest is deleted, that it's deleted; with --no-wait, that the delete is queued. " +
                "--output json writes the delete response, with its status. Nothing is written to stdout on exit " +
                "1, 3, or 4.",
            Examples:
            [
                new("Delete a playtest", "xbox playtest delete 11111111-2222-3333-4444-555555555555 --store-id 9N0000000000"),
                new("Start deleting without waiting for it", "xbox playtest delete 11111111-2222-3333-4444-555555555555 --title-id 1234ABCD --no-wait"),
            ],
            ExitCodes:
            [
                new(0, "Deleted, or queued with --no-wait."),
                new(1, "Not deleted: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
                new(4, "Queued, but the wait ended before it finished. stderr gives a command to check it."),
            ]));
    }

    private sealed record Readiness(IReadOnlyList<string> Warnings, IReadOnlyList<string> Passed);

    // The checks only advise, so failing to read them, for example from a service that doesn't
    // offer them yet, never stops the publish. Null when they couldn't run.
    private static async Task<Readiness?> ReadReadinessAsync(
        ParseResult result,
        XboxPartnerClient client,
        string url,
        string sellerId,
        string storeId,
        string id,
        CancellationToken cancellationToken)
    {
        try
        {
            var body = await client.GetPlaytestReadinessAsync(url, sellerId, storeId, id, cancellationToken);
            return PlaytestFields.ReadReadinessWarnings(body) is { } warnings
                ? new Readiness(warnings, PlaytestFields.ReadPassedChecks(body))
                : null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                () => $"Reading the checks before publishing failed: {XboxPartnerCommandSupport.ForTerminal(exception.Message)}");
            return null;
        }
    }

    // Finds the playtest by its ID or name and reads it, as a step that names it and says what it is:
    // "✓ Playtest   Nod Arena alpha   Draft · 2 audiences · Dec 4 → Dec 18, 2026 UTC".
    private static async Task<(string Id, PlaytestFields.PlaytestSummary Summary)> ReadPlaytestAsync(
        StepLog log,
        XboxPartnerClient client,
        string url,
        string sellerId,
        string storeId,
        string value,
        CancellationToken cancellationToken,
        bool includeWindow = false)
    {
        var finding = IsPlaytestName(value);
        var id = string.Empty;
        var json = await log.RunAsync(
            "Playtest",
            () => finding ? "Finding playtest" : "Reading playtest",
            async () =>
            {
                id = (await new PlaytestFinder(client, url, sellerId, storeId, showProgress: false)
                    .FindAsync(value, cancellationToken)).Id;
                finding = false;
                var read = await client.GetPlaytestAsync(url, sellerId, storeId, id, cancellationToken);
                PlaytestFields.ReadSummary(read);
                return read;
            },
            read =>
            {
                using var document = JsonDocument.Parse(read);
                var playtest = document.RootElement;
                return StatusRow.Done(
                    "Playtest",
                    PlaytestTerminalViews.Name(playtest).In(StyleNames.GridValueSubject),
                    PlaytestTerminalViews.Summary(playtest, includeWindow));
            });
        return (id, PlaytestFields.ReadSummary(json));
    }

    // The etag goes into If-Match, so it must be one exact etag. Without one, the gateway would act
    // on whatever version it reads, which is not the version the user confirmed.
    // Publish shows the playtest's ID only in its result, so it passes the ID to show it here instead.
    private static string? UsableEtag(StepLog log, string? etag, string? id = null)
    {
        if (QuoteEtag(etag) is { } quoted)
        {
            return quoted;
        }

        if (id is not null)
        {
            log.Write(StatusRow.Field("ID", id));
        }

        log.Write(StatusRow.Failed("ETag", "Missing"));
        log.Note("The playtest was read without a usable etag, so it wasn't changed. Try again later.");
        return null;
    }

    private static void WriteChecks(StepLog log, IReadOnlyList<XboxLiveValidationMessage> messages)
    {
        foreach (var message in messages)
        {
            WriteMessage(log, XboxLiveValidationMessages.Format(message));
            if (string.Equals(message.Error, PlaytestFields.MissingAgeRatingsCode, StringComparison.OrdinalIgnoreCase))
            {
                log.Note(AgeRatingHint);
            }
        }
    }

    // A service message under the row it belongs to, a line per line it has.
    private static void WriteMessage(StepLog log, string message)
    {
        foreach (var line in TerminalText.MultiLine(message).Split('\n'))
        {
            log.Write(StatusRow.Field(string.Empty, line));
        }
    }

    private static Line? JobDetail(string response, string property = "publishJobId") =>
        PlaytestFields.ReadResponseString(response, property) is { Length: > 0 } job ? $"job {job}" : null;

    private static bool IsDeleted(string deleteResponse) =>
        string.Equals(PlaytestFields.ReadDeleteStatus(deleteResponse), DeletedStatus, StringComparison.OrdinalIgnoreCase);

    // The command's result: the response as JSON for --output json, or rows under its steps.
    private static void WriteResult(ParseResult result, string json, Func<IEnumerable<StatusRow>> rows) =>
        ResultWriter.WriteAfterSteps(json, OutputOptions.From(result), rows, Console.Out, Console.Error, envelope: false);

    // What a playtest that finished publishing is: "● Live   First Look   Open to audiences  [12s]",
    // then its window, audiences, and packages.
    private static IReadOnlyList<StatusRow> PublishedRows(string json, string? status, TimeSpan elapsed)
    {
        using var document = JsonDocument.Parse(json);
        var playtest = document.RootElement;
        var name = PlaytestTerminalViews.Name(playtest);
        var head = status switch
        {
            _ when string.Equals(status, PublishFailedStatus, StringComparison.OrdinalIgnoreCase) => new StatusRow(
                Glyph.Failed,
                Line.Styled("Failed", StyleNames.StatusFailed),
                name.In(StyleNames.GridValueSubject),
                PlaytestFields.ReadSummary(json).ErrorCode is { Length: > 0 } code ? Line.Styled($"error code {code}", StyleNames.GridDetail) : null),
            _ when string.Equals(status, "Live", StringComparison.OrdinalIgnoreCase) =>
                StatusRow.Outcome("Live", name, "Open to audiences"),
            _ => StatusRow.Outcome(status ?? "Scheduled", name, "Opens on its start date"),
        };
        return [StepLog.WithElapsed(head, elapsed), .. PlaytestTerminalViews.Fields(playtest, name: false, etag: false)];
    }

    /// <summary>What a playtest wait is waiting for, and what ends it.</summary>
    /// <param name="Goal">The finished state for messages, such as "published".</param>
    /// <param name="Activity">The running operation for messages, such as "Publishing".</param>
    /// <param name="Start">The first state the wait shows, such as "Queued".</param>
    /// <param name="Finish">Given a read, returns what writes the result and returns the exit code when the
    /// wait is over, or null to keep waiting. It runs after the step settles.</param>
    /// <param name="SkipsOldVersion">Whether reads of the version from before the operation are skipped,
    /// because their status could be mistaken for its result.</param>
    /// <param name="OnNotFound">When set, a read that answers 404 ends the wait, and this writes the result
    /// and returns the exit code.</param>
    private sealed record PlaytestWait(
        string Goal,
        string Activity,
        string Start,
        Func<string, PlaytestFields.PlaytestSummary, Func<int>?> Finish,
        bool SkipsOldVersion,
        Func<int>? OnNotFound = null);

    private static PlaytestWait PublishWait(ParseResult result, string name, Stopwatch publishing) => new(
        "published",
        "Publishing",
        "Queued",
        (json, summary) =>
        {
            if (string.Equals(summary.Status, "Scheduled", StringComparison.OrdinalIgnoreCase)
                || string.Equals(summary.Status, "Live", StringComparison.OrdinalIgnoreCase))
            {
                return () =>
                {
                    WriteResult(result, json, () => PublishedRows(json, summary.Status, publishing.Elapsed));
                    return 0;
                };
            }

            if (string.Equals(summary.Status, PublishFailedStatus, StringComparison.OrdinalIgnoreCase))
            {
                return () =>
                {
                    WriteResult(result, json, () => PublishedRows(json, summary.Status, publishing.Elapsed));
                    return PublishFailedExitCode;
                };
            }

            return null;
        },
        SkipsOldVersion: true);

    // The playtest shows Deleted, then answers 404 once the record is gone. No status says a delete
    // failed, and a queued delete can still show the old status, so any other status keeps waiting.
    // Only a delete sets Deleted, so no read is skipped as old, even if the service keeps the etag.
    private static PlaytestWait DeleteWait(ParseResult result, string name, string deleteJson, Stopwatch deleting)
    {
        int Deleted()
        {
            WriteResult(result, deleteJson, () => [StepLog.WithElapsed(StatusRow.Outcome("Deleted", name), deleting.Elapsed)]);
            return 0;
        }

        return new(
            "deleted",
            "Deleting",
            "Deleting",
            (_, summary) => string.Equals(summary.Status, DeletedStatus, StringComparison.OrdinalIgnoreCase)
                ? Deleted
                : null,
            SkipsOldVersion: false,
            OnNotFound: Deleted);
    }

    /// <summary>
    /// Reads the playtest until <paramref name="wait"/> says the operation finished, or the timeout
    /// passes. The wait runs on <see cref="XboxPartnerPoller"/>, which retries transient read failures.
    /// It's a step that shows the states the playtest passes through, as in
    /// <c>Queued → Scheduled → Live</c>.
    /// </summary>
    private static async Task<int> WaitForPlaytestAsync(
        PlaytestWait wait,
        StepLog log,
        ParseResult result,
        XboxPartnerClient client,
        string url,
        string sellerId,
        string storeId,
        string id,
        string? initialStatus,
        string initialEtag,
        TimeSpan timeout,
        string recovery,
        XboxPartnerJobDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var stillRunning = $"{wait.Activity} may still be running on the service. Check its status with: {recovery}";
        var arrow = $" {Symbols.Arrow.Text(log.Unicode)} ";
        var states = wait.Start;
        var status = initialStatus;
        var changed = false;
        Func<int>? finish = null;
        try
        {
            var finished = await log.RunAsync(
                "Status",
                () => states,
                () => XboxPartnerPoller.PollAsync<string?>(
                    async token =>
                    {
                        try
                        {
                            return await client.GetPlaytestAsync(url, sellerId, storeId, id, token);
                        }
                        catch (XboxPartnerApiException exception)
                            when (exception.StatusCode == HttpStatusCode.NotFound && wait.OnNotFound is not null
                                && !XboxPartnerErrorGuidance.IsGameNotFound(exception))
                        {
                            return null;
                        }
                    },
                    json =>
                    {
                        if (json is null)
                        {
                            finish = wait.OnNotFound;
                            return true;
                        }

                        var summary = PlaytestFields.ReadSummary(json);

                        // A read that still carries the etag from before the publish is the old version, whatever
                        // its status, so it says nothing about this publish. A read without an etag proves a new
                        // version only by a status other than the one read before publishing, so republishing a
                        // PublishFailed playtest never reports the earlier failure.
                        var readEtag = QuoteEtag(summary.Etag);
                        if (wait.SkipsOldVersion
                            && (readEtag == initialEtag
                                || (readEtag is null && !changed
                                    && string.Equals(summary.Status, initialStatus, StringComparison.OrdinalIgnoreCase))))
                        {
                            return false;
                        }

                        changed = true;

                        if (!string.Equals(summary.Status, status, StringComparison.OrdinalIgnoreCase))
                        {
                            status = summary.Status;
                            states += arrow + XboxPartnerCommandSupport.ForTerminal(status ?? "unknown");
                        }

                        finish = wait.Finish(json, summary);
                        return finish is not null;
                    },
                    failedReadRetryAfter => failedReadRetryAfter is { } retryAfter
                        ? TestAccountJobWaiter.Clamp(retryAfter)
                        : PublishPollInterval,
                    timeout,
                    dependencies.DelayAsync,
                    dependencies.GetUtcNow,
                    cancellationToken),
                done => done
                    ? null
                    : StatusRow.Warning(
                        "Status",
                        $"Still {XboxPartnerCommandSupport.ForTerminal(status ?? "unknown")}",
                        $"not {wait.Goal} within {TestAccountCommandFactory.FormatDuration(timeout)}"));

            if (finished)
            {
                return finish!();
            }

            log.Note(stillRunning);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Note($"Stopped waiting. {stillRunning}");
        }
        catch (XboxPartnerApiException exception) when (XboxPartnerErrorGuidance.IsGameNotFound(exception))
        {
            XboxPartnerCommandSupport.WriteGatewayError(
                exception, result, XboxPartnerErrorGuidance.DescribeGameNotFound(exception.RequestUri), exception.CorrelationId);
            log.Note($"Could not read playtest {id}. {stillRunning}");
        }
        // Any read failure leaves the operation running on the service; report it with the way to
        // check rather than crash.
        catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception))
        {
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            log.Note($"Could not read playtest {id}. {stillRunning}");
        }

        return PublishNotFinishedExitCode;
    }
}
