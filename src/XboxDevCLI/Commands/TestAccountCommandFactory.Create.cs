// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.Commands;

internal static partial class TestAccountCommandFactory
{
    /// <summary>The job reached the failed state.</summary>
    internal const int JobFailedExitCode = 2;

    /// <summary>
    /// A wait ended without seeing the job stop: it timed out with the job still running, or, after
    /// a create was accepted, it was interrupted. The batch exists and the job may still be running.
    /// </summary>
    internal const int JobNotFinishedExitCode = 4;

    /// <summary>
    /// The question sent when --security-question is omitted. XboxPartner requires a question and
    /// applies no default of its own, so the CLI always sends one.
    /// </summary>
    internal const string DefaultSecurityQuestion = "What is your favorite hobby?";

    private static readonly string[] SecurityQuestionSuggestions =
    [
        DefaultSecurityQuestion,
        "Who is your favorite athlete?",
        "What is your maternal grandmother's first name?",
        "What was your childhood best friend's first name?",
        "What was the name of your first pet?",
        "What is your current best friend's first name?",
        "What was your favorite city to visit as a child?",
    ];

    /// <summary>The subscriptions the service accepts, spelled as it spells them.</summary>
    internal static readonly string[] Subscriptions = ["Silver", "Gold"];

    /// <summary>Returns the service's spelling of a subscription, ignoring case, or null when it is not one.</summary>
    internal static string? NormalizeSubscription(string? value) =>
        Trim(value) is { } trimmed
            ? Array.Find(Subscriptions, name => string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
            : null;

    internal static readonly TimeSpan DefaultWaitTimeout = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan MaximumWaitTimeout = TimeSpan.FromDays(7);

    private static Command CreateCreateCommand()
    {
        var sellerOption = new XdtsSellerOption(announcedByCommand: true);
        var emailPrefixOption = CreateTextOption(
            "--email-prefix",
            "The sandbox group, a hyphen, and a template, such as ABCD-tester.");
        emailPrefixOption.Required = true;
        var countOption = new Option<int>("--count")
        {
            Description = "Number of accounts to create.",
            Required = true,
        };
        countOption.Validators.Add(result => RequireAtLeast(result, "--count", 1));
        var sandboxOption = new Option<string[]>("--sandbox-id")
        {
            Description = "Sandbox the accounts can access. Repeat for more.",
            HelpName = "id",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        }.AsContextValue(ContextEndpoint.XboxPartner, announcedByCommand: true);
        sandboxOption.Validators.Add(result => OptionValues.RequireNonBlankValues(result, "--sandbox-id"));
        var passwordFileOption = new Option<string?>("--password-file")
        {
            Description = "File holding the password, or - for piped stdin. Default: a prompt that doesn't echo.",
            HelpName = "path",
        };
        var securityAnswerFileOption = new Option<string?>("--security-answer-file")
        {
            Description = "File holding the security answer, or - for piped stdin. Default: a prompt that doesn't echo.",
            HelpName = "path",
        };
        var childCountOption = new Option<int?>("--child-count")
        {
            Description = "Child accounts in the whole batch, all linked to the first account.",
        };
        childCountOption.Validators.Add(result => RequireAtLeast(result, "--child-count", 0));
        var firstNameOption = CreateTextOption("--first-name", "The accounts' first name. Default: Test.");
        var lastNameOption = CreateTextOption("--last-name", "The accounts' last name. Default: Account.");
        var securityQuestionOption = CreateTextOption(
            "--security-question",
            $"The accounts' security question. Default: chosen in a terminal, unless --security-answer-file is " +
            $"passed; otherwise \"{DefaultSecurityQuestion}\".");
        var alternateEmailOption = CreateTextOption(
            "--alternate-email",
            "The accounts' alternate email. Default: yours.");
        var accessExpirationOption = new Option<string?>("--access-expiration")
        {
            Description = "When the accounts' sandbox access expires, such as 2026-12-31. Default: three months from now.",
            HelpName = "date",
        };
        accessExpirationOption.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && ParseExpiration(result.Tokens[0].Value) is null)
            {
                result.AddError("--access-expiration must be a date such as 2026-12-31 or an ISO 8601 date and time.");
            }
        });
        var tagOption = OptionValues.RepeatableOption("--tag", "Tag to store on the batch, shown as keywords. Repeat for more.");
        var localeOption = CreateTextOption("--locale", "The accounts' locale. Default: en-US.");
        var subscriptionOption = CreateTextOption(
            "--subscription",
            "The accounts' subscription: Silver or Gold. Default: Gold.");
        subscriptionOption.CompletionSources.Add(Subscriptions);
        subscriptionOption.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && NormalizeSubscription(result.Tokens[0].Value) is null)
            {
                result.AddError("--subscription must be Silver or Gold.");
            }
        });
        var confirmOption = new Option<bool>("--confirm", "--yes", "-y")
        {
            Description = "Create without asking first.",
        };
        var noWaitOption = new Option<bool>("--no-wait")
        {
            Description = "Return once the service accepts the job.",
        };
        var timeoutOption = CreateTimeoutOption();

        var command = new Command("create", "Create a batch of XBOX test accounts, and wait for its creation job");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "The accounts count against the seller's test account limit until you delete the batch.",
            Output:
                "The job's state, IDs, progress, and accounts created. --output json writes its batchId, jobId, " +
                "state, total, succeeded, failed, errorCode, errorMessage, and progress.",
            Examples:
            [
                new("Create five accounts, entering the password and security answer when asked", "xbox test-account batch create --email-prefix ABCD-tester --count 5 --sandbox-id ABCD.1 --seller-id 1234567"),
                new("Create two accounts without asking, reading the secrets from files", "xbox test-account batch create --email-prefix ABCD-smoke --count 2 --sandbox-id ABCD.1 --password-file ./password.txt --security-answer-file ./answer.txt --seller-id 1234567 --confirm"),
            ],
            ExitCodes:
            [
                new(0, "Created, or accepted with --no-wait."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(2, "The job failed. Some accounts might exist; stderr gives a command to inspect the batch."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
                new(4, "Started, but the wait ended before it finished. stderr gives a command to resume waiting."),
            ],
            Table: XboxPartnerCommandSupport.TestAccountJobView,
            Terminal: TestAccountTerminalViews.Job("Created")));
        command.Options.Add(emailPrefixOption);
        command.Options.Add(countOption);
        command.Options.Add(sandboxOption);
        command.Options.Add(passwordFileOption);
        command.Options.Add(securityAnswerFileOption);
        command.Options.Add(childCountOption);
        command.Options.Add(firstNameOption);
        command.Options.Add(lastNameOption);
        command.Options.Add(securityQuestionOption);
        command.Options.Add(alternateEmailOption);
        command.Options.Add(accessExpirationOption);
        command.Options.Add(tagOption);
        command.Options.Add(localeOption);
        command.Options.Add(subscriptionOption);
        sellerOption.AddTo(command);
        command.Options.Add(confirmOption);
        command.Options.Add(noWaitOption);
        command.Options.Add(timeoutOption);
        command.Validators.Add(result =>
        {
            // Not GetValue, which throws for a missing or repeated value. The parser reports those.
            if (result.GetResult(passwordFileOption)?.Tokens is [{ Value: TestAccountSecretReader.StandardInput }] &&
                result.GetResult(securityAnswerFileOption)?.Tokens is [{ Value: TestAccountSecretReader.StandardInput }])
            {
                result.AddError("--password-file and --security-answer-file cannot both read stdin.");
            }

            if (result.GetFlag(noWaitOption) && result.GetResult(timeoutOption) is { Implicit: false })
            {
                result.AddError("--no-wait and --timeout cannot be combined.");
            }
        });
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            if (parseResult.GetValue(sandboxOption) is not { Length: > 0 } sandboxes)
            {
                TelemetryRecorder.RecordError(TelemetryErrorTypes.Context);
                throw new InvalidOperationException(
                    await ContextResolver.GetMissingMessageAsync(parseResult, sandboxOption));
            }

            var dependencies = Dependencies;
            string? passwordFile = parseResult.GetValue(passwordFileOption);
            string? securityAnswerFile = parseResult.GetValue(securityAnswerFileOption);
            string? suppliedQuestion = Trim(parseResult.GetValue(securityQuestionOption));
            string securityQuestion = suppliedQuestion ?? DefaultSecurityQuestion;
            try
            {
                // Fail before sign in and the seller lookup when a secret cannot be read at all.
                // The secrets themselves are read only after the confirmation.
                TestAccountSecretReader.EnsureSource(passwordFile, "--password-file", "Password", dependencies);
                TestAccountSecretReader.EnsureSource(
                    securityAnswerFile, "--security-answer-file", "Security answer", dependencies);
                if (suppliedQuestion is null && securityAnswerFile is null && dependencies.Prompt.IsInteractive)
                {
                    securityQuestion = await SelectSecurityQuestionAsync(
                        dependencies, Console.Error, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException exception)
            {
                ErrorWriter.WriteMessage(exception.Message, Console.Error);
                return 1;
            }
            catch (IOException exception)
            {
                ErrorWriter.WriteMessage(
                    $"Could not read a security question selection: {exception.Message}",
                    Console.Error);
                return 1;
            }

            string emailPrefix = parseResult.GetValue(emailPrefixOption)!.Trim();
            return await ExecuteCreateAsync(
                parseResult,
                sellerOption,
                new CreateTestAccountBatchRequest
                {
                    Count = parseResult.GetValue(countOption),
                    ChildCount = parseResult.GetValue(childCountOption),
                    EmailPrefix = emailPrefix,
                    FirstName = Trim(parseResult.GetValue(firstNameOption)),
                    LastName = Trim(parseResult.GetValue(lastNameOption)),
                    // Read after the confirmation, so a declined create never asks for them.
                    Password = string.Empty,
                    SecurityQuestion = securityQuestion,
                    SecurityAnswer = string.Empty,
                    Sandboxes = [.. sandboxes.Select(value => value.Trim())],
                    AlternateEmail = Trim(parseResult.GetValue(alternateEmailOption)),
                    AccessExpirationDate = parseResult.GetValue(accessExpirationOption) is { } expiration
                        ? ParseExpiration(expiration)
                        : null,
                    Keywords = parseResult.GetValue(tagOption) is { Length: > 0 } tags
                        ? [.. tags.Select(value => value.Trim())]
                        : null,
                    Locale = Trim(parseResult.GetValue(localeOption)),
                    Subscription = NormalizeSubscription(parseResult.GetValue(subscriptionOption)),
                },
                async (request, token) =>
                {
                    request.Password = await TestAccountSecretReader.ReadPasswordAsync(passwordFile, dependencies, token)
                        .ConfigureAwait(false);
                    request.SecurityAnswer = await TestAccountSecretReader.ReadAsync(
                        securityAnswerFile,
                        "--security-answer-file",
                        "Security answer",
                        dependencies,
                        token,
                        prompt: $"Answer to \"{securityQuestion}\"").ConfigureAwait(false);
                },
                parseResult.GetResult(confirmOption) is { Implicit: false }
                    ? parseResult.GetValue(confirmOption)
                    : parseResult.GetValue(Program.ConfirmOption),
                parseResult.GetValue(noWaitOption),
                ReadTimeout(parseResult, timeoutOption),
                dependencies,
                ContextResolver.GetDeferredOrigin(parseResult, sandboxOption),
                cancellationToken).ConfigureAwait(false);
        });
        return command;
    }

    private static async Task<string> SelectSecurityQuestionAsync(
        TestAccountCommandDependencies dependencies,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var log = Steps(stderr);
        log.Write(StatusRow.Info("Question", "Security question for the accounts:"));
        for (int index = 0; index < SecurityQuestionSuggestions.Length; index++)
        {
            log.Write(StatusRow.Field(string.Empty, FormattableString.Invariant($"{index + 1}. {SecurityQuestionSuggestions[index]}")));
        }

        while (true)
        {
            string? answer = await dependencies.Prompt.AskAsync(
                log,
                FormattableString.Invariant($"Choose 1 to {SecurityQuestionSuggestions.Length}"),
                "[1]",
                cancellationToken,
                "Choose").ConfigureAwait(false);
            if (answer is null)
            {
                throw new InvalidOperationException("Test account creation canceled. Nothing was created.");
            }

            if (string.IsNullOrWhiteSpace(answer))
            {
                return DefaultSecurityQuestion;
            }

            if (int.TryParse(answer.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int choice) &&
                choice >= 1 && choice <= SecurityQuestionSuggestions.Length)
            {
                return SecurityQuestionSuggestions[choice - 1];
            }

            log.Note(FormattableString.Invariant(
                $"Enter a number from 1 to {SecurityQuestionSuggestions.Length}, or press Enter for 1."));
        }
    }

    private static Task<int> ExecuteCreateAsync(
        ParseResult parseResult,
        XdtsSellerOption sellerOption,
        CreateTestAccountBatchRequest request,
        Func<CreateTestAccountBatchRequest, CancellationToken, Task> readSecrets,
        bool confirmed,
        bool noWait,
        TimeSpan timeout,
        TestAccountCommandDependencies dependencies,
        string? sandboxSource,
        CancellationToken cancellationToken) =>
        InvokeAsync(
            parseResult,
            sellerOption,
            (client, sellerId, token) => CreateAsync(
                parseResult, client, sellerId, request, readSecrets, confirmed, noWait, timeout, dependencies,
                (sellerOption.GetSource(parseResult), sandboxSource), token),
            cancellationToken);

    private static async Task<int> CreateAsync(
        ParseResult parseResult,
        XboxPartnerClient client,
        long? sellerId,
        CreateTestAccountBatchRequest request,
        Func<CreateTestAccountBatchRequest, CancellationToken, Task> readSecrets,
        bool confirmed,
        bool noWait,
        TimeSpan timeout,
        TestAccountCommandDependencies dependencies,
        (string? Seller, string? Sandboxes) sources,
        CancellationToken cancellationToken)
    {
        var output = OutputOptions.From(parseResult);
        var verbose = parseResult.GetValue(Program.VerboseOption);
        TextWriter stdout = Console.Out;
        TextWriter stderr = Console.Error;
        string emailPrefix = request.EmailPrefix;
        request.SellerId = sellerId;
        var log = Steps(stderr);
        if (!await ConfirmCreateAsync(confirmed, dependencies, request, stderr, cancellationToken, sources).ConfigureAwait(false))
        {
            return 1;
        }

        try
        {
            await readSecrets(request, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            ErrorWriter.WriteMessage(exception.Message, stderr);
            return 1;
        }
        catch (OperationCanceledException)
        {
            log.Note("Canceled before the create was sent. Nothing was created.");
            return 1;
        }

        var recovery = new RecoveryCommands(parseResult, sellerId);
        DateTimeOffset requestStarted = dependencies.GetUtcNow();
        Program.WriteVerbose(verbose, () => "Creating a test account batch using the signed in Entra ID token");
        var creating = Stopwatch.StartNew();
        bool showsJob = XboxPartnerCommandSupport.ShowsJob(parseResult, noWait, stderr);
        StatusRow? submitted = null;
        string? sentCorrelationId = null;
        TestAccountJobResult accepted;
        try
        {
            // Sent once. Every failure that could follow the request leaving the process is
            // reported as an unknown outcome rather than retried.
            accepted = await log.RunAsync(
                "Submit",
                "Submitting test account creation job",
                () => client.CreateTestAccountBatchAsync(request, cancellationToken, correlationId => sentCorrelationId = correlationId),
                result =>
                {
                    submitted = StatusRow.Done(
                        "Submit",
                        FormattableString.Invariant($"Batch {result.Job.BatchId}"),
                        Line.Join(
                        [
                            Line.Plain($"Job {Clean(result.Job.JobId)}"),
                            string.IsNullOrWhiteSpace(result.CorrelationId)
                                ? null
                                : Line.Plain($"Correlation ID {Clean(result.CorrelationId)}"),
                        ]));
                    // A job that failed at once ends without the result of a create that succeeded.
                    return showsJob || (!result.Job.IsRunning && !result.Job.IsSucceeded) ? submitted : null;
                },
                outcomeUnknown: exception => sentCorrelationId is not null && IsOutcomeUnknownOnceSent(exception)).ConfigureAwait(false);
        }
        catch (Exception exception) when (sentCorrelationId is null)
        {
            if (exception is OperationCanceledException)
            {
                log.Note("Canceled before the create was sent. Nothing was created.");
            }
            else
            {
                WriteFailure(stderr, $"Request failed: {exception.Message} The create was not sent.");
            }

            return 1;
        }
        catch (XboxPartnerApiException exception) when (IsOutcomeUnknown(exception))
        {
            WriteFailure(stderr, FormatError(exception));
            WriteOutcomeUnknown(emailPrefix, requestStarted, recovery, stderr);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }
        catch (XboxPartnerApiException exception)
        {
            WriteFailure(stderr, FormatError(
                exception,
                DescribeFailure(exception.StatusCode, exception.ResponseBody, TestAccountRequest.Create),
                includeValidationErrors: true));
            return 1;
        }
        catch (XboxPartnerResponseException exception)
        {
            WriteFailure(
                stderr,
                $"The service accepted the request, but its response could not be read: {exception.Message}",
                correlationId: exception.CorrelationId);
            WriteOutcomeUnknown(emailPrefix, requestStarted, recovery, stderr);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }
        // ConnectionError is left out: the handler can resend on a new connection after a pooled one
        // drops, so a failed connect does not prove an earlier attempt never reached the service.
        catch (HttpRequestException exception) when (exception.HttpRequestError is
            HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError)
        {
            WriteFailure(stderr, $"Request failed: {exception.Message} The request did not reach the service.");
            return 1;
        }
        catch (Exception exception)
        {
            WriteFailure(stderr, exception switch
            {
                OperationCanceledException when cancellationToken.IsCancellationRequested =>
                    "Canceled while waiting for the service to answer the create.",
                OperationCanceledException => "Timed out waiting for the service to answer the create.",
                HttpRequestException or IOException =>
                    $"The connection failed while waiting for the service to answer the create: {exception.Message}",
                _ => $"The create was sent, but failed before its answer could be read: {exception.Message}",
            }, exception, sentCorrelationId: sentCorrelationId);
            WriteOutcomeUnknown(emailPrefix, requestStarted, recovery, stderr);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }

        TestAccountJob job = accepted.Job;
        if (noWait || !job.IsRunning)
        {
            return Finish(
                accepted, recovery, output, stdout, stderr, runningNote: null, afterSteps: true,
                elapsed: job.IsRunning ? null : creating.Elapsed);
        }

        return await WaitAndFinishAsync(
            client, accepted, sellerId, timeout, recovery, output, verbose, dependencies, stdout, stderr,
            cancellationToken, showsJob ? null : submitted, creating).ConfigureAwait(false);
    }

    /// <summary>
    /// True when the create may have created a batch: any 3xx, a redirect the client doesn't follow
    /// and that doesn't say whether the request was acted on, and any 5xx, except a 503 whose code says
    /// XboxPartner refused it before any upstream call (<c>feature_disabled</c> or
    /// <c>service_configuration_invalid</c>). XboxPartner can answer 502 after the batch was
    /// accepted, and the network in front of XboxPartner answers 503 or 504 with no code both when
    /// no backend was reached and when the connection reset after the request was forwarded, so a
    /// 5xx without one of those codes says nothing about how far the request got.
    /// </summary>
    internal static bool IsOutcomeUnknown(XboxPartnerApiException exception) =>
        (int)exception.StatusCode is < 400 or >= 500 &&
        !(exception.StatusCode == HttpStatusCode.ServiceUnavailable &&
            ReadProblemString(exception.ResponseBody, "code") is "feature_disabled" or "service_configuration_invalid");

    /// <summary>
    /// Whether a failure of a create, update, or delete that was sent leaves its outcome unknown. Only
    /// a refusal, or a connection that couldn't resolve the host or secure itself, shows nothing changed.
    /// </summary>
    private static bool IsOutcomeUnknownOnceSent(Exception exception) => exception switch
    {
        XboxPartnerApiException api => IsOutcomeUnknown(api),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError } => false,
        _ => true,
    };

    private static void WriteOutcomeUnknown(
        string emailPrefix,
        DateTimeOffset requestStarted,
        RecoveryCommands recovery,
        TextWriter stderr)
    {
        string started = requestStarted.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        ErrorWriter.WriteWarning(
            "The create may have reached the service, so it is unknown whether a batch was created. " +
            "Do not run it again yet; the create is not safe to retry blindly.",
            stderr);
        Steps(stderr).Note(string.Join(
            Environment.NewLine,
            "To find out:",
            "1. Wait a few minutes; a batch still being created may not be listed yet.",
            $"2. Run: {recovery.Build("batch", "list", "--mine", "--email-prefix", emailPrefix)}",
            $"   and look for a batch created at or after {started}.",
            "3. If that batch's jobId is set, follow it: " + recovery.Template(
                "job", "wait", RecoveryCommands.JobIdPlaceholder, "--batch-id", RecoveryCommands.BatchIdPlaceholder),
            "   If its jobId is null, the job has stopped; inspect it: " +
                recovery.Template("batch", "get", RecoveryCommands.BatchIdPlaceholder),
            "4. Create again only if no such batch exists."));
    }

    internal static async Task<bool> ConfirmCreateAsync(
        bool confirmed,
        TestAccountCommandDependencies dependencies,
        CreateTestAccountBatchRequest request,
        TextWriter stderr,
        CancellationToken cancellationToken,
        (string? Seller, string? Sandboxes) sources = default)
    {
        var log = Steps(stderr);
        void Setting(string label, string? given, string serviceDefault, string? detail = null) =>
            log.Write(given is null
                ? StatusRow.Done(label, serviceDefault, Line.Join([Line.Plain(detail), Line.Plain("Service default")]))
                : StatusRow.Done(label, given, detail is null ? null : Line.Plain(detail)));

        log.Write(SellerRow(request.SellerId, sources.Seller));
        log.Write(StatusRow.Done(
            "Sandboxes",
            Line.Join(request.Sandboxes.Select(sandbox => (Line?)Line.Plain(sandbox))),
            sources.Sandboxes is { } source ? Line.Plain(source) : null));
        log.Write(StatusRow.Done("Accounts", TerminalValues.Count(request.Count, "account"), $"Email prefix {request.EmailPrefix}"));
        if (request.ChildCount is > 0 and int children)
        {
            log.Write(StatusRow.Done("Children", TerminalValues.Count(children, "child account"), "Linked to the first account"));
        }

        log.Write(StatusRow.Done("Question", request.SecurityQuestion));
        Setting("First name", request.FirstName, "Test");
        Setting("Last name", request.LastName, "Account");
        Setting("Subscription", request.Subscription, "Gold");
        Setting("Locale", request.Locale, "en-US");
        Setting("Alternate email", request.AlternateEmail, "Your developer email");
        Setting(
            "Expires",
            request.AccessExpirationDate is { } expiry ? TerminalValues.Time(expiry).ToPlainText() : null,
            "In three months",
            "Sandbox access");
        if (request.Keywords is { Count: > 0 } keywords)
        {
            log.Write(StatusRow.Done("Tags", Line.Join(keywords.Select(tag => (Line?)Line.Plain(tag)))));
        }

        log.Write(StatusRow.Warning("Limit", "Seller's test account limit", "Counted until the batch is deleted"));

        return await log.ConfirmAsync(
            confirmed,
            dependencies.Prompt,
            $"Create batch \"{request.EmailPrefix}\"?",
            cancellationToken,
            "Nothing was created.").ConfigureAwait(false);
    }

    private static string? Trim(string? value) => value?.Trim();

    private static DateTimeOffset? ParseExpiration(string value) =>
        DateTimeOffset.TryParse(
            value.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset parsed)
            ? parsed
            : null;

    private static void RequireAtLeast(OptionResult result, string name, int minimum)
    {
        if (result.Tokens.Count > 0 &&
            int.TryParse(result.Tokens[0].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
            value < minimum)
        {
            result.AddError(minimum == 0
                ? $"{name} must not be negative."
                : FormattableString.Invariant($"{name} must be at least {minimum}."));
        }
    }

    internal static Option<string?> CreateTimeoutOption(string subject = "the job")
    {
        var option = new Option<string?>("--timeout")
        {
            Description = $"How long to wait for {subject}, such as 10m or 2h. Default: 5m. At most 7d.",
            HelpName = "duration",
        };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && ParseDuration(result.Tokens[0].Value) is null)
            {
                result.AddError("--timeout must be a positive duration of at most 7d, such as 90s, 10m, 2h, or 1d.");
            }
        });
        return option;
    }

    internal static TimeSpan ReadTimeout(ParseResult parseResult, Option<string?> timeoutOption) =>
        parseResult.GetValue(timeoutOption) is { } value ? ParseDuration(value) ?? DefaultWaitTimeout : DefaultWaitTimeout;

    internal static TimeSpan? ParseDuration(string value)
    {
        Match match = DurationPattern().Match(value.Trim());
        if (!match.Success ||
            !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long amount) ||
            amount <= 0 ||
            amount > (long)MaximumWaitTimeout.TotalSeconds)
        {
            return null;
        }

        TimeSpan duration = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "s" => TimeSpan.FromSeconds(amount),
            "m" => TimeSpan.FromMinutes(amount),
            "h" => TimeSpan.FromHours(amount),
            _ => TimeSpan.FromDays(amount),
        };
        return duration <= MaximumWaitTimeout ? duration : null;
    }

    [GeneratedRegex("^([0-9]{1,9})([smhdSMHD])$")]
    private static partial Regex DurationPattern();

    /// <summary>Builds copyable follow up commands that keep the caller's environment options.</summary>
    private sealed class RecoveryCommands(ParseResult parseResult, long? sellerId)
    {
        /// <summary>Left unquoted so the reader sees what to substitute; nothing else is.</summary>
        public const string JobIdPlaceholder = "<job-id>";
        public const string BatchIdPlaceholder = "<batch-id>";

        /// <summary>Builds a runnable command; every argument is quoted.</summary>
        public string Build(params string[] arguments) => Compose(keepPlaceholders: false, arguments);

        /// <summary>
        /// Builds a command for the reader to fill in. Only call it with placeholders and fixed
        /// text, never values from a response, since placeholders are left unquoted.
        /// </summary>
        public string Template(params string[] arguments) => Compose(keepPlaceholders: true, arguments);

        private string Compose(bool keepPlaceholders, string[] arguments)
        {
            var parts = new List<string> { "test-account" };
            parts.AddRange(arguments.Select(argument =>
                keepPlaceholders && argument is JobIdPlaceholder or BatchIdPlaceholder
                    ? argument
                    : ShellQuoting.Quote(argument)));
            if (sellerId is { } id)
            {
                parts.Add("--seller-id");
                parts.Add(id.ToString(CultureInfo.InvariantCulture));
            }

            return RecoveryCommandArguments.Build(parseResult, parts);
        }

        public string Wait(TestAccountJob job) =>
            Build("job", "wait", Clean(job.JobId), "--batch-id", job.BatchId.ToString(CultureInfo.InvariantCulture));

        public string GetBatch(TestAccountJob job) => GetBatch(job.BatchId);

        public string GetBatch(long batchId) =>
            Build("batch", "get", batchId.ToString(CultureInfo.InvariantCulture));
    }
}
