// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using Microsoft.Identity.Client;
using Moq;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class LogoutCommandTests
{
    [Fact]
    public async Task LogoutCommand_WithRemovedAccount_PrintsSignedOutMessage()
    {
        var mockAuth = CreateMockAuthService();
        mockAuth
            .Setup(auth => auth.LogoutAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutResult(1, ["dev@example.com"]));

        var (exitCode, stdout, stderr) = await RunLogoutAsync(mockAuth.Object);

        Assert.Equal(0, exitCode);
        Assert.Equal($"● Signed out  dev@example.com{Environment.NewLine}", stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task LogoutCommand_WithNoCachedAccounts_PrintsNotSignedInMessage()
    {
        var mockAuth = CreateMockAuthService();
        mockAuth
            .Setup(auth => auth.LogoutAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutResult(0, Array.Empty<string>()));

        var (exitCode, stdout, stderr) = await RunLogoutAsync(mockAuth.Object);

        Assert.Equal(0, exitCode);
        Assert.Equal($"· Signed out  No account was signed in{Environment.NewLine}", stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task LogoutCommand_WithSeveralAccounts_NamesThemAndCountsThem()
    {
        var mockAuth = CreateMockAuthService();
        mockAuth
            .Setup(auth => auth.LogoutAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutResult(2, ["dev@nodpublishers.com", "test@nodpublishers.com"]));

        var (exitCode, stdout, _) = await RunLogoutAsync(mockAuth.Object);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            $"● Signed out  dev@nodpublishers.com · test@nodpublishers.com  2 accounts{Environment.NewLine}",
            stdout);
    }

    [Fact]
    public async Task LogoutCommand_WithoutUsernames_CountsTheAccounts()
    {
        var mockAuth = CreateMockAuthService();
        mockAuth
            .Setup(auth => auth.LogoutAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutResult(1, Array.Empty<string>()));

        var (exitCode, stdout, _) = await RunLogoutAsync(mockAuth.Object);

        Assert.Equal(0, exitCode);
        Assert.Equal($"● Signed out  1 account{Environment.NewLine}", stdout);
    }

    [Fact]
    public async Task LoginCommand_NamesTheAccountSignedIn()
    {
        var expires = new DateTimeOffset(2026, 12, 4, 14, 30, 0, TimeSpan.Zero);
        var mockAuth = CreateMockAuthService();
        mockAuth
            .Setup(auth => auth.LoginAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AuthenticationResult(
                "access-token",
                false,
                "user",
                expires,
                expires,
                "tenant",
                FakeAuthenticationService.CreateAccount(),
                "id-token",
                ["api://test/.default"],
                Guid.NewGuid()));

        var (exitCode, stdout, _) = await RunAsync(LoginCommandFactory.Create(_ => mockAuth.Object), "login");

        Assert.Equal(0, exitCode);
        Assert.StartsWith("● Signed in   dev@nodpublishers.com", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogoutCommand_WhenLogoutFails_WritesErrorAndReturnsOne()
    {
        var mockAuth = CreateMockAuthService();
        mockAuth
            .Setup(auth => auth.LogoutAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated failure"));

        var (exitCode, stdout, stderr) = await RunLogoutAsync(mockAuth.Object);

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.Equal($"✗ Error       Logout failed: simulated failure{Environment.NewLine}", stderr);
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> RunLogoutAsync(AuthenticationService authService) =>
        RunAsync(LogoutCommandFactory.Create(_ => authService), "logout");

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(Command command, string name)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var outWriter = new StringWriter();
        using var errorWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errorWriter);
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        try
        {
            var rootCommand = CreateRootCommand(command);
            var exitCode = await rootCommand.Parse(name).InvokeAsync();
            return (exitCode, outWriter.ToString(), errorWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static RootCommand CreateRootCommand(Command command)
    {
        var rootCommand = new RootCommand("XBOX Dev CLI");
        rootCommand.Options.Add(Program.ClientIdOption);
        rootCommand.Options.Add(Program.TenantIdOption);
        rootCommand.Options.Add(Program.ScopesOption);
        rootCommand.Options.Add(Program.PlayFabTitleIdOption);
        rootCommand.Options.Add(Program.OutputOption);
        rootCommand.Options.Add(Program.DataOnlyOption);
        rootCommand.Options.Add(Program.VerboseOption);
        rootCommand.Options.Add(Program.ConfirmOption);
        rootCommand.Options.Add(TerminalPrompt.NoInputOption);
        rootCommand.Subcommands.Add(command);
        CommandErrorBoundary.Install(rootCommand);
        return rootCommand;
    }

    private static Mock<AuthenticationService> CreateMockAuthService()
    {
        return new Mock<AuthenticationService>(TestSettings.SignIn()) { CallBase = false };
    }
}
