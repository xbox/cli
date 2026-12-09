// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Net;

namespace XboxDevCLI.Services;

internal static class XboxPartnerErrorGuidance
{
    /// <summary>The problem <c>code</c> of a 429 from the service's own per-user request limit.</summary>
    internal const string RateLimitedCode = "rate_limited";

    /// <summary>The cause of a <c>rate_limited</c> 429; <see cref="DescribeRetry"/> adds the wait.</summary>
    internal const string RateLimitedHint =
        "You sent too many requests in a short time. If a script runs these commands, slow it down.";

    /// <summary>
    /// The problem <c>code</c> of a 404 for a Store ID the seller has no game with, on the package and playtest routes,
    /// and for a Store ID whose product isn't a game, on the age ratings route.
    /// </summary>
    internal const string GameNotFoundCode = "game_not_found";

    /// <summary>
    /// The problem <c>code</c> of a 403 for a seller the signed-in account can't use: one it doesn't belong to, or,
    /// on some routes, one the service can't act in for it yet.
    /// </summary>
    internal const string SellerNotAuthorizedCode = "identity_override_not_authorized";

    /// <summary>The problem <c>code</c> of a 403 for a signed-in account that doesn't belong to any Partner Center seller.</summary>
    internal const string NoSellerCode = "partner_center_user_not_found";

    /// <summary>What's wrong when the signed-in account doesn't belong to a seller.</summary>
    internal const string NoSellerMessage = "Your account doesn't belong to a Partner Center seller.";

    /// <summary>The ways out when the signed-in account doesn't belong to a seller, one per line.</summary>
    internal static readonly string[] NoSellerHints =
    [
        "If you use Partner Center, sign in with that account.",
        "If your studio uses Partner Center, ask an owner or manager to add you.",
        "If you're new to XBOX development, sign up at https://developer.microsoft.com/games/partner/signup",
    ];

    /// <summary>
    /// Whether <paramref name="exception"/> is a refusal because the signed-in account doesn't belong to a seller:
    /// a 403 with <see cref="NoSellerCode"/>, or a 403 whose detail says it couldn't find a Partner Center user
    /// or that the account isn't authorized for any XBOX seller account.
    /// </summary>
    internal static bool IsNoSeller(XboxPartnerApiException exception)
    {
        if (exception.StatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }

        if (Commands.TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == NoSellerCode)
        {
            return true;
        }

        string? detail = Commands.TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "detail");
        return detail is not null
            && (detail.Contains(NoPartnerCenterUserDetail, StringComparison.OrdinalIgnoreCase)
                || detail.Contains(NoAuthorizedSellerDetail, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The words a service without <see cref="NoSellerCode"/> uses in its detail for the same refusal.</summary>
    private const string NoPartnerCenterUserDetail = "couldn't find a Partner Center user";

    /// <summary>
    /// The words of the 403 for an account that belongs to no seller. Its code, <c>xbox_seller_not_authorized</c>,
    /// is also used when Partner Center couldn't verify the account, so only the detail identifies it.
    /// </summary>
    private const string NoAuthorizedSellerDetail = "not authorized for an XBOX seller account";

    /// <summary>Whether <paramref name="exception"/> is a <c>game_not_found</c> rather than another 404.</summary>
    internal static bool IsGameNotFound(XboxPartnerApiException exception) =>
        exception.StatusCode == HttpStatusCode.NotFound
        && Commands.TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == GameNotFoundCode;

    /// <summary>
    /// Explains a <c>game_not_found</c>, naming the Store ID and seller the failed request sent: the game is
    /// the path segment after <c>games</c>, and the seller is the <c>sellerId</c> query parameter, which a
    /// package request leaves out when the service picks the developer's only seller.
    /// </summary>
    internal static string DescribeGameNotFound(Uri requestUri)
    {
        string[] segments = requestUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int games = Array.FindIndex(segments, segment => segment.Equals("games", StringComparison.OrdinalIgnoreCase));
        string game = games >= 0 && games + 1 < segments.Length
            ? $"Store ID {Uri.UnescapeDataString(segments[games + 1])}"
            : "that Store ID";
        string? sellerId = System.Web.HttpUtility.ParseQueryString(requestUri.Query)["sellerId"];
        string seller = string.IsNullOrWhiteSpace(sellerId) ? "your seller" : $"seller {sellerId}";
        return Output.TerminalText.SingleLine(
            $"No game with {game} was found for {seller}. Check --store-id and --seller-id.");
    }

    /// <summary>What to say about a failure, a part at a time.</summary>
    /// <param name="Diagnosis">What went wrong and what to do about it.</param>
    /// <param name="Status">The HTTP status, as in <c>HTTP 404 (Not Found)</c>.</param>
    /// <param name="BodyReadFailure">Why the response body couldn't be read, when it couldn't.</param>
    /// <param name="Detail">The service's own explanation, when it gave one.</param>
    internal sealed record Description(string Diagnosis, string Status, string? BodyReadFailure, string? Detail);

    internal static Description DescribeParts(XboxPartnerApiException exception, bool isAutomation)
    {
        // The detail is server-supplied text written to the terminal.
        var detail = Output.TerminalText.SingleLine(TryReadProblemDetail(exception.ResponseBody));
        if (string.IsNullOrWhiteSpace(detail))
        {
            detail = null;
        }
        var diagnosis = exception.StatusCode switch
        {
            HttpStatusCode.BadRequest =>
                "The request was rejected. Check the supplied input "
                + "and rerun with --verbose to see the full response.",
            HttpStatusCode.Unauthorized when isAutomation =>
                "Authentication failed for the service principal selected by "
                + $"{AutomationAuthenticationSettings.ModeVariable}. Check its credentials, or run "
                + $"'{CliIdentity.CommandName} auth status' to see the identity in use.",
            HttpStatusCode.Unauthorized =>
                $"Authentication failed. Run '{CliIdentity.CommandName} auth login' and retry.",
            HttpStatusCode.Forbidden when IsSellerRefusal(exception) =>
                DescribeSellerRefusal(exception),
            HttpStatusCode.Forbidden =>
                "The authenticated user or CLI application is not authorized for this request.",
            HttpStatusCode.Conflict =>
                "The request conflicts with existing state; the resource may already exist.",
            HttpStatusCode.NotFound when IsSellersRequest(exception.RequestUri) =>
                "The seller list could not be retrieved. If you set an endpoint override, "
                + "check XboxPartner:BaseUrl, XBOX_XBOXPARTNER__BASEURL, or --base-url.",
            HttpStatusCode.NotFound =>
                "The requested resource was not found. Check the IDs in the command.",
            HttpStatusCode.TooManyRequests when IsRateLimited(exception.ResponseBody) =>
                $"{RateLimitedHint} {DescribeRetry(exception)}",
            HttpStatusCode.TooManyRequests =>
                $"The request was throttled. {DescribeRetry(exception)}",
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable =>
                "The service is temporarily unavailable.",
            HttpStatusCode.GatewayTimeout =>
                "The request timed out.",
            _ =>
                "The request failed.",
        };

        string status = $"HTTP {(int)exception.StatusCode}"
            + (string.IsNullOrWhiteSpace(exception.ReasonPhrase)
                ? string.Empty
                : $" ({Output.TerminalText.SingleLine(exception.ReasonPhrase)})");
        string? bodyRead = null;
        if (exception.InnerException is { } bodyReadFailure)
        {
            bodyRead = "The response body could not be read.";
            if (bodyReadFailure is InvalidOperationException)
            {
                bodyRead += $" {Output.TerminalText.SingleLine(bodyReadFailure.Message)}";
            }
        }

        return new Description(diagnosis, status, bodyRead, detail);
    }

    internal static bool IsRateLimited(string? responseBody) =>
        Commands.TestAccountCommandFactory.ReadProblemString(responseBody, "code") == RateLimitedCode;

    private static bool IsSellerRefusal(XboxPartnerApiException exception) =>
        Commands.TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == SellerNotAuthorizedCode;

    /// <summary>
    /// Explains an <c>identity_override_not_authorized</c>, naming the seller the failed request sent: in the seller
    /// header, or as the <c>sellerId</c> query parameter.
    /// </summary>
    private static string DescribeSellerRefusal(XboxPartnerApiException exception)
    {
        string? sellerId = exception.SellerId
            ?? System.Web.HttpUtility.ParseQueryString(exception.RequestUri.Query)["sellerId"];
        string seller = string.IsNullOrWhiteSpace(sellerId) ? "that seller" : $"seller {sellerId}";
        return Output.TerminalText.SingleLine(
            $"Your account can't use {seller}. Check --seller-id, XBOX_SELLER_ID, or the seller saved with "
            + $"'{CliIdentity.CommandName} context set', and find your sellers with '{CliIdentity.CommandName} seller list'.");
    }

    /// <summary>A 429's <c>Retry-After</c> wait, rounded up to whole seconds and at least one.</summary>
    internal static long? RetryAfterSeconds(XboxPartnerApiException exception) =>
        exception.StatusCode == HttpStatusCode.TooManyRequests && exception.RetryAfter is { } retryAfter
            ? (long)Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds))
            : null;

    internal static string DescribeRetry(XboxPartnerApiException exception) =>
        RetryAfterSeconds(exception) is { } seconds
            ? $"Try again in {seconds.ToString(CultureInfo.InvariantCulture)} {(seconds == 1 ? "second" : "seconds")}."
            : "Wait before retrying.";

    private static bool IsSellersRequest(Uri requestUri) =>
        requestUri.AbsolutePath.TrimEnd('/').EndsWith(
            "/xboxpartner/v1/sellers", StringComparison.OrdinalIgnoreCase);

    private static string? TryReadProblemDetail(string responseBody) =>
        new[] { "detail", "message", "title" }
            .Select(property => Commands.TestAccountCommandFactory.ReadProblemString(responseBody, property))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
