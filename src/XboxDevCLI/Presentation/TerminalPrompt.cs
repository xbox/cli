// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Presentation;

/// <summary>
/// The one way the CLI asks a person something. A command asks only when
/// <see cref="IsInteractive"/> is true: stdin and stderr are both a terminal, and
/// <c>--no-input</c> isn't set. Otherwise it fails and names the option that supplies the
/// answer. Questions are drawn as rows of the command's <see cref="StepLog"/> on stderr. Ctrl+C, which cancels the invocation's token, ends the wait:
/// the prompt's line is ended and <see cref="OperationCanceledException"/> is thrown, which
/// <see cref="CommandErrorBoundary"/> turns into a quiet exit 130 unless the command reports it.
/// An answer never confirms a change; only the command's confirmation prompt does, and neither
/// is a person's approval.
/// </summary>
/// <param name="IsTerminal">Whether stdin and stderr are both a terminal.</param>
/// <param name="ReadLine">Reads one line of input, or returns null at the end of input.</param>
/// <param name="ReadMasked">Reads the answer to the question it's given, already drawn, without echoing it, ending the wait on cancellation.</param>
/// <remarks>
/// The three functions are the test seam: a test passes its own to drive a prompt without a
/// console. Commands get the instance from their dependencies. <c>Program.Prepare</c> reads
/// <c>--no-input</c> before the command runs, so every prompt honors it.
/// </remarks>
internal sealed record TerminalPrompt(
    Func<bool> IsTerminal,
    Func<string?> ReadLine,
    Func<string, CancellationToken, Task<string?>> ReadMasked)
{
    /// <summary>
    /// How long an answer of end of input waits for Ctrl+C before it counts as end of input. On
    /// Windows, Ctrl+C ends a console line read with no line before the cancel handler runs.
    /// </summary>
    internal static readonly TimeSpan InterruptGrace = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan KeyPollInterval = TimeSpan.FromMilliseconds(25);

    // Whether the invocation running on this async flow passed --no-input. A value set while a
    // command runs doesn't flow back to its caller, so it can't reach code that runs after it,
    // such as the next test.
    private static readonly AsyncLocal<bool> NoInput = new();

    internal static Option<bool> NoInputOption { get; } = new("--no-input")
    {
        Description = "Never prompt; fail when an answer is needed.",
        Recursive = true,
    };

    internal static TerminalPrompt Default { get; } = new(
        () => Environment.UserInteractive && !Console.IsInputRedirected && !Console.IsErrorRedirected,
        Console.ReadLine,
        (_, cancellationToken) => ReadMaskedAsync(
            () => Console.KeyAvailable, () => Console.ReadKey(intercept: true), Console.Error, cancellationToken));

    /// <summary>
    /// Turns every prompt off for the rest of the invocation when it passed <c>--no-input</c>.
    /// <c>Program</c> calls it before each command runs.
    /// </summary>
    internal static void ResolveNoInput(ParseResult parseResult) =>
        NoInput.Value = parseResult.GetValue(NoInputOption);

    public bool IsInteractive => !NoInput.Value && IsTerminal();

    /// <summary>
    /// Asks a yes-or-no question as a row, such as <c>? Confirm   Create "Nod Arena"?   [y/N]</c>.
    /// Only <c>y</c> or <c>yes</c>, in any case, says yes. A blank line comes before it, which sets it
    /// apart from the steps that say what it changes.
    /// </summary>
    public async Task<bool> ConfirmAsync(StepLog log, Line question, CancellationToken cancellationToken)
    {
        EnsureInteractive();
        log.WriteLine();
        string? answer = (await AskAsync(log, question, "[y/N]", cancellationToken).ConfigureAwait(false))?.Trim();
        return string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase)
            || string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Asks the user to type <paramref name="word"/> to go ahead, a stronger confirmation than
    /// <see cref="ConfirmAsync"/> for operations that can't be undone. <c>y</c> doesn't count.
    /// A blank line comes before it, as before <see cref="ConfirmAsync"/>.
    /// </summary>
    public async Task<bool> ConfirmTypedAsync(StepLog log, Line question, string word, CancellationToken cancellationToken)
    {
        EnsureInteractive();
        log.WriteLine();
        string? answer = await AskAsync(log, question, $"[{word}/N]", cancellationToken).ConfigureAwait(false);
        return string.Equals(answer?.Trim(), word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Draws <paramref name="question"/> as a row of <paramref name="log"/>, with
    /// <paramref name="choices"/> as its detail, and reads one line, or null at the end of input.
    /// On Ctrl+C it ends the question's line and throws <see cref="OperationCanceledException"/>,
    /// even when an answer arrives with it.
    /// </summary>
    public async Task<string?> AskAsync(
        StepLog log, Line question, string choices, CancellationToken cancellationToken, string label = "Confirm")
    {
        EnsureInteractive();
        cancellationToken.ThrowIfCancellationRequested();
        log.Ask(question, choices, label);
        try
        {
            // A console read blocks and ignores the token, so it runs on another thread and is
            // abandoned on Ctrl+C. That's safe because the process exits once the command returns.
            string? answer = await Task.Run(ReadLine, CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (answer is null && cancellationToken.CanBeCanceled && !Console.IsInputRedirected)
            {
                await Task.Delay(InterruptGrace, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return answer;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.WriteLine();
            throw;
        }
    }

    /// <summary>
    /// Draws <paramref name="label"/> as a question of <paramref name="log"/> and reads a line
    /// without echoing it. On Ctrl+C it ends the line and throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task<string?> AskSecretAsync(StepLog log, string label, CancellationToken cancellationToken)
    {
        EnsureInteractive();
        cancellationToken.ThrowIfCancellationRequested();
        log.Ask(label, "(not shown)", "Enter");
        return ReadMasked(label, cancellationToken);
    }

    // A command that forgot to check IsInteractive fails here rather than wait on input that
    // never comes, or read a script's stdin as an answer.
    private void EnsureInteractive()
    {
        if (!IsInteractive)
        {
            throw new InvalidOperationException("Can't prompt without a terminal or with --no-input.");
        }
    }

    /// <summary>
    /// Reads keys until Enter without echoing them, for a question already drawn on <paramref name="stderr"/>. Backspace removes the last character, and other control keys are ignored. It waits for each key with
    /// <paramref name="keyAvailable"/> rather than block in <paramref name="readKey"/>, so a canceled read leaves no
    /// reader behind to take later input.
    /// </summary>
    internal static async Task<string?> ReadMaskedAsync(
        Func<bool> keyAvailable,
        Func<ConsoleKeyInfo> readKey,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        try
        {
            while (true)
            {
                while (!keyAvailable())
                {
                    await Task.Delay(KeyPollInterval, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                ConsoleKeyInfo key = readKey();
                if (key.Key == ConsoleKey.Enter)
                {
                    stderr.WriteLine();
                    return builder.ToString();
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (builder.Length > 0)
                    {
                        builder.Length--;
                    }
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    builder.Append(key.KeyChar);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            builder.Clear();
            stderr.WriteLine();
            throw;
        }
    }
}
