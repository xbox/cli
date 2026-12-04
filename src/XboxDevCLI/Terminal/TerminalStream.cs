// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Rendering;
using XboxDevCLI.Presentation;

namespace XboxDevCLI.Terminal;

/// <summary>
/// What one output stream, stdout or stderr, can show, decided once per stream.
/// </summary>
/// <param name="IsTerminal">Whether the stream is a terminal rather than a file or pipe.</param>
/// <param name="Color">Whether to write color and text styles.</param>
/// <param name="Live">Whether to animate and redraw in place, such as a spinner.</param>
/// <param name="Unicode">Whether the stream can show glyphs such as <c>✓</c>.</param>
/// <param name="Width">The terminal's width in cells, or <c>null</c> when it isn't a terminal.</param>
internal sealed record TerminalCapabilities(bool IsTerminal, bool Color, bool Live, bool Unicode, int? Width)
{
    /// <summary>A file or pipe: no color, no animation, and no width to wrap to.</summary>
    internal static TerminalCapabilities Redirected { get; } = new(false, false, false, true, null);

    /// <summary>
    /// Decides what a stream can show. A redirected stream gets the same layout with no color or
    /// animation. A terminal gets color unless <c>NO_COLOR</c> is set, <c>CLICOLOR</c> is
    /// <c>0</c>, or <c>TERM</c> is <c>dumb</c>, and animation unless <c>TERM</c> is <c>dumb</c>.
    /// </summary>
    internal static TerminalCapabilities Detect(bool isRedirected, bool unicode, Func<int> width)
    {
        if (isRedirected || !Environment.UserInteractive)
        {
            return Redirected with { Unicode = unicode };
        }

        var dumb = string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);
        int? columns;
        try
        {
            columns = width() is > 0 and var value ? value : null;
        }
        catch (IOException)
        {
            columns = null;
        }

        return new TerminalCapabilities(
            IsTerminal: true,
            Color: WelcomeExperience.SupportsColor(isRedirected: false),
            Live: !dumb,
            Unicode: unicode,
            Width: columns);
    }
}

/// <summary>
/// An output stream and what it can show, with the Spectre.Console console that writes to it.
/// Terminal output goes through this, never straight to <see cref="Console"/>.
/// </summary>
internal sealed partial class TerminalStream
{
    /// <summary>The width a redirected stream is laid out at, wide enough that no row wraps.</summary>
    private const int RedirectedWidth = 4096;

    private static readonly AsyncLocal<(TerminalCapabilities Stdout, TerminalCapabilities Stderr)?> Simulated = new();

    // The writers a stream has written to, so a result can tell whether steps came before it.
    private static readonly ConditionalWeakTable<TextWriter, object> Written = new();

    /// <summary>
    /// Whether what's rendered with <paramref name="options"/> goes to a terminal whose width is
    /// known, rather than to a file, a pipe, or a terminal of unknown width, which are laid out at
    /// a width no row reaches.
    /// </summary>
    internal static bool HasWidth(RenderOptions options) => options.ConsoleSize.Width < RedirectedWidth;

    private TerminalStream(TextWriter writer, TerminalCapabilities capabilities)
    {
        Writer = writer;
        Capabilities = capabilities;
        Console = CreateConsole(writer, capabilities);
    }

    /// <summary>
    /// Whether color output uses 24-bit color rather than the depth the terminal reports, so
    /// tests get the same escape codes on every machine.
    /// </summary>
    internal static bool TrueColor { get; set; }

    private static IAnsiConsole CreateConsole(TextWriter writer, TerminalCapabilities capabilities)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = capabilities.Color || capabilities.Live ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = !capabilities.Color ? ColorSystemSupport.NoColors
                : TrueColor ? ColorSystemSupport.TrueColor
                : ColorSystemSupport.Detect,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
            // The enrichers turn ANSI on in CI services, which would put escape codes in logs.
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
        });
        console.Profile.Width = capabilities.Width ?? RedirectedWidth;
        console.Profile.Capabilities.Unicode = capabilities.Unicode;
        return console;
    }

    // Spaces at the end of a line, before any style reset that follows them.
    [GeneratedRegex(@"(?: |\u001b\[0m)+(?=\r?\n|$)")]
    private static partial Regex TrailingSpace();

    internal TextWriter Writer { get; }

    internal TerminalCapabilities Capabilities { get; }

    internal IAnsiConsole Console { get; }

    internal bool Unicode => Capabilities.Unicode;

    /// <summary>Standard output.</summary>
    internal static TerminalStream Stdout => For(System.Console.Out);

    /// <summary>Standard error.</summary>
    internal static TerminalStream Stderr => For(System.Console.Error);

    /// <summary>
    /// The stream for <paramref name="writer"/>: the console's capabilities for stdout and stderr,
    /// and a redirected stream for anything else, such as a file.
    /// </summary>
    internal static TerminalStream For(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var isStdout = ReferenceEquals(writer, System.Console.Out);
        var isStderr = ReferenceEquals(writer, System.Console.Error);
        if (Simulated.Value is { } simulated)
        {
            return new TerminalStream(writer, isStderr ? simulated.Stderr : simulated.Stdout);
        }

        var unicode = UnicodeSupported(writer, isStdout || isStderr);
        var capabilities = isStdout
            ? TerminalCapabilities.Detect(System.Console.IsOutputRedirected, unicode, () => System.Console.WindowWidth)
            : isStderr
                ? TerminalCapabilities.Detect(System.Console.IsErrorRedirected, unicode, () => System.Console.WindowWidth)
                : TerminalCapabilities.Redirected with { Unicode = unicode };
        return new TerminalStream(writer, capabilities);
    }

    /// <summary>
    /// Makes every stream created in the calling flow, until disposed, behave as described, so a
    /// test can render for a terminal of a fixed width into its own writer.
    /// </summary>
    internal static IDisposable Simulate(TerminalCapabilities stdout, TerminalCapabilities? stderr = null)
    {
        var previous = Simulated.Value;
        Simulated.Value = (stdout, stderr ?? stdout);
        return new Restore(() => Simulated.Value = previous);
    }

    /// <summary>Writes <paramref name="renderable"/>, ending with a line break.</summary>
    internal void Write(IRenderable renderable) => Write(Render(renderable));

    /// <summary>Writes <paramref name="text"/> as it is, such as a question the answer is typed after.</summary>
    internal void Write(string text)
    {
        Writer.Write(text);
        Writer.Flush();
        Written.AddOrUpdate(Writer, Writer);
    }

    /// <summary>
    /// Whether a stream has written anything to <paramref name="writer"/>, such as a step, a warning,
    /// or a question. A spinner, which erases itself, doesn't count.
    /// </summary>
    internal static bool HasWritten(TextWriter writer) => Written.TryGetValue(writer, out _);

    /// <summary>
    /// <paramref name="renderable"/> as this stream would show it, ending with a line break.
    /// </summary>
    /// <remarks>
    /// Rendered into a buffer so the padding Spectre.Console adds to fill a column can be removed
    /// from the end of each line: output that is grepped, diffed, or pasted shouldn't carry
    /// trailing spaces.
    /// </remarks>
    internal string Render(IRenderable renderable)
    {
        using var buffer = new StringWriter();
        CreateConsole(buffer, Capabilities).Write(renderable);
        // Spaces and style resets at a line's end, in any order, as Spectre.Console writes a wrapped
        // styled cell and its padding; one reset is kept, so the style still ends.
        var text = TrailingSpace().Replace(buffer.ToString(), match => match.Value.Contains('\u001b') ? "\u001b[0m" : string.Empty);
        return text.EndsWith('\n') ? text : text + Environment.NewLine;
    }

    /// <summary><paramref name="line"/> as this stream would show it, on one line whatever its width.</summary>
    internal string RenderWhole(Line line)
    {
        using var buffer = new StringWriter();
        CreateConsole(buffer, Capabilities with { Width = RedirectedWidth }).Write(line.ToRenderable(Unicode));
        return TrailingSpace().Replace(buffer.ToString(), match => match.Value.Contains('\u001b') ? "\u001b[0m" : string.Empty);
    }

    /// <summary>
    /// <paramref name="line"/> as text with its styles' escape codes, for output written outside
    /// a <see cref="TerminalStream"/> that has already decided to use color, such as Help.
    /// </summary>
    internal static string Ansi(Line line)
    {
        var stream = new TerminalStream(TextWriter.Null, new TerminalCapabilities(true, true, false, true, null));
        return stream.Render(line.ToRenderable(unicode: true)).TrimEnd('\r', '\n');
    }

    /// <summary>
    /// An example command as Help and the welcome show it: <c>$ xbox ...</c>, with the <c>$</c>
    /// dimmed when <paramref name="color"/> is set.
    /// </summary>
    internal static string ExampleCommand(string command, bool color) =>
        color ? $"{Ansi(Line.Styled("$", StyleNames.CommandPrompt))} {command}" : $"$ {command}";

    /// <summary>Writes <paramref name="line"/> and a line break.</summary>
    internal void WriteLine(Line line) => Write(line.ToRenderable(Unicode).AsLine());

    /// <summary>Writes a blank line.</summary>
    internal void WriteLine() => Write(Environment.NewLine);

    // A console on a legacy code page, such as 437, can't show glyphs such as ✓.
    /// <summary>
    /// The console's output encoding, which decides whether it can show glyphs. Tests pin it, since
    /// a test host without a console window gets the system's legacy code page on Windows.
    /// </summary>
    internal static Func<System.Text.Encoding> ConsoleEncoding { get; set; } = () => System.Console.OutputEncoding;

    private static bool UnicodeSupported(TextWriter writer, bool isConsole)
    {
        var encoding = isConsole ? ConsoleEncoding() : writer.Encoding;
        return encoding.GetString(encoding.GetBytes("✓·→●↓↑✗⠋")) == "✓·→●↓↑✗⠋";
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

internal static class RenderableExtensions
{
    /// <summary>The renderable followed by a line break.</summary>
    internal static IRenderable AsLine(this IRenderable renderable) => new Rows(renderable);
}
