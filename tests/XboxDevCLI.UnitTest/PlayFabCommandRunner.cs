// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.Services;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Runs the CLI against a mock PlayFab endpoint for title <c>ABC123</c>, capturing stdout,
/// stderr and the request sent, or sends through <c>http</c> when given. Callers join the
/// <c>ConsoleRedirect</c> collection.
/// </summary>
internal static class PlayFabCommandRunner
{
    public const string OkResponse = """{"code":200,"status":"OK","data":{}}""";

    public static async Task<PlayFabInvocation> InvokeAsync(
        string[] arguments,
        Stream? stdin = null,
        HttpStatusCode status = HttpStatusCode.OK,
        string responseBody = OkResponse,
        bool telemetryEnabled = false,
        HttpMessageHandler? http = null,
        CancellationToken cancellationToken = default)
    {
        var originalInputFactory = Program.StandardInputFactory;
        var originalClientFactory = Program.ApiClientFactory;
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(status)
        {
            Content = new StringContent(responseBody),
        });
        using var httpClient = new HttpClient(http ?? handler);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PlayFab:TitleId"] = "ABC123",
            ["Telemetry:Enabled"] = telemetryEnabled.ToString(),
            ["AuditLog:Enabled"] = "false",
        }).Build();

        try
        {
            Program.StandardInputFactory = () => stdin
                ?? throw new InvalidOperationException("Stdin must not be read for this invocation.");
            Program.ApiClientFactory = _ => new PlayFabApiClient(
                configuration,
                new FakeAuthenticationService(FakeAuthenticationService.CreateToken()),
                httpClient);
            Console.SetOut(stdout);
            Console.SetError(stderr);

            var root = Program.BuildRootCommand();
            var parseResult = root.Parse([.. arguments, "--playfab-title-id", "ABC123"], Program.NoResponseFileConfig);
            var exitCode = await parseResult.InvokeAsync(cancellationToken: cancellationToken);
            return new PlayFabInvocation(exitCode, stdout.ToString(), stderr.ToString(), handler, root, parseResult);
        }
        finally
        {
            Program.StandardInputFactory = originalInputFactory;
            Program.ApiClientFactory = originalClientFactory;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}

internal sealed record PlayFabInvocation(
    int ExitCode,
    string Stdout,
    string Stderr,
    MockHttpMessageHandler Handler,
    RootCommand Root,
    ParseResult ParseResult);
