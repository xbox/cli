// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using XboxDevCLI.Presentation;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.Terminal;

/// <summary>Whether the terminal's background is dark or light, which picks the theme's palette.</summary>
internal enum TerminalBackground
{
    Dark,
    Light,
}

/// <summary>The terminal operations asking for its background takes, so a test can stand in for one.</summary>
internal interface IRawTerminal
{
    /// <summary>Whether this process is in the terminal's foreground, and so can use it.</summary>
    bool IsForeground();

    /// <summary>
    /// Turns off echo and line editing, and on whatever the query needs, until disposed; or returns
    /// <c>null</c>, changing nothing, when it can't.
    /// </summary>
    IDisposable? EnterRawInput();

    /// <summary>Writes <paramref name="bytes"/> to the terminal, and returns whether all were written.</summary>
    bool Write(byte[] bytes);

    /// <summary>The next byte of input, waiting up to <paramref name="timeout"/>, or -1 when none came.</summary>
    int ReadByte(TimeSpan timeout);
}

/// <summary>
/// Decides the terminal's background, in the manner of termenv and Lip Gloss: from
/// <c>COLORFGBG</c> when it's set, otherwise by asking the terminal, otherwise dark.
/// </summary>
internal static class TerminalBackgroundDetector
{
    /// <summary>
    /// How long to wait for the terminal's answers before treating the background as dark. Only a
    /// terminal that answers neither query waits this long.
    /// </summary>
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The query: OSC 11 asks for the background color, and DA1 (primary device attributes)
    /// follows it, so its answer marks the end of the replies. A terminal that doesn't support
    /// OSC 11 ignores it and answers only DA1; one that answers neither waits out
    /// <see cref="QueryTimeout"/>.
    /// </summary>
    internal const string Query = "\u001b]11;?\u001b\\\u001b[c";

    private const byte Escape = 0x1b;
    private const byte Bell = 0x07;

    // Both replies are under 40 bytes; anything longer isn't one of them.
    private const int MaxReplyLength = 64;

    /// <summary>
    /// The terminal's background: from <c>COLORFGBG</c>; otherwise, when stdin and stdout are a
    /// terminal or console showing color outside CI, from its answer to <see cref="Query"/>;
    /// otherwise dark.
    /// </summary>
    internal static TerminalBackground Detect() => Detect(
        Environment.GetEnvironmentVariable("COLORFGBG"),
        canAsk: Environment.UserInteractive
            && !Console.IsInputRedirected
            && !Console.IsOutputRedirected
            && WelcomeExperience.SupportsColor(isRedirected: false)
            && !TelemetryInstrumentation.CiVariables.Any(name => Environment.GetEnvironmentVariable(name) is not null),
        ask: AskThisTerminal);

    /// <summary>
    /// The background <paramref name="colorFgBg"/> names; otherwise, when
    /// <paramref name="canAsk"/>, the one <paramref name="ask"/> returns; otherwise dark.
    /// </summary>
    internal static TerminalBackground Detect(string? colorFgBg, bool canAsk, Func<TerminalBackground?> ask) =>
        FromColorFgBg(colorFgBg) ?? (canAsk ? ask() : null) ?? TerminalBackground.Dark;

    /// <summary>
    /// Asks <paramref name="terminal"/> for its background, with its input raw only while the
    /// replies are read, or returns <c>null</c> when it can't be asked or doesn't say.
    /// </summary>
    internal static TerminalBackground? Ask(IRawTerminal terminal, TimeSpan timeout)
    {
        // A background job that touches the terminal is stopped by SIGTTIN or SIGTTOU.
        if (!terminal.IsForeground())
        {
            return null;
        }

        var raw = terminal.EnterRawInput();
        if (raw is null)
        {
            return null;
        }

        // A signal that ends the process skips the finally block, so each one restores the
        // terminal first rather than leaving it without echo or line editing.
        var restored = 0;
        void Restore()
        {
            if (Interlocked.Exchange(ref restored, 1) == 0)
            {
                raw.Dispose();
            }
        }

        var signals = TerminatingSignals.Select(signal => PosixSignalRegistration.Create(signal, _ => Restore())).ToArray();
        try
        {
            return terminal.Write(Encoding.ASCII.GetBytes(Query)) ? ReadReplies(terminal.ReadByte, timeout) : null;
        }
        finally
        {
            foreach (var signal in signals)
            {
                signal.Dispose();
            }

            Restore();
        }
    }

    private static readonly PosixSignal[] TerminatingSignals =
        [PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];

    private static TerminalBackground? AskThisTerminal()
    {
        try
        {
            IRawTerminal? terminal = OperatingSystem.IsWindows() ? WindowsConsole.Open() : UnixTerminal.Current;
            return terminal is null ? null : Ask(terminal, QueryTimeout);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// The background named by <c>COLORFGBG</c>, the rxvt convention of <c>foreground;background</c>
    /// color indexes, or <c>null</c> when it names neither: 7 (white) and 15 (bright white) are
    /// light, and 0 to 6 and 8 (black, the dark colors, and gray) are dark.
    /// </summary>
    internal static TerminalBackground? FromColorFgBg(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var last = value[(value.LastIndexOf(';') + 1)..];
        return int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index switch
            {
                7 or 15 => TerminalBackground.Light,
                >= 0 and <= 6 or 8 => TerminalBackground.Dark,
                _ => null,
            }
            : null;
    }

    /// <summary>
    /// Whether a background of this color is light: whether black text has more contrast on it
    /// than white text does, which is when its relative luminance is above about 0.18.
    /// </summary>
    internal static TerminalBackground FromColor(double red, double green, double blue)
    {
        var luminance = RelativeLuminance(red, green, blue);
        return Contrast(luminance, 0) > Contrast(luminance, 1) ? TerminalBackground.Light : TerminalBackground.Dark;
    }

    /// <summary>The WCAG relative luminance of an sRGB color whose components are from 0 to 1.</summary>
    internal static double RelativeLuminance(double red, double green, double blue)
    {
        static double Linear(double component) =>
            component <= 0.04045 ? component / 12.92 : Math.Pow((component + 0.055) / 1.055, 2.4);

        return (0.2126 * Linear(red)) + (0.7152 * Linear(green)) + (0.0722 * Linear(blue));
    }

    /// <summary>The WCAG contrast ratio between two relative luminances.</summary>
    internal static double Contrast(double first, double second) =>
        (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);

    /// <summary>
    /// The color in an OSC 11 reply without its terminator, such as
    /// <c>ESC ]11;rgb:ffff/ffff/ffff</c>, with each component from 0 to 1, or <c>null</c> when
    /// it isn't one.
    /// </summary>
    internal static (double Red, double Green, double Blue)? ParseColor(string reply)
    {
        const string Prefix = "\u001b]11;";
        if (!reply.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var spec = reply[Prefix.Length..];
        var colon = spec.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || spec[..colon] is not ("rgb" or "rgba"))
        {
            return null;
        }

        var parts = spec[(colon + 1)..].Split('/');
        if (parts.Length < 3
            || Component(parts[0]) is not { } red
            || Component(parts[1]) is not { } green
            || Component(parts[2]) is not { } blue)
        {
            return null;
        }

        return (red, green, blue);

        // One to four hex digits, scaled to their own range: f and ffff are both 1.
        static double? Component(string hex) =>
            hex.Length is >= 1 and <= 4
            && int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                ? value / (Math.Pow(16, hex.Length) - 1)
                : null;
    }

    /// <summary>
    /// Reads the terminal's answers to <see cref="Query"/> and returns the background its OSC 11
    /// reply names, or <c>null</c> when it didn't send one. Stops at the DA1 reply, which comes
    /// last, so nothing of the answer is left to read; or when <paramref name="timeout"/> runs out.
    /// </summary>
    /// <param name="readByte">
    /// Reads the next byte of input, waiting up to the time given, or returns -1 when none came.
    /// </param>
    /// <param name="timeout">How long to wait for the answers altogether.</param>
    /// <remarks>
    /// Bytes before a reply, such as keys typed ahead, are read and dropped, as termenv does.
    /// </remarks>
    internal static TerminalBackground? ReadReplies(Func<TimeSpan, int> readByte, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        int Next()
        {
            var remaining = timeout - elapsed.Elapsed;
            return remaining > TimeSpan.Zero ? readByte(remaining) : -1;
        }

        TerminalBackground? background = null;
        while (ReadReply(Next) is { } reply)
        {
            if (reply.StartsWith("\u001b[", StringComparison.Ordinal) && reply.EndsWith('c'))
            {
                return background;
            }

            if (ParseColor(reply) is { } color)
            {
                background = FromColor(color.Red, color.Green, color.Blue);
            }
        }

        return background;
    }

    // The next escape sequence: an OSC reply without its terminator, a control sequence with its
    // final byte, or an empty string for anything else; null when input stops.
    private static string? ReadReply(Func<int> next)
    {
        int current;
        while ((current = next()) != Escape)
        {
            if (current < 0)
            {
                return null;
            }
        }

        var kind = next();
        if (kind < 0)
        {
            return null;
        }

        if (kind is not ('[' or ']'))
        {
            return string.Empty;
        }

        var reply = new StringBuilder().Append((char)Escape).Append((char)kind);
        while (reply.Length < MaxReplyLength)
        {
            current = next();
            if (current < 0)
            {
                return null;
            }

            if (kind == ']')
            {
                // An OSC reply ends with BEL or with ST, ESC \.
                if (current == Bell)
                {
                    return reply.ToString();
                }

                if (current == Escape)
                {
                    return next() < 0 ? null : reply.ToString();
                }
            }
            else if (current is >= 0x40 and <= 0x7e)
            {
                return reply.Append((char)current).ToString();
            }

            reply.Append((char)current);
        }

        return string.Empty;
    }
}
