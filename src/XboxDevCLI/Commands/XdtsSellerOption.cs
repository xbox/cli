// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using XboxDevCLI.Services;

namespace XboxDevCLI.Commands;

/// <param name="announcedByCommand">
/// Whether the command names the seller and where it came from in its own row, rather than in a
/// <c>Context</c> row of the resolver's.
/// </param>
internal sealed class XdtsSellerOption(bool announcedByCommand = false)
{
    private readonly Option<long?> _sellerIdOption = CreatePositiveLongOption(
        "--seller-id",
        "Partner Center seller ID.")
        .AsContextValue(ContextEndpoint.XboxPartner, announcedByCommand: announcedByCommand);

    public void AddTo(Command command) => command.Options.Add(_sellerIdOption);

    /// <summary>
    /// The seller: <c>--seller-id</c>, which <see cref="ContextResolver"/> fills in from
    /// <c>XBOX_SELLER_ID</c> or saved context, or <c>null</c>, for the developer's only seller.
    /// </summary>
    public long? GetSellerId(ParseResult parseResult) => parseResult.GetValue(_sellerIdOption);

    /// <summary>
    /// Where the seller came from, such as <c>XBOX_SELLER_ID</c> or <c>saved context</c>, for a
    /// command that announces it, or <c>null</c> when it came from the command line.
    /// </summary>
    public string? GetSource(ParseResult parseResult) => ContextResolver.GetDeferredOrigin(parseResult, _sellerIdOption);

    private static Option<long?> CreatePositiveLongOption(string name, string description)
    {
        var option = new Option<long?>(name)
        {
            Description = description,
            HelpName = "id",
        };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0
                && long.TryParse(result.Tokens[0].Value, out long sellerId)
                && sellerId <= 0)
            {
                result.AddError($"{name} must be a positive numeric value.");
            }
        });
        return option;
    }
}
