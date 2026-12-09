// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using XboxDevCLI.Commands;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class XboxPartnerCommandTests
{
    private const string Scid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    [Theory]
    [InlineData("seller", "list")]
    [InlineData("game", "list")]
    [InlineData("game", "get", "1234ABCD")]
    public async Task Throttled_ReportsTheWait(params string[] args)
    {
        var client = new FakeXboxPartnerClient
        {
            Exception = new XboxPartnerApiException(
                HttpStatusCode.TooManyRequests, "Too Many Requests", string.Empty,
                new Uri("https://nodpublishers.com/request"),
                retryAfter: TimeSpan.FromSeconds(29.2)),
        };

        var result = await InvokeAsync(
            client, args[0] == "game" ? [.. args, "--seller-id", "1234567"] : args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("The request was throttled. Try again in 30 seconds.", result.Stderr, StringComparison.Ordinal);
    }

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));

    [Fact]
    public async Task SellerList_ShowsEachSellerByDefault()
    {
        var client = new FakeXboxPartnerClient
        {
            SellersResponse = """{"sellers":[{"sellerId":"1234567","name":"Nod Publishers"},{"sellerId":"7654321","name":"Lucerne Publishing"}],"isStub":false}""",
        };
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));

        var result = await InvokeAsync(client, ["seller", "list"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            Lines(
                "NAME                SELLER ID",
                "Nod Publishers      1234567",
                "Lucerne Publishing  7654321",
                string.Empty,
                "2 sellers"),
            result.Stdout);
    }

    [Fact]
    public async Task GatewayFailure_IsARowNamingTheErrorWithARowPerDetail()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"title":"Forbidden","detail":"Not one of your sellers."}"""),
        };
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));

        var result = await InvokeAsync(new XboxPartnerHttpMessageHandler(response), ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            Lines(
                "✗ Error       The authenticated user or CLI application is not authorized for this request.",
                "  Status      HTTP 403 (Forbidden)",
                "  Detail      Not one of your sellers."),
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    // The service's response for an unknown Partner Center user.
    private const string NoSellerBody =
        """{"title":"This account isn't set up in Partner Center.","status":403,"detail":"To fix this: 1) If you already use Partner Center, sign in with that account. 2) If your studio uses Partner Center, ask an owner or manager to add you, then sign in with the work account they add. 3) If you're new to XBOX development, sign up at https://developer.microsoft.com/games/partner/signup and join Partner Center when it asks you to.","code":"partner_center_user_not_found"}""";

    [Fact]
    public async Task NoSeller_ShowsWhereToStart()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(NoSellerBody) };
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 120));

        var result = await InvokeAsync(new XboxPartnerHttpMessageHandler(response), ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith(
            Lines(
                "✗ Seller      Your account doesn't belong to a Partner Center seller.",
                "              If you use Partner Center, sign in with that account.",
                "              If your studio uses Partner Center, ask an owner or manager to add you.",
                "              If you're new to XBOX development, sign up at https://developer.microsoft.com/games/partner/signup",
                "  Status      HTTP 403 (Forbidden)") + "  Detail      To fix this:",
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Fact]
    public async Task NoSeller_WithoutTheCode_ShowsWhereToStart()
    {
        const string body = """{"title":"Seller lookup failed.","status":403,"detail":"XBOX services couldn't find a Partner Center user for the account you signed in with."}""";
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(body) };
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 120));

        var result = await InvokeAsync(new XboxPartnerHttpMessageHandler(response), ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith(
            Lines(
                "✗ Seller      Your account doesn't belong to a Partner Center seller.",
                "              If you use Partner Center, sign in with that account."),
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Fact]
    public async Task NoSeller_JsonOutputStillWritesRows()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(NoSellerBody) };

        var result = await InvokeAsync(new XboxPartnerHttpMessageHandler(response), ["seller", "list", "--output", "json-compact"]);

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith(
            "✗ Seller      Your account doesn't belong to a Partner Center seller.",
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Theory]
    [InlineData("terminal")]
    [InlineData("json")]
    public async Task SellerList_Empty_ShowsWhereToStart(string format)
    {
        var client = new FakeXboxPartnerClient { SellersResponse = """{"sellers":[]}""" };

        var result = await InvokeAsync(client, ["seller", "list", "--output", format]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("! Seller      Your account doesn't belong to a Partner Center seller.", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("https://developer.microsoft.com/games/partner/signup", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Partner Center seller", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SellerList_AuthenticationFailurePrintsOnlyTheMessage()
    {
        var exception = new MsalServiceException("invalid_client", "AADSTS7000215: Invalid client secret.");
        var client = new FakeXboxPartnerClient { Exception = exception };

        var result = await InvokeAsync(client, ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Equal("✗ Error       " + exception.Message + Environment.NewLine, result.Stderr);
    }

    /// <summary>
    /// A bug, such as using a disposed object, isn't reported as a failed request. It reaches the error
    /// boundary, which leaves it to System.CommandLine to report with its stack trace.
    /// </summary>
    [Theory]
    [InlineData("xbl", "config", "status", "--scid", Scid, "--sandbox-id", "XDKS.1")]
    [InlineData("xbl", "config", "list", "--scid", Scid)]
    [InlineData("xbl", "config", "diff", "--scid", Scid, "--sandbox-id", "XDKS.1")]
    [InlineData("xbl", "config", "history", "--scid", Scid, "--sandbox-id", "XDKS.1")]
    [InlineData("xbl", "schema", "get", "--type", "userstats")]
    [InlineData("xbl", "schema", "list")]
    [InlineData("seller", "list")]
    public async Task ABugIsReportedWithItsStackTrace(params string[] args)
    {
        var handler = new RoutingHttpHandler(_ => throw new ObjectDisposedException("client"));

        var result = await InvokeAsync(handler, args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.StartsWith("Unhandled exception: System.ObjectDisposedException", result.Stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// A schema type the client refuses, such as "..", is reported as a failed request rather than as a bug,
    /// and nothing is sent.
    /// </summary>
    [Theory]
    [InlineData("get")]
    [InlineData("list")]
    public async Task SchemaTypeTheClientRefuses_IsReportedAsAFailedRequest(string command)
    {
        var handler = new RoutingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        var result = await InvokeAsync(handler, ["xbl", "schema", command, "--type", ".."]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Equal(
            "Request failed: Schema type must be a non-empty path segment other than '.' or '..'. (Parameter 'schemaType')",
            TestAccountCommandTests.Row(result.Stderr, "Error"));
        Assert.Empty(handler.Requests);
    }

    /// <summary>
    /// A request that times out is still reported by the command, with the correlation ID it was sent with.
    /// </summary>
    [Theory]
    [InlineData("Request timed out.", "xbl", "config", "status", "--scid", Scid, "--sandbox-id", "XDKS.1")]
    [InlineData("Request timed out.", "xbl", "config", "list", "--scid", Scid)]
    [InlineData("Request failed: ", "xbl", "schema", "get", "--type", "userstats")]
    [InlineData("Request failed: ", "xbl", "schema", "list")]
    public async Task ATimeoutIsReportedAsAFailedRequest(string reason, params string[] args)
    {
        var handler = new RoutingHttpHandler(_ => throw new TaskCanceledException("timeout"));

        var result = await InvokeAsync(handler, args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        string correlationId = Assert.Single(Assert.Single(handler.Requests).Headers[XboxPartnerClient.CorrelationIdHeader]);
        Assert.StartsWith(reason, TestAccountCommandTests.Row(result.Stderr, "Error"), StringComparison.Ordinal);
        Assert.Equal(correlationId, TestAccountCommandTests.Row(result.Stderr, "Correlation ID"));
    }

    /// <summary>A schema command writes a failure's message the way the error boundary does, without escape sequences.</summary>
    [Fact]
    public async Task SchemaFailure_IsWrittenSafelyForTheTerminal()
    {
        var handler = new RoutingHttpHandler(_ => throw new HttpRequestException("The connection was reset.\u001b[2J"));

        var result = await InvokeAsync(handler, ["xbl", "schema", "get", "--type", "userstats"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("Request failed: The connection was reset.[2J", TestAccountCommandTests.Row(result.Stderr, "Error"));
    }

    /// <summary>A schema list that isn't the JSON expected is an unreadable response, reported as a failed request.</summary>
    [Theory]
    [InlineData("null", "xbl", "schema", "get", "--type", "userstats")]
    [InlineData("<html>", "xbl", "schema", "list")]
    public async Task SchemaListThatIsNotJson_IsReportedAsAFailedRequest(string body, params string[] args)
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(body));

        var result = await InvokeAsync(handler, args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.StartsWith("Request failed: ", TestAccountCommandTests.Row(result.Stderr, "Error"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("seller", "list")]
    [InlineData("game", "list")]
    [InlineData("game", "get", "1234ABCD")]
    public async Task RequestTimeout_KeepsTheTimeoutMessage(params string[] args)
    {
        var client = new FakeXboxPartnerClient { Exception = new TaskCanceledException("Transport timeout.") };

        var result = await InvokeAsync(
            client, args[0] == "game" ? [.. args, "--seller-id", "1234567"] : args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Equal("✗ Error       The request timed out." + Environment.NewLine, result.Stderr);
    }

    [Theory]
    [InlineData(true, "seller", "list")]
    [InlineData(false, "seller", "list")]
    [InlineData(true, "game", "get", "1234ABCD")]
    [InlineData(false, "game", "get", "1234ABCD")]
    public async Task TransportFailure_PrintsTheSentCorrelationId(bool timeout, params string[] args)
    {
        Exception exception = timeout
            ? new TaskCanceledException("Transport timeout.")
            : new HttpRequestException("The connection was reset.");
        exception.Data[XboxPartnerClient.CorrelationIdHeader] = "sent-correlation";
        var client = new FakeXboxPartnerClient { Exception = exception };

        var result = await InvokeAsync(
            client, args[0] == "game" ? [.. args, "--seller-id", "1234567"] : args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Equal(
            Lines(
                $"✗ Error           {(timeout ? "The request timed out." : "The connection was reset.")}",
                "  Correlation ID  sent-correlation"),
            result.Stderr);
    }

    [Theory]
    [InlineData("seller", "list")]
    [InlineData("game", "list")]
    [InlineData("game", "get", "1234ABCD")]
    public async Task CallerCancellation_IsNotReportedAsALocalFailure(params string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        var client = new FakeXboxPartnerClient
        {
            OnRequest = () => cancellation.Cancel(),
            Exception = new TaskCanceledException("Caller cancellation must not be formatted as a local failure."),
        };

        var result = await InvokeAsync(
            client, args[0] == "game" ? [.. args, "--seller-id", "1234567"] : args, cancellation.Token);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.DoesNotContain(client.Exception.Message, result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("timed out", result.Stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// Program.FormatOutput returns unparseable input unchanged, so an HTML or truncated 2xx
    /// body would otherwise reach stdout with a success exit code.
    /// </summary>
    [Fact]
    public async Task SellerList_RejectsNonJsonSuccessBody()
    {
        var client = new FakeXboxPartnerClient
        {
            SellersResponse = "<html><body>gateway</body></html>",
        };

        var result = await InvokeAsync(client, ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout.Trim());
        Assert.Contains("was not valid JSON", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SellerList_TableShowsSellerIdAndNameColumns()
    {
        var client = new FakeXboxPartnerClient
        {
            SellersResponse = """
                {"sellers":[{"sellerId":"1234567","name":"Nod Publishers"}],"isStub":false}
                """,
        };

        var result = await InvokeAsync(
            client,
            ["seller", "list", "--output", "table"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("SELLER ID", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("NAME", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("1234567", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Nod Publishers", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\"sellers\"", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SellerList_NotFoundReturnsFailureAndStatus()
    {
        var client = new FakeXboxPartnerClient
        {
            Exception = new XboxPartnerApiException(
                HttpStatusCode.NotFound,
                "Not Found",
                string.Empty,
                new Uri("https://gateway.example/xboxpartner/v1/sellers")),
        };

        var result = await InvokeAsync(client, ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("The seller list could not be retrieved.", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("HTTP 404 (Not Found)", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("no sellers are associated", result.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SellerList_RejectsPlaintextRemoteGatewayBeforeSendingTheToken()
    {
        var client = new FakeXboxPartnerClient();

        var result = await InvokeAsync(
            client,
            ["seller", "list", "--base-url", "http://gateway.example"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("XboxPartner:BaseUrl", result.Stderr, StringComparison.Ordinal);

        // The guard must run before the client is reached, so the bearer token is never
        // put on the wire in plaintext.
        Assert.Null(client.LastBaseUrl);
    }

    [Fact]
    public async Task SellerList_VerboseEchoesJsonGatewayBody()
    {
        var client = new FakeXboxPartnerClient
        {
            Exception = new XboxPartnerApiException(
                HttpStatusCode.BadRequest,
                "Bad Request",
                """{"detail":"Seller id has an invalid format."}""",
                new Uri("https://gateway.example/xboxpartner/v1/sellers")),
        };

        var result = await InvokeAsync(
            client,
            ["seller", "list", "--verbose", "--output", "json-compact"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            """"detail": "Seller id has an invalid format."""",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task SellerList_VerbosePassesThroughNonJsonGatewayBody()
    {
        var client = new FakeXboxPartnerClient
        {
            Exception = new XboxPartnerApiException(
                HttpStatusCode.BadGateway,
                "Bad Gateway",
                "<html>gateway down</html>",
                new Uri("https://gateway.example/xboxpartner/v1/sellers")),
        };

        var result = await InvokeAsync(client, ["seller", "list", "--verbose"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("<html>gateway down</html>", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SellerList_WithoutVerboseOmitsRawGatewayBody()
    {
        var client = new FakeXboxPartnerClient
        {
            Exception = new XboxPartnerApiException(
                HttpStatusCode.BadGateway,
                "Bad Gateway",
                "<html>gateway down</html>",
                new Uri("https://gateway.example/xboxpartner/v1/sellers")),
        };

        var result = await InvokeAsync(client, ["seller", "list"]);

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("<html>", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveBaseUrl_WithoutConfigurationOrOptionReportsAnActionableError(bool withOption)
    {
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("probe");
        command.Options.Add(baseUrlOption);
        var configuration = new ConfigurationBuilder().Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => withOption
                ? XboxPartnerCommandSupport.ResolveBaseUrl(command.Parse([]), baseUrlOption, configuration)
                : XboxPartnerCommandSupport.ResolveBaseUrl(configuration));

        Assert.Contains("XBOX_XBOXPARTNER__BASEURL", exception.Message, StringComparison.Ordinal);
        Assert.Contains("XBOX_XBOXPARTNER__BASEURL", exception.Message, StringComparison.Ordinal);
        if (withOption)
        {
            Assert.Contains("--base-url", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ResolveBaseUrl_UsesTheBuiltInGateway()
    {
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("probe");
        command.Options.Add(baseUrlOption);
        var configuration = TestSettings.BuiltIn();

        var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(
            command.Parse([]),
            baseUrlOption,
            configuration);

        Assert.Equal(GatewayBaseUrl, baseUrl);
        Assert.StartsWith("https://", baseUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveBaseUrl_OptionOverridesConfiguredValue()
    {
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("probe");
        command.Options.Add(baseUrlOption);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["XboxPartner:BaseUrl"] = "http://127.0.0.1:9000",
            })
            .Build();

        var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(
            command.Parse(["--base-url", "http://localhost:54848"]),
            baseUrlOption,
            configuration);

        Assert.Equal("http://localhost:54848", baseUrl);
    }

    [Fact]
    public void ResolveBaseUrl_TrimsTrailingSlashFromConfiguredValue()
    {
        var baseUrlOption = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("probe");
        command.Options.Add(baseUrlOption);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["XboxPartner:BaseUrl"] = "http://localhost:54848/",
            })
            .Build();

        var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(
            command.Parse([]),
            baseUrlOption,
            configuration);

        Assert.Equal("http://localhost:54848", baseUrl);
    }

    [Fact]
    public void ResolveBaseUrl_ConfigurationOnlyOverloadRequiresAConfiguredGateway()
    {
        var configuration = new ConfigurationBuilder().Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => XboxPartnerCommandSupport.ResolveBaseUrl(configuration));

        Assert.Contains("XBOX_XBOXPARTNER__BASEURL", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveBaseUrl_ConfigurationOnlyOverloadTrimsTrailingSlash()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["XboxPartner:BaseUrl"] = "http://localhost:54848/",
            })
            .Build();

        string baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);

        Assert.Equal("http://localhost:54848", baseUrl);
    }

    /// <summary>
    /// A recovery command repeats <c>--base-url</c> only when it was given, not the built-in URL.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" --base-url https://gateway.example")]
    public void BuildRecoveryCommand_KeepsTheBaseUrlOnlyWhenGiven(string baseUrlOption)
    {
        var result = Program.BuildRootCommand().Parse(
            $"playtest get 11111111-2222-3333-4444-555555555555 --store-id 9N0000000000{baseUrlOption}",
            Program.NoResponseFileConfig);

        Assert.Equal(
            $"xbox playtest list --store-id 9N0000000000 --seller-id 1234567{baseUrlOption}",
            XboxPartnerCommandSupport.BuildRecoveryCommand(result, "playtest list --store-id 9N0000000000", "1234567"));
    }

    /// <summary>
    /// The gateway URL the commands under test resolve to, read from the built-in settings
    /// rather than hardcoded, so these tests stay aligned with whatever configuration ships.
    /// </summary>
    private static readonly string GatewayBaseUrl = ResolveShippedGatewayBaseUrl();

    private static string ResolveShippedGatewayBaseUrl()
    {
        var baseUrl = TestSettings.BuiltIn("XboxPartner:BaseUrl");
        Assert.False(
            string.IsNullOrWhiteSpace(baseUrl),
            "The built-in settings must include XboxPartner:BaseUrl; the seller commands have no code default.");
        return baseUrl!.TrimEnd('/');
    }

    private static async Task<CapturedInvocation> InvokeAsync(
        FakeXboxPartnerClient client,
        string[] args,
        CancellationToken cancellationToken = default)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);

        try
        {
            var root = Program.BuildRootCommand(
                () => SellerCommandFactory.Create(_ => client),
                gameCommandFactory: () => GameCommandFactory.Create(_ => client));
            var exitCode = await root.Parse(args, Program.NoResponseFileConfig)
                .InvokeAsync(cancellationToken: cancellationToken);
            return new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record CapturedInvocation(int ExitCode, string Stdout, string Stderr);

    /// <summary>
    /// Runs <paramref name="args"/> through the root command, with every XBOX services client sending its
    /// requests to <paramref name="handler"/>.
    /// </summary>
    private static async Task<CapturedInvocation> InvokeAsync(HttpMessageHandler handler, string[] args)
    {
        using var httpClient = new HttpClient(handler);
        XboxPartnerClient CreateClient(IConfiguration configuration) =>
            new(configuration, httpClient, () => Task.FromResult<string?>("caller-token"));
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = CreateClient;
        try
        {
            var root = Program.BuildRootCommand(() => SellerCommandFactory.Create(CreateClient));
            var exitCode = await root.Parse(args, Program.NoResponseFileConfig).InvokeAsync();
            return new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed class FakeXboxPartnerClient : IXboxPartnerClient
    {
        public Task<XboxPartnerGameCreationJob> CreateGameAsync(
            string baseUrl, string sellerId, CreateXboxGameRequest request,
            CancellationToken cancellationToken = default, Action<string>? onSending = null) =>
            throw new NotSupportedException();

        public Task<XboxPartnerGameCreationJob> GetGameCreationJobAsync(
            string baseUrl, string sellerId, string jobId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string SellersResponse { get; init; } = """{"sellers":[],"isStub":false}""";

        public Exception? Exception { get; init; }

        public Action? OnRequest { get; init; }

        public string? LastBaseUrl { get; private set; }

        public Task<XboxPartnerSellersResult> GetSellersAsync(
            string baseUrl,
            CancellationToken cancellationToken = default)
        {
            LastBaseUrl = baseUrl;
            OnRequest?.Invoke();
            if (Exception != null)
            {
                throw Exception;
            }

            return Task.FromResult(new XboxPartnerSellersResult(SellersResponse));
        }

        public Task<string> GetGamesAsync(
            string baseUrl,
            string sellerId,
            string? titleId = null,
            string? storeId = null,
            string? keyword = null,
            CancellationToken cancellationToken = default,
            Action<int>? pageRead = null)
        {
            OnRequest?.Invoke();
            if (Exception != null)
            {
                throw Exception;
            }

            return Task.FromResult("""{"games":[]}""");
        }

        public void Dispose()
        {
        }
    }
}
