// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using NuGet.Versioning;
using XboxDevCLI.CommandLine;

namespace XboxDevCLI.Services;

/// <summary>
/// The package manager that installed the running copy of the CLI, and how it updates the CLI.
/// It's found from where the running executable is, so <c>xbox upgrade --install</c> only asks a
/// package manager to update a copy that the package manager owns.
/// </summary>
/// <param name="Manager">The package manager's name, for messages and output.</param>
/// <param name="ManualCommand">The command people run themselves to update the CLI with it.</param>
/// <param name="FileName">The executable <c>xbox upgrade --install</c> runs.</param>
/// <param name="UpgradeArguments">The arguments that update the CLI.</param>
/// <param name="UpgradeAfterExit">
/// Whether the update has to wait until the CLI exits. Windows doesn't let a running executable
/// be replaced; elsewhere, it can be, so the update runs while the CLI waits for it.
/// </param>
/// <param name="VersionsDirectory">Where Homebrew keeps a folder for each version it installed.</param>
/// <param name="RefreshArguments">
/// The arguments that refresh what the package manager knows is available, run before the update,
/// or null when the update does that itself.
/// </param>
internal sealed record PackageInstallation(
    string Manager,
    string ManualCommand,
    string FileName,
    IReadOnlyList<string> UpgradeArguments,
    bool UpgradeAfterExit,
    string? VersionsDirectory = null,
    IReadOnlyList<string>? RefreshArguments = null)
{
    internal const string WinGetPackageId = "XBOX.cli";
    internal const string HomebrewCask = "xbox/tap/cli";

    // The cask's token, the last part of its name, which names its folder in the Caskroom.
    private const string HomebrewCaskToken = "cli";

    internal static PackageInstallation WinGet { get; } = new(
        "WinGet",
        $"winget upgrade {WinGetPackageId}",
        "winget",
        ["upgrade", "--id", WinGetPackageId, "--exact", "--source", "winget", "--disable-interactivity"],
        UpgradeAfterExit: true);

    /// <summary>The Homebrew whose prefix is <paramref name="prefix"/>.</summary>
    internal static PackageInstallation Homebrew(string prefix) => new(
        "Homebrew",
        $"brew update; brew upgrade {HomebrewCask}",
        Path.Combine(prefix, "bin", "brew"),
        ["upgrade", HomebrewCask],
        UpgradeAfterExit: false,
        Path.Combine(prefix, "Caskroom", HomebrewCaskToken),
        // brew upgrade reads the tap from Homebrew's own copy, which it refreshes at most once a day.
        RefreshArguments: ["update"]);

    /// <summary>The commands <c>xbox upgrade --install</c> runs, quoted for this platform's shell.</summary>
    internal string UpgradeCommand =>
        string.Join("; ", new[] { RefreshArguments, UpgradeArguments }
            .OfType<IReadOnlyList<string>>()
            .Select(arguments => string.Join(' ', arguments.Prepend(FileName).Select(ShellQuoting.Quote))));

    /// <summary>The package manager that installed the running CLI, or null if none did.</summary>
    internal static PackageInstallation? DetectCurrent() =>
        Detect(Environment.ProcessPath, OperatingSystem.IsWindows());

    /// <summary>
    /// The package manager that installed the executable at <paramref name="executablePath"/>, or
    /// null if none did. The path can be a link: WinGet and Homebrew both put one on <c>PATH</c>.
    /// </summary>
    internal static PackageInstallation? Detect(string? executablePath, bool windows)
    {
        if (string.IsNullOrEmpty(executablePath))
        {
            return null;
        }

        var path = ResolveLinks(executablePath);
        var folder = Path.GetDirectoryName(path);
        if (windows)
        {
            // WinGet extracts a portable package into a folder named for the package and its
            // source, such as %LOCALAPPDATA%\Microsoft\WinGet\Packages\XBOX.cli_Microsoft.Winget.Source_8wekyb3d8bbwe.
            return Path.GetFileName(folder)?.StartsWith(WinGetPackageId + "_", StringComparison.OrdinalIgnoreCase) == true
                ? WinGet
                : null;
        }

        // A cask keeps each version in <prefix>/Caskroom/<token>/<version>.
        var cask = Path.GetDirectoryName(folder);
        var caskroom = Path.GetDirectoryName(cask);
        return Path.GetFileName(path) == "xbox"
            && Path.GetFileName(cask) == HomebrewCaskToken
            && Path.GetFileName(caskroom) == "Caskroom"
            && Path.GetDirectoryName(caskroom) is { Length: > 0 } prefix
                ? Homebrew(prefix)
                : null;
    }

    /// <summary>The newest version in <see cref="VersionsDirectory"/>, or null when it holds none.</summary>
    internal string? NewestInstalledVersion() =>
        VersionsDirectory is not null && Directory.Exists(VersionsDirectory)
            ? Directory.EnumerateDirectories(VersionsDirectory)
                .Select(Path.GetFileName)
                .Select(name => NuGetVersion.TryParse(name, out var version) ? version : null)
                .OfType<NuGetVersion>()
                .Max<NuGetVersion>(VersionComparer.VersionRelease)?.OriginalVersion
            : null;

    /// <summary>The full path of the file that <paramref name="path"/> leads to, following links.</summary>
    internal static string ResolveLinks(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Path.GetFullPath(path);
        }
    }
}
