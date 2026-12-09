// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;
using XboxDevCLI.Commands;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public sealed class AgeRatingCommandTests
{
    private const string Ratings =
        """{"storeId":"9N0000000000","status":"Complete","ageRatings":[{"ratingSystem":"ESRB","level":"ESRB:E"},{"ratingSystem":"PEGI","level":"PEGI:3"}]}""";

    private const string Unrated =
        """{"storeId":"9N0000000000","status":"NotStarted","ageRatings":[{"ratingSystem":"Microsoft","level":"Microsoft:UR"}]}""";

    [Fact]
    public async Task Get_WritesTheAgeRatingsOfTheSellersGame()
    {
        var (handler, result) = await InvokeAsync(
            RoutingHttpHandler.Json(Ratings),
            "age-rating", "get", "--store-id", "9n0000000000", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Ratings, result.Stdout.Trim());
        Assert.Empty(TestEnvironment.WithoutEndpointWarnings(result.Stderr));
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/xboxpartner/v1/games/9N0000000000/age-ratings", request.Path);
        Assert.Equal("1234567", request.Header("X-DeveloperAccountId"));
    }

    [Fact]
    public async Task Get_ShowsALevelForEachRatingSystem()
    {
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));

        var (_, result) = await InvokeAsync(RoutingHttpHandler.Json(Ratings), "age-rating", "get", "--store-id", "9N0000000000");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            Lines(
                "Store ID   9N0000000000",
                "Status     Complete",
                "ESRB       E",
                "PEGI       3"),
            result.Stdout);
    }

    [Fact]
    public async Task Get_Table_WritesARowForEachRatingSystem()
    {
        var (_, result) = await InvokeAsync(
            RoutingHttpHandler.Json(Ratings), "age-rating", "get", "--store-id", "9N0000000000", "--output", "table");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("RATING SYSTEM", result.Stdout, StringComparison.Ordinal);
        Assert.Matches("9N0000000000 +Complete +ESRB +ESRB:E", result.Stdout);
        Assert.Matches("9N0000000000 +Complete +PEGI +PEGI:3", result.Stdout);
    }

    [Fact]
    public async Task Get_UnratedGame_SaysTheQuestionnaireIsNotComplete()
    {
        var (_, result) = await InvokeAsync(
            RoutingHttpHandler.Json(Unrated), "age-rating", "get", "--store-id", "9N0000000000", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Unrated, result.Stdout.Trim());
        Assert.Contains(
            "The age ratings questionnaire of game 9N0000000000 isn't complete (NotStarted). Complete it in Partner Center: "
                + "https://partner.microsoft.com/dashboard/products/9N0000000000/ageratings/summary",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_NoStatus_SaysTheRatingsMightNotBeFinal()
    {
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 200));

        var (_, result) = await InvokeAsync(
            RoutingHttpHandler.Json("""{"storeId":"9N0000000000","status":null,"ageRatings":[]}"""),
            "age-rating", "get", "--store-id", "9N0000000000");

        Assert.Equal(0, result.ExitCode);
        Assert.Matches("Ratings +", result.Stdout);
        Assert.Contains(
            "Partner Center didn't report the status of the age ratings questionnaire of game 9N0000000000, so its ratings might not be final.",
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        """{"title":"Game not found.","status":404,"code":"game_not_found"}""",
        HttpStatusCode.NotFound,
        "Product 9N0000000000 isn't a game, so it has no age ratings to read.")]
    [InlineData(
        """{"title":"Partner Center resource not found.","status":404}""",
        HttpStatusCode.NotFound,
        "select the game's seller in Partner Center")]
    [InlineData(
        """{"title":"Forbidden.","status":403,"detail":"Sign in as a user."}""",
        HttpStatusCode.Forbidden,
        "Sign in as a user.")]
    [InlineData(
        """{"title":"Partner Center request failed.","status":502}""",
        HttpStatusCode.BadGateway,
        "The age ratings of game 9N0000000000 couldn't be read. Try again later.")]
    [InlineData(
        """{"title":"Unauthorized.","status":401}""",
        HttpStatusCode.Unauthorized,
        "Authentication failed. Run 'xbox auth login' and retry.")]
    public async Task Get_Failure_SaysWhatWentWrong(string body, HttpStatusCode status, string message)
    {
        var (_, result) = await InvokeAsync(
            RoutingHttpHandler.Json(body, status), "age-rating", "get", "--store-id", "9N0000000000");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(message, result.Stderr, StringComparison.Ordinal);
        Assert.Matches($"Status +HTTP {(int)status}", result.Stderr);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("json-compact")]
    public async Task Get_Failure_Json_WritesTheErrorAsJsonWithTheExplanation(string format)
    {
        var (_, result) = await InvokeAsync(
            RoutingHttpHandler.Json(
                """{"title":"Game not found.","status":404,"code":"game_not_found"}""", HttpStatusCode.NotFound),
            "age-rating", "get", "--store-id", "9N0000000000", "--output", format);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        using var error = JsonDocument.Parse(result.Stderr[result.Stderr.IndexOf('{', StringComparison.Ordinal)..]);
        Assert.Equal(404, error.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("game_not_found", error.RootElement.GetProperty("code").GetString());
        Assert.Contains(
            "Product 9N0000000000 isn't a game",
            error.RootElement.GetProperty("detail").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeFailure_GameFoundByTitleId_NamesTheTitleId()
    {
        var exception = new XboxPartnerApiException(
            HttpStatusCode.NotFound,
            "Not Found",
            """{"title":"Partner Center resource not found.","status":404}""",
            new Uri("https://gateway.example/xboxpartner/v1/games/9N0000000000/age-ratings"));

        string? hint = AgeRatingCommandFactory.DescribeFailure(exception, "9N0000000000", "--title-id 1234ABCD");

        Assert.NotNull(hint);
        Assert.Contains("Check --title-id 1234ABCD.", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("--store-id", hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_Throttled_GivesTheRetryAdviceOnce()
    {
        var response = RoutingHttpHandler.Json("""{"title":"Too many requests.","status":429}""", HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(5));

        var (_, result) = await InvokeAsync(response, "age-rating", "get", "--store-id", "9N0000000000");

        Assert.Equal(1, result.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(result.Stderr, "Try again in 5 seconds"));
    }

    [Fact]
    public async Task Get_Rejected_DoesNotPointToVerbose()
    {
        var (_, result) = await InvokeAsync(
            RoutingHttpHandler.Json("""{"title":"Invalid Store ID.","status":400}""", HttpStatusCode.BadRequest),
            "age-rating", "get", "--store-id", "9N0000000000");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Invalid Store ID.", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--verbose", result.Stderr, StringComparison.Ordinal);
    }

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));

    private static async Task<(RoutingHttpHandler Handler, CapturedInvocation Result)> InvokeAsync(
        HttpResponseMessage response, params string[] arguments)
    {
        var handler = new RoutingHttpHandler(_ => response);
        var auth = new FakeAuthenticationService(FakeAuthenticationService.CreateToken());
        using var httpClient = new HttpClient(handler, disposeHandler: false);
        var root = Program.BuildRootCommand();
        string[] args = [.. arguments, "--base-url", "https://gateway.example", "--seller-id", "1234567"];

        var oldOut = Console.Out;
        var oldError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Program.XboxPartnerClientFactory = configuration => new XboxPartnerClient(configuration, httpClient, auth);
            ContextResolver.ReadIdentityAsync = _ => SignedInIdentity.FromCacheAsync(auth, CancellationToken.None);
            var parseResult = await Program.ResolveContextAsync(root.Parse(args, Program.NoResponseFileConfig), args);
            int exitCode = parseResult is null ? 1 : await parseResult.InvokeAsync(
                new System.CommandLine.InvocationConfiguration { EnableDefaultExceptionHandler = false });
            return (handler, new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString()));
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
            Program.XboxPartnerClientFactory = null;
            TestEnvironment.Reset();
        }
    }

    private sealed record CapturedInvocation(int ExitCode, string Stdout, string Stderr);
}
