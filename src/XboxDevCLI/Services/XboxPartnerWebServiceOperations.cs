// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace XboxDevCLI.Services;

internal sealed partial class XboxPartnerClient
{
    private const string WebServicesPath = "xboxpartner/v1/xboxlive/web-services";

    /// <summary>
    /// Reads every page of the seller's web services, ordered by ID, and returns them as a JSON array, as the
    /// service sent them.
    /// </summary>
    public async Task<string> ListWebServicesAsync(
        long? sellerId,
        CancellationToken cancellationToken,
        Action<int>? pageRead = null)
    {
        IReadOnlyList<string> services = await ReadEveryPageAsync(
            "webServices",
            "web service list",
            token => (
                HttpMethod.Post,
                WebServicesPath,
                // The service takes a page size or a continuation token, not both.
                JsonContent.Create(
                    new XboxLiveWebServicesRequest(sellerId, token is null ? ListPageSize : null, token),
                    options: AccountRequestOptions)),
            cancellationToken,
            pageRead: pageRead).ConfigureAwait(false);
        return "[" + string.Join(',', services) + "]";
    }

    /// <summary>Reads one web service.</summary>
    public Task<XboxPartnerOperationResult<XboxLiveWebService>> GetWebServiceAsync(
        long? sellerId,
        Guid webServiceId,
        CancellationToken cancellationToken) =>
        PostAccountAsync<XboxLiveWebService>(
            "web-services/get", new XboxLiveWebServiceRequest(sellerId, webServiceId), "web service", cancellationToken);

    /// <summary>
    /// Creates a web service that acts for <paramref name="businessPartnerId"/>, one of the account's business
    /// partners, or for its default business partner when that's null.
    /// </summary>
    /// <remarks>
    /// The request is sent once and never retried. <paramref name="onSending"/> is called immediately
    /// before the request is handed to the network.
    /// </remarks>
    public Task<XboxPartnerOperationResult<XboxLiveWebService>> CreateWebServiceAsync(
        long? sellerId,
        string name,
        bool telemetryAccess,
        bool appChannelsAccess,
        Guid? businessPartnerId,
        string correlationId,
        CancellationToken cancellationToken,
        Action? onSending = null) =>
        PostAccountAsync<XboxLiveWebService>(
            "web-services/create",
            new XboxLiveCreateWebServiceRequest(sellerId, name, telemetryAccess, appChannelsAccess, businessPartnerId),
            "web service",
            cancellationToken,
            correlationId,
            onSending);

    /// <summary>
    /// Changes a web service's name, telemetry access, or app channels access. A null value keeps the
    /// web service's.
    /// </summary>
    /// <remarks>Sent once and never retried, as <see cref="CreateWebServiceAsync"/> is.</remarks>
    public Task<XboxPartnerOperationResult<XboxLiveWebService>> UpdateWebServiceAsync(
        long? sellerId,
        Guid webServiceId,
        string? name,
        bool? telemetryAccess,
        bool? appChannelsAccess,
        string correlationId,
        CancellationToken cancellationToken,
        Action? onSending = null) =>
        PostAccountAsync<XboxLiveWebService>(
            "web-services/update",
            new XboxLiveUpdateWebServiceRequest(sellerId, webServiceId, name, telemetryAccess, appChannelsAccess),
            "web service",
            cancellationToken,
            correlationId,
            onSending);

    /// <summary>Deletes a web service, and returns it as it was.</summary>
    /// <remarks>Sent once and never retried, as <see cref="CreateWebServiceAsync"/> is.</remarks>
    public Task<XboxPartnerOperationResult<XboxLiveWebService>> DeleteWebServiceAsync(
        long? sellerId,
        Guid webServiceId,
        string correlationId,
        CancellationToken cancellationToken,
        Action? onSending = null) =>
        PostAccountAsync<XboxLiveWebService>(
            "web-services/delete", new XboxLiveWebServiceRequest(sellerId, webServiceId), "web service",
            cancellationToken, correlationId, onSending);

    /// <summary>
    /// Has XBOX services sign <paramref name="publicKeyBlob"/>, a 2048-bit RSA public key as a 276-byte
    /// <c>PUBLICKEYBLOB</c>, into a certificate for the web service, limited to <paramref name="sandbox"/>
    /// unless it's null.
    /// </summary>
    /// <remarks>Sent once and never retried: each request creates another certificate.</remarks>
    public async Task<XboxLiveWebServiceCertificate> CreateWebServiceCertificateAsync(
        long? sellerId,
        Guid webServiceId,
        byte[] publicKeyBlob,
        string? sandbox,
        string correlationId,
        CancellationToken cancellationToken,
        Action? onSending = null) =>
        (await PostAccountAsync<XboxLiveWebServiceCertificate>(
            "web-services/certificates/create",
            new XboxLiveCreateWebServiceCertificateRequest(
                sellerId, webServiceId, Convert.ToBase64String(publicKeyBlob), sandbox),
            "certificate",
            cancellationToken,
            correlationId,
            onSending).ConfigureAwait(false)).Value;
}

internal sealed record XboxLiveWebServicesRequest(
    long? SellerId,
    int? PageSize,
    string? ContinuationToken);

internal sealed record XboxLiveWebServiceRequest(
    long? SellerId,
    Guid WebServiceId);

internal sealed record XboxLiveCreateWebServiceRequest(
    long? SellerId,
    string Name,
    bool TelemetryAccess,
    bool AppChannelsAccess,
    Guid? BusinessPartnerId);

internal sealed record XboxLiveUpdateWebServiceRequest(
    long? SellerId,
    Guid WebServiceId,
    string? Name,
    bool? TelemetryAccess,
    bool? AppChannelsAccess);

internal sealed record XboxLiveCreateWebServiceCertificateRequest(
    long? SellerId,
    Guid WebServiceId,
    string PublicKey,
    string? Sandbox);

/// <summary>A web service: an identity your own service uses to call XBOX services.</summary>
/// <param name="WebServiceId">Its ID, which its certificates carry.</param>
/// <param name="Name">Its name.</param>
/// <param name="BusinessPartnerId">
/// The business partner it acts for. The account's ID means the account's default business partner.
/// </param>
/// <param name="TelemetryAccess">Whether it can read telemetry for the account's games.</param>
/// <param name="AppChannelsAccess">Whether it can publish app channels.</param>
internal sealed record XboxLiveWebService(
    [property: JsonPropertyName("webServiceId")] Guid WebServiceId,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("businessPartnerId")] Guid BusinessPartnerId,
    [property: JsonPropertyName("telemetryAccess")] bool TelemetryAccess,
    [property: JsonPropertyName("appChannelsAccess")] bool AppChannelsAccess);

/// <summary>A certificate XBOX services issued for a web service.</summary>
/// <param name="WebServiceId">The web service it's for.</param>
/// <param name="Sandbox">The sandbox it's limited to, or null for every sandbox.</param>
/// <param name="Certificate">The certificate, DER encoded, without a private key.</param>
internal sealed record XboxLiveWebServiceCertificate(
    [property: JsonPropertyName("webServiceId")] Guid WebServiceId,
    [property: JsonPropertyName("sandbox")] string? Sandbox,
    [property: JsonPropertyName("certificate")] byte[] Certificate);
