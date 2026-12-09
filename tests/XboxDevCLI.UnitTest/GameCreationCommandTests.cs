// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text.Json;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class GameCreationCommandTests
{
    private const string Accepted =
        """{"jobId":"job-1","status":"notStarted","result":"pending","game":null,"errors":null}""";
    private const string Running =
        """{"jobId":"job-1","status":"running","result":"pending","game":null,"errors":null}""";
    private const string Succeeded =
        """{"jobId":"job-1","status":"completed","result":"succeeded","game":{"productId":"00000000000000000042"},"errors":null}""";
    private const string SucceededWithoutDetails =
        """{"jobId":"job-1","status":"completed","result":"succeeded","game":null,"errors":null}""";
    private const string SucceededWithOmittedFields =
        """{"jobId":"job-1","status":"completed","result":"succeeded"}""";
    private const string SucceededWithErrors =
        """{"jobId":"job-1","status":"completed","result":"succeeded","game":{"productId":"00000000000000000042"},"errors":[{"code":"serviceUnavailable","message":"Enablement is incomplete."}]}""";
    private const string SucceededWithFullSummary =
        """{"jobId":"job-1","status":"completed","result":"succeeded","game":{"productId":"00000000000000000042","storeId":"9N0000000000","xboxTitleId":"FFFFFFFF","SCID":"00000000-0000-0000-0000-0000FFFFFFFF","primaryDevelopmentSandbox":"TESTSB.42","name":"Nod Arena","packageIdentityName":"Nod.Arena","packageIdentityPublisher":"CN=Nod Publishers","packageFamilyName":"Nod.Arena_123","msaAppId":null},"errors":null}""";
    private const string Failed =
        """{"jobId":"job-1","status":"completed","result":"failed","game":null,"errors":[{"code":"invalidRequest","message":"The name is reserved.","details":[{"code":"businessValidationError","message":"Another publisher."}]}]}""";
    private const string NoXboxGameProgram =
        """{"jobId":"job-1","status":"completed","result":"failed","errors":[{"code":"badRequest","message":"The request is invalid.","details":[{"code":"invalidRequest","message":"The product (11111111-2222-3333-4444-555555555555, publisher: 1234567) didn't pass validation; provisioning has been aborted. Details: SupportedDeviceFamilies has disallowed selection(s): xbox.","details":null}]}]}""";
    private const string XboxGameProgramNote =
        "Your Partner Center account can't create games for XBOX consoles without an XBOX game program, such as ID@XBOX: https://developer.microsoft.com/games/partner";
    private const string PcGameNote =
        "To create a PC game instead, run 'xbox game create' again with only --supported-device desktop.";
    private static readonly string[] CreateArguments =
        ["game", "create", "--name", "Nod Arena", "--supported-device", "xbox"];
    private const string NoGameCreated =
        ", so no game was created. It's safe to address the error and run the create again.";

    [Theory]
    [InlineData("--confirm", 0)]
    [InlineData("--yes", 0)]
    [InlineData("-y", 0)]
    [InlineData("--confirm", 1)]
    [InlineData("--yes", 1)]
    [InlineData("-y", 1)]
    [InlineData("--confirm", 2)]
    [InlineData("--yes", 2)]
    [InlineData("-y", 2)]
    public async Task ConfirmationAliases_WorkAtEveryCommandDepth(string alias, int position)
    {
        var handler = Handler(Succeeded);
        var args = CreateArguments.ToList();
        args.Insert(position, alias);
        var result = await InvokeAsync(handler, args.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("[y/N]", result.Stderr);
    }

    [Theory]
    [InlineData(false, "", false)]
    [InlineData(true, "n", false)]
    [InlineData(true, "", false)]
    [InlineData(true, "OK", false)]
    [InlineData(true, "y", true)]
    [InlineData(true, "yes", true)]
    [InlineData(true, "Y", true)]
    public async Task Confirmation_FailsClosedOrPromptsOnStderr(
        bool interactive, string answer, bool accepted)
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler, CreateArguments, interactive, answer);

        Assert.Equal(accepted ? 0 : 1, result.ExitCode);
        Assert.Equal(accepted ? 1 : 0, handler.Requests.Count);
        Assert.Contains("! Create | Can't be undone | A game can't be deleted", StepRowText.Flat(result.Stderr));
        Assert.DoesNotContain("POST ", result.Stderr);
        Assert.DoesNotContain("/xboxpartner/v1/games", result.Stderr);
        Assert.DoesNotContain("""{"name":"Nod Arena","deviceFamilies":["xbox"]}""", result.Stderr);
        Assert.Matches("Confirm +Create \"Nod Arena\"\\?", result.Stderr);
        Assert.Equal(interactive, result.Stderr.Contains("[y/N]", StringComparison.Ordinal));
        Assert.DoesNotContain("[y/N]", result.Stdout);
        if (!accepted)
        {
            Assert.Empty(result.Stdout);
        }
    }

    [Fact]
    public async Task CtrlCAtTheConfirmation_ExitsQuietlyWith130AndSendsNothingEvenWithAYes()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = Handler(Succeeded);
        var reader = new CtrlCReader(cancellation);

        var result = await InvokeAsync(
            handler, CreateArguments, interactive: true, cancellationToken: cancellation.Token, reader: reader);

        Assert.Equal(130, result.ExitCode);
        Assert.Equal(1, reader.Reads);
        Assert.Empty(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.EndsWith("? Confirm     Create \"Nod Arena\"?         [y/N] " + Environment.NewLine, result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirmation_ShowsTheGameAndThatItCantBeUndone()
    {
        using var _ = Terminal.TerminalStream.Simulate(
            new Terminal.TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--supported-device", "desktop"], interactive: true, input: "n");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Equal(
            string.Concat(new[]
            {
                "✓ Game        Nod Arena                   XBOX · PC · seller seller-1",
                "! Create      Can't be undone             A game can't be deleted",
                string.Empty,
                "? Confirm     Create \"Nod Arena\"?         [y/N] ✗ Confirm     Canceled                    No game was created.",
            }.Select(line => line + Environment.NewLine)),
            TestEnvironment.WithoutEndpointWarnings(result.Stderr));
    }

    [Fact]
    public async Task NoInput_AtATerminal_RefusesWithoutAsking()
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler, ["--no-input", .. CreateArguments], interactive: true, input: "y\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.DoesNotContain("[y/N]", result.Stderr);
        Assert.Contains("Run again with --confirm (--yes, -y)", result.Stderr);
    }

    [Fact]
    public async Task NoInput_WithConfirm_CreatesWithoutAsking()
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler, [.. CreateArguments, "--no-input", "--confirm"], interactive: true);

        Assert.Equal(0, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("[y/N]", result.Stderr);
    }

    [Fact]
    public async Task LocalFalse_DoesNotInheritRootConfirmation()
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(
            handler, ["--confirm", .. CreateArguments, "--confirm", "false"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Contains("Run again with --confirm", result.Stderr);
    }

    [Fact]
    public async Task Create_MapsNamedInputsAndPreservesCompactJson()
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler,
            ["game", "create", "--name", "  Nod Arena  ", "--supported-device", "XBOX",
                "--supported-device", "Desktop", "--sandbox-id", "TESTSB.42",
                "--confirm", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Succeeded, result.Stdout.Trim());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/xboxpartner/v1/games", request.RequestUri!.AbsolutePath);
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal("seller-1", Assert.Single(request.Headers["X-DeveloperAccountId"]));
        Assert.Equal("Bearer access-token", Assert.Single(request.Headers["Authorization"]));
        Assert.True(Guid.TryParse(Assert.Single(request.Headers["x-ms-correlation-id"]), out _));
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("Nod Arena", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("TESTSB.42", body.RootElement.GetProperty("sandboxId").GetString());
        Assert.Equal(["xbox", "desktop"],
            body.RootElement.GetProperty("deviceFamilies").EnumerateArray().Select(value => value.GetString()));
        Assert.False(body.RootElement.TryGetProperty("serviceManagementId", out _));
    }

    [Fact]
    public async Task Create_OmitsUnspecifiedSandboxId()
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(0, result.ExitCode);
        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.False(body.RootElement.TryGetProperty("sandboxId", out _));
        Assert.False(body.RootElement.TryGetProperty("serviceManagementId", out _));
    }

    [Theory]
    [InlineData(true, "json")]
    [InlineData(true, "json-compact")]
    [InlineData(true, "JSON-COMPACT")]
    [InlineData(true, "Json-Compact")]
    [InlineData(true, "JSON")]
    [InlineData(false, "json")]
    [InlineData(false, "json-compact")]
    [InlineData(false, "JSON-COMPACT")]
    [InlineData(false, "Json-Compact")]
    [InlineData(false, "JSON")]
    public async Task JobOutput_DisplaysGameBeforeErrors(bool create, string format)
    {
        const string response =
            """{"jobId":"job-1","status":"completed","result":"succeeded","errors":[{"code":"enablementFailed","details":[{"code":"nested"}]}],"game":{"productId":"000123","xboxTitleId":"FFFFFFFF","SCID":"00000000-0000-0000-0000-0000FFFFFFFF","primaryDevelopmentSandbox":"TESTSB.42"},"extra":{"value":true}}""";
        var handler = create ? Handler(Accepted, response) : Handler(response);
        string[] args = create
            ? [.. CreateArguments, "--confirm", "--output", format]
            : ["game", "job", "get", "job-1", "--output", format];

        var result = await InvokeAsync(handler, args);

        Assert.Equal(0, result.ExitCode);
        using var actual = JsonDocument.Parse(result.Stdout);
        using var expected = JsonDocument.Parse(response);
        Assert.Equal(
            ["jobId", "status", "result", "game", "extra", "errors"],
            actual.RootElement.EnumerateObject().Select(property => property.Name));
        foreach (var property in expected.RootElement.EnumerateObject())
        {
            Assert.True(JsonElement.DeepEquals(
                property.Value, actual.RootElement.GetProperty(property.Name)));
        }
        Assert.Equal(
            string.Equals(format, "json", StringComparison.OrdinalIgnoreCase),
            result.Stdout.Trim().Contains('\n'));
    }

    [Theory]
    [InlineData(true, "json-compact")]
    [InlineData(true, "JSON-COMPACT")]
    [InlineData(true, "Json-Compact")]
    [InlineData(false, "json-compact")]
    [InlineData(false, "JSON-COMPACT")]
    [InlineData(false, "Json-Compact")]
    public async Task MalformedJobResponse_HonorsCompactOutputCaseInsensitively(bool create, string format)
    {
        const string body = """
            {
              "jobId": "job-1",
              "status": false
            }
            """;
        string[] args = create
            ? [.. CreateArguments, "--confirm", "--output", format]
            : ["game", "job", "get", "job-1", "--output", format];

        var result = await InvokeAsync(Handler(body), args);

        Assert.Equal(create ? 3 : 1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(
            """{"jobId":"job-1","status":false}""" + Environment.NewLine,
            result.Stderr);
    }

    [Theory]
    [InlineData("""{"jobId":"job-1","errors":null,"game":null}""",
        """{"jobId":"job-1","game":null,"errors":null}""")]
    [InlineData("""{"jobId":"job-1","errors":null}""",
        """{"jobId":"job-1","errors":null}""")]
    [InlineData("""{"jobId":"job-1","game":null}""",
        """{"jobId":"job-1","game":null}""")]
    [InlineData("""{"jobId":"job-1"}""", """{"jobId":"job-1"}""")]
    [InlineData(
        """{"jobId":"job-1","game":{"xboxTitleId":null,"SCID":null,"primaryDevelopmentSandbox":null}}""",
        """{"jobId":"job-1","game":{"xboxTitleId":null,"SCID":null,"primaryDevelopmentSandbox":null}}""")]
    public async Task JobOutput_PreservesNullAndOmittedFields(string response, string expected)
    {
        var result = await InvokeAsync(
            Handler(response), ["game", "job", "get", "job-1", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.Stdout.Trim());
    }

    [Theory]
    [InlineData(true, "json")]
    [InlineData(true, "json-compact")]
    [InlineData(false, "json")]
    [InlineData(false, "json-compact")]
    public async Task JobOutput_PreservesDeviceFamilies(bool create, string format)
    {
        foreach (var fields in new[]
        {
            "",
            "\"deviceFamilies\":null",
            "\"deviceFamilies\":[]",
            "\"deviceFamilies\":[\"xbox\",\"desktop\"]",
            "\"deviceFamilies\":[\"FutureDevice\",\"Desktop\",\"xbox\",\"FutureDevice\"]",
        })
        {
            var response =
                """{"jobId":"job-1","status":"completed","result":"succeeded","game":{""" + fields + "}}";
            var handler = create ? Handler(Accepted, response) : Handler(response);
            string[] args = create
                ? [.. CreateArguments, "--confirm", "--output", format]
                : ["game", "job", "get", "job-1", "--output", format];

            var result = await InvokeAsync(handler, args);

            Assert.Equal(0, result.ExitCode);
            using var output = JsonDocument.Parse(result.Stdout);
            using var expected = JsonDocument.Parse(response);
            Assert.True(JsonElement.DeepEquals(expected.RootElement, output.RootElement));
        }
    }

    public static TheoryData<string[]> InvalidInputs => new(new string[][]
    {
        ["game", "create"],
        ["game", "create", "--name", "Game"],
        ["game", "create", "--supported-device", "xbox"],
        ["game", "create", "Game", "xbox"],
        [.. CreateArguments, "--supported-device", "mobile"],
        [.. CreateArguments, "--supported-device", "9999"],
        ["game", "job", "get"],
        ["game", "job", "get", " "],
        ["game", "job", "get", "job-1", "--poll-interval", "5"],
    });

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public async Task InvalidInputs_FailBeforeAuthentication(string[] args)
    {
        var handler = Handler(Succeeded);
        var auth = CreateAuth();
        var result = await InvokeAsync(handler, args, auth: auth);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, auth.TokenRequests);
    }

    [Theory]
    [InlineData("--service-management-id", "tree-id")]
    [InlineData("--no-wait", null)]
    [InlineData("--wait-timeout", "120")]
    [InlineData("--poll-interval", "5")]
    public async Task RemovedOptions_AreRejectedBeforeAuthentication(string option, string? value)
    {
        var handler = Handler(Succeeded);
        var auth = CreateAuth();
        var args = new List<string>(CreateArguments) { "--confirm", option };
        if (value != null)
        {
            args.Add(value);
        }

        var result = await InvokeAsync(handler, args.ToArray(), auth: auth);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(option, result.Stderr);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, auth.TokenRequests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task InvalidSeller_FailsBeforeAuthentication(string sellerId)
    {
        var handler = Handler(Succeeded);
        var auth = CreateAuth();
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm"], auth: auth, sellerId: sellerId);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, auth.TokenRequests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Game")]
    public async Task Create_DoesNotValidateNameOrSandboxLocally(string name)
    {
        var sandbox = new string('s', 257);
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler,
            ["game", "create", "--name", name, "--supported-device", "xbox",
                "--sandbox-id", sandbox, "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        using var json = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal(name.Trim(), json.RootElement.GetProperty("name").GetString());
        Assert.Equal(sandbox, json.RootElement.GetProperty("sandboxId").GetString());
    }

    [Fact]
    public async Task Create_ForwardsLongNamesAndOpaqueSellerIds()
    {
        var name = new string('n', 201);
        var seller = "seller/ " + new string('s', 129);
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler,
            ["game", "create", "--name", name, "--supported-device", "desktop", "--confirm"],
            sellerId: $" {seller} ");

        Assert.Equal(0, result.ExitCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(seller, Assert.Single(request.Headers["X-DeveloperAccountId"]));
        using var json = JsonDocument.Parse(request.Body!);
        Assert.Equal(name, json.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Create_LeavesDuplicateDeviceValidationToService()
    {
        var handler = Handler(Succeeded);
        var result = await InvokeAsync(handler,
            [.. CreateArguments, "--supported-device", "XBOX", "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        using var json = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal("""["xbox","xbox"]""", json.RootElement.GetProperty("deviceFamilies").GetRawText());
    }

    [Theory]
    [InlineData("xbox,desktop")]
    [InlineData("1")]
    public async Task SupportedDevice_RefusesCommaListsAndNumbersBeforeAuthentication(string device)
    {
        var handler = Handler(Succeeded);
        var auth = CreateAuth();
        var result = await InvokeAsync(handler,
            ["game", "create", "--name", "Nod Arena", "--supported-device", device, "--confirm"], auth: auth);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            $"--supported-device must be xbox or desktop, not '{device}'. " +
            "For both, repeat the option: --supported-device xbox --supported-device desktop.",
            result.Stderr);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, auth.TokenRequests);
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("http://gateway.example")]
    public async Task InvalidGateway_FailsBeforeAuthentication(string baseUrl)
    {
        var handler = Handler(Succeeded);
        var auth = CreateAuth();
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm"], auth: auth, baseUrl: baseUrl);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Equal(0, auth.TokenRequests);
    }

    [Fact]
    public async Task Timeout_PreservesJobIdAndCorrelationBeforeReturning()
    {
        var handler = Handler(Enumerable.Repeat(Running, 25).ToArray());
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm", "--output", "json"]);
        Assert.Equal(4, result.ExitCode);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Matches("✓ Submit +Job job-1 +Correlation ID response-correlation", result.Stderr);
        Assert.Contains("game job get job-1 --seller-id seller-1 --base-url https://gateway.example", result.Stderr);
        Assert.DoesNotContain("x-ms-correlation-id: response-correlation", result.Stderr);
        Assert.Empty(result.Stdout);
    }

    [Fact]
    public async Task Timeout_RecoveryCommandKeepsTheProfile()
    {
        var handler = Handler(Enumerable.Repeat(Running, 25).ToArray());
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm", "--profile", "default"]);

        Assert.Equal(4, result.ExitCode);
        Assert.Contains(
            "xbox game job get job-1 --seller-id seller-1 --base-url https://gateway.example --profile default",
            result.Stderr);
    }

    [Fact]
    public async Task Polling_SubmitsExactlyOnceAndFinishes()
    {
        var handler = Handler(Running, Running, Succeeded);
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm", "--verbose"]);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Contains("✓ Submit      Job job-1", result.Stderr);
        Assert.Contains("Submitting game creation for seller seller-1.", result.Stderr);
        Assert.Contains("Reading game creation job job-1.", result.Stderr);
        Assert.StartsWith("● Created     Nod Arena", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", result.Stderr.Replace(Environment.NewLine, "\n"));
    }

    [Fact]
    public async Task Polling_DoesNotPrintStatusRequestCorrelationId()
    {
        var completed = Response(Succeeded);
        completed.Headers.Remove("x-ms-correlation-id");
        completed.Headers.Add("x-ms-correlation-id", "poll-correlation");
        var handler = new XboxPartnerHttpMessageHandler(
            Response(Accepted, HttpStatusCode.Accepted), completed);

        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Succeeded, result.Stdout.Trim());
        Assert.Matches("✓ Submit +Job job-1 +Correlation ID response-correlation", result.Stderr);
        Assert.DoesNotContain("x-ms-correlation-id:", result.Stderr);
        Assert.DoesNotContain("poll-correlation", result.Stderr);
    }

    [Theory]
    [InlineData(Succeeded, 0)]
    [InlineData(SucceededWithoutDetails, 0)]
    [InlineData(SucceededWithOmittedFields, 0)]
    [InlineData(SucceededWithErrors, 0)]
    [InlineData(SucceededWithFullSummary, 0)]
    [InlineData(Failed, 2)]
    public async Task Create_PollsAcceptedJobAndPreservesUpdatedContract(string completed, int exitCode)
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response(Accepted, HttpStatusCode.Accepted),
            Response(Running),
            Response(completed));
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm", "--output", "json-compact"]);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(completed, result.Stdout.Trim());
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.All(handler.Requests.Skip(1), request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/xboxpartner/v1/jobs/job-1", request.RequestUri!.AbsolutePath);
        });
        Assert.DoesNotContain("could not be verified", result.Stderr);
    }

    [Fact]
    public async Task Create_AcceptsOmittedGameAndErrorsThroughoutPolling()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response("""{"jobId":"job-1","status":"notStarted","result":"pending"}""", HttpStatusCode.Accepted),
            Response("""{"jobId":"job-1","status":"running","result":"pending"}"""),
            Response(SucceededWithOmittedFields));

        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(SucceededWithOmittedFields, result.Stdout.Trim());
        Assert.Equal(3, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Progress_CoversSubmissionAndRemainsVisibleThroughoutPolling()
    {
        var handler = new ProgressObservingHandler();
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm", "--output", "json-compact"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(3, handler.Count);
        Assert.Equal(Succeeded, result.Stdout.Trim());
        const string message = "✓ Submit      Job job-1";
        var submitted = result.Stderr.IndexOf(message, StringComparison.Ordinal);
        Assert.True(result.Stderr.IndexOf("[request 1 completed]", StringComparison.Ordinal) < submitted);
        Assert.True(submitted < result.Stderr.IndexOf("[request 2 started]", StringComparison.Ordinal));
        Assert.Equal(submitted, result.Stderr.LastIndexOf(message, StringComparison.Ordinal));
        Assert.DoesNotContain("\r", result.Stderr.Replace(Environment.NewLine, "\n"));
        Assert.DoesNotContain("\u001b", result.Stderr[submitted..], StringComparison.Ordinal);
        Assert.True(result.Stderr.IndexOf("[request 3 completed]", StringComparison.Ordinal)
            < result.Stderr.IndexOf("✓ Status      Completed                   Job job-1", StringComparison.Ordinal));
    }

    // At a terminal that can redraw, the wait shows while it runs, and the result says how it ended and names the job.
    [Fact]
    public async Task Create_AtATerminal_LeavesNoStepRowsOnceTheWaitFinishes()
    {
        using var _ = TestEnvironment.SimulateLiveTerminal();

        var result = await InvokeAsync(Handler(Accepted, Running, Succeeded), [.. CreateArguments, "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            string.Concat(new[]
            {
                "● Created     Nod Arena",
                "  Job ID      job-1",
                "  Product ID  00000000000000000042",
            }.Select(line => line + Environment.NewLine)),
            result.Stdout);
        Assert.DoesNotContain("✓ Submit", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("job-1", result.Stderr, StringComparison.Ordinal);

        // The rows that say what it creates stay, with the confirmation as a settled row.
        Assert.Equal(
            [
                "✓ Game | Nod Arena | XBOX · seller seller-1",
                "! Create | Can't be undone | A game can't be deleted",
                "✓ Confirm | Create \"Nod Arena\"? | --confirm",
            ],
            StepRowText.FlatLines(System.Text.RegularExpressions.Regex.Replace(result.Stderr, "\u001b\\[[0-9;]*m", string.Empty))
                .Where(line => line.Contains(" | ", StringComparison.Ordinal))
                .Take(3));
    }

    // A terminal that can't redraw, such as with TERM=dumb, shows no spinner, so it gets the job at once.
    [Fact]
    public async Task Create_AtATerminalThatCantRedraw_ShowsTheJobAtOnce()
    {
        using var _ = TerminalStream.Simulate(
            new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));

        var result = await InvokeAsync(Handler(Accepted, Running, Succeeded), [.. CreateArguments, "--confirm"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Matches("✓ Submit +Job job-1 +Correlation ID response-correlation", result.Stderr);
    }

    [Fact]
    public async Task Create_AtATerminal_ShowsTheJobBeforeTheStatusReadThatFailed()
    {
        using var _ = TestEnvironment.SimulateLiveTerminal();
        var handler = new XboxPartnerHttpMessageHandler(
            Response(Running), Response("""{"title":"boom"}""", HttpStatusCode.InternalServerError));

        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);

        Assert.Equal(GameCommandFactory.WaitEndedExitCode, result.ExitCode);
        Assert.Matches("✓ Submit +Job job-1 +Correlation ID response-correlation", result.Stderr);
        var submitted = result.Stderr.IndexOf("✓ Submit", StringComparison.Ordinal);
        var failed = result.Stderr.IndexOf("Status      Failed", StringComparison.Ordinal);
        Assert.True(submitted < failed, result.Stderr);
        Assert.True(
            failed < result.Stderr.IndexOf("submitted, but its status could not be read", StringComparison.Ordinal),
            result.Stderr);
    }

    [Theory]
    [InlineData("failed", 2)]
    [InlineData("timeout", GameCommandFactory.WaitEndedExitCode)]
    public async Task Create_AtATerminal_ShowsTheJobWhenTheGameIsntCreated(string ending, int exitCode)
    {
        using var _ = TestEnvironment.SimulateLiveTerminal();
        var handler = ending == "failed" ? Handler(Accepted, Failed) : Handler(Enumerable.Repeat(Running, 25).ToArray());

        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Matches("✓ Submit +Job job-1 +Correlation ID response-correlation", result.Stderr);
    }

    [Fact]
    public async Task Timeout_UsesFixedTwoMinuteWaitAndFiveSecondIntervalWithoutResubmitting()
    {
        var handler = Handler(Enumerable.Repeat(Running, 25).ToArray());
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(4, result.ExitCode);
        Assert.Equal(24, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Contains("not finished within 120 seconds", result.Stderr);
        Assert.Contains("game job get job-1", result.Stderr);
    }

    [Fact]
    public async Task PollingFailure_ReportsAcceptedSubmissionAndRecovery()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response(Running), Response("""{"title":"boom"}""", HttpStatusCode.InternalServerError));
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(4, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Contains("submitted, but its status could not be read", result.Stderr);
        Assert.Contains("game job get job-1", result.Stderr);
        Assert.Contains("response-correlation", result.Stderr);
        Assert.Single(result.Stderr.Split(Environment.NewLine),
            line => line.Contains("HTTP 500", StringComparison.Ordinal));
        Assert.Matches("Detail +boom", result.Stderr);
    }

    [Theory]
    [InlineData("""{"jobId":"job-1","status":true}""")]
    [InlineData("<html>bad response</html>")]
    public async Task MalformedSubmission_FailsWithGameListRecovery(string body)
    {
        var handler = Handler(body);
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(3, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(handler.Requests);
        Assert.Contains("Do not resubmit", result.Stderr);
        Assert.Contains("game list", result.Stderr);
        Assert.DoesNotContain("game job get", result.Stderr);
        Assert.Contains("response-correlation", result.Stderr);
    }

    [Theory]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task RedirectedSubmission_IsUncertainAndNotResubmitted(HttpStatusCode status)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response("{}", status));
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(3, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(handler.Requests);
        Assert.Contains("Do not resubmit", result.Stderr);
        Assert.Contains("game list", result.Stderr);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest,
        """{"title":"Unusable sandbox.","status":400,"code":"sandbox_unusable","detail":"Sandbox 'ABCDEF.1' can't be used by a new game."}""",
        "Sandbox 'ABCDEF.1' can't be used by a new game.")]
    [InlineData(HttpStatusCode.BadRequest,
        """{"title":"One or more validation errors occurred.","status":400,"detail":"The name is too long.","errors":{"name":["Too long."]}}""",
        "The name is too long.")]
    [InlineData(HttpStatusCode.Unauthorized, """{"detail":"The token expired."}""", "The token expired.")]
    [InlineData(HttpStatusCode.Forbidden, """{"detail":"No access to the seller."}""", "No access to the seller.")]
    [InlineData(HttpStatusCode.NotFound, """{"detail":"Not found."}""", "Not found.")]
    [InlineData(HttpStatusCode.Conflict, """{"detail":"The name is taken."}""", "The name is taken.")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"detail":"Slow down."}""", "Slow down.")]
    [InlineData(HttpStatusCode.GatewayTimeout,
        """{"title":"Partner Center timed out.","status":504,"code":"sandbox_check_timeout","detail":"Partner Center didn't answer the check of sandbox 'ABCDEF.1' within 10 seconds, so the game wasn't submitted. Send the create again."}""",
        "so the game wasn't submitted. Send the create again.")]
    public async Task RefusedSubmission_SaysNoGameWasCreated(HttpStatusCode status, string body, string detail)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(body, status));
        var result = await InvokeAsync(handler, [.. CreateArguments, "--sandbox-id", "ABCDEF.1", "--confirm"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(handler.Requests);
        Assert.Contains($"The service didn't accept the request{NoGameCreated}", result.Stderr, StringComparison.Ordinal);
        Assert.Contains(detail, result.Stderr, StringComparison.Ordinal);
        Assert.Contains("response-correlation", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Do not resubmit", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("game list", result.Stderr, StringComparison.Ordinal);
        StepRowText.AssertFailed(result.Stderr, "Submit");
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout, "")]
    [InlineData(HttpStatusCode.InternalServerError, """{"detail":"boom"}""")]
    [InlineData(HttpStatusCode.BadGateway, "")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.GatewayTimeout, "")]
    [InlineData(HttpStatusCode.GatewayTimeout, """{"title":"Timed out.","code":"some_other_code"}""")]
    [InlineData(HttpStatusCode.InternalServerError, """{"code":"sandbox_check_timeout"}""")]
    [InlineData(HttpStatusCode.BadGateway, """{"code":"sandbox_unusable"}""")]
    public async Task ServerErrorOrTimeout_LeavesTheOutcomeUnknown(HttpStatusCode status, string body)
    {
        var handler = new XboxPartnerHttpMessageHandler(Response(body, status));
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(3, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(handler.Requests);
        Assert.Contains("it is unknown whether the game was created. Do not resubmit.", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("game list", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("no game was created", result.Stderr, StringComparison.Ordinal);
        StepRowText.AssertOutcomeUnknown(result.Stderr, "Submit");
    }

    [Fact]
    public async Task UnsentSubmission_SaysNoGameWasCreated()
    {
        var handler = Handler(Accepted);
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"], auth: CreateAuth(signedIn: false));
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Empty(handler.Requests);
        Assert.Contains($"The request wasn't sent{NoGameCreated}", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Not signed in. Run 'xbox auth login' first.", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Do not resubmit", result.Stderr, StringComparison.Ordinal);
        StepRowText.AssertFailed(result.Stderr, "Submit");
    }

    [Fact]
    public async Task CancelBeforeSending_SaysNoGameWasCreated()
    {
        using var cancellation = new CancellationTokenSource();
        var auth = new FakeAuthenticationService(FakeAuthenticationService.CreateToken())
        {
            OnTokenRequest = token =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            },
        };
        var handler = Handler(Accepted);
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm"], auth: auth, cancellationToken: cancellation.Token);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Empty(handler.Requests);
        Assert.EndsWith(
            "Canceled before the request was sent, so no game was created." + Environment.NewLine,
            result.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelAfterSending_WritesTheSentCorrelationId()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new RoutingHttpHandler(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        var result = await InvokeAsync(
            handler, [.. CreateArguments, "--confirm"], cancellationToken: cancellation.Token);
        Assert.Equal(3, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("it is unknown whether the game was created. Do not resubmit.", result.Stderr, StringComparison.Ordinal);
        StepRowText.AssertOutcomeUnknown(result.Stderr, "Submit");
        TestAccountCommandTests.AssertCorrelationIdWrittenOnce(
            result.Stderr, Assert.Single(handler.Requests).Header("x-ms-correlation-id")!);
    }

    [Fact]
    public async Task UnsafeSubmittedJobId_IsSanitizedOnStderrAndRecoveryListsGames()
    {
        const string unsafeAccepted =
            """{"jobId":"\u001b[31mjob-1\r\nForged: done","status":"notStarted","result":"pending","game":null,"errors":null}""";
        var submitted = Response(unsafeAccepted);
        submitted.Headers.Remove("x-ms-correlation-id");
        submitted.Headers.TryAddWithoutValidation("x-ms-correlation-id", "corr\u001b[2J-1");
        var handler = new XboxPartnerHttpMessageHandler(
            submitted, Response("""{"title":"boom"}""", HttpStatusCode.InternalServerError));

        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);

        Assert.Equal(4, result.ExitCode);
        Assert.Matches(@"✓ Submit +Job \[31mjob-1Forged: done +Correlation ID corr\[2J-1", result.Stderr);
        Assert.Matches(@"· Wait +Up to 120 seconds +Job \[31mjob-1Forged: done", result.Stderr);
        Assert.DoesNotContain("\u001b", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(
            result.Stderr.Split('\n'), line => line.TrimEnd('\r').StartsWith("Forged", StringComparison.Ordinal));
        Assert.Contains("game list", result.Stderr);
        Assert.Contains("The job ID can't be shown safely", result.Stderr);
        Assert.DoesNotContain("Check its status with", result.Stderr);
        Assert.DoesNotContain("game job get", result.Stderr);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("%1B%5B31mjob-1%0D%0AForged", handler.Requests[1].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task UnsafeCompletedJobId_IsSanitizedOnCompletionLine()
    {
        const string unsafeFailed =
            """{"jobId":"job-2\u001b]0;title\u0007\r\nForged","status":"completed","result":"failed","game":null,"errors":null}""";
        var handler = Handler(Accepted, unsafeFailed);

        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Matches("Job ID +job-2]0;titleForged", result.Stdout);
        Assert.DoesNotContain("\u001b", result.Stderr + result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", result.Stderr + result.Stdout, StringComparison.Ordinal);
        Assert.Contains("game job get job-1", result.Stderr);
    }

    [Fact]
    public async Task UnsafeSubmittedJobId_WithFailedJob_RecoveryListsGames()
    {
        const string unsafeFailed =
            """{"jobId":"\u001b[31mjob-3\r\nForged","status":"completed","result":"failed","game":null,"errors":null}""";
        var handler = Handler(unsafeFailed);

        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("The job ID can't be shown safely, so list recent games to review it.", result.Stderr);
        Assert.Contains("game list", result.Stderr);
        Assert.DoesNotContain("game job get", result.Stderr);
        Assert.DoesNotContain("Don't resubmit", result.Stderr);
        Assert.DoesNotContain("\u001b", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TerminalFailure_UsesExitTwo()
    {
        var handler = Handler(Failed);
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(2, result.ExitCode);
        Assert.StartsWith("✗ Failed      Nod Arena                   The game wasn't created", result.Stdout, StringComparison.Ordinal);
        Assert.Matches("Error +invalidRequest · The name is reserved\\.", result.Stdout);
        Assert.Matches("Error +businessValidationError · Another publisher\\.", result.Stdout);
        Assert.Contains("Review the job with:", result.Stderr);
        Assert.DoesNotContain("XBOX game program", result.Stderr);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Create_WithoutAnXboxGameProgram_SaysWhyAndKeepsTheJob()
    {
        var result = await InvokeAsync(
            Handler(Accepted, NoXboxGameProgram), [.. CreateArguments, "--confirm", "--output", "json-compact"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(NoXboxGameProgram, result.Stdout.Trim());
        Assert.Contains(XboxGameProgramNote, result.Stderr);
        Assert.Contains(PcGameNote, result.Stderr);
        Assert.DoesNotContain("Review the job", result.Stderr);
    }

    [Fact]
    public async Task JobGet_WithoutAnXboxGameProgram_SaysWhy()
    {
        var result = await InvokeAsync(Handler(NoXboxGameProgram), ["game", "job", "get", "job-1"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Matches(
            "Error +invalidRequest · The product .* SupportedDeviceFamilies has disallowed selection\\(s\\): xbox\\.",
            result.Stdout);
        Assert.Contains(XboxGameProgramNote, result.Stderr);
        Assert.Contains(PcGameNote, result.Stderr);
    }

    [Theory]
    [InlineData(Accepted, 0)]
    [InlineData(Running, 0)]
    [InlineData(Succeeded, 0)]
    [InlineData(SucceededWithoutDetails, 0)]
    [InlineData(SucceededWithOmittedFields, 0)]
    [InlineData(SucceededWithErrors, 0)]
    [InlineData(SucceededWithFullSummary, 0)]
    [InlineData(Failed, 2)]
    public async Task JobGet_ReturnsStructuredResponseAndCorrectExit(
        string response, int exitCode)
    {
        var handler = Handler(response);
        var result = await InvokeAsync(handler,
            ["game", "job", "get", "job /? id", "--output", "json-compact", "--data-only"]);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(response, result.Stdout.Trim());
        Assert.DoesNotContain("x-ms-correlation-id", result.Stderr);
        Assert.DoesNotContain("response-correlation", result.Stderr);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.EndsWith("/xboxpartner/v1/jobs/job%20%2F%3F%20id", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task JobGet_RetrievalFailureIsDistinctFromTerminalFailure()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Response("""{"title":"no such job"}""", HttpStatusCode.NotFound));
        var result = await InvokeAsync(handler, ["game", "job", "get", "job-1", "--verbose"]);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("no such job", result.Stderr);
        Assert.Contains("response-correlation", result.Stderr);
        Assert.DoesNotContain("seller endpoint", result.Stderr);
        Assert.DoesNotContain("Check its status", result.Stderr);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("get")]
    public async Task UndeclaredTableOutput_IsRejectedBeforeAnyRequest(string action)
    {
        var handler = Handler(Succeeded);
        string[] args = action == "create"
            ? [.. CreateArguments, "--confirm", "--output", "table"]
            : ["game", "job", action, "job-1", "--output", "table"];
        var result = await InvokeAsync(handler, args, throughMain: true);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("job")]
    [InlineData("job get")]
    public async Task HelpRoutes_AreEquivalent(string path)
    {
        var segments = path.Split(' ');
        var first = await InvokeAsync(
            Handler(Succeeded), ["game", .. segments, "--help"], addScope: false);
        var second = await InvokeAsync(
            Handler(Succeeded), ["help", "game", .. segments], addScope: false);
        Assert.Equal(0, first.ExitCode);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(first.Stdout, second.Stdout);
        Assert.DoesNotContain("/xboxpartner/", first.Stdout);
        Assert.DoesNotContain("Calls:", first.Stdout);
        if (path == "create")
        {
            Assert.Contains("can't delete a game",
                string.Join(' ', first.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            Assert.DoesNotContain("--service-management-id", first.Stdout);
            Assert.DoesNotContain("--no-wait", first.Stdout);
            Assert.DoesNotContain("--wait-timeout", first.Stdout);
            Assert.DoesNotContain("--poll-interval", first.Stdout);
        }
    }

    /// <summary>
    /// <c>XBOX_SELLER_ID</c> names the seller without a sign-in lookup. It isn't on the command
    /// line, so the irreversible create says which seller it uses and where it came from, even
    /// confirmed.
    /// </summary>
    [Fact]
    public async Task EnvironmentSeller_IsUsedWithoutIdentityLookupAndNamed()
    {
        var previous = SetSellerVariable("2222222");
        try
        {
            var handler = Handler(Succeeded);
            var auth = CreateAuth();
            var result = await InvokeAsync(
                handler, [.. CreateArguments, "--confirm"], sellerId: null, auth: auth);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("2222222",
                Assert.Single(Assert.Single(handler.Requests).Headers["X-DeveloperAccountId"]));
            Assert.Matches("^· Context +--seller-id 2222222 +XBOX_SELLER_ID", TestEnvironment.WithoutEndpointWarnings(result.Stderr));
            Assert.Equal(0, auth.AccountRequests);
            Assert.Equal(1, auth.TokenRequests);
        }
        finally
        {
            RestoreSellerVariable(previous);
        }
    }

    /// <summary>
    /// <c>--seller-id</c> wins over <c>XBOX_SELLER_ID</c> and the saved seller, without a sign-in
    /// lookup, and isn't announced the way an implicit seller is.
    /// </summary>
    [Fact]
    public async Task SellerFlag_WinsOverTheEnvironmentAndSavedSellerWithoutIdentityLookup()
    {
        var previous = SetSellerVariable("2222222");
        var directory = await SaveSellerAsync();
        try
        {
            var handler = Handler(Succeeded);
            var auth = CreateAuth();
            var result = await InvokeAsync(
                handler, [.. CreateArguments, "--confirm"], auth: auth, stateDirectory: directory);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("seller-1",
                Assert.Single(Assert.Single(handler.Requests).Headers["X-DeveloperAccountId"]));
            Assert.DoesNotContain("Using --seller-id", result.Stderr);
            Assert.Equal(0, auth.AccountRequests);
            Assert.Equal(1, auth.TokenRequests);
        }
        finally
        {
            RestoreSellerVariable(previous);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedSeller_IsResolvedByIdentityAndGateway(bool saved)
    {
        var previous = SetSellerVariable(null);
        var directory = saved
            ? await SaveSellerAsync()
            : Path.Combine(Path.GetTempPath(), $"game-seller-tests-{Guid.NewGuid():N}");
        try
        {
            var handler = Handler(Succeeded);
            var result = await InvokeAsync(handler,
                [.. CreateArguments, "--confirm"],
                sellerId: null, stateDirectory: directory);
            Assert.Equal(saved ? 0 : 1, result.ExitCode);
            if (!saved)
            {
                Assert.Contains(
                    "No seller-id is set. Pass --seller-id, set XBOX_SELLER_ID, or run "
                    + "'xbox context set seller-id <value>'.",
                    result.Stderr);
                Assert.DoesNotContain("Creating the game", result.Stderr);
                Assert.Empty(handler.Requests);
            }
            else
            {
                Assert.Equal("7654321",
                    Assert.Single(Assert.Single(handler.Requests).Headers["X-DeveloperAccountId"]));

                // The seller isn't on the command line, so the irreversible create says which one
                // it uses and where it came from, on stderr, even with --confirm.
                Assert.Matches("^· Context +--seller-id 7654321 +saved context", TestEnvironment.WithoutEndpointWarnings(result.Stderr));
            }
        }
        finally
        {
            RestoreSellerVariable(previous);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>
    /// Signed out with no seller from anywhere, there's nothing saved to fall back on and
    /// <c>context set</c> would need a sign-in too, so the error says to sign in.
    /// </summary>
    [Fact]
    public async Task NoSeller_NotSignedInAsksForASignIn()
    {
        var previous = SetSellerVariable(null);
        try
        {
            var handler = Handler(Succeeded);
            var auth = CreateAuth(signedIn: false);
            var result = await InvokeAsync(
                handler, [.. CreateArguments, "--confirm"], sellerId: null, auth: auth);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Not signed in. Run 'xbox auth login' first.", result.Stderr);
            Assert.DoesNotContain("Creating the game", result.Stderr);
            Assert.Empty(handler.Requests);
            Assert.Equal(0, auth.TokenRequests);
        }
        finally
        {
            RestoreSellerVariable(previous);
        }
    }

    [Fact]
    public async Task Recovery_PreservesAuthenticationOverrides()
    {
        var handler = Handler(Enumerable.Repeat(Running, 25).ToArray());
        var result = await InvokeAsync(handler,
            [.. CreateArguments, "--confirm", "--client-id", "client-override",
                "--tenant-id", "tenant-override", "--scopes", "api://scope/.default"]);
        Assert.Equal(4, result.ExitCode);
        Assert.Contains("xbox game job get job-1 --seller-id seller-1 --base-url https://gateway.example " +
            "--client-id client-override --tenant-id tenant-override --scopes api://scope/.default", result.Stderr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_DoesNotResubmitAndReportsRecovery(bool afterSubmission)
    {
        // With afterSubmission, the submission is answered; every other request is interrupted.
        var requests = 0;
        var handler = new RoutingHttpHandler(_ => afterSubmission && ++requests == 1
            ? Response(Running)
            : throw new TaskCanceledException("Simulated interrupted request."));
        var result = await InvokeAsync(handler, [.. CreateArguments, "--confirm"]);
        Assert.Equal(afterSubmission ? 4 : 3, result.ExitCode);
        // An interrupted status read is retried as a transient failure until the limit; the submission never is.
        Assert.Equal(afterSubmission ? 1 + XboxPartnerPoller.MaxConsecutiveReadFailures : 1, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Empty(result.Stdout);
        Assert.Contains(afterSubmission ? "game job get job-1" : "game list", result.Stderr);
        Assert.Contains(afterSubmission ? "Stopped waiting" : "Do not resubmit", result.Stderr);
    }

    private static XboxPartnerHttpMessageHandler Handler(params string[] responses) =>
        new(responses.Select(response => Response(response)).ToArray());

    private static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        response.Headers.Add("x-ms-correlation-id", "response-correlation");
        return response;
    }

    /// <summary>
    /// A sign-in whose token cache holds tenant <c>test-tenant</c>, user <c>user</c>, the
    /// identity saved sellers are looked up for; signed out when <paramref name="signedIn"/> is
    /// <c>false</c>.
    /// </summary>
    private static FakeAuthenticationService CreateAuth(bool signedIn = true) =>
        new(signedIn ? FakeAuthenticationService.CreateToken(tenantId: "test-tenant") : null);

    /// <summary>
    /// Sets <c>XBOX_SELLER_ID</c> to <paramref name="value"/>, or unsets it, and unsets
    /// <c>XBOX_PROFILE</c>, returning what they were so <see cref="RestoreSellerVariable"/> can put
    /// them back.
    /// </summary>
    private static (string? Seller, string? Profile) SetSellerVariable(string? value)
    {
        var previous = (
            Environment.GetEnvironmentVariable("XBOX_SELLER_ID"),
            Environment.GetEnvironmentVariable(ContextProfiles.EnvironmentVariable));
        Environment.SetEnvironmentVariable("XBOX_SELLER_ID", value);
        Environment.SetEnvironmentVariable(ContextProfiles.EnvironmentVariable, null);
        return previous;
    }

    private static void RestoreSellerVariable((string? Seller, string? Profile) previous)
    {
        Environment.SetEnvironmentVariable("XBOX_SELLER_ID", previous.Seller);
        Environment.SetEnvironmentVariable(ContextProfiles.EnvironmentVariable, previous.Profile);
    }

    /// <summary>
    /// Saves seller 7654321 for test-tenant/user on the test gateway, in a new state directory,
    /// and returns the directory.
    /// </summary>
    private static async Task<string> SaveSellerAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"game-seller-tests-{Guid.NewGuid():N}");
        await new ContextStore(Path.Combine(directory, ContextStore.FileName)).UpdateAsync(
            new SignedInIdentity("test-tenant", "user"),
            [new ContextChange("seller-id", "https://gateway.example", "7654321")]);
        return directory;
    }

    private static async Task<CapturedInvocation> InvokeAsync(
        HttpMessageHandler handler,
        string[] arguments,
        bool interactive = false,
        string input = "",
        AuthenticationService? auth = null,
        string? sellerId = "seller-1",
        string baseUrl = "https://gateway.example",
        bool addScope = true,
        bool throughMain = false,
        string? stateDirectory = null,
        CancellationToken cancellationToken = default,
        TextReader? reader = null)
    {
        auth ??= CreateAuth();
        using var httpClient = new HttpClient(handler);
        var clock = DateTimeOffset.UnixEpoch;
        var dependencies = new XboxPartnerJobDependencies(
            (delay, token) =>
            {
                token.ThrowIfCancellationRequested();
                clock += delay;
                return Task.CompletedTask;
            },
            () => clock,
            TerminalPrompt.Default with { IsTerminal = () => interactive });

        var root = Program.BuildRootCommand(gameCommandFactory: () => GameCommandFactory.Create(
            configuration => new XboxPartnerClient(configuration, httpClient, auth),
            dependencies));
        var args = new List<string>(arguments);
        if (addScope)
        {
            args.AddRange(["--base-url", baseUrl]);
            if (sellerId != null)
            {
                args.AddRange(["--seller-id", sellerId]);
            }
        }

        var oldOut = Console.Out;
        var oldError = Console.Error;
        var oldIn = Console.In;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var stdin = reader ?? new StringReader(input);
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Console.SetIn(stdin);

            // Context values come from the state directory given, for the account auth signs in as.
            ContextResolver.ReadIdentityAsync = _ => SignedInIdentity.FromCacheAsync(auth, CancellationToken.None);
            if (stateDirectory is not null)
            {
                ContextStore.DefaultDirectory = () => stateDirectory;
            }

            var parseResult = throughMain
                ? null
                : await Program.ResolveContextAsync(root.Parse(args.ToArray(), Program.NoResponseFileConfig), args);
            var exitCode = throughMain
                ? await Program.Main(args.ToArray())
                : parseResult is null ? 1 : await parseResult.InvokeAsync(cancellationToken: cancellationToken);
            return new CapturedInvocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
            Console.SetIn(oldIn);
            TestEnvironment.Reset();
        }
    }

    private sealed record CapturedInvocation(int ExitCode, string Stdout, string Stderr);

    private sealed class ProgressObservingHandler : HttpMessageHandler
    {
        internal int Count { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            Console.Error.Write($"[request {Count} started]");
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            Console.Error.Write($"[request {Count} completed]");
            return Response(Count < 3 ? Running : Succeeded);
        }
    }
}
