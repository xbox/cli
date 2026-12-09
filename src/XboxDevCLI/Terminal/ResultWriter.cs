// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using Spectre.Console.Rendering;
using XboxDevCLI.Output;

namespace XboxDevCLI.Terminal;

/// <summary>
/// Writes a command's result in the format asked for: the command's terminal view by default,
/// its table view for <c>--output table</c>, or the response as JSON for <c>--output json</c> and
/// <c>json-compact</c>. Every command's result goes through here, so the formats are chosen in
/// one place.
/// </summary>
internal static class ResultWriter
{
    /// <summary>Writes the JSON <paramref name="response"/> in the format <paramref name="output"/> asks for.</summary>
    /// <param name="response">The response, which for PlayFab is wrapped in its <c>{code, status, data}</c> envelope.</param>
    /// <param name="output">The format, and the command's declared views.</param>
    /// <param name="stdout">Where the result goes.</param>
    /// <param name="stderr">Where notices about the result go, such as that more pages exist.</param>
    /// <param name="envelope">
    /// Whether the response is in PlayFab's envelope, whose <c>data</c> the views read. Partner
    /// Center responses aren't.
    /// </param>
    /// <param name="elapsed">How long a change took, which the first row of its terminal result shows.</param>
    /// <exception cref="InvalidOperationException">
    /// The command declares no view for the format asked for. Every command declares a terminal
    /// view, and <c>--output table</c> is refused before a command without a table view runs.
    /// </exception>
    internal static void Write(
        string response, OutputOptions output, TextWriter stdout, TextWriter stderr, bool envelope = true, TimeSpan? elapsed = null)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (output.IsJson)
        {
            stdout.WriteLine(Program.FormatOutput(response, output.IsCompact, envelope && output.DataOnly));
            return;
        }

        if (output.IsTable)
        {
            var view = output.TableView
                ?? throw new InvalidOperationException("This command has no table view.");
            stdout.WriteLine(Program.FormatTableOutput(response, view));
            WriteNextPageNotice(response, output, stderr, "table");
            return;
        }

        var terminal = output.Terminal
            ?? throw new InvalidOperationException("This command has no terminal view.");
        using var document = JsonDocument.Parse(response);
        var payload = envelope ? Payload(document.RootElement) : document.RootElement;
        WriteTerminal(terminal.Render(new TerminalContext(payload, output.ParseResult, elapsed), Unicode(stdout)), stdout);
        WriteNextPageNotice(response, output, stderr, "list");
    }

    /// <summary>
    /// Writes the result of a command that drew its steps with a <see cref="StepLog"/>: the
    /// response as JSON when JSON was asked for, and otherwise <paramref name="rows"/>, set apart
    /// from the steps, laid out to line up with them. The first row shows <paramref name="elapsed"/>,
    /// how long the change took, when it's given.
    /// </summary>
    internal static void WriteAfterSteps(
        string response,
        OutputOptions output,
        Func<IEnumerable<StatusRow>> rows,
        TextWriter stdout,
        TextWriter stderr,
        bool envelope = true,
        TimeSpan? elapsed = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.IsJson)
        {
            Write(response, output, stdout, stderr, envelope);
            return;
        }

        SetApart(stderr);
        var written = rows().Select((row, index) => index == 0 && elapsed is { } took ? StepLog.WithElapsed(row, took) : row);
        WriteRows(written, stdout, GridLayout.Steps);
    }

    /// <summary>
    /// Writes the blank line that sets a result apart from the steps on <paramref name="stderr"/>
    /// before it, when there are any.
    /// </summary>
    internal static void SetApart(TextWriter stderr)
    {
        if (TerminalStream.HasWritten(stderr))
        {
            stderr.WriteLine();
        }
    }

    /// <summary>
    /// Writes <paramref name="rows"/> to <paramref name="writer"/>, laid out with
    /// <paramref name="layout"/>, or sized by the rows themselves when it's <c>null</c>.
    /// </summary>
    internal static void WriteRows(IEnumerable<StatusRow> rows, TextWriter writer, GridLayout? layout) =>
        WriteTerminal(new StatusGrid(rows, layout).ToRenderable(Unicode(writer)), writer);

    /// <summary>Writes terminal output that a command built itself.</summary>
    internal static void WriteTerminal(IRenderable result, TextWriter stdout) => TerminalStream.For(stdout).Write(result);

    /// <summary>Whether <paramref name="writer"/> can show glyphs such as <c>✓</c>.</summary>
    internal static bool Unicode(TextWriter writer) => TerminalStream.For(writer).Unicode;

    /// <summary>The <c>data</c> inside a PlayFab response envelope, or the response itself.</summary>
    internal static JsonElement Payload(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;

    private static void WriteNextPageNotice(string response, OutputOptions output, TextWriter stderr, string shape)
    {
        if (Program.FormatNextPageNotice(response, output.Paging, shape) is { } notice)
        {
            stderr.WriteLine(notice);
        }
    }
}
