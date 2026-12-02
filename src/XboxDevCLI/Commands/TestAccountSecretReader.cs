// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using XboxDevCLI.Terminal;
using XboxDevCLI.Presentation;

namespace XboxDevCLI.Commands;

/// <summary>
/// Seams for the parts of <c>test-account</c> commands that touch the terminal or the clock, so
/// tests can drive prompts, stdin, and waiting without a console.
/// </summary>
internal sealed record TestAccountCommandDependencies(
    Func<TimeSpan, CancellationToken, Task> DelayAsync,
    Func<DateTimeOffset> GetUtcNow,
    TerminalPrompt Prompt,
    Func<TextReader> GetStandardInput,
    Func<bool> IsStandardInputRedirected)
{
    internal static TestAccountCommandDependencies Default { get; } = new(
        Task.Delay,
        () => DateTimeOffset.UtcNow,
        TerminalPrompt.Default,
        // Console.In decodes with the console code page, which is not UTF-8 on Windows; a
        // non-ASCII secret piped in would be sent garbled.
        () => new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)),
        () => Console.IsInputRedirected);
}

/// <summary>
/// Reads the create secrets from a file, from piped stdin, or from a masked prompt. Never from an
/// option value or an environment variable, which would leave them in shell history, process
/// listings, or logs.
/// </summary>
internal static class TestAccountSecretReader
{
    public const string StandardInput = "-";

    internal const string PasswordRequirements =
        "Password must be 8 to 16 characters and contain at least three of these four categories: " +
        "lowercase letters, uppercase letters, numbers, and symbols. Underscore does not count as a symbol.";

    public static Task<string> ReadPasswordAsync(
        string? file,
        TestAccountCommandDependencies dependencies,
        CancellationToken cancellationToken)
    {
        if (file is null && dependencies.Prompt.IsInteractive)
        {
            StepLog.Start().Note(PasswordRequirements);
        }

        return ReadAsync(file, "--password-file", "Password", dependencies, cancellationToken);
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when <see cref="ReadAsync"/> is bound to fail
    /// because the file is missing, <c>-</c> would read a terminal, or no terminal can prompt. Reads nothing.
    /// </summary>
    public static void EnsureSource(
        string? file,
        string fileOptionName,
        string label,
        TestAccountCommandDependencies dependencies)
    {
        if (file == StandardInput)
        {
            if (!dependencies.IsStandardInputRedirected())
            {
                throw StandardInputIsTerminal(fileOptionName, label, dependencies);
            }

            return;
        }

        if (file is not null)
        {
            if (!File.Exists(file))
            {
                throw new InvalidOperationException($"Could not read {fileOptionName} '{file}': the file does not exist.");
            }

            return;
        }

        if (!dependencies.Prompt.IsInteractive)
        {
            throw NoTerminal(fileOptionName, label);
        }
    }

    /// <summary>
    /// Returns the secret, or throws <see cref="InvalidOperationException"/> with guidance, and
    /// <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is
    /// canceled while stdin or the masked prompt is waiting for input. <paramref name="prompt"/> replaces
    /// <paramref name="label"/> in the terminal prompt.
    /// </summary>
    public static async Task<string> ReadAsync(
        string? file,
        string fileOptionName,
        string label,
        TestAccountCommandDependencies dependencies,
        CancellationToken cancellationToken,
        string? prompt = null)
    {
        string? value;
        if (file == StandardInput)
        {
            if (!dependencies.IsStandardInputRedirected())
            {
                throw StandardInputIsTerminal(fileOptionName, label, dependencies);
            }

            // A pipe read may ignore its token, so WaitAsync makes Ctrl+C stop the wait even when
            // the writer never closes the pipe.
            value = TrimOneNewline(await dependencies.GetStandardInput()
                .ReadToEndAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false));
        }
        else if (file is not null)
        {
            try
            {
                value = TrimOneNewline(File.ReadAllText(file));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                throw new InvalidOperationException(
                    $"Could not read {fileOptionName} '{file}': {exception.Message}", exception);
            }
        }
        else if (dependencies.Prompt.IsInteractive)
        {
            var log = StepLog.Start();
            value = await dependencies.Prompt.AskSecretAsync(log, prompt ?? label, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(value) &&
                !string.Equals(
                    value,
                    await dependencies.Prompt.AskSecretAsync(log, $"Confirm {label.ToLowerInvariant()}", cancellationToken).ConfigureAwait(false),
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The {label.ToLowerInvariant()} entries did not match.");
            }
        }
        else
        {
            throw NoTerminal(fileOptionName, label);
        }

        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidOperationException($"The {label.ToLowerInvariant()} must not be empty.");
        }

        return value;
    }

    private static InvalidOperationException NoTerminal(string fileOptionName, string label) =>
        new($"Can't prompt for the {label.ToLowerInvariant()} without a terminal or with --no-input. Pass {fileOptionName} " +
            $"with a file path, or {fileOptionName} - to read it from piped stdin.");

    // The prompt also needs stderr to be a terminal, so it's offered only when it can run.
    private static InvalidOperationException StandardInputIsTerminal(
        string fileOptionName, string label, TestAccountCommandDependencies dependencies) =>
        new($"{fileOptionName} - reads the {label.ToLowerInvariant()} from stdin, which is a terminal here, so " +
            "it would show on screen as you type it. " +
            (dependencies.Prompt.IsInteractive
                ? $"Leave out {fileOptionName} to type it at a prompt that doesn't show it, pipe it in, or pass "
                : "Pipe it in, or pass ") +
            $"{fileOptionName} with the path of a file that holds it.");

    internal static string TrimOneNewline(string value) =>
        value.EndsWith("\r\n", StringComparison.Ordinal) ? value[..^2]
        : value.EndsWith('\n') ? value[..^1]
        : value;
}
