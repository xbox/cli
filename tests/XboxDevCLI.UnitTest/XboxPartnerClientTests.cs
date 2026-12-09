// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using Moq;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using Xunit;

namespace XboxDevCLI.UnitTest;

public class XboxPartnerClientTests
{
    [Fact]
    public async Task GetGameCreationJobAsync_ReadsRetryAfterAndCorrelation()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"jobId":"job/id","status":"running","result":"pending","game":null,"errors":null}"""),
        };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(17));
        response.Headers.Add("x-ms-correlation-id", "server-correlation");
        var handler = new XboxPartnerHttpMessageHandler(response);
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        var job = await client.GetGameCreationJobAsync("https://gateway.example", "seller", "job/id");

        Assert.InRange(job.RetryAfter!.Value.TotalSeconds, 15, 17);
        Assert.Equal("server-correlation", job.CorrelationId);
        Assert.EndsWith("/xboxpartner/v1/jobs/job%2Fid", handler.LastRequest!.RequestUri!.AbsoluteUri);
    }

    /// <summary>
    /// Many commands catch and format the gateway's failure themselves, so the client records its
    /// status and reason for telemetry.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, "service_rejected")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "service_error")]
    public async Task FailedRequest_RecordsTheStatusAndReasonForTelemetry(HttpStatusCode status, string errorType)
    {
        var handler = new XboxPartnerHttpMessageHandler(new HttpResponseMessage(status)
        {
            Content = new StringContent("""{"error":{"code":"failed"}}"""),
        });
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);
        var recorded = TelemetryRecorder.Start();

        try
        {
            await Assert.ThrowsAsync<XboxPartnerApiException>(
                () => client.GetGameCreationJobAsync("https://gateway.example", "seller", "job"));

            Assert.Equal((int)status, recorded.HttpStatusCode);
            Assert.Equal(errorType, recorded.ErrorType);
        }
        finally
        {
            TelemetryRecorder.Stop();
        }
    }

    [Fact]
    public async Task ConnectionFailure_IsRecordedAsTransport()
    {
        using var http = new HttpClient(new RoutingHttpHandler(_ => throw new HttpRequestException("name not resolved")));
        using var client = CreateClient(http);
        var recorded = TelemetryRecorder.Start();

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(
                () => client.GetGameCreationJobAsync("https://gateway.example", "seller", "job"));

            Assert.Equal(TelemetryErrorTypes.Transport, recorded.ErrorType);
        }
        finally
        {
            TelemetryRecorder.Stop();
        }
    }

    /// <summary>
    /// A failed connection says why, since .NET's message alone often doesn't, such as "The SSL
    /// connection could not be established, see inner exception."
    /// </summary>
    [Fact]
    public async Task ConnectionFailure_SaysItsCause()
    {
        using var http = new HttpClient(new RoutingHttpHandler(_ => throw new HttpRequestException(
            HttpRequestError.SecureConnectionError,
            "The SSL connection could not be established, see inner exception.",
            new IOException("Received an unexpected EOF or 0 bytes from the transport stream."))));
        using var client = CreateClient(http);

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetGameCreationJobAsync("https://gateway.example", "seller", "job"));

        Assert.Equal(
            "The SSL connection could not be established, see inner exception. " +
            "Received an unexpected EOF or 0 bytes from the transport stream.",
            error.Message);
        Assert.Equal(HttpRequestError.SecureConnectionError, error.HttpRequestError);
    }

    /// <summary>
    /// A request that fails before a response carries the correlation ID it was sent with, so the
    /// failure can be traced, without changing the exception's type.
    /// </summary>
    [Theory]
    [InlineData("connection")]
    [InlineData("timeout")]
    public async Task TransportFailure_CarriesTheSentCorrelationId(string failure)
    {
        var handler = new RoutingHttpHandler(_ => failure == "timeout"
            ? throw new TaskCanceledException("timed out")
            : throw new HttpRequestException("The connection was reset."));
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        Exception error = failure == "timeout"
            ? await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetSellersAsync("http://localhost:54848"))
            : await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSellersAsync("http://localhost:54848"));

        string? sent = Assert.Single(handler.Requests).Header("x-ms-correlation-id");
        Assert.True(Guid.TryParse(sent, out _));
        Assert.Equal(sent, XboxPartnerClient.TransportCorrelationId(error));
        Assert.Equal(sent, XboxPartnerClient.TransportCorrelationId(new TimeoutException("The request timed out.", error)));
    }

    [Fact]
    public async Task TransportFailure_KeepsACallerSuppliedCorrelationId()
    {
        var handler = new RoutingHttpHandler(_ => throw new HttpRequestException("The connection was reset."));
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.CreateAudienceAsync(
            "http://localhost:54848", "1234567", "Testers", "Nod Arena", null, [], "key-1", "caller-correlation"));

        Assert.Equal("caller-correlation", Assert.Single(handler.Requests).Header("x-ms-correlation-id"));
        Assert.Equal("caller-correlation", XboxPartnerClient.TransportCorrelationId(error));
    }

    [Fact]
    public async Task CallerCancellation_IsNotTaggedWithACorrelationId()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new RoutingHttpHandler(_ =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException("canceled");
        });
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetSellersAsync("http://localhost:54848", cancellation.Token));

        Assert.Null(XboxPartnerClient.TransportCorrelationId(error));
    }

    /// <summary>A request that fails name resolution or TLS never reaches the service, so it carries no ID.</summary>
    [Theory]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    public async Task UnreachedService_IsNotTaggedWithACorrelationId(HttpRequestError reason)
    {
        var handler = new RoutingHttpHandler(_ => throw new HttpRequestException(reason, "No such host is known."));
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSellersAsync("http://localhost:54848"));

        Assert.Null(XboxPartnerClient.TransportCorrelationId(error));
    }

    /// <summary>A successful response whose body doesn't arrive is a transport failure.</summary>
    [Fact]
    public async Task SuccessBodyThatDoesNotArrive_IsRecordedAsTransport()
    {
        using var http = new HttpClient(new RoutingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new BrokenContent(),
        }));
        using var client = CreateClient(http);
        var recorded = TelemetryRecorder.Start();

        try
        {
            await Assert.ThrowsAnyAsync<Exception>(
                () => client.GetGameCreationJobAsync("https://gateway.example", "seller", "job"));

            Assert.Equal(200, recorded.HttpStatusCode);
            Assert.Equal(TelemetryErrorTypes.Transport, recorded.ErrorType);
        }
        finally
        {
            TelemetryRecorder.Stop();
        }
    }

    /// <summary>A success response whose body fails to arrive carries the correlation ID the request was sent with.</summary>
    [Theory]
    [InlineData("text")]
    [InlineData("bytes")]
    public async Task SuccessBodyThatDoesNotArrive_CarriesTheSentCorrelationId(string body)
    {
        var handler = new RoutingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new BrokenContent(),
        });
        using var http = new HttpClient(handler);
        using var client = CreateClient(
            http, CreateConfiguration(("XboxPartner:BaseUrl", "https://gateway.example")));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => body == "text"
            ? client.GetGameCreationJobAsync("https://gateway.example", "seller", "job")
            : client.GetSchemaAsync("achievements", 1, CancellationToken.None));

        string? sent = Assert.Single(handler.Requests).Header("x-ms-correlation-id");
        Assert.True(Guid.TryParse(sent, out _));
        Assert.Equal(sent, XboxPartnerClient.TransportCorrelationId(error));
    }

    private sealed class BrokenContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            throw new IOException("connection reset");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A response that can't be read is recorded wherever it's thrown, and whoever handles it.</summary>
    [Fact]
    public void UnreadableResponse_IsRecordedAsAServiceError()
    {
        var recorded = TelemetryRecorder.Start();

        try
        {
            _ = new XboxPartnerResponseException("{", "correlation", new System.Text.Json.JsonException());

            Assert.Equal(TelemetryErrorTypes.ServiceError, recorded.ErrorType);
        }
        finally
        {
            TelemetryRecorder.Stop();
        }
    }

    [Fact]
    public async Task GetGameCreationJobAsync_PastRetryAfterBecomesZero()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"jobId":"job","status":"running","result":"pending","game":null,"errors":null}"""),
        };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(-17));
        var handler = new XboxPartnerHttpMessageHandler(response);
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);
        var job = await client.GetGameCreationJobAsync("https://gateway.example", "seller", "job");
        Assert.Equal(TimeSpan.Zero, job.RetryAfter);
        Assert.Equal(Assert.Single(handler.Requests[0].Headers["x-ms-correlation-id"]), job.CorrelationId);
    }

    [Fact]
    public async Task GetGameCreationJobAsync_PreservesMalformedResponseAndCorrelationId()
    {
        const string body = """{"jobId":"job","status":false,"game":null,"errors":null}""";
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        response.Headers.Add("x-ms-correlation-id", "server-correlation");
        var handler = new XboxPartnerHttpMessageHandler(response);
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);
        var error = await Assert.ThrowsAsync<XboxPartnerResponseException>(() =>
            client.GetGameCreationJobAsync("https://gateway.example", "seller", "job"));
        Assert.Equal(body, error.RawResponse);
        Assert.Equal("server-correlation", error.CorrelationId);
    }

    [Fact]
    public async Task GetGameCreationJobAsync_DeserializesDtoAndPreservesOriginalResponse()
    {
        const string body =
            """{"jobId":"job","status":"completed","result":"succeeded","game":{"productId":"000123","xboxTitleId":"00000042","SCID":"00000000-0000-0000-0000-000000000042","primaryDevelopmentSandbox":"TESTSB.42"},"futureField":true}""";
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
        response.Headers.Add("x-ms-correlation-id", "server-correlation");
        var handler = new XboxPartnerHttpMessageHandler(response);
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        var job = await client.GetGameCreationJobAsync("https://gateway.example", "seller", "job");

        Assert.True(job.Succeeded);
        Assert.Equal(body, job.RawResponse);
        Assert.Equal(TimeSpan.FromSeconds(5), job.RetryAfter);
        Assert.Equal("server-correlation", job.CorrelationId);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"jobId":null}""")]
    [InlineData("""{"jobId":""}""")]
    [InlineData("""{"jobId":" "}""")]
    public async Task GetGameCreationJobAsync_RejectsMissingOrBlankJobId(string body)
    {
        var handler = new XboxPartnerHttpMessageHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);

        var error = await Assert.ThrowsAsync<XboxPartnerResponseException>(() =>
            client.GetGameCreationJobAsync("https://gateway.example", "seller", "job"));

        Assert.Equal(body, error.RawResponse);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task CreateGameAsync_DoesNotRetryAndPreservesRequestCorrelation(HttpStatusCode status)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
        var handler = new XboxPartnerHttpMessageHandler(response);
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);
        var error = await Assert.ThrowsAsync<XboxPartnerApiException>(() =>
            client.CreateGameAsync(
                "https://gateway.example", "seller",
                new CreateXboxGameRequest("Game", [XboxPartnerDeviceFamily.Xbox])));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(Assert.Single(request.Headers["x-ms-correlation-id"]), error.CorrelationId);
        Assert.Equal(status, error.StatusCode);
    }

    [Fact]
    public async Task CreateGameAsync_DefaultClientDoesNotFollowARedirect()
    {
        // The real handler, not a fake: following the 307 would send the create again.
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        string baseUrl = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}";
        int requests = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using TcpClient connection = await server.AcceptTcpClientAsync();
                using var reader = new StreamReader(connection.GetStream());
                int length = 0;
                for (string? line; !string.IsNullOrEmpty(line = await reader.ReadLineAsync());)
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        length = int.Parse(line["Content-Length:".Length..], CultureInfo.InvariantCulture);
                    }
                }

                await reader.ReadBlockAsync(new char[length]);
                Interlocked.Increment(ref requests);
                await connection.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 307 Temporary Redirect\r\nLocation: {baseUrl}/again\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            }
        });
        using var client = CreateClient(httpClient: null);

        var error = await Assert.ThrowsAsync<XboxPartnerApiException>(() =>
            client.CreateGameAsync(
                baseUrl, "seller", new CreateXboxGameRequest("Game", [XboxPartnerDeviceFamily.Xbox])));

        Assert.Equal(HttpStatusCode.TemporaryRedirect, error.StatusCode);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task CreateGameAsync_LeavesNameSandboxAndSellerFormatValidationToService()
    {
        var handler = new XboxPartnerHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent("""{"jobId":"job","status":"notStarted","result":"pending"}"""),
        });
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);
        var name = new string('n', 201);
        var sandbox = new string('s', 257);
        var seller = "seller/ " + new string('a', 129);

        await client.CreateGameAsync(
            "https://gateway.example", $" {seller} ",
            new CreateXboxGameRequest(
                name, [XboxPartnerDeviceFamily.Xbox, XboxPartnerDeviceFamily.Desktop], sandbox));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(seller, Assert.Single(request.Headers["X-DeveloperAccountId"]));
        using var json = System.Text.Json.JsonDocument.Parse(request.Body!);
        Assert.Equal(name, json.RootElement.GetProperty("name").GetString());
        Assert.Equal(sandbox, json.RootElement.GetProperty("sandboxId").GetString());
        Assert.Equal("""["xbox","desktop"]""", json.RootElement.GetProperty("deviceFamilies").GetRawText());
    }

    [Fact]
    public async Task CreateGameAsync_PreservesFreeTextIdWhitespace()
    {
        var handler = new XboxPartnerHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent("""{"jobId":"job","status":"notStarted","result":"pending","game":null,"errors":null}"""),
        });
        using var http = new HttpClient(handler);
        using var client = CreateClient(http);
        var request = new CreateXboxGameRequest(
            " Game ", [XboxPartnerDeviceFamily.Xbox, XboxPartnerDeviceFamily.Desktop], " sandbox ");
        await client.CreateGameAsync("https://gateway.example", "seller", request);
        using var json = System.Text.Json.JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal(" Game ", request.Name);
        Assert.Equal("Game", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("""["xbox","desktop"]""", json.RootElement.GetProperty("deviceFamilies").GetRawText());
        Assert.Equal(" sandbox ", json.RootElement.GetProperty("sandboxId").GetString());
        Assert.False(json.RootElement.TryGetProperty("serviceManagementId", out _));
        Assert.False(json.RootElement.TryGetProperty("letMicrosoftTargetFutureDeviceFamilies", out _));
        Assert.False(json.RootElement.TryGetProperty("public", out _));
    }

    [Fact]
    public async Task GetSellersAsync_SendsExpectedPathAndBearerToken()
    {
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"sellers":[]}"""),
        });
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var result = await client.GetSellersAsync("http://localhost:54848");

        Assert.Equal("""{"sellers":[]}""", result.ResponseBody);
        Assert.Equal(
            "http://localhost:54848/xboxpartner/v1/sellers",
            handler.LastRequest!.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Equal("access-token", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.Equal(CliIdentity.UserAgent, handler.LastRequest.Headers.UserAgent.ToString());
    }

    [Fact]
    public void DefaultTimeout_IsTwoMinutes()
    {
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        Assert.Equal(TimeSpan.FromSeconds(120), httpClient.Timeout);
    }

    [Theory]
    [InlineData("123\r456")]
    [InlineData("123\n456")]
    public async Task GetGamesAsync_RejectsSellerIdWithLineBreaks(string sellerId)
    {
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"games":[]}"""),
        });
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetGamesAsync(
                "http://localhost:54848",
                sellerId));

        Assert.Contains("seller ID", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task GetGamesAsync_SendsTitleAndStoreFilters()
    {
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"games":[]}"""),
        });
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        await client.GetGamesAsync(
            "http://localhost:54848",
            "1234567",
            titleId: "0x1234 ABCD",
            storeId: "9N0000000000");

        Assert.Equal(
            "http://localhost:54848/xboxpartner/v1/games?titleId=0x1234%20ABCD&storeId=9N0000000000&pageSize=100",
            handler.LastRequest!.RequestUri!.AbsoluteUri);
        Assert.Equal(
            "1234567",
            Assert.Single(handler.LastRequest.Headers.GetValues("X-DeveloperAccountId")));
    }

    [Fact]
    public async Task GetGamesAsync_FollowsEveryPageWithTheSameFiltersAndCorrelationId()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            OkResponse("""{"games":[{"productId":"a","name":"Nod Ar\u00e9na"}],"continuationToken":"a+b/c="}"""),
            OkResponse("""{"games":[],"continuationToken":"t2"}"""),
            OkResponse("""{"games":[{"productId":"b"},{"productId":"c"}]}"""));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);
        var pages = new List<int>();

        var result = await client.GetGamesAsync(
            "http://localhost:54848",
            "1234567",
            keyword: "headless game",
            pageRead: pages.Add);

        // Games keep the gateway's exact text, escapes included.
        Assert.Equal(
            """{"games":[{"productId":"a","name":"Nod Ar\u00e9na"},{"productId":"b"},{"productId":"c"}]}""",
            result);
        Assert.Equal([1, 0, 2], pages);
        Assert.Equal(
            new[]
            {
                "http://localhost:54848/xboxpartner/v1/games?keyword=headless%20game&pageSize=100",
                "http://localhost:54848/xboxpartner/v1/games?keyword=headless%20game&continuationToken=a%2Bb%2Fc%3D",
                "http://localhost:54848/xboxpartner/v1/games?keyword=headless%20game&continuationToken=t2",
            },
            handler.Requests.Select(request => request.RequestUri!.AbsoluteUri));
        var correlationId = Assert.Single(handler.Requests[0].Headers["x-ms-correlation-id"]);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(correlationId, Assert.Single(request.Headers["x-ms-correlation-id"]));
            Assert.Equal("1234567", Assert.Single(request.Headers["X-DeveloperAccountId"]));
        });
    }

    [Fact]
    public async Task ListSandboxesAsync_ReportsHowManySandboxesEachPageHeld()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            OkResponse("""{"sandboxes":[{"sandboxId":"XDKS.1"},{"sandboxId":"ABCDEF.1"}],"continuationToken":"t1"}"""),
            OkResponse("""{"sandboxes":[],"continuationToken":"t2"}"""),
            OkResponse("""{"sandboxes":[{"sandboxId":"TESTSB.42"}]}"""));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);
        var pages = new List<int>();

        await client.ListSandboxesAsync("http://localhost:54848", "1234567", CancellationToken.None, pages.Add);

        Assert.Equal([2, 0, 1], pages);
    }

    [Theory]
    [InlineData("""{"games":[],"continuationToken":null}""")]
    [InlineData("""{"games":[],"continuationToken":""}""")]
    public async Task GetGamesAsync_StopsWhenAPageHasNoToken(string body)
    {
        var handler = new XboxPartnerHttpMessageHandler(
            OkResponse(body),
            OkResponse("""{"games":[{"productId":"unexpected"}]}"""));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var result = await client.GetGamesAsync("http://localhost:54848", "1234567");

        Assert.Equal("""{"games":[]}""", result);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetGamesAsync_StoreIdLookupStopsAtTheFirstMatch()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            OkResponse("""{"games":[],"continuationToken":"t1"}"""),
            OkResponse("""{"games":[{"productId":"a","storeId":"9N0000000000"}],"continuationToken":"t2"}"""),
            OkResponse("""{"games":[{"productId":"b","storeId":"9N0000000000"}]}"""));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var result = await client.GetGamesAsync(
            "http://localhost:54848",
            "1234567",
            storeId: "9N0000000000");

        Assert.Equal("""{"games":[{"productId":"a","storeId":"9N0000000000"}]}""", result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
            Assert.Contains("storeId=9N0000000000", request.RequestUri!.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetGamesAsync_RejectsARepeatedContinuationToken()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            OkResponse("""{"games":[{"productId":"a"}],"continuationToken":"t1"}"""),
            OkResponse("""{"games":[],"continuationToken":"t1"}"""));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var exception = await Assert.ThrowsAsync<XboxPartnerResponseException>(
            () => client.GetGamesAsync("http://localhost:54848", "1234567"));

        Assert.Contains("repeated a continuation token", exception.Message, StringComparison.Ordinal);
        Assert.Equal("""{"games":[],"continuationToken":"t1"}""", exception.RawResponse);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            Assert.Single(handler.Requests[0].Headers["x-ms-correlation-id"]),
            exception.CorrelationId);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"games":{}}""")]
    [InlineData("""{"games":[],"continuationToken":5}""")]
    public async Task GetGamesAsync_RejectsAMalformedPage(string body)
    {
        var handler = new XboxPartnerHttpMessageHandler(OkResponse(body));
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var exception = await Assert.ThrowsAsync<XboxPartnerResponseException>(
            () => client.GetGamesAsync("http://localhost:54848", "1234567"));

        Assert.Contains("The game response", exception.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidDataException>(exception.InnerException);
        Assert.Equal(body, exception.RawResponse);
        Assert.Equal(
            Assert.Single(Assert.Single(handler.Requests).Headers["x-ms-correlation-id"]),
            exception.CorrelationId);
    }

    [Fact]
    public async Task GetGamesAsync_RespectsCancellationBeforeAuthenticationAndNetwork()
    {
        var handler = new XboxPartnerHttpMessageHandler(OkResponse("""{"games":[]}"""));
        using var http = new HttpClient(handler);
        var authentication = new FakeAuthenticationService(FakeAuthenticationService.CreateToken());
        using var client = new XboxPartnerClient(CreateConfiguration(), http, authentication);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetGamesAsync("https://gateway.example", "seller", cancellationToken: cancellation.Token));
        Assert.Equal(0, authentication.TokenRequests);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetGamesAsync_CancellationEndsTheWaitForTheNextPagesToken()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            OkResponse("""{"games":[{"productId":"a"}],"continuationToken":"t1"}"""));
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var configuration = CreateConfiguration();
        var authentication = new Mock<AuthenticationService>(configuration) { CallBase = false };
        var tokenRequests = 0;
        authentication
            .Setup(service => service.AcquireTokenSilentAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken cancellationToken) =>
            {
                if (++tokenRequests == 1)
                {
                    return Task.FromResult<AuthenticationResult?>(FakeAuthenticationService.CreateToken());
                }

                // The second page's token never arrives, as when a refresh hangs, and the user
                // cancels; like MSAL, the request ends when its token is canceled.
                cancellation.Cancel();
                return new TaskCompletionSource<AuthenticationResult?>().Task.WaitAsync(cancellationToken);
            });
        using var client = new XboxPartnerClient(configuration, http, authentication.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetGamesAsync("https://gateway.example", "seller", cancellationToken: cancellation.Token)
                .WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(2, tokenRequests);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task NonSuccessResponse_ThrowsStructuredException()
    {
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            ReasonPhrase = "Not Found",
            Content = new StringContent("""{"detail":"missing"}"""),
        });
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var exception = await Assert.ThrowsAsync<XboxPartnerApiException>(
            () => client.GetSellersAsync("http://localhost:54848"));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Not Found", exception.ReasonPhrase);
        Assert.Equal("The request failed with HTTP 404 (Not Found).", exception.Message);
        Assert.Equal("""{"detail":"missing"}""", exception.ResponseBody);
        Assert.Equal(
            "http://localhost:54848/xboxpartner/v1/sellers",
            exception.RequestUri.AbsoluteUri);
    }

    [Fact]
    public async Task UnreadableErrorBody_KeepsTheStatusAndRetryAfter()
    {
        var configuration = CreateConfiguration(("XboxPartner:MaxResponseBytes", "3"));
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent("""{"code":"rate_limited"}"""),
        };
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
        var handler = new MockHttpMessageHandler(response);
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient, configuration);

        var exception = await Assert.ThrowsAsync<XboxPartnerApiException>(
            () => client.GetGamesAsync("http://localhost:54848", "1234567"));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), exception.RetryAfter);
        Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Contains(
            "Try again in 30 seconds.",
            XboxPartnerErrorGuidanceTests.Guidance(exception),
            StringComparison.Ordinal);
    }

    /// <summary>A body without a <c>Content-Length</c> is measured as it arrives.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResponseLargerThanConfiguredLimit_IsRejected(bool declaresLength)
    {
        var configuration = CreateConfiguration(
            ("XboxPartner:MaxResponseBytes", "3"));
        var content = new StringContent("four");
        if (!declaresLength)
        {
            content.Headers.ContentLength = null;
        }

        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient, configuration);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetSellersAsync("http://localhost:54848"));

        Assert.Equal(
            "The response exceeded the configured maximum size of 3 bytes. "
            + "Increase 'XboxPartner:MaxResponseBytes' to allow larger responses.",
            exception.Message);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public async Task Response_IsDecodedByItsByteOrderMark(string encodingName)
    {
        const string body = """{"sellers":[]}""";
        var encoding = Encoding.GetEncoding(encodingName);
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([.. encoding.GetPreamble(), .. encoding.GetBytes(body)]),
        });
        using var httpClient = new HttpClient(handler);
        using var client = CreateClient(httpClient);

        var result = await client.GetSellersAsync("http://localhost:54848");

        Assert.Equal(body, result.ResponseBody);
    }

    [Theory]
    [InlineData("gateway.example")]
    [InlineData("ftp://gateway.example")]
    [InlineData("http://gateway.example")]
    [InlineData("http://192.0.2.10:8080")]
    public void BuildRequestUri_RejectsRelativeNonHttpAndPlaintextRemoteBaseUrls(string baseUrl)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => XboxPartnerClient.BuildRequestUri(baseUrl, "xboxpartner/v1/sellers"));

        Assert.Contains("XboxPartner:BaseUrl", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://localhost:54848")]
    [InlineData("https://localhost:54847")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("https://gateway.example")]
    [InlineData("https://gateway.example ")]
    public void BuildRequestUri_AllowsHttpsAndLoopbackDevelopmentUrls(string baseUrl)
    {
        var uri = XboxPartnerClient.BuildRequestUri(baseUrl, "xboxpartner/v1/sellers");

        Assert.EndsWith("/xboxpartner/v1/sellers", uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("XboxPartner:MaxResponseBytes", "0", "positive number of bytes")]
    [InlineData("XboxPartner:TimeoutSeconds", "0", "positive number")]
    [InlineData("XboxPartner:TimeoutSeconds", "NaN", "positive number")]
    [InlineData("XboxPartner:TimeoutSeconds", "1e12", "positive number")]
    [InlineData("XboxPartner:TimeoutSeconds", "1e-9", "positive number")]
    public void Constructor_RejectsInvalidLimits(
        string key,
        string value,
        string expectedMessage)
    {
        var configuration = CreateConfiguration((key, value));

        var exception = Assert.Throws<InvalidOperationException>(
            () => new XboxPartnerClient(configuration));

        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    private static HttpResponseMessage OkResponse(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body) };

    internal static XboxPartnerClient CreateClient(
        HttpClient? httpClient,
        IConfiguration? configuration = null) =>
        new(
            configuration ?? CreateConfiguration(),
            httpClient,
            new FakeAuthenticationService(FakeAuthenticationService.CreateToken()));

    private static IConfiguration CreateConfiguration(
        params (string Key, string Value)[] values)
    {
        var settings = new Dictionary<string, string?>
        {
            ["AzureAd:ClientId"] = "client-id",
            ["AzureAd:TenantId"] = "common",
            ["AzureAd:Scopes"] = "scope",
        };
        foreach (var (key, value) in values)
        {
            settings[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }
}
