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

internal static partial class TestAccountCommandFactory
{
    private static readonly JsonSerializerOptions LookupJsonOptions = new(JsonSerializerDefaults.Web);

    private static Command CreateLookupCommand()
    {
        var sellerOption = new XdtsSellerOption();
        var accountArgument = new Argument<TestAccountKey>("email-or-xuid")
        {
            Description = $"The account's email, such as ABCD-tester00000@{TestAccountLookup.Domain}, or its XUID, such as 2814600000000001.",
            CustomParser = result =>
            {
                string? problem = TestAccountLookup.TryParseKey(result.Tokens[0].Value, out var parsed);
                if (problem is not null)
                {
                    result.AddError(problem);
                }

                return parsed!;
            },
        };

        var command = new Command("get", "Show which XBOX test account batch holds an account and whether its access expired");
        command.WithMetadata(XboxPartnerCommandSupport.ReadOnlyMetadata(
            output:
                "The account's gamertag, email, and XUID, its batch, and whether its access has expired. " +
                "--output json writes its account, batch, expired, and expiredOn. expired is true once the batch's " +
                "sandbox access has ended.",
            examples:
            [
                new("Look up an account by its email", $"xbox test-account get ABCD-tester00000@{TestAccountLookup.Domain}"),
                new("Look up an account by its XUID, as a table", "xbox test-account get 2814600000000001 --output table"),
            ],
            table: XboxPartnerCommandSupport.TestAccountLookupView,
            terminal: TestAccountTerminalViews.Lookup));
        command.Arguments.Add(accountArgument);
        sellerOption.AddTo(command);
        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var key = parseResult.GetValue(accountArgument)!;
            return InvokeAsync(
                parseResult,
                sellerOption,
                $"Finding the test account batch for {key.Display} using the signed in Entra ID token",
                (client, sellerId, stdout, stderr, output, token) =>
                    RunLookupAsync(client, sellerId, key, parseResult, output, stdout, stderr, token),
                cancellationToken);
        });
        return command;
    }

    internal static async Task<int> RunLookupAsync(
        XboxPartnerClient client,
        long? sellerId,
        TestAccountKey key,
        ParseResult parseResult,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        TestAccountLookupOutcome outcome;
        try
        {
            outcome = await TestAccountLookup.FindAsync(
                client,
                sellerId,
                key,
                Dependencies.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (XboxPartnerApiException ex)
        {
            WriteFailure(stderr, FormatError(
                ex,
                DescribeFailure(ex.StatusCode, ex.ResponseBody, TestAccountRequest.Lookup)));
            return 1;
        }
        catch (XboxPartnerResponseException ex)
        {
            WriteFailure(stderr, $"Request failed: {TerminalText.Message(ex.Message)}", correlationId: ex.CorrelationId);
            return 1;
        }

        string account = key.Display;
        string withTemplate = key.Email is null ? string.Empty : " with this email template";
        if (outcome.Matches.Count == 0)
        {
            if (outcome.CandidateCount > outcome.BatchesRead)
            {
                var commands = new RecoveryCommands(parseResult, sellerId);
                ErrorWriter.WriteMessage(
                    $"{account} was not found in the newest {outcome.BatchesRead} of " +
                    $"{outcome.CandidateCount} batches{withTemplate}; the older ones were not searched.",
                    stderr);
                Steps(stderr).Note(string.Join(
                    Environment.NewLine,
                    $"List the batches, then inspect the older ones{(key.Email is null ? string.Empty : " with this template")}:",
                    "  " + commands.Build("batch", "list"),
                    "  " + commands.Template("batch", "get", RecoveryCommands.BatchIdPlaceholder)));
            }
            else
            {
                ErrorWriter.WriteMessage(
                    $"{account} was not found among the batches this seller can list. " +
                    "Batches created by other developers may not be listed; check --seller-id.",
                    stderr);
            }

            return 1;
        }

        if (outcome.CandidateCount > outcome.BatchesRead)
        {
            ErrorWriter.WriteWarning(
                $"Only the newest {outcome.BatchesRead} of {outcome.CandidateCount} batches{withTemplate} " +
                "were searched.",
                stderr);
        }

        if (outcome.Matches.Count > 1)
        {
            var commands = new RecoveryCommands(parseResult, sellerId);
            ErrorWriter.WriteMessage($"{account} appears in more than one batch.", stderr);
            Steps(stderr).Note(string.Join(
                Environment.NewLine,
                [
                    "Inspect each with:",
                    .. outcome.Matches.Select(match => "  " + commands.Build(
                        "batch",
                        "get",
                        match.Batch.Id.ToString(CultureInfo.InvariantCulture))),
                ]));

            return 1;
        }

        if (outcome.Matches[0].Account.IsDeleted)
        {
            ErrorWriter.WriteWarning($"{account} is deleted; its batch still lists it.", stderr);
        }

        string json = JsonSerializer.Serialize(outcome.Matches[0], LookupJsonOptions);
        return await RunAsync(
            () => Task.FromResult(json),
            XboxPartnerTableFormatter.FormatTestAccountLookup,
            _ => null,
            output,
            stdout,
            stderr,
            cancellationToken).ConfigureAwait(false);
    }
}
