// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class GameCommandFactory
{
    public static Command Create() =>
        Create(clientFactory: null);

    internal static Command Create(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies? creationDependencies = null)
    {
        var command = new Command("game", "List, get, and create Partner Center games");
        command.Subcommands.Add(CreateListCommand(clientFactory));
        command.Subcommands.Add(CreateGetCommand(clientFactory));
        var dependencies = creationDependencies ?? XboxPartnerJobDependencies.Default;
        command.Subcommands.Add(CreateCreateCommand(clientFactory, dependencies));
        command.Subcommands.Add(CreateJobCommand(clientFactory));
        return command.Requires(CommandRequirement.Authentication).Calls(ServiceEndpoints.XboxPartner);
    }

    private static Command CreateListCommand(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory)
    {
        var detailsOption = CreateDetailsOption();
        var sellerIdOption = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("list", "List games for a Partner Center seller");
        command.Options.Add(detailsOption);
        command.Options.Add(sellerIdOption);
        command.Options.Add(baseUrlOption);
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Scope:
                "All games belonging to the seller selected by --seller-id, XBOX_SELLER_ID, or 'context set'.",
            Output:
                "Each game's name, XBOX title ID, and Store ID, a row each; --details shows every field of each game instead. " +
                "--output json writes a JSON object with a games array; --output table groups games by TITLE ID, " +
                "and writes the result count and query duration to stderr. " +
                ListProgress.HelpOutput,
            Examples:
            [
                "xbox game list --seller-id 1234567",
                "xbox game list --seller-id 1234567 --output table",
                "xbox game list --seller-id 1234567 --details",
            ],
            LearnMore:
            [
                "Reads the catalog a page at a time and prints the complete list.",
                "A failed request prints no partial results and is not retried.",
            ],
            Table: XboxPartnerCommandSupport.GameTableView,
            Terminal: XboxPartnerCommandSupport.GameTerminalView));

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            ListAsync(
                parseResult,
                detailsOption,
                sellerIdOption,
                baseUrlOption,
                clientFactory,
                cancellationToken));
        return command;
    }

    private static Command CreateGetCommand(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory)
    {
        var titleIdArgument = new Argument<string?>("title-id")
        {
            Description =
                "Optional one-to-eight-digit hexadecimal XBOX title ID, with optional 0x prefix. Pass a Store ID with --store-id.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var storeIdOption = new Option<string?>("--store-id")
        {
            Description = "Microsoft Store ID of the game to retrieve.",
            HelpName = "id",
        };
        var keywordOption = new Option<string?>("--keyword")
        {
            Description =
                "Case-insensitive game-name substring. Cannot be combined with title-id or --store-id.",
            HelpName = "text",
        };
        var detailsOption = CreateDetailsOption();
        var sellerIdOption = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command(
            "get",
            "Get Partner Center games by XBOX title ID, or by --store-id or --keyword");
        command.Arguments.Add(titleIdArgument);
        command.Options.Add(storeIdOption);
        command.Options.Add(keywordOption);
        command.Options.Add(detailsOption);
        command.Options.Add(sellerIdOption);
        command.Options.Add(baseUrlOption);
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Scope:
                "Games belonging to the seller selected by --seller-id, XBOX_SELLER_ID, or 'context set'.",
            Output:
                "Each matching game's name, XBOX title ID, and Store ID, a row each; --details shows every field of each game instead. " +
                "--output json writes a JSON object with a games array; --output table groups games by TITLE ID, " +
                "and writes the result count and query duration to stderr. " +
                ListProgress.HelpOutput,
            Examples:
            [
                "xbox game get --store-id 9N0000000000 --seller-id 1234567",
                "xbox game get 1234ABCD --seller-id 1234567",
                "xbox game get --keyword headless --seller-id 1234567",
                "xbox game get 42 --store-id 9N0000000000 --seller-id 1234567",
                "xbox game get 1234ABCD --details --seller-id 1234567",
            ],
            LearnMore:
            [
                "At least one of title-id, --store-id, or --keyword is required.",
                "--keyword cannot be combined with title-id or --store-id.",
                "When title-id is supplied, --store-id can disambiguate the matching game.",
                "A title ID can identify multiple games.",
                "Partner Center can't search, so lookups read the catalog a page at a time; a Store ID lookup stops at its first match.",
            ],
            Table: XboxPartnerCommandSupport.GameTableView,
            Terminal: XboxPartnerCommandSupport.GameTerminalView));

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            GetAsync(
                parseResult,
                titleIdArgument,
                storeIdOption,
                keywordOption,
                detailsOption,
                sellerIdOption,
                baseUrlOption,
                clientFactory,
                cancellationToken));
        return command;
    }

    private static Option<bool> CreateDetailsOption() =>
        new("--details", "-d")
        {
            Description =
                "Show every field of each game. Cannot be combined with --output.",
        };

    private static async Task<int> ListAsync(
        ParseResult parseResult,
        Option<bool> detailsOption,
        Option<string?> sellerIdOption,
        Option<string?> baseUrlOption,
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        CancellationToken cancellationToken)
    {
        if (!ValidateDetailsOutput(parseResult, detailsOption))
        {
            return 1;
        }

        return await ExecuteAsync(
            parseResult,
            sellerIdOption,
            baseUrlOption,
            clientFactory,
            (client, baseUrl, sellerId, pageRead) =>
                client.GetGamesAsync(
                    baseUrl,
                    sellerId,
                    cancellationToken: cancellationToken,
                    pageRead: pageRead),
            (json, result, elapsed) =>
                XboxPartnerCommandSupport.WriteGameOutput(
                    json,
                    result,
                    elapsed,
                    detailsOption),
            cancellationToken);
    }

    private static async Task<int> GetAsync(
        ParseResult parseResult,
        Argument<string?> titleIdArgument,
        Option<string?> storeIdOption,
        Option<string?> keywordOption,
        Option<bool> detailsOption,
        Option<string?> sellerIdOption,
        Option<string?> baseUrlOption,
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        CancellationToken cancellationToken)
    {
        if (!ValidateDetailsOutput(parseResult, detailsOption))
        {
            return 1;
        }

        var rawTitleId = Normalize(parseResult.GetValue(titleIdArgument));
        string? titleId = null;
        var rawStoreId = parseResult.GetValue(storeIdOption);
        var rawKeyword = parseResult.GetValue(keywordOption);
        if (rawTitleId != null && !XboxTitleId.TryNormalize(rawTitleId, out titleId))
        {
            WriteError(InvalidTitleIdMessage(
                parseResult,
                titleIdArgument,
                rawTitleId,
                otherSelectorGiven: rawStoreId != null || rawKeyword != null));
            return 1;
        }

        var storeId = Normalize(rawStoreId);
        if (rawStoreId != null && storeId == null)
        {
            WriteError("--store-id must contain at least one non-whitespace character.");
            return 1;
        }

        var keyword = Normalize(rawKeyword);
        if (rawKeyword != null && keyword == null)
        {
            WriteError("--keyword must contain at least one non-whitespace character.");
            return 1;
        }

        if (titleId == null && storeId == null && keyword == null)
        {
            WriteError("At least one of title-id, --store-id, or --keyword is required.");
            return 1;
        }

        if (keyword != null && (titleId != null || storeId != null))
        {
            WriteError("--keyword cannot be combined with title-id or --store-id.");
            return 1;
        }

        return await ExecuteAsync(
            parseResult,
            sellerIdOption,
            baseUrlOption,
            clientFactory,
            (client, baseUrl, sellerId, pageRead) =>
                client.GetGamesAsync(
                    baseUrl,
                    sellerId,
                    titleId: titleId,
                    storeId: storeId,
                    keyword: keyword,
                    cancellationToken: cancellationToken,
                    pageRead: pageRead),
            (json, result, elapsed) =>
                XboxPartnerCommandSupport.WriteGameOutput(
                    json,
                    result,
                    elapsed,
                    detailsOption),
            cancellationToken);
    }

    private static bool ValidateDetailsOutput(
        ParseResult parseResult,
        Option<bool> detailsOption)
    {
        if (!parseResult.GetValue(detailsOption))
        {
            return true;
        }

        if (parseResult.GetResult(Program.OutputOption) is { Implicit: false })
        {
            WriteError("--details cannot be combined with --output.");
            return false;
        }

        return true;
    }

    private static string InvalidTitleIdMessage(
        ParseResult parseResult,
        Argument<string?> titleIdArgument,
        string value,
        bool otherSelectorGiven)
    {
        const string Expected =
            "title-id must be one to eight hexadecimal digits, with an optional 0x prefix.";
        if (!LooksLikeStoreId(value))
        {
            return $"{Expected} Use --store-id for a Store ID, or --keyword for a game name.";
        }

        if (otherSelectorGiven)
        {
            return $"{Expected} {value} looks like a Store ID; pass it with --store-id.";
        }

        // Rewrite the typed command line with the positional value moved to --store-id, keeping
        // every other token so the suggestion targets the same seller, profile, and output. The
        // title ID is the only positional argument, so once it moves to --store-id a "--"
        // end-of-options marker has nothing left to protect, and keeping it would make
        // --store-id read as a positional value.
        var positional = parseResult.GetResult(titleIdArgument)?.Tokens.FirstOrDefault();
        var arguments = new List<string> { CliIdentity.CommandName };
        foreach (var token in parseResult.Tokens)
        {
            if (token.Type == TokenType.DoubleDash)
            {
                continue;
            }

            if (ReferenceEquals(token, positional))
            {
                arguments.Add("--store-id");
                arguments.Add(ShellQuoting.Quote(value));
            }
            else
            {
                arguments.Add(ShellQuoting.Quote(token.Value));
            }
        }

        return $"{Expected} {value} looks like a Store ID. Did you mean:" +
            Environment.NewLine +
            $"  {string.Join(' ', arguments)}";
    }

    // A value with a 0x prefix is a mistyped hexadecimal title ID, even when it has a Store ID's
    // shape.
    private static bool LooksLikeStoreId(string value) =>
        !value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        XboxPartnerGameResolver.TryNormalizeStoreId(value, out _);

    private static async Task<int> ExecuteAsync(
        ParseResult parseResult,
        Option<string?> sellerIdOption,
        Option<string?> baseUrlOption,
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        Func<IXboxPartnerClient, string, string, Action<int>, Task<string>> request,
        Action<string, ParseResult, TimeSpan> writeOutput,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var configuration = Program.GetConfiguration(parseResult);
            var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(
                parseResult,
                baseUrlOption,
                configuration);
            using var client = clientFactory is null
                ? new XboxPartnerClient(configuration, authenticationService: Program.GetAuthentication(parseResult))
                : clientFactory(configuration);
            var sellerId = await XboxPartnerCommandSupport.GetSellerIdAsync(parseResult, sellerIdOption);
            string response;
            using (var progress = ListProgress.Start("Reading games"))
            {
                response = await request(client, baseUrl, sellerId, progress.PageRead);
            }

            stopwatch.Stop();
            writeOutput(response, parseResult, stopwatch.Elapsed);
            return 0;
        }
        catch (XboxPartnerApiException exception)
        {
            XboxPartnerCommandSupport.WriteGatewayError(exception, parseResult, correlationId: exception.CorrelationId);
            return 1;
        }
        catch (XboxPartnerResponseException exception)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception, exception.CorrelationId);
        }
        catch (InvalidOperationException exception)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception);
        }
        catch (InvalidDataException exception)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception);
        }
        catch (IOException exception)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception);
        }
        catch (HttpRequestException exception)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            return XboxPartnerCommandSupport.WriteLocalError(
                new TimeoutException("The request timed out.", exception));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return XboxPartnerCommandSupport.WriteLocalError(exception);
        }
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Command CreateCreateCommand(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var name = new Option<string>("--name")
        {
            Description = "Primary game name.",
            Required = true,
        };
        var devices = new Option<XboxPartnerDeviceFamily[]>("--supported-device")
        {
            Description = "Supported device family: xbox or desktop. Repeat for both.",
            Required = true,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        devices.CompletionSources.Add("xbox", "desktop");
        // Names only: enum parsing also takes a number, and merges a comma list into one value (xbox,desktop is desktop).
        devices.Validators.Add(result =>
        {
            foreach (var token in result.Tokens)
            {
                if (!Enum.GetNames<XboxPartnerDeviceFamily>().Contains(token.Value, StringComparer.OrdinalIgnoreCase))
                {
                    result.AddError(
                        $"--supported-device must be xbox or desktop, not '{token.Value}'. " +
                        "For both, repeat the option: --supported-device xbox --supported-device desktop.");
                }
            }
        });
        var sandbox = new Option<string?>("--sandbox-id")
        {
            Description = "Primary development sandbox ID.",
            HelpName = "id",
        };
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var confirm = new Option<bool>("--confirm", "--yes", "-y")
        {
            Description = "Confirm production game creation without prompting.",
        };
        var command = new Command("create", "Create a Partner Center game and wait for its creation job")
        {
            name, devices, sandbox, seller, baseUrl, confirm,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteCreationAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var gameName = result.GetValue(name)!.Trim();
                    var deviceFamilies = result.GetValue(devices)!;
                    var confirmed = result.GetResult(confirm) is { Implicit: false }
                        ? result.GetValue(confirm)
                        : result.GetValue(Program.ConfirmOption);
                    if (!await PlaytestCommandFactory.ConfirmAsync(
                        confirmed,
                        dependencies.Prompt,
                        $"The game '{XboxPartnerCommandSupport.ForTerminal(gameName)}' under seller {sellerId} cannot be deleted after it is created.",
                        "Create this game?",
                        "Game creation canceled.",
                        cancellationToken))
                    {
                        return 1;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Submitting game creation for seller {sellerId}.");
                    var log = StepLog.Start();
                    XboxPartnerGameCreationJob job;
                    string? sentCorrelationId = null;
                    try
                    {
                        // Do not retry an uncertain submission after a request or polling failure.
                        job = await log.RunAsync(
                            "Submit",
                            "Submitting game creation job",
                            () => client.CreateGameAsync(
                                url, sellerId,
                                new CreateXboxGameRequest(gameName, deviceFamilies, result.GetValue(sandbox)),
                                cancellationToken,
                                onSending: correlationId => sentCorrelationId = correlationId),
                            submitted => StatusRow.Done(
                                "Submit",
                                $"Job {XboxPartnerCommandSupport.ForTerminal(submitted.JobId)}",
                                string.IsNullOrWhiteSpace(submitted.CorrelationId)
                                    ? null
                                    : $"Correlation ID {XboxPartnerCommandSupport.ForTerminal(submitted.CorrelationId)}"),
                            outcomeUnknown: exception => sentCorrelationId is not null && !IsRefused(exception));
                    }
                    catch (OperationCanceledException) when (sentCorrelationId is null && cancellationToken.IsCancellationRequested)
                    {
                        log.Note("Canceled before the request was sent, so no game was created.");
                        return 1;
                    }
                    catch (Exception exception) when (sentCorrelationId is null || IsRefused(exception))
                    {
                        log.Note(
                            (sentCorrelationId is not null ? "The service didn't accept the request" : "The request wasn't sent") +
                            ", so no game was created. It's safe to address the error and run the create again.");
                        throw;
                    }
                    // Sent and not refused, so the game might have been created.
                    catch (Exception exception)
                    {
                        ErrorWriter.WriteWarning(
                            "Game creation was interrupted or its response could not be verified; " +
                            "it is unknown whether the game was created. Do not resubmit.",
                            Console.Error);
                        var recovery = BuildGameRecoveryCommand(result, sellerId);
                        log.Note($"Check its status with: {recovery}");
                        // Ctrl+C isn't reported as an error, so the request's ID is written here to trace it.
                        if (XboxPartnerCommandSupport.IsCallerCancellation(exception, cancellationToken))
                        {
                            XboxPartnerCommandSupport.WriteCorrelationRow(sentCorrelationId);
                        }

                        throw;
                    }

                    return await WaitForJobAsync(
                        result, log, client, url, sellerId, gameName, job, dependencies, cancellationToken);
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Scope: "Creates a game for --seller-id, XBOX_SELLER_ID, or the seller saved by 'context set'.",
            Output: "The game creation job's state, headed by the game's name, with its job ID, product ID, and any errors. " +
                "--output json writes the game creation job object. Submission progress, job ID, correlation ID, " +
                "and recovery commands go to stderr.",
            SafetyDetails: "Creates production state that cannot be deleted by the CLI or in Partner Center. Requires " +
                "--confirm (--yes, -y) or terminal confirmation. " +
                "Submission is never retried.",
            LearnMore:
            [
                "Use 'xbox game job get <job-id>' to check an existing creation job without submitting again.",
                "Waits up to 120 seconds, polling every 5 seconds unless the service supplies Retry-After, " +
                "and retries brief failures reading the job's status. " +
                "If the wait ends, the command returns the accepted job and exits 0; creation might still be running. " +
                "Exit 2 means the job ended without creating the game. Exit 1 means submission or status checking failed, " +
                "not necessarily that creation failed. Follow the recovery instructions on stderr before retrying.",
            ],
            Examples:
            [
                "xbox game create --name \"Nod Arena\" --supported-device xbox --supported-device desktop " +
                    "--sandbox-id TESTSB.42 --seller-id 1234567",
                "xbox game create --name \"Nod Arena\" --supported-device xbox --seller-id 1234567 " +
                    "--confirm --output json-compact",
            ],
            Terminal: JobView(context => context.ParseResult?.GetValue(name)?.Trim() ?? "-", named: true)));
    }

    private static Command CreateJobCommand(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory)
    {
        var group = new Command("job", "Inspect game-creation jobs");
        var jobId = new Argument<string>("job-id") { Description = "Game-creation job ID." };
        jobId.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
            {
                result.AddError("The job ID cannot be empty.");
            }
        });
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("get", "Get the state of a game-creation job")
        {
            jobId, seller, baseUrl,
        };

        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteCreationAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var id = result.GetValue(jobId)!;
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Reading game creation job {XboxPartnerCommandSupport.ForTerminal(id)} " +
                            $"for seller {sellerId}.");
                    var job = await client.GetGameCreationJobAsync(url, sellerId, id, cancellationToken);

                    Program.WriteVerbose(result.GetValue(Program.VerboseOption), () => "Request succeeded.");
                    WriteJobResponse(job.RawResponse, result);
                    return job.Completed && !job.Succeeded ? 2 : 0;
                },
                cancellationToken));
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Scope: "One game-creation job for --seller-id, XBOX_SELLER_ID, or the seller saved by 'context set'.",
            Output: "The job's state, with its product ID and any errors. --output json writes the game creation " +
                "job object. Diagnostics go to stderr.",
            SafetyDetails: "Read-only; never resubmits creation. Exits 0 for a running or succeeded job, " +
                "2 for terminal job failure, and 1 for request or cancellation errors.",
            LearnMore: ["Use the job ID returned by 'xbox game create'. Checking a job never creates another game."],
            Examples: ["xbox game job get JOB_ID --seller-id 123"],
            Terminal: JobView(context => context.ParseResult?.GetValue(jobId) ?? "-", named: false)));
        group.Subcommands.Add(command);
        return group.WithMetadata(new CommandMetadata(
            Scope: "Asynchronous jobs started by 'xbox game create'."));
    }

    private static async Task<int> WaitForJobAsync(
        ParseResult result,
        StepLog log,
        IXboxPartnerClient client,
        string baseUrl,
        string sellerId,
        string gameName,
        XboxPartnerGameCreationJob initial,
        XboxPartnerJobDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var recovery = BuildGameRecoveryCommand(result, sellerId, initial.JobId);
        var displayJobId = XboxPartnerCommandSupport.ForTerminal(initial.JobId);
        string RecoveryLine(string lead, string unsafeIdAdvice) => CanPrintJobId(initial.JobId)
            ? $"{lead} with: {recovery}"
            : $"The job ID can't be shown safely, so {unsafeIdAdvice} Run: {recovery}";
        const string UnknownOutcomeAdvice = "list games to see whether the game was created. Don't resubmit.";
        var verbose = result.GetValue(Program.VerboseOption);
        var timeout = XboxPartnerJobPoller.DefaultTimeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);

        // The terminal format's result says how the job ended, so only the other formats get a row for it.
        var terminal = OutputOptions.From(result).IsTerminal;
        if (!initial.Completed)
        {
            log.Write(StatusRow.Info("Wait", $"Up to {timeout} seconds", $"Job {displayJobId}"));
        }

        XboxPartnerGameCreationJob? completed;
        try
        {
            completed = await log.RunAsync(
                "Status",
                $"Creating game {gameName}",
                () => XboxPartnerJobPoller.PollAsync(
                    initial,
                    requestToken =>
                    {
                        Program.WriteVerbose(verbose, () => $"Reading game creation job {displayJobId}.");
                        return client.GetGameCreationJobAsync(baseUrl, sellerId, initial.JobId, requestToken);
                    },
                    dependencies.DelayAsync, cancellationToken, dependencies.GetUtcNow),
                job => job switch
                {
                    null => StatusRow.Warning("Status", "Still running", Line.Join([$"Job {displayJobId}", $"not finished within {timeout} seconds"])),
                    _ when terminal => null,
                    { Succeeded: true } => StatusRow.Done("Status", "Completed", $"Job {XboxPartnerCommandSupport.ForTerminal(job.JobId)}"),
                    _ => StatusRow.Failed(
                        "Status", "Completed without creating the game", $"Job {XboxPartnerCommandSupport.ForTerminal(job.JobId)}"),
                });
        }
        catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception))
        {
            ErrorWriter.WriteWarning(
                exception switch
                {
                    OperationCanceledException =>
                        $"Stopped waiting for job {displayJobId}; it may still be running.",
                    XboxPartnerApiException =>
                        "The game was submitted, but its status could not be read.",
                    _ =>
                        $"The game was submitted, but its status could not be read: {XboxPartnerCommandSupport.ForTerminal(exception.Message)}",
                },
                Console.Error);
            log.Note(RecoveryLine("Check its status", UnknownOutcomeAdvice));
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            return 1;
        }

        if (completed is null)
        {
            log.Note(RecoveryLine("Check its status", UnknownOutcomeAdvice));
            WriteJobResponse(initial.RawResponse, result, afterSteps: true);
            return 0;
        }

        WriteJobResponse(completed.RawResponse, result, afterSteps: true);
        if (!completed.Succeeded)
        {
            log.Note(RecoveryLine("Review the job", "list recent games to review it."));
        }

        return completed.Succeeded ? 0 : 2;
    }

    private static async Task<int> ExecuteCreationAsync(
        ParseResult result,
        Option<string?> sellerOption,
        Option<string?> baseUrlOption,
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        Func<IXboxPartnerClient, string, string, Task<int>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var configuration = Program.GetConfiguration(result);
            var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(result, baseUrlOption, configuration);
            using var client = clientFactory is null
                ? new XboxPartnerClient(configuration, authenticationService: Program.GetAuthentication(result))
                : clientFactory(configuration);
            var sellerId = await XboxPartnerCommandSupport.GetSellerIdAsync(result, sellerOption).WaitAsync(cancellationToken);
            return await action(client, baseUrl, sellerId);
        }
        catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception)
            && !XboxPartnerCommandSupport.IsCallerCancellation(exception, cancellationToken))
        {
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            return 1;
        }
    }

    // A result written after steps is set apart from them by a blank line on stderr.
    private static void WriteJobResponse(string json, ParseResult result, bool afterSteps = false)
    {
        var job = JsonNode.Parse(json)!.AsObject();
        if (job.ContainsKey("game") && job.TryGetPropertyValue("errors", out var errors))
        {
            job.Remove("errors");
            job.Add("errors", errors);
        }

        var output = OutputOptions.From(result);
        if (output.IsJson)
        {
            Console.WriteLine(Program.FormatOutput(job.ToJsonString(), output.IsCompact, dataOnly: false));
            return;
        }

        if (afterSteps)
        {
            Console.Error.WriteLine();
        }

        ResultWriter.Write(job.ToJsonString(), output, Console.Out, Console.Error, envelope: false);
    }

    private static void WriteError(string message) =>
        ErrorWriter.WriteMessage(message, Console.Error);

    /// <summary>
    /// A game-creation job: the state it's in, headed by <paramref name="subject"/>, then, when
    /// <paramref name="named"/> says the subject is the game's name, its job ID, and its product ID
    /// and errors.
    /// </summary>
    private static TerminalView JobView(Func<TerminalContext, string> subject, bool named) => TerminalView.Outcome(
        context => JobHead(context.Payload, Line.Plain(subject(context)).In(StyleNames.GridValueSubject)),
        context => JobFields(context.Payload, named));

    private static StatusRow JobHead(JsonElement job, Line subject)
    {
        var status = JobString(job, "status");
        var result = JobString(job, "result");
        if (!string.Equals(status, "completed", StringComparison.Ordinal))
        {
            return StatusRow.Outcome("Running", subject, status is null ? null : $"status {status}");
        }

        return result switch
        {
            "succeeded" => StatusRow.Done("Created", subject),
            "failed" => StatusRow.Failed("Failed", subject, "The game wasn't created"),
            _ => StatusRow.Warning("Completed", subject, result is null ? null : $"result {result}"),
        };
    }

    private static IEnumerable<StatusRow> JobFields(JsonElement job, bool named)
    {
        if (named)
        {
            yield return StatusRow.Field("Job ID", JobString(job, "jobId") ?? "-");
        }

        if (TerminalValues.Read(job, "game.productId") is { ValueKind: JsonValueKind.String } productId)
        {
            yield return StatusRow.Field("Product ID", TerminalValues.Text(productId));
        }

        if (TerminalValues.Read(job, "errors") is { ValueKind: JsonValueKind.Array } errors)
        {
            foreach (var error in errors.EnumerateArray())
            {
                var code = JobString(error, "code");
                var message = JobString(error, "message");
                yield return StatusRow.Field("Error", Line.Join([Line.Plain(code), Line.Plain(message)]));
            }
        }
    }

    private static string? JobString(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary>
    /// Whether the service answered the create without creating a game: a definite rejection, or a
    /// 504 whose code says the service timed out checking the sandbox before it submitted anything.
    /// </summary>
    private static bool IsRefused(Exception exception) =>
        !XboxPartnerCommandSupport.IsUncertainSubmission(exception) ||
        (exception is XboxPartnerApiException { StatusCode: HttpStatusCode.GatewayTimeout } api &&
            TestAccountCommandFactory.ReadProblemString(api.ResponseBody, "code") == "sandbox_check_timeout");

    private static bool CanPrintJobId(string jobId) => XboxPartnerCommandSupport.ForTerminal(jobId) == jobId;

    // A job ID that would change when printed safely can't be pasted back as the same ID, so
    // recovery lists games instead of naming a different job.
    private static string BuildGameRecoveryCommand(
        ParseResult result, string sellerId, string? jobId = null) =>
        XboxPartnerCommandSupport.BuildRecoveryCommand(
            result,
            jobId is null || !CanPrintJobId(jobId)
                ? "game list"
                : $"game job get {ShellQuoting.Quote(jobId)}",
            sellerId);
}
