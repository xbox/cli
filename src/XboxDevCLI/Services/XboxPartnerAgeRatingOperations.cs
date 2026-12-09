// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;

namespace XboxDevCLI.Services;

internal sealed partial class XboxPartnerClient
{
    /// <summary>
    /// Reads a game's age ratings: an object with <c>storeId</c>, <c>status</c>, the age ratings questionnaire's status,
    /// and <c>ageRatings</c>, a <c>ratingSystem</c> and <c>level</c> for each rating system. A product that isn't a game
    /// fails with a 404 whose <c>code</c> is <c>game_not_found</c>, an environment where age ratings can't be read with a
    /// 503, and a body that isn't JSON with an <see cref="XboxPartnerResponseException"/> that keeps the response's
    /// correlation ID.
    /// </summary>
    public async Task<string> GetAgeRatingsAsync(
        string baseUrl,
        string sellerId,
        string storeId,
        CancellationToken cancellationToken = default)
    {
        var uri = BuildRequestUri(baseUrl, $"xboxpartner/v1/games/{Uri.EscapeDataString(storeId)}/age-ratings");
        return Require(
            await SendAuthorizedAsync(uri, sellerId, cancellationToken, HttpMethod.Get),
            static body => JsonDocument.Parse(body).Dispose());
    }
}
