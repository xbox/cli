// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Text;
using System.Text.Json;
using XboxDevCLI.Commands;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class TestAccountDeleteCommandTests : IDisposable
{
    public TestAccountDeleteCommandTests()
    {
        TestAccountCommandFactory.Dependencies = TestAccountSecretReaderTests.Dependencies();
    }

    public void Dispose()
    {
        TestAccountCommandFactory.Dependencies = TestAccountCommandDependencies.Default;
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Help_NamesTheSellerDefault()
    {
        var handler = new XboxPartnerHttpMessageHandler();

        Invocation result = await InvokeAsync(["test-account", "batch", "delete", "--help"], handler);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(handler.Requests);
        string help = string.Join(' ', result.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("XBOX_SELLER_ID", help, StringComparison.Ordinal);
        Assert.DoesNotContain("'seller set'", help, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_NoWaitSendsOneDeleteAndPrintsTheAnswer()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion(retryAfterSeconds: 30));

        Invocation result = await InvokeAsync([.. DeleteArgs("--confirm", "--no-wait"), "--output", "json"], handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("/xboxpartner/v1/testaccounts/batches/42", request.RequestUri!.AbsolutePath);
        Assert.Equal("?sellerId=1234567", request.RequestUri!.Query);
        Assert.Null(request.Body);
        using JsonDocument output = JsonDocument.Parse(result.Stdout);
        Assert.Equal("deleting", output.RootElement.GetProperty("state").GetString());
        Assert.Equal("del-1", output.RootElement.GetProperty("jobId").GetString());
        Assert.Matches("✓ Delete +Batch 42 +Job del-1", result.Stderr);
        Assert.Contains("· Next        xbox test-account batch get 42 --seller-id 1234567", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_AllowNotMineSendsTheQueryFlag()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion());

        Invocation result = await InvokeAsync(DeleteArgs("--yes", "--no-wait", "--allow-not-mine"), handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal("?sellerId=1234567&allowNotMine=true", Assert.Single(handler.Requests).RequestUri!.Query);
    }

    [Fact]
    public async Task Delete_WaitsUntilTheBatchIsGone()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Deletion(),
            Batch(jobId: "del-1"),
            Problem(HttpStatusCode.NotFound, "test_account_batch_not_found"));

        Invocation result = await InvokeAsync([.. DeleteArgs("-y"), "--output", "json"], handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("/xboxpartner/v1/testaccounts/batches/42", handler.Requests[1].RequestUri!.AbsolutePath);
        using JsonDocument output = JsonDocument.Parse(result.Stdout);
        Assert.Equal(TestAccountCommandFactory.DeletedState, output.RootElement.GetProperty("state").GetString());
        Assert.Equal("ABCD-tester", output.RootElement.GetProperty("emailTemplate").GetString());
        Assert.Matches("✓ Delete +Batch 42 +Job del-1", result.Stderr);
        Assert.Matches("· Wait +Up to 5 minutes +Batch 42 to be deleted", result.Stderr);
        Assert.Matches("● Deleted +Batch 42", result.Stdout + result.Stderr);
    }

    [Fact]
    public async Task Delete_TableOutputShowsTheDeletedRow()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Deletion(),
            Problem(HttpStatusCode.NotFound, "test_account_batch_not_found"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm", "--output", "table"), handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Contains("BATCH ID", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("EMAIL TEMPLATE", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("deleted", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("ABCD-tester", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_BatchLeftWithoutAJobExitsTwo()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion(), Batch(jobId: null), Batch(jobId: null));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.Equal(TestAccountCommandFactory.JobFailedExitCode, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Delete job del-1 stopped, but batch 42 still exists", result.Stderr, StringComparison.Ordinal);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Equal(2, handler.Requests.Count(request => request.Method == HttpMethod.Get));
    }

    // At a terminal that can redraw, a delete that doesn't end with the batch gone still names its job,
    // before the step that failed.
    [Theory]
    [InlineData(false, TestAccountCommandFactory.JobFailedExitCode, "Batch still exists")]
    [InlineData(true, TestAccountCommandFactory.JobNotFinishedExitCode, "Status      Failed")]
    public async Task Delete_AtATerminal_ShowsTheJobUnlessTheBatchIsGone(bool readFails, int exitCode, string status)
    {
        using var _ = TestEnvironment.SimulateLiveTerminal();
        var handler = readFails
            ? new XboxPartnerHttpMessageHandler(Deletion(), Problem(HttpStatusCode.Forbidden, "test_account_access_denied"))
            : new XboxPartnerHttpMessageHandler(Deletion(), Batch(jobId: null), Batch(jobId: null));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Matches("✓ Delete +Batch 42 +Job del-1", result.Stderr);
        Assert.True(
            result.Stderr.IndexOf("✓ Delete", StringComparison.Ordinal)
            < result.Stderr.IndexOf(status, StringComparison.Ordinal),
            result.Stderr);
    }

    [Fact]
    public async Task Delete_OneReadWithoutAJobIsNotTakenAsStopped()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Deletion(),
            Batch(jobId: null),
            Batch(jobId: "del-1"),
            Batch(jobId: null),
            Problem(HttpStatusCode.NotFound, "test_account_batch_not_found"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Matches("● Deleted +Batch 42", result.Stdout + result.Stderr);
    }

    [Fact]
    public async Task Delete_NotDeletedAtTheTimeoutReportsTheLastRead()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion(retryAfterSeconds: 6), Batch("del-1", progress: "2/5"));

        Invocation result = await InvokeAsync([.. DeleteArgs("--confirm", "--timeout", "10s"), "--output", "json"], handler);

        Assert.Equal(TestAccountCommandFactory.JobNotFinishedExitCode, result.ExitCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("deleting", JsonDocument.Parse(result.Stdout).RootElement.GetProperty("state").GetString());
        Assert.Contains(
            "not deleted yet after 10 seconds. Its jobId is del-1 and its progress is 2/5",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.Contains("may have stalled", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("xbox test-account batch get 42 --seller-id 1234567", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_TransientReadFailureKeepsWaiting()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Deletion(),
            Problem(HttpStatusCode.GatewayTimeout, code: null),
            Problem(HttpStatusCode.NotFound, "test_account_batch_not_found"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Delete_LastingReadFailureExitsFourWithTheWayToCheck()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            Deletion(),
            Problem(HttpStatusCode.Forbidden, "test_account_access_denied"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.Equal(TestAccountCommandFactory.JobNotFinishedExitCode, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Could not read batch 42. Deletion may still be running", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_CodelessNotFoundWhileWaitingIsNotTreatedAsDeleted()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion(), Problem(HttpStatusCode.NotFound, code: null));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.Equal(TestAccountCommandFactory.JobNotFinishedExitCode, result.ExitCode);
    }

    [Fact]
    public async Task Delete_CanceledWhileWaitingExitsFour()
    {
        using var cancellation = new CancellationTokenSource();
        TestAccountCommandFactory.Dependencies = TestAccountCommandDependencies.Default with
        {
            DelayAsync = (_, token) =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
        };
        var handler = new XboxPartnerHttpMessageHandler(Deletion());

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler, cancellation.Token);

        Assert.Equal(TestAccountCommandFactory.JobNotFinishedExitCode, result.ExitCode);
        Assert.Contains("Stopped waiting. Deletion may still be running on the service", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "test_account_batch_not_owned", "--allow-not-mine")]
    [InlineData(HttpStatusCode.Conflict, "test_account_batch_busy", "once its jobId is null")]
    [InlineData(HttpStatusCode.NotFound, "test_account_batch_not_found", "already deleted is not found")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "feature_disabled", "Test accounts are disabled.")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited", "You sent too many requests")]
    [InlineData(HttpStatusCode.NotFound, null, "Deleting test account batches may be unavailable.")]
    public async Task Delete_RefusalExitsOneWithAHint(HttpStatusCode status, string? code, string hint)
    {
        var handler = new XboxPartnerHttpMessageHandler(Problem(status, code));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.Contains(hint, result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("XboxPartner", result.Stderr, StringComparison.OrdinalIgnoreCase);
        StepRowText.AssertFailed(result.Stderr, "Delete");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "test_account_delete_outcome_unknown")]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.GatewayTimeout, null)]
    public async Task Delete_ServerFailureIsAnUnknownOutcome(HttpStatusCode status, string? code)
    {
        var handler = new XboxPartnerHttpMessageHandler(Problem(status, code));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        AssertOutcomeUnknown(result, handler);
    }

    [Fact]
    public async Task Delete_UnreadableAnswerIsAnUnknownOutcome()
    {
        var handler = new XboxPartnerHttpMessageHandler(Respond(HttpStatusCode.Accepted, "not json"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        AssertOutcomeUnknown(result, handler);
        Assert.Contains("its response could not be read", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_ConnectionDroppedAfterSendingIsAnUnknownOutcome()
    {
        var handler = new XboxPartnerHttpMessageHandler(() => throw new HttpRequestException("reset"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        AssertOutcomeUnknown(result, handler);
        Assert.Contains("The connection failed while waiting", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_AccessDeniedWithAllowNotMineNamesTheServiceRefusal()
    {
        var handler = new XboxPartnerHttpMessageHandler(Problem(HttpStatusCode.Forbidden, "test_account_access_denied"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm", "--allow-not-mine"), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("refused to delete a batch you did not create", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("pass --seller-id", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_CanceledBeforeSendingMeansNothingWasDeleted()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler, cancellation.Token);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Contains("Nothing was deleted", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_CtrlCAfterSendingWritesTheSentCorrelationId()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new XboxPartnerHttpMessageHandler(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler, cancellation.Token);

        AssertOutcomeUnknown(result, handler);
        Assert.Contains("Canceled while waiting for the service to answer the delete.", result.Stderr, StringComparison.Ordinal);
        TestAccountCommandTests.AssertCorrelationIdWrittenOnce(
            result.Stderr, Assert.Single(Assert.Single(handler.Requests).Headers["x-ms-correlation-id"]));
    }

    [Fact]
    public async Task Delete_TimeoutAfterSendingIsAnUnknownOutcome()
    {
        var handler = new XboxPartnerHttpMessageHandler(() => throw new TaskCanceledException("timed out"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        AssertOutcomeUnknown(result, handler);
        Assert.Contains("Timed out waiting for the service to answer the delete", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_NameResolutionFailureMeansNothingWasDeleted()
    {
        var handler = new XboxPartnerHttpMessageHandler(
            () => throw new HttpRequestException(HttpRequestError.NameResolutionError, "no such host"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm"), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("did not reach the service", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_RefusesWithoutConfirmationOutsideATerminal()
    {
        var handler = new XboxPartnerHttpMessageHandler();

        Invocation result = await InvokeAsync(DeleteArgs(), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Matches("✓ Batch +42\n", result.Stderr.ReplaceLineEndings("\n"));
        Assert.Matches("✗ Confirm +Delete batch 42\\? +Not confirmed", result.Stderr);
        Assert.Contains("Run again with --confirm (--yes, -y)", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_PromptReadsTheBatchAndDeletesOnYes()
    {
        TestAccountCommandFactory.Dependencies =
            TestAccountSecretReaderTests.Dependencies(interactive: true, confirmation: () => " yes ");
        var handler = new XboxPartnerHttpMessageHandler(Batch(jobId: null), Deletion());

        Invocation result = await InvokeAsync(DeleteArgs("--no-wait"), handler);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal([HttpMethod.Get, HttpMethod.Delete], handler.Requests.Select(request => request.Method));
        Assert.Matches("✓ Batch +ABCD-tester +Batch 42 · 5 accounts · created by user 777", result.Stderr);
        Assert.Contains("Delete batch 42?", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_CtrlCAtThePromptExitsQuietlyWith130AndDeletesNothingEvenWithAYes()
    {
        using var cancellation = new CancellationTokenSource();
        TestAccountCommandFactory.Dependencies = TestAccountSecretReaderTests.Dependencies(
            interactive: true,
            confirmation: () =>
            {
                cancellation.Cancel();
                return "y";
            });
        var handler = new XboxPartnerHttpMessageHandler(Batch(jobId: null), Deletion());

        Invocation result = await InvokeAsync(DeleteArgs("--no-wait"), handler, cancellation.Token);

        Assert.Equal(130, result.ExitCode);
        Assert.Equal([HttpMethod.Get], handler.Requests.Select(request => request.Method));
        Assert.Empty(result.Stdout);
        Assert.EndsWith("? Confirm     Delete batch 42?            [y/N] " + Environment.NewLine, result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_PromptShowsTheBatchItsConsequencesAndARunningJob()
    {
        using var _ = TerminalStream.Simulate(
            new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        TestAccountCommandFactory.Dependencies =
            TestAccountSecretReaderTests.Dependencies(interactive: true, confirmation: () => "n");
        var handler = new XboxPartnerHttpMessageHandler(Batch(jobId: "create-1"));

        Invocation result = await InvokeAsync(DeleteArgs(), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Equal(
            """
            ✓ Seller      1234567
            ✓ Batch       ABCD-tester                 Batch 42 · 5 accounts · created by user 777
            ! Accounts    Lose sandbox access         The test account service deletes its records of them
            · Not closed  Microsoft accounts · XBOX profiles
            ! Delete      Can't be undone
            ! Job         create-1                    Running; the service refuses the delete until it stops

            ? Confirm     Delete batch 42?            [y/N] ✗ Confirm     Canceled                    Nothing was deleted.

            """.ReplaceLineEndings(),
            result.Stderr);
    }

    [Fact]
    public async Task Delete_PromptSaysWhenTheBatchsCreatorIsUnknown()
    {
        TestAccountCommandFactory.Dependencies =
            TestAccountSecretReaderTests.Dependencies(interactive: true, confirmation: () => "n");
        var handler = new XboxPartnerHttpMessageHandler(Batch(jobId: null, createdBy: 0));

        Invocation result = await InvokeAsync(DeleteArgs(), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Matches("✓ Batch +ABCD-tester +Batch 42 · 5 accounts · created by an unknown user", result.Stderr);
    }

    [Fact]
    public async Task Delete_WithConfirmShowsTheChangeWithoutReadingTheBatch()
    {
        using var _ = TerminalStream.Simulate(
            new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        TestAccountCommandFactory.Dependencies = TestAccountSecretReaderTests.Dependencies(interactive: true);
        var handler = new XboxPartnerHttpMessageHandler(Deletion());

        Invocation result = await InvokeAsync(DeleteArgs("--confirm", "--no-wait"), handler);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([HttpMethod.Delete], handler.Requests.Select(request => request.Method));
        Assert.StartsWith(
            """
            ✓ Seller      1234567
            ✓ Batch       42
            ! Accounts    Lose sandbox access         The test account service deletes its records of them
            · Not closed  Microsoft accounts · XBOX profiles
            ! Delete      Can't be undone
            ✓ Confirm     Delete batch 42?            --confirm
            ✓ Delete      Batch 42
            """.ReplaceLineEndings(),
            result.Stderr);
    }

    [Fact]
    public async Task Delete_PromptDoesNotDeleteABatchItCannotRead()
    {
        TestAccountCommandFactory.Dependencies = TestAccountSecretReaderTests.Dependencies(interactive: true);
        var handler = new XboxPartnerHttpMessageHandler(Problem(HttpStatusCode.NotFound, "test_account_batch_not_found"));

        Invocation result = await InvokeAsync(DeleteArgs(), handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Contains("Could not read batch 42, so nothing was deleted.", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_RejectsNoWaitWithTimeout()
    {
        var handler = new XboxPartnerHttpMessageHandler();

        Invocation result = await InvokeAsync(DeleteArgs("--confirm", "--no-wait", "--timeout", "1m"), handler);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Contains("--no-wait and --timeout cannot be combined.", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Waiter_UsesTheDeleteRetryAfterBetweenReads()
    {
        var delays = new List<TimeSpan>();
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        int reads = 0;

        TestAccountBatchWait wait = await TestAccountBatchWaiter.WaitAsync(
            TimeSpan.FromSeconds(20),
            _ => ++reads == 1
                ? Task.FromResult("""{"batch":{"id":42,"jobId":"del-1"},"accounts":[]}""")
                : throw new XboxPartnerApiException(
                    HttpStatusCode.NotFound,
                    "Not Found",
                    """{"code":"test_account_batch_not_found"}""",
                    new Uri("https://example.test/batches/42")),
            deleting: true,
            TimeSpan.FromMinutes(5),
            (delay, _) =>
            {
                delays.Add(delay);
                now += delay;
                return Task.CompletedTask;
            },
            () => now,
            CancellationToken.None);

        Assert.Equal(TestAccountBatchWaitOutcome.Deleted, wait.Outcome);
        Assert.Equal([TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20)], delays);
    }

    private static string[] DeleteArgs(params string[] extra) =>
        ["test-account", "batch", "delete", "42", "--seller-id", "1234567", .. extra];

    private static void AssertOutcomeUnknown(Invocation result, XboxPartnerHttpMessageHandler handler)
    {
        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.Contains("unknown whether batch 42 is being deleted", result.Stderr, StringComparison.Ordinal);
        StepRowText.AssertOutcomeUnknown(result.Stderr, "Delete");
        Assert.Contains(
            "To find out, run: xbox test-account batch get 42 --seller-id 1234567",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("XboxPartner", result.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Delete_WithoutASellerExplainsTheDefaultInThePrompt()
    {
        var handler = new XboxPartnerHttpMessageHandler();

        Invocation result = await InvokeAsync(["test-account", "batch", "delete", "42"], handler);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Matches("· Seller +Your only seller +Refused if you have several; pass --seller-id", result.Stderr);
        Assert.DoesNotContain("XboxPartner", result.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Delete_VerbosePollingDoesNotExposeInternalServices()
    {
        var handler = new XboxPartnerHttpMessageHandler(Deletion(), Problem(HttpStatusCode.NotFound, "test_account_batch_not_found"));

        Invocation result = await InvokeAsync(DeleteArgs("--confirm", "--verbose"), handler);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("Deleting test account batch 42 using the signed in Entra ID token", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Reading test account batch 42", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("XboxPartner", result.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpResponseMessage Deletion(int? retryAfterSeconds = null)
    {
        var response = Respond(
            HttpStatusCode.Accepted,
            JsonSerializer.Serialize(new
            {
                batchId = 42,
                jobId = "del-1",
                state = "deleting",
                emailTemplate = "ABCD-tester",
                batchSize = 5,
            }));
        if (retryAfterSeconds is { } seconds)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }

        return response;
    }

    private static HttpResponseMessage Batch(string? jobId, string? progress = null, long createdBy = 777) =>
        Respond(
            HttpStatusCode.OK,
            JsonSerializer.Serialize(new
            {
                batch = new
                {
                    id = 42,
                    emailTemplate = "ABCD-tester",
                    batchSize = 5,
                    createdBy,
                    isComplete = jobId is null,
                    jobId,
                    progress,
                },
                accounts = Array.Empty<object>(),
            }));

    private static HttpResponseMessage Problem(HttpStatusCode statusCode, string? code) =>
        Respond(
            statusCode,
            code is null
                ? """{"title":"Failed"}"""
                : $$"""{"title":"Failed","status":{{(int)statusCode}},"detail":"Server detail.","code":"{{code}}"}""");

    private static HttpResponseMessage Respond(HttpStatusCode statusCode, string body) =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<Invocation> InvokeAsync(
        string[] args,
        HttpMessageHandler handler,
        CancellationToken cancellationToken = default)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = configuration => new XboxPartnerClient(
            configuration,
            new HttpClient(handler),
            () => Task.FromResult<string?>("caller-token"));

        try
        {
            int exitCode = cancellationToken.CanBeCanceled
                ? await Program.BuildRootCommand()
                    .Parse(args, Program.NoResponseFileConfig)
                    .InvokeAsync(cancellationToken: cancellationToken)
                : await Program.Main(args);
            return new Invocation(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record Invocation(int ExitCode, string Stdout, string Stderr);
}
