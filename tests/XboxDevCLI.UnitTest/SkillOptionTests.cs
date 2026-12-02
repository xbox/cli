// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class SkillOptionTests
{
    [Fact]
    public async Task Skill_PrintsTheBuiltInSkill_WithoutPreparingAnything()
    {
        // A service-principal mode with none of its settings fails anything that prepares sign-in.
        using var automation = TestEnvironment.UseAuthenticationMode("clientsecret");

        var (exitCode, stdout, stderr) = await MainAsync(["--skill"]);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "XboxDevCLI", "Resources", "SKILL.md")), stdout);
    }

    /// <summary>
    /// Agents parse the front matter as YAML, where an unquoted <c>: </c> in a value is an error,
    /// so the description stays a double-quoted string.
    /// </summary>
    [Fact]
    public void FrontMatter_IsANameAndAQuotedDescription()
    {
        var lines = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "XboxDevCLI", "Resources", "SKILL.md"))
            .ReplaceLineEndings("\n").Split('\n');

        Assert.Equal("---", lines[0]);
        Assert.Matches("^name: [a-z0-9]+(-[a-z0-9]+)*$", lines[1]);
        Assert.Matches("^description: \"[^\"\\\\]+\"$", lines[2]);
        Assert.Equal("---", lines[3]);
    }

    /// <summary>
    /// The skill ships in every binary, so a guide it links to must still be published: each
    /// link under the CLI's section of docs.xbox.com names a page in the user docs.
    /// </summary>
    [Fact]
    public void GuideLinks_NameAPublishedPage()
    {
        var root = RepositoryRoot();
        var skill = File.ReadAllText(Path.Combine(root, "src", "XboxDevCLI", "Resources", "SKILL.md"));

        // The development repository keeps the user docs in docs/public, and the released source
        // keeps them in docs.
        var docs = Path.Combine(root, "docs", "public");
        if (!Directory.Exists(docs))
        {
            docs = Path.Combine(root, "docs");
        }

        var pages = Regex.Matches(skill, @"https://docs\.xbox\.com/tools/xbox-cli/(\S+?\.md)")
            .Select(match => match.Groups[1].Value)
            .ToArray();

        Assert.NotEmpty(pages);
        Assert.All(pages, page => Assert.True(
            File.Exists(Path.Combine(docs, page)),
            $"The skill links to {page}, which isn't in the user docs."));
    }

    [Fact]
    public async Task RootHelp_PointsAgentsToTheSkill()
    {
        var (exitCode, stdout, _) = await MainAsync(["--help"]);

        Assert.Equal(0, exitCode);
        Assert.Contains("Run `xbox --skill`", stdout, StringComparison.Ordinal);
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

    private static async Task<(int ExitCode, string Stdout, string Stderr)> MainAsync(string[] args)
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
}
