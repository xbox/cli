// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Output;

/// <summary>
/// The output shape requested for one invocation: the format, whether to strip the PlayFab
/// response envelope, and the table view the executing command declared, if any.
/// </summary>
/// <remarks>
/// This replaces the <c>string outputFormat, bool dataOnly</c> pair that was threaded through the
/// command actions. Carrying the declared view alongside them puts it in every command's hand, so
/// routing a response to a JSON formatter is a visible choice at the call site rather than an
/// invisible omission.
/// <para>
/// It is not, however, a compile-time guarantee: a command can still take an
/// <see cref="OutputOptions"/> and never read <see cref="TableView"/>, which is precisely the
/// <c>file list</c> regression this type was introduced after. The obligation is enforced by the
/// wiring tests, which drive each invocation path with <c>--output table</c> and assert a table
/// comes back.
/// </para>
/// </remarks>
/// <param name="Format">The requested <c>--output</c> value.</param>
/// <param name="DataOnly">Whether <c>--data-only</c> was supplied.</param>
/// <param name="View">
/// The executing command's declared table view, independent of the requested format. Use
/// <see cref="TableView"/> to get the view only when a table was actually asked for.
/// </param>
/// <param name="Paging">
/// The executing command's paging declaration, if it returns one page per call. A table drops
/// the next-page token, so table output uses this to say on stderr that more results exist.
/// </param>
/// <param name="Terminal">The executing command's declared terminal view.</param>
/// <param name="ParseResult">The command line, for a terminal view that names what the command acted on.</param>
internal sealed record OutputOptions(
    string Format,
    bool DataOnly,
    TableView? View = null,
    CommandPaging? Paging = null,
    TerminalView? Terminal = null,
    ParseResult? ParseResult = null)
{
    /// <summary>The format when neither <c>--output</c> nor the <c>Output</c> setting chooses one.</summary>
    internal const string DefaultFormat = "terminal";

    /// <summary>The setting that changes the default format, read from <see cref="SettingVariable"/>.</summary>
    internal const string SettingKey = "Output";

    /// <summary>The environment variable for <see cref="SettingKey"/>.</summary>
    internal const string SettingVariable = "XBOX_OUTPUT";

    /// <summary>Every <c>--output</c> value.</summary>
    internal static IReadOnlyList<string> Formats { get; } = ["terminal", "table", "json", "json-compact"];

    /// <summary>The terminal format, with <paramref name="view"/>.</summary>
    internal static OutputOptions TerminalOutput(TerminalView view) => new(DefaultFormat, DataOnly: false, Terminal: view);

    /// <summary>JSON, pretty-printed, with no declared view. The default for direct calls.</summary>
    internal static OutputOptions Json { get; } = new("json", DataOnly: false);

    /// <summary>Single-line JSON, with no declared view.</summary>
    internal static OutputOptions JsonCompact { get; } = new("json-compact", DataOnly: false);

    /// <summary>Table output rendered with <paramref name="view"/>.</summary>
    internal static OutputOptions Table(TableView view) => new("table", DataOnly: false, view);

    /// <summary>Reads the format, envelope flag, and declared view for the executing command.</summary>
    internal static OutputOptions From(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        var metadata = CommandMetadataRegistry.GetMetadata(parseResult.CommandResult.Command);
        return new OutputOptions(
            FormatOf(parseResult),
            parseResult.GetValue(Program.DataOnlyOption),
            metadata.Table,
            metadata.Paging,
            metadata.Terminal,
            parseResult);
    }

    /// <summary>
    /// The format <paramref name="parseResult"/> asks for: <c>--output</c>, then the
    /// <c>Output</c> setting, then <see cref="DefaultFormat"/>. The setting's <c>table</c> gives
    /// a command without a table view its default format, and a value that isn't a format is
    /// ignored here, because <see cref="SettingError"/> reports it before the command runs.
    /// </summary>
    internal static string FormatOf(ParseResult parseResult)
    {
        if (parseResult.GetValue(Program.OutputOption) is { } format)
        {
            return format;
        }

        var setting = Formats.FirstOrDefault(
            value => value.Equals(ReadSetting(parseResult), StringComparison.OrdinalIgnoreCase));
        return setting is null
            || (setting == "table" && CommandMetadataRegistry.GetMetadata(parseResult.CommandResult.Command).Table is null)
            ? DefaultFormat
            : setting;
    }

    /// <summary>
    /// Why the <c>Output</c> setting can't be used, or <c>null</c> when it can or
    /// <c>--output</c> makes it irrelevant.
    /// </summary>
    internal static string? SettingError(ParseResult parseResult)
    {
        if (parseResult.GetResult(Program.OutputOption) is { Implicit: false }
            || ReadSetting(parseResult) is not { } setting
            || Formats.Contains(setting, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"{SettingVariable} must be {string.Join(", ", Formats.SkipLast(1))}, or {Formats[^1]}, "
            + $"not '{setting}'. Change it, or unset it.";
    }

    // An empty value is how a shell unsets a variable for one command, so it means not set.
    private static string? ReadSetting(ParseResult parseResult) =>
        Program.GetInvocation(parseResult).LoadedConfiguration.Configuration[SettingKey] is { Length: > 0 } setting
            ? setting
            : null;

    /// <summary>Whether <paramref name="parseResult"/> asks for JSON, pretty or compact.</summary>
    internal static bool IsJsonRequested(ParseResult parseResult) => IsJsonFormat(FormatOf(parseResult));

    /// <summary>Whether <paramref name="parseResult"/> asks for the terminal format.</summary>
    internal static bool IsTerminalRequested(ParseResult parseResult) =>
        FormatOf(parseResult).Equals(DefaultFormat, StringComparison.OrdinalIgnoreCase);

    private static bool IsJsonFormat(string format) =>
        format.Equals("json", StringComparison.OrdinalIgnoreCase)
        || format.Equals("json-compact", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether JSON, pretty or compact, was requested.</summary>
    internal bool IsJson => IsJsonFormat(Format);

    /// <summary>Whether the terminal format was requested.</summary>
    internal bool IsTerminal => Format.Equals(DefaultFormat, StringComparison.OrdinalIgnoreCase);

    internal bool IsCompact =>
        Format.Equals("json-compact", StringComparison.OrdinalIgnoreCase);

    internal bool IsTable =>
        Format.Equals("table", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The view to render with, or <c>null</c> to format as JSON. Null unless a table was
    /// requested <em>and</em> the command declared a view, so callers need only check one thing.
    /// </summary>
    internal TableView? TableView => IsTable ? View : null;
}
