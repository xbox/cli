// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Help;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// Renders Help for every command in the tree.
/// </summary>
/// <remarks>
/// One renderer, three shapes chosen from the target command rather than from its depth: the root
/// gets a concise task-oriented overview, a command with subcommands gets a group listing, and a
/// leaf gets full reference detail. Previously the root and a hardcoded set of groups used this
/// writer while everything deeper fell through to the stock <c>System.CommandLine</c> renderer,
/// which produced a visibly different layout at arbitrary depth.
/// </remarks>
internal static class CommandHelpWriter
{
    private const int DefaultWidth = 80;
    private const int MinimumWidth = 40;
    private const int MinimumDescriptionWidth = 24;
    private const string AnsiBold = "\u001b[1m";
    private const string AnsiReset = "\u001b[0m";

    private static readonly (HelpCategory Category, string Title)[] CommandCategories =
    [
        (HelpCategory.Core, "CORE COMMANDS"),
        (HelpCategory.Support, "SUPPORT COMMANDS"),
    ];

    private static readonly string[][] RootOptionGroups =
    [
        ["--output", "--data-only"],
        ["--confirm", "--no-input", "--verbose", "--disable-telemetry"],
        ["--help", "--version", "--skill"],
    ];

    /// <summary>
    /// Writes Help for <paramref name="command"/>, which may be the root or any command at any
    /// depth beneath it.
    /// </summary>
    internal static void Write(
        TextWriter writer,
        RootCommand rootCommand,
        Command command,
        string cliName,
        int? width = null,
        bool useAnsi = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(rootCommand);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(cliName);

        var outputWidth = Math.Max(MinimumWidth, width ?? GetOutputWidth());

        if (ReferenceEquals(command, rootCommand))
        {
            WriteRootHelp(writer, rootCommand, cliName, outputWidth, useAnsi);
            return;
        }

        var path = CommandPath.Resolve(rootCommand, command);
        var commandPath = $"{cliName} {string.Join(' ', path)}";
        var visibleSubcommands = command.Subcommands.Where(subcommand => !subcommand.Hidden).ToArray();

        if (visibleSubcommands.Length > 0)
        {
            WriteGroupHelp(writer, rootCommand, command, visibleSubcommands, commandPath, outputWidth, useAnsi);
            return;
        }

        WriteLeafHelp(writer, rootCommand, command, commandPath, outputWidth, useAnsi);
    }

    /// <summary>Writes Help for the root command.</summary>
    internal static void WriteRoot(
        TextWriter writer,
        RootCommand rootCommand,
        string cliName,
        int? width = null,
        bool useAnsi = false) =>
        Write(writer, rootCommand, rootCommand, cliName, width, useAnsi);

    private static void WriteRootHelp(
        TextWriter writer,
        RootCommand rootCommand,
        string cliName,
        int width,
        bool useAnsi)
    {
        WriteRootDescription(writer, rootCommand.Description, width);
        writer.WriteLine();

        WriteTextSection(writer, "GET STARTED", useAnsi, $"$ {cliName} auth login");
        WriteTextSection(writer, "USAGE", useAnsi, $"{cliName} <command> [subcommand...] [flags]");

        var visibleSubcommands = rootCommand.Subcommands
            .Where(subcommand => !subcommand.Hidden)
            .ToArray();
        var rootLabelWidth = visibleSubcommands
            .Select(subcommand => subcommand.Name.Length + 1)
            .Concat(
                rootCommand.Options
                    .Where(IsVisibleAtRoot)
                    .Select(option => FormatOptionUsage(option).Length))
            .DefaultIfEmpty(0)
            .Max();

        var categorized = new HashSet<Command>();
        foreach (var (category, title) in CommandCategories)
        {
            var rows = visibleSubcommands
                .Where(subcommand => CommandMetadataRegistry.GetMetadata(subcommand).Category == category)
                .Select(subcommand =>
                {
                    categorized.Add(subcommand);
                    return new HelpRow($"{subcommand.Name}:", DescribeCommand(subcommand));
                })
                .ToArray();

            WriteRowsSection(writer, title, rows, width, useAnsi, rootLabelWidth);
        }

        var uncategorized = visibleSubcommands
            .Where(subcommand => !categorized.Contains(subcommand))
            .Select(subcommand => new HelpRow($"{subcommand.Name}:", DescribeCommand(subcommand)))
            .ToArray();
        WriteRowsSection(
            writer,
            "ADDITIONAL COMMANDS",
            uncategorized,
            width,
            useAnsi,
            rootLabelWidth);

        var grouped = new HashSet<Option>();
        var optionGroups = new List<IReadOnlyList<HelpRow>>();
        foreach (var symbolNames in RootOptionGroups)
        {
            var rows = FindOptions(rootCommand, symbolNames, grouped);
            if (rows.Length > 0)
            {
                optionGroups.Add(rows);
            }
        }

        var additionalOptions = rootCommand.Options
            .Where(option => IsVisibleAtRoot(option) && !grouped.Contains(option))
            .Select(option => new HelpRow(FormatOptionUsage(option), ContextResolver.Describe(option)))
            .ToArray();
        if (additionalOptions.Length > 0)
        {
            optionGroups.Add(additionalOptions);
        }

        WriteGroupedRowsSection(writer, "FLAGS", optionGroups, width, useAnsi, rootLabelWidth);

        WriteTextSection(
            writer,
            "EXAMPLES",
            useAnsi,
            $"$ {cliName} auth status",
            $"$ {cliName} playfab title-data get --playfab-title-id abc123",
            $"$ {cliName} help playfab file list");

        WriteTextSection(
            writer,
            "LEARN MORE",
            useAnsi,
            $"Use `{cliName} <command> [subcommand...] --help` for more information about a command.",
            $"Use `{cliName} help <command> [subcommand...]` for the same information.",
            $"Read the documentation at {ProjectLinks.Documentation}",
            $"Run `{cliName} info` for version and getting-started links.",
            $"Run `{cliName} feedback` to report a problem with the CLI.",
            $"Run `{cliName} --skill` to give an AI agent the CLI's agent skill.");
    }

    private static void WriteGroupHelp(
        TextWriter writer,
        RootCommand rootCommand,
        Command command,
        IReadOnlyList<Command> subcommands,
        string commandPath,
        int width,
        bool useAnsi)
    {
        WriteDescriptionSection(writer, command, width, useAnsi);
        WriteExperimentalSection(writer, command, width, useAnsi);

        WriteTextSection(writer, "USAGE", useAnsi, BuildUsage(command, commandPath));

        var rows = subcommands
            .Select(subcommand => new HelpRow($"{subcommand.Name}:", DescribeCommand(subcommand)))
            .ToArray();

        // A group page is for choosing a subcommand. The flags every command inherits are on the
        // root's page and on each command's own, so the group lists only options of its own.
        var localRows = BuildLocalOptionRows(command);
        var labelWidth = GetSharedLabelWidth(rows, localRows);
        WriteRowsSection(writer, "AVAILABLE COMMANDS", rows, width, useAnsi, labelWidth);
        WriteRowsSection(writer, "OPTIONS", localRows, width, useAnsi, labelWidth);

        WriteTextSection(
            writer,
            "LEARN MORE",
            useAnsi,
            [
                $"Use `{commandPath} <command> --help` for more information about a command.",
                .. CommandMetadataRegistry.GetMetadata(command).LearnMore ?? [],
                $"Read the documentation at {GetDocumentationLink(rootCommand, command)}",
            ]);
    }

    private static void WriteLeafHelp(
        TextWriter writer,
        RootCommand rootCommand,
        Command command,
        string commandPath,
        int width,
        bool useAnsi)
    {
        var metadata = CommandMetadataRegistry.GetMetadata(command);
        var requiredRows = BuildRequiredInputRows(command);
        var optionalRows = BuildOptionalInputRows(command);
        var localRows = BuildLocalOptionRows(command);
        var inheritedRows = BuildInheritedFlagRows(rootCommand, command, metadata);
        var labelWidth = GetSharedLabelWidth(
            requiredRows,
            optionalRows,
            localRows,
            inheritedRows);

        WriteDescriptionSection(writer, command, width, useAnsi, metadata.Details);
        WriteExperimentalSection(writer, command, width, useAnsi);

        WriteTextSection(writer, "USAGE", useAnsi, BuildUsage(command, commandPath));

        WriteRowsSection(writer, "REQUIRED INPUT", requiredRows, width, useAnsi, labelWidth);
        WriteRowsSection(writer, "OPTIONAL INPUT", optionalRows, width, useAnsi, labelWidth);
        WriteRowsSection(writer, "OPTIONS", localRows, width, useAnsi, labelWidth);
        WriteRowsSection(writer, "INHERITED FLAGS", inheritedRows, width, useAnsi, labelWidth);

        if (metadata.Examples is { Count: > 0 } examples)
        {
            WriteTextSection(writer, "EXAMPLES", useAnsi, [.. FormatExamples(examples)]);
        }

        WriteProseSection(writer, "OUTPUT", width, useAnsi, DescribeOutput(metadata));

        if (metadata.ExitCodes is { Count: > 0 } exitCodes)
        {
            WriteRowsSection(
                writer,
                "EXIT CODES",
                [.. exitCodes.Select(exitCode => new HelpRow(
                    exitCode.Code.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    exitCode.Meaning))],
                width,
                useAnsi);
        }

        var learnMore = new List<string>();
        if (metadata.ApiPaths is { Count: > 0 } apiPaths)
        {
            // One path fits the line; several don't, in a section that isn't wrapped because its
            // other lines are links that wrapping would break.
            if (apiPaths.Count == 1)
            {
                learnMore.Add($"PlayFab API: {apiPaths[0]}");
            }
            else
            {
                learnMore.Add("PlayFab APIs:");
                learnMore.AddRange(apiPaths.Select(apiPath => $"  {apiPath}"));
            }
        }

        if (metadata.LearnMore is { Count: > 0 } extra)
        {
            learnMore.AddRange(extra);
        }

        learnMore.Add($"Read the documentation at {GetDocumentationLink(rootCommand, command)}");
        WriteTextSection(writer, "LEARN MORE", useAnsi, [.. learnMore]);
    }

    /// <summary>
    /// Each example as a <c>#</c> caption above its <c>$</c> command, with a blank line between
    /// examples.
    /// </summary>
    private static IEnumerable<string> FormatExamples(IReadOnlyList<CommandExample> examples)
    {
        for (var index = 0; index < examples.Count; index++)
        {
            if (index > 0)
            {
                yield return string.Empty;
            }

            yield return $"# {examples[index].Caption}";
            yield return $"$ {examples[index].Command}";
        }
    }

    /// <summary>
    /// What Help says a command writes: its <see cref="CommandMetadata.Output"/>, then how to get
    /// the next page, then its table's columns, each on a line of its own.
    /// </summary>
    private static string? DescribeOutput(CommandMetadata metadata)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(metadata.Output))
        {
            lines.Add(metadata.Output);
        }

        if (metadata.Paging is { } paging)
        {
            lines.Add(DescribePaging(paging, metadata.Table is not null));
        }

        if (metadata.Table is { } table)
        {
            lines.Add($"Table columns: {string.Join(", ", table.Columns.Select(column => column.Header))}.");
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    /// <summary>
    /// Whether the command can read the shared <c>--confirm</c>: it can call a destructive PlayFab
    /// operation, takes its API path at run time, or says it confirms in its metadata.
    /// </summary>
    private static bool ReadsSharedConfirm(CommandMetadata metadata) =>
        metadata.Confirms
        || metadata.Safety == CommandSafety.DependsOnApiPath
        || (metadata.ApiPaths ?? []).Any(Safety.DestructiveOperations.IsDestructive);

    /// <summary>
    /// The page of the docs that documents <paramref name="command"/>: a PlayFab service's page,
    /// an <c>xbl</c> group's own page where it has one, or else its top-level command's.
    /// </summary>
    internal static string GetDocumentationPage(RootCommand rootCommand, Command command)
    {
        var path = CommandPath.Resolve(rootCommand, command);
        if (path.Count == 0)
        {
            return "README";
        }

        if (path.Count > 1 && (path[0] == "playfab" || (path[0] == "xbl" && XblPages.Contains(path[1]))))
        {
            return $"commands/{path[0]}/{path[1]}";
        }

        return $"commands/{path[0]}";
    }

    private static string GetDocumentationLink(RootCommand rootCommand, Command command) =>
        string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            ProjectLinks.DocumentationPage,
            GetDocumentationPage(rootCommand, command));

    /// <summary>The <c>xbl</c> groups with a page of their own; the others are on the <c>xbl</c> page.</summary>
    private static readonly HashSet<string> XblPages = new(StringComparer.Ordinal)
    {
        "achievement-image",
        "binding",
        "business-partner",
        "global-storage",
        "relying-party",
        "web-service",
    };

    private static bool IsExperimental(Command command) =>
        CommandMetadataRegistry.GetMetadata(command).Stage == CommandStage.Experimental ||
        command.Parents.OfType<Command>().Any(IsExperimental);

    private static string DescribeCommand(Command command) =>
        IsExperimental(command)
            ? $"{command.Description} [Experimental]"
            : command.Description ?? string.Empty;

    private static void WriteExperimentalSection(
        TextWriter writer, Command command, int width, bool useAnsi)
    {
        if (IsExperimental(command))
        {
            WriteProseSection(writer, "EXPERIMENTAL", width, useAnsi,
                "This command's CLI interface may change or be removed based on feedback.");
        }
    }

    /// <summary>
    /// Builds the usage line for any command shape. Root and group commands advertise their
    /// variable-depth child paths; leaves include their own arguments and required options.
    /// </summary>
    internal static string BuildUsage(Command command, string commandPath)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandPath);

        if (command is RootCommand)
        {
            return $"{commandPath} <command> [subcommand...] [flags]";
        }

        if (command.Subcommands.Any(subcommand => !subcommand.Hidden))
        {
            return $"{commandPath} <command> [flags]";
        }

        return BuildLeafUsage(command, commandPath);
    }

    private static string BuildLeafUsage(Command command, string commandPath)
    {
        var usage = new List<string> { commandPath };

        foreach (var argument in command.Arguments.Where(argument => !argument.Hidden))
        {
            usage.Add(FormatArgumentUsage(argument));
        }

        foreach (var option in command.Options.Where(option => !option.Hidden && option.Required))
        {
            usage.Add(FormatOptionUsage(option, includeAliases: false));
        }

        usage.Add("[flags]");
        return string.Join(' ', usage);
    }

    /// <summary>
    /// Rows for the inputs a command cannot run without: required arguments and required options.
    /// </summary>
    /// <remarks>
    /// Required options are surfaced here and deliberately excluded from OPTIONS by
    /// <see cref="BuildLocalOptionRows"/>, so each input is documented exactly once.
    /// </remarks>
    private static HelpRow[] BuildRequiredInputRows(Command command)
    {
        var rows = new List<HelpRow>();

        rows.AddRange(command.Arguments
            .Where(argument => !argument.Hidden && argument.Arity.MinimumNumberOfValues > 0)
            .Select(argument => new HelpRow(
                FormatArgumentUsage(argument),
                argument.Description ?? string.Empty)));

        rows.AddRange(command.Options
            .Where(option => !option.Hidden && option.Required)
            .Select(option => new HelpRow(FormatOptionUsage(option), ContextResolver.Describe(option))));

        return [.. rows];
    }

    /// <summary>
    /// Rows for arguments the command accepts but does not require. Without this the stock
    /// renderer's "Arguments:" block would be lost when its fallback was removed, leaving
    /// optional positional input such as <c>playfab title-data get [key]</c> undocumented.
    /// </summary>
    private static HelpRow[] BuildOptionalInputRows(Command command) =>
    [
        .. command.Arguments
            .Where(argument => !argument.Hidden && argument.Arity.MinimumNumberOfValues == 0)
            .Select(argument => new HelpRow(
                FormatArgumentUsage(argument),
                argument.Description ?? string.Empty)),
    ];

    /// <summary>The command's own options, other than the required ones under REQUIRED INPUT.</summary>
    private static HelpRow[] BuildLocalOptionRows(Command command) =>
    [
        .. command.Options
            .Where(option => !option.Hidden && !option.Required)
            .Select(option => new HelpRow(FormatOptionUsage(option), ContextResolver.Describe(option))),
    ];

    /// <summary>
    /// The root's flags that work on <paramref name="command"/>: PlayFab's only under
    /// <c>playfab</c>, the shared <c>--confirm</c> only where the command reads it, and
    /// <c>--output</c> only where it changes what the command writes, offering <c>table</c> only
    /// where the command has a table view.
    /// </summary>
    private static HelpRow[] BuildInheritedFlagRows(
        RootCommand rootCommand,
        Command command,
        CommandMetadata metadata)
    {
        var isPlayFabScope = CommandPath.IsUnderPlayFab(rootCommand, command);
        return
        [
            .. rootCommand.Options
                .Where(option => !option.Hidden)
                .Where(option => option.Recursive || option is HelpOption)
                .Where(option => isPlayFabScope ||
                    CommandMetadataRegistry.GetAudience(option) != OptionAudience.PlayFab)
                .Where(option => option != Program.ConfirmOption || ReadsSharedConfirm(metadata))
                .Where(option => option != Program.OutputOption || !metadata.WritesText)
                .Select(option => new HelpRow(
                    FormatOptionUsage(option),
                    option == Program.OutputOption && metadata.Table is null
                        ? Program.OutputDescriptionWithoutTable
                        : ContextResolver.Describe(option))),
        ];
    }

    private static int GetSharedLabelWidth(params IReadOnlyList<HelpRow>[] groups) =>
        groups
            .SelectMany(group => group)
            .Select(row => row.Label.Length)
            .DefaultIfEmpty(0)
            .Max();

    /// <summary>
    /// Writes the command's one-line description, and under it, after a blank line,
    /// <paramref name="details"/>.
    /// </summary>
    private static void WriteDescriptionSection(
        TextWriter writer,
        Command command,
        int width,
        bool useAnsi,
        string? details = null)
    {
        var description = command.Description;
        if (string.IsNullOrWhiteSpace(description))
        {
            return;
        }

        WriteProseSection(
            writer,
            "DESCRIPTION",
            width,
            useAnsi,
            string.IsNullOrWhiteSpace(details) ? description : $"{description}\n\n{details}");
    }

    private static HelpRow[] FindOptions(
        RootCommand rootCommand,
        IReadOnlyList<string> names,
        ISet<Option> groupedOptions)
    {
        var optionsByName = rootCommand.Options
            .Where(IsVisibleAtRoot)
            .ToDictionary(option => option.Name, StringComparer.Ordinal);

        return names
            .Where(optionsByName.ContainsKey)
            .Select(name => optionsByName[name])
            .Select(option =>
            {
                groupedOptions.Add(option);
                return new HelpRow(FormatOptionUsage(option), ContextResolver.Describe(option));
            })
            .ToArray();
    }

    private static bool IsVisibleAtRoot(Option option) =>
        !option.Hidden &&
        CommandMetadataRegistry.GetAudience(option) != OptionAudience.PlayFab;

    private static string FormatOptionUsage(Option option, bool includeAliases = true)
    {
        var names = includeAliases
            ? new[] { option.Name }
                .Concat(option.Aliases)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name.StartsWith("--", StringComparison.Ordinal) ? 1 : 0)
                .ThenBy(name => name, StringComparer.Ordinal)
                .AsEnumerable()
            : [option.Name];

        var usage = string.Join(", ", names);
        if (option.ValueType != typeof(bool) && option.ValueType != typeof(void))
        {
            var helpName = string.IsNullOrWhiteSpace(option.HelpName)
                ? option.Name.TrimStart('-', '/')
                : option.HelpName;
            usage += $" <{helpName}>";
        }

        return usage;
    }

    private static string FormatArgumentUsage(Argument argument)
    {
        var name = argument.Arity.MaximumNumberOfValues > 1
            ? $"{argument.Name}..."
            : argument.Name;
        return argument.Arity.MinimumNumberOfValues > 0
            ? $"<{name}>"
            : $"[{name}]";
    }

    private static void WriteRowsSection(
        TextWriter writer,
        string title,
        IReadOnlyList<HelpRow> rows,
        int width,
        bool useAnsi,
        int? labelWidth = null)
    {
        if (rows.Count == 0)
        {
            return;
        }

        WriteSectionTitle(writer, title, useAnsi);
        WriteRows(writer, rows, width, labelWidth);
        writer.WriteLine();
    }

    private static void WriteGroupedRowsSection(
        TextWriter writer,
        string title,
        IReadOnlyList<IReadOnlyList<HelpRow>> groups,
        int width,
        bool useAnsi,
        int labelWidth)
    {
        if (groups.Count == 0)
        {
            return;
        }

        WriteSectionTitle(writer, title, useAnsi);
        for (var index = 0; index < groups.Count; index++)
        {
            if (index > 0)
            {
                writer.WriteLine();
            }

            WriteRows(writer, groups[index], width, labelWidth);
        }

        writer.WriteLine();
    }

    private static void WriteRows(
        TextWriter writer,
        IReadOnlyList<HelpRow> rows,
        int width,
        int? sharedLabelWidth = null)
    {
        var labelWidth = sharedLabelWidth ?? rows.Max(row => row.Label.Length);
        var descriptionWidth = width - labelWidth - 4;
        if (descriptionWidth < MinimumDescriptionWidth)
        {
            foreach (var row in rows)
            {
                writer.WriteLine($"  {row.Label}");
                foreach (var line in Wrap(row.Description, width - 4))
                {
                    writer.WriteLine($"    {line}");
                }
            }
        }
        else
        {
            var continuationIndent = new string(' ', labelWidth + 4);
            foreach (var row in rows)
            {
                var descriptionLines = Wrap(row.Description, descriptionWidth).ToArray();
                writer.Write($"  {row.Label.PadRight(labelWidth)}  ");
                writer.WriteLine(descriptionLines.FirstOrDefault() ?? string.Empty);

                foreach (var line in descriptionLines.Skip(1))
                {
                    writer.WriteLine($"{continuationIndent}{line}");
                }
            }
        }
    }

    /// <summary>
    /// Writes a section whose lines are copied verbatim. Used for content the reader may want to
    /// copy and run — usage strings, examples, links — where wrapping would corrupt the text.
    /// </summary>
    private static void WriteTextSection(
        TextWriter writer,
        string title,
        bool useAnsi,
        params string[] lines)
    {
        if (lines.Length == 0)
        {
            return;
        }

        WriteSectionTitle(writer, title, useAnsi);
        foreach (var line in lines)
        {
            writer.WriteLine(
                line.Length == 0 ? string.Empty
                : line.StartsWith("$ ", StringComparison.Ordinal)
                    ? $"  {Terminal.TerminalStream.ExampleCommand(line[2..], useAnsi)}"
                    : $"  {line}");
        }

        writer.WriteLine();
    }

    /// <summary>What Help says about a command that returns one page per call.</summary>
    private static string DescribePaging(CommandPaging paging, bool hasTable)
    {
        var next = paging.TokenOption is { } tokenOption
            ? $"One page per call. When more exist, {paging.Token} is set; pass it as {tokenOption} " +
              "to get the next page." +
              (paging.PageSizeOption is { } pageSizeOption ? $" {pageSizeOption} sets the page size." : string.Empty)
            : $"One page per call. When more exist, {paging.Token} is set; send it back as " +
              $"\"{paging.Token}\" in the request body to get the next page. \"{paging.PageSize}\" sets " +
              "the page size.";
        return hasTable ? $"{next} With --output table, stderr shows the token." : next;
    }

    /// <summary>
    /// Writes a prose section, wrapped to the available width. A line break in
    /// <paramref name="text"/> starts a new line, and a blank line starts a new paragraph.
    /// </summary>
    private static void WriteProseSection(
        TextWriter writer,
        string title,
        int width,
        bool useAnsi,
        string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        WriteSectionTitle(writer, title, useAnsi);
        foreach (var paragraph in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(paragraph))
            {
                writer.WriteLine();
                continue;
            }

            foreach (var line in Wrap(paragraph, Math.Max(20, width - 2)))
            {
                writer.WriteLine($"  {line}");
            }
        }

        writer.WriteLine();
    }

    private static void WriteSectionTitle(TextWriter writer, string title, bool useAnsi) =>
        writer.WriteLine(useAnsi ? $"{AnsiBold}{title}{AnsiReset}" : title);

    private static void WriteRootDescription(
        TextWriter writer,
        string? description,
        int width)
    {
        foreach (var line in Wrap(description ?? string.Empty, width))
        {
            writer.WriteLine(line);
        }
    }

    internal static bool ShouldUseAnsi() =>
        WelcomeExperience.SupportsColor(Console.IsOutputRedirected);

    private static IEnumerable<string> Wrap(string value, int width)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            yield return string.Empty;
            yield break;
        }

        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var line = words[0];

        foreach (var word in words.Skip(1))
        {
            if (line.Length + word.Length + 1 <= width)
            {
                line += $" {word}";
                continue;
            }

            yield return line;
            line = word;
        }

        yield return line;
    }

    private static int GetOutputWidth()
    {
        if (Console.IsOutputRedirected)
        {
            return DefaultWidth;
        }

        try
        {
            return Math.Clamp(Console.WindowWidth, 60, 120);
        }
        catch (IOException)
        {
            return DefaultWidth;
        }
    }

    private sealed record HelpRow(string Label, string Description);
}
