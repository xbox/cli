// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using XboxDevCLI.Services;
using Xunit;

namespace XboxDevCLI.UnitTest;

public class PackageInstallationTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "xbox-package-tests");

    [Theory]
    [InlineData(true, "Microsoft/WinGet/Packages/XBOX.cli_Microsoft.Winget.Source_8wekyb3d8bbwe/xbox.exe", "WinGet")]
    [InlineData(true, "WinGet/Packages/XBOX.cli_Microsoft.Winget.Source_8wekyb3d8bbwe/xbox.exe", "WinGet")]
    [InlineData(true, "Microsoft/WinGet/Packages/Nod.Arena_Microsoft.Winget.Source_8wekyb3d8bbwe/xbox.exe", null)]
    [InlineData(true, "Programs/XboxDevCLI/xbox.exe", null)]
    [InlineData(false, "Caskroom/cli/0.6.1/xbox", "Homebrew")]
    [InlineData(false, "Caskroom/nod-arena/0.6.1/xbox", null)]
    [InlineData(false, "Cellar/cli/0.6.1/bin/xbox", null)]
    [InlineData(false, ".local/opt/xboxdevcli/xbox", null)]
    public void FindsThePackageManagerFromWhereTheCliIs(bool windows, string relativePath, string? manager)
    {
        var path = Path.Combine([Root, .. relativePath.Split('/')]);

        Assert.Equal(manager, PackageInstallation.Detect(path, windows)?.Manager);
    }

    [Fact]
    public void UpdatesThroughTheHomebrewThatInstalledTheCli()
    {
        var homebrew = PackageInstallation.Detect(Path.Combine(Root, "Caskroom", "cli", "0.6.1", "xbox"), windows: false);

        Assert.Equal(Path.Combine(Root, "bin", "brew"), homebrew?.FileName);
    }

    [Fact]
    public void FollowsTheLinkOnPathToTheCopyThePackageManagerInstalled()
    {
        var root = Directory.CreateTempSubdirectory("xbox-package-").FullName;
        try
        {
            var cask = Directory.CreateDirectory(Path.Combine(root, "Caskroom", "cli", "0.6.1")).FullName;
            var package = Directory.CreateDirectory(
                Path.Combine(root, "Packages", "XBOX.cli_Microsoft.Winget.Source_8wekyb3d8bbwe")).FullName;
            var links = Directory.CreateDirectory(Path.Combine(root, "Links")).FullName;
            File.WriteAllText(Path.Combine(cask, "xbox"), "");
            File.WriteAllText(Path.Combine(package, "xbox.exe"), "");
            try
            {
                File.CreateSymbolicLink(Path.Combine(links, "xbox"), Path.Combine(cask, "xbox"));
                File.CreateSymbolicLink(Path.Combine(links, "xbox.exe"), Path.Combine(package, "xbox.exe"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return; // Windows creates links only in Developer Mode or elevated.
            }

            Assert.Equal(
                Path.Combine(root, "bin", "brew"),
                PackageInstallation.Detect(Path.Combine(links, "xbox"), windows: false)?.FileName);
            Assert.Same(PackageInstallation.WinGet, PackageInstallation.Detect(Path.Combine(links, "xbox.exe"), windows: true));

            // A copy started through the link runs the same file.
            Assert.Equal([7], PackageUpgrader.CopiesOf(Path.Combine(package, "xbox.exe"), [(7, Path.Combine(links, "xbox.exe"))]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OnlyCopiesOfTheSameExecutableKeepTheUpdateFromRunning()
    {
        var executable = Path.GetFullPath(Path.Combine("Packages", "XBOX.cli_Microsoft.Winget.Source_8wekyb3d8bbwe", "xbox.exe"));
        var elsewhere = Path.GetFullPath(Path.Combine("NodArena", "xbox.exe"));

        // A process whose executable can't be read might run this one, so it counts.
        Assert.Equal([11, 33], PackageUpgrader.CopiesOf(executable, [(33, executable), (22, elsewhere), (11, null)]));
    }

    [Fact]
    public void TheNewestInstalledVersionIsTheHighestInTheCaskroom()
    {
        var root = Directory.CreateTempSubdirectory("xbox-package-").FullName;
        try
        {
            var homebrew = PackageInstallation.Homebrew(root);
            Assert.Null(homebrew.NewestInstalledVersion());

            foreach (var folder in new[] { "0.9.2", "0.10.0", ".metadata" })
            {
                Directory.CreateDirectory(Path.Combine(root, "Caskroom", "cli", folder));
            }

            Assert.Equal("0.10.0", homebrew.NewestInstalledVersion());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HomebrewWritesItsOutputToStderrAndItsExitCodeComesBack()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // /bin/sh stands in for brew: it prints its arguments on stdout, a warning on stderr, and fails.
        var startInfo = PackageUpgrader.InForeground(
            "/bin/sh", ["-c", "echo \"upgrading $1\"; echo warning >&2; exit 3", "brew", "xbox/tap/cli"]);
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Equal(3, process.ExitCode);
        Assert.Equal("", await stdout);
        Assert.Equal("upgrading xbox/tap/cli\nwarning\n", await stderr);
    }

    [Fact]
    public async Task HomebrewRefreshesFirstAndTheUpdatesExitCodeComesBack()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var log = Path.GetTempFileName();
        try
        {
            // /bin/sh stands in for brew. The refresh fails, as it does when a tap can't be
            // reached, and the update still runs.
            var brew = new PackageInstallation(
                "Homebrew",
                "brew update; brew upgrade xbox/tap/cli",
                "/bin/sh",
                ["-c", "echo upgraded >> \"$0\"; exit 3", log],
                UpgradeAfterExit: false,
                RefreshArguments: ["-c", "echo refreshed >> \"$0\"; exit 4", log]);

            Assert.Equal(3, await PackageUpgrader.Default.RunAsync(brew, CancellationToken.None));
            Assert.Equal("refreshed\nupgraded\n", await File.ReadAllTextAsync(log));
        }
        finally
        {
            File.Delete(log);
        }
    }

    [Fact]
    public async Task WinGetWaitsForTheCliToExitAndWritesOnlyToStderr()
    {
        // The handoff runs Windows PowerShell. Elsewhere, PowerShell 7 runs the same script when
        // it's installed, as it is on GitHub's Linux runners.
        var powerShell = OperatingSystem.IsWindows() ? null : FindOnPath("pwsh");
        if (!OperatingSystem.IsWindows() && powerShell is null)
        {
            return;
        }

        var (cliFile, cliArguments, upgrade) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "ping.exe"), new[] { "-n", "3", "127.0.0.1" },
                new PackageInstallation("WinGet", "winget upgrade XBOX.cli", "cmd", ["/c", "echo it's upgrading & exit /b 3"], UpgradeAfterExit: true))
            : ("/bin/sleep", new[] { "2" },
                new PackageInstallation("WinGet", "winget upgrade XBOX.cli", "/bin/sh", ["-c", "echo upgrading; exit 3"], UpgradeAfterExit: true));
        using var cli = Process.Start(new ProcessStartInfo(cliFile, cliArguments) { RedirectStandardOutput = true })!;
        var startInfo = PackageUpgrader.HandoffAfterExit(upgrade, cli.Id);
        if (powerShell is not null)
        {
            // The test host's .NET variables would send PowerShell 7 to the test's .NET, not its own.
            startInfo.FileName = powerShell;
            foreach (var name in startInfo.Environment.Keys.Where(key => key.StartsWith("DOTNET_", StringComparison.Ordinal)).ToList())
            {
                startInfo.Environment.Remove(name);
            }
        }

        startInfo.RedirectStandardError = true;

        using var handoff = Process.Start(startInfo)!;
        var stdout = handoff.StandardOutput.ReadToEndAsync();
        var stderr = handoff.StandardError.ReadToEndAsync();
        await handoff.WaitForExitAsync();

        Assert.True(cli.HasExited);
        Assert.Equal(3, handoff.ExitCode);
        Assert.Equal("", await stdout);
        Assert.Contains("upgrading", await stderr, StringComparison.Ordinal);
    }

    private static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
}
