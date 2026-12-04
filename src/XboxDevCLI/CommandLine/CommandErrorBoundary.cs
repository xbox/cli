// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// Reports the expected failures of preparing and running a command the same way for every
/// command: a row on stderr with the message, made safe for a terminal, and exit code 1. A request
/// that may have reached the service but got no readable response, such as a dropped connection or
/// a body that stopped arriving, adds a row with its correlation ID. A command that words its
/// errors its own way, such as <c>auth login</c>, or writes them as JSON for JSON output, such as
/// <c>auth status</c>, declares how with <see cref="FormatsErrors{TCommand}"/> rather than catching
/// them itself. It also has <see cref="Terminal.ErrorWriter"/> write the command's own failures in
/// the invocation's output format.
/// </summary>
/// <remarks>
/// Only the failures a correct CLI can meet are reported here: missing or invalid files and
/// settings, sign-in and token failures, and network errors. Anything else is a bug and
/// surfaces as one. The caller's cancellation that reaches the boundary exits with
/// <see cref="CanceledExitCode"/> and writes nothing; a command that reports a cancellation
/// itself, such as a write whose outcome is unknown, returns its own exit code instead. Messages come from
/// the components that raised them, which name settings and files but never their contents. Inner
/// exceptions aren't written, except a network error's cause, which follows its message, and a
/// correlation ID an inner exception carries.
/// </remarks>
internal static class CommandErrorBoundary
{
    private static readonly ConditionalWeakTable<Command, ErrorFormat> Formats = new();

    private sealed record ErrorFormat(
        Func<ParseResult, string, string> Format, Func<ParseResult, string, bool, string>? Json);

    /// <summary>
    /// Declares how <paramref name="command"/> writes a reported failure: <paramref name="format"/>
    /// turns the invocation and the failure's message into the message written to stderr, and
    /// <paramref name="json"/>, when given, turns them and whether the output is
    /// <c>json-compact</c> into the JSON document written instead for JSON output.
    /// </summary>
    internal static TCommand FormatsErrors<TCommand>(
        this TCommand command,
        Func<ParseResult, string, string> format,
        Func<ParseResult, string, bool, string>? json = null)
        where TCommand : Command
    {
        Formats.AddOrUpdate(command, new ErrorFormat(format, json));
        return command;
    }

    /// <summary>The exit code of a command the caller canceled, 128 plus SIGINT's 2, as shells use.</summary>
    internal const int CanceledExitCode = 130;

    /// <summary>Whether <paramref name="exception"/> is an expected failure the boundary reports.</summary>
    internal static bool IsExpected(Exception exception) =>
        exception is (InvalidOperationException and not ObjectDisposedException)
            or InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or MsalException
            or MsalCachePersistenceException
            or HttpRequestException;

    /// <summary>
    /// Writes <paramref name="exception"/> as the command declares, as rows or its JSON document,
    /// and returns exit code 1.
    /// </summary>
    internal static int Report(ParseResult parseResult, Exception exception)
    {
        TelemetryRecorder.RecordError(exception);

        // Line breaks are kept, written as the platform's, and any other control character removed.
        var message = TerminalText.Message(NetworkErrors.Describe(exception));
        if (Formats.TryGetValue(parseResult.CommandResult.Command, out var declared))
        {
            if (declared.Json is { } json)
            {
                using var output = Terminal.ErrorWriter.UseFormat(OutputOptions.FormatOf(parseResult));
                if (Terminal.ErrorWriter.TryWriteJson(Console.Error, compact => json(parseResult, message, compact)))
                {
                    return 1;
                }
            }

            message = declared.Format(parseResult, message);
        }

        Terminal.ErrorWriter.WriteRows(
            [
                .. Terminal.ErrorWriter.MessageRows(message),
                .. Commands.XboxPartnerCommandSupport.CorrelationRow(Commands.XboxPartnerCommandSupport.CorrelationIdOf(exception)),
            ],
            Console.Error);
        return 1;
    }

    /// <summary>
    /// Has every command action under <paramref name="root"/> prepare the invocation's
    /// dependencies first, and report expected failures through the boundary. Help actions are
    /// left alone, so Help never depends on configuration or sign-in.
    /// </summary>
    internal static void Install(Command root)
    {
        if (root.Action is { } action and not (PreparingAction or HelpAction or CommandHelpAction or HelpRenderingAction))
        {
            root.Action = new PreparingAction(action);
        }

        foreach (var subcommand in root.Subcommands)
        {
            Install(subcommand);
        }
    }

    /// <summary>
    /// Runs a command's own action after the invocation is prepared, which <c>Program.Main</c> has
    /// usually done already, reporting expected failures from either.
    /// </summary>
    internal sealed class PreparingAction(CommandLineAction inner) : AsynchronousCommandLineAction
    {
        public override async Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default)
        {
            try
            {
                using var errors = Terminal.ErrorWriter.UseFormat(OutputOptions.FormatOf(parseResult));
                Program.Prepare(parseResult);
                var exitCode = inner switch
                {
                    AsynchronousCommandLineAction asynchronous =>
                        await asynchronous.InvokeAsync(parseResult, cancellationToken),
                    SynchronousCommandLineAction synchronous => synchronous.Invoke(parseResult),
                    _ => throw new UnreachableException($"Unsupported action type {inner.GetType()}."),
                };

                // Commands that report their own cancellation return 1 or 3 rather than 130, so the
                // token, not the exit code, says the user stopped the command.
                if (exitCode != 0 && cancellationToken.IsCancellationRequested)
                {
                    TelemetryRecorder.SetError(TelemetryErrorTypes.Cancelled);
                }

                return exitCode;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return CanceledExitCode;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                return Report(parseResult, exception);
            }
        }
    }
}
