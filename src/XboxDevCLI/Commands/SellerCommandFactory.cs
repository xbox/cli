// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class SellerCommandFactory
{
    public static Command Create() =>
        Create(clientFactory: null);

    internal static Command Create(Func<IConfiguration, IXboxPartnerClient>? clientFactory)
    {
        var command = new Command(
            "seller",
            "List the Partner Center sellers available to the signed-in developer");
        command.Subcommands.Add(CreateListCommand(clientFactory));
        return command.Requires(CommandRequirement.Authentication).Calls(ServiceEndpoints.XboxPartner);
    }

    private static Command CreateListCommand(
        Func<IConfiguration, IXboxPartnerClient>? clientFactory)
    {
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("list", "List the Partner Center sellers the signed-in developer belongs to");
        command.Options.Add(baseUrlOption);
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output: "A row for each seller: its name and seller ID. --output json writes a sellers array, each with "
                + "its sellerId and name.",
            Examples:
            [
                new("List your sellers", "xbox seller list"),
                new("List your sellers as a table", "xbox seller list --output table"),
            ],
            Table: XboxPartnerCommandSupport.SellerTableView,
            Terminal: XboxPartnerCommandSupport.SellerTerminalView));

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            ListAsync(parseResult, baseUrlOption, clientFactory, cancellationToken));
        return command;
    }

    private static async Task<int> ListAsync(
        ParseResult parseResult,
        Option<string?> baseUrlOption,
        Func<IConfiguration, IXboxPartnerClient>? clientFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            var configuration = Program.GetConfiguration(parseResult);
            var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(
                parseResult,
                baseUrlOption,
                configuration);
            using var client = clientFactory is null
                ? new XboxPartnerClient(configuration, authenticationService: Program.GetAuthentication(parseResult))
                : clientFactory(configuration);
            var result = await client.GetSellersAsync(baseUrl, cancellationToken);
            XboxPartnerCommandSupport.WriteSellerOutput(result.ResponseBody, parseResult);
            if (HasNoSellers(result.ResponseBody))
            {
                ErrorWriter.WriteRows(XboxPartnerCommandSupport.NoSellerRows(failed: false), Console.Error);
            }

            return 0;
        }
        catch (XboxPartnerApiException exception)
        {
            XboxPartnerCommandSupport.WriteGatewayError(
                exception,
                parseResult);
            return 1;
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            return XboxPartnerCommandSupport.WriteLocalError(
                new TimeoutException("The request timed out.", exception));
        }
    }

    private static bool HasNoSellers(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("sellers", out var sellers)
            && sellers.ValueKind == JsonValueKind.Array
            && sellers.GetArrayLength() == 0;
    }
}
