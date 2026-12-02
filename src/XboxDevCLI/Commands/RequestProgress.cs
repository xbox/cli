// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using XboxDevCLI.Output;

namespace XboxDevCLI.Commands;

/// <summary>
/// Shows what the CLI is waiting for while a request that returns no partial results is in
/// flight, such as <c>⠋ Getting configuration for STAGE.0...  [4s]</c>. Set <see cref="Activity"/> to
/// describe each step of a command that sends several.
/// </summary>
internal sealed class RequestProgress : IDisposable
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ProgressLine _line;
    private readonly string? _label;
    private readonly bool _unicode;
    private volatile string _activity;

    public RequestProgress(string activity, TextWriter stderr, bool enabled, string? label = null)
    {
        _activity = TerminalText.SingleLine(activity);
        _label = label;
        _unicode = Terminal.TerminalStream.For(stderr).Unicode;
        _line = new ProgressLine(stderr, enabled, Describe);
    }

    // Activities can name user input or service-returned values, such as a schema type, so
    // control characters are removed to keep the line one row that Dispose can erase.
    public string Activity
    {
        get => _activity;
        set => _activity = TerminalText.SingleLine(value);
    }

    /// <param name="activity">What the request is doing, such as <c>Getting configuration for STAGE.0</c>.</param>
    /// <param name="stderr">Where to draw, which defaults to the console's stderr.</param>
    /// <param name="label">
    /// A step label, such as <c>Game</c>, for a request among a command's steps, so the line
    /// lines up with their rows.
    /// </param>
    public static RequestProgress Start(string activity, TextWriter? stderr = null, string? label = null) =>
        new(activity, stderr ?? Console.Error, ProgressLine.StderrIsTerminal, label);

    internal string Describe()
    {
        var text = $"{_activity}{Terminal.Symbols.Ellipsis.Text(_unicode)}  {Terminal.StatusRow.FormatElapsed(_clock.Elapsed)}";
        return _label is null
            ? text
            : _label.PadRight(Math.Max(Terminal.GridLayout.Steps.LabelWidth + Terminal.GridLayout.Steps.LabelGap, _label.Length + 2)) + text;
    }

    /// <inheritdoc cref="ProgressLine.WriteLine"/>
    public void WriteLine(string text) => _line.WriteLine(text);

    /// <summary>Writes a <c>--verbose</c> line the way <see cref="Program.WriteVerbose"/> does.</summary>
    public void WriteVerbose(bool verbose, Func<string> messageFactory)
    {
        if (verbose)
        {
            WriteLine($"[verbose] {messageFactory()}");
        }
    }

    public void Dispose() => _line.Dispose();
}
