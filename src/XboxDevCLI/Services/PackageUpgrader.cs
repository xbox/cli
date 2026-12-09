// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using XboxDevCLI.CommandLine;

namespace XboxDevCLI.Services;

/// <summary>
/// Runs a package manager's update of the CLI. Tests pass their own functions or stand-ins, so none
/// starts a package manager.
/// </summary>
/// <param name="OtherRunningCopies">The process IDs of other processes running this copy of the CLI.</param>
/// <param name="StartAfterExit">Starts the update, to begin once this process exits.</param>
/// <param name="RunAsync">Runs the update and returns its exit code.</param>
/// <param name="NewestInstalledVersion">The newest version the package manager has installed.</param>
internal sealed record PackageUpgrader(
    Func<IReadOnlyList<int>> OtherRunningCopies,
    Action<PackageInstallation> StartAfterExit,
    Func<PackageInstallation, CancellationToken, Task<int>> RunAsync,
    Func<PackageInstallation, string?> NewestInstalledVersion)
{
    internal static PackageUpgrader Default { get; } = new(
        FindOtherRunningCopies,
        installation => Start(HandoffAfterExit(installation, Environment.ProcessId), installation).Dispose(),
        RunInForegroundAsync,
        installation => installation.NewestInstalledVersion());

    /// <summary>
    /// A Windows PowerShell process, which every supported Windows has, that waits for
    /// <paramref name="processId"/> to exit and then runs the update. It writes the package manager's
    /// output to the terminal on stderr, and has a stdout of its own that nothing reads, so a script
    /// reading the CLI's stdout gets only its result. Process.Start also passes it every inheritable
    /// handle, including the stdout the CLI was given, so that script reaches the end of the CLI's
    /// output only when the update finishes, and can't start the CLI while WinGet replaces it. Every
    /// value in the script is the CLI's own, quoted, or a number.
    /// </summary>
    internal static ProcessStartInfo HandoffAfterExit(PackageInstallation installation, int processId)
    {
        var command = string.Join(' ', installation.UpgradeArguments
            .Prepend(installation.FileName)
            .Select(argument => ShellQuoting.Quote(argument, powerShell: true)));

        // PowerShell reads a program's output in the console's encoding, which the package manager's
        // UTF-8 needs to be, until the update ends.
        var script = string.Join("; ",
            "$encoding = [Console]::OutputEncoding",
            "[Console]::OutputEncoding = [Text.Encoding]::UTF8",
            $"Wait-Process -Id {processId} -ErrorAction SilentlyContinue",
            $"& {command} 2>&1 | ForEach-Object {{ [Console]::Error.WriteLine($_) }}",
            "$exitCode = $LASTEXITCODE",
            "[Console]::OutputEncoding = $encoding",
            "exit $exitCode");
        var startInfo = new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        if (OperatingSystem.IsWindows())
        {
            // The shell's prompt returns when the CLI exits, while the update runs. In a process
            // group of its own, Ctrl+C pressed there can't stop the update halfway.
            startInfo.CreateNewProcessGroup = true;
        }

        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>
    /// A shell that runs <paramref name="fileName"/> with its stdout on the CLI's stderr, without a
    /// pipe: the CLI's stdout keeps only its result, the package manager writes to the terminal as
    /// usual, and if the CLI exits first, a closed pipe can't stop the update halfway.
    /// </summary>
    internal static ProcessStartInfo InForeground(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (var argument in new[] { "-c", "exec \"$0\" \"$@\" 1>&2", fileName }.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static IReadOnlyList<int> FindOtherRunningCopies()
    {
        // Only a copy Detect found a package manager for gets here, and Detect needs the path.
        var executable = Environment.ProcessPath!;
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            return CopiesOf(
                executable,
                processes
                    .Where(process => process.Id != Environment.ProcessId)
                    .Select(process => (process.Id, ExecutableOf(process))));
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>
    /// The IDs of the <paramref name="processes"/> that run <paramref name="executable"/>, the file
    /// the package manager replaces. A process whose executable can't be read, such as one running
    /// as administrator, counts too.
    /// </summary>
    internal static IReadOnlyList<int> CopiesOf(string executable, IEnumerable<(int Id, string? Executable)> processes)
    {
        var path = PackageInstallation.ResolveLinks(executable);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return [.. processes
            .Where(process => process.Executable is null
                || string.Equals(PackageInstallation.ResolveLinks(process.Executable), path, comparison))
            .Select(process => process.Id)
            .Order()];
    }

    private static string? ExecutableOf(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    // Ctrl+C at a terminal reaches the package manager too, which stops on its own. Anything
    // else that ends the wait leaves it to finish.
    private static async Task<int> RunInForegroundAsync(PackageInstallation installation, CancellationToken cancellationToken)
    {
        LoadAllAssemblies();

        // A refresh that fails, such as for a tap that can't be reached, still refreshes the rest,
        // so the update runs anyway, and the caller checks what it installed.
        if (installation.RefreshArguments is { } refresh)
        {
            await RunStepAsync(installation, refresh, cancellationToken).ConfigureAwait(false);
        }

        return await RunStepAsync(installation, installation.UpgradeArguments, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RunStepAsync(
        PackageInstallation installation, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // Ctrl+C can come while the assemblies load or between steps, and a step started after it
        // would miss it.
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Start(InForeground(installation.FileName, arguments), installation);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    /// <summary>
    /// Loads every assembly the CLI uses. A release is a single file, from which .NET loads each
    /// assembly the first time it's used, and Homebrew deletes the running version's file when it
    /// updates the CLI, so an assembly first used after the update, such as to write the result or
    /// send telemetry, would fail to load.
    /// </summary>
    private static void LoadAllAssemblies()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<Assembly>();
        pending.Push(typeof(PackageUpgrader).Assembly);
        while (pending.TryPop(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name is not { } name || !seen.Add(name))
                {
                    continue;
                }

                try
                {
                    pending.Push(Assembly.Load(reference));
                }
                catch (Exception exception) when (exception is IOException or BadImageFormatException)
                {
                    // An assembly that can't load now wouldn't load later either.
                }
            }
        }
    }

    private static Process Start(ProcessStartInfo startInfo, PackageInstallation installation)
    {
        try
        {
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException($"{installation.Manager} couldn't be started to update the CLI.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException(
                $"{installation.Manager} couldn't be started to update the CLI: {exception.Message}", exception);
        }
    }
}
