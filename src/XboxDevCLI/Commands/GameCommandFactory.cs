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
    private const string XboxGameProgramsUrl = "https://developer.microsoft.com/games/partner";

    /// <summary>
    /// What Partner Center's message says when it refuses the XBOX device family, which only an
    /// account in an XBOX game program, such as ID@XBOX, can choose. The refusal has no error code
    /// of its own, so its message is what identifies it.
    /// </summary>
    private const string XboxDeviceFamilyRefused = "SupportedDeviceFamilies has disallowed selection(s)";

    private static readonly string XboxGameProgramNote =
        "Your Partner Center account can't create games for XBOX consoles without an XBOX game program, " +
        $"such as ID@XBOX: {XboxGameProgramsUrl}\n" +
        $"To create a PC game instead, run '{CliIdentity.CommandName} game create' again with only " +
        "--supported-device desktop.";

    /// <summary>Exit code for a create whose job was accepted but whose wait ended before it finished.</summary>
    internal const int WaitEndedExitCode = 4;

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
        var command = new Command("list", "List a seller's Partner Center games");
        command.Options.Add(detailsOption);
        command.Options.Add(sellerIdOption);
        command.Options.Add(baseUrlOption);
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "A row for each game: its name, XBOX title ID, and Store ID. --output json writes a games array with " +
                "each game's productId, storeId, xboxTitleId, SCID, name, and package identity. With --output table, " +
                "a row per XBOX title ID.",
            Examples:
            [
                new("List the seller's games", "xbox game list"),
                new("List them as a table", "xbox game list --output table"),
                new("Show every identifier of each game", "xbox game list --details"),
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
            Description = "XBOX title ID, such as 1234ABCD.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var storeIdOption = new Option<string?>("--store-id")
        {
            Description = "Microsoft Store ID, such as 9N0000000000. With title-id, narrows the match.",
            HelpName = "id",
        };
        var keywordOption = new Option<string?>("--keyword")
        {
            Description = "Text the game's name contains, ignoring case. Can't be combined with title-id or --store-id.",
            HelpName = "text",
        };
        var detailsOption = CreateDetailsOption();
        // The title-id argument can't be filled in from context, so this hidden option carries the
        // saved title when no selector is given.
        var savedTitleIdOption = XboxPartnerCommandSupport.CreateTitleIdOption(
            "XBOX title ID, such as 1234ABCD.",
            result => result.GetValue(titleIdArgument) is null
                && result.GetResult(storeIdOption) is not { Implicit: false }
                && result.GetResult(keywordOption) is not { Implicit: false });
        savedTitleIdOption.Hidden = true;
        titleIdArgument.Description += $" Default: {ContextResolver.GetVariable(savedTitleIdOption)}, then saved "
            + "context, unless you pass --store-id or --keyword.";
        var sellerIdOption = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command(
            "get",
            "Get Partner Center games by XBOX title ID, or by --store-id or --keyword");
        command.Arguments.Add(titleIdArgument);
        command.Options.Add(storeIdOption);
        command.Options.Add(keywordOption);
        command.Options.Add(savedTitleIdOption);
        command.Options.Add(detailsOption);
        command.Options.Add(sellerIdOption);
        command.Options.Add(baseUrlOption);
        command.Validators.Add(result =>
        {
            if (result.GetValue(titleIdArgument) is not null && result.GetResult(savedTitleIdOption) is { Implicit: false })
            {
                result.AddError("Pass the title ID once, as title-id or --title-id.");
            }
        });
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "A row for each matching game: its name, XBOX title ID, and Store ID. --output json writes a games " +
                "array, as game list does. A title ID can match more than one game.",
            Examples:
            [
                new("Get the games of the title in saved context", "xbox game get"),
                new("Get a game by its Store ID", "xbox game get --store-id 9N0000000000"),
                new("Get the games with an XBOX title ID, with every identifier", "xbox game get 1234ABCD --details"),
                new("Find games by name", "xbox game get --keyword \"nod arena\""),
            ],
            Table: XboxPartnerCommandSupport.GameTableView,
            Terminal: XboxPartnerCommandSupport.GameTerminalView));

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            GetAsync(
                parseResult,
                titleIdArgument,
                savedTitleIdOption,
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
            Description = "Show a block of text per game, with every identifier. Can't be combined with --output.",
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
        Option<string?> savedTitleIdOption,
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

        var rawTitleId = Normalize(parseResult.GetValue(titleIdArgument) ?? parseResult.GetValue(savedTitleIdOption));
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
            var invocation = Program.GetInvocation(parseResult);
            if (!invocation.IsAutomationSelected && await ContextResolver.ReadIdentityAsync(parseResult) is null)
            {
                TelemetryRecorder.RecordError(TelemetryErrorTypes.Auth);
                WriteError(AuthenticationService.NotSignedInMessage);
                return 1;
            }

            var hint = invocation.IsAutomationSelected
                ? "To use a default title, set XBOX_TITLE_ID."
                : "To use a default title, set XBOX_TITLE_ID or run "
                    + $"'{ContextProfiles.ContextCommand(ContextProfiles.From(parseResult), "set title-id <id>")}'.";
            WriteError($"At least one of title-id, --store-id, or --keyword is required. {hint}");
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
            Description = "The game's name.",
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
            Description = "The game's development sandbox: an existing Shared sandbox.",
            HelpName = "id",
        };
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var confirm = new Option<bool>("--confirm", "--yes", "-y")
        {
            Description = "Create without asking first.",
        };
        var command = new Command("create", "Create a Partner Center game, and wait for its creation job")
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
                    if (!await ChangeSteps.ConfirmAsync(
                        confirmed,
                        dependencies.Prompt,
                        [
                            StatusRow.Done(
                                "Game",
                                Line.Plain(gameName).In(StyleNames.GridValueSubject),
                                Line.Join([
                                    .. deviceFamilies.Distinct().Select(family => (Line?)(family == XboxPartnerDeviceFamily.Xbox ? "XBOX" : "PC")),
                                    $"seller {sellerId}",
                                ])),
                            StatusRow.Warning("Create", "Can't be undone", "A game can't be deleted"),
                        ],
                        ChangeSteps.Question("Create", gameName),
                        "No game was created.",
                        cancellationToken))
                    {
                        return 1;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Submitting game creation for seller {sellerId}.");
                    var log = StepLog.Start();
                    var creating = Stopwatch.StartNew();
                    var showsJob = XboxPartnerCommandSupport.ShowsJob(result);
                    StatusRow? submitted = null;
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
                    catch (Exception exception) when (XboxPartnerCommandSupport.IsRequestError(exception))
                    {
                        ErrorWriter.WriteWarning(
                            "Game creation was interrupted or its response could not be verified; " +
                            "it is unknown whether the game was created. Do not resubmit.",
                            Console.Error);
                        var recovery = BuildGameRecoveryCommand(result, sellerId);
                        log.Note($"Check its status with: {recovery}");
                        XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken, sentCorrelationId);
                        return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
                    }

                    return await WaitForJobAsync(
                        result, log, client, url, sellerId, gameName, job, showsJob ? null : submitted, creating,
                        dependencies, cancellationToken);
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details:
                "You can't delete a game, in the CLI or in Partner Center. A game for XBOX consoles needs an XBOX game " +
                "program, such as ID@XBOX.",
            Output:
                "The finished job's result, headed by the game's name, with its job ID, product ID, and any errors. " +
                "--output json writes the creation job, with its status, errors, and the game. Nothing is written to " +
                "stdout on exit 1, 3, or 4.",
            Examples:
            [
                new("Create a game for XBOX and PC", "xbox game create --name \"Nod Arena\" --supported-device xbox --supported-device desktop --sandbox-id TESTSB.42 --seller-id 1234567"),
                new("Create a PC game, without an XBOX game program", "xbox game create --name \"Nod Arena\" --supported-device desktop --seller-id 1234567"),
                new("Create a game without asking first", "xbox game create --name \"Nod Arena\" --supported-device xbox --seller-id 1234567 --confirm"),
            ],
            LearnMore: [XboxGameProgramsUrl],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(2, "The job ended without creating the game. See its errors field."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
                new(4, "Started, but the wait ended before it finished. stderr gives a command to check it."),
            ],
            Terminal: JobView(context => context.ParseResult?.GetValue(name)?.Trim() ?? "-", named: true)));
    }

    private static Command CreateJobCommand(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory)
    {
        var group = new Command("job", "Inspect game-creation jobs");
        var jobId = new Argument<string>("job-id") { Description = "Creation job ID, which game create prints." };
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
                    if (NeedsXboxGameProgram(job))
                    {
                        StepLog.Start().Note(XboxGameProgramNote);
                    }

                    return job.Completed && !job.Succeeded ? 2 : 0;
                },
                cancellationToken));
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "The job's state, with its product ID and any errors. --output json writes the creation job: its " +
                "status, its errors, and the game once it exists.",
            Examples:
            [
                new("Check a creation job", "xbox game job get 11111111-2222-3333-4444-555555555555"),
            ],
            ExitCodes:
            [
                new(0, "The job succeeded or is still running."),
                new(1, "The job couldn't be read."),
                new(2, "The job ended without creating the game. See its errors field."),
            ],
            Terminal: JobView(context => context.ParseResult?.GetValue(jobId) ?? "-", named: false)));
        group.Subcommands.Add(command);
        return group;
    }

    private static async Task<int> WaitForJobAsync(
        ParseResult result,
        StepLog log,
        IXboxPartnerClient client,
        string baseUrl,
        string sellerId,
        string gameName,
        XboxPartnerGameCreationJob initial,
        StatusRow? submitted,
        Stopwatch creating,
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

        // A wait that doesn't end in the game's creation writes the held row naming the job first.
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

        // The terminal format's result says how the job ended, so only the other formats get a row for it.
        var terminal = OutputOptions.From(result).IsTerminal;
        var waiting = Stopwatch.StartNew();
        XboxPartnerGameCreationJob? completed;
        try
        {
            // No held row means the job showed at once, so the wait shows too.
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
                    null => Unfinished(StatusRow.Warning(
                        "Status", "Still running", Line.Join([$"Job {displayJobId}", $"not finished within {timeout} seconds"]))),
                    { Succeeded: true } => terminal
                        ? null
                        : StatusRow.Done("Status", "Completed", $"Job {XboxPartnerCommandSupport.ForTerminal(job.JobId)}"),
                    _ => Unfinished(terminal
                        ? null
                        : StatusRow.Failed(
                            "Status", "Completed without creating the game", $"Job {XboxPartnerCommandSupport.ForTerminal(job.JobId)}")),
                },
                settleFailure: false,
                waiting: submitted is null && !initial.Completed
                    ? StatusRow.Info("Wait", $"Up to {timeout} seconds", $"Job {displayJobId}")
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
                        $"Stopped waiting for job {displayJobId}; it may still be running.",
                    XboxPartnerApiException =>
                        "The game was submitted, but its status could not be read.",
                    _ =>
                        $"The game was submitted, but its status could not be read: {XboxPartnerCommandSupport.ForTerminal(exception.Message)}",
                },
                Console.Error);
            log.Note(RecoveryLine("Check its status", UnknownOutcomeAdvice));
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            return WaitEndedExitCode;
        }

        if (completed is null)
        {
            log.Note(RecoveryLine("Check its status", UnknownOutcomeAdvice));
            return WaitEndedExitCode;
        }

        WriteJobResponse(completed.RawResponse, result, afterSteps: true, creating.Elapsed);
        if (NeedsXboxGameProgram(completed))
        {
            log.Note(XboxGameProgramNote);
        }
        else if (!completed.Succeeded)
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

    // A result written after steps is set apart from them by a blank line on stderr, when there are any.
    private static void WriteJobResponse(string json, ParseResult result, bool afterSteps = false, TimeSpan? elapsed = null)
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
            ResultWriter.SetApart(Console.Error);
        }

        ResultWriter.Write(job.ToJsonString(), output, Console.Out, Console.Error, envelope: false, elapsed: elapsed);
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
            "succeeded" => StatusRow.Outcome("Created", subject),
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

        if (TerminalValues.Read(job, "errors") is { } errors)
        {
            foreach (var error in JobErrors(errors))
            {
                var code = JobString(error, "code");
                var message = JobString(error, "message");
                yield return StatusRow.Field("Error", Line.Join([Line.Plain(code), Line.Plain(message)]));
            }
        }
    }

    /// <summary>
    /// Every error in a job's <c>errors</c>, each followed by the errors in its <c>details</c>, which
    /// usually say what went wrong.
    /// </summary>
    private static IEnumerable<JsonElement> JobErrors(JsonElement errors)
    {
        if (errors.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var error in errors.EnumerateArray())
        {
            yield return error;
            if (TerminalValues.Read(error, "details") is { } details)
            {
                foreach (var detail in JobErrors(details))
                {
                    yield return detail;
                }
            }
        }
    }

    /// <summary>Whether <paramref name="job"/> failed because Partner Center refused the XBOX device family.</summary>
    private static bool NeedsXboxGameProgram(XboxPartnerGameCreationJob job)
    {
        if (!job.Failed)
        {
            return false;
        }

        using var document = JsonDocument.Parse(job.RawResponse);
        return TerminalValues.Read(document.RootElement, "errors") is { } errors &&
            JobErrors(errors).Any(error =>
                JobString(error, "message")?.Contains(XboxDeviceFamilyRefused, StringComparison.Ordinal) == true);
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
