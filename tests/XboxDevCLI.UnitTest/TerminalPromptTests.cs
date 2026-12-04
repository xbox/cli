// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Moq;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

public class TerminalPromptTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void IsInteractive_NeedsATerminalAndNoNoInput(bool terminal, bool noInput, bool expected)
    {
        string[] arguments = noInput ? ["info", "--no-input"] : ["info"];
        var parseResult = Program.BuildRootCommand().Parse(arguments, Program.NoResponseFileConfig);

        TerminalPrompt.ResolveNoInput(parseResult);

        Assert.Empty(parseResult.Errors);
        Assert.Equal(expected, Answering(terminal).IsInteractive);
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData(" YES ", true)]
    [InlineData("n", false)]
    [InlineData("", false)]
    [InlineData("ye", false)]
    [InlineData("yep", false)]
    [InlineData(null, false)]
    public async Task ConfirmAsync_AcceptsOnlyYOrYes(string? answer, bool expected)
    {
        using var stderr = new StringWriter();

        bool confirmed = await Answering(true, answer).ConfirmAsync(Log(stderr), "Create this game?", CancellationToken.None);

        Assert.Equal(expected, confirmed);
        Assert.Equal(Environment.NewLine + "? Confirm     Create this game?           [y/N] ", stderr.ToString());
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("YES", true)]
    [InlineData("y", false)]
    public async Task ConfirmTypedAsync_NeedsTheWholeWord(string answer, bool expected)
    {
        using var stderr = new StringWriter();

        bool confirmed = await Answering(true, answer).ConfirmTypedAsync(
            Log(stderr), "Type yes to continue", "yes", CancellationToken.None);

        Assert.Equal(expected, confirmed);
        Assert.Equal(Environment.NewLine + "? Confirm     Type yes to continue        [yes/N] ", stderr.ToString());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AskAsync_WhenNotInteractiveRefusesWithoutReadingOrWriting(bool terminal, bool noInput)
    {
        string[] arguments = noInput ? ["info", "--no-input"] : ["info"];
        TerminalPrompt.ResolveNoInput(Program.BuildRootCommand().Parse(arguments, Program.NoResponseFileConfig));
        var prompt = Answering(terminal);
        using var stderr = new StringWriter();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => prompt.AskAsync(Log(stderr), "Your name", string.Empty, CancellationToken.None, "Name"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => prompt.AskSecretAsync(Log(stderr), "Password", CancellationToken.None));
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public async Task AskAsync_CtrlCEndsABlockedReadAndThePromptLine()
    {
        using var readerStarted = new ManualResetEventSlim();
        using var releaseReader = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        using var stderr = new StringWriter();
        var prompt = new TerminalPrompt(
            () => true,
            () =>
            {
                readerStarted.Set();
                releaseReader.Wait();
                return "y";
            },
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));

        try
        {
            var pending = prompt.AskAsync(Log(stderr), "Your name", string.Empty, cancellation.Token, "Name");
            Assert.True(readerStarted.Wait(TimeSpan.FromSeconds(10)));
            cancellation.Cancel();

            var completed = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(pending, completed);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            releaseReader.Set();
        }

        Assert.Equal("? Name        Your name " + Environment.NewLine, stderr.ToString());
    }

    [Theory]
    [InlineData("y")]
    [InlineData(null)]
    public async Task AskAsync_AnAnswerThatArrivesWithCtrlC_LosesToIt(string? answer)
    {
        using var cancellation = new CancellationTokenSource();
        using var stderr = new StringWriter();
        var prompt = new TerminalPrompt(
            () => true,
            () =>
            {
                cancellation.Cancel();
                return answer;
            },
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => prompt.ConfirmAsync(Log(stderr), "Delete this batch?", cancellation.Token));
        Assert.EndsWith("[y/N] " + Environment.NewLine, stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A masked read waits for the first key, echoes nothing, Backspace removes the last character, and other
    /// control keys are ignored.
    /// </summary>
    [Fact]
    public async Task ReadMaskedAsync_EchoesNothingAndHandlesBackspace()
    {
        var keys = new Queue<ConsoleKeyInfo>(
        [
            Key('\b', ConsoleKey.Backspace), Key('p', ConsoleKey.P), Key('w', ConsoleKey.W),
            Key('\b', ConsoleKey.Backspace), Key('\t', ConsoleKey.Tab), Key('d', ConsoleKey.D), Key('\r', ConsoleKey.Enter),
        ]);
        using var stderr = new StringWriter();
        int polls = 0;

        string? secret = await TerminalPrompt.ReadMaskedAsync(
            () => ++polls > 1, keys.Dequeue, stderr, CancellationToken.None);

        Assert.Equal("pd", secret);
        Assert.Equal(Environment.NewLine, stderr.ToString());
        Assert.Empty(keys);
    }

    [Fact]
    public async Task ReadMaskedAsync_CtrlCWhileWaitingForAKeyEndsTheLineAndThrows()
    {
        using var cancellation = new CancellationTokenSource();
        using var stderr = new StringWriter();
        var keys = new Queue<ConsoleKeyInfo>([Key('p', ConsoleKey.P)]);

        var pending = TerminalPrompt.ReadMaskedAsync(() => keys.Count > 0, keys.Dequeue, stderr, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Empty(keys);
        Assert.Equal(Environment.NewLine, stderr.ToString());
    }

    private static ConsoleKeyInfo Key(char character, ConsoleKey key) => new(character, key, false, false, false);

    [Fact]
    public void Help_ListsNoInputAtTheRootAndUnderASubcommand()
    {
        var root = Program.BuildRootCommand();
        var game = Assert.Single(root.Subcommands, command => command.Name == "game");
        var create = Assert.Single(game.Subcommands, command => command.Name == "create");
        using var rootHelp = new StringWriter();
        using var leafHelp = new StringWriter();

        CommandHelpWriter.WriteRoot(rootHelp, root, CliIdentity.CommandName, width: 200);
        CommandHelpWriter.Write(leafHelp, root, create, CliIdentity.CommandName, width: 200);

        Assert.Contains("  --no-input ", rootHelp.ToString(), StringComparison.Ordinal);
        Assert.Contains("  --no-input ", leafHelp.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Every question goes through this prompt, which honors <c>--no-input</c> and Ctrl+C, so no
    /// other code reads the console. Piped data, such as a <c>-</c> file read with
    /// <c>Console.OpenStandardInput</c>, isn't an answer, and comment lines don't count.
    /// </summary>
    [Fact]
    public void OnlyTerminalPrompt_ReadsAnswersFromTheConsole()
    {
        var source = Path.Combine(RepositoryRoot(), "src", "XboxDevCLI");
        var reads = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != "TerminalPrompt.cs")
            .SelectMany(file => File.ReadLines(file)
                .Select((line, index) => (Line: line, Number: index + 1))
                .Where(entry => !entry.Line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                    && Regex.IsMatch(entry.Line, @"\bConsole\.(In|Read|ReadLine|ReadKey|KeyAvailable)\b"))
                .Select(entry => $"{Path.GetRelativePath(source, file)}:{entry.Number}: {entry.Line.Trim()}"))
            .ToList();

        Assert.True(
            reads.Count == 0,
            "Ask through TerminalPrompt instead of reading the console:" + Environment.NewLine + string.Join(Environment.NewLine, reads));
    }

    private static StepLog Log(TextWriter stderr) => new(TerminalStream.For(stderr));

    private static TerminalPrompt Answering(bool terminal, params string?[] answers)
    {
        var queue = new Queue<string?>(answers);
        return new TerminalPrompt(
            () => terminal,
            () => queue.Dequeue(),
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XboxDevCLI.sln")))
        {
            directory = directory.Parent;
        }

        Assert.True(directory is not null, "Could not locate the repository root from the test directory.");
        return directory!.FullName;
    }
}

[Collection("ConsoleRedirect")]
public class PromptingCommandTests
{
    [Fact]
    public async Task Login_WithNoInputNeverOpensABrowser()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["AzureAd:ClientId"] = "test-client",
                ["AzureAd:TenantId"] = "test-tenant",
                ["AzureAd:Scopes"] = "api://test/.default",
            }).Build();
        var auth = new Mock<AuthenticationService>(configuration);
        var root = new RootCommand { TerminalPrompt.NoInputOption };
        root.Subcommands.Add(LoginCommandFactory.Create(_ => auth.Object));
        var originalError = Console.Error;
        using var stderr = new StringWriter();
        Console.SetError(stderr);
        int exitCode;
        try
        {
            exitCode = await root.Parse(["login", "--no-input"], Program.NoResponseFileConfig).InvokeAsync();
        }
        finally
        {
            Console.SetError(originalError);
        }

        Assert.Equal(1, exitCode);
        Assert.Contains("can't run with --no-input", stderr.ToString(), StringComparison.Ordinal);
        auth.Verify(service => service.LoginAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("y", false)]
    public async Task DestructiveGate_StillNeedsTypedYes(string answer, bool expected)
    {
        var (confirmed, stderr) = await ConfirmAsync(new TerminalPrompt(
            () => true, () => answer, (_, _) => throw new InvalidOperationException("Unexpected secret prompt.")));

        Assert.Equal(expected, confirmed);
        Assert.Contains("? Confirm     DeleteRole on ABC123?       [yes/N] ", stderr, StringComparison.Ordinal);
        Assert.Equal(!expected, stderr.Contains("✗ Confirm     Canceled                    Nothing was changed.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DestructiveGate_NamesTheTitleAndTheTarget()
    {
        var (_, stderr) = await ConfirmAsync(new TerminalPrompt(
            () => false, () => null, (_, _) => throw new InvalidOperationException("Unexpected secret prompt.")));

        Assert.Matches(@"! Destructive +/Group/DeleteRole", stderr);
        Assert.Matches(@"✓ Title +ABC123", stderr);
        Assert.Matches(@"✓ Group +GROUP123", stderr);
        Assert.DoesNotMatch(@"(?m)^\s*Role\s", stderr);
    }

    [Fact]
    public async Task DestructiveGate_CtrlCEndsThePromptLineAndThrows()
    {
        using var readerStarted = new ManualResetEventSlim();
        using var releaseReader = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var prompt = new TerminalPrompt(
            () => true,
            () =>
            {
                readerStarted.Set();
                releaseReader.Wait();
                return "yes";
            },
            (_, _) => throw new InvalidOperationException("Unexpected secret prompt."));
        var originalError = Console.Error;
        using var stderr = new StringWriter();
        Console.SetError(stderr);
        try
        {
            var pending = Program.ConfirmDestructiveOperationAsync(prompt, false, "/Admin/DeleteTitle", "ABC123", [], cancellation.Token);
            Assert.True(readerStarted.Wait(TimeSpan.FromSeconds(10)));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            releaseReader.Set();
            Console.SetError(originalError);
        }

        Assert.EndsWith("? Confirm     DeleteTitle on ABC123?      [yes/N] " + Environment.NewLine, stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("cancel", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(bool Confirmed, string Stderr)> ConfirmAsync(TerminalPrompt prompt)
    {
        var originalError = Console.Error;
        using var stderr = new StringWriter();
        Console.SetError(stderr);
        try
        {
            bool confirmed = await Program.ConfirmDestructiveOperationAsync(
                prompt, false, "/Group/DeleteRole", "ABC123", [("Group", "GROUP123"), ("Role", null)], CancellationToken.None);
            return (confirmed, stderr.ToString());
        }
        finally
        {
            Console.SetError(originalError);
        }
    }
}

/// <summary>
/// Standard input for a prompt that the user answers as they press Ctrl+C: reading a line cancels
/// the invocation, then returns <paramref name="answer"/>, so the answer and Ctrl+C compete.
/// </summary>
internal sealed class CtrlCReader(CancellationTokenSource cancellation, string? answer = "y") : TextReader
{
    internal int Reads { get; private set; }

    public override string? ReadLine()
    {
        Reads++;
        cancellation.Cancel();
        return answer;
    }
}
