// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Completions;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI;

public class Program
{
    internal const long DefaultMaxRequestBodyBytes = 1 * 1024 * 1024;

    // Each invocation's dependencies follow its ParseResult, without a static cache keeping
    // completed invocations alive. ShareConfiguration carries them across context reparsing.
    // GetValue can run its factory more than once under contention; the stored Lazy ensures only
    // one invocation captures the environment.
    private static readonly ConditionalWeakTable<ParseResult, Lazy<CommandInvocation>> Invocations = new();

    /// <summary>
    /// Parser configuration that disables response-file expansion (<c>@file</c> arguments).
    /// Without this, <see cref="System.CommandLine"/> tries to open the path as a file and
    /// throws <see cref="UnauthorizedAccessException"/> when it encounters a directory or a
    /// path it cannot read.  XboxDevCLI does not document or support response files, so we
    /// disable the feature to make parsing fail-safe against arbitrary argv.
    /// </summary>
    internal static readonly ParserConfiguration NoResponseFileConfig =
        new() { ResponseFileTokenReplacer = null };

    // Shared options. OptionScope.Attach adds one instance from each of these factories to every
    // command in a tree that uses it; read them with OptionScope.GetSharedValue, which finds that
    // instance by name.
    internal static readonly Option<string?> ClientIdOption = CreateClientIdOption();

    internal static readonly Option<string?> TenantIdOption = CreateTenantIdOption();

    internal static readonly Option<string?> ScopesOption = CreateScopesOption();

    internal static readonly Option<string?> PlayFabTitleIdOption = CreatePlayFabTitleIdOption();

    internal static readonly Option<string> OutputOption = CreateOutputOption();

    /// <remarks>
    /// Registered recursively so it parses both before and after a subcommand, but it is read only
    /// when unwrapping a PlayFab response envelope, so it is marked
    /// <see cref="OptionAudience.PlayFab"/> and Help hides it outside the <c>playfab</c> subtree
    /// rather than restricting where it can be typed.
    /// </remarks>
    internal static readonly Option<bool> DataOnlyOption =
        new Option<bool>("--data-only")
        {
            Description = "Write only the response's data field.",
            Recursive = true,
        }.WithAudience(OptionAudience.PlayFab);

    internal static readonly Option<bool> VerboseOption = new("--verbose")
    {
        Description = "Write diagnostics to stderr.",
        Recursive = true,
    };

    internal static readonly Option<bool> ConfirmOption = CreateConfirmOption();

    internal static readonly Option<bool> DisableTelemetryOption = new("--disable-telemetry")
    {
        Description = "Send no telemetry for this run.",
        Recursive = true,
    };

    /// <summary>
    /// An explicitly blank title (for example <c>--playfab-title-id "$TITLE"</c> with the variable
    /// unset) is an error rather than "no flag", so it can't fall back to a saved title. A title is
    /// letters and digits, so one from a variable or saved context can't add a request header.
    /// </summary>
    private static Option<string?> CreateClientIdOption() =>
        new Option<string?>("--client-id")
        {
            Description = "Microsoft Entra client ID to sign in with.",
            HelpName = "id",
        }.WithAudience(OptionAudience.SignIn);

    private static Option<string?> CreateTenantIdOption() =>
        new Option<string?>("--tenant-id")
        {
            Description = "Microsoft Entra tenant to sign in to.",
            HelpName = "id",
        }.WithAudience(OptionAudience.SignIn);

    private static Option<string?> CreateScopesOption() =>
        new Option<string?>("--scopes")
        {
            Description = "Microsoft Entra scopes to request.",
            HelpName = "scopes",
        }.WithAudience(OptionAudience.SignIn);

    /// <remarks>
    /// A context value (<see cref="ContextResolver"/>) whose saved value belongs to the PlayFab
    /// endpoint. It's attached only to commands that call PlayFab for a title.
    /// </remarks>
    private static Option<string?> CreatePlayFabTitleIdOption()
    {
        var option = new Option<string?>("--playfab-title-id")
        {
            Description = "PlayFab title ID.",
            HelpName = "id",
        };
        option.Validators.Add(result =>
        {
            var problem = result.Tokens.Count == 0 ? null
                : string.IsNullOrWhiteSpace(result.Tokens[0].Value) ? "must contain at least one non-whitespace character"
                : result.Tokens[0].Value.Trim().All(char.IsAsciiLetterOrDigit) ? null
                : "must contain only letters and digits";
            if (problem is not null)
            {
                result.AddError($"--playfab-title-id {problem}.");
            }
        });
        return option
            .AsContextValue(ContextEndpoint.PlayFab)
            .WithAudience(OptionAudience.PlayFabTitle);
    }

    /// <summary>The <c>--output</c> description, which Help shortens for a command without a table.</summary>
    internal const string OutputDescription =
        $"Output format: terminal (default), json, json-compact, or table. {OutputOptions.SettingVariable} changes the default.";

    /// <summary>The <c>--output</c> description for a command that has no table view.</summary>
    internal const string OutputDescriptionWithoutTable =
        $"Output format: terminal (default), json, or json-compact. {OutputOptions.SettingVariable} changes the default.";

    private static Option<string> CreateOutputOption()
    {
        var option = new Option<string>("--output", "-o")
        {
            Description = OutputDescription,
            HelpName = "format",
            Recursive = true,
        };

        option.Validators.Add(result => ValidateAllowedValue(result, [.. OutputOptions.Formats]));
        option.CompletionSources.Add([.. OutputOptions.Formats]);
        return option;
    }

    private static Option<bool> CreateConfirmOption()
    {
        // --yes/-y is the Azure/gh-standard alias for the destructive-operation
        // confirmation backstop; --confirm is retained as the primary spelling.
        // It is registered recursively so it parses anywhere. It gates PlayFab API
        // calls, so Help scopes it to the playfab subtree, and it also confirms the
        // Partner Center creates 'game create' and 'sandbox create', and
        // 'xbl config publish', when it appears before the command; those declare
        // their own local --confirm for Help.
        return new Option<bool>("--confirm", "--yes", "-y")
        {
            Description = "Confirm a destructive operation without being asked.",
            Recursive = true,
        }.WithAudience(OptionAudience.PlayFab);
    }

    private static void ValidateAllowedValue(OptionResult result, params string[] allowedValues)
    {
        if (result.Tokens.Count == 0)
        {
            return;
        }

        var value = result.Tokens[0].Value;
        if (!allowedValues.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            result.AddError($"Invalid value '{value}' for option '{result.Option.Name}'. Allowed values: {string.Join(", ", allowedValues)}.");
        }
    }

    /// <remarks>
    /// The invocation runs in four steps. It's parsed, its configuration is loaded without
    /// reporting anything, and an unknown command, Help, the version, or the agent skill is handled without
    /// preparing anything, so they never depend on configuration or sign-in, and never warn about
    /// a changed service endpoint; other syntax errors are reported when the parse result is
    /// invoked. Then the dependencies the command declares (<see cref="CommandRequirements"/>) are
    /// prepared, the warnings for the endpoints it calls (<see cref="CommandEndpoints"/>) are
    /// written, and its context values are resolved; then the command runs with them. Expected
    /// failures from preparation, context resolution, and the command itself are reported by
    /// <see cref="CommandErrorBoundary"/>.
    /// </remarks>
    public static async Task<int> Main(string[] args)
    {
        var rootCommand = BuildRootCommand();
        var parseResult = rootCommand.Parse(args, NoResponseFileConfig);

        // A shell's completion query (`xbox [suggest:N] "..."`) runs on every Tab press, so it
        // answers from the command tree alone: no welcome, telemetry, configuration, or sign-in.
        if (IsCompletionQuery(rootCommand, parseResult))
        {
            return await parseResult.InvokeAsync();
        }

        Terminal.CursorGuard.Install();

        // Captures the authentication inputs once, for preparation, context, the command, and
        // telemetry. Nothing is validated yet.
        var invocation = GetInvocation(parseResult);
        var verbose = parseResult.GetFlag(VerboseOption);
        // Read before context resolution adds values from the environment or saved context, which
        // the user didn't supply as options.
        var suppliedOptions = TelemetryInstrumentation.GetSuppliedOptions(parseResult);

        // Started before anything can fail, so every outcome, including an unknown command,
        // is counted.
        var stopwatch = Stopwatch.StartNew();
        var invocationTelemetry = TelemetryRecorder.Start();
        var telemetry = TelemetryService.Create(
            invocation.LoadedConfiguration.Configuration,
            message => WriteVerbose(verbose, () => message));
        if (CommandLineErrorWriter.TryWriteUnknownCommand(
                parseResult,
                rootCommand,
                CliIdentity.CommandName,
                Console.Error))
        {
            invocationTelemetry.SetError(TelemetryErrorTypes.Usage);
            ShowTelemetryDisclosure(telemetry);
            EmitTelemetry(telemetry, invocationTelemetry, parseResult, command: null, invocation, suppliedOptions, 1, stopwatch);
            return 1;
        }

        // Help, the version, and the agent skill never prepare anything. All four routes to help
        // count — `--help`, the `help` command, a bare group, and the bare root — which is why
        // they are identified by a marker type rather than enumerated here.
        var helpRequested =
            parseResult.Action is HelpAction or CommandHelpAction or HelpRenderingAction;
        var terminalActionRequested =
            helpRequested
            || IsVersionRequested(parseResult, args)
            || parseResult.Action is SkillOption.SkillAction;

        var focusedFirstRun = WriteWelcomeIfFirstRun(
            parseResult,
            args,
            CliState.GetDefaultDirectory(),
            Console.Error,
            Environment.UserInteractive,
            Console.IsErrorRedirected);

        ShowTelemetryDisclosure(telemetry);

        var exitCode = 1;
        UpdateNotice? updateNotice = null;
        try
        {
            if (focusedFirstRun)
            {
                exitCode = 0;
                return exitCode;
            }

            if (!terminalActionRequested)
            {
                if (await ResolveContextAsync(parseResult, args) is not { } resolved)
                {
                    invocationTelemetry.RecordErrorIfUnset(TelemetryErrorTypes.Context);
                    return exitCode;
                }

                parseResult = resolved;

                // This gate is the least authoritative diagnostic the CLI has, so it runs last
                // among the things that can reject an invocation. Parse errors win because they
                // name the actual problem: the parser reports them when the action runs, so
                // `auth status --nope --output table` would otherwise blame the format while the
                // real fault was the typo.
                if (parseResult.Errors.Count == 0
                    && string.Equals(
                        parseResult.GetValue(OutputOption),
                        "table",
                        StringComparison.OrdinalIgnoreCase)
                    && !SupportsTableOutput(parseResult.CommandResult.Command))
                {
                    // Say what is actually true: this command declares no table view. The
                    // response may well be a list — `playfab api` returns whatever the endpoint
                    // returns — so claiming otherwise would misdiagnose a valid request.
                    Terminal.ErrorWriter.WriteMessage(TableUnavailableMessage, Console.Error);
                    invocationTelemetry.SetError(TelemetryErrorTypes.Usage);
                    return exitCode;
                }

                if (parseResult.Errors.Count == 0 && OutputOptions.SettingError(parseResult) is { } settingError)
                {
                    Terminal.ErrorWriter.WriteMessage(settingError, Console.Error);
                    invocationTelemetry.SetError(TelemetryErrorTypes.Usage);
                    return exitCode;
                }
            }

            // A parse or validation error goes to stderr with a usage line, never Help on stdout,
            // which a script would read as the command's result.
            if (parseResult.Action is ParseErrorAction)
            {
                exitCode = CommandLineErrorWriter.WriteParseErrors(
                    parseResult,
                    rootCommand,
                    CliIdentity.CommandName,
                    Console.Error);
                invocationTelemetry.SetError(TelemetryErrorTypes.Usage);
                return exitCode;
            }

            // Started now, so the check runs while the command does.
            if (!terminalActionRequested)
            {
                updateNotice = UpdateNotice.Start(parseResult, invocation.LoadedConfiguration.Configuration);
            }

            exitCode = await parseResult.InvokeAsync();

            // Ctrl+C cancels the command's token on the operating system's signal thread, inside
            // System.CommandLine's handler, so a command that stops at once finishes on that
            // thread. Returning from Main there would exit the process inside the handler, which
            // on Windows delays the exit until the forced-termination timeout and loses output.
            await Task.Yield();
            if (exitCode != 0 && parseResult.Errors.Count > 0)
            {
                invocationTelemetry.SetError(TelemetryErrorTypes.Usage);
            }
            else if (exitCode == CommandErrorBoundary.CanceledExitCode)
            {
                invocationTelemetry.SetError(TelemetryErrorTypes.Cancelled);
            }

            return exitCode;
        }
        catch (Exception exception)
        {
            TelemetryRecorder.RecordError(exception);
            throw;
        }
        finally
        {
            // After Ctrl-C, System.CommandLine stops waiting for the command before cleanup it
            // started, such as canceling a pending file upload, has finished.
            await ExitCleanup.Default.WaitAsync(ExitCleanup.MaxWait);
            EmitTelemetry(
                telemetry,
                invocationTelemetry,
                parseResult,
                CommandPathResolver.ResolveTelemetryIdentity(rootCommand, parseResult.CommandResult.Command),
                invocation,
                suppliedOptions,
                exitCode,
                stopwatch);

            // After telemetry, so waiting for the check doesn't count toward the command's time.
            if (exitCode == 0 && updateNotice is not null)
            {
                await updateNotice.WriteAsync(Terminal.StepLog.Start(), UpdateNotice.MaxWait);
            }
        }
    }

    private static void ShowTelemetryDisclosure(TelemetryService telemetry) =>
        telemetry.ShowDisclosure(
            TelemetryDisclosure.GetDefaultStateDirectory(),
            Console.Error,
            Terminal.TerminalStream.Stderr.Capabilities.Color);

    private static void EmitTelemetry(
        TelemetryService telemetry,
        InvocationTelemetry invocationTelemetry,
        ParseResult parseResult,
        string? command,
        CommandInvocation invocation,
        IReadOnlyCollection<string> suppliedOptions,
        int exitCode,
        Stopwatch stopwatch)
    {
        stopwatch.Stop();
        TelemetryRecorder.Stop();
        if (!telemetry.Options.Enabled)
        {
            return;
        }

        try
        {
            var invocationEvent = new CommandInvocationEvent(
                command ?? TelemetryInstrumentation.Unknown,
                invocation.AuthenticationModeName,
                exitCode,
                invocationTelemetry.ErrorType,
                invocationTelemetry.HttpStatusCode,
                stopwatch.Elapsed,
                suppliedOptions,
                invocationTelemetry.ContextKeys,
                telemetry.IsCi);
            TelemetryEventObserver?.Invoke(invocationEvent);
            telemetry.Emit(invocationEvent);
        }
        catch (Exception exception)
        {
            WriteVerbose(
                parseResult.GetFlag(VerboseOption),
                () => $"Telemetry could not be sent ({TelemetryInstrumentation.ClassifyException(exception)}).");
        }
    }

    private static bool IsVersionRequested(ParseResult parseResult, IReadOnlyList<string> arguments) =>
        parseResult.CommandResult.Command is RootCommand
        && arguments.Any(argument => argument == "--version");

    private static bool IsCompletionQuery(RootCommand rootCommand, ParseResult parseResult) =>
        rootCommand.Directives.OfType<SuggestDirective>().Any(directive => parseResult.GetResult(directive) is not null);

    /// <summary>
    /// Returns whether <paramref name="command"/> can render its response as a table.
    /// </summary>
    /// <remarks>
    /// Read from the command's own metadata rather than a central list of command paths. The
    /// canonicalization of the PlayFab surface renamed most of the tree once already, and a
    /// path-keyed list goes silently stale when that happens — the same reasoning that moved Help
    /// grouping and safety classification into metadata.
    /// </remarks>
    internal static bool SupportsTableOutput(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return CommandMetadataRegistry.GetMetadata(command).Table is not null;
    }

    internal static bool WriteWelcomeIfFirstRun(
        ParseResult parseResult,
        IReadOnlyList<string> arguments,
        string stateDirectory,
        TextWriter writer,
        bool isInteractive,
        bool isErrorRedirected,
        bool? useColor = null)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        ArgumentNullException.ThrowIfNull(writer);

        var infoCommandHandlesWelcome =
            string.Equals(parseResult.CommandResult.Command.Name, "info", StringComparison.Ordinal);
        if (parseResult.Errors.Count > 0
            || infoCommandHandlesWelcome
            || !isInteractive
            || isErrorRedirected)
        {
            return false;
        }

        var colorEnabled =
            useColor ?? Terminal.TerminalStream.For(writer).Capabilities.Color;
        if (arguments.Count == 0)
        {
            return WelcomeExperience.WriteFocusedIfFirstRun(
                stateDirectory,
                CliIdentity.Version,
                writer,
                colorEnabled);
        }

        if (IsExplicitRootHelpInvocation(parseResult, arguments))
        {
            WelcomeExperience.WriteLogoIfFirstRun(
                stateDirectory,
                CliIdentity.Version,
                writer,
                colorEnabled);
            return false;
        }

        WelcomeExperience.WriteIfFirstRun(
            stateDirectory,
            CliIdentity.Version,
            writer,
            colorEnabled);
        return false;
    }

    private static bool IsExplicitRootHelpInvocation(
        ParseResult parseResult,
        IReadOnlyList<string> arguments) =>
        (parseResult.CommandResult.Command is RootCommand
            && arguments.Any(argument => argument is "--help" or "-h"))
        || (arguments.Count == 1 && arguments[0] == "help");

    /// <summary>
    /// Builds the root command with all global options and subcommands.
    /// </summary>
    internal static RootCommand BuildRootCommand(
        Func<Command>? sellerCommandFactory = null,
        Func<Command>? gameCommandFactory = null,
        Func<Command>? contextCommandFactory = null,
        Func<Command>? sandboxCommandFactory = null,
        Func<Command>? pcCommandFactory = null,
        Func<Command>? audienceCommandFactory = null,
        Func<Command>? packageCommandFactory = null,
        Func<Command>? playtestCommandFactory = null)
    {
        var rootCommand = new RootCommand(
            $"{CliIdentity.DisplayName}: {CliIdentity.Tagline}");
        rootCommand.Options.Add(OutputOption);
        rootCommand.Options.Add(DataOnlyOption);
        rootCommand.Options.Add(VerboseOption);
        rootCommand.Options.Add(ConfirmOption);
        rootCommand.Options.Add(TerminalPrompt.NoInputOption);
        rootCommand.Options.Add(DisableTelemetryOption);
        rootCommand.Options.Add(new SkillOption());

        var authCommand = AuthCommandFactory.Create()
            .WithMetadata(new CommandMetadata(Category: HelpCategory.Core));
        rootCommand.Subcommands.Add(authCommand);
        rootCommand.Subcommands.Add(
            (contextCommandFactory ?? ContextCommandFactory.Create).Invoke()
                .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add(InfoCommandFactory.Create());
        rootCommand.Subcommands.Add(UpgradeCommandFactory.Create());
        rootCommand.Subcommands.Add(FeedbackCommandFactory.Create());
        rootCommand.Subcommands.Add(CompletionCommandFactory.Create());
        rootCommand.Subcommands.Add(
            (gameCommandFactory ?? GameCommandFactory.Create).Invoke()
                .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add(
            (sellerCommandFactory ?? SellerCommandFactory.Create).Invoke()
                .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add(TestAccountCommandFactory.Create()
            .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add(PlayFabCommandFactory.Create()
            .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add((sandboxCommandFactory ?? SandboxCommandFactory.Create).Invoke()
            .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add((audienceCommandFactory ?? AudienceCommandFactory.Create).Invoke()
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Core,
                Stage: CommandStage.Experimental)));
        rootCommand.Subcommands.Add((packageCommandFactory ?? PackageCommandFactory.Create).Invoke()
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Core,
                Stage: CommandStage.Experimental,
                LearnMore: [PackageCommandFactory.UploadLearnMore])));
        rootCommand.Subcommands.Add((playtestCommandFactory ?? PlaytestCommandFactory.Create).Invoke()
            .WithMetadata(new CommandMetadata(Category: HelpCategory.Core)));
        rootCommand.Subcommands.Add(StoreListingCommandFactory.Create()
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Core,
                Stage: CommandStage.Experimental)));
        rootCommand.Subcommands.Add(AgeRatingCommandFactory.Create()
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Core,
                Stage: CommandStage.Experimental)));
        rootCommand.Subcommands.Add((pcCommandFactory ?? PcCommandFactory.Create).Invoke()
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Core,
                Stage: CommandStage.Experimental)));
        rootCommand.Subcommands.Add(XboxLiveCommandFactory.Create()
            .WithMetadata(new CommandMetadata(
                Category: HelpCategory.Core,
                Stage: CommandStage.Experimental)));

        OptionScope.Attach(
            rootCommand,
            [CreatePlayFabTitleIdOption, ContextProfiles.CreateOption, CreateClientIdOption, CreateTenantIdOption, CreateScopesOption]);

        CommandLineExperience.ConfigureHelp(rootCommand, CliIdentity.CommandName);
        CommandErrorBoundary.Install(rootCommand);

        return rootCommand;
    }

    /// <summary>
    /// The invocation's shared dependencies, created the first time an invocation asks, which
    /// captures its authentication inputs.
    /// </summary>
    internal static CommandInvocation GetInvocation(ParseResult parseResult) =>
        Invocations.GetValue(
            parseResult,
            static result => new Lazy<CommandInvocation>(
                () => new CommandInvocation(result, LayerConfiguration(result)))).Value;

    /// <summary>
    /// Prepares what <paramref name="parseResult"/>'s command declares it needs
    /// (<see cref="CommandRequirements"/>), and writes the warnings for the endpoints it declares
    /// it calls (<see cref="CommandEndpoints"/>). A command that takes its PlayFab path at run time,
    /// such as <c>playfab api</c>, warns only about the endpoint that path goes to. It also turns
    /// every prompt off when the invocation passed <c>--no-input</c>, so no command can forget to.
    /// Running it again does nothing more.
    /// </summary>
    internal static void Prepare(ParseResult parseResult)
    {
        TerminalPrompt.ResolveNoInput(parseResult);
        var endpoints = CommandEndpoints.For(parseResult);
        if (ContextResolver.GetApiPath(parseResult) is { } apiPath)
        {
            endpoints &= PlayFabApiClient.IsStudioPath(apiPath) ? ServiceEndpoints.PlayFabStudio : ServiceEndpoints.PlayFab;
        }

        GetInvocation(parseResult).Prepare(CommandRequirements.For(parseResult), endpoints);
    }

    /// <summary>
    /// The invocation's loaded configuration, for a test of its layering:
    ///   1. The built-in settings (<see cref="BuiltInSettings"/>), embedded in the executable
    ///   2. Environment variables prefixed with XBOX_, with <c>__</c> separating sections
    ///   3. CLI option overrides (highest priority)
    /// No settings file is read. Commands use <see cref="GetConfiguration"/>.
    /// </summary>
    internal static IConfiguration LoadConfiguration(ParseResult parseResult) =>
        GetInvocation(parseResult).LoadedConfiguration.Configuration;

    /// <summary>The invocation's prepared configuration snapshot.</summary>
    internal static IConfiguration GetConfiguration(ParseResult parseResult) =>
        GetInvocation(parseResult).Configuration;

    /// <summary>
    /// The invocation's prepared sign-in service for the selected mode. Context resolution,
    /// command actions, and API clients share it.
    /// </summary>
    internal static AuthenticationService GetAuthentication(ParseResult parseResult) =>
        GetInvocation(parseResult).Authentication;

    /// <summary>Makes <paramref name="authentication"/> the invocation's prepared sign-in service.</summary>
    internal static void SetAuthentication(ParseResult parseResult, AuthenticationService authentication) =>
        GetInvocation(parseResult).UseAuthentication(authentication);

    /// <summary>
    /// Gives <paramref name="resolved"/>, the invocation with context values filled in, the
    /// dependencies <paramref name="original"/> prepared: its captured authentication inputs, its
    /// loaded configuration and the endpoint warnings already written, so none is written twice,
    /// and its sign-in service, so the command acts as the account that read its saved values. The
    /// resolved title is added the way <see cref="LayerConfiguration"/> adds the flag.
    /// </summary>
    internal static void ShareConfiguration(ParseResult original, ParseResult resolved)
    {
        var invocation = GetInvocation(original).ForResolved(resolved);
        Invocations.AddOrUpdate(resolved, new Lazy<CommandInvocation>(invocation));
    }

    /// <summary>
    /// Prepares the invocation and fills in the context values it takes but wasn't given
    /// (<see cref="ContextResolver"/>), or reports why it can't through
    /// <see cref="CommandErrorBoundary"/> and returns <c>null</c>.
    /// </summary>
    internal static async Task<ParseResult?> ResolveContextAsync(ParseResult parseResult, IReadOnlyList<string> args)
    {
        try
        {
            return await ContextResolver.ResolveAsync(parseResult, args);
        }
        catch (Exception exception) when (CommandErrorBoundary.IsExpected(exception))
        {
            CommandErrorBoundary.Report(parseResult, exception);
            return null;
        }
    }

    /// <summary>
    /// Layers the invocation's configuration. Authentication, API clients, and the endpoint
    /// warnings all read this one snapshot, so nothing is reloaded between warning about an
    /// endpoint and sending it an access token.
    /// </summary>
    private static IConfigurationRoot LayerConfiguration(ParseResult parseResult)
    {
        var builder = new ConfigurationBuilder()
            .AddJsonStream(BuiltInSettings.Open());
        // Context variables become keys here too, such as SELLER_ID from XBOX_SELLER_ID. That's
        // harmless as long as no setting is named like a context key.
        builder.AddEnvironmentVariables("XBOX_");

        // Apply CLI overrides last so they win over everything else
        var overrides = new Dictionary<string, string?>();

        var clientId = GetTokenValue(parseResult, ClientIdOption);
        if (clientId != null)
        {
            overrides["AzureAd:ClientId"] = clientId;
        }

        var tenantId = GetTokenValue(parseResult, TenantIdOption);
        if (tenantId != null)
        {
            overrides["AzureAd:TenantId"] = tenantId;
        }

        var scopes = GetTokenValue(parseResult, ScopesOption);
        if (scopes != null)
        {
            overrides["AzureAd:Scopes"] = scopes;
        }

        // Set even without the flag, so the built-in settings and XBOX_PLAYFAB__TITLEID can't set
        // the title. ContextResolver fills the flag in from XBOX_PLAYFAB_TITLE_ID or saved context.
        overrides["PlayFab:TitleId"] = GetTokenValue(parseResult, PlayFabTitleIdOption)?.Trim();

        if (XboxPartnerCommandSupport.GetBaseUrlOptionValue(parseResult) is { } baseUrl)
        {
            overrides[EndpointOverrideWarning.XboxPartnerConfigurationKey] = baseUrl;
        }

        if (parseResult.GetFlag(DisableTelemetryOption))
        {
            overrides["Telemetry:Enabled"] = bool.FalseString;
        }

        if (overrides.Count > 0)
        {
            builder.AddInMemoryCollection(overrides);
        }

        return builder.Build();
    }

    /// <summary>
    /// The value typed for <paramref name="option"/>, read from its token rather than converted.
    /// Converting a value the parser rejected throws, even when Help clears the error, as in
    /// <c>--tenant-id a --tenant-id b --help</c>. A rejected option's value is never used, because
    /// the invocation then reports the error or shows Help.
    /// </summary>
    private static string? GetTokenValue(ParseResult parseResult, Option<string?> option) =>
        parseResult.GetSharedResult(option)?.Tokens.FirstOrDefault()?.Value;


    /// <summary>
    /// What the CLI prints when <c>--output table</c> is asked of a command with no declared view.
    /// </summary>
    /// <remarks>
    /// A constant because the command reference quotes it verbatim, and it has already drifted
    /// once: the docs kept telling users to "re-run with <c>--output json</c> (the default)" after
    /// the runtime stopped saying that. A test asserts the reference still contains this text.
    /// <para>
    /// The remedy names no specific format on purpose: omitting the option gives every command its
    /// terminal view, and <c>--help</c> lists what each command accepts.
    /// </para>
    /// </remarks>
    internal const string TableUnavailableMessage =
        "Output format 'table' is not available for this command, because it does not " +
        "declare a table view. Omit --output to get this command's default output.";

    /// <summary>
    /// Test seam: when set, supplies the API client instead of constructing a real one.
    /// </summary>
    /// <remarks>
    /// <see cref="PlayFabCommandHelper.CreateClient"/> reads it, for the curated PlayFab commands and
    /// for <see cref="InvokeApiAsync"/>, which runs <c>playfab api</c> and most MPS commands. Tests use
    /// it to run those commands end to end over a fake transport, which is how they show that a
    /// command declaring a table view renders one rather than JSON.
    /// <para>
    /// Kept as a nullable static rather than plumbed through the signature so the production path
    /// is byte-for-byte unchanged when it is null. Tests must reset it.
    /// </para>
    /// </remarks>
    internal static Func<IConfiguration, PlayFabApiClient>? ApiClientFactory;

    internal static Func<Stream>? StandardInputFactory;

    /// <summary>
    /// The prompt the destructive-operation gate asks with. A test seam: a test sets one that acts
    /// as a terminal, and must reset it.
    /// </summary>
    internal static TerminalPrompt Prompt = TerminalPrompt.Default;

    /// <summary>
    /// Test seam for commands that call the XboxPartner gateway directly.
    /// </summary>
    internal static Func<IConfiguration, XboxPartnerClient>? XboxPartnerClientFactory;
    internal static Func<HttpClient>? AchievementImageDownloadClientFactory;
    internal static Func<HttpClient>? AchievementImageUploadClientFactory;

    /// <summary>
    /// Test seam that sees the event <see cref="Main"/> builds whenever telemetry is enabled, even
    /// without a destination to send it to. Tests must reset it.
    /// </summary>
    internal static Action<CommandInvocationEvent>? TelemetryEventObserver;

    /// <summary>
    /// Resolves the JSON request body from inline (<paramref name="body"/>), file, or stdin
    /// (<paramref name="bodyFile"/>) sources, sends an authenticated POST request to
    /// <paramref name="apiPath"/>, and writes the formatted response to stdout.
    /// On error, the formatted error is written to stderr.
    /// </summary>
    /// <remarks>
    /// <c>fields</c> are request fields set by named options. They're added to the body's
    /// top-level object; a body that already sets one of them is refused. <c>resolveFields</c>,
    /// when given, gets the client and the merged body, and returns the fields to send, such as a
    /// build's ID for its name; it throws <see cref="RequestFieldException"/> when it can't.
    /// </remarks>
    /// <returns>0 on success; 1 on failure.</returns>
    internal static async Task<int> InvokeApiAsync(
        ParseResult parseResult,
        string apiPath,
        string? body,
        string? bodyFile,
        CancellationToken cancellationToken,
        IReadOnlyList<RequestField>? fields = null,
        Func<PlayFabApiClient, string, IReadOnlyList<RequestField>, CancellationToken, Task<IReadOnlyList<RequestField>>>? resolveFields = null)
    {
        var verbose = parseResult.GetValue(VerboseOption);
        PlayFabApiClient? client = null;

        try
        {
            var config = GetConfiguration(parseResult);

            if (body != null && bodyFile != null)
            {
                Terminal.ErrorWriter.WriteMessage("--body and --body-file cannot both be specified.", Console.Error);
                return 1;
            }

            if (bodyFile == "-" && DestructiveOperations.IsDestructive(apiPath)
                && !parseResult.GetValue(ConfirmOption))
            {
                return RefuseUnconfirmedStdinBody(apiPath);
            }

            var maxRequestBodyBytes = GetMaxRequestBodyBytes(config);

            string? jsonBody = body;
            if (jsonBody != null)
            {
                EnsureRequestBodyWithinLimit("--body", Encoding.UTF8.GetByteCount(jsonBody), maxRequestBodyBytes);
            }

            if (bodyFile != null)
            {
                if (bodyFile != "-" && !File.Exists(bodyFile))
                {
                    Terminal.ErrorWriter.WriteMessage($"File not found: {bodyFile}", Console.Error);
                    return 1;
                }

                jsonBody = await ReadBodyFileWithLimitAsync(bodyFile, maxRequestBodyBytes, cancellationToken);
            }

            if (fields is { Count: > 0 })
            {
                var bodyOption = bodyFile != null ? "--body-file" : "--body";
                var merged = MergeFieldsIntoBody(jsonBody, fields, bodyOption);
                if (merged.Error is not null)
                {
                    Terminal.ErrorWriter.WriteMessage(merged.Error, Console.Error);
                    return 1;
                }

                if (resolveFields is not null)
                {
                    client = PlayFabCommandHelper.CreateClient(parseResult);
                    try
                    {
                        fields = await resolveFields(client, merged.Body!, fields, cancellationToken);
                    }
                    catch (PlayFabApiException ex) when (ex.InnerException is OperationCanceledException
                        && ex.HttpStatusCode is null or (>= 200 and < 300)
                        && cancellationToken.IsCancellationRequested)
                    {
                        // The lookups only read, so Ctrl+C here reaches CommandErrorBoundary as a quiet 130,
                        // unless the service had already refused the lookup.
                        throw new OperationCanceledException(cancellationToken);
                    }
                    merged = MergeFieldsIntoBody(jsonBody, fields, bodyOption);
                }

                jsonBody = merged.Body!;
                EnsureRequestBodyWithinLimit("The request body with named options", Encoding.UTF8.GetByteCount(jsonBody), maxRequestBodyBytes);
            }

            WriteVerbose(verbose, () => $"POST {apiPath}");

            // Destructive operations, those DestructiveOperations names and a policy overwrite in
            // the body, require explicit confirmation. The CLI resolves confirmation here (via
            // --confirm or an interactive prompt); the PlayFabApiClient re-checks and enforces it
            // as a fail-closed backstop, so the gate can't be bypassed by any caller that skips
            // this method.
            var confirmedDestructive = false;
            if (DestructiveOperations.IsDestructive(apiPath, jsonBody))
            {
                // ContextResolver refuses a context-filled target before the body is read, so a
                // policy overwrite that only the body asks for is refused here instead.
                if (DestructiveOperations.OverwritesPolicy(apiPath, jsonBody)
                    && ContextResolver.RefuseImplicitTitle(parseResult, apiPath, "OverwritePolicy in the body"))
                {
                    return 1;
                }

                // Stdin held the body, so it can't also hold the answer to a prompt.
                if (bodyFile == "-" && !parseResult.GetValue(ConfirmOption))
                {
                    return RefuseUnconfirmedStdinBody(apiPath);
                }

                confirmedDestructive = await ConfirmDestructiveOperationAsync(
                    parseResult,
                    apiPath,
                    (fields ?? []).SelectMany(ConfirmationRows),
                    cancellationToken,
                    DestructiveOperations.OverwritesPolicy(apiPath, jsonBody) ? "Replace the API policy" : null);
                if (!confirmedDestructive)
                {
                    return 1;
                }
            }

            client ??= PlayFabCommandHelper.CreateClient(parseResult);
            var response = await client.CallApiAsync(apiPath, jsonBody, cancellationToken, confirmedDestructive);
            WriteVerbose(verbose, () => "Request succeeded.");
            PlayFabCommandHelper.WriteResponse(response, OutputOptions.From(parseResult), Console.Out, Console.Error);
            return 0;
        }
        catch (PlayFabApiException ex)
        {
            Terminal.ErrorWriter.Write(ex, Console.Error);
            return 1;
        }
        catch (RequestFieldException ex)
        {
            Terminal.ErrorWriter.WriteRows(ex.Rows, Console.Error);
            return 1;
        }
        catch (Exception ex) when (CommandErrorBoundary.IsExpected(ex)
            || ex is ArgumentException { ParamName: "apiPath" } or DecoderFallbackException)
        {
            // Besides the failures the error boundary expects, the client refuses a path from the
            // command line that could send the token elsewhere, and a body read from stdin must be UTF-8.
            Terminal.ErrorWriter.WriteMessage($"Request failed: {TerminalText.Message(ex.Message)}", Console.Error);
            return 1;
        }
        finally
        {
            client?.Dispose();
        }
    }

    private static int RefuseUnconfirmedStdinBody(string apiPath)
    {
        Terminal.ErrorWriter.WriteMessage(
            $"'{apiPath}' is destructive and requires --confirm when --body-file - reads stdin.",
            Console.Error);
        TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
        return 1;
    }

    /// <summary>A request field set by a named option, such as <c>--build</c> setting <c>BuildId</c>.</summary>
    /// <param name="Option">The option's name, for errors.</param>
    /// <param name="Field">The top-level JSON field it sets.</param>
    /// <param name="Value">The value given.</param>
    /// <param name="Name">The name a lookup found <paramref name="Value"/> by, such as a build's name.</param>
    internal sealed record RequestField(string Option, string Field, string Value, string? Name = null);

    /// <summary>
    /// The rows a destructive command's question shows for <paramref name="field"/>: its name, when
    /// it was looked up, as in <c>Build</c> before <c>Build ID</c>, and its value.
    /// </summary>
    private static IEnumerable<(string Label, string? Value)> ConfirmationRows(RequestField field)
    {
        var label = FieldLabel(field.Field);
        if (field.Name is not null && label.EndsWith(" ID", StringComparison.Ordinal))
        {
            yield return (label[..^" ID".Length], field.Name);
        }

        yield return (label, field.Value);
    }

    /// <summary>
    /// A request field's name as a label in sentence case, such as <c>Image name</c> for
    /// <c>ImageName</c>, with <c>Id</c> and <c>Vm</c> written <c>ID</c> and <c>VM</c>.
    /// </summary>
    internal static string FieldLabel(string field)
    {
        var words = System.Text.RegularExpressions.Regex.Split(field, "(?<=[a-z0-9])(?=[A-Z])")
            .Select((word, index) => word switch
            {
                "Id" or "Vm" => word.ToUpperInvariant(),
                _ when index > 0 => word.ToLowerInvariant(),
                _ => word,
            });
        return string.Join(' ', words);
    }

    /// <summary>
    /// Adds <paramref name="fields"/> to the top-level object of <paramref name="jsonBody"/>, or to
    /// <c>{}</c> when no body option was given. Refuses an empty body, and a body that isn't a JSON object or already sets one of
    /// the fields, naming the field and option but never repeating the body.
    /// </summary>
    internal static (string? Body, string? Error) MergeFieldsIntoBody(
        string? jsonBody, IReadOnlyList<RequestField> fields, string bodyOption)
    {
        JsonObject target;
        if (jsonBody is null)
        {
            target = [];
        }
        else
        {
            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(jsonBody);

                // A JsonObject reads its properties on first use, which throws for a repeated key.
                _ = (parsed as JsonObject)?.Count;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                return (null, $"The {bodyOption} request body isn't valid JSON or repeats a field.");
            }

            if (parsed is not JsonObject obj)
            {
                return (null, $"The {bodyOption} request body must be a JSON object to combine with {fields[0].Option}.");
            }

            target = obj;
        }

        foreach (var field in fields)
        {
            // PlayFab reads field names without regard to case, so "buildId" sets BuildId too.
            if (target.Any(p => string.Equals(p.Key, field.Field, StringComparison.OrdinalIgnoreCase)))
            {
                return (null, $"{field.Option} sets {field.Field}, which the {bodyOption} request body also sets. Set it in one place.");
            }

            target[field.Field] = field.Value;
        }

        return (target.ToJsonString(), null);
    }

    internal static long GetMaxRequestBodyBytes(IConfiguration configuration)
    {
        var configuredMax = configuration.GetValue<long?>("PlayFab:MaxRequestBodyBytes");
        var maxRequestBodyBytes = configuredMax ?? DefaultMaxRequestBodyBytes;
        if (maxRequestBodyBytes <= 0)
        {
            throw new InvalidOperationException(
                "Configuration key 'PlayFab:MaxRequestBodyBytes' must be a positive number of bytes.");
        }

        return maxRequestBodyBytes;
    }

    internal static async Task<string> ReadBodyFileWithLimitAsync(
        string bodyFile,
        long maxRequestBodyBytes,
        CancellationToken cancellationToken)
    {
        if (bodyFile == "-")
        {
            if (StandardInputFactory is null && OperatingSystem.IsWindows() && !Console.IsInputRedirected)
            {
                return await ReadConsoleInputWithLimitAsync(
                    Console.OpenStandardInput, maxRequestBodyBytes, cancellationToken);
            }

            using var input = StandardInputFactory is null ? Console.OpenStandardInput() : StandardInputFactory();
            return await ReadStandardInputWithLimitAsync(input, maxRequestBodyBytes, cancellationToken);
        }

        var bodyFileSize = new FileInfo(bodyFile).Length;
        EnsureRequestBodyWithinLimit("--body-file", bodyFileSize, maxRequestBodyBytes);
        return await File.ReadAllTextAsync(bodyFile, cancellationToken);
    }

    internal static async Task<string> ReadConsoleInputWithLimitAsync(
        Func<Stream> openInput,
        long maxRequestBodyBytes,
        CancellationToken cancellationToken)
    {
        var originalInputEncoding = Console.InputEncoding;
        try
        {
            // Select UTF-8 before opening the console stream to avoid lossy OEM conversion.
            Console.InputEncoding = new UTF8Encoding(false);
            using var input = openInput();
            return await ReadStandardInputWithLimitAsync(input, maxRequestBodyBytes, cancellationToken);
        }
        finally
        {
            Console.InputEncoding = originalInputEncoding;
        }
    }

    internal static async Task<string> ReadStandardInputWithLimitAsync(
        Stream input,
        long maxRequestBodyBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = maxRequestBodyBytes - buffer.Length;
            var readSize = remaining >= chunk.Length ? chunk.Length : (int)remaining + 1;
            // Console streams may ignore cancellation while waiting for input.
            var bytesRead = await input.ReadAsync(chunk.AsMemory(0, readSize), cancellationToken)
                .AsTask().WaitAsync(cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            EnsureRequestBodyWithinLimit("--body-file -", buffer.Length + bytesRead, maxRequestBodyBytes);
            await buffer.WriteAsync(chunk.AsMemory(0, bytesRead), cancellationToken);
        }

        // PowerShell writes a UTF-8 byte order mark ahead of piped text when $OutputEncoding is
        // [Text.Encoding]::UTF8. Drop it, as reading a body file does, rather than send it.
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            bytes = bytes[Encoding.UTF8.Preamble.Length..];
        }

        return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
    }

    internal static void EnsureRequestBodyWithinLimit(string source, long bodySizeBytes, long maxRequestBodyBytes)
    {
        if (bodySizeBytes > maxRequestBodyBytes)
        {
            throw new InvalidOperationException(
                $"{source} exceeds the configured maximum size of {maxRequestBodyBytes} bytes ({bodySizeBytes} bytes). " +
                "Increase 'PlayFab:MaxRequestBodyBytes' to allow larger request bodies.");
        }
    }

    /// <summary>
    /// Writes a diagnostic message to stderr when <paramref name="verbose"/> is enabled
    /// (via the global <c>--verbose</c> flag). Diagnostics always go to stderr so that
    /// machine-readable stdout stays clean for piping. No-op when verbose is disabled.
    /// </summary>
    /// <remarks>
    /// The message is supplied as a factory so diagnostic strings are only built when verbose is enabled.
    /// </remarks>
    internal static void WriteVerbose(bool verbose, Func<string> messageFactory)
    {
        if (verbose)
        {
            Console.Error.WriteLine($"[verbose] {messageFactory()}");
        }
    }

    /// <summary>
    /// Shows what a destructive, irreversible operation will change, and confirms it.
    /// </summary>
    /// <remarks>
    /// With <c>--confirm</c>, the rows are written and the operation goes ahead. Otherwise, at an
    /// interactive terminal (<see cref="TerminalPrompt.IsInteractive"/>), the user is prompted to
    /// type <c>yes</c> to proceed; <c>y</c> isn't enough. Otherwise, such as when driven by an AI
    /// agent or script, or with <c>--no-input</c>, the operation is refused so it cannot run
    /// without the user deliberately re-running the command with <c>--confirm</c>.
    /// </remarks>
    /// <param name="parseResult">The command's parse result, which gives <c>--confirm</c> and the title the request goes to, if it isn't a studio operation.</param>
    /// <param name="apiPath">The operation.</param>
    /// <param name="target">What the request acts on, as the command line named it, a row each.</param>
    /// <param name="cancellationToken">Cancels the prompt.</param>
    /// <param name="subject">
    /// What the command changes, in its own words, such as <c>Delete 2 keys</c>, for a command whose
    /// operation's name doesn't say what it does; the operation's name otherwise.
    /// </param>
    /// <returns><c>true</c> when the operation is confirmed and may proceed; otherwise <c>false</c>.</returns>
    internal static Task<bool> ConfirmDestructiveOperationAsync(
        ParseResult parseResult,
        string apiPath,
        IEnumerable<(string Label, string? Value)> target,
        CancellationToken cancellationToken,
        string? subject = null) =>
        ConfirmDestructiveOperationAsync(
            Prompt,
            parseResult.GetValue(ConfirmOption),
            apiPath,
            // A studio operation isn't scoped to the title, whatever --playfab-title-id says.
            PlayFabApiClient.IsStudioPath(apiPath) ? null : GetConfiguration(parseResult)["PlayFab:TitleId"],
            [.. target],
            cancellationToken,
            subject);

    /// <summary>
    /// Shows the title and each part of <paramref name="target"/> as settled rows, then the
    /// operation and that it can't be undone, and asks for <c>yes</c> about
    /// <paramref name="subject"/> on the title, as in <c>? Confirm  DeleteBuild on ABC123?  [yes/N]</c>,
    /// unless <paramref name="confirmed"/>.
    /// </summary>
    internal static async Task<bool> ConfirmDestructiveOperationAsync(
        TerminalPrompt prompt,
        bool confirmed,
        string apiPath,
        string? titleId,
        IReadOnlyList<(string Label, string? Value)> target,
        CancellationToken cancellationToken,
        string? subject = null)
    {
        var log = Terminal.StepLog.Start();
        IEnumerable<(string Label, string? Value)> rows = [("Title", titleId), .. target];
        foreach (var (label, value) in rows.Where(row => !string.IsNullOrWhiteSpace(row.Value)))
        {
            log.Write(Terminal.StatusRow.Done(label, value));
        }

        log.Write(Terminal.StatusRow.Warning("Destructive", apiPath, "Can't be undone"));
        subject ??= DestructiveOperations.GetOperationName(apiPath);
        var question = string.IsNullOrWhiteSpace(titleId) ? $"{subject}?" : $"{subject} on {titleId}?";
        return await log.ConfirmAsync(confirmed, prompt, question, cancellationToken, "Nothing was changed.", typed: true)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Renders a PlayFab response as a table using the command's declared view.
    /// </summary>
    /// <remarks>
    /// The view describes the shape inside the response envelope's <c>data</c> object, so each
    /// command's columns do not have to repeat the envelope. <c>--data-only</c> is ignored here:
    /// a table has no envelope to strip, so the flag has nothing to do.
    /// </remarks>
    internal static string FormatTableOutput(string response, TableView view)
    {
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        var payload = root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("data", out var data)
                ? data
                : root;

        return TableFormatter.Format(payload, view);
    }

    /// <summary>
    /// Says that a table shows one page of several, and how to get the next, when the response
    /// carries a next-page token; otherwise <c>null</c>.
    /// </summary>
    /// <remarks>
    /// A table has no place for the token, so without this a partial list reads as complete.
    /// JSON output carries the token itself and gets no notice. The token is written as a JSON
    /// string with every character outside printable ASCII escaped, so it pastes into a request
    /// body as is and a hostile value can't drive the terminal.
    /// </remarks>
    internal static string? FormatNextPageNotice(string response, CommandPaging? paging, string shape = "table")
    {
        if (paging is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        var payload = root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("data", out var data)
                ? data
                : root;

        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(paging.Token, out var token)
            || token.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(token.GetString()))
        {
            return null;
        }

        if (paging.TokenOption is { } tokenOption)
        {
            var value = token.GetString()!;
            var next = value.All(character => character is >= ' ' and <= '~')
                ? $"run the command again with the same options and {tokenOption} {ShellQuoting.Quote(value)}."
                : $"run the command again with the same options and {tokenOption} set to the response's " +
                  $"{paging.Token}, which --output json shows.";
            var pageSize = paging.PageSizeOption is { } pageSizeOption
                ? $" {pageSizeOption} sets how many results a page holds."
                : string.Empty;
            return $"More results exist; this {shape} shows one page. To get the next page, {next}{pageSize}";
        }

        return $"More results exist; this {shape} shows one page. To get the next page, add " +
            $"\"{paging.Token}\": {QuoteJsonAscii(token.GetString()!)} to the request body, keeping " +
            $"its other fields. Set \"{paging.PageSize}\" there to change how many results a page holds.";
    }

    private static string QuoteJsonAscii(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case < ' ' or > '~':
                    builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)character:x4}");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    /// <summary>
    /// Formats the API response string based on the selected output mode and format.
    /// </summary>
    /// <param name="response">The raw JSON response string from the PlayFab API.</param>
    /// <param name="compact">When true, produces single-line JSON output.</param>
    /// <param name="dataOnly">When true, extracts and returns only the <c>data</c> field of the response.</param>
    internal static string FormatOutput(string response, bool compact, bool dataOnly)
    {
        if (dataOnly)
        {
            try
            {
                using var doc = JsonDocument.Parse(response);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("data", out var dataElement))
                {
                    return PlayFabApiClient.FormatJson(dataElement.GetRawText(), compact);
                }
            }
            catch (JsonException)
            {
                // Not valid JSON — fall through to format the full response
            }
            catch (ArgumentException)
            {
                // Not transcodable to UTF-8 (e.g. an unpaired UTF-16 surrogate) — fall
                // through to format the full response
            }
        }

        return PlayFabApiClient.FormatJson(response, compact);
    }
}
