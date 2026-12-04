// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class PcSandboxCommandTests
{
    private const string ToolDirectory = @"C:\tools";

    // Built the same way LocateTool builds it, so the fake matches on Linux CI too.
    private static readonly string ToolPath = Path.Combine(ToolDirectory, PcSandbox.ToolFileName);

    [Fact]
    public async Task Get_ReportsTheSandboxTheToolReports()
    {
        var fake = new FakePc("XDKS.1");

        var result = await fake.InvokeAsync("pc", "sandbox", "get", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("""{"sandbox":"XDKS.1"}""", result.Stdout.Trim());
        Assert.Empty(result.Stderr);
        var run = Assert.Single(fake.ToolRuns);
        Assert.Equal(ToolPath, run.Tool);
        Assert.Equal(["/get"], run.Arguments);
    }

    [Fact]
    public async Task Get_TableOutput_HasOnlyASandboxColumn()
    {
        var fake = new FakePc(PcSandbox.Retail);

        var result = await fake.InvokeAsync("pc", "sandbox", "get", "--output", "table");

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("SANDBOX", lines[0].Trim());
        Assert.Equal("RETAIL", lines[^1].Trim());
    }

    [Fact]
    public async Task Get_ToolFails_ShowsTheToolOutputAndWhereToGetHelp()
    {
        var fake = new FakePc("XDKS.1")
        {
            GetExitCode = PcSandbox.GamingServicesFailureExitCode,
            GetOutput = ["Error: Gaming Services is not installed."],
        };

        var result = await fake.InvokeAsync("pc", "sandbox", "get");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Gaming Services is not installed.", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Gaming Services Repair Tool", result.Stderr, StringComparison.Ordinal);
        Assert.Contains(PcSandbox.TroubleshootingUrl, result.Stderr, StringComparison.Ordinal);
        Assert.Contains("XblPCSandbox /feedback", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_ToolSucceedsWithoutNamingASandbox_Fails()
    {
        // XblPCSandbox /get prints a COM failure and still exits with 0.
        var fake = new FakePc("XDKS.1") { GetOutput = ["Failed to get sandbox: Class not registered"] };

        var result = await fake.InvokeAsync("pc", "sandbox", "get");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Class not registered", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("/get did not report a sandbox", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("get")]
    [InlineData("set", "XDKS.1", "--confirm")]
    [InlineData("set", "2", "--seller-id", "1234567", "--confirm")]
    [InlineData("launch-apps")]
    public async Task ToolNotFound_ExplainsHowToInstallIt(params string[] action)
    {
        var fake = new FakePc(PcSandbox.Retail) { ToolInstalled = false };

        var result = await fake.InvokeAsync(["pc", "sandbox", .. action]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("was not found next to the CLI or on PATH", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("XBOX_XBLPCSANDBOX__PATH", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.ToolRuns);
        Assert.Empty(fake.Service.Requests);
    }

    [Theory]
    [InlineData("get")]
    [InlineData("get", "--output", "table")]
    [InlineData("set", "XDKS.1", "--confirm")]
    [InlineData("set", "XDKS.1")]
    [InlineData("set", "RETAIL", "--yes", "--output", "table")]
    [InlineData("set", "not a sandbox!", "--confirm")]
    [InlineData("launch-apps")]
    public async Task OffWindows_FailsWithoutStdout(params string[] action)
    {
        var fake = new FakePc(PcSandbox.Retail) { IsWindows = false };

        var result = await fake.InvokeAsync(["pc", "sandbox", .. action]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("only be read or changed on Windows", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.ToolRuns);
    }

    [Fact]
    public async Task Set_Confirmed_RunsSetLikeTheToolAndReportsTheSandboxInUse()
    {
        var fake = new FakePc(PcSandbox.Retail);

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "set", "xdks.1", "--confirm", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            [["/get"], ["/set", "XDKS.1"]],
            fake.ToolRuns.Select(run => run.Arguments));
        Assert.Equal("""{"sandbox":"XDKS.1","previousSandbox":"RETAIL"}""", result.Stdout.Trim());
        Assert.Matches(@"Switching\s+RETAIL → XDKS\.1", result.Stderr);
        Assert.Contains("  Sandbox is now: XDKS.1", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_Number_SwitchesToTheSellersSandboxNamedInThePrompt()
    {
        var fake = new FakePc(PcSandbox.Retail)
        {
            IsInteractive = true,
            Answer = "y",
            Service = new(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"moniker":"abcdef"}""") }),
        };

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "set", "2", "--seller-id", "1234567", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        var request = Assert.Single(fake.Service.Requests);
        Assert.Equal("/xboxpartner/v1/xboxlive/account", request.RequestUri!.AbsolutePath);
        Assert.Equal("1234567", Assert.Single(request.Headers["X-DeveloperAccountId"]));
        Assert.Matches("✓ Sandbox +RETAIL → ABCDEF.2 +Sandbox number 2", result.Stderr);
        Assert.Contains("Switch this PC to ABCDEF.2?", result.Stderr, StringComparison.Ordinal);
        Assert.Equal(["/set", "ABCDEF.2"], Assert.Single(fake.SwitchRuns).Arguments);
        Assert.Equal("""{"sandbox":"ABCDEF.2","previousSandbox":"RETAIL"}""", result.Stdout.Trim());
    }

    [Fact]
    public async Task Terminal_SetNumberShowsTheSandboxAndWhatTheSwitchAffects()
    {
        var fake = new FakePc(PcSandbox.Retail)
        {
            IsInteractive = true,
            Answer = "n",
            Service = new(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"moniker":"abcdef"}""") }),
            Terminal = new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100),
        };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "2", "--seller-id", "1234567");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(fake.SwitchRuns);
        Assert.Equal(
            """
            ✓ Sandbox     RETAIL → ABCDEF.2           Sandbox number 2
            ! Affects     Every user and game on this PC
            ! Restarts    XBOX services               XblAuthManager · GamingServices · DiagTrack
            ! Reopens     Microsoft Store · XBOX app  If they're open

            ? Confirm     Switch this PC to ABCDEF.2?  [y/N] ✗ Confirm     Canceled

            """.ReplaceLineEndings(),
            result.Stderr);
    }

    [Fact]
    public async Task Set_Number_NamesASellerItDidNotGetOnTheCommandLine()
    {
        var fake = new FakePc(PcSandbox.Retail)
        {
            Service = new(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"moniker":"abcdef"}""") }),
        };
        var previous = Environment.GetEnvironmentVariable("XBOX_SELLER_ID");
        Environment.SetEnvironmentVariable("XBOX_SELLER_ID", "1234567");
        try
        {
            var result = await fake.InvokeAsync("pc", "sandbox", "set", "2", "--confirm");

            Assert.Equal(0, result.ExitCode);
            Assert.Matches(@"--seller-id 1234567\s+XBOX_SELLER_ID", result.Stderr);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XBOX_SELLER_ID", previous);
        }
    }

    [Fact]
    public async Task Set_FullId_NeedsNoSignInSellerOrService()
    {
        // Preparing a sign-in fails in this mode without its settings, so a full ID mustn't need one.
        using var automation = TestEnvironment.UseAuthenticationMode("clientsecret");
        var fake = new FakePc(PcSandbox.Retail) { Auth = new FakeAuthenticationService(token: null) };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "ABCDEF.1", "--confirm");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["/set", "ABCDEF.1"], Assert.Single(fake.SwitchRuns).Arguments);
        Assert.Empty(fake.Service.Requests);
        Assert.Equal(0, fake.Auth.TokenRequests);
        Assert.Equal(0, fake.Auth.AccountRequests);
    }

    [Theory]
    [InlineData("01", "Invalid sandbox number '01'")]
    [InlineData("1000", "Invalid sandbox number '1000'")]
    [InlineData(null, "Required argument missing")]
    public async Task Set_InvalidNumber_FailsBeforeAnyRequestOrSwitch(string? number, string message)
    {
        var fake = new FakePc(PcSandbox.Retail);
        string[] args = ["pc", "sandbox", "set", "--seller-id", "1234567", "--confirm"];

        var result = await fake.InvokeAsync(number is null ? args : [.. args, number]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Usage:", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.Service.Requests);
        Assert.Equal(0, fake.Auth.TokenRequests);
        Assert.Empty(fake.ToolRuns);
    }

    [Fact]
    public async Task Set_Number_MonikerReadFailure_StopsWithoutTouchingThePc()
    {
        var fake = new FakePc(PcSandbox.Retail)
        {
            Service = new(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("""{"title":"Problem","detail":"XBOX services returned HTTP 404."}"""),
            }),
        };

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "set", "2", "--seller-id", "1234567", "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Single(fake.Service.Requests);
        Assert.Contains("Sandbox number 2 could not be resolved", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("XBOX services returned HTTP 404.", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("which needs no sign-in", result.Stderr, StringComparison.Ordinal);
        Assert.Equal([["/get"]], fake.ToolRuns.Select(run => run.Arguments));
    }

    [Fact]
    public async Task Set_Number_RefusedMonikerRead_SuggestsTheFullId()
    {
        var fake = new FakePc(PcSandbox.Retail)
        {
            Service = new(new HttpResponseMessage(HttpStatusCode.Forbidden)),
        };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "2", "--seller-id", "1234567", "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Check that you're signed in and have access to seller 1234567.", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Or pass the full sandbox ID, such as ABCDEF.2", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.SwitchRuns);
    }

    [Fact]
    public async Task Set_Number_SignedOut_StopsWithoutTouchingThePc()
    {
        var fake = new FakePc(PcSandbox.Retail) { Auth = new FakeAuthenticationService(token: null) };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "2", "--seller-id", "1234567", "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Run 'xbox auth login' first", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Or pass the full sandbox ID, such as ABCDEF.2, which needs no sign-in or seller.", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.Service.Requests);
        Assert.Empty(fake.SwitchRuns);
    }

    [Fact]
    public async Task Set_Number_NoSeller_SuggestsTheFullId()
    {
        var fake = new FakePc(PcSandbox.Retail);
        var previous = Environment.GetEnvironmentVariable("XBOX_SELLER_ID");
        Environment.SetEnvironmentVariable("XBOX_SELLER_ID", null);
        try
        {
            var result = await fake.InvokeAsync("pc", "sandbox", "set", "2", "--confirm");

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("No seller-id is set.", result.Stderr, StringComparison.Ordinal);
            Assert.Contains("Or pass the full sandbox ID, such as ABCDEF.2", result.Stderr, StringComparison.Ordinal);
            Assert.Empty(fake.Service.Requests);
            Assert.Empty(fake.SwitchRuns);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XBOX_SELLER_ID", previous);
        }
    }

    [Theory]
    [InlineData("RETAIL", false, new[] { "/retail" })]
    [InlineData("retail", true, new[] { "/retail", "/noApps" })]
    [InlineData("XDKS.1", true, new[] { "/set", "XDKS.1", "/noApps" })]
    public async Task Set_MapsToTheToolArguments(string sandbox, bool noApps, string[] expected)
    {
        var fake = new FakePc("ABCDEF.1");
        string[] args = ["pc", "sandbox", "set", sandbox, "--yes", "--output", "json"];

        var result = await fake.InvokeAsync(noApps ? [.. args, "--no-apps"] : args);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, Assert.Single(fake.SwitchRuns).Arguments);
        using var json = JsonDocument.Parse(result.Stdout);
        Assert.Equal(sandbox.ToUpperInvariant(), json.RootElement.GetProperty("sandbox").GetString());
        Assert.Equal("ABCDEF.1", json.RootElement.GetProperty("previousSandbox").GetString());
    }

    [Fact]
    public async Task Set_SameSandbox_SwitchesAgainAfterSayingWhy()
    {
        var fake = new FakePc("XDKS.1") { IsInteractive = true, Answer = "y" };

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "set", "xdks.1", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["/set", "XDKS.1"], Assert.Single(fake.SwitchRuns).Arguments);
        Assert.Matches(
            "✓ Sandbox +XDKS.1 +Already in use; switching again can fix sign-in that still uses the previous sandbox",
            result.Stderr);
        Assert.Matches("! Restarts +XBOX services", result.Stderr);
        Assert.Contains("Switch this PC to XDKS.1 again?", result.Stderr, StringComparison.Ordinal);
        Assert.Equal("""{"sandbox":"XDKS.1","previousSandbox":"XDKS.1"}""", result.Stdout.Trim());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Set_PromptSaysWhetherAppsReopen(bool noApps, bool mentionsApps)
    {
        var fake = new FakePc(PcSandbox.Retail) { IsInteractive = true, Answer = "n" };
        string[] args = ["pc", "sandbox", "set", "XDKS.1"];

        var result = await fake.InvokeAsync(noApps ? [.. args, "--no-apps"] : args);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(fake.SwitchRuns);
        Assert.Matches("! Restarts +XBOX services +XblAuthManager · GamingServices · DiagTrack", result.Stderr);
        Assert.Equal(mentionsApps, result.Stderr.Contains("! Reopens", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Set_WhenGetFails_StopsBeforeThePrompt()
    {
        var fake = new FakePc(PcSandbox.Retail)
        {
            IsInteractive = true,
            Answer = "y",
            GetExitCode = PcSandbox.GamingServicesFailureExitCode,
        };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Empty(fake.SwitchRuns);
        Assert.DoesNotContain("[y/N]", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Gaming Services is missing", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_CancelledDuringThePrompt_DoesNotRunTheSwitch()
    {
        using var cancellation = new CancellationTokenSource();
        var fake = new FakePc(PcSandbox.Retail)
        {
            IsInteractive = true,
            Answer = "y",
            OnPrompt = cancellation.Cancel,
            Cancellation = cancellation.Token,
        };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1");

        Assert.Equal(130, result.ExitCode);
        Assert.Empty(fake.SwitchRuns);
        Assert.Empty(result.Stdout);
        Assert.EndsWith("? Confirm     Switch this PC to XDKS.1?   [y/N] " + Environment.NewLine, result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_Confirm_StillSaysWhatTheSwitchAffects()
    {
        var result = await new FakePc(PcSandbox.Retail).InvokeAsync("pc", "sandbox", "set", "XDKS.1", "--confirm");

        Assert.Equal(0, result.ExitCode);
        Assert.Matches(
            "! Affects .*\n! Restarts .*\n! Reopens .*\n✓ Confirm +Switch this PC to XDKS.1\\? +--confirm\n",
            result.Stderr.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Set_CancelledWhileTheToolRuns_WarnsTheSwitchMayStillFinish()
    {
        var fake = new FakePc(PcSandbox.Retail) { SwitchIsCancelled = true };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1", "--confirm");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("the switch may still complete", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/elevated-set")]
    [InlineData("XDKS.1 /noApps")]
    [InlineData("..")]
    [InlineData("XDKS_1")]
    [InlineData("XDKS-1")]
    public async Task Set_RejectsAnImplausibleIdBeforeRunningTheTool(string sandbox)
    {
        var fake = new FakePc(PcSandbox.Retail);

        var result = await fake.InvokeAsync("pc", "sandbox", "set", sandbox, "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("is not a valid sandbox ID", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.ToolRuns);
    }

    [Fact]
    public async Task Set_WithoutConfirmationOutsideATerminal_FailsClosed()
    {
        var fake = new FakePc(PcSandbox.Retail) { IsInteractive = false };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Run again with --confirm", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(fake.SwitchRuns);
    }

    [Theory]
    [InlineData("y", 0, 1)]
    [InlineData("n", 1, 0)]
    public async Task Set_InATerminal_FollowsThePromptAnswer(string answer, int exitCode, int runs)
    {
        var fake = new FakePc(PcSandbox.Retail) { IsInteractive = true, Answer = answer };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1");

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(runs, fake.SwitchRuns.Count);
        Assert.Matches(@"Switch this PC to XDKS\.1\?\s+\[y/N\]", result.Stderr);
    }

    [Theory]
    [InlineData(1223, "administrator prompt was declined")]
    [InlineData(unchecked((int)0x80131509), "Gaming Services is missing, out of date, or not working")]
    [InlineData(5, "failed with exit code 0x00000005")]
    public async Task Set_ToolFailure_ExplainsTheExitCodeAndWhereToGetHelp(int toolExitCode, string expected)
    {
        var fake = new FakePc(PcSandbox.Retail) { SwitchExitCode = toolExitCode };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1", "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains(expected, result.Stderr, StringComparison.Ordinal);
        // The tool already printed the troubleshooting link, so the CLI adds only the feedback hint.
        Assert.Equal(2, result.Stderr.Split(PcSandbox.TroubleshootingUrl).Length);
        Assert.Contains("XblPCSandbox /feedback", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_ToolSucceedsButTheSandboxDidNotChange_Fails()
    {
        var fake = new FakePc(PcSandbox.Retail) { SwitchApplies = false };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1", "--confirm");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("this PC uses RETAIL rather than XDKS.1", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Run the switch again", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_ToolDoesNotReportTheNewSandbox_AsksAgain()
    {
        var fake = new FakePc(PcSandbox.Retail) { SwitchReportsResult = false };

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "set", "XDKS.1", "--confirm", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            [["/get"], ["/set", "XDKS.1"], ["/get"]],
            fake.ToolRuns.Select(run => run.Arguments));
        Assert.Equal("""{"sandbox":"XDKS.1","previousSandbox":"RETAIL"}""", result.Stdout.Trim());
    }

    [Fact]
    public async Task Set_TableOutput_RendersThePreviousSandbox()
    {
        var fake = new FakePc(PcSandbox.Retail);

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "set", "XDKS.1", "--confirm", "--output", "table");

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("PREVIOUS SANDBOX", lines[0], StringComparison.Ordinal);
        Assert.Contains(lines, line => line.Contains("XDKS.1", StringComparison.Ordinal)
            && line.Contains("RETAIL", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LaunchApps_RunsLaunchAppsAndReportsTheSandbox()
    {
        var fake = new FakePc("XDKS.1");

        var result = await fake.InvokeAsync(
            "pc", "sandbox", "launch-apps", "--output", "json-compact");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([["/get"], ["/launchApps"]], fake.ToolRuns.Select(run => run.Arguments));
        Assert.Equal("""{"sandbox":"XDKS.1"}""", result.Stdout.Trim());
        Assert.Matches(@"^· Sandbox\s+XDKS\.1", result.Stderr);
    }

    [Fact]
    public async Task Terminal_LaunchAppsShowsWhatReopenedWhere()
    {
        var result = await new FakePc("XDKS.1").InvokeAsync("pc", "sandbox", "launch-apps");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("● Reopened    Microsoft Store and XBOX app  in XDKS.1" + Environment.NewLine, result.Stdout);
    }

    [Fact]
    public async Task Terminal_GetShowsTheSandbox()
    {
        var result = await new FakePc(PcSandbox.Retail).InvokeAsync("pc", "sandbox", "get");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Sandbox   RETAIL   No development sandbox" + Environment.NewLine, result.Stdout);
    }

    [Fact]
    public async Task Terminal_SetShowsItsStepsAndTheSandboxItSwitchedTo()
    {
        var fake = new FakePc(PcSandbox.Retail) { IsInteractive = true, Answer = "y" };

        var result = await fake.InvokeAsync("pc", "sandbox", "set", "XDKS.1", "--no-apps");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            """
            ✓ Sandbox     RETAIL → XDKS.1
            ! Affects     Every user and game on this PC
            ! Restarts    XBOX services               XblAuthManager · GamingServices · DiagTrack

            ? Confirm     Switch this PC to XDKS.1?   [y/N] · Switching   RETAIL → XDKS.1             Usually takes 15-30 seconds
                          Approve the administrator prompt if Windows shows one.
              Current Sandbox: RETAIL
              Switching to sandbox XDKS.1
              Sandbox is now: XDKS.1


            """.ReplaceLineEndings(),
            result.Stderr);
        Assert.Equal("● Switched    XDKS.1                      from RETAIL" + Environment.NewLine, result.Stdout);
    }

    [Fact]
    public async Task LaunchApps_ToolFails_ExplainsTheExitCode()
    {
        var fake = new FakePc("XDKS.1") { LaunchAppsExitCode = 5 };

        var result = await fake.InvokeAsync("pc", "sandbox", "launch-apps");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("failed with exit code 0x00000005", result.Stderr, StringComparison.Ordinal);
        // The tool printed no link this time, so the CLI adds it.
        Assert.Contains(PcSandbox.TroubleshootingUrl, result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "Current Sandbox: XDKS.1" }, "XDKS.1")]
    [InlineData(new[] { "  current sandbox:   RETAIL  " }, "RETAIL")]
    [InlineData(new[] { "Current Sandbox: RETAIL", "Switching to sandbox XDKS.1", "Current Sandbox: XDKS.1" }, "XDKS.1")]
    [InlineData(new[] { "Current Sandbox:" }, null)]
    [InlineData(new[] { "Failed to get sandbox: boom" }, null)]
    [InlineData(new string[0], null)]
    public void ParseSandbox_ReadsTheLastLineWithTheValue(string[] lines, string? expected)
    {
        Assert.Equal(expected, PcSandbox.ParseSandbox(lines, PcSandbox.CurrentSandboxPrefix));
    }

    [Fact]
    public async Task PcRegistration_IsExperimentalAndHelpStatesTheSafety()
    {
        var root = Program.BuildRootCommand();
        var pc = root.Subcommands.Single(command => command.Name == "pc");
        Assert.Equal(CommandStage.Experimental, CommandMetadataRegistry.GetMetadata(pc).Stage);
        using var rootHelp = new StringWriter();
        CommandHelpWriter.WriteRoot(rootHelp, root, "xbox", width: 200);
        Assert.Contains("Inspect and change settings on this PC [Experimental]", rootHelp.ToString());

        foreach (var path in new[] { "", "sandbox", "sandbox get", "sandbox set", "sandbox launch-apps" })
        {
            var segments = new[] { "pc" }.Concat(path.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
            using var output = new StringWriter();
            using var error = new StringWriter();
            var parsed = root.Parse([.. segments, "--help"], Program.NoResponseFileConfig);
            Assert.Equal(0, await parsed.InvokeAsync(new() { Output = output, Error = error }));
            Assert.Contains("EXPERIMENTAL" + Environment.NewLine, output.ToString());
            Assert.Empty(error.ToString());
            var unwrapped = string.Join(' ', output.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (path is "sandbox set")
            {
                Assert.Contains("Restarts XBOX services", unwrapped);
            }
            else if (path is "sandbox launch-apps")
            {
                Assert.Contains("Closes and reopens the Microsoft Store and XBOX app", unwrapped);
            }
        }
    }

    [Fact]
    public async Task RunProcess_OnCancel_StopsTheTool()
    {
        var (fileName, arguments) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "ping.exe"), new[] { "-n", "60", "127.0.0.1" })
            : ("/bin/sleep", new[] { "60" });
        using var diagnostics = new StringWriter();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var started = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PcSandbox.RunProcessAsync(fileName, arguments, diagnostics, cancellation.Token));

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(30), "The tool was not stopped.");
    }

    [Fact]
    public void LocateTool_PrefersAConfiguredPathAndRejectsAMissingOne()
    {
        var fake = new FakePc(PcSandbox.Retail);

        Assert.Equal(ToolPath, PcSandbox.LocateTool($" {ToolPath} ", fake.Dependencies));
        var missing = Assert.Throws<FileNotFoundException>(
            () => PcSandbox.LocateTool(@"D:\missing\XblPCSandbox.exe", fake.Dependencies));
        Assert.Contains("XblPCSandbox:Path is set to", missing.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Stands in for XblPCSandbox.exe and the OS. Prints what the real tool prints, so the commands
    /// parse the same lines they parse on a PC, without touching the machine.
    /// </summary>
    private sealed class FakePc(string sandbox)
    {
        private string inUse = sandbox;

        public bool IsWindows { get; init; } = true;
        public bool IsInteractive { get; init; }
        public string? Answer { get; init; }
        public bool ToolInstalled { get; init; } = true;
        public int GetExitCode { get; init; }
        public string[]? GetOutput { get; init; }
        public int SwitchExitCode { get; init; }
        public bool SwitchApplies { get; init; } = true;
        public bool SwitchReportsResult { get; init; } = true;
        public bool SwitchIsCancelled { get; init; }
        public int LaunchAppsExitCode { get; init; }
        public Action? OnPrompt { get; init; }
        public CancellationToken Cancellation { get; init; }
        public List<(string Tool, IReadOnlyList<string> Arguments)> ToolRuns { get; } = [];

        public List<(string Tool, IReadOnlyList<string> Arguments)> SwitchRuns =>
            ToolRuns.Where(run => run.Arguments[0] is "/set" or "/retail").ToList();

        public PcSandboxDependencies Dependencies => new(
            () => IsWindows,
            path => ToolInstalled && string.Equals(path, ToolPath, StringComparison.OrdinalIgnoreCase),
            () => [@"C:\elsewhere", ToolDirectory],
            (tool, arguments, diagnostics, _) => Task.FromResult(RunTool(tool, arguments, diagnostics)),
            new TerminalPrompt(
                () => IsInteractive,
                () =>
                {
                    OnPrompt?.Invoke();
                    return Answer;
                },
                (_, _) => throw new InvalidOperationException("Unexpected secret prompt.")));

        private int RunTool(string tool, IReadOnlyList<string> arguments, TextWriter diagnostics)
        {
            ToolRuns.Add((tool, arguments));
            switch (arguments[0])
            {
                case "/get":
                    foreach (var line in GetOutput ?? [$"Current Sandbox: {inUse}"])
                    {
                        diagnostics.WriteLine($"  {line}");
                    }

                    return GetExitCode;

                case "/launchApps":
                    return LaunchAppsExitCode;

                default:
                    var target = arguments[0] == "/retail" ? PcSandbox.Retail : arguments[1];
                    diagnostics.WriteLine($"  Current Sandbox: {inUse}");
                    diagnostics.WriteLine($"  Switching to sandbox {target}");
                    if (SwitchIsCancelled)
                    {
                        throw new OperationCanceledException();
                    }

                    if (SwitchExitCode != 0)
                    {
                        // As the real tool does on any failure.
                        diagnostics.WriteLine(FormattableString.Invariant(
                            $"  Failed to switch sandbox and restart apps: 0x{SwitchExitCode:X8}"));
                        diagnostics.WriteLine($"  For troubleshooting help, visit {PcSandbox.TroubleshootingUrl}");
                        return SwitchExitCode;
                    }

                    if (SwitchApplies)
                    {
                        inUse = target;
                    }

                    if (SwitchReportsResult)
                    {
                        diagnostics.WriteLine($"  Sandbox is now: {inUse}");
                    }

                    return 0;
            }
        }

        /// <summary>Answers the requests a sandbox number makes. None are expected when unset.</summary>
        public XboxPartnerHttpMessageHandler Service { get; init; } = new();

        public FakeAuthenticationService Auth { get; init; } =
            new(FakeAuthenticationService.CreateToken(tenantId: "test-tenant"));

        /// <summary>The terminal the output is laid out for: a pipe, so long notes don't wrap, unless a test sets one.</summary>
        public TerminalCapabilities Terminal { get; init; } = TerminalCapabilities.Redirected;

        public async Task<(int ExitCode, string Stdout, string Stderr)> InvokeAsync(params string[] args)
        {
            using var httpClient = new HttpClient(Service);
            var root = Program.BuildRootCommand(pcCommandFactory: () => PcCommandFactory.Create(
                Dependencies,
                configuration => new XboxPartnerClient(configuration, httpClient, Auth)));
            var oldOut = Console.Out;
            var oldError = Console.Error;
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            using var terminal = TerminalStream.Simulate(Terminal);
            try
            {
                Console.SetOut(stdout);
                Console.SetError(stderr);
                ContextResolver.ReadIdentityAsync = _ => SignedInIdentity.FromCacheAsync(Auth, CancellationToken.None);
                ContextStore.DefaultDirectory = () => Path.Combine(Path.GetTempPath(), $"pc-tests-{Guid.NewGuid():N}");
                var parseResult = await Program.ResolveContextAsync(root.Parse(args, Program.NoResponseFileConfig), args);
                var exitCode = parseResult is null ? 1 : await parseResult.InvokeAsync(cancellationToken: Cancellation);
                return (exitCode, stdout.ToString(), stderr.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldError);
                TestEnvironment.Reset();
            }
        }
    }
}
