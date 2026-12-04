// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class XboxLiveBindingCommandTests
{
    private const string Store = "9N0000000000";

    private const string Check = $"xbox xbl binding get --store-id {Store} --seller-id 1234567";

    private static string Binding(string? primary, string? status, string? message = null, string[]? bound = null) =>
        JsonSerializer.Serialize(new
        {
            storeId = Store,
            titleId = "12345678",
            primaryTitleId = primary,
            boundStoreIds = bound ?? [],
            status,
            statusMessage = message,
        });

    [Theory]
    [InlineData("?sellerId=1234567", "--seller-id", "1234567")]
    [InlineData("")]
    public async Task Get_WritesTheBindingAsTheServiceSentIt(string query, params string[] seller)
    {
        var body = Binding("1234ABCD", "Success");
        var handler = Handler(Response(body));

        var result = await InvokeAsync(handler, ["get", "--store-id", "9n0000000000", "--output", "json-compact", .. seller]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(body, result.Stdout.Trim());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"/xboxpartner/v1/games/{Store}/xboxlive/binding{query}", request.RequestUri!.PathAndQuery);
    }

    [Theory]
    [InlineData("1234ABCD", "Success", "1234ABCD +Success +-")]
    [InlineData(null, null, "- +- +9N0000000001, 9N0000000002")]
    public async Task Get_TableOutput_ShowsTheBindingAndTheGamesBoundToIt(string? primary, string? status, string row)
    {
        string[]? bound = primary is null ? ["9N0000000001", "9N0000000002"] : null;
        var result = await InvokeAsync(
            Handler(Response(Binding(primary, status, bound: bound))), "get", "--store-id", Store, "--output", "table");

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Matches("^STORE ID +TITLE ID +PRIMARY TITLE ID +STATUS +BOUND GAMES *$", lines[0]);
        Assert.Matches($"^{Store} +12345678 +{row} *$", lines[^1]);
    }

    [Theory]
    [InlineData("Invalid Store ID '9N00'.", "get", "--store-id", "9N00")]
    [InlineData("Invalid XBOX title ID 'XYZ'.", "create", "--store-id", Store, "--primary-title-id", "XYZ")]
    [InlineData("--no-wait and --timeout cannot be combined.", "delete", "--store-id", Store, "--no-wait", "--timeout", "5m")]
    public async Task InvalidInvocations_AreRejectedWithoutARequest(string expected, params string[] arguments)
    {
        var handler = Handler();

        var result = await InvokeAsync(handler, arguments);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(expected, result.Stderr, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Create_WithoutATerminal_ShowsTheBindAndIsRefusedUnlessConfirmed()
    {
        var handler = Handler();
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        var result = await InvokeAsync(handler, "create", "--store-id", Store, "--primary-title-id", "1234ABCD");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.Equal(
            Lines(
                "✓ Game        9N0000000000",
                "✓ Primary     1234ABCD                    The game uses 1234ABCD's XBOX services configuration, and",
                "                                          you change and publish it there",
                "! Publish     Title-wide configuration    Both games' saved changes go live in every sandbox, RETAIL",
                "                                          included",
                string.Empty,
                "✗ Confirm     Bind game 9N0000000000?     Not confirmed",
                "              Run again with --confirm (--yes, -y) to proceed without an interactive prompt."),
            result.Stderr);
    }

    [Fact]
    public async Task Delete_WithoutATerminal_ShowsTheUnbindAndIsRefusedUnlessConfirmed()
    {
        var handler = Handler();
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        var result = await InvokeAsync(handler, "delete", "--store-id", Store);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.Equal(
            Lines(
                "✓ Game        9N0000000000",
                "! Unbind      Its own configuration       As it was before the bind, without the changes made while",
                "                                          it was bound",
                "! Publish     Title-wide configuration    Its saved changes go live in every sandbox, RETAIL",
                "                                          included",
                string.Empty,
                "✗ Confirm     Unbind game 9N0000000000?   Not confirmed",
                "              Run again with --confirm (--yes, -y) to proceed without an interactive prompt."),
            result.Stderr);
    }

    [Theory]
    [InlineData("y", 0, 1)]
    [InlineData("n", 1, 0)]
    public async Task AtATerminal_AsksBeforeBinding(string answer, int exitCode, int requests)
    {
        var handler = Handler(Response(Binding("1234ABCD", "Success")));
        var dependencies = new XboxPartnerJobDependencies(
            (_, _) => Task.CompletedTask, () => DateTimeOffset.UtcNow, TerminalPrompt.Default with { IsTerminal = () => true });
        TextReader originalIn = Console.In;
        Console.SetIn(new StringReader(answer + Environment.NewLine));
        Run result;
        try
        {
            result = await InvokeAsync(
                handler, dependencies, CancellationToken.None,
                "create", "--store-id", Store, "--primary-title-id", "1234ABCD");
        }
        finally
        {
            Console.SetIn(originalIn);
        }

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(requests, handler.Requests.Count);
        Assert.Contains($"Bind game {Store}?", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("[y/N]", result.Stderr, StringComparison.Ordinal);
        Assert.Contains(
            answer == "y" ? "● Bound" : $"Game {Store} wasn't bound to 1234ABCD.",
            answer == "y" ? result.Stdout : StepRowText.Flat(result.Stderr),
            StringComparison.Ordinal);
        Assert.DoesNotContain($"Game {Store} is bound", result.Stderr, StringComparison.Ordinal);
        if (answer == "y")
        {
            // The terminal echoes the answer and ends its line, so this line break leaves a blank line before the result.
            Assert.EndsWith("[y/N] " + Environment.NewLine, result.Stderr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GetAndCreate_ByDefault_ShowTheBindingAndWhetherTheGameIsBound()
    {
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        var get = await InvokeAsync(
            Handler(Response(Binding("1234ABCD", "Success", bound: ["9N0000000001"]))), "get", "--store-id", Store);
        var create = await InvokeAsync(
            Handler(Response(Binding("1234ABCD", "Running"), HttpStatusCode.Accepted), Response(Binding("1234ABCD", "Success"))),
            "create", "--store-id", Store, "--primary-title-id", "1234ABCD", "--confirm");

        Assert.Equal(0, get.ExitCode);
        Assert.Equal(
            Lines(
                "Game         9N0000000000",
                "Title ID     12345678",
                "Bound to     1234ABCD",
                "Bound with   9N0000000001",
                "Status       Success"),
            get.Stdout);
        Assert.Equal(0, create.ExitCode);
        Assert.Equal(
            Lines(
                "● Bound       9N0000000000                to 1234ABCD",
                "  Title ID    12345678",
                "  Bound to    1234ABCD",
                "  Bound with  -",
                "  Status      Success"),
            create.Stdout);
    }

    [Fact]
    public async Task AtATerminal_CtrlCAtThePromptExitsQuietlyWith130AndSendsNothingEvenWithAYes()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = Handler(Response(Binding("1234ABCD", "Success")));
        var dependencies = new XboxPartnerJobDependencies(
            (_, _) => Task.CompletedTask, () => DateTimeOffset.UtcNow, TerminalPrompt.Default with { IsTerminal = () => true });
        TextReader originalIn = Console.In;
        var reader = new CtrlCReader(cancellation);
        Console.SetIn(reader);
        Run result;
        try
        {
            result = await InvokeAsync(
                handler, dependencies, cancellation.Token,
                "create", "--store-id", Store, "--primary-title-id", "1234ABCD");
        }
        finally
        {
            Console.SetIn(originalIn);
        }

        Assert.Equal(130, result.ExitCode);
        Assert.Equal(1, reader.Reads);
        Assert.Empty(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.EndsWith($"? Confirm     Bind game {Store}?     [y/N] " + Environment.NewLine, result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_SendsThePrimaryAndWaitsUntilTheBindSucceeds()
    {
        var bound = Binding("1234ABCD", "Success");
        var handler = Handler(
            Response(Binding("1234ABCD", "Running"), HttpStatusCode.Accepted),
            Response(Binding("1234ABCD", "Running")),
            Response(bound));

        var result = await InvokeAsync(
            handler, "create", "--store-id", Store, "--primary-title-id", "0x1234abcd", "--seller-id", "1234567",
            "--confirm", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(bound, result.Stdout.Trim());
        Assert.Contains($"✓ Bind | Game {Store} is bound to 1234ABCD", StepRowText.Flat(result.Stderr), StringComparison.Ordinal);
        Assert.Equal([HttpMethod.Put, HttpMethod.Get, HttpMethod.Get], handler.Requests.Select(request => request.Method));
        Assert.Equal("""{"primaryTitleId":"1234ABCD"}""", handler.Requests[0].Body);
        Assert.Single(handler.Requests[0].Headers["x-ms-correlation-id"]);
    }

    [Theory]
    [InlineData("create", "1234ABCD", "Failed", 2, "✗ Bind | Failed | game 9N0000000000 · The platform is unsupported.")]
    [InlineData("delete", "1234ABCD", "Failed", 2, "✗ Unbind | Failed | game 9N0000000000 · The platform is unsupported.")]
    [InlineData("delete", null, null, 0, "✓ Unbind | Game 9N0000000000 is unbound")]
    public async Task Wait_EndsWhenTheChangeIsOver(string verb, string? primary, string? status, int exitCode, string expected)
    {
        var final = Binding(primary, status, status == "Failed" ? "The platform is unsupported." : null);
        var handler = Handler(Response(Binding("1234ABCD", "Running"), HttpStatusCode.Accepted), Response(final));
        string[] primaryOption = verb == "create" ? ["--primary-title-id", "1234ABCD"] : [];

        var result = await InvokeAsync(
            handler, [verb, "--store-id", Store, .. primaryOption, "--confirm", "--output", "json-compact"]);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(final, result.Stdout.Trim());
        Assert.Contains(expected, StepRowText.Flat(result.Stderr), StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Create_WhenTheWaitEndsWithTheGameNotBoundToThePrimary_ExitsWithTwo()
    {
        // The game was unbound between the bind finishing and the next read.
        var unbound = Binding(null, null);
        var handler = Handler(Response(Binding("1234ABCD", "Running"), HttpStatusCode.Accepted), Response(unbound));

        var result = await InvokeAsync(
            handler, "create", "--store-id", Store, "--primary-title-id", "1234ABCD", "--seller-id", "1234567",
            "--confirm", "--output", "json-compact");

        Assert.Equal(XboxLiveBindingCommandFactory.FailedExitCode, result.ExitCode);
        Assert.Equal(unbound, result.Stdout.Trim());
        Assert.Contains(
            $"Game {Store} isn't bound to 1234ABCD, maybe because of another change to its binding. Before you run "
                + $"'xbox xbl binding create' again, check it with: {Check}",
            result.Stderr,
            StringComparison.Ordinal);
        Assert.Equal([HttpMethod.Put, HttpMethod.Get], handler.Requests.Select(request => request.Method));
    }

    [Fact]
    public async Task Delete_OfAGameThatIsNotBound_FinishesWithoutWaiting()
    {
        var handler = Handler(Response(Binding(null, null)));

        var result = await InvokeAsync(handler, "delete", "--store-id", Store, "--confirm", "--output", "json");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(HttpMethod.Delete, Assert.Single(handler.Requests).Method);
        Assert.Contains($"✓ Unbind | Game {Store} is unbound", StepRowText.Flat(result.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoWait_WritesTheBindingAndHowToCheckIt()
    {
        var running = Binding("1234ABCD", "Running");
        var handler = Handler(Response(running, HttpStatusCode.Accepted));

        var result = await InvokeAsync(
            handler, "create", "--store-id", Store, "--primary-title-id", "1234ABCD", "--seller-id", "1234567",
            "--no-wait", "--confirm", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Equal(running, result.Stdout.Trim());
        Assert.Contains(
            $"✓ Bind | Started | game {Store}\nCheck it with: {Check}", StepRowText.Flat(result.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_NoWait_ShowsTheUnbindAsStartedWhileTheGameIsStillBound()
    {
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));
        var handler = Handler(Response(Binding("1234ABCD", "Success"), HttpStatusCode.Accepted));

        var result = await InvokeAsync(handler, "delete", "--store-id", Store, "--no-wait", "--confirm");

        Assert.Equal(0, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Equal(
            Lines(
                "● Started     9N0000000000                Continues on the service",
                "  Title ID    12345678",
                "  Bound to    1234ABCD",
                "  Bound with  -",
                "  Status      Success"),
            result.Stdout);
    }

    [Fact]
    public async Task WaitEndsAtTheTimeout_ExitsWithFour()
    {
        var now = DateTimeOffset.UnixEpoch;
        var dependencies = new XboxPartnerJobDependencies(
            (delay, _) => { now += delay; return Task.CompletedTask; }, () => now, TerminalPrompt.Default with { IsTerminal = () => false });
        var handler = Handler(
            Response(Binding("1234ABCD", "Running"), HttpStatusCode.Accepted),
            Response(Binding("1234ABCD", "Running")),
            Response(Binding("1234ABCD", "Running")));

        // Reads at 10s and 20s; the wait ends at 25s without a third read.
        var result = await InvokeAsync(
            handler, dependencies, CancellationToken.None, "delete", "--store-id", Store, "--seller-id", "1234567",
            "--timeout", "25s", "--confirm");

        Assert.Equal(XboxLiveBindingCommandFactory.NotFinishedExitCode, result.ExitCode);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Empty(result.Stdout);
        Assert.Contains(
            $"! Unbind | Still running | Game {Store} wasn't unbound within 25 seconds", StepRowText.Flat(result.Stderr), StringComparison.Ordinal);
        Assert.Contains($"Check it with: {Check}", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, """{"status":502}""")]
    [InlineData(HttpStatusCode.Accepted, "not json")]
    public async Task AFailureAfterSending_ExitsWithOutcomeUnknown(HttpStatusCode status, string body)
    {
        var handler = Handler(Response(body, status));

        var result = await InvokeAsync(
            handler, "create", "--store-id", Store, "--primary-title-id", "1234ABCD", "--seller-id", "1234567",
            "--confirm");

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.Contains(
            $"! Bind | Outcome unknown | It is unknown whether the bind of game {Store} started\nDon't resubmit it. Check with: {Check}",
            StepRowText.Flat(result.Stderr),
            StringComparison.Ordinal);
        Assert.Contains("response-correlation", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, XboxPartnerCommandSupport.OutcomeUnknownExitCode, "! Bind | Outcome unknown | It is unknown whether the bind of game 9N0000000000 started\nDon't resubmit it.")]
    [InlineData(true, XboxLiveBindingCommandFactory.NotFinishedExitCode, "! Bind | Stopped waiting | game 9N0000000000\nThe bind may still be running.")]
    public async Task CtrlCAfterSending_ExitsWithHowToCheckTheGame(bool whileWaiting, int exitCode, string expected)
    {
        using var cancellation = new CancellationTokenSource();
        var handler = whileWaiting
            ? Handler(Response(Binding("1234ABCD", "Running"), HttpStatusCode.Accepted))
            : new XboxPartnerHttpMessageHandler(() =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });
        var dependencies = new XboxPartnerJobDependencies(
            (_, token) =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
            () => DateTimeOffset.UtcNow,
            TerminalPrompt.Default with { IsTerminal = () => false });

        var result = await InvokeAsync(
            handler, dependencies, cancellation.Token,
            "create", "--store-id", Store, "--primary-title-id", "1234ABCD", "--seller-id", "1234567", "--confirm");

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Equal(HttpMethod.Put, Assert.Single(handler.Requests).Method);
        Assert.Contains(expected, StepRowText.Flat(result.Stderr), StringComparison.Ordinal);
        Assert.Contains(Check, result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refusal_ExitsWithOneAndWritesTheServiceError()
    {
        var handler = Handler(Response(
            """{"status":409,"title":"Conflict","detail":"Game 9N0000000000 is already bound to 5678ABCD.","code":"xbl_binding_conflict"}""",
            HttpStatusCode.Conflict));

        var result = await InvokeAsync(handler, "create", "--store-id", Store, "--primary-title-id", "1234ABCD", "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Empty(result.Stdout);
        Assert.Equal("HTTP 409", TestAccountCommandTests.Row(result.Stderr, "Status"));
        Assert.Equal("xbl_binding_conflict", TestAccountCommandTests.Row(result.Stderr, "Code"));
        Assert.Equal("Game 9N0000000000 is already bound to 5678ABCD.", TestAccountCommandTests.Row(result.Stderr, "Detail"));
    }

    private static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        response.Headers.Add("x-ms-correlation-id", "response-correlation");
        return response;
    }

    private static XboxPartnerHttpMessageHandler Handler(params HttpResponseMessage[] responses) => new(responses);

    private static Task<Run> InvokeAsync(HttpMessageHandler handler, params string[] arguments) =>
        InvokeAsync(
            handler,
            new XboxPartnerJobDependencies((_, _) => Task.CompletedTask, () => DateTimeOffset.UtcNow, TerminalPrompt.Default with { IsTerminal = () => false }),
            CancellationToken.None,
            arguments);

    private static async Task<Run> InvokeAsync(
        HttpMessageHandler handler,
        XboxPartnerJobDependencies dependencies,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        RootCommand root = Program.BuildRootCommand();
        Command xbl = root.Subcommands.Single(command => command.Name == "xbl");
        xbl.Subcommands.Remove(xbl.Subcommands.Single(command => command.Name == "binding"));
        xbl.Subcommands.Add(XboxLiveBindingCommandFactory.Create(dependencies));
        CommandErrorBoundary.Install(root);

        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var httpClient = new HttpClient(handler, disposeHandler: false);
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Program.XboxPartnerClientFactory = _ => new XboxPartnerClient(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["XboxPartner:BaseUrl"] = "https://gateway.example" })
                .Build(),
            httpClient,
            () => Task.FromResult<string?>("caller-token"));
        try
        {
            int exitCode = await root.Parse(["xbl", "binding", .. arguments], Program.NoResponseFileConfig)
                .InvokeAsync(cancellationToken: cancellationToken);
            return new Run(exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Program.XboxPartnerClientFactory = null;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record Run(int ExitCode, string Stdout, string Stderr);

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));
}
