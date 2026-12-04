// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// What <c>xbox xbl binding</c>, <c>global-storage</c>, <c>relying-party</c>, <c>business-partner</c>, and
/// <c>web-service</c> share: each reads or changes something a seller owns.
/// </summary>
internal static class XboxLiveCommandSupport
{
    /// <summary>How a write's messages name it.</summary>
    /// <param name="Activity">The write in progress, such as "Creating relying party rp://api.nodpublishers.com/".</param>
    /// <param name="NotDone">What didn't happen when it wasn't sent, such as "no relying party was created".</param>
    /// <param name="Unknown">
    /// What's unknown when its outcome is, such as "whether relying party rp://api.nodpublishers.com/ was created".
    /// </param>
    /// <param name="Check">The command that checks it then, and whether to run the write again.</param>
    internal sealed record Change(string Activity, string NotDone, string Unknown, string Check);

    public static Option<bool> CreateConfirmOption(string description) =>
        new("--confirm", "--yes", "-y") { Description = description };

    public static bool IsConfirmed(ParseResult result, Option<bool> confirm) =>
        result.GetResult(confirm) is { Implicit: false }
            ? result.GetValue(confirm)
            : result.GetValue(Program.ConfirmOption);

    /// <summary>Refuses a value that isn't a GUID, with the message <paramref name="error"/> makes of it.</summary>
    public static Action<SymbolResult> ValidateGuid(Func<string, string> error) => result =>
    {
        if (result.Tokens.Count > 0 && !Guid.TryParse(result.Tokens[0].Value, out _))
        {
            result.AddError(error(result.Tokens[0].Value));
        }
    };

    /// <summary>
    /// Runs <paramref name="action"/> with a client and the seller. The service's failures, and a request timeout,
    /// are written to stderr; everything else, including the caller's cancellation, reaches the shared boundary.
    /// </summary>
    public static Task<int> RunAsync(
        ParseResult result,
        XdtsSellerOption seller,
        Func<XboxPartnerClient, long?, Task<int>> action,
        CancellationToken cancellationToken) =>
        RunAsync(result, () => Task.FromResult(seller.GetSellerId(result)), action, cancellationToken);

    /// <summary>
    /// Runs <paramref name="action"/> with a client and what <paramref name="select"/> returns, such as the seller,
    /// and reports failures as the other overload does. <paramref name="select"/> runs before the client is made.
    /// </summary>
    public static async Task<int> RunAsync<T>(
        ParseResult result,
        Func<Task<T>> select,
        Func<XboxPartnerClient, T, Task<int>> action,
        CancellationToken cancellationToken)
    {
        var configuration = Program.GetConfiguration(result);
        _ = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);
        T selection = await select();
        using var client = Program.XboxPartnerClientFactory is null
            ? new XboxPartnerClient(configuration, authenticationService: Program.GetAuthentication(result))
            : Program.XboxPartnerClientFactory(configuration);
        try
        {
            return await action(client, selection);
        }
        catch (Exception exception) when (exception is XboxPartnerApiException or XboxPartnerResponseException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            XboxPartnerCommandSupport.WriteUncertainCause(exception, Console.Error, cancellationToken);
            return 1;
        }
    }

    /// <summary>
    /// Writes a response as the command's terminal view, as the service sent it, or as the command's table: one
    /// record, or a bare array of them. The terminal view of a change shows <paramref name="elapsed"/>, how long
    /// it took.
    /// </summary>
    public static void Write(ParseResult result, string body, TimeSpan? elapsed = null)
    {
        var output = OutputOptions.From(result);
        if (output.IsTerminal)
        {
            ResultWriter.Write(body, output, Console.Out, Console.Error, envelope: false, elapsed: elapsed);
            return;
        }

        if (output.TableView is { } view)
        {
            using var document = JsonDocument.Parse(body);
            Console.WriteLine(view.IsRecord
                ? TableFormatter.Format(document.RootElement, view)
                : TableFormatter.FormatCollection(document.RootElement, view));
            return;
        }

        Console.WriteLine(PlayFabApiClient.FormatJson(body, output.IsCompact));
    }

    /// <summary>Runs <paramref name="read"/>, showing <paramref name="activity"/> while it waits, and writes what it read.</summary>
    public static Task<int> ReadAsync(
        ParseResult result,
        XdtsSellerOption seller,
        string activity,
        Func<XboxPartnerClient, long?, Task<string>> read,
        CancellationToken cancellationToken) =>
        RunAsync(result, seller, async (client, sellerId) =>
        {
            string body;
            using (RequestProgress.Start(activity))
            {
                body = await read(client, sellerId);
            }

            Write(result, body);
            return 0;
        }, cancellationToken);

    /// <summary>
    /// Asks <paramref name="confirm"/> first when there is one, then sends one write, and writes its result, what
    /// <paramref name="done"/> says about it, and what <paramref name="next"/> says to run next. A failure after it
    /// was sent, other than a refusal (4xx other than 408), leaves its outcome unknown: exit 3, with the command that
    /// checks it. A name resolution or TLS failure means it never left the machine: exit 1.
    /// <paramref name="explain"/> returns what to add to a failure it knows, which then exits 1 whatever its status.
    /// </summary>
    public static async Task<int> ChangeAsync<T>(
        ParseResult result,
        Change change,
        Func<string, Action, Task<XboxPartnerOperationResult<T>>> send,
        Func<T, string> done,
        CancellationToken cancellationToken,
        Func<Task<bool>>? confirm = null,
        Func<XboxPartnerApiException, string?>? explain = null,
        ChangeSteps.NextStep? next = null)
    {
        string correlationId = Guid.NewGuid().ToString();
        var sent = false;
        XboxPartnerOperationResult<T> changed;
        // Outside the try: Ctrl+C at the prompt is a quiet 130, like every other prompt.
        if (confirm is not null && !await confirm())
        {
            return 1;
        }

        try
        {
            Program.WriteVerbose(
                result.GetValue(Program.VerboseOption), () => $"{change.Activity} with correlation ID {correlationId}.");
            using (RequestProgress.Start(change.Activity))
            {
                changed = await send(correlationId, () => sent = true);
            }
        }
        catch (OperationCanceledException) when (!sent && cancellationToken.IsCancellationRequested)
        {
            StepLog.Start().Note($"Canceled before the request was sent, so {change.NotDone}.");
            return 1;
        }
        catch (XboxPartnerApiException exception) when (explain?.Invoke(exception) is { } explanation)
        {
            XboxPartnerCommandSupport.WriteProblem(
                XboxPartnerCommandErrorFormatter.Format(exception, compact: true, explanation), Console.Error);
            return 1;
        }
        // The write is the command's last request, so a name resolution or TLS failure proves the write never left the
        // machine.
        catch (HttpRequestException exception) when (XboxPartnerClient.NeverReachedService(exception))
        {
            XboxPartnerCommandSupport.WriteError(
                $"Request failed: {TerminalText.SingleLine(exception.Message).TrimEnd('.')}. The request didn't reach "
                + $"the service, so {change.NotDone}.");
            return 1;
        }
        catch (Exception exception) when (sent && XboxPartnerCommandSupport.IsUncertainSubmission(exception))
        {
            XboxPartnerCommandSupport.WriteUncertainCause(exception, Console.Error, cancellationToken, correlationId);
            var log = StepLog.Start();
            log.Write(StatusRow.Warning("Request", "Outcome unknown", $"It is unknown {change.Unknown}"));
            log.Note(change.Check);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }

        Write(result, changed.Body);
        WriteMessages(done(changed.Value), Console.Error);
        if (next is not null)
        {
            ChangeSteps.WriteNext(StepLog.Start(), next);
        }

        return 0;
    }

    /// <summary>
    /// Writes messages for people to stderr in the step style: a line that starts with <c>Warning:</c> as a
    /// warning, and any other as a note under the rows.
    /// </summary>
    private static void WriteMessages(string messages, TextWriter stderr)
    {
        var log = new StepLog(TerminalStream.For(stderr));
        foreach (string message in messages.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (message.StartsWith("Warning: ", StringComparison.Ordinal))
            {
                ErrorWriter.WriteWarning(message, stderr);
            }
            else
            {
                log.Note(message);
            }
        }
    }

    /// <summary>What to run after a write to the account draft: the command that publishes it.</summary>
    public static ChangeSteps.NextStep Saved(ParseResult result, long? sellerId) =>
        CommitDocumentsCommandFactory.DescribeSaved(
            RecoveryCommandArguments.Suffix(result), sellerId, scid: null, sandbox: null);

    /// <summary>
    /// A read-only command, with the caller's sign-in options and the seller. <paramref name="command"/>'s values
    /// must already be quoted.
    /// </summary>
    public static string CheckCommand(ParseResult result, long? sellerId, params string[] command) =>
        SellerCommand(result, sellerId, command);

    /// <summary>
    /// A command, with the caller's sign-in options and the seller. <paramref name="command"/>'s values must already
    /// be quoted.
    /// </summary>
    public static string SellerCommand(ParseResult result, long? sellerId, params string[] command)
    {
        var arguments = new List<string>(command);
        if (sellerId is { } seller)
        {
            arguments.AddRange(["--seller-id", seller.ToString(CultureInfo.InvariantCulture)]);
        }

        return RecoveryCommandArguments.Build(result, arguments);
    }

    /// <summary>"seller 1234567", or nothing when the service uses the developer's only seller.</summary>
    public static Line? Seller(long? sellerId) =>
        sellerId is { } seller ? $"seller {seller.ToString(CultureInfo.InvariantCulture)}" : null;

    public static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
