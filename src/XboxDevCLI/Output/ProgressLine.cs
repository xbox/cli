// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace XboxDevCLI.Output;

/// <summary>
/// One line of progress on stderr, led by a spinner as a step in progress is, redrawn in place
/// after a short delay and cut to the terminal's width, because <c>\r</c> can't return to a row
/// the line wrapped from. Disposing it erases the line, so dispose it before writing the
/// command's result or error.
/// </summary>
internal sealed class ProgressLine : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(200);

    private readonly TextWriter _stderr;
    private readonly Func<string> _describe;
    private readonly Func<int> _columns;
    private readonly ITimer? _timer;
    private readonly object _gate = new();
    private readonly Terminal.TerminalStream _stream;
    private int _frame;
    private int _displayedWidth;
    private bool _cursorHidden;
    private bool _disposed;

    // Callers enable it when stderr is a terminal; disabled, no timer runs and nothing is drawn.
    // A width of 0 means it's unknown, and the line isn't cut. Tests call Draw directly, or pass a
    // fake time provider to control when the timer fires.
    public ProgressLine(
        TextWriter stderr,
        bool enabled,
        Func<string> describe,
        Func<int>? columns = null,
        TimeProvider? timeProvider = null)
    {
        _stderr = stderr;
        _stream = Terminal.TerminalStream.For(stderr);
        _describe = describe;
        _columns = columns ?? (TerminalOverride.Value is { } terminal ? () => terminal.Columns : ConsoleColumns);
        if (enabled)
        {
            _timer = (timeProvider ?? TimeProvider.System).CreateTimer(_ => Draw(), null, Delay, RedrawInterval);
        }
    }

    /// <summary>
    /// Whether stderr is a terminal that can redraw a line in place, which <c>TERM=dumb</c> says
    /// it can't. Progress is drawn only there.
    /// </summary>
    public static bool StderrIsTerminal =>
        TerminalOverride.Value?.IsTerminal ?? Terminal.TerminalStream.For(Console.Error).Capabilities.Live;

    // Lets a test draw progress into its own writer at a fixed width, independent of the console
    // running the tests. It flows only through that test's calls.
    internal static readonly AsyncLocal<TestTerminal?> TerminalOverride = new();

    internal readonly record struct TestTerminal(bool IsTerminal, int Columns);

    // Timer callbacks can overlap. While one is still writing, such as when the terminal has paused
    // output, the next skips its redraw rather than wait, so threads don't pile up behind it.
    internal void Draw()
    {
        if (!Monitor.TryEnter(_gate))
        {
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }

            // Some terminals wrap as soon as the last column is written, so it stays empty. The
            // line is cut and measured as plain text, and styled only to be written.
            var spinner = Terminal.Glyph.Spinner[_frame++ % Terminal.Glyph.Spinner.Count];
            var glyph = spinner.Text(_stream.Unicode);
            string line = $"{glyph} {_describe()}";
            int columns = _columns();
            if (columns > 1)
            {
                line = TableFormatter.Truncate(line, columns - 1, Terminal.Symbols.Ellipsis.Text(_stream.Unicode));
            }

            int width = DisplayWidth.Measure(line);
            if (!_cursorHidden && _stream.Capabilities.Live)
            {
                _stderr.Write(HideCursor);
                _cursorHidden = true;
            }

            _stderr.Write('\r');
            _stderr.Write(Style(line, glyph, spinner.Style));
            if (width < _displayedWidth)
            {
                _stderr.Write(new string(' ', _displayedWidth - width));
            }

            _stderr.Flush();
            _displayedWidth = width;
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    /// <summary>
    /// Writes a line of its own to stderr, such as a status or <c>--verbose</c> line, while the
    /// progress line is showing. The progress line is erased first and redrawn on the next tick.
    /// </summary>
    public void WriteLine(string text)
    {
        lock (_gate)
        {
            Erase();
            _stderr.WriteLine(text);
            _stderr.Flush();
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();

        // Unlike Draw, this waits for a draw in progress, so it can erase what that draw wrote.
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Erase();
        }
    }

    // The spinner in its style and the rest dimmed, when stderr shows color.
    private string Style(string line, string glyph, string glyphStyle)
    {
        if (!_stream.Capabilities.Color || !line.StartsWith(glyph, StringComparison.Ordinal))
        {
            return line;
        }

        // Already cut to the terminal's current width, so it's styled whole: wrapping it at the
        // width the stream started with could leave rows behind that Erase can't clear.
        var styled = Terminal.Line.Styled(glyph, glyphStyle).Then(line[glyph.Length..], Terminal.StyleNames.GridActivity);
        return _stream.RenderWhole(styled).TrimEnd('\r', '\n');
    }

    private void Erase()
    {
        if (_displayedWidth > 0)
        {
            _stderr.Write('\r');
            _stderr.Write(new string(' ', _displayedWidth));
            _stderr.Write('\r');
            _displayedWidth = 0;
        }

        if (_cursorHidden)
        {
            _stderr.Write(ShowCursor);
            _cursorHidden = false;
        }

        _stderr.Flush();
    }

    // The cursor would blink after the spinner's text; it's hidden while the line shows.
    private const string HideCursor = "\u001b[?25l";
    private const string ShowCursor = "\u001b[?25h";

    private static int ConsoleColumns()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
