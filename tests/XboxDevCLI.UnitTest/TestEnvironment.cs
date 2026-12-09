// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Runtime.CompilerServices;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Keeps every test off the developer's own CLI state: saved context comes from a directory of the
/// run's own, nobody is signed in, no service-principal mode is selected, and no XblPCSandbox.exe path is configured, unless a test says otherwise and calls <see cref="Reset"/>
/// when it's done. It also holds what many tests share: a simulated terminal, a run of
/// <see cref="Program.Main"/>, and the repository's directories.
/// </summary>
internal static class TestEnvironment
{
    /// <summary>The run's own state directory, used in place of the developer's. Deleted when the run ends.</summary>
    public static string StateDirectory { get; } =
        Path.Combine(Path.GetTempPath(), $"xbox-test-state-{Guid.NewGuid():N}");

#pragma warning disable CA2255 // Test-wide defaults, set once before any test runs.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        // A developer who points the CLI at a real XblPCSandbox.exe must not point the tests at it.
        Environment.SetEnvironmentVariable("XBOX_XBLPCSANDBOX__PATH", null);
        // A developer's default output format must not change what tests read.
        Environment.SetEnvironmentVariable(OutputOptions.SettingVariable, null);
        // Nor must the context values and profile a developer exports, such as XBOX_TITLE_ID.
        foreach (var (_, option) in ContextResolver.FindAll(Program.BuildRootCommand()))
        {
            Environment.SetEnvironmentVariable(ContextResolver.GetVariable(option), null);
        }

        Environment.SetEnvironmentVariable(ContextProfiles.EnvironmentVariable, null);
        // Tests never ask the developer's terminal for its background, nor read COLORFGBG.
        TerminalTheme.DetectBackground = () => TerminalBackground.Dark;

        // Color tests compare 24-bit escape codes, which a terminal reporting fewer colors would lower.
        TerminalStream.TrueColor = true;
        // Glyph tests expect ✓ and ·, which a Windows test host's legacy code page would turn to ASCII.
        TerminalStream.ConsoleEncoding = () => System.Text.Encoding.UTF8;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Directory.Exists(StateDirectory))
            {
                Directory.Delete(StateDirectory, recursive: true);
            }
        };
        Reset();
    }

    /// <summary>
    /// Restores the defaults: the run's own state directory, an in-memory token cache, nobody
    /// signed in, and user sign-in.
    /// </summary>
    public static void Reset()
    {
        CliState.Locate = () => StateDirectory;
        ContextStore.DefaultDirectory = () => StateDirectory;
        // Tests never read or write the developer's token cache, keyring, or Keychain.
        AuthenticationService.RegisterTokenCacheAsync = _ => Task.CompletedTask;
        ContextResolver.ReadIdentityAsync = _ => Task.FromResult<SignedInIdentity?>(null);
        UseUserSignIn();
    }

    /// <summary>
    /// Selects a service-principal mode through the authentication settings reader rather than the
    /// process environment, until the returned scope is disposed.
    /// </summary>
    public static IDisposable UseAuthenticationMode(string mode)
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [AutomationAuthenticationSettings.ModeVariable] = mode,
        };
        AutomationAuthenticationSettings.ReadEnvironment = () => settings;
        return new Scope(UseUserSignIn);
    }

    // A developer who exports XBOX_AUTHENTICATION__MODE must not put user-mode tests into automation.
    private static void UseUserSignIn() =>
        AutomationAuthenticationSettings.ReadEnvironment = () => new Dictionary<string, string>();

    private static readonly TerminalCapabilities Terminal =
        new(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100);

    /// <summary>
    /// Makes stdout and stderr a terminal 100 columns wide, without color or animation, so a
    /// command's rows compare as plain text.
    /// </summary>
    public static IDisposable SimulateTerminal() => TerminalStream.Simulate(Terminal);

    /// <summary>
    /// Makes stderr a terminal that can redraw, as most are, so a wait shows as a spinner, and stdout
    /// the same terminal without animation, so a result's rows compare as plain text.
    /// </summary>
    public static IDisposable SimulateLiveTerminal() => TerminalStream.Simulate(Terminal, Terminal with { Live = true });

    /// <summary>
    /// The output options of the command line <paramref name="args"/>, for a test that calls a
    /// command's action itself.
    /// </summary>
    public static OutputOptions TerminalOptions(params string[] args) =>
        OutputOptions.From(Program.BuildRootCommand().Parse(args));

    /// <summary>
    /// Runs <see cref="Program.Main"/> with <paramref name="args"/>, and returns what it wrote to
    /// stdout and stderr. Callers join the <c>ConsoleRedirect</c> collection.
    /// </summary>
    public static async Task<(int ExitCode, string Stdout, string Stderr)> MainAsync(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            var exitCode = await Program.Main(args);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    /// <summary>The repository's root directory, which holds <c>XboxDevCLI.sln</c>.</summary>
    public static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XboxDevCLI.sln")))
        {
            directory = directory.Parent;
        }

        Assert.True(directory is not null, "Could not locate the repository root from the test directory.");
        return directory!.FullName;
    }

    /// <summary>
    /// The user docs' directory. The development repository keeps the user docs in docs/public, and
    /// the released source keeps them in docs.
    /// </summary>
    public static string UserDocs()
    {
        var root = RepositoryRoot();
        var docs = Path.Combine(root, "docs", "public");
        return Directory.Exists(docs) ? docs : Path.Combine(root, "docs");
    }

    /// <summary>
    /// <paramref name="stderr"/> without the changed-endpoint warnings, which a command that calls a
    /// test gateway writes before anything else.
    /// </summary>
    public static string WithoutEndpointWarnings(string stderr)
    {
        var lines = new List<string>();
        var inWarning = false;
        foreach (var line in stderr.Split(Environment.NewLine))
        {
            inWarning = line.StartsWith("! The ", StringComparison.Ordinal)
                && line.Contains(" endpoint is overridden ", StringComparison.Ordinal)
                || (inWarning && line.StartsWith("  ", StringComparison.Ordinal));
            if (!inWarning)
            {
                lines.Add(line);
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private sealed class Scope(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
