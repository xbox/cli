// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static partial class AudienceCommandFactory
{
    /// <summary>The longest name an access code request can have.</summary>
    internal const int MaxCodeRequestNameLength = 100;

    private const string NoCodesRequested = "no codes were requested";

    private static Command CreateAccessCodeCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var accessCode = new Command(
            "access-code", "Request, list, and download the Playtest access codes of an audience")
        {
            CreateRequestCodesCommand(clientFactory, dependencies),
            CreateListCodeRequestsCommand(clientFactory),
            CreateDownloadCodesCommand(clientFactory),
        };
        return accessCode;
    }

    private static Option<string> CreateCodeAudienceIdOption()
    {
        var audienceId = new Option<string>("--audience-id")
        {
            HelpName = "id",
            Description = "Audience ID, a GUID as audience list writes it.",
            Required = true,
        };
        audienceId.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && !XboxPartnerClient.IsAudienceId(result.Tokens[0].Value))
            {
                result.AddError($"Invalid --audience-id '{XboxPartnerCommandSupport.ForTerminal(result.Tokens[0].Value)}': it must be a Playtest audience GUID, such as 11111111-2222-3333-4444-555555555555.");
            }
        });
        return audienceId;
    }

    private static Option<int> CreateQuantityOption()
    {
        var quantity = new Option<int>("--quantity")
        {
            HelpName = "count",
            Description = "How many codes to request, up to the audience's remaining allowance and the per-request "
                + "limit; access-code list shows both.",
            Required = true,
        };
        quantity.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && (!int.TryParse(result.Tokens[0].Value, out var value) || value < 1))
            {
                result.AddError("Invalid --quantity: it must be a whole number of at least 1.");
            }
        });
        return quantity;
    }

    private static Option<string> CreateCodeRequestNameOption()
    {
        var name = new Option<string>("--name")
        {
            HelpName = "text",
            Description = $"A name for the request, to find it later, up to {MaxCodeRequestNameLength} characters after trimming spaces.",
            Required = true,
        };
        name.Validators.Add(result =>
        {
            if (result.Tokens.Count == 0)
            {
                return;
            }

            var value = result.Tokens[0].Value.Trim();
            if (value.Length == 0)
            {
                result.AddError("Invalid --name: it can't be empty.");
            }
            else if (value.Length > MaxCodeRequestNameLength)
            {
                result.AddError($"Invalid --name: it can't be longer than {MaxCodeRequestNameLength} characters.");
            }
            else if (value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            {
                result.AddError("Invalid --name: it can't have a line break, a tab, or another control or formatting character.");
            }
        });
        return name;
    }

    private static Argument<string> CreateRequestIdArgument()
    {
        var requestId = new Argument<string>("request-id")
        {
            Description = "ID of a code request, a GUID as access-code list writes it.",
        };
        requestId.Validators.Add(argument =>
        {
            if (argument.Tokens.Count > 0 && !XboxPartnerClient.IsAudienceId(argument.Tokens[0].Value))
            {
                argument.AddError($"Invalid request ID '{XboxPartnerCommandSupport.ForTerminal(argument.Tokens[0].Value)}': it must be a GUID, such as 11111111-2222-3333-4444-555555555555.");
            }
        });
        return requestId;
    }

    private static Command CreateRequestCodesCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var audienceId = CreateCodeAudienceIdOption();
        var quantity = CreateQuantityOption();
        var name = CreateCodeRequestNameOption();
        var idempotencyKey = XboxPartnerCommandSupport.CreateIdempotencyKeyOption("request", "request");
        var confirm = CreateConfirmOption("Request without asking first.");
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("request", "Request Playtest access codes for an audience")
        {
            audienceId, quantity, name, idempotencyKey, confirm, seller, baseUrl,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var id = XboxPartnerClient.NormalizeAudienceId(result.GetValue(audienceId)!);
                    var count = result.GetValue(quantity);
                    var requestName = result.GetValue(name)!.Trim();
                    if (!await ChangeSteps.ConfirmAsync(
                        IsConfirmed(result, confirm),
                        dependencies.Prompt,
                        [StatusRow.Done("Audience", Line.Plain(id).In(StyleNames.GridValueSubject))],
                        ChangeSteps.Question($"Request {CountCodes(count)} as", requestName),
                        "No codes were requested.",
                        cancellationToken))
                    {
                        return 1;
                    }

                    // A new key per invocation unless --idempotency-key repeats one. The request is never retried.
                    var key = result.GetValue(idempotencyKey)?.Trim() ?? Guid.NewGuid().ToString();
                    var retry = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result,
                        $"audience access-code request --audience-id {id} --quantity {count} "
                            + $"--name {ShellQuoting.Quote(requestName)} --idempotency-key {ShellQuoting.Quote(key)}",
                        sellerId);
                    var list = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result, $"audience access-code list --audience-id {id}", sellerId);
                    return await WriteAsync(
                        result,
                        "Requesting access codes",
                        NoCodesRequested,
                        "The code request was interrupted or its response could not be verified; it is unknown whether "
                            + $"the codes were requested for audience {id}.",
                        [
                            $"To retry without ordering the codes twice, send the same idempotency key: {retry}",
                            $"To check what was requested first: {list}",
                        ],
                        (correlationId, onSending) => client.RequestAccessCodesAsync(
                            url, sellerId, id, count, requestName, key, correlationId, cancellationToken, onSending),
                        cancellationToken,
                        describe: exception => DescribeCodesNotRequested(exception, list),
                        written: WarnUnlessReady);
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Stage: CommandStage.Experimental,
            Details:
                "Codes can't be returned, so they count against the audience's allowance even if you never " +
                "download them. Needs Partner Center's customer groups Write permission for the seller.",
            Output:
                "The request's name, ID, number of codes, and status. --output json writes the request. stderr " +
                "explains a status other than Ready, and gives a retry command if the outcome is unknown.",
            Examples:
            [
                new("Request 50 codes", "xbox audience access-code request --audience-id 11111111-2222-3333-4444-555555555555 --quantity 50 --name \"Nod Arena alpha\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Requested, and the codes are Ready to download."),
                new(1, "Not requested: the request was rejected, or nothing was sent."),
                new(2, "Requested, but the request isn't Ready, so it has no codes to download."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command that retries it safely."),
            ],
            Terminal: TerminalView.Outcome(
                context => StatusRow.Outcome("Requested", Text(context.Payload, "name")),
                context =>
                [
                    StatusRow.Field("Request ID", Text(context.Payload, "requestId")),
                    StatusRow.Field("Codes", Text(context.Payload, "quantity")),
                    StatusRow.Field("Status", Text(context.Payload, "status")),
                ])));
    }

    /// <summary>
    /// Explains a request that isn't <c>Ready</c>, which has no codes to download, and returns the exit code
    /// for it.
    /// </summary>
    private static int WarnUnlessReady(JsonObject request)
    {
        var status = request["status"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        if (status == "Ready")
        {
            return 0;
        }

        ErrorWriter.WriteWarning(
            $"The request is {XboxPartnerCommandSupport.ForTerminal(status ?? "missing a status")}, not Ready, so it "
                + "has no codes to download, and won't get any later. Its codes still count against the audience's "
                + "allowance.",
            Console.Error);
        return 2;
    }

    private static Command CreateListCodeRequestsCommand(Func<IConfiguration, XboxPartnerClient>? clientFactory)
    {
        var audienceId = CreateCodeAudienceIdOption();
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("list", "List an audience's access code requests and how many codes it can still request")
        {
            audienceId, seller, baseUrl,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var id = result.GetValue(audienceId)!;
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Listing access code requests of audience {XboxPartnerCommandSupport.ForTerminal(id)} " +
                            $"for seller {XboxPartnerCommandSupport.ForTerminal(sellerId)}.");
                    JsonObject list;
                    using (RequestProgress.Start("Reading access code requests"))
                    {
                        list = await client.ListAccessCodeRequestsAsync(url, sellerId, id, cancellationToken);
                    }

                    Write(list, OutputOptions.From(result));
                    return 0;
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "How many more codes the audience can request and the most one request can ask for, then a row for " +
                "each request: its name, status, number of codes, and ID. --output json writes the requests, " +
                "remainingCodeAllowance, and maxCodesPerRequest.",
            Examples:
            [
                new("List an audience's code requests", "xbox audience access-code list --audience-id 11111111-2222-3333-4444-555555555555"),
            ],
            Terminal: TerminalView.Rows(context =>
                [
                    StatusRow.Field("Codes left", Text(context.Payload, "remainingCodeAllowance")),
                    StatusRow.Field("Most per request", Text(context.Payload, "maxCodesPerRequest")),
                    .. CodeRequestRows(context.Payload),
                ])));
    }

    private static Command CreateDownloadCodesCommand(Func<IConfiguration, XboxPartnerClient>? clientFactory)
    {
        var requestId = CreateRequestIdArgument();
        var audienceId = CreateCodeAudienceIdOption();
        var codesOnly = new Option<bool>("--codes-only")
        {
            Description = "Write only the codes, one per line. Can't be combined with --output.",
        };
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("download", "Download the codes of a Ready access code request")
        {
            requestId, audienceId, codesOnly, seller, baseUrl,
        };
        command.Validators.Add(commandResult =>
        {
            if (commandResult.GetFlag(codesOnly) && commandResult.GetResult(Program.OutputOption) is { Implicit: false })
            {
                commandResult.AddError("--codes-only can't be combined with --output: it writes one code per line. Remove --output, or drop --codes-only to get the request as JSON.");
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var id = XboxPartnerClient.NormalizeAudienceId(result.GetValue(audienceId)!);
                    var request = result.GetValue(requestId)!;
                    Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                        () => $"Downloading the codes of request {XboxPartnerCommandSupport.ForTerminal(request)} " +
                            $"for seller {XboxPartnerCommandSupport.ForTerminal(sellerId)}.");
                    JsonObject codes;
                    try
                    {
                        using (RequestProgress.Start("Downloading access codes"))
                        {
                            codes = await client.DownloadAccessCodesAsync(url, sellerId, id, request, cancellationToken);
                        }
                    }
                    catch (XboxPartnerApiException exception) when (exception.StatusCode == HttpStatusCode.Conflict
                        && TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == "access_code_request_not_ready")
                    {
                        var list = XboxPartnerCommandSupport.BuildRecoveryCommand(
                            result, $"audience access-code list --audience-id {id}", sellerId);
                        XboxPartnerCommandSupport.WriteGatewayError(
                            exception, result,
                            $"The request isn't Ready, so nothing was downloaded. To see its status, run: {list}",
                            exception.CorrelationId);
                        return 1;
                    }

                    if (result.GetValue(codesOnly))
                    {
                        foreach (var code in codes["codes"]?.AsArray() ?? [])
                        {
                            Console.Out.WriteLine(code?.ToString());
                        }

                        return 0;
                    }

                    Write(codes, OutputOptions.From(result));
                    return 0;
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output:
                "The request's ID and how many codes it has, without the codes. --codes-only writes the codes, one " +
                "per line, and JSON output, from --output or XBOX_OUTPUT, writes them in a codes array. Each code is a secret that lets the first " +
                "player who redeems it join the audience, and stays valid until then.",
            Examples:
            [
                new("Write a request's codes, one per line", "xbox audience access-code download 22222222-3333-4444-5555-666666666666 --audience-id 11111111-2222-3333-4444-555555555555 --codes-only"),
            ],
            Terminal: TerminalView.Rows(context =>
                [
                    StatusRow.Field("Request ID", Text(context.Payload, "requestId")),
                    StatusRow.Field(
                        "Codes",
                        TerminalValues.Read(context.Payload, "codes") is { ValueKind: JsonValueKind.Array } codes
                            ? TerminalValues.Count(codes.GetArrayLength(), "code")
                            : TerminalValues.Missing,
                        "Shown with --codes-only or --output json"),
                ])));
    }

    // A row for each request: its name, status, number of codes, and ID.
    private static IEnumerable<StatusRow> CodeRequestRows(JsonElement list)
    {
        if (TerminalValues.Read(list, "requests") is not { ValueKind: JsonValueKind.Array } requests)
        {
            yield break;
        }

        foreach (var request in requests.EnumerateArray())
        {
            yield return StatusRow.Field(
                "Request",
                Line.Join(
                [
                    TerminalValues.Text(request, "name"),
                    TerminalValues.Text(request, "status"),
                    TerminalValues.Count(
                        TerminalValues.Read(request, "quantity") is { ValueKind: JsonValueKind.Number } quantity
                            && quantity.TryGetInt32(out var count) ? count : 0,
                        "code"),
                    TerminalValues.Text(request, "requestId"),
                ]));
        }
    }

    private static string CountCodes(int count) => count == 1 ? "1 code" : $"{count} codes";

    /// <summary>
    /// The explanation of a failure only an access code request can meet, or that it words differently from an
    /// audience write, or null to explain it as an audience write. <paramref name="listCommand"/> lists the
    /// audience's requests.
    /// </summary>
    private static string? DescribeCodesNotRequested(XboxPartnerApiException exception, string listCommand) =>
        ((int)exception.StatusCode, TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code")) switch
        {
            (409, "access_code_allowance_exceeded") =>
                "The request is more than the audience or the seller can still request, so no codes were requested. "
                + $"To see how many are left, run: {listCommand}",
            (409 or 503, "access_codes_unavailable") =>
                "Access codes aren't available right now, so none were requested. Try again later.",
            (403, "audience_write_forbidden" or "playtest_access_not_enabled") =>
                "Playtests aren't enabled for this seller, or access codes aren't available for it, so no codes "
                + "were requested.",
            (404, "audience_not_found") =>
                "This seller has no audience with that ID, so no codes were requested.",
            (400 or 409 or 422, "audience_write_rejected") =>
                "Partner Center rejected the request, so no codes were requested.",
            (502, "downstream_authentication_failed") =>
                "Partner Center refused the request, so no codes were requested.",
            (422, "idempotency_key_reused") =>
                "That idempotency key was already used for a different request, so no codes were requested. "
                + "Use a new key.",
            (429, "downstream_throttled") =>
                $"The request was throttled, so no codes were requested. {XboxPartnerErrorGuidance.DescribeRetry(exception)}",
            _ => null,
        };
}
