// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Safety;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.Services;

/// <summary>The service whose endpoint a saved context value belongs to.</summary>
internal enum ContextEndpoint
{
    XboxPartner,
    PlayFab,
}

/// <summary>
/// Fills in context values: the options marked with <see cref="AsContextValue"/>, such as the
/// seller and PlayFab title, that a command can take without its flag. Between parsing and running
/// a command, each marked option it takes but wasn't given gets the option's variable
/// (<c>XBOX_</c> and the option's name, so <c>--seller-id</c> is <c>XBOX_SELLER_ID</c>), else the
/// value <c>context set</c> saved under the option's name in the selected profile, for the
/// signed-in account and the host of the endpoint the value belongs to. The value is parsed as if
/// it had been typed, so the option's own parsing and validation apply, and its source is kept.
/// </summary>
/// <remarks>
/// Saved context is shared by every session of the OS user, and variables never appear on the
/// command line. So a command that changes something names each value it didn't get from its
/// command line, and where it came from, on stderr, even with <c>--confirm</c>; with
/// <c>--verbose</c>, every command does. A destructive operation that acts on such a value, such
/// as <c>/Admin/DeleteTitle</c> on the title, is refused. A command that uses saved values gets a
/// token only for the account they were saved for, should another sign in while it runs. Only
/// marked options resolve, so a variable can't fill in <c>--confirm</c> or a request body.
/// </remarks>
internal static class ContextResolver
{
    private sealed record ContextOption(ContextEndpoint Endpoint, Func<ParseResult, bool>? Applies, bool AnnouncedByCommand = false);

    /// <summary>The endpoint and optional invocation condition of each marked option.</summary>
    private static readonly ConditionalWeakTable<Option, ContextOption> MarkedOptions = new();

    /// <summary>Values filled in by <see cref="ResolveAsync"/>, attached to the resolved <see cref="ParseResult"/>.</summary>
    private static readonly ConditionalWeakTable<ParseResult, IReadOnlyDictionary<Option, ContextValue>> ResolvedValues = new();

    /// <summary>Origins whose <c>Context</c> row was deferred to the command's own step row.</summary>
    private static readonly ConditionalWeakTable<ParseResult, IReadOnlyDictionary<Option, string>> DeferredOrigins = new();

    /// <summary>
    /// Options whose inline value is a request body or part of one, which a suggested command
    /// doesn't repeat.
    /// </summary>
    private static readonly string[] InlineBodyOptions = ["--body", "--statements", "--operations"];


    /// <summary>Reads the signed-in account. A test seam; <see cref="ReadCachedIdentityAsync"/> by default.</summary>
    internal static Func<ParseResult, Task<SignedInIdentity?>> ReadIdentityAsync { get; set; } =
        ReadCachedIdentityAsync;

    /// <summary>
    /// Reads the signed-in account from the token cache, with the invocation's authentication
    /// service (<see cref="Program.GetAuthentication"/>), which the command then uses too.
    /// </summary>
    internal static Task<SignedInIdentity?> ReadCachedIdentityAsync(ParseResult parseResult) =>
        // Runs before the command is invoked, so there is no Ctrl-C token yet; it reads only the local cache.
        SignedInIdentity.FromCacheAsync(Program.GetAuthentication(parseResult), CancellationToken.None);

    /// <summary>
    /// Marks <paramref name="option"/> as a context value, and returns it for chaining. When a
    /// command that takes it runs without it, <see cref="ResolveAsync"/>, which <c>Program.Main</c>
    /// calls right after parsing, fills it in as if typed: from <c>XBOX_</c> and the option's name,
    /// else the value <c>context set</c> saved under the option's name for the host of
    /// <paramref name="endpoint"/>. So the command only reads the option.
    /// An optional <paramref name="applies"/> condition suppresses lookup for alternative selectors.
    /// Set <paramref name="announcedByCommand"/> when the command's own step row announces the
    /// resolved value and its origin (via <see cref="GetContextSource(ParseResult, Option)"/>) before making any change.
    /// </summary>
    internal static TOption AsContextValue<TOption>(
        this TOption option,
        ContextEndpoint endpoint,
        Func<ParseResult, bool>? applies = null,
        bool announcedByCommand = false)
        where TOption : Option
    {
        MarkedOptions.AddOrUpdate(option, new ContextOption(endpoint, applies, announcedByCommand));
        return option;
    }

    /// <summary>
    /// Short label for where <see cref="ResolveAsync"/> filled <paramref name="option"/> in from
    /// (<c>saved</c>, <c>profile &lt;name&gt;</c>, or the environment variable name), or <c>null</c>
    /// when the option came from the command line.
    /// </summary>
    internal static string? GetContextSource(ParseResult parseResult, Option option) =>
        ResolvedValues.TryGetValue(parseResult, out var map) && map.TryGetValue(option, out var value)
            ? value.ShortOrigin
            : null;

    /// <summary>
    /// Full origin text (such as <c>saved context</c> or <c>XBOX_TITLE_ID</c>) when
    /// <see cref="ResolveAsync"/> deferred writing a <c>Context</c> row for <paramref name="option"/>
    /// to the command, so the command can still announce it if it fails before writing that row.
    /// </summary>
    internal static string? GetDeferredOrigin(ParseResult parseResult, Option option) =>
        DeferredOrigins.TryGetValue(parseResult, out var map) && map.TryGetValue(option, out var origin)
            ? origin
            : null;

    /// <summary>The endpoint a marked option's saved value belongs to, or <c>null</c> when it isn't marked.</summary>
    internal static ContextEndpoint? GetEndpoint(Option option) =>
        MarkedOptions.TryGetValue(option, out var context) ? context.Endpoint : null;

    /// <summary>The name a value is saved under: the option's name, such as <c>seller-id</c>.</summary>
    internal static string GetKey(Option option) => option.Name.TrimStart('-');

    /// <summary>The option's variable: <c>--seller-id</c> is <c>XBOX_SELLER_ID</c>.</summary>
    internal static string GetVariable(Option option) =>
        "XBOX_" + GetKey(option).Replace('-', '_').ToUpperInvariant();

    /// <summary>The option's description, plus where a marked option's value comes from, for Help.</summary>
    internal static string Describe(Option option) =>
        GetEndpoint(option) is null
            ? option.Description ?? string.Empty
            : $"{option.Description} Default: {GetVariable(option)}, then saved context.";

    /// <summary>Every marked option under <paramref name="command"/>, with the command it's on.</summary>
    internal static IEnumerable<(Command Command, Option Option)> FindAll(Command command) =>
        command.Options
            .Where(option => GetEndpoint(option) is not null)
            .Select(option => (command, option))
            .Concat(command.Subcommands.SelectMany(FindAll));

    /// <summary>
    /// What a command says when it needs <paramref name="option"/> and nothing supplied it: how to
    /// supply it, or, signed out, to sign in, since saved values and <c>context set</c> need an
    /// account. A service principal has no saved context, so it's told only the flag and variable.
    /// </summary>
    internal static async Task<string> GetMissingMessageAsync(ParseResult parseResult, Option option)
    {
        var key = GetKey(option);
        if (Program.GetInvocation(parseResult).IsAutomationSelected)
        {
            return $"No {key} is set. Pass {option.Name} or set {GetVariable(option)}.";
        }

        if (await ReadIdentityAsync(parseResult) is null)
        {
            return AuthenticationService.NotSignedInMessage;
        }

        var profile = ContextProfiles.From(parseResult);
        return $"No {key} is set{(profile == ContextProfiles.Default ? "" : $" in profile {profile}")}. "
            + $"Pass {option.Name}, set {GetVariable(option)}, or run "
            + $"'{ContextProfiles.ContextCommand(profile, $"set {key} <value>")}'.";
    }

    /// <summary>
    /// Why saved context can't be used: a service principal has no saved context, so each value
    /// comes from its flag or variable.
    /// </summary>
    internal static string GetAutomationMessage(ParseResult parseResult, string subject) =>
        $"{subject} doesn't apply when {AutomationAuthenticationSettings.ModeVariable} is "
        + $"'{Program.GetInvocation(parseResult).AuthenticationModeName}': a service principal has no saved "
        + "context. Pass each value with its flag or XBOX_ variable, such as --playfab-title-id or "
        + "XBOX_PLAYFAB_TITLE_ID.";

    /// <summary>The PlayFab endpoint saved PlayFab values belong to.</summary>
    internal static string GetPlayFabEndpoint(IConfiguration configuration) =>
        EndpointOverrideWarning.GetEffectiveBaseUrlTemplate(
            configuration[EndpointOverrideWarning.ConfigurationKey]);

    /// <summary>
    /// Why <paramref name="value"/> isn't valid for <paramref name="option"/>, as its own parsing
    /// and validation say when it's given to <paramref name="command"/>, or <c>null</c>.
    /// </summary>
    internal static string? Validate(Command command, Option option, string value)
    {
        var path = new List<string>();
        var root = command;
        while (root.Parents.OfType<Command>().FirstOrDefault() is { } parent)
        {
            path.Insert(0, root.Name);
            root = parent;
        }

        return root.Parse([.. path, $"{option.Name}={value}"], Program.NoResponseFileConfig).Errors
            .FirstOrDefault(error => IsAbout(error, [option]))?.Message;
    }

    /// <summary>
    /// Fills in the context values <paramref name="parseResult"/>'s command takes but wasn't
    /// given, and returns the invocation to run: <paramref name="parseResult"/> when there's
    /// nothing to fill in, else <paramref name="args"/> parsed again with the values added. Any
    /// other parse error wins, so nothing is looked up for an invocation that can't run.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A value fails its option's validation, naming where it came from; an explicit
    /// <c>--profile</c> doesn't exist; a profile is selected in a service-principal mode; a command
    /// that calls PlayFab has no title; or a destructive operation acts on a value the command
    /// didn't get from its command line.
    /// </exception>
    internal static async Task<ParseResult> ResolveAsync(
        ParseResult parseResult,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken = default)
    {
        var options = GetOptions(parseResult).ToList();
        var missing = options.Where(option => parseResult.GetResult(option) is not { Implicit: false }).ToList();
        foreach (var option in options.Except(missing))
        {
            TelemetryRecorder.RecordContextKey(GetKey(option));
        }

        if (parseResult.Errors.Any(error => !IsAbout(error, missing)))
        {
            return parseResult;
        }

        // Preparation validates what the command declares it needs, and refuses options that don't
        // apply to the selected sign-in mode, before anything is looked up.
        Program.Prepare(parseResult);
        var explicitProfile = ContextProfiles.Normalize(parseResult.GetSharedValue(ContextProfiles.Option));

        if (options.Count == 0)
        {
            return parseResult;
        }

        var values = await FindAsync(parseResult, missing, explicitProfile, cancellationToken);
        if (values.Count == 0)
        {
            return parseResult;
        }

        // Added ahead of any "--", after which everything is an argument.
        var position = args.ToList().IndexOf("--") is var index and >= 0 ? index : args.Count;
        var resolved = parseResult.RootCommandResult.Command.Parse(
            [.. args.Take(position), .. values.Select(value => $"{value.Option.Name}={value.Value}"), .. args.Skip(position)],
            Program.NoResponseFileConfig);
        var problems = values
            .SelectMany(value => resolved.Errors
                .Where(error => IsAbout(error, [value.Option]))
                .Select(error => $"{value.Origin}: {error.Message}"))
            .ToList();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
        }

        Program.ShareConfiguration(parseResult, resolved);
        ResolvedValues.AddOrUpdate(resolved, values.ToDictionary(value => value.Option));
        WriteSources(resolved, values, explicitProfile);
        // Recorded first, so a refused implicit target still reports the key that caused it.
        foreach (var value in values)
        {
            TelemetryRecorder.RecordContextKey(GetKey(value.Option));
        }

        RefuseImplicitTarget(parseResult, values);

        return resolved;
    }

    /// <summary>
    /// The marked options the command takes, except that a PlayFab value, the title, applies only
    /// when the command calls PlayFab for a title. So <c>playfab api</c> with a studio path never
    /// looks it up.
    /// </summary>
    private static IEnumerable<Option> GetOptions(ParseResult parseResult) =>
        GetMarkedOptions(
                parseResult.CommandResult.Command,
                CommandMetadataRegistry.CallsPlayFabTitle(parseResult.CommandResult.Command, GetApiPath(parseResult)))
            .Where(option => MarkedOptions.TryGetValue(option, out var context)
                && (context.Applies?.Invoke(parseResult) ?? true));

    /// <summary>
    /// Returns whether <paramref name="command"/> takes a context value, judged as
    /// <see cref="ResolveAsync"/> judges it, counting a command that takes its PlayFab path at run
    /// time as calling a title.
    /// </summary>
    internal static bool TakesContextValue(Command command) =>
        GetMarkedOptions(command, CommandMetadataRegistry.CallsPlayFabTitle(command)).Any();

    private static IEnumerable<Option> GetMarkedOptions(Command command, bool callsPlayFab) =>
        command.Options.Where(option => GetEndpoint(option) is { } endpoint
            && (callsPlayFab || endpoint != ContextEndpoint.PlayFab));

    /// <summary>
    /// The values for <paramref name="missing"/>: each option's variable, else its saved value. The
    /// account is read only when a named profile has to be checked or the saved context holds one
    /// of the keys, so a signed-out command that needs no saved value never touches the token
    /// cache. Without a title, a command that calls PlayFab fails here, saying how to set one.
    /// </summary>
    private static async Task<List<ContextValue>> FindAsync(
        ParseResult parseResult,
        IReadOnlyList<Option> missing,
        string? explicitProfile,
        CancellationToken cancellationToken)
    {
        var values = new List<ContextValue>();
        foreach (var option in missing)
        {
            var variable = Environment.GetEnvironmentVariable(GetVariable(option));
            if (!string.IsNullOrWhiteSpace(variable))
            {
                values.Add(new ContextValue(option, variable.Trim(), Profile: null));
            }
        }

        var unsaved = missing.Where(option => values.All(value => value.Option != option)).ToList();

        // A service principal has no saved context, so it's never read.
        if (Program.GetInvocation(parseResult).IsAutomationSelected)
        {
            if (unsaved.FirstOrDefault(option => GetEndpoint(option) == ContextEndpoint.PlayFab) is { } needed)
            {
                throw new InvalidOperationException(await GetMissingMessageAsync(parseResult, needed));
            }

            return values;
        }

        var checkProfile = explicitProfile is not null && explicitProfile != ContextProfiles.Default;
        if (unsaved.Count == 0 && !checkProfile)
        {
            return values;
        }

        var configuration = Program.GetConfiguration(parseResult);

        var profile = ContextProfiles.From(parseResult);
        var store = new ContextStore();
        var identity = new Lazy<Task<SignedInIdentity?>>(() => ReadIdentityAsync(parseResult));

        // A named profile has to be one this account has: with --profile even when nothing saved is
        // needed, and with XBOX_PROFILE once a value is looked up. HasAnyAsync below looks across
        // accounts, so it can't tell. Signed out, there's no account to have profiles; the command
        // fails on its sign-in.
        if (profile != ContextProfiles.Default
            && await identity.Value is { } account
            && !await store.HasProfileAsync(account, profile, cancellationToken))
        {
            throw new InvalidOperationException(ContextProfiles.NotFoundMessage(profile));
        }

        if (unsaved.Count > 0
            && await store.HasAnyAsync(unsaved.Select(GetKey).ToList(), profile, cancellationToken)
            && await identity.Value is { } signedIn)
        {
            foreach (var option in unsaved)
            {
                if (GetEndpointUrl(parseResult, option, configuration) is { } endpoint
                    && await store.GetAsync(signedIn, GetKey(option), endpoint, profile, cancellationToken) is { } saved
                    && !string.IsNullOrWhiteSpace(saved))
                {
                    values.Add(new ContextValue(option, saved.Trim(), profile));
                }
            }
        }

        // PlayFab's client reads the title from configuration, so it can't say which profile lacks
        // one, or that saved values need a sign-in.
        if (unsaved.FirstOrDefault(option => GetEndpoint(option) == ContextEndpoint.PlayFab
                && values.All(value => value.Option != option)) is { } title)
        {
            throw new InvalidOperationException(await GetMissingMessageAsync(parseResult, title));
        }

        return values;
    }

    /// <summary>
    /// Refuses a profile, from <c>--profile</c> or <see cref="ContextProfiles.EnvironmentVariable"/>,
    /// in a service-principal mode, rather than ignoring it: a profile selects saved context, which
    /// a service principal doesn't have.
    /// </summary>
    internal static void RefuseProfileInAutomation(ParseResult parseResult, string? explicitProfile)
    {
        if (!Program.GetInvocation(parseResult).IsAutomationSelected)
        {
            return;
        }

        if (explicitProfile is not null)
        {
            throw new InvalidOperationException(
                GetAutomationMessage(parseResult, "--profile") + " Remove --profile.");
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ContextProfiles.EnvironmentVariable)))
        {
            throw new InvalidOperationException(
                GetAutomationMessage(parseResult, ContextProfiles.EnvironmentVariable)
                + $" Unset {ContextProfiles.EnvironmentVariable}.");
        }
    }

    /// <summary>
    /// The endpoint <paramref name="option"/>'s saved value belongs to: the PlayFab endpoint, or the
    /// XboxPartner gateway, from the command's <c>--base-url</c> or configuration.
    /// </summary>
    private static string? GetEndpointUrl(ParseResult parseResult, Option option, IConfiguration configuration)
    {
        if (GetEndpoint(option) == ContextEndpoint.PlayFab)
        {
            return GetPlayFabEndpoint(configuration);
        }

        var baseUrl = XboxPartnerCommandSupport.GetBaseUrlOptionValue(parseResult);
        baseUrl ??= configuration["XboxPartner:BaseUrl"];
        return string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim();
    }

    // The first row of a command's step log, as in "· Context   --seller-id 1234567   saved context".
    private static void WriteContextRow(string target, string origin) =>
        Terminal.StepLog.Start().Write(Terminal.StatusRow.Info("Context", target, origin));

    private static bool IsAnnouncedByCommand(Option option) =>
        MarkedOptions.TryGetValue(option, out var context) && context.AnnouncedByCommand;

    /// <summary>
    /// Names each value the command didn't get from its command line on stderr: always for a
    /// command that changes something, including this PC, and with <c>--verbose</c> for the rest.
    /// A variable that wins over the profile <c>--profile</c> asked for is named even for a read.
    /// </summary>
    private static void WriteSources(ParseResult parseResult, IReadOnlyList<ContextValue> values, string? explicitProfile)
    {
        var command = parseResult.CommandResult.Command;
        var changes = CommandMetadataRegistry.IsMutation(command, GetApiPath(parseResult))
            || CommandMetadataRegistry.GetMetadata(command).Safety == CommandSafety.MachineState;
        var verbose = parseResult.GetValue(Program.VerboseOption);
        Dictionary<Option, string>? deferred = null;
        foreach (var value in values)
        {
            var target = $"{value.Option.Name} {TerminalText.SingleLine(value.Value)}";
            if (value.Profile is null && explicitProfile is not null)
            {
                WriteContextRow(target, $"{value.Origin}, not profile {explicitProfile}");
            }
            else if (changes)
            {
                if (IsAnnouncedByCommand(value.Option))
                {
                    deferred ??= [];
                    deferred[value.Option] = value.Origin;
                }
                else
                {
                    WriteContextRow(target, value.Origin);
                }
            }
            else
            {
                Program.WriteVerbose(verbose, () => $"Using {target} from {value.Origin}.");
            }
        }

        if (deferred is not null)
        {
            DeferredOrigins.AddOrUpdate(parseResult, deferred);
        }
    }

    /// <summary>
    /// Refuses a destructive operation that acts on a value the command didn't get from its command
    /// line, such as <c>/Admin/DeleteTitle</c> on a saved title, since saved context and the
    /// environment can change unseen. An operation that's destructive only in one mode, such as
    /// <c>/Admin/UpdatePolicy</c> with <c>--overwrite</c>, is refused only in that mode. The message
    /// gives the command with the value written out.
    /// </summary>
    private static void RefuseImplicitTarget(ParseResult original, IReadOnlyList<ContextValue> values)
    {
        IReadOnlyList<string> paths = GetApiPath(original) is { } path
            ? [path]
            : CommandMetadataRegistry.GetMetadata(original.CommandResult.Command).ApiPaths ?? [];
        foreach (var apiPath in paths)
        {
            foreach (var rule in DestructiveOperations.GetContextTargets(apiPath))
            {
                if (ModeWritten(original, rule.Mode) is not { } mode
                    || values.FirstOrDefault(value => value.Option.Name == rule.Option) is not { } target)
                {
                    continue;
                }

                throw new InvalidOperationException(
                    DescribeImplicitTarget(original, target, apiPath, mode.Length == 0 ? null : mode));
            }
        }
    }

    /// <summary>
    /// Refuses, as <see cref="ResolveAsync"/> does, a destructive operation in <paramref name="mode"/>
    /// on a PlayFab title filled in from context, for a mode the command sees only once it runs, such
    /// as a request body that overwrites a policy. Writes the refusal to stderr and returns
    /// <c>true</c>, or returns <c>false</c> when the title came from the command line.
    /// </summary>
    internal static bool RefuseImplicitTitle(ParseResult parseResult, string apiPath, string mode)
    {
        if (!ResolvedValues.TryGetValue(parseResult, out var map)
            || map.Values.FirstOrDefault(value => value.Option.Name == Program.PlayFabTitleIdOption.Name) is not { } title)
        {
            return false;
        }

        Terminal.ErrorWriter.WriteMessage(DescribeImplicitTarget(parseResult, title, apiPath, mode), Console.Error);
        TelemetryRecorder.RecordError(TelemetryErrorTypes.Context);
        return true;
    }

    private static string DescribeImplicitTarget(ParseResult parseResult, ContextValue target, string apiPath, string? mode)
    {
        var (command, omitted) = WithOption(parseResult, target.Option.Name, target.Value);
        var operation = mode is null ? $"'{apiPath}'" : $"'{apiPath}' with {mode}";
        var message = $"{operation} acts on {GetKey(target.Option)} {target.Value}, which comes from "
            + $"{target.Origin}.{Environment.NewLine}"
            + "The target of a destructive operation must be named on the command line. To proceed, run:"
            + $"{Environment.NewLine}  {command}";
        foreach (var option in omitted)
        {
            message += Environment.NewLine
                + $"The {option} value isn't repeated, since a request body can hold secrets; put it in place of {Placeholder(option)}.";
        }

        return message;
    }

    /// <summary>
    /// How the invocation selected <paramref name="mode"/>, or <c>null</c> when it didn't: a flag of
    /// its command; an option and the value it was given, such as <c>--entity title</c>; or
    /// <c>--player</c> and its value, when the player has to be looked up in the title, so any form
    /// but <c>title/</c>. Empty when there's no mode, which always applies.
    /// </summary>
    private static string? ModeWritten(ParseResult parseResult, string? mode)
    {
        if (mode is null)
        {
            return string.Empty;
        }

        var parts = mode.Split(' ', 2);
        return parseResult.CommandResult.Command.Options.FirstOrDefault(option => option.Name == parts[0]) switch
        {
            Option<bool> flag when parts.Length == 1 => parseResult.GetValue(flag) ? mode : null,
            Option<string> option when parts.Length == 2 =>
                string.Equals(parseResult.GetValue(option)?.Trim(), parts[1], StringComparison.OrdinalIgnoreCase) ? mode : null,
            _ when parts[0] == PlayerReference.OptionName
                && PlayerReference.Read(parseResult) is (var player, not PlayerIdKind.Title) => $"{mode} {player}",
            _ => null,
        };
    }

    /// <summary>What stands in for an omitted inline value: <c>&lt;body&gt;</c> for <c>--body</c>.</summary>
    private static string Placeholder(string option) => $"<{option.TrimStart('-')}>";

    /// <summary>
    /// The invocation as a command line, quoted for the shell it's likely to be pasted into, with
    /// <paramref name="option"/> at the end, or before a <c>--</c>, after which it would be read as
    /// an argument. An inline request body, such as a
    /// <c>--body</c> or <c>--statements</c> value, isn't repeated, since it goes to stderr and a
    /// request body can hold secrets: a placeholder such as <c>&lt;body&gt;</c> stands in for it,
    /// and <c>Omitted</c> names each option left out.
    /// </summary>
    private static (string Command, IReadOnlyList<string> Omitted) WithOption(
        ParseResult parseResult,
        string option,
        string value)
    {
        var bodies = parseResult.CommandResult.Command.Options
            .Where(candidate => InlineBodyOptions.Contains(candidate.Name))
            .ToList();
        var tokens = parseResult.Tokens;
        var arguments = new List<string>();
        var omitted = new List<string>();
        var target = new[] { option, ShellQuoting.Quote(value) };
        var added = false;
        for (var index = 0; index < tokens.Count; index++)
        {
            // A resolved invocation already holds the value the resolver filled in.
            if (tokens[index].Type == TokenType.Option && tokens[index].Value == option)
            {
                index++;
                continue;
            }

            if (tokens[index].Type == TokenType.DoubleDash && !added)
            {
                arguments.AddRange(target);
                added = true;
            }

            arguments.Add(ShellQuoting.Quote(tokens[index].Value));
            if (tokens[index].Type == TokenType.Option
                && bodies.FirstOrDefault(body => tokens[index].Value == body.Name || body.Aliases.Contains(tokens[index].Value))
                    is { } omittedBody
                && index + 1 < tokens.Count
                && tokens[index + 1].Type == TokenType.Argument)
            {
                arguments.Add(Placeholder(omittedBody.Name));
                if (!omitted.Contains(omittedBody.Name))
                {
                    omitted.Add(omittedBody.Name);
                }

                index++;
            }
        }

        if (!added)
        {
            arguments.AddRange(target);
        }

        return ($"{CliIdentity.CommandName} {string.Join(' ', arguments)}", omitted);
    }

    /// <summary>The PlayFab path the invocation takes at run time, such as <c>playfab api</c>'s, or <c>null</c>.</summary>
    internal static string? GetApiPath(ParseResult parseResult)
    {
        var command = parseResult.CommandResult.Command;
        return CommandMetadataRegistry.GetMetadata(command).Safety == CommandSafety.DependsOnApiPath
            ? parseResult.GetResult(command.Arguments[0])?.Tokens.FirstOrDefault()?.Value
            : null;
    }

    private static bool IsAbout(ParseError error, IReadOnlyCollection<Option> options) =>
        error.SymbolResult switch
        {
            OptionResult result => options.Contains(result.Option),
            ArgumentResult { Parent: OptionResult result } => options.Contains(result.Option),
            _ => false,
        };

    /// <summary>
    /// A value filled in for <see cref="Option"/>, and where it came from: the option's variable
    /// when <see cref="Profile"/> is <c>null</c>, else that profile of the signed-in account's
    /// saved context.
    /// </summary>
    private sealed record ContextValue(Option Option, string Value, string? Profile)
    {
        public string Origin =>
            Profile is null ? GetVariable(Option)
            : Profile == ContextProfiles.Default ? "saved context"
            : $"profile {Profile}";

        /// <summary>The origin within a row about something else, as in <c>title 1234ABCD (saved)</c>.</summary>
        public string ShortOrigin => Profile == ContextProfiles.Default ? "saved" : Origin;
    }
}
