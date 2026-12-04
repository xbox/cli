// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace XboxDevCLI.Commands;

/// <summary>A relying party claim Partner Center names: its short name, its name, and its claim type URI.</summary>
internal sealed record RelyingPartyClaim(string ShortName, string Name, string Uri, bool Mandatory = false);

/// <summary>
/// The relying party claims Partner Center names, by short name. Parsing, completion, and Help read them from here,
/// and a unit test checks the relying party docs page against them, so they're listed nowhere else.
/// </summary>
internal static class RelyingPartyClaims
{
    private const string Schemas = "http://schemas.microsoft.com/xbox/";

    /// <summary>The claims, in the order Help lists them: the ones you choose, then the ones every relying party carries.</summary>
    public static readonly IReadOnlyList<RelyingPartyClaim> All =
    [
        new("dlt", "Delegation token", Schemas + "2011/07/claims/delegationtoken"),
        new("ddm", "Device debug", Schemas + "2012/11/claims/device/debug"),
        new("dty", "Device type", Schemas + "2011/07/claims/device/type"),
        new("gtg", "Gamertag", Schemas + "2011/07/claims/user/gamertag"),
        new("prv", "Privileges", Schemas + "2011/07/claims/user/privileges"),
        new("sbx", "Sandbox ID", Schemas + "2013/05/claims/sandbox/id"),
        new("tid", "Title ID", Schemas + "2011/07/claims/title/id"),
        new("ptx", "Partner XBOX user ID", Schemas + "2011/07/claims/user/pxuid"),
        new("pdi", "Partner device ID", Schemas + "2011/07/claims/device/pdid"),
        new("did", "Device ID", Schemas + "2011/07/claims/device/id"),
        new("xid", "XBOX user ID", Schemas + "2011/07/claims/user/xuid"),
        new("upi", "User Pairwise ID", Schemas + "2013/03/claims/user/pwid"),
        new("agg", "Age group", Schemas + "2011/07/claims/user/agegroup", Mandatory: true),
        new("dtt", "Device test", Schemas + "2013/03/claims/device/test", Mandatory: true),
        new("cnf", "Proof key", Schemas + "2013/03/claims/proofkey", Mandatory: true),
        new("ugs", "User guest", Schemas + "2013/06/claims/user/guest", Mandatory: true),
        new("uhs", "User hash", Schemas + "2013/03/claims/user/hash", Mandatory: true),
        new("uts", "User test", Schemas + "2013/04/claims/user/test", Mandatory: true),
    ];

    private static readonly Dictionary<string, RelyingPartyClaim> ByShortName =
        All.ToDictionary(claim => claim.ShortName, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyDictionary<string, RelyingPartyClaim> ByUri = All.ToDictionary(claim => claim.Uri, StringComparer.Ordinal);

    /// <summary>The short names of the claims you choose, which Help lists and completion offers.</summary>
    public static readonly string[] ChoosableShortNames = [.. All.Where(claim => !claim.Mandatory).Select(claim => claim.ShortName)];

    public static RelyingPartyClaim Named(string shortName) => ByShortName[shortName];

    /// <summary>The claim type URI of a short name, or a URI as given; null for anything else.</summary>
    public static string? Resolve(string value)
    {
        string trimmed = value.Trim();
        return ByShortName.TryGetValue(trimmed, out var claim) ? claim.Uri
            : System.Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !uri.IsFile ? trimmed
            : null;
    }

    /// <summary>The claim every relying party carries that a claim type URI names, if it names one.</summary>
    public static RelyingPartyClaim? Mandatory(string uri) =>
        ByUri.TryGetValue(uri, out var claim) && claim.Mandatory ? claim : null;
}
