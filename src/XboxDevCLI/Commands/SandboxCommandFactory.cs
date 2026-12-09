// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// Builds the root sandbox namespace. Sandboxes belong to the Partner Center account and isolate
/// Store products as well as XBOX services, so they are not nested under <c>xbl</c>.
/// </summary>
internal static class SandboxCommandFactory
{
    /// <summary>The creation job failed, which can leave the sandbox's state unknown.</summary>
    internal const int JobFailedExitCode = 2;

    /// <summary>
    /// The creation job was accepted but the command stopped before confirming the sandbox: the wait
    /// timed out or was canceled, polling failed, or the created sandbox could not be read back.
    /// Matches <c>test-account batch create</c>.
    /// </summary>
    internal const int WaitEndedExitCode = 4;

    public static Command Create() =>
        Create(clientFactory: null);

    internal static Command Create(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies? creationDependencies = null)
    {
        var sandbox = new Command("sandbox", "List, get, and create XBOX sandboxes");
        sandbox.Subcommands.Add(CreateListCommand(clientFactory));
        sandbox.Subcommands.Add(CreateGetCommand(clientFactory));
        sandbox.Subcommands.Add(CreateCreateCommand(
            clientFactory, creationDependencies ?? XboxPartnerJobDependencies.Default));
        return sandbox.Requires(CommandRequirement.Authentication).Calls(ServiceEndpoints.XboxPartner);
    }

    private static bool TryNormalize(string? value, bool forCreate, out string normalized) =>
        forCreate
            ? XboxSandboxId.TryNormalizeForCreate(value, out normalized)
            : XboxSandboxId.TryNormalizeForRead(value, out normalized);

    private static string FormatDescription(bool forCreate) =>
        forCreate ? XboxSandboxId.CreateFormatDescription : XboxSandboxId.ReadFormatDescription;

    private static Argument<string> CreateSandboxIdArgument(string description, bool forCreate)
    {
        var argument = new Argument<string>("sandbox-id") { Description = description };
        argument.Validators.Add(result =>
        {
            if (result.Tokens.Count == 0)
            {
                return;
            }

            var value = result.Tokens[0].Value;
            if (XboxSandboxId.IsNumber(value))
            {
                if (!XboxSandboxId.TryNormalizeNumber(value, out var number))
                {
                    result.AddError($"Invalid sandbox number '{value}'. {XboxSandboxId.NumberFormatDescription}");
                }
                else if (forCreate && XboxSandboxId.IsReservedNumber(number))
                {
                    result.AddError(
                        $"Sandbox number {number} is reserved for Isolated sandboxes, so it can't be created. " +
                        "Choose another number.");
                }
            }
            else if (!TryNormalize(value, forCreate, out _))
            {
                result.AddError($"Invalid sandbox ID '{value}'. {FormatDescription(forCreate)}");
            }
        });
        return argument;
    }

    /// <summary>
    /// Returns the sandbox ID to use: a sandbox ID as normalized, or a sandbox number joined to the
    /// seller's account moniker, which is read only for a number. With <paramref name="changes"/>,
    /// it writes a row naming the sandbox a number resolved to, even with <c>--confirm</c>; without
    /// it, only <c>--verbose</c> names it. <c>pc sandbox set</c> passes false and writes its own row.
    /// </summary>
    internal static async Task<string?> ResolveSandboxIdAsync(
        ParseResult result,
        string value,
        bool forCreate,
        bool changes,
        XboxPartnerClient client,
        string baseUrl,
        string sellerId,
        CancellationToken cancellationToken)
    {
        if (!XboxSandboxId.TryNormalizeNumber(value, out var number))
        {
            TryNormalize(value, forCreate, out var id);
            return id;
        }

        var moniker = await ReadMonikerAsync(
            result, client, baseUrl, sellerId,
            $"to resolve sandbox number {number}",
            $"Sandbox number {number} could not be resolved",
            cancellationToken);
        var resolved = $"{moniker}.{number}";
        if (!TryNormalize(resolved, forCreate, out var normalized))
        {
            ErrorWriter.WriteMessage(
                $"Sandbox number {number} resolves to '{XboxPartnerCommandSupport.ForTerminal(resolved)}' " +
                $"for seller {sellerId}, which isn't a valid sandbox ID here. {FormatDescription(forCreate)}",
                Console.Error);
            return null;
        }

        // A command that changes something always shows the ID it filled in, even with --confirm.
        if (changes)
        {
            StepLog.Start().Write(StatusRow.Info("Sandbox", $"Sandbox number {number} is sandbox {normalized}."));
        }
        else
        {
            Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                () => $"Sandbox number {number} is sandbox {normalized}.");
        }

        return normalized;
    }

    /// <summary>
    /// Returns the ID of the seller's lowest-numbered sandbox that the listing doesn't show and that
    /// can be created, or <see langword="null"/> after explaining why there's none.
    /// </summary>
    private static async Task<string?> ChooseSandboxIdAsync(
        ParseResult result,
        XboxPartnerClient client,
        string baseUrl,
        string sellerId,
        CancellationToken cancellationToken)
    {
        const string NotChosen = "A sandbox number could not be chosen";
        var moniker = await ReadMonikerAsync(
            result, client, baseUrl, sellerId, "to choose a sandbox number", NotChosen, cancellationToken);
        if (!XboxSandboxId.TryNormalizeForCreate($"{moniker}.0", out _))
        {
            ErrorWriter.WriteMessage(
                $"The account moniker for seller {sellerId}, '{XboxPartnerCommandSupport.ForTerminal(moniker)}', " +
                $"doesn't form a sandbox ID that can be created. {XboxSandboxId.CreateFormatDescription}",
                Console.Error);
            return null;
        }

        IReadOnlyList<XboxPartnerSandboxSummary> sandboxes;
        try
        {
            Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                () => $"Listing sandboxes for seller {sellerId}, following every page, to choose a sandbox number.");
            string json;
            using (var progress = ListProgress.Start("Reading sandboxes"))
            {
                json = await client.ListSandboxesAsync(baseUrl, sellerId, cancellationToken, progress.PageRead);
            }

            sandboxes = XboxPartnerCommandSupport.DeserializeResponse<List<XboxPartnerSandboxSummary>>(json, "sandbox list");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && XboxPartnerCommandSupport.IsRequestError(exception))
        {
            StepLog.Start().Note(
                $"{NotChosen}, because the sandboxes of seller {sellerId} could not be listed." +
                Advice(exception, sellerId, "Pass a sandbox number or ID instead of --free-number."));
            throw;
        }

        var id = XboxSandboxId.LowestFreeId(moniker, sandboxes.Select(sandbox => sandbox.SandboxId));
        if (id is null)
        {
            ErrorWriter.WriteMessage(
                $"Seller {sellerId} has no free sandbox number: every number from 0 to 999 under " +
                $"{XboxPartnerCommandSupport.ForTerminal(moniker.ToUpperInvariant())} is taken or reserved.",
                Console.Error);
            return null;
        }

        return id;
    }

    /// <summary>
    /// Reads the seller's account moniker, or explains why it couldn't be read and what to do
    /// instead (see Advice), and rethrows.
    /// </summary>
    internal static async Task<string> ReadMonikerAsync(
        ParseResult result,
        XboxPartnerClient client,
        string baseUrl,
        string sellerId,
        string purpose,
        string failure,
        CancellationToken cancellationToken)
    {
        try
        {
            Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                () => $"Reading the account moniker for seller {sellerId} {purpose}.");
            var moniker = await client.GetAccountMonikerAsync(baseUrl, sellerId, cancellationToken);
            return moniker.Trim();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && XboxPartnerCommandSupport.IsRequestError(exception))
        {
            var list = XboxPartnerCommandSupport.BuildRecoveryCommand(result, "sandbox list", sellerId);
            StepLog.Start().Note(
                $"{failure}, because the account moniker for seller {sellerId} could not be read." +
                Advice(exception, sellerId, $"Pass the full sandbox ID instead. To see the seller's sandbox IDs, run: {list}"));
            throw;
        }
    }

    /// <summary>
    /// What to do after a request that a sandbox number or --free-number needs fails:
    /// <paramref name="instead"/>, which avoids the request, unless the failure stops that too.
    /// </summary>
    private static string Advice(Exception exception, string sellerId, string instead) => exception switch
    {
        // The refusal's own rows say where to start, so access to the seller isn't the fix.
        XboxPartnerApiException apiException when XboxPartnerErrorGuidance.IsNoSeller(apiException) => string.Empty,
        // A refused sign-in or seller isn't something to route around with other input.
        XboxPartnerApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
            $" Check that you're signed in and have access to seller {sellerId}.",
        // Sign-in and local failures stop every request, and are reported on their own.
        _ when StopsEveryRequest(exception) => string.Empty,
        _ => " " + instead,
    };

    /// <summary>
    /// Whether <paramref name="exception"/> would stop any request, such as being signed out or
    /// having no seller, so <see cref="Advice"/> doesn't suggest another request instead.
    /// </summary>
    private static bool StopsEveryRequest(Exception exception) =>
        exception is XboxPartnerApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
            or MsalException or InvalidOperationException or ArgumentException or UnauthorizedAccessException;

    private static Command CreateListCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory)
    {
        var owned = new Option<bool>("--owned")
        {
            Description = "Only the seller's own sandboxes, leaving out global ones such as RETAIL.",
        };
        var type = new Option<string?>("--type")
        {
            Description = "Only shared or isolated sandboxes.",
        };
        type.AcceptOnlyFromAmong("shared", "isolated");
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("list", "List the XBOX sandboxes available to a Partner Center seller")
        {
            owned, type, seller, baseUrl,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Listing sandboxes for seller {sellerId}, following every page.");
                    string json;
                    using (var progress = ListProgress.Start("Reading sandboxes"))
                    {
                        json = await client.ListSandboxesAsync(url, sellerId, cancellationToken, progress.PageRead);
                    }

                    var ownedOnly = result.GetValue(owned);
                    var typeFilter = result.GetValue(type);
                    if (ownedOnly || typeFilter is not null)
                    {
                        json = FilterSandboxes(json, ownedOnly, typeFilter);
                    }

                    json = $"{{\"sandboxes\":{json}}}";
                    var output = OutputOptions.From(result);
                    if (output.TableView is { } view)
                    {
                        using var document = JsonDocument.Parse(json);
                        Console.WriteLine(TableFormatter.Format(document.RootElement, view));
                    }
                    else
                    {
                        ResultWriter.Write(json, output, Console.Out, Console.Error, envelope: false);
                    }

                    return 0;
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "A row for each sandbox: its ID, type (Shared, Isolated, or Unknown), and whether it's global. " +
                "--output json writes a sandboxes array, as Partner Center's Sandboxes page lists them, with " +
                "sandboxId, type, sellerId, and global.",
            Examples:
            [
                new("List the seller's sandboxes and the global ones", "xbox sandbox list --output table"),
                new("List only the seller's own Shared sandboxes", "xbox sandbox list --owned --type shared"),
            ],
            Table: XboxPartnerCommandSupport.SandboxTableView,
            Terminal: ListView));
    }

    private static Command CreateGetCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory)
    {
        var sandboxId = CreateSandboxIdArgument(
            "Sandbox ID, such as ABCDEF.1 or RETAIL, or its number in the seller's account, such as 1.",
            forCreate: false);
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("get", "Get one XBOX sandbox by ID or number")
        {
            sandboxId, seller, baseUrl,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var id = await ResolveSandboxIdAsync(
                        result, result.GetValue(sandboxId)!, forCreate: false, changes: false, client, url, sellerId, cancellationToken);
                    if (id is null)
                    {
                        return 1;
                    }

                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Reading sandbox {id} for seller {sellerId}.");
                    var json = await client.GetSandboxAsync(url, sellerId, id, cancellationToken);
                    WriteSandbox(json, OutputOptions.From(result));
                    return 0;
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "The sandbox's ID, type (Shared, Isolated, or Unknown), and seller ID. --output json writes its " +
                "sandboxId, type, sellerId (null for a global sandbox), and global.",
            Examples:
            [
                new("Get a sandbox by its ID", "xbox sandbox get ABCDEF.1"),
                new("Get sandbox number 1 in the seller's account", "xbox sandbox get 1"),
                new("Get a global sandbox", "xbox sandbox get RETAIL"),
            ],
            Table: XboxPartnerCommandSupport.SandboxRecordTableView,
            Terminal: GetView));
    }

    private static Command CreateCreateCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var sandboxId = CreateSandboxIdArgument(
            "ID of the new sandbox, such as ABCDEF.1, or its number in the seller's account, such as 1.",
            forCreate: true);
        sandboxId.Arity = ArgumentArity.ZeroOrOne;
        var freeNumber = new Option<bool>("--free-number")
        {
            Description = "Use the seller's lowest free sandbox number instead of sandbox-id.",
        };
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var confirm = new Option<bool>("--confirm", "--yes", "-y")
        {
            Description = "Create without asking first.",
        };
        var command = new Command("create", "Create a Shared XBOX development sandbox, and wait for it")
        {
            sandboxId, freeNumber, seller, baseUrl, confirm,
        };
        command.Validators.Add(commandResult =>
        {
            var hasId = commandResult.GetResult(sandboxId) is { Tokens.Count: > 0 };
            if (hasId && commandResult.GetFlag(freeNumber))
            {
                commandResult.AddError("--free-number can't be combined with a sandbox ID.");
            }
            else if (!hasId && !commandResult.GetFlag(freeNumber))
            {
                commandResult.AddError(
                    "Pass a sandbox ID or number, or --free-number to use the seller's lowest free number.");
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var chosen = result.GetValue(freeNumber);
                    var id = chosen
                        ? await ChooseSandboxIdAsync(result, client, url, sellerId, cancellationToken)
                        : await ResolveSandboxIdAsync(
                            result, result.GetValue(sandboxId)!, forCreate: true, changes: false, client, url, sellerId, cancellationToken);
                    if (id is null)
                    {
                        return 1;
                    }

                    var confirmed = result.GetResult(confirm) is { Implicit: false }
                        ? result.GetValue(confirm)
                        : result.GetValue(Program.ConfirmOption);
                    // A command that changes something always shows the ID it filled in for a number, even with --confirm.
                    string? number = chosen ? "lowest free number"
                        : XboxSandboxId.TryNormalizeNumber(result.GetValue(sandboxId)!, out var given) ? $"number {given}"
                        : null;
                    if (!await ConfirmCreationAsync(
                        result, confirmed, dependencies.Prompt, id, sellerId, chosen, number, cancellationToken))
                    {
                        return 1;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result, $"sandbox get {ShellQuoting.Quote(id)}", sellerId);
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Submitting sandbox creation for seller {sellerId}.");
                    var log = StepLog.Start();
                    var creating = Stopwatch.StartNew();
                    var showsJob = XboxPartnerCommandSupport.ShowsJob(result);
                    StatusRow? submitted = null;
                    XboxPartnerSandboxCreationJob job;
                    string? sentCorrelationId = null;
                    try
                    {
                        // Do not retry an uncertain submission after a request or polling failure.
                        job = await log.RunAsync(
                            "Submit",
                            "Submitting sandbox creation job",
                            () => client.CreateSandboxAsync(
                                url, sellerId,
                                new CreateXboxSandboxRequest(id, XboxSandboxId.SharedType),
                                cancellationToken,
                                onSending: correlationId => sentCorrelationId = correlationId),
                            accepted =>
                            {
                                submitted = StatusRow.Done(
                                    "Submit",
                                    $"Job {XboxPartnerCommandSupport.ForTerminal(accepted.JobId)}",
                                    string.IsNullOrWhiteSpace(accepted.CorrelationId)
                                        ? null
                                        : $"Correlation ID {XboxPartnerCommandSupport.ForTerminal(accepted.CorrelationId)}");
                                return showsJob ? submitted : null;
                            },
                            outcomeUnknown: exception =>
                                sentCorrelationId is not null && XboxPartnerCommandSupport.IsUncertainSubmission(exception));
                    }
                    catch (OperationCanceledException) when (sentCorrelationId is null && cancellationToken.IsCancellationRequested)
                    {
                        log.Note("Canceled before the request was sent, so no sandbox was created.");
                        return 1;
                    }
                    catch (Exception exception) when (sentCorrelationId is not null && XboxPartnerCommandSupport.IsUncertainSubmission(exception))
                    {
                        ErrorWriter.WriteWarning(
                            "Sandbox creation was interrupted or its response could not be verified; " +
                            $"it is unknown whether sandbox {id} was created. Do not resubmit.",
                            Console.Error);
                        log.Note($"Check whether it exists with: {recovery}");
                        XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken, sentCorrelationId);
                        return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
                    }

                    // The gateway's job route only accepts a GUID, so any other ID can't be followed. A
                    // job that is already complete but has no recognized result can't be classified.
                    if (!Guid.TryParse(job.JobId, out _) || (job.Completed && !job.Succeeded && !job.Failed))
                    {
                        if (!showsJob)
                        {
                            log.Write(submitted!);
                        }

                        ErrorWriter.WriteWarning(
                            "The sandbox creation job response was invalid; " +
                            $"it is unknown whether sandbox {id} was created. Do not resubmit.",
                            Console.Error);
                        log.Note($"Check whether it exists with: {recovery}");
                        return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
                    }

                    return await WaitForJobAsync(
                        result, log, client, url, sellerId, id, job, showsJob ? null : submitted, creating, recovery,
                        dependencies, chosen, cancellationToken);
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "You can't delete a sandbox, in the CLI or in Partner Center.",
            Output:
                "The new sandbox's ID, type, and seller ID, or, when the creation job fails, the sandbox and job that " +
                "failed. --output json writes the sandbox as sandbox get does, or the failed job.",
            Examples:
            [
                new("Create a sandbox", "xbox sandbox create ABCDEF.1 --seller-id 1234567"),
                new("Create a sandbox with the seller's lowest free number", "xbox sandbox create --free-number --seller-id 1234567"),
                new("Create sandbox number 2 in the seller's account, without asking first", "xbox sandbox create 2 --seller-id 1234567 --confirm"),
            ],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(2, "The creation job failed. The job, with its errors, goes to stdout."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
                new(4, "Started, but the wait ended before it finished. stderr gives a command to check it."),
            ],
            Terminal: CreatedView));
    }

    private static async Task<int> WaitForJobAsync(
        ParseResult result,
        StepLog log,
        XboxPartnerClient client,
        string baseUrl,
        string sellerId,
        string sandboxId,
        XboxPartnerSandboxCreationJob initial,
        StatusRow? submitted,
        Stopwatch creating,
        string recovery,
        XboxPartnerJobDependencies dependencies,
        bool chosen,
        CancellationToken cancellationToken)
    {
        var verbose = result.GetValue(Program.VerboseOption);
        var output = OutputOptions.From(result);
        var jobId = XboxPartnerCommandSupport.ForTerminal(initial.JobId);
        var timeout = XboxPartnerJobPoller.DefaultTimeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);

        // A path that doesn't end in the new sandbox writes the held row naming the job first.
        void ShowJob()
        {
            if (submitted is not null)
            {
                log.Write(submitted);
                submitted = null;
            }
        }

        StatusRow? Unfinished(StatusRow? row)
        {
            ShowJob();
            return row;
        }

        var waiting = Stopwatch.StartNew();
        XboxPartnerSandboxCreationJob? completed;
        try
        {
            // The terminal format's result says how the job ended, so only the other formats get a row for it.
            // No held row means the job showed at once, so the wait shows too.
            completed = await log.RunAsync(
                "Status",
                $"Creating sandbox {sandboxId}",
                () => XboxPartnerJobPoller.PollAsync(
                    initial,
                    requestToken =>
                    {
                        Program.WriteVerbose(verbose, () => $"Reading sandbox creation job {jobId}.");
                        return client.GetSandboxCreationJobAsync(baseUrl, sellerId, initial.JobId, requestToken);
                    },
                    dependencies.DelayAsync, cancellationToken, dependencies.GetUtcNow),
                job => job switch
                {
                    null => Unfinished(StatusRow.Warning(
                        "Status", "Still running", Line.Join([$"Job {jobId}", $"not finished within {timeout} seconds"]))),
                    { Succeeded: true } => output.IsTerminal ? null : StatusRow.Done("Status", "Completed", $"Job {jobId}"),
                    { Failed: true } => Unfinished(output.IsTerminal
                        ? null
                        : StatusRow.Failed("Status", "Failed", $"Sandbox creation job {jobId} failed for sandbox {sandboxId}")),
                    _ => Unfinished(null),
                },
                settleFailure: false,
                waiting: submitted is null && !initial.Completed
                    ? StatusRow.Info("Wait", $"Up to {timeout} seconds", $"Job {jobId}")
                    : null);
        }
        catch (Exception exception)
        {
            ShowJob();
            if (exception is not OperationCanceledException)
            {
                log.Write(StepLog.WithElapsed(StatusRow.Failed("Status", "Failed"), waiting.Elapsed));
            }

            if (!XboxPartnerCommandSupport.IsRequestError(exception))
            {
                throw;
            }

            ErrorWriter.WriteWarning(
                exception switch
                {
                    OperationCanceledException =>
                        $"Stopped waiting for job {jobId}; it may still be running.",
                    XboxPartnerApiException =>
                        "The sandbox was submitted, but its status could not be read.",
                    _ =>
                        $"The sandbox was submitted, but its status could not be read: {XboxPartnerCommandSupport.ForTerminal(exception.Message)}",
                },
                Console.Error);
            log.Note($"Check whether it exists with: {recovery}");
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            return WaitEndedExitCode;
        }

        if (completed is null)
        {
            ErrorWriter.WriteWarning(
                $"Sandbox creation job {jobId} is still running after {timeout} seconds. Do not resubmit.", Console.Error);
            log.Note($"Check whether it exists with: {recovery}");
            return WaitEndedExitCode;
        }

        if (!completed.Succeeded && !completed.Failed)
        {
            ErrorWriter.WriteWarning(
                $"Sandbox creation job {jobId} completed without a recognized result " +
                $"('{XboxPartnerCommandSupport.ForTerminal(completed.Result)}'); it is unknown whether " +
                $"sandbox {sandboxId} was created. Do not resubmit.",
                Console.Error);
            log.Note($"Check whether it exists with: {recovery}");
            return WaitEndedExitCode;
        }

        if (completed.Failed)
        {
            if (chosen)
            {
                // Running --free-number again could choose another number, and a failed job can leave the
                // sandbox's state unknown, so pin the chosen ID.
                log.Note("To try again without creating a second sandbox, run: " +
                    XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result, $"sandbox create {ShellQuoting.Quote(sandboxId)} --confirm", sellerId));
            }

            WriteAfterSteps(output);
            ResultWriter.Write(
                completed.RawResponse, output with { Terminal = FailedView(sandboxId) }, Console.Out, Console.Error, envelope: false,
                elapsed: creating.Elapsed);
            return JobFailedExitCode;
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (attempt > 1)
                {
                    // A just-created sandbox can take a moment to become readable. The delay is inside
                    // the try so cancelling it still reports that the sandbox was created.
                    await dependencies.DelayAsync(XboxPartnerJobPoller.DefaultInterval, cancellationToken);
                }

                Program.WriteVerbose(verbose,
                    () => $"Reading sandbox {sandboxId}.");
                var json = await client.GetSandboxAsync(baseUrl, sellerId, sandboxId, cancellationToken);
                WriteAfterSteps(output);
                WriteSandbox(json, output, creating.Elapsed);
                return 0;
            }
            catch (Exception exception) when (attempt == 1
                && !cancellationToken.IsCancellationRequested
                && XboxPartnerCommandSupport.IsRequestError(exception))
            {
                Program.WriteVerbose(verbose, () => $"Reading sandbox {sandboxId} failed; retrying once.");
            }
            catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception))
            {
                ShowJob();
                ErrorWriter.WriteWarning($"Sandbox {sandboxId} was created, but it could not be read back.", Console.Error);
                log.Note($"Check it with: {recovery}");
                XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
                return WaitEndedExitCode;
            }
        }
    }

    // A result written after steps is set apart from them by a blank line on stderr, when there are any.
    private static void WriteAfterSteps(OutputOptions output)
    {
        if (!output.IsJson)
        {
            ResultWriter.SetApart(Console.Error);
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> with a client, the service URL, and the seller, and reports
    /// a failed request. Without <paramref name="baseUrlOption"/>, the URL comes from configuration.
    /// <paramref name="offline"/>, when set, is written after a failure that would stop any request,
    /// such as being signed out or having no seller, to name input that needs no request.
    /// </summary>
    internal static async Task<int> ExecuteAsync(
        ParseResult result,
        Option<string?> sellerOption,
        Option<string?>? baseUrlOption,
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        Func<XboxPartnerClient, string, string, Task<int>> action,
        CancellationToken cancellationToken,
        string? offline = null)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var configuration = Program.GetConfiguration(result);
            var baseUrl = baseUrlOption is null
                ? XboxPartnerCommandSupport.ResolveBaseUrl(configuration)
                : XboxPartnerCommandSupport.ResolveBaseUrl(result, baseUrlOption, configuration);
            using var client = clientFactory is null
                ? new XboxPartnerClient(
                    configuration,
                    authenticationService: Program.GetAuthentication(result))
                : clientFactory(configuration);
            var sellerId = await XboxPartnerCommandSupport.GetSellerIdAsync(result, sellerOption)
                .WaitAsync(cancellationToken);
            return await action(client, baseUrl, sellerId);
        }
        catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception)
            && !XboxPartnerCommandSupport.IsCallerCancellation(exception, cancellationToken))
        {
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            if (offline is not null && StopsEveryRequest(exception))
            {
                StepLog.Start().Note(offline);
            }

            return 1;
        }
    }

    /// <summary>
    /// Keeps the sandboxes in a JSON array that match every filter given, as their original JSON.
    /// </summary>
    private static string FilterSandboxes(string json, bool ownedOnly, string? type)
    {
        using var document = JsonDocument.Parse(json);
        var kept = document.RootElement.EnumerateArray()
            .Where(sandbox =>
                (!ownedOnly || !(sandbox.TryGetProperty("global", out var global) && global.ValueKind == JsonValueKind.True))
                && (type is null || string.Equals(ReadString(sandbox, "type"), type, StringComparison.OrdinalIgnoreCase)))
            .Select(sandbox => sandbox.GetRawText());
        return "[" + string.Join(',', kept) + "]";
    }

    private static string? ReadString(JsonElement sandbox, string name) =>
        sandbox.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void WriteSandbox(string json, OutputOptions output, TimeSpan? elapsed = null)
    {
        var sandbox = XboxPartnerCommandSupport.DeserializeResponse<XboxPartnerSandbox>(json, "sandbox");
        if (string.IsNullOrWhiteSpace(sandbox.SandboxId))
        {
            throw new InvalidDataException("The sandbox response did not contain a 'sandboxId'.");
        }

        if (output.TableView is { } view)
        {
            using var document = JsonDocument.Parse(json);
            Console.WriteLine(TableFormatter.Format(document.RootElement, view));
            return;
        }

        ResultWriter.Write(json, output, Console.Out, Console.Error, envelope: false, elapsed: elapsed);
    }

    /// <summary>The sandboxes of <c>sandbox list</c>, a row each.</summary>
    private static TerminalView ListView { get; } = TerminalView.Collection(
        "sandboxes",
        "sandbox",
        TerminalColumn.Of("SANDBOX ID", "sandboxId", 64),
        TerminalColumn.Of("TYPE", "type", 10),
        TerminalColumn.Of("GLOBAL", "global", 6));

    /// <summary>One sandbox, as labeled fields.</summary>
    private static TerminalView GetView { get; } = TerminalView.Record(
        new TerminalField("Sandbox ID", "sandboxId", Subject: true),
        new TerminalField("Type", "type"),
        new TerminalField("Seller ID", "sellerId"));

    /// <summary>The sandbox <c>sandbox create</c> created.</summary>
    private static TerminalView CreatedView { get; } = TerminalView.Outcome(
        context => StatusRow.Outcome(
            "Created",
            Text(context, "sandboxId"),
            Text(context, "type")),
        context => [StatusRow.Field("Seller ID", Text(context, "sellerId"))]);

    /// <summary>A creation job that failed to create <paramref name="sandboxId"/>.</summary>
    private static TerminalView FailedView(string sandboxId) => TerminalView.Outcome(
        context => StatusRow.Failed("Failed", Line.Plain(sandboxId).In(StyleNames.GridValueSubject), "The creation job failed"),
        context => [StatusRow.Field("Job ID", Text(context, "jobId"))]);

    private static Line Text(TerminalContext context, string property) =>
        context.Field(property) is { ValueKind: not JsonValueKind.Null } value ? TerminalValues.Text(value) : TerminalValues.Missing;

    private static async Task<bool> ConfirmCreationAsync(
        ParseResult result, bool confirmed, TerminalPrompt prompt, string sandboxId, string sellerId, bool chosen,
        string? number, CancellationToken cancellationToken)
    {
        StatusRow[] rows =
        [
            StatusRow.Done(
                "Sandbox",
                Line.Plain(sandboxId).In(StyleNames.GridValueSubject),
                Line.Join([number, XboxSandboxId.SharedType, $"seller {sellerId}"])),
            StatusRow.Warning("Create", "Can't be undone", "A sandbox can't be deleted"),
        ];
        Line question = $"Create sandbox {sandboxId}?";
        if (confirmed || prompt.IsInteractive || !chosen)
        {
            return await ChangeSteps.ConfirmAsync(
                confirmed, prompt, rows, question, "No sandbox was created.", cancellationToken);
        }

        // Running --free-number again could choose another number, so pin the one shown.
        var log = StepLog.Start();
        foreach (var row in rows)
        {
            log.Write(row);
        }

        log.WriteLine();
        log.Write(StatusRow.Failed("Confirm", question, "Not confirmed"));
        log.Note("Re-run with: " + XboxPartnerCommandSupport.BuildRecoveryCommand(
            result, $"sandbox create {ShellQuoting.Quote(sandboxId)} --confirm", sellerId));
        TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
        return false;
    }
}
