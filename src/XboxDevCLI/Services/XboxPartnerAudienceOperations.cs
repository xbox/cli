// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace XboxDevCLI.Services;

/// <summary>
/// The Playtest audiences of a seller. An audience's ID is a GUID, and it has a title and description that
/// players see.
/// </summary>
internal sealed partial class XboxPartnerClient
{
    internal const string AudiencesPath = "xboxpartner/v2/audiences";

    internal const int AudiencesPageSize = 100;

    internal const int MaxAudienceListPages = 1001;

    /// <summary>
    /// Lists every audience of the seller, following each <c>continuationToken</c>. An audience in the list has
    /// no members, <c>seatLimit</c>, or <c>etag</c>; get it for those.
    /// </summary>
    public async Task<IReadOnlyList<JsonObject>> ListAudiencesAsync(
        string baseUrl,
        string sellerId,
        CancellationToken cancellationToken,
        Action<int>? pageRead = null)
    {
        var basePath = AudiencesPath + SellerQuery(sellerId);
        var items = await ReadEveryPageAsync(
            "audiences",
            "audience list",
            token =>
            {
                var paging = token is null
                    ? $"pageSize={AudiencesPageSize}"
                    : $"continuationToken={Uri.EscapeDataString(token)}";
                return (HttpMethod.Get, $"{basePath}&{paging}", null);
            },
            cancellationToken,
            readItem: item => CheckAudience(ParseAudienceJson(item, "audience")),
            pageRead: pageRead,
            baseUrl: baseUrl,
            maxPages: MaxAudienceListPages);
        // An audience made or removed during the listing can appear on two pages.
        return [.. items.Select(item => (JsonObject)JsonNode.Parse(item)!)
            .DistinctBy(audience => audience["id"]?.GetValue<string>())];
    }

    /// <summary>Gets one audience, with its members and <c>etag</c>.</summary>
    public async Task<JsonObject> GetAudienceAsync(
        string baseUrl,
        string sellerId,
        string audienceId,
        CancellationToken cancellationToken)
    {
        var uri = BuildRequestUri(baseUrl, AudiencePath(audienceId) + SellerQuery(sellerId));
        var response = await SendAuthorizedAsync(uri, sellerId: null, cancellationToken, HttpMethod.Get);
        return ReadAudience(response.Body, response.CorrelationId);
    }

    /// <summary>Creates an audience.</summary>
    /// <remarks>
    /// <paramref name="idempotencyKey"/> is sent as <c>Idempotency-Key</c>, so a repeat with the same key and
    /// body returns the audience the first request created. The request is sent once and never retried.
    /// <paramref name="onSending"/> is called immediately before the request is handed to the network.
    /// </remarks>
    public async Task<JsonObject> CreateAudienceAsync(
        string baseUrl,
        string sellerId,
        string name,
        string playerTitle,
        string? playerDescription,
        IReadOnlyList<string> members,
        string idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken = default,
        Action? onSending = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentNullException.ThrowIfNull(members);
        var body = new JsonObject { ["name"] = name, ["playerTitle"] = playerTitle };
        if (playerDescription is not null)
        {
            body["playerDescription"] = playerDescription;
        }

        body["members"] = MembersJson(members);
        var uri = BuildRequestUri(baseUrl, AudiencesPath + SellerQuery(sellerId));
        var response = await SendAuthorizedAsync(
            uri,
            sellerId: null,
            cancellationToken,
            HttpMethod.Post,
            body.ToJsonString(),
            correlationId,
            onSending,
            [new("Idempotency-Key", idempotencyKey)]);
        return ReadAudience(response.Body, response.CorrelationId);
    }

    /// <summary>
    /// Changes the fields that are not <see langword="null"/>; the audience keeps the others. An empty
    /// <paramref name="playerDescription"/> clears the description, and an empty <paramref name="members"/>
    /// removes every member.
    /// </summary>
    /// <remarks>
    /// <paramref name="ifMatch"/> is the audience's etag, quoted, and is required to change the name, title,
    /// or description. The request is sent once and never retried.
    /// </remarks>
    public async Task<JsonObject> UpdateAudienceAsync(
        string baseUrl,
        string sellerId,
        string audienceId,
        string? name,
        string? playerTitle,
        string? playerDescription,
        IReadOnlyList<string>? members,
        string? ifMatch,
        string correlationId,
        CancellationToken cancellationToken = default,
        Action? onSending = null)
    {
        var body = new JsonObject();
        if (name is not null)
        {
            body["name"] = name;
        }

        if (playerTitle is not null)
        {
            body["playerTitle"] = playerTitle;
        }

        if (playerDescription is not null)
        {
            body["playerDescription"] = playerDescription;
        }

        if (members is not null)
        {
            body["members"] = MembersJson(members);
        }

        var uri = BuildRequestUri(baseUrl, AudiencePath(audienceId) + SellerQuery(sellerId));
        var response = await SendAuthorizedAsync(
            uri,
            sellerId: null,
            cancellationToken,
            HttpMethod.Patch,
            body.ToJsonString(),
            correlationId,
            onSending,
            ifMatch is null ? null : [new("If-Match", ifMatch)]);
        return ReadAudience(response.Body, response.CorrelationId);
    }

    /// <summary>Whether <paramref name="audienceId"/> can be an audience's ID, which is a GUID.</summary>
    internal static bool IsAudienceId(string audienceId) =>
        Guid.TryParse(audienceId, out var id) && id != Guid.Empty;

    internal static string NormalizeAudienceId(string audienceId) =>
        Guid.Parse(audienceId).ToString("D");

    private static string AudiencePath(string audienceId)
    {
        if (!IsAudienceId(audienceId))
        {
            throw new ArgumentException("The audience ID must be a GUID.", nameof(audienceId));
        }

        return $"{AudiencesPath}/{Guid.Parse(audienceId):D}";
    }

    private static JsonObject ReadAudience(string body, string? correlationId)
    {
        try
        {
            return CheckAudience(ParseAudienceJson(body, "audience"));
        }
        catch (InvalidDataException exception)
        {
            throw new XboxPartnerResponseException(body, correlationId, exception);
        }
    }

    private static JsonArray MembersJson(IReadOnlyList<string> members) =>
        new(members.Select(member => (JsonNode?)JsonValue.Create(member)).ToArray());

    // Audience routes check the seller against the signed-in developer and read it from the query,
    // as test-account routes do, not from the seller header.
    private static string SellerQuery(string sellerId) => "?sellerId=" + Uri.EscapeDataString(sellerId.Trim());

    private static JsonObject CheckAudience(JsonNode? node)
    {
        if (node is not JsonObject audience)
        {
            throw new InvalidDataException("The audience response contained an audience that is not a JSON object.");
        }

        if (!audience.TryGetPropertyValue("id", out var id)
            || id is not JsonValue value
            || !value.TryGetValue<string>(out var text)
            || string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("The audience response contained an audience with no 'id'.");
        }

        return audience;
    }

    private static JsonNode? ParseAudienceJson(string body, string what, int maxDepth = 64)
    {
        try
        {
            // Duplicate properties fail here rather than one value silently winning. Writing the
            // parsed node decodes every string, so a lone surrogate fails here, not during output.
            var node = JsonNode.Parse(
                body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = maxDepth });
            _ = node?.ToJsonString();
            return node;
        }
        // An escaped lone surrogate, such as "\uD800", throws InvalidOperationException.
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException($"The {what} response was not valid JSON.", exception);
        }
    }
}

/// <summary>
/// The audience fields that table output shows. Other fields are output as the service returns them.
/// </summary>
/// <param name="Id">The audience ID, a GUID.</param>
/// <param name="Name">The audience name, or null.</param>
/// <param name="PlayerTitle">The title players see, or null.</param>
/// <param name="Members">The stored members, which only <c>get</c> and writes return.</param>
internal sealed record XboxPartnerAudience(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("playerTitle")] string? PlayerTitle,
    [property: JsonPropertyName("members")] IReadOnlyList<string>? Members = null);
