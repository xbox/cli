// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Presentation;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class DestructiveOperationGuardTests
{
    [Fact]
    public async Task RawApi_DestructiveOperation_WithoutConfirm_IsRefused()
    {
        // Without --confirm, a destructive operation must not proceed. With no input
        // available to confirm interactively, the guard returns a non-zero exit code
        // before any network call is attempted.
        var originalError = Console.Error;
        var originalIn = Console.In;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        Console.SetIn(new StringReader(string.Empty));
        try
        {
            var result = await Program.Main(new[]
            {
                "playfab", "api", "/Admin/DeleteTitle",
                "--playfab-title-id", "ABC123",
            });

            Assert.Equal(1, result);
            var stderr = errorWriter.ToString();
            Assert.Contains("Can't be undone", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetIn(originalIn);
        }
    }

    [Fact]
    public async Task RawApi_ObfuscatedDestructivePath_WithoutConfirm_IsRefused()
    {
        // A destructive op disguised with a backslash
        // (System.Uri normalizes "/Admin\DeleteTitle" -> "/Admin/DeleteTitle" on the wire)
        // must still be caught by the guard, not slip past it unconfirmed.
        var originalError = Console.Error;
        var originalIn = Console.In;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        Console.SetIn(new StringReader(string.Empty));
        try
        {
            var result = await Program.Main(new[]
            {
                "playfab", "api", "/Admin\\DeleteTitle",
                "--playfab-title-id", "ABC123",
            });

            Assert.Equal(1, result);
            var stderr = errorWriter.ToString();
            Assert.Contains("Can't be undone", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetIn(originalIn);
        }
    }

    [Theory]
    [InlineData("--confirm")]
    [InlineData("--yes")]
    [InlineData("-y")]
    public async Task RawApi_DestructiveOperation_WithConfirm_PassesGuard(string confirmFlag)
    {
        // With --confirm (or its --yes/-y aliases), the destructive guard must NOT block
        // the call. We override --client-id to a zero GUID so MSAL silent acquisition finds
        // no matching cached accounts (regardless of whether the developer running the test
        // is logged in against the real client-id), forcing a deterministic downstream
        // auth failure. The assertion is that the failure message is NOT the
        // destructive-guard message — proving the guard was bypassed cleanly.
        var originalError = Console.Error;
        var originalIn = Console.In;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        Console.SetIn(new StringReader(string.Empty));
        try
        {
            var result = await Program.Main(new[]
            {
                "playfab", "api", "/Admin/DeleteTitle",
                "--playfab-title-id", "ABC123",
                "--client-id", "00000000-0000-0000-0000-000000000000",
                confirmFlag,
            });

            // The call still fails (no MSAL-cached token), but for a different reason
            // than the destructive guard — proving the confirm flag passed through correctly.
            Assert.Equal(1, result);
            var stderr = errorWriter.ToString();
            Assert.Contains("✓ Confirm     DeleteTitle on ABC123?      --confirm", stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("Not confirmed", stderr, StringComparison.Ordinal);
            Assert.Contains("Request failed", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetIn(originalIn);
        }
    }

    [Fact]
    public async Task Mps_BuildDelete_WithoutConfirm_IsRefused()
    {
        // The mps commands route through the shared Program.InvokeApiAsync path, so the
        // destructive guard must fire for `mps build delete` (-> /MultiplayerServer/DeleteBuild)
        // just as it does for `playfab api`. This proves the guard lives at the shared chokepoint
        // and not only at the api-call call site.
        var originalError = Console.Error;
        var originalIn = Console.In;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        Console.SetIn(new StringReader(string.Empty));
        try
        {
            var result = await Program.Main(new[]
            {
                "playfab", "mps", "build", "delete",
                "--playfab-title-id", "ABC123",
                "--body", "{\"BuildId\":\"00000000-0000-0000-0000-000000000000\"}",
            });

            Assert.Equal(1, result);
            var stderr = errorWriter.ToString();
            Assert.Contains("Can't be undone", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetIn(originalIn);
        }
    }

    [Fact]
    public async Task Mps_ServerShutdown_WithoutConfirm_IsRefused()
    {
        // `mps server shutdown` maps to /MultiplayerServer/ShutdownMultiplayerServer,
        // which is irreversible but is NOT a Delete* operation. It must still be gated, proving
        // the classifier recognizes the Shutdown* prefix.
        var originalError = Console.Error;
        var originalIn = Console.In;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        Console.SetIn(new StringReader(string.Empty));
        try
        {
            var result = await Program.Main(new[]
            {
                "playfab", "mps", "server", "shutdown",
                "--playfab-title-id", "ABC123",
                "--body", "{\"SessionId\":\"00000000-0000-0000-0000-000000000000\"}",
            });

            Assert.Equal(1, result);
            var stderr = errorWriter.ToString();
            Assert.Contains("Can't be undone", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetIn(originalIn);
        }
    }

    [Fact]
    public void Root_HasRecursiveConfirmOption()
    {
        // --confirm is declared once as a recursive option on the root command so the
        // shared guard can read it for playfab api AND every mps/file subcommand.
        var command = Program.BuildRootCommand();
        var confirm = Assert.Single(command.Options, o => o.Name == "--confirm");

        Assert.True(confirm.Recursive);
        // --yes / -y are the Azure-standard aliases for the same option.
        Assert.Contains("--yes", confirm.Aliases);
        Assert.Contains("-y", confirm.Aliases);
    }

    /// <summary>
    /// Every command path that can delete production data: the raw API call, and the commands that
    /// confirm on their own rather than through it.
    /// </summary>
    public static TheoryData<string[], string> DestructiveCommands => new()
    {
        { ["playfab", "api", "/Admin/DeleteTitle"], "/Admin/DeleteTitle" },
        { ["playfab", "group", "delete", "--group", "0123456789ABCDEF"], "/Group/DeleteGroup" },
        { ["playfab", "group", "role", "delete", "--group", "0123456789ABCDEF", "--role-id", "R1"], "/Group/DeleteRole" },
        {
            ["playfab", "file", "delete", "--entity-id", "E1", "--entity-type", "title_player_account", "save.dat"],
            "/File/DeleteFiles"
        },
    };

    /// <summary>
    /// A missing title is reported before the command runs, so nobody is asked to confirm a
    /// deletion with no target.
    /// </summary>
    [Theory]
    [MemberData(nameof(DestructiveCommands))]
    public async Task MissingTitle_FailsBeforeAnyConfirmationPrompt(string[] command, string apiPath)
    {
        var handler = RoutingSuccessHandler();

        var result = await InvokeWithClientSeamAsync(handler, command);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("No playfab-title-id is set. Pass --playfab-title-id, set XBOX_PLAYFAB_TITLE_ID, or run 'xbox context set playfab-title-id <value>'.", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Can't be undone", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(apiPath, result.Stderr, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    /// <summary>With <c>--confirm</c>, a destructive command shows what it changes, without a blank line or a question, and sends its request.</summary>
    [Theory]
    [MemberData(nameof(DestructiveCommands))]
    public async Task Confirmed_SendsTheRequest(string[] command, string apiPath)
    {
        var handler = RoutingSuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler, [.. command, "--confirm", "--playfab-title-id", "ABC12"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Matches(
            $@"! Destructive  {apiPath} +Can't be undone\r?\n✓ Confirm     {DestructiveOperations.GetOperationName(apiPath)} on ABC12\? +--confirm",
            result.Stderr);
        Assert.Equal(apiPath, handler.Requests[^1].Path);
    }

    /// <summary>
    /// Without <c>--confirm</c>, and with nobody to answer the prompt, a destructive command warns
    /// and sends no change.
    /// </summary>
    [Theory]
    [MemberData(nameof(DestructiveCommands))]
    public async Task Unconfirmed_WarnsAndSendsNothing(string[] command, string apiPath)
    {
        var handler = RoutingSuccessHandler();

        var result = await InvokeWithClientSeamAsync(handler, [.. command, "--playfab-title-id", "ABC12"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"! Destructive  {apiPath}", result.Stderr, StringComparison.Ordinal);
        Assert.Matches($@"(\r?\n){{2}}✗ Confirm     {DestructiveOperations.GetOperationName(apiPath)} on ABC12\? +Not confirmed", result.Stderr);
        Assert.Empty(result.Stdout);
        AssertSentOnlyALookup(handler);
    }

    /// <summary>
    /// A group command looks up the group it deletes, a read, before it asks; nothing else may be sent.
    /// </summary>
    private static void AssertSentOnlyALookup(RoutingHttpHandler handler) =>
        Assert.All(handler.Requests, request => Assert.Equal("/Group/GetGroup", request.Path));

    /// <summary>
    /// The confirmation names the title a request goes to, but not for a studio operation, which
    /// isn't scoped to one even when the command line names a title.
    /// </summary>
    [Theory]
    [InlineData("/MultiplayerServer/DeleteBuild", true)]
    [InlineData("/Studio/DeleteServicePrincipalAccess", false)]
    public async Task Unconfirmed_NamesTheTitleUnlessTheOperationIsTheStudios(string apiPath, bool namesTitle)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler, ["playfab", "api", apiPath, "--body", "{}", "--playfab-title-id", "ABC12"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"! Destructive  {apiPath}", result.Stderr, StringComparison.Ordinal);
        Assert.Equal(namesTitle, result.Stderr.Contains("Title       ABC12", StringComparison.Ordinal));
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// With <c>--no-input</c>, a destructive command refuses even at a terminal that would answer
    /// <c>yes</c>, names <c>--confirm</c>, and sends no change. Without it, the same terminal is asked,
    /// which shows the refusal came from <c>--no-input</c> rather than from a missing terminal.
    /// </summary>
    [Theory]
    [MemberData(nameof(DestructiveCommands))]
    public async Task NoInput_RefusesAtATerminalAndSendsNothing(string[] command, string apiPath)
    {
        var handler = RoutingSuccessHandler();
        int reads = 0;
        var terminal = new TerminalPrompt(
            () => true,
            () =>
            {
                reads++;
                return "yes";
            },
            (_, _) => throw new InvalidOperationException("Must not read a secret."));

        var result = await InvokeWithClientSeamAsync(
            handler, [.. command, "--no-input", "--playfab-title-id", "ABC12"], prompt: terminal);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"! Destructive  {apiPath}", result.Stderr, StringComparison.Ordinal);
        Assert.Matches($@"✗ Confirm     {DestructiveOperations.GetOperationName(apiPath)} on ABC12\? +Not confirmed", result.Stderr);
        Assert.Contains("--confirm", result.Stderr, StringComparison.Ordinal);
        Assert.Equal(0, reads);
        AssertSentOnlyALookup(handler);
        // --no-input ends with the invocation that passed it.
        Assert.True(terminal.IsInteractive);

        var asked = await InvokeWithClientSeamAsync(handler, [.. command, "--playfab-title-id", "ABC12"], prompt: terminal);

        Assert.Equal(0, asked.ExitCode);
        Assert.Contains("[yes/N]", asked.Stderr, StringComparison.Ordinal);
        Assert.Equal(1, reads);
        Assert.Equal(apiPath, handler.Requests[^1].Path);
    }

    /// <summary>
    /// <c>/Admin/DeleteTitle</c> deletes the title it's sent to, so that title has to be on the
    /// command line: one from saved context can change without anyone seeing it. The refusal comes
    /// before any prompt, even with <c>--confirm</c>, and spells out the command to run instead,
    /// with the title at the end, or before a <c>--</c>, after which it would be read as an
    /// argument.
    /// </summary>
    [Theory]
    [InlineData(
        new[] { "playfab", "api", "/Admin/DeleteTitle", "--confirm" },
        "xbox playfab api /Admin/DeleteTitle --confirm --playfab-title-id ABC12")]
    [InlineData(
        new[] { "playfab", "api", "--confirm", "--", "/Admin/DeleteTitle" },
        "xbox playfab api --confirm --playfab-title-id ABC12 -- /Admin/DeleteTitle")]
    public async Task DeleteTitle_RefusesASavedTitleAndSaysWhatToRun(string[] command, string suggestion)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(handler, command, savedTitle: "ABC12");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            [
                "· Context     --playfab-title-id ABC12    saved context",
                "✗ Error       '/Admin/DeleteTitle' acts on playfab-title-id ABC12, which comes from saved context.",
                "              The target of a destructive operation must be named on the command line. To proceed, run:",
                "                " + suggestion,
            ],
            result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(result.Stdout);
        Assert.Null(handler.LastRequest);

        // The suggestion runs as printed: the title comes from its flag, and the path is still
        // the path.
        var retry = Program.BuildRootCommand().Parse(suggestion.Split(' ')[1..], Program.NoResponseFileConfig);
        Assert.Empty(retry.Errors);
        Assert.Equal("ABC12", retry.GetSharedValue(Program.PlayFabTitleIdOption));
        Assert.Equal(
            "/Admin/DeleteTitle",
            Assert.Single(retry.GetResult(retry.CommandResult.Command.Arguments[0])!.Tokens).Value);
    }

    /// <summary>
    /// A title from <c>XBOX_PLAYFAB_TITLE_ID</c> isn't on the command line either: a shell profile
    /// or a parent process can set it unseen, so it's named and then refused the same way.
    /// </summary>
    [Fact]
    public async Task DeleteTitle_RefusesATitleFromTheEnvironmentAndSaysWhatToRun()
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "api", "/Admin/DeleteTitle", "--confirm"],
            environmentTitle: "ABC12");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            [
                "· Context     --playfab-title-id ABC12    XBOX_PLAYFAB_TITLE_ID",
                "✗ Error       '/Admin/DeleteTitle' acts on playfab-title-id ABC12, which comes from XBOX_PLAYFAB_TITLE_ID.",
                "              The target of a destructive operation must be named on the command line. To proceed, run:",
                "                xbox playfab api /Admin/DeleteTitle --confirm --playfab-title-id ABC12",
            ],
            result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(result.Stdout);
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// Rolling over registry credentials names nothing but the title, so a title from saved context
    /// is refused the same way, even with <c>--confirm</c>.
    /// </summary>
    [Fact]
    public async Task CredentialsRollover_RefusesASavedTitleAndSaysWhatToRun()
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "mps", "container-registry", "credentials", "rollover", "--confirm"],
            savedTitle: "ABC12");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            [
                "· Context     --playfab-title-id ABC12    saved context",
                "✗ Error       '/MultiplayerServer/RolloverContainerRegistryCredentials' acts on playfab-title-id ABC12, which comes from saved context.",
                "              The target of a destructive operation must be named on the command line. To proceed, run:",
                "                xbox playfab mps container-registry credentials rollover --confirm --playfab-title-id ABC12",
            ],
            result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// The suggested command can be pasted back into a shell: arguments a shell would split or
    /// interpret are quoted, and the rest are left alone. An inline <c>--body</c> goes to stderr,
    /// where CI logs keep it, so its value isn't repeated, in either form the option takes; the
    /// refusal says where to put it back.
    /// </summary>
    [Theory]
    [InlineData("--body", """{"Note": "a b", "Secret": "s3cret"}""")]
    [InlineData("--body={\"Secret\":\"s3cret\"}", null)]
    public async Task DeleteTitle_RefusalQuotesArgumentsAndLeavesOutAnInlineBody(string bodyOption, string? bodyValue)
    {
        var handler = SuccessHandler();
        string[] body = bodyValue is null ? [bodyOption] : [bodyOption, bodyValue];

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "api", "/Admin\\DeleteTitle", .. body, "-y"],
            savedTitle: "ABC12");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            Environment.NewLine
            + """                xbox playfab api '/Admin\DeleteTitle' --body <body> -y --playfab-title-id ABC12"""
            + Environment.NewLine
            + "              The --body value isn't repeated, since a request body can hold secrets; put it in place "
            + "of <body>." + Environment.NewLine,
            result.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", result.Stderr, StringComparison.Ordinal);
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// A file path is repeated as a literal argument for the shell, PowerShell on Windows and a
    /// POSIX shell elsewhere: a <c>$</c> or a backtick in it isn't expanded, and an apostrophe is
    /// escaped, so it can't end the quoted argument early and leave the rest to be run. A
    /// <c>--body-file</c> path isn't a secret, so it's repeated, and without a <c>--body</c>
    /// there's nothing to put back.
    /// </summary>
    [Fact]
    public async Task DeleteTitle_RefusalKeepsAFilePathLiteral()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"xbox-refusal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var bodyFile = Path.Combine(directory, "don't $HOME `whoami`; rm -rf.json");
        await File.WriteAllTextAsync(bodyFile, "{}");
        try
        {
            var handler = SuccessHandler();

            var result = await InvokeWithClientSeamAsync(
                handler,
                ["playfab", "api", "/Admin/DeleteTitle", "--body-file", bodyFile, "--confirm"],
                savedTitle: "ABC12");

            var quoted = OperatingSystem.IsWindows()
                ? $"'{bodyFile.Replace("'", "''", StringComparison.Ordinal)}'"
                : $"'{bodyFile.Replace("'", "'\"'\"'", StringComparison.Ordinal)}'";
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(
                $"  xbox playfab api /Admin/DeleteTitle --body-file {quoted} --confirm --playfab-title-id ABC12"
                + Environment.NewLine,
                result.Stderr,
                StringComparison.Ordinal);
            Assert.DoesNotContain("<body>", result.Stderr, StringComparison.Ordinal);
            Assert.Null(handler.LastRequest);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Named on the command line, the title is deleted as confirmed, whatever the environment
    /// says.
    /// </summary>
    [Fact]
    public async Task DeleteTitle_ProceedsWhenTheTitleIsOnTheCommandLine()
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "api", "/Admin/DeleteTitle", "--confirm", "--playfab-title-id", "ABC12"],
            environmentTitle: "ENV12");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "✓ Title       ABC12",
                "! Destructive  /Admin/DeleteTitle          Can't be undone",
                "✓ Confirm     DeleteTitle on ABC12?       --confirm",
                "",
                ""),
            result.Stderr);
        Assert.Equal("/Admin/DeleteTitle", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    /// <summary>
    /// Other destructive operations act on something their request names, inside the title, so an
    /// implicit title is allowed once confirmed, and named on stderr.
    /// </summary>
    [Theory]
    [InlineData(new[] { "playfab", "api", "/Admin/DeletePlayer" }, "/Admin/DeletePlayer", false)]
    [InlineData(new[] { "playfab", "mps", "build", "delete", "--body", "{\"BuildId\":\"b1\"}" }, "/MultiplayerServer/DeleteBuild", false)]
    [InlineData(new[] { "playfab", "api", "/Admin/DeletePlayer" }, "/Admin/DeletePlayer", true)]
    public async Task OtherDestructiveOperations_AcceptAnImplicitTitleAndNameIt(string[] command, string apiPath, bool fromVariable)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            [.. command, "--confirm"],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        Assert.Equal(0, result.ExitCode);
        var operation = DestructiveOperations.GetOperationName(apiPath);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                $"· Context     --playfab-title-id ABC12    {(fromVariable ? "XBOX_PLAYFAB_TITLE_ID" : "saved context")}",
                "✓ Title       ABC12",
                $"! Destructive  {apiPath,-26}  Can't be undone",
                $"✓ Confirm     {operation + " on ABC12?",-26}  --confirm",
                "",
                ""),
            result.Stderr);
        Assert.Equal(apiPath, handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    /// <summary>
    /// <c>api-policy set --overwrite</c> replaces the title's whole API access policy, so the
    /// title has to be on the command line, just as for <c>/Admin/DeleteTitle</c>. The suggested
    /// command doesn't repeat the inline statements, which would land in logs.
    /// </summary>
    [Theory]
    [InlineData(false, "saved context")]
    [InlineData(true, "XBOX_PLAYFAB_TITLE_ID")]
    public async Task ApiPolicyOverwrite_RefusesAnImplicitTitleAndSaysWhatToRun(bool fromVariable, string origin)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "api-policy", "set", "--policy-version", "3", "--statements", PolicyStatements, "--overwrite", "--confirm"],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        const string suggestion =
            "xbox playfab api-policy set --policy-version 3 --statements <statements> --overwrite --confirm --playfab-title-id ABC12";
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            [
                $"· Context     --playfab-title-id ABC12    {origin}",
                $"✗ Error       '/Admin/UpdatePolicy' with --overwrite acts on playfab-title-id ABC12, which comes from {origin}.",
                "              The target of a destructive operation must be named on the command line. To proceed, run:",
                "                " + suggestion,
                "              The --statements value isn't repeated, since a request body can hold secrets; put it in place of <statements>.",
            ],
            result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("pfrn:", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(result.Stdout);
        Assert.Null(handler.LastRequest);

        var retry = Program.BuildRootCommand().Parse(
            suggestion.Replace("<statements>", "[]", StringComparison.Ordinal).Split(' ')[1..],
            Program.NoResponseFileConfig);
        Assert.Empty(retry.Errors);
        Assert.Equal("ABC12", retry.GetSharedValue(Program.PlayFabTitleIdOption));
    }

    /// <summary>
    /// <c>playfab api</c> treats a policy overwrite set in the body as <c>api-policy set --overwrite</c>
    /// does: it needs the title on the command line and <c>--confirm</c>, and asks to replace the
    /// policy. Appending needs neither.
    /// </summary>
    [Theory]
    [InlineData(
        true,
        false,
        "ABC12",
        1,
        "'/Admin/UpdatePolicy' with OverwritePolicy in the body acts on playfab-title-id ABC12, which comes from saved context. "
            + "The target of a destructive operation must be named on the command line. To proceed, run: "
            + "xbox playfab api /Admin/UpdatePolicy --body <body> --playfab-title-id ABC12")]
    [InlineData(true, false, null, 1, "Confirm Replace the API policy on ABC12? Not confirmed Run again with --confirm")]
    [InlineData(true, true, null, 0, null)]
    [InlineData(false, false, "ABC12", 0, null)]
    public async Task PlayFabApiPolicyOverwriteInTheBody_NeedsTheTitleAndConfirm(
        bool overwrite, bool confirm, string? savedTitle, int expectedExit, string? expectedError)
    {
        var handler = SuccessHandler();
        string body = $$"""{"PolicyName":"ApiPolicy","PolicyVersion":3,"OverwritePolicy":{{(overwrite ? "true" : "false")}},"Statements":[]}""";
        string[] args = ["playfab", "api", "/Admin/UpdatePolicy", "--body", body];
        args = savedTitle is null ? [.. args, "--playfab-title-id", "ABC12"] : args;

        var result = await InvokeWithClientSeamAsync(handler, confirm ? [.. args, "--confirm"] : args, savedTitle: savedTitle);

        Assert.Equal(expectedExit, result.ExitCode);
        if (expectedError is null)
        {
            Assert.NotNull(handler.LastRequest);
        }
        else
        {
            Assert.Contains(
                expectedError,
                string.Join(' ', result.Stderr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
                StringComparison.Ordinal);
            Assert.Null(handler.LastRequest);
        }
    }

    /// <summary>
    /// A policy overwrite read from <c>--body-file -</c> needs <c>--confirm</c>, even when stdin
    /// is a terminal that could be asked, because stdin already held the body.
    /// </summary>
    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    public async Task PlayFabApiPolicyOverwriteFromStdin_NeedsConfirmEvenInATerminal(bool overwrite, bool confirm, int expectedExit)
    {
        var handler = SuccessHandler();
        string body = $$"""{"PolicyName":"ApiPolicy","PolicyVersion":3,"OverwritePolicy":{{(overwrite ? "true" : "false")}},"Statements":[]}""";
        using var stdin = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
        var terminal = new TerminalPrompt(
            () => true, () => "yes", (_, _) => throw new InvalidOperationException("Must not read a secret."));
        string[] args = ["playfab", "api", "/Admin/UpdatePolicy", "--body-file", "-", "--playfab-title-id", "ABC12"];

        var result = await InvokeWithClientSeamAsync(handler, confirm ? [.. args, "--confirm"] : args, prompt: terminal, stdin: stdin);

        Assert.Equal(expectedExit, result.ExitCode);
        if (expectedExit == 0)
        {
            Assert.Equal(body, handler.LastRequestBody);
        }
        else
        {
            Assert.Equal(
                "✗ Error       '/Admin/UpdatePolicy' is destructive and requires --confirm when --body-file - reads stdin."
                    + Environment.NewLine,
                result.Stderr);
            Assert.Null(handler.LastRequest);
        }
    }

    /// <summary>
    /// Named on the command line, the title's policy is overwritten as confirmed, whatever the
    /// environment says.
    /// </summary>
    [Fact]
    public async Task ApiPolicyOverwrite_ProceedsWhenTheTitleIsOnTheCommandLine()
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "api-policy", "set", "--policy-version", "3",
             "--statements", PolicyStatements, "--overwrite", "--confirm", "--playfab-title-id", "ABC12"],
            environmentTitle: "ENV12");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Equal("/Admin/UpdatePolicy", handler.LastRequest!.RequestUri!.AbsolutePath);
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.True(body.RootElement.GetProperty("OverwritePolicy").GetBoolean());
    }

    /// <summary>
    /// <c>file delete --entity title</c> deletes the title's own files, and the title's ID is the
    /// title the request is sent to, so that title has to be on the command line.
    /// </summary>
    [Theory]
    [InlineData(false, "saved context")]
    [InlineData(true, "XBOX_PLAYFAB_TITLE_ID")]
    public async Task FileDeleteOfTheTitle_RefusesAnImplicitTitleAndSaysWhatToRun(bool fromVariable, string origin)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "file", "delete", "save.json", "--entity", "title", "--confirm"],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            [
                $"· Context     --playfab-title-id ABC12    {origin}",
                $"✗ Error       '/File/DeleteFiles' with --entity title acts on playfab-title-id ABC12, which comes from {origin}.",
                "              The target of a destructive operation must be named on the command line. To proceed, run:",
                "                xbox playfab file delete save.json --entity title --confirm --playfab-title-id ABC12",
            ],
            result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// Deleting a player's files, or the title's with the title on the command line, needs only
    /// confirmation.
    /// </summary>
    [Theory]
    [InlineData("title_player_account/TITLEPLAYER123")]
    [InlineData("title", "--playfab-title-id", "ABC12")]
    public async Task FileDelete_ProceedsWhenTheTargetIsOnTheCommandLine(params string[] entity)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "file", "delete", "save.json", "--entity", .. entity, "--confirm"],
            savedTitle: "ABC12");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/File/DeleteFiles", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    /// <summary>
    /// A <c>--player</c> other than <c>title/</c> is looked up in the title, so the title decides
    /// whose files go, and has to be on the command line. Nothing is looked up or sent.
    /// </summary>
    [Theory]
    [InlineData(false, "saved context", "steam/76561190000000001")]
    [InlineData(true, "XBOX_PLAYFAB_TITLE_ID", "steam/76561190000000001")]
    [InlineData(false, "saved context", "PLAYER123")]
    public async Task FileDeleteOfALookedUpPlayer_RefusesAnImplicitTitleAndSaysWhatToRun(bool fromVariable, string origin, string player)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "file", "delete", "save.json", "--player", player, "--confirm"],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            [
                $"· Context     --playfab-title-id ABC12    {origin}",
                $"✗ Error       '/File/DeleteFiles' with --player {player} acts on playfab-title-id ABC12, which comes from {origin}.",
                "              The target of a destructive operation must be named on the command line. To proceed, run:",
                $"                xbox playfab file delete save.json --player {player} --confirm --playfab-title-id ABC12",
            ],
            result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Null(handler.LastRequest);
    }

    /// <summary>A title player account needs no lookup, so it names its target as fully as <c>--entity</c> does.</summary>
    [Fact]
    public async Task FileDeleteOfATitlePlayerAccount_AcceptsAnImplicitTitle()
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "file", "delete", "save.json", "--player", "title/TITLEPLAYER123", "--confirm"],
            savedTitle: "ABC12");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/File/DeleteFiles", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Contains("TITLEPLAYER123", handler.LastRequestBody);
    }

    /// <summary>
    /// A batch that deletes, for a <c>--player</c> looked up in the title, acts on the title as
    /// <c>file delete</c> does, so the title has to be on the command line. Nothing is looked up or sent.
    /// </summary>
    [Theory]
    [InlineData(false, "saved context")]
    [InlineData(true, "XBOX_PLAYFAB_TITLE_ID")]
    public async Task OperationExecuteThatDeletesForALookedUpPlayer_RefusesAnImplicitTitle(bool fromVariable, string origin)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "economy", "inventory", "operation", "execute", "--player", "steam/76561190000000001", "--operations", DeleteBatch, "--confirm"],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            $"✗ Error       '/Inventory/ExecuteInventoryOperations' with --player steam/76561190000000001 and a Delete operation acts on playfab-title-id ABC12, which comes from {origin}.",
            result.Stderr);
        Assert.Contains("<operations>", result.Stderr);
        Assert.Contains("--confirm --playfab-title-id ABC12", result.Stderr);
        Assert.DoesNotContain("sword", result.Stderr);
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// Deleting keys of a player looked up by a platform ID in a title from saved context or the
    /// environment lets the title decide whose keys go, so it's refused. Nothing is looked up or sent.
    /// </summary>
    [Theory]
    [InlineData(false, "saved context")]
    [InlineData(true, "XBOX_PLAYFAB_TITLE_ID")]
    public async Task PlayerDataDeleteOfAPlatformPlayer_RefusesAnImplicitTitle(bool fromVariable, string origin)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "player-data", "delete", "--player", "steam/76561190000000001", "--key", "Level", "--confirm"],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            $"✗ Error       '/Admin/UpdateUserData' with --player steam/76561190000000001 acts on playfab-title-id ABC12, which comes from {origin}.",
            result.Stderr);
        Assert.Contains("--confirm --playfab-title-id ABC12", result.Stderr);
        Assert.Null(handler.LastRequest);
    }

    /// <summary>A master or title player account ID names the player itself, so an implicit title is accepted.</summary>
    [Theory]
    [InlineData("PLAYER123")]
    [InlineData("master/PLAYER123")]
    public async Task PlayerDataDeleteOfAPlayFabId_AcceptsAnImplicitTitle(string player)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "player-data", "delete", "--player", player, "--key", "Level", "--confirm"],
            savedTitle: "ABC12");

        Assert.DoesNotContain("acts on playfab-title-id", result.Stderr);
        Assert.Equal("/Admin/UpdateUserData", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    /// <summary>
    /// A title player account needs no lookup, and a batch that doesn't delete changes only the
    /// player's inventory, so neither is refused an implicit title.
    /// </summary>
    [Theory]
    [InlineData("title/TITLEPLAYER123", DeleteBatch, "/Inventory/ExecuteInventoryOperations")]
    [InlineData("PLAYER123", """[{"Add":{"Item":{"Id":"sword"},"Amount":1}}]""", "/Profile/GetTitlePlayersFromMasterPlayerAccountIds")]
    public async Task OperationExecute_AcceptsAnImplicitTitleWhenItNeedsNoLookupOrDoesNotDelete(string player, string batch, string lastPath)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "economy", "inventory", "operation", "execute", "--player", player, "--operations", batch, "--confirm"],
            savedTitle: "ABC12");

        Assert.DoesNotContain("acts on playfab-title-id", result.Stderr);
        Assert.Equal(lastPath, handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    private const string DeleteBatch = """[{"Delete":{"Item":{"Id":"sword"}}}]""";

    /// <summary>
    /// The player is looked up before the confirmation, so the <c>· Player</c> row comes first,
    /// and the confirmation names the title and whose files go.
    /// </summary>
    [Fact]
    public async Task FileDelete_LooksThePlayerUpBeforeItAsks()
    {
        var handler = new MockHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"code":200,"status":"OK","data":{"TitlePlayerAccounts":{"PLAYER123":{"Id":"TITLEPLAYER123","Type":"title_player_account"}}}}"""),
        });

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "file", "delete", "save.json", "--player", "PLAYER123", "--playfab-title-id", "ABC12"]);

        Assert.Equal(1, result.ExitCode);
        var lines = result.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Matches(@"^· Player +PLAYER123 +PLAYER123 · title player account TITLEPLAYER123$", lines[0]);
        Assert.Matches(@"^✓ Title +ABC12$", lines[1]);
        Assert.Matches(@"^✓ Entity +title_player_account TITLEPLAYER123$", lines[2]);
        Assert.Matches(@"^. Confirm +DeleteFiles on ABC12\? +Not confirmed$", lines[5]);
        Assert.Contains(lines, line => line.Contains("Not confirmed", StringComparison.Ordinal));
        Assert.Equal("/Profile/GetTitlePlayersFromMasterPlayerAccountIds", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    /// <summary>The confirmation says where a title that isn't on the command line came from.</summary>
    [Fact]
    public async Task FileDelete_ConfirmationNamesWhereTheTitleCameFrom()
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "file", "delete", "save.json", "--entity", "title_player_account/TITLEPLAYER123"],
            savedTitle: "ABC12");

        Assert.Equal(1, result.ExitCode);
        Assert.Matches(@"(?m)^· Context +--playfab-title-id ABC12 +saved context\r?$", result.Stderr);
        Assert.Contains("Entity      title_player_account TITLEPLAYER123", result.Stderr);
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// Appending leaves the rest of the policy in place, so an implicit title is still allowed,
    /// and named on stderr.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApiPolicyAppend_AcceptsAnImplicitTitleAndNamesIt(bool fromVariable)
    {
        var handler = SuccessHandler();

        var result = await InvokeWithClientSeamAsync(
            handler,
            ["playfab", "api-policy", "set", "--policy-version", "3", "--statements", PolicyStatements],
            savedTitle: fromVariable ? null : "ABC12",
            environmentTitle: fromVariable ? "ABC12" : null);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $"· Context     --playfab-title-id ABC12    {(fromVariable ? "XBOX_PLAYFAB_TITLE_ID" : "saved context")}"
            + Environment.NewLine + Environment.NewLine,
            result.Stderr);
        Assert.Equal("/Admin/UpdatePolicy", handler.LastRequest!.RequestUri!.AbsolutePath);
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.False(body.RootElement.GetProperty("OverwritePolicy").GetBoolean());
    }

    private const string PolicyStatements =
        """[{"Resource":"pfrn:api--*","Action":"*","Effect":"Allow","Principal":"*"}]""";

    /// <summary>
    /// A file operation isn't a data command: its success message goes to stderr and stdout stays
    /// empty, so a script capturing stdout can't mistake the message for data.
    /// </summary>
    [Fact]
    public async Task FileDelete_ReportsOnStderrAndWritesNothingToStdout()
    {
        var result = await InvokeWithClientSeamAsync(
            SuccessHandler(),
            ["playfab", "file", "delete", "save.json", "--entity-id", "E1", "--entity-type", "title_player_account",
             "--confirm", "--output", "json", "--playfab-title-id", "ABC12"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Matches(@"--confirm\r?\n\r?\n● Deleted +save\.json +1 file\r?\n$", result.Stderr);
    }

    /// <summary>
    /// A command can leave confirmation to the client's guard, passing <c>--confirm</c> through.
    /// Without it, the refusal is reported, and nothing is sent.
    /// </summary>
    [Fact]
    public async Task UnconfirmedCallThroughTheHelper_IsReportedAndNotSent()
    {
        var handler = SuccessHandler();
        using var client = PlayFabTestClient.Create(handler);
        var (apiPath, request) = PlayFab.Commands.FileCommandFactory.BuildDeleteCall("E1", "title", ["save.json"]);
        var stderr = new StringWriter();

        var exitCode = await PlayFab.Commands.PlayFabCommandHelper.RunAsync(
            client, apiPath, request, Output.OutputOptions.Json, new StringWriter(), stderr, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            "✗ Error       Request failed: '/File/DeleteFiles' is a destructive, irreversible operation that was not confirmed " +
                "by the caller." + Environment.NewLine,
            stderr.ToString());
        Assert.Null(handler.LastRequest);
    }

    /// <summary>
    /// The prompt shows the title and what the command line named, then the operation and that it
    /// can't be undone, then asks by the operation and title.
    /// </summary>
    [Fact]
    public async Task Prompt_ShowsWhatItChangesThenTheOperationThenAsks()
    {
        using var _ = TerminalStream.Simulate(new TerminalCapabilities(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100));
        var terminal = new TerminalPrompt(
            () => true, () => "yes", (_, _) => throw new InvalidOperationException("Must not read a secret."));

        var result = await InvokeWithClientSeamAsync(
            SuccessHandler(),
            ["playfab", "mps", "container-image", "untag", "--image", "nod-arena-server", "--tag", "1.0.2", "--playfab-title-id", "ABC123"],
            prompt: terminal);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "✓ Title       ABC123",
                "✓ Image name  nod-arena-server",
                "✓ Tag         1.0.2",
                "! Destructive  /MultiplayerServer/UntagContainerImage  Can't be undone",
                "",
                "? Confirm     UntagContainerImage on ABC123?  [yes/N] ",
                ""),
            result.Stderr);
    }

    [Theory]
    [InlineData("ImageName", "Image name")]
    [InlineData("BuildId", "Build ID")]
    [InlineData("VmId", "VM ID")]
    [InlineData("Tag", "Tag")]
    public void FieldLabel_ReadsAsWords(string field, string label) =>
        Assert.Equal(label, Program.FieldLabel(field));

    private static MockHttpMessageHandler SuccessHandler() =>
        new(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"code":200,"status":"OK","data":{}}"""),
        });

    /// <summary>Answers every request with its own success response, for a command that sends more than one.</summary>
    private static RoutingHttpHandler RoutingSuccessHandler() =>
        new(_ => RoutingHttpHandler.Json("""{"code":200,"status":"OK","data":{}}"""));

    /// <summary>
    /// Runs a command as Main does, filling in context values first, with
    /// <see cref="Program.ApiClientFactory"/> building the client over <paramref name="handler"/>,
    /// so no real sign-in or PlayFab call is involved. An account is signed in, with saved context
    /// in a temporary state directory. The title comes from the arguments, or from
    /// <c>XBOX_PLAYFAB_TITLE_ID</c> when <paramref name="environmentTitle"/> is set, or else from
    /// <paramref name="savedTitle"/>, if saved; the developer's own variables are cleared.
    /// </summary>
    private static async Task<(int ExitCode, string Stdout, string Stderr)> InvokeWithClientSeamAsync(
        HttpMessageHandler handler,
        string[] args,
        string? savedTitle = null,
        string? environmentTitle = null,
        TerminalPrompt? prompt = null,
        Stream? stdin = null)
    {
        string[] variables =
        [
            "XBOX_PLAYFAB_TITLE_ID",
            ContextProfiles.EnvironmentVariable,
            "XBOX_PLAYFAB__BASEURLTEMPLATE",
        ];
        var originalVariables = variables.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name));
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalIn = Console.In;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var httpClient = new HttpClient(handler);
        var stateDirectory = Path.Combine(Path.GetTempPath(), $"xbox-guard-{Guid.NewGuid():N}");
        Program.ApiClientFactory = configuration => new PlayFabApiClient(
            configuration,
            new FakeAuthenticationService(FakeAuthenticationService.CreateToken()),
            httpClient);
        Program.Prompt = prompt ?? TerminalPrompt.Default;
        var originalInputFactory = Program.StandardInputFactory;
        Program.StandardInputFactory = stdin is null ? originalInputFactory : () => stdin;

        try
        {
            foreach (var name in variables)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            Environment.SetEnvironmentVariable("XBOX_PLAYFAB_TITLE_ID", environmentTitle);
            var identity = new SignedInIdentity("tenant", "user");
            ContextStore.DefaultDirectory = () => stateDirectory;
            ContextResolver.ReadIdentityAsync = _ => Task.FromResult<SignedInIdentity?>(identity);
            if (savedTitle is not null)
            {
                await new ContextStore().UpdateAsync(
                    identity,
                    [new ContextChange("playfab-title-id", EndpointOverrideWarning.DefaultBaseUrlTemplate, savedTitle)]);
            }

            Console.SetOut(stdout);
            Console.SetError(stderr);
            Console.SetIn(new StringReader(string.Empty));
            var parseResult = await Program.ResolveContextAsync(
                Program.BuildRootCommand().Parse(args, Program.NoResponseFileConfig),
                args);
            var exitCode = parseResult is null ? 1 : await parseResult.InvokeAsync();
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Program.ApiClientFactory = null;
            Program.Prompt = TerminalPrompt.Default;
            Program.StandardInputFactory = originalInputFactory;
            TestEnvironment.Reset();
            if (Directory.Exists(stateDirectory))
            {
                Directory.Delete(stateDirectory, recursive: true);
            }

            foreach (var (name, value) in originalVariables)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Console.SetIn(originalIn);
        }
    }
}
