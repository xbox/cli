// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using XboxDevCLI.Output;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class GlobalOptionBehaviorTests
{
    [Fact]
    public void WriteVerbose_Enabled_WritesPrefixedMessageToStderr()
    {
        var originalError = Console.Error;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        try
        {
            Program.WriteVerbose(verbose: true, () => "resolving title");

            var stderr = errorWriter.ToString();
            Assert.Contains("[verbose]", stderr, StringComparison.Ordinal);
            Assert.Contains("resolving title", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Console.SetError(originalError);
        }
    }

    [Fact]
    public void WriteVerbose_Disabled_WritesNothing()
    {
        var originalError = Console.Error;
        var errorWriter = new StringWriter();
        Console.SetError(errorWriter);
        try
        {
            Program.WriteVerbose(verbose: false, () => "should not appear");

            Assert.Equal(string.Empty, errorWriter.ToString());
        }
        finally
        {
            Console.SetError(originalError);
        }
    }

    [Fact]
    public void WriteVerbose_Disabled_DoesNotInvokeMessageFactory()
    {
        // The message factory must not run when verbose is off, so no (potentially large)
        // string — e.g. a full JSON request body — is allocated on the hot path.
        var invoked = false;
        Program.WriteVerbose(verbose: false, () =>
        {
            invoked = true;
            return "expensive";
        });

        Assert.False(invoked, "message factory must not be evaluated when verbose is disabled.");
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("--version", "--output", "table")]
    public async Task VersionFlag_ReturnsZeroAndPrintsVersion(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var outWriter = new StringWriter();
        var errorWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errorWriter);
        try
        {
            var result = await Program.Main(args);

            // --version is handled by the framework: it must exit cleanly (0) and print a
            // non-empty version line. The exact value comes from the entry assembly (the CLI's
            // own version when published), which differs under the test host, so we don't assert
            // on the literal value here — the published value is covered by a build smoke.
            Assert.Equal(0, result);
            Assert.False(string.IsNullOrWhiteSpace(outWriter.ToString()),
                "--version should print a version string to stdout.");
            Assert.DoesNotContain(
                Program.TableUnavailableMessage, errorWriter.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task OutputSetting_SetsTheDefaultFormat_AndOutputWins()
    {
        using var setting = UseOutputSetting("json-compact");

        var fromSetting = await MainAsync("context", "key", "list");
        var fromOption = await MainAsync("context", "key", "list", "--output", "json");

        Assert.Equal(0, fromSetting.ExitCode);
        using (JsonDocument.Parse(fromSetting.Stdout))
        {
            Assert.Single(fromSetting.Stdout.TrimEnd().Split('\n'));
        }

        Assert.Equal(0, fromOption.ExitCode);
        using (JsonDocument.Parse(fromOption.Stdout))
        {
            Assert.True(fromOption.Stdout.TrimEnd().Split('\n').Length > 1);
        }
    }

    [Fact]
    public async Task OutputSettingTable_GivesACommandWithoutATableViewItsDefault()
    {
        using var setting = UseOutputSetting("table");
        var root = Program.BuildRootCommand();

        var completion = await MainAsync("completion", "bash");

        Assert.Equal("table", OutputOptions.FormatOf(root.Parse(["context", "key", "list"])));
        Assert.Equal(OutputOptions.DefaultFormat, OutputOptions.FormatOf(root.Parse(["playfab", "api", "/Admin/GetTitleData"])));
        Assert.Equal(0, completion.ExitCode);
        Assert.DoesNotContain(Program.TableUnavailableMessage, completion.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OutputSetting_ThatIsntAFormat_FailsUnlessOutputIsPassed()
    {
        using var setting = UseOutputSetting("xml");

        var invalid = await MainAsync("context", "key", "list");
        var overridden = await MainAsync("context", "key", "list", "--output", "json");

        Assert.Equal(1, invalid.ExitCode);
        Assert.Empty(invalid.Stdout);
        Assert.Contains(
            "XBOX_OUTPUT must be terminal, table, json, or json-compact, not 'xml'. Change it, or unset it.",
            invalid.Stderr,
            StringComparison.Ordinal);
        Assert.Equal(0, overridden.ExitCode);
    }

    private static IDisposable UseOutputSetting(string value)
    {
        var original = Environment.GetEnvironmentVariable(OutputOptions.SettingVariable);
        Environment.SetEnvironmentVariable(OutputOptions.SettingVariable, value);
        return new Restore(() => Environment.SetEnvironmentVariable(OutputOptions.SettingVariable, original));
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> MainAsync(params string[] args)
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

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
