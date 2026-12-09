// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// Commands for XBOX test account batches and their creation jobs, served by XboxPartner.
/// </summary>
/// <remarks>
/// <c>test-account</c> sits at the root rather than under <c>xbl</c> for the same reason
/// <c>sandbox</c> does: test accounts belong to the Partner Center seller, not to one service,
/// and are used across Store, XBOX services, and sandbox testing. Nesting them under one service
/// would suggest a scope they do not have.
/// </remarks>
internal static partial class TestAccountCommandFactory
{
    private const string InteractionRequiredCode = "authentication_interaction_required";
    private const string AccessDeniedCode = "test_account_access_denied";

    // --include-sandboxes reads each listed batch's details from the test account service, which
    // allows a developer 60 calls in 15 seconds, so without --limit the list stops at this many.
    internal const int IncludeSandboxesDefaultLimit = 10;

    /// <summary>Test seam for prompts, stdin, the clock, and waiting.</summary>
    internal static TestAccountCommandDependencies Dependencies { get; set; } = TestAccountCommandDependencies.Default;

    public static Command Create()
    {
        var batch = new Command("batch", "Create, list, inspect, update, and delete XBOX test account batches");
        batch.Subcommands.Add(CreateCreateCommand());
        batch.Subcommands.Add(CreateListCommand());
        batch.Subcommands.Add(CreateGetCommand());
        batch.Subcommands.Add(CreateUpdateCommand());
        batch.Subcommands.Add(CreateDeleteCommand());

        var command = new Command("test-account", "Create, inspect, update, and delete XBOX test accounts");
        command.Subcommands.Add(CreateLookupCommand());
        command.Subcommands.Add(batch);
        command.Subcommands.Add(CreateJobCommand());
        return command.Requires(CommandRequirement.Authentication).Calls(ServiceEndpoints.XboxPartner);
    }

    private static Command CreateListCommand()
    {
        var sellerOption = new XdtsSellerOption();
        var mineOption = new Option<bool>("--mine")
        {
            Description = "Only batches created by the signed-in developer.",
        };
        var createdByOption = new Option<long?>("--created-by-id")
        {
            Description = "Only batches created by this numeric Partner Center user ID. Can't be combined with --mine.",
        };
        createdByOption.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 &&
                long.TryParse(result.Tokens[0].Value, out long value) &&
                value <= 0)
            {
                result.AddError("--created-by-id must be a positive numeric user ID.");
            }
        });
        var emailPrefixOption = CreateTextOption(
            "--email-prefix",
            "Only batches whose email template starts with this text, ignoring case.");
        var tagOption = CreateTextOption(
            "--tag",
            "Only batches with this exact tag.");
        var stateOption = new Option<string?>("--state")
        {
            Description = "Only complete or pending batches. Complete means the job stopped, not that it succeeded.",
        };
        stateOption.AcceptOnlyFromAmong("complete", "pending");
        var limitOption = new Option<int?>("--limit")
        {
            Description = "Return at most this many of the newest matching batches.",
        };
        limitOption.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 &&
                int.TryParse(result.Tokens[0].Value, out int value) &&
                value <= 0)
            {
                result.AddError("--limit must be a positive number.");
            }
        });
        var includeSandboxesOption = new Option<bool>("--include-sandboxes")
        {
            Description = FormattableString.Invariant(
                $"Also return each batch's tags and sandbox access, and a SANDBOXES column. Without --limit, only the newest {IncludeSandboxesDefaultLimit}."),
        };
        var expiredOption = new Option<bool>("--expired")
        {
            Description = "Only batches whose sandbox access has expired. --limit then counts only these.",
        };

        var command = new Command("list", "List a seller's XBOX test account batches, newest first");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "A row for each batch: its ID, email template, size, state, and access expiry, and with " +
                "--include-sandboxes, its sandboxes. --output json writes a batches array with each batch's id, " +
                "emailTemplate, batchSize, createdBy, creationDate, accessExpirationDate, isComplete, and jobId.",
            Examples:
            [
                new("List your five newest batches", "xbox test-account batch list --mine --limit 5"),
                new("List the batches still being created, as a table", "xbox test-account batch list --state pending --output table"),
                new("List the batches whose sandbox access has expired", "xbox test-account batch list --expired"),
            ],
            Table: XboxPartnerCommandSupport.TestAccountBatchesView,
            Terminal: TestAccountTerminalViews.BatchList));
        sellerOption.AddTo(command);
        command.Options.Add(mineOption);
        command.Options.Add(createdByOption);
        command.Options.Add(emailPrefixOption);
        command.Options.Add(tagOption);
        command.Options.Add(stateOption);
        command.Options.Add(limitOption);
        command.Options.Add(includeSandboxesOption);
        command.Options.Add(expiredOption);
        command.Validators.Add(result =>
        {
            // Test whether --created-by-id was given rather than reading it: GetValue throws when
            // the value didn't parse, and the two can't be combined whatever the value is.
            if (result.GetFlag(mineOption) && result.GetResult(createdByOption) is { Implicit: false })
            {
                result.AddError("--mine and --created-by-id cannot be combined.");
            }
        });
        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var filter = new TestAccountBatchFilter(
                Mine: parseResult.GetValue(mineOption),
                CreatedBy: parseResult.GetValue(createdByOption),
                EmailPrefix: parseResult.GetValue(emailPrefixOption)?.Trim(),
                Keyword: parseResult.GetValue(tagOption)?.Trim(),
                State: parseResult.GetValue(stateOption),
                Top: parseResult.GetValue(limitOption),
                IncludeSandboxes: parseResult.GetValue(includeSandboxesOption),
                Expired: parseResult.GetValue(expiredOption));
            return InvokeAsync(
                parseResult,
                sellerOption,
                "Listing test account batches using the signed in Entra ID token",
                (client, sellerId, stdout, stderr, output, token) =>
                    RunListAsync(client, sellerId, filter, output, stdout, stderr, token),
                cancellationToken);
        });
        return command;
    }

    private static Command CreateGetCommand()
    {
        var sellerOption = new XdtsSellerOption();
        var batchIdArgument = CreateBatchIdArgument();

        var command = new Command("get", "Show one XBOX test account batch and its accounts");
        command.WithMetadata(XboxPartnerCommandSupport.ReadOnlyMetadata(
            output:
                "The batch's ID, email template, state, sandboxes, tags, and access expiry, then each account's " +
                "email, gamertag, and XUID. --output json writes the batch and its accounts, each with xuid, email, " +
                "gamertag, and isDeleted. With --output table, a summary of the batch goes to stderr.",
            examples:
            [
                new("Show a batch and its accounts", "xbox test-account batch get 123456"),
                new("Show its accounts as a table", "xbox test-account batch get 123456 --output table"),
            ],
            table: XboxPartnerCommandSupport.TestAccountBatchView,
            terminal: TestAccountTerminalViews.Batch));
        command.Arguments.Add(batchIdArgument);
        sellerOption.AddTo(command);
        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            long batchId = parseResult.GetValue(batchIdArgument);
            return InvokeAsync(
                parseResult,
                sellerOption,
                $"Reading test account batch {batchId} using the signed in Entra ID token",
                (client, sellerId, stdout, stderr, output, token) =>
                    RunGetAsync(client, sellerId, batchId, output, stdout, stderr, token),
                cancellationToken);
        });
        return command;
    }

    private static Argument<long> CreateBatchIdArgument()
    {
        var argument = new Argument<long>("batch-id")
        {
            Description = "Batch ID, as batch list shows it.",
        };
        argument.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 &&
                long.TryParse(result.Tokens[0].Value, out long value) &&
                value <= 0)
            {
                result.AddError("batch-id must be a positive number.");
            }
        });
        return argument;
    }

    private static Option<string?> CreateTextOption(string name, string description)
    {
        var option = new Option<string?>(name) { Description = description };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
            {
                result.AddError($"{name} must not be empty.");
            }
        });
        return option;
    }

    private static async Task<int> InvokeAsync(
        ParseResult parseResult,
        XdtsSellerOption sellerOption,
        string verboseMessage,
        Func<XboxPartnerClient, long?, TextWriter, TextWriter, OutputOptions, CancellationToken, Task<int>> run,
        CancellationToken cancellationToken)
    {
        var output = OutputOptions.From(parseResult);
        var verbose = parseResult.GetValue(Program.VerboseOption);
        return await InvokeAsync(
            parseResult,
            sellerOption,
            async (client, sellerId, token) =>
            {
                try
                {
                    Program.WriteVerbose(verbose, () => verboseMessage);
                    return await run(client, sellerId, Console.Out, Console.Error, output, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ConfigStatusCommandFactory.IsReadFailure(ex, cancellationToken))
                {
                    WriteFailure(Console.Error, RequestFailure(ex), ex);
                    return 1;
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the client and resolves the seller, then hands both to <paramref name="run"/>. A setup
    /// failure exits 1; failures inside <paramref name="run"/> are its own to report.
    /// </summary>
    private static async Task<int> InvokeAsync(
        ParseResult parseResult,
        XdtsSellerOption sellerOption,
        Func<XboxPartnerClient, long?, CancellationToken, Task<int>> run,
        CancellationToken cancellationToken)
    {
        XboxPartnerClient client;
        long? sellerId;
        try
        {
            var configuration = Program.GetConfiguration(parseResult);
            client = Program.XboxPartnerClientFactory is null
                ? new XboxPartnerClient(
                    configuration,
                    authenticationService: Program.GetAuthentication(parseResult))
                : Program.XboxPartnerClientFactory(configuration);
            try
            {
                _ = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);
                sellerId = sellerOption.GetSellerId(parseResult);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (CommandErrorBoundary.IsExpected(ex))
        {
            WriteFailure(Console.Error, $"Request failed: {ex.Message}");
            return 1;
        }

        using (client)
        {
            return await run(client, sellerId, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task<int> RunListAsync(
        XboxPartnerClient client,
        long? sellerId,
        TestAccountBatchFilter filter,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (filter.IncludeSandboxes && output.IsTerminal)
        {
            output = output with { Terminal = TestAccountTerminalViews.BatchListWithSandboxes };
        }

        bool bounded = filter.IncludeSandboxes && filter.Top is null;
        if (bounded)
        {
            filter = filter with { Top = IncludeSandboxesDefaultLimit };
        }

        int exitCode = await RunAsync(
            async () =>
            {
                using var progress = ListProgress.Start("Reading test account batches", stderr);
                return await client.ListTestAccountBatchesAsync(
                    sellerId, filter, cancellationToken, progress.PageRead).ConfigureAwait(false);
            },
            response => XboxPartnerTableFormatter.FormatTestAccountBatches(response, filter),
            ex => DescribeFailure(ex.StatusCode, ex.ResponseBody, TestAccountRequest.List),
            output,
            stdout,
            stderr).ConfigureAwait(false);
        if (exitCode == 0 && bounded)
        {
            Steps(stderr).Note(
                FormattableString.Invariant($"Listed at most the newest {IncludeSandboxesDefaultLimit} matching batches: ") +
                "--include-sandboxes reads each batch's details, so set --limit to list more.");
        }

        return exitCode;
    }

    internal static Task<int> RunGetAsync(
        XboxPartnerClient client,
        long? sellerId,
        long batchId,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken) =>
        RunAsync(
            () => client.GetTestAccountBatchAsync(sellerId, batchId, cancellationToken),
            XboxPartnerTableFormatter.FormatTestAccountBatch,
            ex => DescribeFailure(ex.StatusCode, ex.ResponseBody, TestAccountRequest.Get),
            output,
            stdout,
            stderr);

    private static async Task<int> RunAsync(
        Func<Task<string>> send,
        Func<string, XboxPartnerTableFormatter.TestAccountTable> formatTable,
        Func<XboxPartnerApiException, string?> describeFailure,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr)
    {
        try
        {
            string response = await send().ConfigureAwait(false);
            if (output.TableView is not null)
            {
                var table = formatTable(response);
                stdout.WriteLine(table.Text);
                foreach (string note in table.Notes)
                {
                    stderr.WriteLine(note);
                }
            }
            else if (output.IsJson)
            {
                using (JsonDocument.Parse(response))
                {
                    stdout.WriteLine(PlayFabApiClient.FormatJson(response, output.IsCompact));
                }
            }
            else
            {
                ResultWriter.Write(response, output, stdout, stderr, envelope: false);
            }

            return 0;
        }
        catch (XboxPartnerApiException ex)
        {
            WriteFailure(stderr, FormatError(
                ex,
                describeFailure(ex)));
            return 1;
        }
        catch (XboxPartnerResponseException ex)
        {
            WriteFailure(stderr, $"Request failed: {ex.Message}", correlationId: ex.CorrelationId);
            return 1;
        }
    }

    /// <summary>
    /// The message for a request that failed without an answer from the service. Its callers don't
    /// catch the caller's cancellation, so a cancellation here is the client's timeout.
    /// </summary>
    private static string RequestFailure(Exception exception) =>
        exception is OperationCanceledException ? "Request timed out." : $"Request failed: {exception.Message}";

    /// <summary>The steps, warnings, and guidance a test account command writes to <paramref name="stderr"/>.</summary>
    private static StepLog Steps(TextWriter stderr) => new(TerminalStream.For(stderr));

    /// <summary>
    /// The seller a change applies to, with <paramref name="source"/>, where it came from when it
    /// wasn't on the command line, or, when none was given, a note that the service uses the
    /// developer's only seller.
    /// </summary>
    private static StatusRow SellerRow(long? sellerId, string? source) =>
        sellerId is { } id
            ? StatusRow.Done("Seller", id.ToString(CultureInfo.InvariantCulture), source is null ? null : Line.Plain(source))
            : StatusRow.Info("Seller", "Your only seller", "Refused if you have several; pass --seller-id");

    /// <summary>
    /// The batch a change applies to: by its email template once it's been read, with its ID and
    /// size, and by its ID otherwise.
    /// </summary>
    private static StatusRow BatchRow(long batchId, TestAccountBatch? batch, bool creator = false)
    {
        if (batch is null)
        {
            return StatusRow.Done("Batch", Line.Plain(batchId.ToString(CultureInfo.InvariantCulture)).In(StyleNames.GridValueSubject));
        }

        return StatusRow.Done(
            "Batch",
            Line.Plain(Clean(XboxPartnerCommandSupport.TestAccountText(batch.EmailTemplate))).In(StyleNames.GridValueSubject),
            Line.Join(
            [
                Line.Plain(FormattableString.Invariant($"Batch {batchId}")),
                TerminalValues.Count(batch.BatchSize, "account"),
                creator
                    ? batch.CreatedBy > 0
                        ? Line.Plain(FormattableString.Invariant($"created by user {batch.CreatedBy}"))
                        : Line.Plain("created by an unknown user")
                    : null,
            ]));
    }

    /// <summary>The running job that keeps the service from accepting this change.</summary>
    private static StatusRow RunningJobRow(string jobId, string change) =>
        StatusRow.Warning("Job", Clean(jobId), $"Running; the service refuses the {change} until it stops");

    /// <summary>
    /// Writes a delete's or update's answer, <paramref name="response"/>, after the steps, with
    /// <paramref name="state"/> in place of the service's when the CLI knows more than the answer did. Other
    /// fields pass through as the service sent them. The terminal format's result says whether the change is
    /// done, and is set apart from the steps by a blank line; in the other formats, a row saying
    /// <paramref name="done"/> comes first once it is.
    /// </summary>
    private static void WriteChangeAfterSteps(
        string response,
        long batchId,
        string? state,
        string done,
        Func<XboxPartnerTableFormatter.TestAccountTable> formatTable,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        TimeSpan? elapsed)
    {
        if (output.IsTerminal)
        {
            ResultWriter.SetApart(stderr);
        }
        else if (state is not null)
        {
            Steps(stderr).Write(StatusRow.Outcome(done, FormattableString.Invariant($"Batch {batchId}")));
        }

        if (output.TableView is not null)
        {
            var table = formatTable();
            stdout.WriteLine(table.Text);
            foreach (string note in table.Notes)
            {
                stderr.WriteLine(note);
            }

            return;
        }

        if (state is not null && JsonNode.Parse(response) is JsonObject json)
        {
            json["state"] = state;
            response = json.ToJsonString();
        }

        ResultWriter.Write(response, output, stdout, stderr, envelope: false, elapsed: elapsed);
    }

    /// <summary>
    /// Writes a failure the error formatter described, <paramref name="formatted"/>, as a row naming
    /// it, with a row for each of its details.
    /// </summary>
    private static void WriteFailure(TextWriter stderr, string formatted) =>
        XboxPartnerCommandSupport.WriteProblem(formatted, stderr);

    /// <summary>
    /// Writes a failure's <paramref name="message"/> as a row, with the correlation ID of the request
    /// it failed, from <paramref name="exception"/> or <paramref name="sentCorrelationId"/>, under it.
    /// </summary>
    private static void WriteFailure(
        TextWriter stderr, string message, Exception? exception = null,
        string? correlationId = null, string? sentCorrelationId = null)
    {
        var id = correlationId ?? (exception is null
            ? null
            : XboxPartnerClient.TransportCorrelationId(exception)
                ?? (XboxPartnerClient.NeverReachedService(exception) ? null : sentCorrelationId));
        XboxPartnerCommandSupport.WriteError(message, id, stderr);
    }

    internal enum TestAccountRequest
    {
        List,
        Get,
        Create,
        Job,
        Delete,
        Update,
        Lookup,
    }

    private static string FormatError(
        XboxPartnerApiException exception,
        string? additionalDetail = null,
        bool includeValidationErrors = false)
    {
        string detail = $"The test account request failed with HTTP {(int)exception.StatusCode}" +
            (string.IsNullOrWhiteSpace(exception.ReasonPhrase) ? "." : $" ({exception.ReasonPhrase}).");
        if (exception.InnerException is not null)
        {
            detail += " The response body could not be read.";
            if (exception.InnerException is InvalidOperationException)
            {
                detail += $" {exception.InnerException.Message}";
            }
        }

        return XboxPartnerCommandErrorFormatter.Format(
            exception,
            compact: true,
            additionalDetail,
            includeValidationErrors: includeValidationErrors,
            fallbackTitle: "Test account request failed",
            fallbackDetail: detail);
    }

    /// <summary>
    /// Adds what the gateway's status means for test accounts, since XboxPartner maps several
    /// test account service failures onto gateway statuses that do not explain themselves.
    /// </summary>
    /// <remarks>
    /// The status alone is ambiguous, so the response body narrows some hints: a 403 that already
    /// tells the user to sign in again gets no hint that would contradict it. For a job read,
    /// <c>batchGetCommand</c> is the command that shows the job's batch.
    /// </remarks>
    internal static string? DescribeFailure(
        HttpStatusCode statusCode,
        string? responseBody,
        TestAccountRequest request,
        string? batchGetCommand = null)
    {
        // The formatter adds the Retry-After wait to every 429; these name only the cause.
        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            return ReadProblemString(responseBody, "code") switch
            {
                XboxPartnerErrorGuidance.RateLimitedCode => XboxPartnerErrorGuidance.RateLimitedHint,
                "downstream_throttled" => "The test account service is throttling requests.",
                _ => null,
            };
        }

        if (request is TestAccountRequest.Create or TestAccountRequest.Job)
        {
            return DescribeCreationFailure(statusCode, responseBody, request, batchGetCommand);
        }

        if (request == TestAccountRequest.Delete)
        {
            return DescribeDeletionFailure(statusCode, responseBody);
        }

        if (request == TestAccountRequest.Update)
        {
            return DescribeUpdateFailure(statusCode, responseBody);
        }

        bool isLookup = request == TestAccountRequest.Lookup;
        bool isGet = request == TestAccountRequest.Get;
        return statusCode switch
        {
            HttpStatusCode.Forbidden when ReadProblemString(responseBody, "code") == InteractionRequiredCode => null,
            HttpStatusCode.Forbidden when isLookup =>
                "You are not a member of this seller, or lack the Partner Center test account role for it. " +
                "If the account belongs to another seller, pass --seller-id.",
            HttpStatusCode.Forbidden when isGet && ReadProblemString(responseBody, "code") == AccessDeniedCode =>
                "The batch belongs to a different seller (pass --seller-id), another developer created it " +
                "and you lack seller wide test account read permission, or your account lacks the Partner " +
                "Center test account role for this seller.",
            HttpStatusCode.Forbidden when isGet =>
                "The batch may belong to a different seller; pass --seller-id. Otherwise you are not a " +
                "member of this seller.",
            HttpStatusCode.Forbidden =>
                "You are not a member of this seller, or lack access to its test accounts.",
            HttpStatusCode.NotFound when isLookup =>
                "Test accounts may be unavailable, or the batch was deleted " +
                "while it was being read. Retry, or pass --seller-id if the account belongs to another seller.",
            HttpStatusCode.NotFound when isGet &&
                ReadProblemString(responseBody, "code") == TestAccountBatchWaiter.BatchNotFoundCode =>
                "No such batch for this seller. Check the batch ID and --seller-id. A batch that was already " +
                "deleted is not found either.",
            HttpStatusCode.NotFound when isGet =>
                "Check the batch ID and --seller-id. Test accounts may be unavailable.",
            HttpStatusCode.NotFound =>
                "Test accounts may be unavailable.",
            HttpStatusCode.BadGateway =>
                "The test account request could not be completed. Retry first. If it keeps failing, check " +
                "that your account has the Partner Center test account role for this seller" +
                (isGet
                    ? " and, if another developer created the batch, seller wide test account read permission."
                    : ".") +
                " Signing in again does not help.",
            HttpStatusCode.ServiceUnavailable =>
                "Test accounts are unavailable because they are disabled or the service is not configured for them.",
            HttpStatusCode.GatewayTimeout =>
                "The test account service did not respond in time. Retry.",
            _ => null,
        };
    }

    internal static string? ReadProblemString(string? responseBody, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(propertyName, out JsonElement value) &&
                value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            // ArgumentException: a body with invalid UTF-16, such as an unpaired surrogate.
            // InvalidOperationException: a string value whose escapes decode to one.
            return null;
        }
    }
}
