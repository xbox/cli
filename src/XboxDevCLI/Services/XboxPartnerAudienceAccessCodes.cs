// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json.Nodes;

namespace XboxDevCLI.Services;

/// <summary>
/// The Playtest access codes of an audience: codes a player redeems to join it. A code is a secret anyone
/// can redeem, so nothing here writes one anywhere.
/// </summary>
internal sealed partial class XboxPartnerClient
{
    /// <summary>Requests <paramref name="quantity"/> access codes for an audience.</summary>
    /// <remarks>
    /// <paramref name="idempotencyKey"/> is sent as <c>Idempotency-Key</c>, so a repeat with the same key and
    /// body returns the first request instead of ordering more codes. The request is sent once and never
    /// retried. <paramref name="onSending"/> is called immediately before it is handed to the network.
    /// </remarks>
    public async Task<JsonObject> RequestAccessCodesAsync(
        string baseUrl,
        string sellerId,
        string audienceId,
        int quantity,
        string name,
        string idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken = default,
        Action? onSending = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var body = new JsonObject { ["quantity"] = quantity, ["name"] = name };
        var uri = BuildRequestUri(baseUrl, AccessCodeRequestsPath(audienceId) + SellerQuery(sellerId));
        var response = await SendAuthorizedAsync(
            uri,
            sellerId: null,
            cancellationToken,
            HttpMethod.Post,
            body.ToJsonString(),
            correlationId,
            onSending,
            [new("Idempotency-Key", idempotencyKey)]);
        return ReadAccessCodeResponse(response.Body, response.CorrelationId, "access code request", keepBody: true);
    }

    /// <summary>
    /// Lists an audience's access code requests and their status, with how many more codes the audience can
    /// request and the most one request can ask for.
    /// </summary>
    public async Task<JsonObject> ListAccessCodeRequestsAsync(
        string baseUrl,
        string sellerId,
        string audienceId,
        CancellationToken cancellationToken)
    {
        var uri = BuildRequestUri(baseUrl, AccessCodeRequestsPath(audienceId) + SellerQuery(sellerId));
        var response = await SendAuthorizedAsync(uri, sellerId: null, cancellationToken, HttpMethod.Get);
        return ReadAccessCodeResponse(response.Body, response.CorrelationId, "access code request list", keepBody: true);
    }

    /// <summary>Downloads the codes of a <c>Ready</c> request.</summary>
    public async Task<JsonObject> DownloadAccessCodesAsync(
        string baseUrl,
        string sellerId,
        string audienceId,
        string requestId,
        CancellationToken cancellationToken)
    {
        if (!IsAudienceId(requestId))
        {
            throw new ArgumentException("The request ID must be a GUID.", nameof(requestId));
        }

        var uri = BuildRequestUri(
            baseUrl, $"{AccessCodeRequestsPath(audienceId)}/{Guid.Parse(requestId):D}/codes" + SellerQuery(sellerId));
        var response = await SendAuthorizedAsync(uri, sellerId: null, cancellationToken, HttpMethod.Get);
        // An unreadable answer can hold codes, so the exception never carries the body.
        return ReadAccessCodeResponse(response.Body, response.CorrelationId, "access codes", keepBody: false);
    }

    private static string AccessCodeRequestsPath(string audienceId) => AudiencePath(audienceId) + "/access-code-requests";

    private static JsonObject ReadAccessCodeResponse(
        string body, string? correlationId, string what, bool keepBody)
    {
        try
        {
            if (ParseAudienceJson(body, what) is not JsonObject json)
            {
                throw new InvalidDataException($"The {what} response isn't a JSON object.");
            }

            return json;
        }
        catch (InvalidDataException exception)
        {
            throw new XboxPartnerResponseException(keepBody ? body : string.Empty, correlationId, exception);
        }
    }
}
